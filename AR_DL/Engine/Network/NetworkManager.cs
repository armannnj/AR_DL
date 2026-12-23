using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AR_DL.Models;

namespace AR_DL.Engine.Network;

/// <summary>
/// Discovers active Windows network interfaces, tracks live per-NIC throughput and health,
/// and performs weighted multi-NIC segment dispatch for HTTP Range aggregation.
/// </summary>
public sealed class NetworkManager : IDisposable
{
    private readonly object _adaptersLock = new();
    private readonly Dictionary<string, NetworkAdapterInfo> _adapters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _intervalBytes = new(StringComparer.Ordinal);
    private readonly MultiNetworkClientPool _clientPool;
    private readonly Timer _telemetryTimer;
    private long _lastTickMs;
    private int _discoveryTickCounter;
    private bool _disposed;

    public event Action<IReadOnlyList<NetworkAdapterInfo>>? AdaptersUpdated;
    public event Action<NetworkAdapterInfo>? NewAdapterVerified;

    public NetworkManager(int connectTimeoutSeconds = 20)
    {
        _clientPool = new MultiNetworkClientPool(connectTimeoutSeconds);
        _lastTickMs = Stopwatch.GetTimestamp();

        RefreshAdapters();

        NetworkChange.NetworkAvailabilityChanged += OnSystemNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnSystemNetworkChanged;

        _telemetryTimer = new Timer(OnTelemetryTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public MultiNetworkClientPool ClientPool => _clientPool;

    public IReadOnlyList<NetworkAdapterInfo> GetAdapters()
    {
        lock (_adaptersLock)
        {
            return _adapters.Values
                .OrderByDescending(a => a.HasInternetGateway)
                .ThenByDescending(a => a.IsOperational)
                .ThenByDescending(a => a.LinkSpeedMbps)
                .ToList();
        }
    }

    public NetworkAdapterInfo? GetAdapterById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_adaptersLock)
        {
            return _adapters.TryGetValue(id, out var info) ? info : null;
        }
    }

