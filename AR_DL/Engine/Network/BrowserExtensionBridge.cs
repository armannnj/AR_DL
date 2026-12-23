using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AR_DL.Engine.Network;

public sealed class ExtensionDownloadPayload
{
    public string Url { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? Cookies { get; set; }
    public long TotalBytes { get; set; } = -1;
    public bool InstantStart { get; set; }
    public string? SourceBrowser { get; set; }
}

public sealed class ExtensionBatchPayload
{
    public List<string> Urls { get; set; } = [];
    public string? PageTitle { get; set; }
    public string? Referer { get; set; }
}

/// <summary>
/// Loopback-only HTTP bridge (http://127.0.0.1:47892/) enabling zero-config communication
/// with both the Chrome/Edge (MV3) and Firefox (WebExtension) AR_DL extensions,
/// plus HKCU ardl:// URL protocol registration for launching AR_DL from the browser.
/// </summary>
public sealed class BrowserExtensionBridge : IDisposable
{
    public const int BridgePort = 47892;
    public const string BridgeBaseUrl = "http://127.0.0.1:47892";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly DownloadManagerService _manager;
    private readonly CancellationTokenSource _cts = new();
    private HttpListener? _listener;
    private Task? _listenTask;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public string? LastError { get; private set; }

    public event Action<ExtensionDownloadPayload>? DownloadRequested;
    public event Action<ExtensionBatchPayload>? BatchRequested;
    public event Action? FocusRequested;

    public BrowserExtensionBridge(DownloadManagerService manager)
    {
        _manager = manager;
    }

    public void Start()
    {
        if (IsListening) return;

        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"{BridgeBaseUrl}/");
            _listener.Start();
            IsListening = true;
            LastError = null;
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            IsListening = false;
            LastError = ex.Message;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;

        try
        {
            // Restrict to loopback callers and allow Chrome/Firefox extension origins
            AddCorsHeaders(req, resp);

            if (req.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 204;
                resp.Close();
                return;
            }

            string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();

            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) && (path == "/api/ping" || path == ""))
            {
                var activeCount = _manager.GetAllDownloads()
                    .Count(d => d.Status is Models.DownloadStatus.Downloading or Models.DownloadStatus.Probing or Models.DownloadStatus.Assembling);
                var nicCount = _manager.NetworkManager.GetAdapters().Count(a => a.IsOperational && a.IsSelected);

                await WriteJsonAsync(resp, 200, new
                {
                    ok = true,
                    app = "AR_DL",
                    version = "1.0.0",
                    port = BridgePort,
                    activeDownloads = activeCount,
                    activeNics = nicCount
                }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path == "/api/focus")
            {
                FocusRequested?.Invoke();
                await WriteJsonAsync(resp, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path == "/api/download")
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                var payload = JsonSerializer.Deserialize<ExtensionDownloadPayload>(body, JsonOptions);
                if (payload is null || string.IsNullOrWhiteSpace(payload.Url) ||
                    !Uri.TryCreate(payload.Url.Trim(), UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    await WriteJsonAsync(resp, 400, new { ok = false, error = "Invalid download URL." }).ConfigureAwait(false);
                    return;
                }

                payload.Url = payload.Url.Trim();
                DownloadRequested?.Invoke(payload);
                await WriteJsonAsync(resp, 200, new { ok = true, accepted = true }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) && path == "/api/batch")
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                var payload = JsonSerializer.Deserialize<ExtensionBatchPayload>(body, JsonOptions);
                if (payload is null || payload.Urls.Count == 0)
                {
                    await WriteJsonAsync(resp, 400, new { ok = false, error = "No URLs provided." }).ConfigureAwait(false);
                    return;
                }

                BatchRequested?.Invoke(payload);
                await WriteJsonAsync(resp, 200, new { ok = true, count = payload.Urls.Count }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(resp, 404, new { ok = false, error = "Not found" }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(resp, 500, new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static void AddCorsHeaders(HttpListenerRequest req, HttpListenerResponse resp)
    {
        string? origin = req.Headers["Origin"];
        if (!string.IsNullOrWhiteSpace(origin) &&
            (origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
             origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase) ||
             origin.StartsWith("edge-extension://", StringComparison.OrdinalIgnoreCase)))
        {
            resp.AddHeader("Access-Control-Allow-Origin", origin);
        }
        else
        {
            resp.AddHeader("Access-Control-Allow-Origin", "*");
        }

        resp.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
        resp.AddHeader("Access-Control-Allow-Headers", "Content-Type, X-AR-DL-Client");
        resp.AddHeader("Access-Control-Allow-Private-Network", "true");
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
    }

    /// <summary>
    /// Registers HKCU\Software\Classes\ardl so Chrome/Firefox extensions can launch AR_DL
    /// on demand via ardl://open or ardl://download without requiring Administrator privileges.
    /// </summary>
    public static bool RegisterUrlProtocol()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return false;

            using var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ardl");
            root.SetValue(string.Empty, "URL:AR_DL Download Manager Protocol");
            root.SetValue("URL Protocol", string.Empty);

            using var iconKey = root.CreateSubKey("DefaultIcon");
            iconKey.SetValue(string.Empty, $"\"{exePath}\",0");

            using var cmdKey = root.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Checks if an existing AR_DL instance is already listening on 127.0.0.1:47892 and forwards
    /// a protocol/CLI invocation to it so a duplicate window is never opened.
    /// </summary>
    public static async Task<bool> TryForwardToRunningInstanceAsync(string? protocolArg)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(900) };
            var ping = await client.GetAsync($"{BridgeBaseUrl}/api/ping").ConfigureAwait(false);
            if (!ping.IsSuccessStatusCode)
                return false;

            var payload = TryParseProtocolUri(protocolArg);
            if (payload is not null)
            {
                string json = JsonSerializer.Serialize(payload, JsonOptions);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                await client.PostAsync($"{BridgeBaseUrl}/api/download", content).ConfigureAwait(false);
            }
            else
            {
                await client.PostAsync($"{BridgeBaseUrl}/api/focus", new StringContent("{}", Encoding.UTF8, "application/json"))
                    .ConfigureAwait(false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static ExtensionDownloadPayload? TryParseProtocolUri(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg) || !arg.StartsWith("ardl://", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var uri = new Uri(arg);
            if (!uri.Host.Equals("download", StringComparison.OrdinalIgnoreCase))
                return null;

            string query = uri.Query.TrimStart('?');
            var pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pairs)
            {
                int eq = p.IndexOf('=');
                if (eq > 0)
                {
                    dict[Uri.UnescapeDataString(p[..eq])] = Uri.UnescapeDataString(p[(eq + 1)..]);
                }
            }

            if (!dict.TryGetValue("url", out var dlUrl) || string.IsNullOrWhiteSpace(dlUrl))
                return null;

            return new ExtensionDownloadPayload
            {
                Url = dlUrl,
                FileName = dict.GetValueOrDefault("filename"),
                Referer = dict.GetValueOrDefault("referer"),
                InstantStart = dict.TryGetValue("instant", out var inst) && inst == "1"
            };
        }
        catch
        {
            return null;
        }
    }

    public static string? ResolveExtensionsFolder(string browserSubfolder)
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "BrowserExtensions", browserSubfolder),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "BrowserExtensions", browserSubfolder)),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "BrowserExtensions", browserSubfolder))
        ];

        return candidates.FirstOrDefault(Directory.Exists);
    }

    public static void OpenExtensionsFolderInExplorer(string browserSubfolder)
    {
        string? dir = ResolveExtensionsFolder(browserSubfolder);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsListening = false;
        _cts.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _cts.Dispose();
    }
}
