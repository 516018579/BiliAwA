using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace BiliAwA.Core;

/// <summary>
/// Proxies Bilibili media through loopback so the UI can play it: Bilibili's
/// CDNs require a Bilibili Referer, and DASH needs byte-range requests plus CORS.
/// Mirrors BiliGo's internal/app/media.go.
/// </summary>
public sealed class MediaServer : IDisposable
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/133.0.0.0 Safari/537.36";

    private const string RefererMain = "https://www.bilibili.com/";
    private const string RefererLive = "https://live.bilibili.com/";

    private static readonly Regex UriAttr = new("URI=\"([^\"]+)\"", RegexOptions.Compiled);
    private readonly HttpClient _hc;
    private readonly HttpClient _stream;

    private readonly object _mu = new();
    private readonly Dictionary<string, string> _mpds = new();
    private readonly Dictionary<string, string> _hlss = new();
    private readonly List<string> _order = new();
    private const int MaxProxyUrls = 4096;
    // Give each range request enough time to notice a dead mirror, but do not retry forever.
    private static readonly TimeSpan ProxyResponseTimeout = TimeSpan.FromSeconds(8);
    private readonly Dictionary<string, string> _proxyUrls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _proxyCandidates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _proxyPreferred = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _proxyIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _proxyOrder = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public string Base { get; }

    /// <summary>
    /// Optional provider for the bundled player document. The desktop host registers it
    /// so Windows WebView2 can load the player from a real loopback HTTP origin.
    /// </summary>
    public Func<string>? PlayerPage { get; set; }

    public MediaServer()
    {
        var port = FindFreePort();
        Base = $"http://127.0.0.1:{port}";

        _hc = new HttpClient(new HttpClientHandler { UseProxy = true, Proxy = NetworkProxy.Shared })
        {
            Timeout = TimeSpan.FromSeconds(45),
        };
        // Live media never ends on its own: a client timeout would cut FLV streams.
        _stream = new HttpClient(new HttpClientHandler { UseProxy = true, Proxy = NetworkProxy.Shared })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private static int FindFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        finally
        {
            l.Stop();
        }
    }

    public void Start()
    {
        if (_listener is not null) return;

        var listener = new HttpListener();
        listener.Prefixes.Add(Base + "/");
        listener.Start();
        _listener = listener;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(ctx).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[media] {ctx.Request.RawUrl}: {ex.Message}");
                    TryAbort(ctx);
                }
            }, CancellationToken.None);
        }
    }

    private static void TryAbort(HttpListenerContext ctx)
    {
        try
        {
            ctx.Response.Abort();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[media] abort failed: {ex.Message}");
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "";
        if (path == "/player/" || path == "/player")
            await HandlePlayerPageAsync(ctx).ConfigureAwait(false);
        else if (path.StartsWith("/m/", StringComparison.Ordinal))
            await HandleProxyAsync(ctx).ConfigureAwait(false);
        else if (path.StartsWith("/hls/", StringComparison.Ordinal))
            await HandleHlsAsync(ctx).ConfigureAwait(false);
        else if (path.StartsWith("/mpd/", StringComparison.Ordinal))
            await HandleMpdAsync(ctx).ConfigureAwait(false);
        else if (path.StartsWith("/i/", StringComparison.Ordinal))
            await HandleImageAsync(ctx).ConfigureAwait(false);
        else if (path.StartsWith("/p/", StringComparison.Ordinal))
            await HandleLocalAsync(ctx).ConfigureAwait(false);
        else
            Simple(ctx, 404, "not found");
    }

    private static void Simple(HttpListenerContext ctx, int status, string message)
    {
        try
        {
            var body = Encoding.UTF8.GetBytes(message + "\n");
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.ContentLength64 = body.Length;
            ctx.Response.OutputStream.Write(body, 0, body.Length);
            ctx.Response.OutputStream.Close();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[media] simple response failed: {ex.Message}");
            TryAbort(ctx);
        }
    }

    // -----------------------------------------------------------------------
    // URL helpers
    // -----------------------------------------------------------------------

    /// <summary>Registers a media URL and its CDN backup URLs behind one loopback address.</summary>
    public string Proxy(string raw, IEnumerable<string>? backups = null)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        // Bilibili's signed CDN URLs can exceed 1000 characters. Embedding them
        // (even base64-encoded) in the loopback URL makes it longer than HTTP.sys
        // accepts, so keep the upstream URL server-side behind a short opaque id.
        lock (_mu)
        {
            if (_proxyIds.TryGetValue(raw, out var existing))
            {
                if (backups is not null && _proxyCandidates.TryGetValue(existing, out var known))
                    AddProxyBackups(known, backups);
                return Base + "/m/" + existing;
            }
            var id = Guid.NewGuid().ToString("N");
            _proxyUrls[id] = raw;
            var candidates = new List<string> { raw };
            if (backups is not null) AddProxyBackups(candidates, backups);
            _proxyCandidates[id] = candidates;
            _proxyPreferred[id] = 0;
            _proxyIds[raw] = id;
            _proxyOrder.Enqueue(id);
            while (_proxyOrder.Count > MaxProxyUrls)
            {
                var oldest = _proxyOrder.Dequeue();
                if (_proxyUrls.Remove(oldest, out var stale)) _proxyIds.Remove(stale);
                _proxyCandidates.Remove(oldest);
                _proxyPreferred.Remove(oldest);
            }
            return Base + "/m/" + id;
        }
    }

    private static void AddProxyBackups(List<string> candidates, IEnumerable<string> backups)
    {
        foreach (var backup in backups)
        {
            if (candidates.Count >= 16) break;
            if (string.IsNullOrWhiteSpace(backup) || candidates.Contains(backup, StringComparer.Ordinal)) continue;
            if (!Uri.TryCreate(backup, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) continue;
            candidates.Add(backup);
        }
    }

    public string Image(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        // Some callers hand over an image URL that is already proxied by this server
        // (e.g. storyboards proxied by BiliService and proxied again when serialized).
        // Wrapping it again would make the proxy fetch itself forever.
        if (raw.StartsWith(Base + "/i/", StringComparison.Ordinal)) return raw;
        return Base + "/i/" + Base64UrlEncode(raw);
    }

    /// <summary>
    /// Returns a loopback URL for a file the app generated (login QR code). The UI can only load
    /// images over http, and only files inside the app's own cache directory are served.
    /// </summary>
    public string Local(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return "";
        return Base + "/p/" + Base64UrlEncode(Path.GetFullPath(filePath));
    }

    /// <summary>
    /// Registers an HLS playlist and returns a short loopback URL. The upstream
    /// playlist URL can be over a thousand characters long, and WebKit's native
    /// HLS loader fails to parse such a URL, so it is stored server-side.
    /// </summary>
    public string ProxyHls(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var id = "h" + DateTime.UtcNow.Ticks;
        lock (_mu)
        {
            _hlss[id] = raw;
        }
        return Base + "/hls/" + id + "/index.m3u8";
    }

    internal static string Base64UrlEncode(string raw)
        => System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(raw));

    private static string? Base64UrlDecode(string enc)
    {
        try
        {
            return Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(enc));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // /i/ images
    // -----------------------------------------------------------------------

    private async Task HandleImageAsync(HttpListenerContext ctx)
    {
        var enc = StripPrefix(ctx.Request.Url!.AbsolutePath, "/i/");
        var raw = Base64UrlDecode(enc);
        if (string.IsNullOrEmpty(raw))
        {
            Simple(ctx, 400, "bad url");
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, raw);
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        req.Headers.TryAddWithoutValidation("Referer", RefererMain);
        var inm = ctx.Request.Headers["If-None-Match"];
        if (!string.IsNullOrEmpty(inm)) req.Headers.TryAddWithoutValidation("If-None-Match", inm);

        HttpResponseMessage resp;
        try
        {
            resp = await _hc.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Simple(ctx, 502, "upstream error");
            return;
        }

        using (resp)
        {
            ctx.Response.StatusCode = (int)resp.StatusCode;
            CopyHeader(ctx, resp, "Content-Type");
            if (resp.Content.Headers.ContentLength is { } len) ctx.Response.ContentLength64 = len;
            CopyHeader(ctx, resp, "Last-Modified");
            CopyHeader(ctx, resp, "ETag");
            ctx.Response.Headers["Cache-Control"] = "public, max-age=604800, immutable";
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";

            if (ctx.Request.HttpMethod == "HEAD")
            {
                ctx.Response.OutputStream.Close();
                return;
            }

            ctx.Response.SendChunked = true;
            await using var body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await body.CopyToAsync(ctx.Response.OutputStream).ConfigureAwait(false);
            ctx.Response.OutputStream.Close();
        }
    }

    // -----------------------------------------------------------------------
    // /p/ generated files
    // -----------------------------------------------------------------------

    private async Task HandlePlayerPageAsync(HttpListenerContext ctx)
    {
        var method = ctx.Request.HttpMethod;
        if (method != "GET" && method != "HEAD")
        {
            Simple(ctx, 405, "method not allowed");
            return;
        }

        var page = PlayerPage?.Invoke();
        if (string.IsNullOrEmpty(page))
        {
            Simple(ctx, 404, "player unavailable");
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(page);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.ContentLength64 = bytes.Length;
        if (method != "HEAD")
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.OutputStream.Close();
    }

    private async Task HandleLocalAsync(HttpListenerContext ctx)
    {
        var enc = StripPrefix(ctx.Request.Url!.AbsolutePath, "/p/");
        var raw = Base64UrlDecode(enc);
        if (string.IsNullOrEmpty(raw))
        {
            Simple(ctx, 400, "bad path");
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(raw);
        }
        catch (Exception)
        {
            Simple(ctx, 400, "bad path");
            return;
        }

        // Only the app's own scratch directory is exposed, never the rest of the filesystem.
        var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "BiliAwA")) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(allowed, StringComparison.Ordinal) || !File.Exists(full))
        {
            Simple(ctx, 404, "not found");
            return;
        }

        var bytes = await File.ReadAllBytesAsync(full).ConfigureAwait(false);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = full.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "application/octet-stream";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Response.ContentLength64 = bytes.Length;
        if (ctx.Request.HttpMethod != "HEAD")
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.OutputStream.Close();
    }

    // -----------------------------------------------------------------------
    // /m/ media
    // -----------------------------------------------------------------------

    private static string RefererFor(string raw)
        => raw.Contains("/live-bvc/", StringComparison.Ordinal) ||
           raw.Contains("/live/", StringComparison.Ordinal) ||
           raw.Contains("live.bilivideo", StringComparison.Ordinal)
            ? RefererLive
            : RefererMain;

    private async Task HandleProxyAsync(HttpListenerContext ctx)
    {
        if (ctx.Request.HttpMethod == "OPTIONS")
        {
            ctx.Response.StatusCode = 204;
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Range, Content-Type";
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
            ctx.Response.Headers["Access-Control-Max-Age"] = "86400";
            ctx.Response.OutputStream.Close();
            return;
        }

        var id = StripPrefix(ctx.Request.Url!.AbsolutePath, "/m/");
        string[] candidates;
        int preferred;
        lock (_mu)
        {
            if (!_proxyUrls.ContainsKey(id))
            {
                candidates = Array.Empty<string>();
                preferred = 0;
            }
            else
            {
                candidates = _proxyCandidates.TryGetValue(id, out var known) ? known.ToArray() : new[] { _proxyUrls[id] };
                preferred = _proxyPreferred.GetValueOrDefault(id, 0);
            }
        }
        if (candidates.Length == 0)
        {
            Simple(ctx, 404, "not found");
            return;
        }
        if (preferred < 0 || preferred >= candidates.Length) preferred = 0;

        var method = ctx.Request.HttpMethod == "HEAD" ? HttpMethod.Head : HttpMethod.Get;
        var range = ctx.Request.Headers["Range"];
        var ifRange = ctx.Request.Headers["If-Range"];

        // A signed response can list PCDN nodes or mirrors that are unreachable from this
        // network. Keep the range request identical and fail over to the next CDN candidate
        // before sending any bytes to the player. Remember the working mirror for later ranges.
        HttpResponseMessage? resp = null;
        var chosenIndex = preferred;
        for (var attempt = 0; attempt < candidates.Length; attempt++)
        {
            var index = (preferred + attempt) % candidates.Length;
            var rawUrl = candidates[index];
            using var req = new HttpRequestMessage(method, rawUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            req.Headers.TryAddWithoutValidation("Referer", RefererFor(rawUrl));
            req.Headers.TryAddWithoutValidation("Origin", "https://www.bilibili.com");
            if (!string.IsNullOrEmpty(range)) req.Headers.TryAddWithoutValidation("Range", range);
            if (!string.IsNullOrEmpty(ifRange)) req.Headers.TryAddWithoutValidation("If-Range", ifRange);
            using var headerTimeout = new CancellationTokenSource(ProxyResponseTimeout);
            try
            {
                var attemptResp = await _stream.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token).ConfigureAwait(false);
                if (ShouldTryBackup(attemptResp.StatusCode))
                {
                    attemptResp.Dispose();
                    AdvanceProxyPreference(id, index);
                    continue;
                }
                resp = attemptResp;
                chosenIndex = index;
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                AdvanceProxyPreference(id, index);
            }
        }
        if (resp is null)
        {
            Simple(ctx, 502, "upstream error");
            return;
        }
        lock (_mu)
        {
            if (_proxyUrls.ContainsKey(id)) _proxyPreferred[id] = chosenIndex;
        }

        using (resp)
        {
            ctx.Response.StatusCode = (int)resp.StatusCode;
            CopyHeader(ctx, resp, "Content-Type");
            if (resp.Content.Headers.ContentLength is { } len) ctx.Response.ContentLength64 = len;
            CopyHeader(ctx, resp, "Content-Range");
            CopyHeader(ctx, resp, "Accept-Ranges");
            CopyHeader(ctx, resp, "Last-Modified");
            CopyHeader(ctx, resp, "ETag");
            CopyHeader(ctx, resp, "Cache-Control");
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Range, Content-Type";
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
            ctx.Response.Headers["Access-Control-Expose-Headers"] = "Content-Range, Content-Length, Accept-Ranges";

            if (method == HttpMethod.Head)
            {
                ctx.Response.OutputStream.Close();
                return;
            }

            ctx.Response.SendChunked = ctx.Response.ContentLength64 <= 0;
            var buffer = new byte[128 << 10];
            await using var body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            while (true)
            {
                int n;
                try
                {
                    n = await body.ReadAsync(buffer).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    AdvanceProxyPreference(id, chosenIndex);
                    return;
                }
                if (n <= 0) break;
                try
                {
                    await ctx.Response.OutputStream.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
                    await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
            }
            ctx.Response.OutputStream.Close();
        }
    }

    private static bool ShouldTryBackup(HttpStatusCode status)
    {
        var code = (int)status;
        return code is 403 or 404 or 408 or 425 or 429 || code >= 500;
    }

    private void AdvanceProxyPreference(string id, int failedIndex)
    {
        lock (_mu)
        {
            if (_proxyCandidates.TryGetValue(id, out var candidates) && candidates.Count > 1
                && _proxyPreferred.TryGetValue(id, out var current) && current == failedIndex)
                _proxyPreferred[id] = (failedIndex + 1) % candidates.Count;
        }
    }

    // -----------------------------------------------------------------------
    // /hls/ playlists
    // -----------------------------------------------------------------------

    private async Task HandleHlsAsync(HttpListenerContext ctx)
    {
        var id = StripSuffix(StripPrefix(ctx.Request.Url!.AbsolutePath, "/hls/"), "/index.m3u8");
        string? raw;
        lock (_mu) _hlss.TryGetValue(id, out raw);
        if (string.IsNullOrEmpty(raw))
        {
            Simple(ctx, 404, "unknown playlist");
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, raw);
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        req.Headers.TryAddWithoutValidation("Referer", RefererLive);

        HttpResponseMessage resp;
        try
        {
            resp = await _hc.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Simple(ctx, 502, "upstream error");
            return;
        }

        using (resp)
        {
            if ((int)resp.StatusCode >= 400)
            {
                Simple(ctx, (int)resp.StatusCode, "upstream error");
                return;
            }

            string body;
            await using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
            await using (var limited = new MemoryStream())
            {
                var buf = new byte[64 << 10];
                var total = 0;
                while (total < (8 << 20))
                {
                    var n = await stream.ReadAsync(buf).ConfigureAwait(false);
                    if (n <= 0) break;
                    limited.Write(buf, 0, n);
                    total += n;
                }
                body = Encoding.UTF8.GetString(limited.ToArray());
            }

            var play = RewritePlaylist(raw, body);
            var payload = Encoding.UTF8.GetBytes(play);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/vnd.apple.mpegurl";
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = payload.Length;
            if (ctx.Request.HttpMethod != "HEAD")
                await ctx.Response.OutputStream.WriteAsync(payload).ConfigureAwait(false);
            ctx.Response.OutputStream.Close();
        }
    }

    /// <summary>Rewrites every URI in an HLS playlist to a loopback URL.</summary>
    internal string RewritePlaylist(string baseUrl, string body)
    {
        var baseUri = new Uri(baseUrl);
        var lines = body.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith('#'))
            {
                lines[i] = UriAttr.Replace(trimmed, m =>
                {
                    var raw = m.Groups[1].Value;
                    return ResolveAndProxy(baseUri, raw) is { } proxied ? "URI=\"" + proxied + "\"" : m.Value;
                });
                continue;
            }

            lines[i] = ResolveAndProxy(baseUri, trimmed) ?? lines[i];
        }
        return string.Join("\n", lines);
    }

    private string? ResolveAndProxy(Uri baseUri, string raw)
    {
        if (!Uri.TryCreate(baseUri, raw, out var u)) return null;
        return Proxy(u.ToString());
    }

    // -----------------------------------------------------------------------
    // /mpd/ manifests
    // -----------------------------------------------------------------------

    private async Task HandleMpdAsync(HttpListenerContext ctx)
    {
        var id = StripSuffix(StripPrefix(ctx.Request.Url!.AbsolutePath, "/mpd/"), ".mpd");
        string? body;
        lock (_mu) _mpds.TryGetValue(id, out body);
        if (body is null)
        {
            Simple(ctx, 404, "not found");
            return;
        }

        var payload = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "application/dash+xml";
        ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Response.ContentLength64 = payload.Length;
        if (ctx.Request.HttpMethod != "HEAD")
            await ctx.Response.OutputStream.WriteAsync(payload).ConfigureAwait(false);
        ctx.Response.OutputStream.Close();
    }

    /// <summary>Stores an MPD document and returns its loopback URL.</summary>
    public string RegisterMpd(string xml)
    {
        var id = DateTime.UtcNow.Ticks.ToString();
        lock (_mu)
        {
            _mpds[id] = xml;
            _order.Add(id);
            while (_order.Count > 12)
            {
                _mpds.Remove(_order[0]);
                _order.RemoveAt(0);
            }
        }
        return Base + "/mpd/" + id + ".mpd";
    }

    /// <summary>Renders a DASH manifest for the selected video and audio track.</summary>
    public string BuildMpd(PlayUrlData data, DashStream video, DashStream audio)
    {
        var sb = new StringBuilder();
        var dur = data.Duration;
        if (data.Dash is not null && data.Dash.Duration > 0) dur = data.Dash.Duration;

        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n")
          .Append("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" ")
          .Append("xsi:schemaLocation=\"urn:mpeg:dash:schema:mpd:2011 DASH-MPD.xsd\" ")
          .Append("profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\" type=\"static\" ")
          .Append($"mediaPresentationDuration=\"PT{dur.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}S\" ")
          .Append("minBufferTime=\"PT1.5S\">\n")
          .Append("  <Period id=\"0\" start=\"PT0S\">\n");

        if (video.BaseUrl.Length > 0)
        {
            var mime = video.MimeType.Length > 0 ? video.MimeType : "video/mp4";
            sb.Append($"    <AdaptationSet id=\"1\" contentType=\"video\" mimeType=\"{mime}\" segmentAlignment=\"true\" startWithSAP=\"{MaxSap(video.StartWithSap)}\" maxWidth=\"{video.Width}\" maxHeight=\"{video.Height}\" par=\"16:9\">\n")
              .Append($"      <Representation id=\"v\" codecs=\"{video.Codecs}\" bandwidth=\"{video.Bandwidth}\" width=\"{video.Width}\" height=\"{video.Height}\" frameRate=\"{FrameRate(video.FrameRate)}\">\n")
              .Append($"        <BaseURL>{XmlEscape(Proxy(video.BaseUrl))}</BaseURL>\n")
              .Append($"        {SegmentBase(video.InitRange, video.IndexRange)}\n")
              .Append("      </Representation>\n")
              .Append("    </AdaptationSet>\n");
        }

        if (audio.BaseUrl.Length > 0)
        {
            var mime = audio.MimeType.Length > 0 ? audio.MimeType : "audio/mp4";
            var lang = audio.Id is 30216 or 30232 or 30280 ? "zh" : "und";
            sb.Append($"    <AdaptationSet id=\"2\" contentType=\"audio\" mimeType=\"{mime}\" segmentAlignment=\"true\" startWithSAP=\"1\" lang=\"{lang}\">\n")
              .Append($"      <Representation id=\"a\" codecs=\"{audio.Codecs}\" bandwidth=\"{audio.Bandwidth}\" audioSamplingRate=\"48000\">\n")
              .Append($"        <BaseURL>{XmlEscape(Proxy(audio.BaseUrl))}</BaseURL>\n")
              .Append($"        {SegmentBase(audio.InitRange, audio.IndexRange)}\n")
              .Append("      </Representation>\n")
              .Append("    </AdaptationSet>\n");
        }

        sb.Append("  </Period>\n</MPD>\n");
        return RegisterMpd(sb.ToString());
    }

    private static long MaxSap(long v) => v <= 0 ? 1 : v;

    private static string FrameRate(string fr)
    {
        if (fr.Length == 0) return "30";
        var i = fr.IndexOf('/');
        return i > 0 ? fr[..i] : fr;
    }

    private static string SegmentBase(string initRange, string indexRange)
        => indexRange.Length == 0 || initRange.Length == 0
            ? ""
            : $"<SegmentBase indexRange=\"{indexRange}\"><Initialization range=\"{initRange}\"/></SegmentBase>";

    private static string XmlEscape(string s)
        => s.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    // -----------------------------------------------------------------------
    // plumbing
    // -----------------------------------------------------------------------

    private static string StripPrefix(string s, string prefix)
        => s.StartsWith(prefix, StringComparison.Ordinal) ? s[prefix.Length..] : s;

    private static string StripSuffix(string s, string suffix)
        => s.EndsWith(suffix, StringComparison.Ordinal) ? s[..^suffix.Length] : s;

    private static void CopyHeader(HttpListenerContext ctx, HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var values))
        {
            ctx.Response.Headers[name] = string.Join(", ", values);
            return;
        }
        if (resp.Content.Headers.TryGetValues(name, out var contentValues))
            ctx.Response.Headers[name] = string.Join(", ", contentValues);
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[media] cancel failed: {ex.Message}");
        }
        try
        {
            _listener?.Stop();
            _listener?.Close();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[media] close failed: {ex.Message}");
        }
        _listener = null;
        _hc.Dispose();
        _stream.Dispose();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[media] loop wait failed: {ex.Message}");
        }
    }
}
