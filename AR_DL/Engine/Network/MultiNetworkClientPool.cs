using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AR_DL.Engine.Network;

/// <summary>
/// Maintains dedicated high-throughput SocketsHttpHandler + HttpClient pools per local NIC IP.
/// Each NIC gets its own socket pool with Socket.Bind(new IPEndPoint(localIp, 0)) so segments
/// truly traverse distinct Windows network interfaces simultaneously.
/// Includes a built-in resilient DNS resolver with caching and public UDP DNS fallback (8.8.8.8 / 1.1.1.1 / 9.9.9.9)
/// so downloads never fail when local ISP or VPN TUN DNS returns "No such host is known".
/// </summary>
public sealed class MultiNetworkClientPool : IDisposable
{
    private static readonly IPAddress[] FallbackDnsServers =
    [
        IPAddress.Parse("8.8.8.8"),
        IPAddress.Parse("1.1.1.1"),
        IPAddress.Parse("9.9.9.9"),
        IPAddress.Parse("4.2.2.4")
    ];

    private sealed record DnsCacheEntry(IPAddress[] Addresses, DateTime ExpiresUtc);

    private readonly ConcurrentDictionary<string, HttpClient> _clientsByIp = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DnsCacheEntry> _dnsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _dohClient = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(3),
        AutomaticDecompression = DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };
    private readonly HttpClient _defaultClient;
    private readonly TimeSpan _connectTimeout;
    private bool _disposed;

    public MultiNetworkClientPool(int connectTimeoutSeconds = 20)
    {
        _connectTimeout = TimeSpan.FromSeconds(Math.Clamp(connectTimeoutSeconds, 5, 120));
        _defaultClient = CreateClient(localIp: null);
    }

    public HttpClient GetDefaultClient() => _defaultClient;

    public HttpClient GetClientForLocalIp(IPAddress? localIp, int interfaceIndex = 0, bool strictPinning = false)
    {
        if (localIp is null || IPAddress.IsLoopback(localIp) || localIp.Equals(IPAddress.Any))
            return _defaultClient;

        var key = $"{localIp}:{interfaceIndex}:{(strictPinning ? 1 : 0)}";
        return _clientsByIp.GetOrAdd(key, _ => CreateClient(localIp, interfaceIndex, strictPinning));
    }

    public void PruneStaleClients(IEnumerable<string> activeIpAddresses)
    {
        var activeSet = new HashSet<string>(activeIpAddresses, StringComparer.Ordinal);
        foreach (var kv in _clientsByIp)
        {
            var ipPart = kv.Key.Split(':')[0];
            if (!activeSet.Contains(ipPart) && _clientsByIp.TryRemove(kv.Key, out var stale))
            {
                stale.Dispose();
            }
        }
    }

    private HttpClient CreateClient(IPAddress? localIp, int interfaceIndex = 0, bool strictPinning = false)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            MaxConnectionsPerServer = 64,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            ConnectTimeout = _connectTimeout,
            EnableMultipleHttp2Connections = true,
            // CRITICAL: Disable transparent decompression so byte-range offsets and lengths are exact.
            AutomaticDecompression = DecompressionMethods.None,
            // Direct socket binding bypasses system proxy when explicitly pinned to a local NIC.
            UseProxy = localIp is null
        };

        handler.ConnectCallback = (context, cancellationToken) =>
            ConnectCallbackCoreAsync(context, localIp, interfaceIndex, strictPinning, cancellationToken);

        return new HttpClient(handler, disposeHandler: true)
        {
            // Managed per-read cancellation tokens instead of hard overall HttpClient timeout
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    [DebuggerNonUserCode]
    private async ValueTask<Stream> ConnectCallbackCoreAsync(
        SocketsHttpConnectionContext context,
        IPAddress? localIp,
        int interfaceIndex,
        bool strictPinning,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolveHostWithFallbackAsync(context.DnsEndPoint.Host, cancellationToken, localIp, interfaceIndex)
            .ConfigureAwait(false);

        var preferredFamily = localIp?.AddressFamily ?? AddressFamily.InterNetwork;
        var orderedIps = addresses
            .OrderByDescending(a => a.AddressFamily == preferredFamily)
            .ToArray();

        if (orderedIps.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        return await ConnectSocketAsync(orderedIps, context.DnsEndPoint.Port, localIp, interfaceIndex, strictPinning, cancellationToken)
            .ConfigureAwait(false);
    }

    [DebuggerNonUserCode]
    private static async Task<NetworkStream> ConnectSocketAsync(
        IPAddress[] candidateIps,
        int port,
        IPAddress? localIp,
        int interfaceIndex,
        bool strictPinning,
        CancellationToken ct)
    {
        Exception? lastError = null;

        foreach (var targetIp in candidateIps)
        {
            bool shouldBind = localIp is not null &&
                              !IPAddress.IsLoopback(targetIp) &&
                              targetIp.AddressFamily == localIp.AddressFamily;

            // Attempt 0: Bind + IP_UNICAST_IF (strictest Windows multi-NIC pinning)
            // Attempt 1: Bind only (recovers if host firewall/VPN software aborts IP_UNICAST_IF with WSAECONNABORTED)
            // Attempt 2: Transient retry after short backoff
            int maxAttempts = shouldBind ? 3 : 2;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                bool useUnicastIf = shouldBind && attempt == 0 && interfaceIndex > 0 && targetIp.AddressFamily == AddressFamily.InterNetwork;

                var socket = CreateConfiguredSocket(targetIp.AddressFamily);
                try
                {
                    if (shouldBind && localIp is not null)
                    {
                        if (useUnicastIf)
                        {
                            try
                            {
                                socket.SetSocketOption(
                                    SocketOptionLevel.IP,
                                    (SocketOptionName)31, // IP_UNICAST_IF
                                    IPAddress.HostToNetworkOrder(interfaceIndex));
                            }
                            catch { /* fall through to Bind */ }
                        }

                        socket.Bind(new IPEndPoint(localIp, 0));
                    }

                    await socket.ConnectAsync(new IPEndPoint(targetIp, port), ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException ex) when (!ct.IsCancellationRequested)
                {
                    socket.Dispose();
                    lastError = ex;

                    // Retry quickly on transient host/ISP/firewall handshake aborts
                    if (ex.SocketErrorCode is SocketError.ConnectionAborted
                        or SocketError.ConnectionReset
                        or SocketError.TimedOut
                        or SocketError.TryAgain
                        or SocketError.Interrupted)
                    {
                        if (attempt + 1 < maxAttempts)
                        {
                            await Task.Delay(120 * (attempt + 1), ct).ConfigureAwait(false);
                            continue;
                        }
                    }

                    // Single-NIC unbound fallback if VPN/TUN overrides local IP binding
                    if (shouldBind && !strictPinning)
                    {
                        var fallbackSocket = CreateConfiguredSocket(targetIp.AddressFamily);
                        try
                        {
                            await fallbackSocket.ConnectAsync(new IPEndPoint(targetIp, port), ct).ConfigureAwait(false);
                            return new NetworkStream(fallbackSocket, ownsSocket: true);
                        }
                        catch (Exception fbEx)
                        {
                            fallbackSocket.Dispose();
                            lastError = fbEx;
                        }
                    }

                    break; // Move to next resolved IP if any
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        }

        throw lastError ?? new SocketException((int)SocketError.NotConnected);
    }

    private static Socket CreateConfiguredSocket(AddressFamily family)
    {
        var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
            ReceiveBufferSize = 256 * 1024,
            SendBufferSize = 64 * 1024
        };
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        return socket;
    }

    /// <summary>
    /// 3-tier resilient DNS resolver with caching:
    /// 1) OS DNS -> 2) Direct UDP DNS (bound to active NIC + unbound fallback) -> 3) DoH over TCP 443 (1.1.1.1 / 8.8.8.8) -> 4) Last-known stale cache.
    /// </summary>
    [DebuggerNonUserCode]
    public async Task<IPAddress[]> ResolveHostWithFallbackAsync(
        string host,
        CancellationToken ct,
        IPAddress? localIp = null,
        int interfaceIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new SocketException((int)SocketError.HostNotFound);

        string cleanHost = host.Trim().TrimEnd('.');
        if (IPAddress.TryParse(cleanHost, out var literalIp))
            return [literalIp];

        if (_dnsCache.TryGetValue(cleanHost, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Addresses;

        // Tier 1: System DNS
        try
        {
            var osAddresses = await Dns.GetHostAddressesAsync(cleanHost, ct).ConfigureAwait(false);
            if (osAddresses.Length > 0)
            {
                _dnsCache[cleanHost] = new DnsCacheEntry(osAddresses, DateTime.UtcNow.AddMinutes(10));
                return osAddresses;
            }
        }
        catch (SocketException)
        {
            // Fall through to UDP & DoH fallbacks
        }

        // Tier 2: Direct RFC-1035 UDP DNS queries (bound to this NIC first if multi-NIC, then default route)
        foreach (var dnsServer in FallbackDnsServers)
        {
            ct.ThrowIfCancellationRequested();
            var resolved = await QueryDnsARecordsAsync(cleanHost, dnsServer, localIp, interfaceIndex, ct).ConfigureAwait(false);
            if (resolved.Length == 0 && localIp is not null)
            {
                resolved = await QueryDnsARecordsAsync(cleanHost, dnsServer, null, 0, ct).ConfigureAwait(false);
            }

            if (resolved.Length > 0)
            {
                _dnsCache[cleanHost] = new DnsCacheEntry(resolved, DateTime.UtcNow.AddMinutes(10));
                return resolved;
            }
        }

        // Tier 3: DNS-over-HTTPS (DoH over TCP 443 directly to 1.1.1.1 & 8.8.8.8 — bypasses UDP 53 blocks!)
        var dohResolved = await QueryDohARecordsAsync(cleanHost, ct).ConfigureAwait(false);
        if (dohResolved.Length > 0)
        {
            _dnsCache[cleanHost] = new DnsCacheEntry(dohResolved, DateTime.UtcNow.AddMinutes(10));
            return dohResolved;
        }

        // Tier 4: Emergency last-known IP if DNS blinked transiently during an active download
        if (cached is not null && cached.Addresses.Length > 0)
            return cached.Addresses;

        throw new SocketException((int)SocketError.HostNotFound);
    }

    private async Task<IPAddress[]> QueryDohARecordsAsync(string host, CancellationToken ct)
    {
        string encoded = Uri.EscapeDataString(host);
        string[] endpoints =
        [
            $"https://1.1.1.1/dns-query?name={encoded}&type=A",
            $"https://8.8.8.8/resolve?name={encoded}&type=A"
        ];

        foreach (var endpoint in endpoints)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
                req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
                using var resp = await _dohClient.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
                    continue;

                var ips = new List<IPAddress>();
                foreach (var ans in answers.EnumerateArray())
                {
                    if (ans.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                        ans.TryGetProperty("data", out var d) &&
                        IPAddress.TryParse(d.GetString(), out var ip))
                    {
                        ips.Add(ip);
                    }
                }

                if (ips.Count > 0)
                    return ips.ToArray();
            }
            catch
            {
                // Try next DoH provider
            }
        }

        return [];
    }

    private static async Task<IPAddress[]> QueryDnsARecordsAsync(
        string host,
        IPAddress dnsServer,
        IPAddress? localIp,
        int interfaceIndex,
        CancellationToken ct)
    {
        try
        {
            ushort txId = (ushort)Random.Shared.Next(1, 65535);
            byte[] query = BuildDnsAQueryPacket(host, txId);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            if (localIp is not null && localIp.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(localIp))
            {
                if (interfaceIndex > 0)
                {
                    try { udp.Client.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(interfaceIndex)); }
                    catch { }
                }
                udp.Client.Bind(new IPEndPoint(localIp, 0));
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(1.8));

            await udp.SendAsync(query, new IPEndPoint(dnsServer, 53), timeoutCts.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);

            return ParseDnsARecords(response.Buffer, txId);
        }
        catch
        {
            return [];
        }
    }

    private static byte[] BuildDnsAQueryPacket(string host, ushort txId)
    {
        var labels = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var packet = new List<byte>(64)
        {
            (byte)(txId >> 8), (byte)(txId & 0xFF),
            0x01, 0x00, // Standard query, Recursion Desired (RD=1)
            0x00, 0x01, // QDCOUNT = 1
            0x00, 0x00, // ANCOUNT = 0
            0x00, 0x00, // NSCOUNT = 0
            0x00, 0x00  // ARCOUNT = 0
        };

        foreach (var label in labels)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(label);
            packet.Add((byte)bytes.Length);
            packet.AddRange(bytes);
        }
        packet.Add(0x00); // End of QNAME
        packet.Add(0x00); packet.Add(0x01); // QTYPE = A (1)
        packet.Add(0x00); packet.Add(0x01); // QCLASS = IN (1)
        return packet.ToArray();
    }

    private static IPAddress[] ParseDnsARecords(byte[] buf, ushort expectedTxId)
    {
        if (buf.Length < 12) return [];
        ushort rxId = (ushort)((buf[0] << 8) | buf[1]);
        if (rxId != expectedTxId) return [];

        int qdCount = (buf[4] << 8) | buf[5];
        int anCount = (buf[6] << 8) | buf[7];
        if (anCount <= 0) return [];

        int offset = 12;

        // Skip Question section
        for (int q = 0; q < qdCount; q++)
        {
            offset = SkipDnsName(buf, offset);
            if (offset < 0 || offset + 4 > buf.Length) return [];
            offset += 4; // QTYPE + QCLASS
        }

        var results = new List<IPAddress>();
        for (int a = 0; a < anCount; a++)
        {
            offset = SkipDnsName(buf, offset);
            if (offset < 0 || offset + 10 > buf.Length) break;

            ushort type = (ushort)((buf[offset] << 8) | buf[offset + 1]);
            ushort cls = (ushort)((buf[offset + 2] << 8) | buf[offset + 3]);
            ushort rdLen = (ushort)((buf[offset + 8] << 8) | buf[offset + 9]);
            offset += 10;

            if (offset + rdLen > buf.Length) break;

            if (type == 1 && cls == 1 && rdLen == 4) // A record (IPv4)
            {
                results.Add(new IPAddress(buf.AsSpan(offset, 4)));
            }

            offset += rdLen;
        }

        return results.ToArray();
    }

    private static int SkipDnsName(byte[] buf, int offset)
    {
        int safety = 0;
        while (offset < buf.Length && safety++ < 128)
        {
            byte len = buf[offset];
            if (len == 0)
                return offset + 1;
            if ((len & 0xC0) == 0xC0) // Compression pointer (2 bytes)
                return offset + 2;
            offset += 1 + len;
        }
        return -1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _defaultClient.Dispose();
        _dohClient.Dispose();
        foreach (var client in _clientsByIp.Values)
        {
            client.Dispose();
        }
        _clientsByIp.Clear();
    }
}