    public void SetAdapterSelected(string adapterId, bool isSelected)
    {
        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapterId, out var adapter))
            {
                adapter.IsSelected = isSelected;
            }
        }
        NotifyUpdated();
    }

    private static readonly string[] ExcludedAdapterKeywords =
    [
        "hyper-v", "vethernet", "vmware", "virtualbox", "vbox", "wsl", "docker",
        "virtual", "loopback", "teredo", "isatap", "km-test", "npcap", "miniport",
        "pseudo", "wintun", "sing-tun", "sing-box", "wireguard", "openvpn",
        "tap-windows", "zerotier", "tailscale", "cloudflare", "warp", "vpn",
        "clash", "mihomo", "v2ray", "nekoray", "outline", "nordlynx", "proton",
        "hamachi", "radmin", "tunnel", "bluetooth"
    ];

    public void ApplyPreferredSelection(IEnumerable<string>? preferredIds)
    {
        var pref = preferredIds?.ToHashSet(StringComparer.Ordinal);
        if (pref is null || pref.Count == 0) return;

        lock (_adaptersLock)
        {
            // Only apply saved preference if at least one currently valid real adapter matches it;
            // otherwise auto-select all valid real internet adapters (prevents leaving real NICs unchecked
            // when a stale virtual/VPN adapter ID was previously saved).
            bool anyMatch = _adapters.Values.Any(a => pref.Contains(a.Id));
            foreach (var adapter in _adapters.Values)
            {
                adapter.IsSelected = anyMatch ? pref.Contains(adapter.Id) : adapter.HasInternetGateway;
            }
        }
        NotifyUpdated();
    }

    public void RefreshAdapters()
    {
        var discovered = new Dictionary<string, NetworkAdapterInfo>(StringComparer.Ordinal);

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsRealInternetCapableAdapter(nic, out var ipv4, out var gateway, out int ifIndex))
                    continue;

                double speedMbps = nic.Speed > 0 ? Math.Round(nic.Speed / 1_000_000.0, 1) : 0;

                discovered[nic.Id] = new NetworkAdapterInfo
                {
                    Id = nic.Id,
                    InterfaceIndex = ifIndex,
                    Name = nic.Name,
                    Description = nic.Description,
                    InterfaceType = nic.NetworkInterfaceType,
                    LocalIpAddress = ipv4.ToString(),
                    GatewayAddress = gateway.ToString(),
                    LinkSpeedMbps = speedMbps,
                    IsOperational = true,
                    HasInternetGateway = true,
                    IsSelected = true
                };
            }
        }
        catch
        {
            // Keep previously discovered adapters if OS enumeration transiently fails
        }

        var newlyDiscovered = new List<NetworkAdapterInfo>();

        lock (_adaptersLock)
        {
            // Preserve user selection & runtime telemetry for existing adapters; detect hot-plugged NICs!
            foreach (var kv in discovered)
            {
                if (_adapters.TryGetValue(kv.Key, out var existing))
                {
                    bool ipChanged = !string.Equals(existing.LocalIpAddress, kv.Value.LocalIpAddress, StringComparison.Ordinal);
                    kv.Value.IsSelected = existing.IsSelected;
                    kv.Value.RollingAvgBytesPerSec = existing.RollingAvgBytesPerSec;
                    kv.Value.LiveDownloadBytesPerSec = existing.LiveDownloadBytesPerSec;
                    kv.Value.LatencyMs = ipChanged ? -1 : existing.LatencyMs;
                    kv.Value.ActiveSegmentCount = existing.ActiveSegmentCount;
                    kv.Value.TotalSessionBytes = existing.TotalSessionBytes;
                    kv.Value.ConsecutiveErrors = ipChanged ? 0 : existing.ConsecutiveErrors;
                    kv.Value.IsProbingInternet = existing.IsProbingInternet;
                    kv.Value.IsInternetVerified = ipChanged ? null : existing.IsInternetVerified;

                    if (ipChanged)
                        newlyDiscovered.Add(kv.Value);
                }
                else
                {
                    // Brand-new hot-plugged adapter (e.g., Wi-Fi turned on or USB mobile tethering connected!)
                    kv.Value.IsProbingInternet = true;
                    kv.Value.IsInternetVerified = null;
                    newlyDiscovered.Add(kv.Value);
                }
            }

            _adapters.Clear();
            foreach (var kv in discovered)
            {
                _adapters[kv.Key] = kv.Value;
            }
        }

        _clientPool.PruneStaleClients(discovered.Values.Select(a => a.LocalIpAddress));
        NotifyUpdated();

        // Automatically test connectivity of every newly detected adapter and bring it online live!
        foreach (var fresh in newlyDiscovered)
        {
            _ = ProbeAndActivateNewAdapterAsync(fresh.Id);
        }
    }

    private async Task ProbeAndActivateNewAdapterAsync(string adapterId)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_disposed) return;

            // Small grace delay on hot-plug so Windows finishes installing DHCP route for USB/Wi-Fi
            if (attempt == 0)
                await Task.Delay(500).ConfigureAwait(false);
            else
                await Task.Delay(2500).ConfigureAwait(false);

            var adapter = GetAdapterById(adapterId);
            if (adapter?.ParsedIp is null || !adapter.IsOperational)
                return;

            bool ok = await ProbeSingleAdapterAsync(adapter, CancellationToken.None).ConfigureAwait(false);
            NotifyUpdated();

            if (ok)
            {
                var verified = GetAdapterById(adapterId);
                if (verified is not null && verified.IsOperational)
                {
                    NewAdapterVerified?.Invoke(verified);
                }
                return;
            }
        }
    }

    /// <summary>
    /// Strictly filters out VPN TUN/TAP tunnels, Hyper-V/WSL/VMware virtual switches, loopback,
    /// and interfaces without a valid IPv4 default gateway so only real internet-capable NICs
    /// (Ethernet, Wi-Fi, USB Mobile Tethering, 4G/5G) are surfaced for multi-network bonding.
    /// </summary>
    private static bool IsRealInternetCapableAdapter(
        NetworkInterface nic,
        out IPAddress ipv4,
        out IPAddress gateway,
        out int interfaceIndex)
    {
        ipv4 = IPAddress.None;
        gateway = IPAddress.None;
        interfaceIndex = 0;

        if (nic.OperationalStatus != OperationalStatus.Up)
            return false;

        // Exclude Loopback, Tunnel, PPP, Unknown, and IF_TYPE_PROP_VIRTUAL (53 = Wintun / Sing-box TUN / WireGuard)
        int rawType = (int)nic.NetworkInterfaceType;
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or NetworkInterfaceType.Unknown
            || rawType == 53)
        {
            return false;
        }

        string nameLower = nic.Name.ToLowerInvariant();
        string descLower = nic.Description.ToLowerInvariant();

        if (nameLower.StartsWith("tun", StringComparison.Ordinal) ||
            nameLower.StartsWith("tap", StringComparison.Ordinal) ||
            nameLower.StartsWith("wg", StringComparison.Ordinal) ||
            nameLower.StartsWith("utun", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var kw in ExcludedAdapterKeywords)
        {
            if (nameLower.Contains(kw, StringComparison.Ordinal) ||
                descLower.Contains(kw, StringComparison.Ordinal))
            {
                return false;
            }
        }

        // Real physical/tethered interfaces have a valid non-zero 6-byte MAC address
        var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
        if (macBytes.Length != 6 || macBytes.All(b => b == 0))
            return false;

        IPInterfaceProperties props;
        try
        {
            props = nic.GetIPProperties();
        }
        catch
        {
            return false;
        }

        var foundIpv4 = props.UnicastAddresses
            .Select(u => u.Address)
            .FirstOrDefault(a =>
                a.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(a) &&
                !a.ToString().StartsWith("169.254.", StringComparison.Ordinal));

        if (foundIpv4 is null)
            return false;

        var foundGateway = props.GatewayAddresses
            .Select(g => g.Address)
            .FirstOrDefault(a =>
                a.AddressFamily == AddressFamily.InterNetwork &&
                !a.Equals(IPAddress.Any) &&
                !IPAddress.IsLoopback(a));

        // Require an actual IPv4 default gateway (no gateway = no internet routing)
        if (foundGateway is null)
            return false;

        ipv4 = foundIpv4;
        gateway = foundGateway;
        try { interfaceIndex = props.GetIPv4Properties()?.Index ?? 0; } catch { interfaceIndex = 0; }
        return true;
    }

    public List<NetworkAdapterInfo> ResolveCandidateAdapters(
        NetworkDispatchMode mode,
        IReadOnlyCollection<string>? explicitAdapterIds,
        bool allowFailover = true)
    {
        if (mode == NetworkDispatchMode.SystemDefault)
            return [];

        lock (_adaptersLock)
        {
            var allUp = _adapters.Values.Where(a => a.IsOperational && a.ParsedIp is not null).ToList();
            if (allUp.Count == 0)
                return [];

            List<NetworkAdapterInfo> candidates;
            if (mode == NetworkDispatchMode.ManualSelection)
            {
                if (explicitAdapterIds is { Count: > 0 })
                {
                    var idSet = explicitAdapterIds.ToHashSet(StringComparer.Ordinal);
                    candidates = allUp.Where(a => idSet.Contains(a.Id)).ToList();
                }
                else
                {
                    candidates = allUp.Where(a => a.IsSelected).ToList();
                }

                if (candidates.Count == 0 && allowFailover)
                {
                    candidates = allUp.Where(a => a.HasInternetGateway).ToList();
                }
            }
            else // AutoBonding
            {
                // Auto-bond all operational internet-capable NICs that are enabled (or all internet NICs if none manually unchecked)
                var selectedInternet = allUp.Where(a => a.HasInternetGateway && a.IsSelected).ToList();
                candidates = selectedInternet.Count > 0
                    ? selectedInternet
                    : allUp.Where(a => a.HasInternetGateway).ToList();
            }

            // Prefer healthy non-degraded adapters, unless all are degraded
            var healthy = candidates.Where(a => !a.IsDegraded).ToList();
            return healthy.Count > 0 ? healthy : candidates;
        }
    }

    /// <summary>
    /// Atomically selects the best NIC for the next segment AND increments its ActiveSegmentCount
    /// inside the same lock so concurrent workers spawned in parallel distribute evenly across ALL
    /// active NICs (e.g., Ethernet + USB Mobile / Wi-Fi) from the very first millisecond!
    /// </summary>
    public (NetworkAdapterInfo? Adapter, bool IsMultiNicBonding) AcquireAdapterForSegment(
        NetworkDispatchMode mode,
        IReadOnlyCollection<string>? explicitAdapterIds,
        string? excludeAdapterId = null,
        bool allowFailover = true)
    {
        lock (_adaptersLock)
        {
            var candidates = ResolveCandidateAdaptersNoLock(mode, explicitAdapterIds, allowFailover);
            if (candidates.Count == 0)
                return (null, false);

            bool isMultiNic = candidates.Count > 1;

            if (!string.IsNullOrWhiteSpace(excludeAdapterId) && candidates.Count > 1)
            {
                var filtered = candidates.Where(a => !string.Equals(a.Id, excludeAdapterId, StringComparison.Ordinal)).ToList();
                if (filtered.Count > 0)
                    candidates = filtered;
            }

            NetworkAdapterInfo chosen;
            if (candidates.Count == 1)
            {
                chosen = candidates[0];
            }
            else
            {
                // Phase 1 (Warmup Guarantee): Ensure every healthy NIC gets at least 2 segments
                // via strict least-loaded round-robin so no card ever sits idle at 0!
                var underWarmed = candidates
                    .Where(a => !a.IsDegraded && a.ActiveSegmentCount < 2)
                    .OrderBy(a => a.ActiveSegmentCount)
                    .FirstOrDefault();

                if (underWarmed is not null)
                {
                    chosen = underWarmed;
                }
                else
                {
                    // Phase 2 (Real Throughput Weighting): Once all NICs are active, distribute
                    // proportionally to REAL measured throughput (or balanced equal prior if still warming up).
                    bool allHaveLiveSpeed = candidates.All(a => a.RollingAvgBytesPerSec > 32_768);
                    chosen = candidates[0];
                    double bestScore = double.NegativeInfinity;

                    foreach (var adapter in candidates)
                    {
                        double speedWeight = allHaveLiveSpeed
                            ? adapter.RollingAvgBytesPerSec
                            : 1_000_000.0; // Equal prior until real internet speeds are measured (ignores misleading 1Gbps LAN port speed!)

                        double errorPenalty = 1.0 / (1.0 + adapter.ConsecutiveErrors * 2.0);
                        double score = (speedWeight * errorPenalty) / (adapter.ActiveSegmentCount + 1.0);

                        if (score > bestScore)
                        {
                            bestScore = score;
                            chosen = adapter;
                        }
                    }
                }
            }

            // Atomically reserve slot while holding _adaptersLock!
            chosen.ActiveSegmentCount++;
            return (chosen, isMultiNic);
        }
    }

    public NetworkAdapterInfo? SelectAdapterForSegment(
        NetworkDispatchMode mode,
        IReadOnlyCollection<string>? explicitAdapterIds,
        string? excludeAdapterId = null,
        bool allowFailover = true)
    {
        var candidates = ResolveCandidateAdapters(mode, explicitAdapterIds, allowFailover);
        if (candidates.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(excludeAdapterId) && candidates.Count > 1)
        {
            var filtered = candidates.Where(a => !string.Equals(a.Id, excludeAdapterId, StringComparison.Ordinal)).ToList();
            if (filtered.Count > 0) candidates = filtered;
        }
        return candidates.OrderBy(a => a.ActiveSegmentCount).First();
    }

    private List<NetworkAdapterInfo> ResolveCandidateAdaptersNoLock(
        NetworkDispatchMode mode,
        IReadOnlyCollection<string>? explicitAdapterIds,
        bool allowFailover)
    {
        if (mode == NetworkDispatchMode.SystemDefault)
            return [];

        var allUp = _adapters.Values.Where(a => a.IsOperational && a.ParsedIp is not null).ToList();
        if (allUp.Count == 0)
            return [];

        List<NetworkAdapterInfo> candidates;
        if (mode == NetworkDispatchMode.ManualSelection)
        {
            if (explicitAdapterIds is { Count: > 0 })
            {
                var idSet = explicitAdapterIds.ToHashSet(StringComparer.Ordinal);
                candidates = allUp.Where(a => idSet.Contains(a.Id)).ToList();
            }
            else
            {
                candidates = allUp.Where(a => a.IsSelected).ToList();
            }

            if (candidates.Count == 0 && allowFailover)
                candidates = allUp.Where(a => a.HasInternetGateway).ToList();
        }
        else
        {
            var selectedInternet = allUp.Where(a => a.HasInternetGateway && a.IsSelected).ToList();
            candidates = selectedInternet.Count > 0
                ? selectedInternet
                : allUp.Where(a => a.HasInternetGateway).ToList();
        }

        var healthy = candidates.Where(a => !a.IsDegraded && !a.IsProbingInternet).ToList();
        return healthy.Count > 0 ? healthy : candidates;
    }

    public HttpClient GetHttpClientForAdapter(NetworkAdapterInfo? adapter, bool strictMultiNicPinning = false)
    {
        return adapter?.ParsedIp is not null
            ? _clientPool.GetClientForLocalIp(adapter.ParsedIp, adapter.InterfaceIndex, strictMultiNicPinning)
            : _clientPool.GetDefaultClient();
    }

    public void RegisterSegmentAssigned(string? adapterId)
    {
        if (string.IsNullOrWhiteSpace(adapterId)) return;
        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapterId, out var a))
                a.ActiveSegmentCount++;
        }
    }

    public void RegisterSegmentReleased(string? adapterId)
    {
        if (string.IsNullOrWhiteSpace(adapterId)) return;
        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapterId, out var a))
                a.ActiveSegmentCount = Math.Max(0, a.ActiveSegmentCount - 1);
        }
    }

    public void ReportBytesTransferred(string? adapterId, long byteCount)
    {
        if (string.IsNullOrWhiteSpace(adapterId) || byteCount <= 0) return;
        _intervalBytes.AddOrUpdate(adapterId, byteCount, (_, current) => current + byteCount);
    }

    public void ReportSuccess(string? adapterId)
    {
        if (string.IsNullOrWhiteSpace(adapterId)) return;
        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapterId, out var a))
                a.ConsecutiveErrors = 0;
        }
    }

    public void ReportError(string? adapterId)
    {
        if (string.IsNullOrWhiteSpace(adapterId)) return;
        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapterId, out var a))
                a.ConsecutiveErrors = Math.Min(a.ConsecutiveErrors + 1, 10);
        }
    }

    public async Task ProbeAdapterLatenciesAsync(CancellationToken ct = default)
    {
        var snapshot = GetAdapters().Where(a => a.IsOperational && a.ParsedIp is not null).ToList();
        var tasks = snapshot.Select(adapter => ProbeSingleAdapterAsync(adapter, ct));
        await Task.WhenAll(tasks).ConfigureAwait(false);
        NotifyUpdated();
    }

    private async Task<bool> ProbeSingleAdapterAsync(NetworkAdapterInfo adapter, CancellationToken ct)
    {
        if (adapter.ParsedIp is null) return false;

        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapter.Id, out var live))
                live.IsProbingInternet = true;
        }

        IPAddress[] probeTargets = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")];
        foreach (var target in probeTargets)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                if (adapter.InterfaceIndex > 0)
                {
                    try { socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(adapter.InterfaceIndex)); }
                    catch { }
                }
                socket.Bind(new IPEndPoint(adapter.ParsedIp, 0));
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(2.5));
                await socket.ConnectAsync(target, 443, timeoutCts.Token).ConfigureAwait(false);
                sw.Stop();

                lock (_adaptersLock)
                {
                    if (_adapters.TryGetValue(adapter.Id, out var live))
                    {
                        live.LatencyMs = (int)sw.ElapsedMilliseconds;
                        live.ConsecutiveErrors = 0;
                        live.IsProbingInternet = false;
                        live.IsInternetVerified = true;
                    }
                }
                return true;
            }
            catch
            {
                // Try next public probe IP
            }
        }

        lock (_adaptersLock)
        {
            if (_adapters.TryGetValue(adapter.Id, out var live))
            {
                live.LatencyMs = -1;
                live.IsProbingInternet = false;
                live.IsInternetVerified = false;
            }
        }
        return false;
    }

    private void OnTelemetryTick(object? state)
    {
        if (_disposed) return;

        // Periodically re-check Windows NIC list every 4s in case USB tethering/Wi-Fi DHCP
        // finished negotiating its default gateway AFTER NetworkAddressChanged fired!
        if (++_discoveryTickCounter >= 4)
        {
            _discoveryTickCounter = 0;
            RefreshAdapters();
        }

        var nowTick = Stopwatch.GetTimestamp();
        double elapsedSec = Math.Max(0.25, (double)(nowTick - _lastTickMs) / Stopwatch.Frequency);
        _lastTickMs = nowTick;

        lock (_adaptersLock)
        {
            foreach (var adapter in _adapters.Values)
            {
                long bytes = _intervalBytes.TryRemove(adapter.Id, out var b) ? b : 0;
                double instantRate = bytes / elapsedSec;
                adapter.LiveDownloadBytesPerSec = instantRate;
                adapter.TotalSessionBytes += bytes;

                // Exponential moving average for smooth weighting
                if (instantRate > 0)
                {
                    adapter.RollingAvgBytesPerSec = adapter.RollingAvgBytesPerSec <= 1
                        ? instantRate
                        : (adapter.RollingAvgBytesPerSec * 0.65) + (instantRate * 0.35);
                }
                else
                {
                    adapter.RollingAvgBytesPerSec *= 0.85;
                    if (adapter.RollingAvgBytesPerSec < 100)
                        adapter.RollingAvgBytesPerSec = 0;
                }
            }
        }

        NotifyUpdated();
    }

    private void OnSystemNetworkChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            RefreshAdapters();
        }
    }

    private void NotifyUpdated()
    {
        var handler = AdaptersUpdated;
        if (handler is not null)
        {
            handler.Invoke(GetAdapters());
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAvailabilityChanged -= OnSystemNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnSystemNetworkChanged;
        _telemetryTimer.Dispose();
        _clientPool.Dispose();
    }
}
