using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BiliAwA.Core;

/// <summary>
/// Bilibili web API client with a persisted cookie jar, WBI request signing and
/// the same headers/referers/JSON handling as BiliGo.
/// </summary>
public partial class BiliClient : IDisposable
{
    internal const string RefererMain = "https://www.bilibili.com";
    internal const string RefererLive = "https://live.bilibili.com";

    /// <summary>
    /// The wbi search endpoints only answer with real results when the Referer is the
    /// search page; with the plain site referer Bilibili returns a v_voucher payload.
    /// </summary>
    internal const string RefererSearch = "https://search.bilibili.com";
    internal const string UserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/133.0.0.0 Safari/537.36";

    private static readonly int[] MixinKeyEncTab =
    {
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49,
        33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40,
        61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11,
        36, 20, 34, 44, 52,
    };

    private readonly HttpClient _http;
    private readonly object _mu = new();
    private Dictionary<string, string> _cookies = new();
    private readonly string _jarPath;

    private readonly object _wbiMu = new();
    private string _wbiImg = "";
    private string _wbiSub = "";
    private DateTime _wbiAt = DateTime.MinValue;

    private readonly object _chMu = new();
    private List<Channel>? _chCache;

    private readonly object _devMu = new();
    private string _devId = "";

    private readonly object _buvidMu = new();
    private Task? _buvidTask;

    private readonly JsonDocumentOptions _docOptions = new() { AllowTrailingCommas = true };

    public BiliClient(string dir)
    {
        DataDir = dir;
        Directory.CreateDirectory(dir);
        _jarPath = Path.Combine(dir, "cookies.json");
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            Proxy = NetworkProxy.Shared,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        LoadCookies();
    }

    public string DataDir { get; }

    // -----------------------------------------------------------------------
    // Cookie jar
    // -----------------------------------------------------------------------

    public Dictionary<string, string> Cookies()
    {
        lock (_mu) return new Dictionary<string, string>(_cookies);
    }

    public string CookieValue(string name)
    {
        lock (_mu) return _cookies.TryGetValue(name, out var v) ? v : "";
    }

    /// <summary>
    /// Browser-session markers that the web page sets but a desktop API client must
    /// not replay: sending them makes /x/web-interface/wbi/* answer code 0 with only
    /// a v_voucher instead of real data (search, playurl).
    /// </summary>
    private static readonly HashSet<string> IgnoredCookies = new(StringComparer.OrdinalIgnoreCase)
    {
        "b_nut", "sid", "buvid_fp", "buvid_fp_plain", "buvid_s1", "_uuid", "b_lsid",
        "CURRENT_FNVAL", "b_source", "b_lsid",
    };

    private static bool IsIgnoredCookie(string name) => IgnoredCookies.Contains(name);

    public void SetCookies(IEnumerable<KeyValuePair<string, string>> kv)
    {
        lock (_mu)
        {
            foreach (var pair in kv)
            {
                if (pair.Key.Length == 0 || IsIgnoredCookie(pair.Key) || pair.Value.Length == 0) continue;
                _cookies[pair.Key] = pair.Value;
            }
        }
        SaveCookies();
    }

    public void Logout()
    {
        lock (_mu)
        {
            foreach (var k in new[] { "SESSDATA", "bili_jct", "DedeUserID", "DedeUserID__ckMd5", "sid" })
                _cookies.Remove(k);
        }
        SaveCookies();
    }

    private void LoadCookies()
    {
        try
        {
            if (!File.Exists(_jarPath)) return;
            var dict = JsonSerializer.Deserialize(File.ReadAllText(_jarPath), AppJsonContext.Default.DictionaryStringString);
            if (dict is null) return;
            var dirty = false;
            foreach (var key in dict.Keys.ToList())
            {
                if (!IsIgnoredCookie(key)) continue;
                dict.Remove(key);
                dirty = true;
            }
            _cookies = dict;
            if (dirty) SaveCookies();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bili] load cookies failed: {ex.Message}");
        }
    }

    private void SaveCookies()
    {
        try
        {
            Dictionary<string, string> copy;
            lock (_mu) copy = new Dictionary<string, string>(_cookies);
            File.WriteAllText(_jarPath, JsonSerializer.Serialize(copy, AppJsonContext.Default.DictionaryStringString));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bili] save cookies failed: {ex.Message}");
        }
    }

    private string CookieHeader()
    {
        lock (_mu)
        {
            var keys = _cookies.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            return string.Join("; ", keys.Select(k => k + "=" + _cookies[k]));
        }
    }

    private void CaptureCookies(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return;
        var changed = false;
        lock (_mu)
        {
            foreach (var raw in values)
            {
                var first = raw.Split(';')[0];
                var eq = first.IndexOf('=');
                if (eq <= 0) continue;
                var name = first[..eq].Trim();
                var value = first[(eq + 1)..].Trim();
                if (name.Length == 0 || IsIgnoredCookie(name)) continue;
                var lower = raw.ToLowerInvariant();
                if (lower.Contains("max-age=0")) continue;
                if (_cookies.TryGetValue(name, out var old) && old == value) continue;
                _cookies[name] = value;
                changed = true;
            }
        }
        if (changed) SaveCookies();
    }

    private Task EnsureBuvidAsync(CancellationToken ct)
    {
        lock (_buvidMu)
        {
            if (_buvidTask is null)
            {
                bool has;
                lock (_mu) has = _cookies.TryGetValue("buvid3", out var b3) && b3.Length > 0;
                // The placeholder breaks the SendAsync -> EnsureBuvid -> SendAsync
                // recursion: FetchBuvidAsync starts running before the real task is
                // assigned, and its own request must not fetch buvid again.
                _buvidTask = Task.CompletedTask;
                _buvidTask = has ? ActivateOnceAsync(ct) : FetchBuvidAsync(ct);
            }
            return _buvidTask;
        }
    }

    private bool _buvidActivated;

    /// <summary>
    /// A buvid stored from a previous run may never have been "activated" by a page
    /// hit, in which case the wbi playurl endpoint degrades to a v_voucher response.
    /// Do it once per process before the first real request.
    /// </summary>
    private Task ActivateOnceAsync(CancellationToken ct)
    {
        if (_buvidActivated) return Task.CompletedTask;
        _buvidActivated = true;
        return ActivateBuvidAsync(ct);
    }

    private async Task FetchBuvidAsync(CancellationToken ct)
    {
        try
        {
            var bytes = await SendAsync(HttpMethod.Get, "https://api.bilibili.com/x/frontend/finger/spi",
                null, null, RefererMain, ct, 1 << 20, null, ensureBuvid: false).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes, _docOptions);
            var root = (JsonElement?)doc.RootElement;
            var data = root.Prop("data");
            var b3 = data.Str("b_3");
            var b4 = data.Str("b_4");
            if (b3.Length > 0)
            {
                SetCookies(new Dictionary<string, string> { ["buvid3"] = b3, ["buvid4"] = b4 });
                // A freshly minted buvid only counts after a page hit: without this
                // "activation" the wbi playurl endpoint answers code 0 with just a
                // v_voucher instead of the stream list.
                await ActivateBuvidAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bili] fetch buvid failed: {ex.Message}");
        }
    }

    /// <summary>Hit the site once so the freshly minted buvid becomes valid.</summary>
    private async Task ActivateBuvidAsync(CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Get, "https://www.bilibili.com/",
                null, null, RefererMain, ct, 1 << 20, null, ensureBuvid: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bili] buvid activation failed: {ex.Message}");
        }
    }

    /// <summary>Device id for private messages, persisted like BiliGo.</summary>
    public string DeviceId()
    {
        lock (_devMu)
        {
            if (_devId.Length > 0) return _devId;
            var path = Path.Combine(DataDir, "dev_id");
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path).Trim();
                    if (text.Length > 0)
                    {
                        _devId = text;
                        return _devId;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[bili] read dev_id failed: {ex.Message}");
            }

            string id;
            try
            {
                id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            }
            catch
            {
                id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString("x");
            }
            try
            {
                File.WriteAllText(path, id);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[bili] write dev_id failed: {ex.Message}");
            }
            _devId = id;
            return _devId;
        }
    }

    // -----------------------------------------------------------------------
    // Transport
    // -----------------------------------------------------------------------

    internal static string GoEscape(string s)
    {
        var escaped = Uri.EscapeDataString(s);
        if (!escaped.Contains("%20")) return escaped;
        return escaped.Replace("%20", "+");
    }

    internal static string EncodeQuery(IReadOnlyDictionary<string, string> q)
    {
        if (q.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var kv in q.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (sb.Length > 0) sb.Append('&');
            sb.Append(GoEscape(kv.Key)).Append('=').Append(GoEscape(kv.Value));
        }
        return sb.ToString();
    }

    private async Task<byte[]> SendAsync(HttpMethod method, string url, string? body, string? contentType,
        string referer, CancellationToken ct, int limit, IReadOnlyDictionary<string, string>? headers = null,
        bool ensureBuvid = true, bool includeCookies = true, string? userAgent = null)
    {
        if (ensureBuvid) await EnsureBuvidAsync(ct).ConfigureAwait(false);

        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("User-Agent", userAgent ?? UserAgent);
        req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        if (includeCookies)
        {
            var ck = CookieHeader();
            if (ck.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", ck);
        }
        if (headers is not null)
            foreach (var kv in headers)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        if (body is not null)
            req.Content = new StringContent(body, Encoding.UTF8, contentType ?? "application/x-www-form-urlencoded");

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new BiliException(0, "请求超时，请检查网络后重试", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new BiliException(0, "网络请求失败：" + ex.Message, ex);
        }

        using (resp)
        {
            CaptureCookies(resp);
            if ((int)resp.StatusCode >= 400)
                throw new BiliException((int)resp.StatusCode, $"B站接口返回 HTTP {(int)resp.StatusCode}");

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[64 * 1024];
            var total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > limit) throw new BiliException(0, "响应内容过大");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
    }

    private static JsonElement ParseEnvelope(byte[] bytes, bool throwOnError = true, bool resultKey = false)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (Exception ex)
        {
            throw new BiliException(0, "服务器返回了无法解析的数据", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var codeEl) ? (int)J.ParseLong(StringOf(codeEl)) : 0;
            var message = root.TryGetProperty("message", out var msgEl) ? StringOf(msgEl) : "";
            if (code != 0 && throwOnError) throw BiliException.FromEnvelope(code, message);
            if (root.TryGetProperty("data", out var data)) return data.Clone();
            // PGC endpoints (season / playurl) wrap their payload in "result" instead of "data".
            if (resultKey && root.TryGetProperty("result", out var result)) return result.Clone();
            return default;
        }
    }

    private static string StringOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Number => e.GetRawText(),
        _ => "",
    };

    /// <summary>GET an API endpoint and return its envelope data.</summary>
    public async Task<JsonElement> GetAsync(string url, Dictionary<string, string>? query, string? referer,
        CancellationToken ct = default)
    {
        if (query is { Count: > 0 })
        {
            var q = EncodeQuery(query);
            url += (url.Contains('?') ? "&" : "?") + q;
        }
        var bytes = await SendAsync(HttpMethod.Get, url, null, null, referer ?? RefererMain, ct, 32 << 20)
            .ConfigureAwait(false);
        return ParseEnvelope(bytes);
    }

    /// <summary>GET an API endpoint whose payload lives in "result" (PGC season / playurl).</summary>
    public async Task<JsonElement> GetResultAsync(string url, Dictionary<string, string>? query, string? referer,
        CancellationToken ct = default)
    {
        if (query is { Count: > 0 })
        {
            var q = EncodeQuery(query);
            url += (url.Contains('?') ? "&" : "?") + q;
        }
        var bytes = await SendAsync(HttpMethod.Get, url, null, null, referer ?? RefererMain, ct, 32 << 20)
            .ConfigureAwait(false);
        return ParseEnvelope(bytes, true, true);
    }

    /// <summary>Form POST and return its envelope data (usually empty).</summary>
    public async Task<JsonElement> PostFormAsync(string url, Dictionary<string, string> form, string? referer,
        CancellationToken ct = default)
    {
        var bytes = await SendAsync(HttpMethod.Post, url, EncodeQuery(form), "application/x-www-form-urlencoded",
            referer ?? RefererMain, ct, 32 << 20).ConfigureAwait(false);
        return ParseEnvelope(bytes);
    }

    /// <summary>Uploads one file as multipart/form-data (used by private-message pictures).</summary>
    internal async Task<JsonElement> PostFileAsync(string url, Dictionary<string, string> fields,
        string fileField, string fileName, string mime, byte[] data, string referer, CancellationToken ct = default)
    {
        await EnsureBuvidAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        req.Headers.TryAddWithoutValidation("Origin", "https://www.bilibili.com");
        var ck = CookieHeader();
        if (ck.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", ck);
        var form = new MultipartFormDataContent();
        foreach (var kv in fields) form.Add(new StringContent(kv.Value, Encoding.UTF8), kv.Key);
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(file, fileField, fileName);
        req.Content = form;
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw new BiliException(0, "图片上传超时，请检查网络后重试", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new BiliException(0, "图片上传失败：" + ex.Message, ex);
        }
        using (resp)
        {
            CaptureCookies(resp);
            if ((int)resp.StatusCode >= 400)
                throw new BiliException((int)resp.StatusCode, $"图片上传失败：HTTP {(int)resp.StatusCode}");
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length > 4 << 20) throw new BiliException(0, "图片上传结果异常");
            return ParseEnvelope(bytes);
        }
    }

    /// <summary>JSON POST, used by the dynamic endpoints.</summary>
    public async Task PostJsonAsync(string url, JsonObject payload, string? referer, CancellationToken ct = default)
    {
        var json = payload.ToJsonString();
        var bytes = await SendAsync(HttpMethod.Post, url, json, "application/json", referer ?? RefererMain, ct, 1 << 20)
            .ConfigureAwait(false);
        ParseEnvelope(bytes);
    }

    /// <summary>JSON POST that also returns the envelope data (dynamic reserve updates).</summary>
    public async Task<JsonElement> PostJsonDataAsync(string url, JsonObject payload, string? referer,
        CancellationToken ct = default)
    {
        var json = payload.ToJsonString();
        var bytes = await SendAsync(HttpMethod.Post, url, json, "application/json", referer ?? RefererMain, ct, 1 << 20)
            .ConfigureAwait(false);
        return ParseEnvelope(bytes);
    }

    /// <summary>Raw GET (no envelope parsing), for .so / XML endpoints.</summary>
    public async Task<byte[]> RawGetAsync(string url, string? referer, CancellationToken ct = default,
        Dictionary<string, string>? headers = null)
    {
        return await SendAsync(HttpMethod.Get, url, null, null, referer ?? RefererMain, ct, 32 << 20, headers)
            .ConfigureAwait(false);
    }

    /// <summary>WBI-signed GET returning envelope data.</summary>
    public async Task<JsonElement> GetWbiAsync(string url, Dictionary<string, string>? query, string? referer,
        CancellationToken ct = default)
    {
        var (img, sub) = await WbiKeysAsync(ct).ConfigureAwait(false);
        var p = query is null ? new Dictionary<string, string>() : new Dictionary<string, string>(query);
        p["wts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signed = SignWbi(p, img, sub);
        var full = url + (url.Contains('?') ? "&" : "?") + signed;
        var bytes = await SendAsync(HttpMethod.Get, full, null, null, referer ?? RefererMain, ct, 32 << 20)
            .ConfigureAwait(false);
        return ParseEnvelope(bytes);
    }

    private async Task<(string Img, string Sub)> WbiKeysAsync(CancellationToken ct)
    {
        lock (_wbiMu)
        {
            if (_wbiImg.Length > 0 && DateTime.UtcNow - _wbiAt < TimeSpan.FromHours(1))
                return (_wbiImg, _wbiSub);
        }

        var bytes = await SendAsync(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/nav",
            null, null, RefererMain, ct, 1 << 20).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(bytes, _docOptions);
        var root = (JsonElement?)doc.RootElement;
        var wbiImg = root.Prop("data").Prop("wbi_img");
        var img = FilenameKey(wbiImg.Str("img_url"));
        var sub = FilenameKey(wbiImg.Str("sub_url"));
        if (img.Length == 0 || sub.Length == 0)
            throw new BiliException(0, "无法获取 WBI 签名密钥，请稍后重试");

        lock (_wbiMu)
        {
            _wbiImg = img;
            _wbiSub = sub;
            _wbiAt = DateTime.UtcNow;
        }
        return (img, sub);
    }

    private static string FilenameKey(string u)
    {
        var i = u.LastIndexOf('/');
        var b = i >= 0 ? u[(i + 1)..] : u;
        var dot = b.IndexOf('.');
        return dot >= 0 ? b[..dot] : b;
    }

    internal static string SignWbi(Dictionary<string, string> parameters, string imgKey, string subKey)
    {
        var raw = imgKey + subKey;
        var mixinSb = new StringBuilder();
        foreach (var i in MixinKeyEncTab)
            if (i < raw.Length) mixinSb.Append(raw[i]);
        var mixin = mixinSb.ToString();
        if (mixin.Length > 32) mixin = mixin[..32];

        parameters["w_rid"] = "";
        var sb = new StringBuilder();
        foreach (var key in parameters.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (key == "w_rid") continue;
            var v = parameters[key];
            v = v.Replace("!", "").Replace("'", "").Replace("(", "").Replace(")", "").Replace("*", "");
            if (sb.Length > 0) sb.Append('&');
            sb.Append(GoEscape(key)).Append('=').Append(GoEscape(v));
        }
        var query = sb.ToString();
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(query + mixin));
        var rid = Convert.ToHexString(hash).ToLowerInvariant();
        return query + "&w_rid=" + rid;
    }

    // -----------------------------------------------------------------------
    // Auth
    // -----------------------------------------------------------------------

    public async Task<(User User, bool LoggedIn)> NavAsync(CancellationToken ct = default)
    {
        JsonElement data;
        try
        {
            data = await GetAsync("https://api.bilibili.com/x/web-interface/nav", null, RefererMain, ct)
                .ConfigureAwait(false);
        }
        catch (BiliException ex) when (ex.Code == -101)
        {
            return (new User(), false);
        }

        var root = (JsonElement?)data;
        var user = new User
        {
            Mid = root.Long("mid"),
            Name = root.Str("uname"),
            Face = J.AbsUrl(root.Str("face")),
            Level = root.Prop("level_info").Int("current_level"),
            Coins = root.Long("money"),
            Sign = root.Str("sign"),
            Follower = root.Long("follower"),
            Following = root.Long("following"),
            Dynamic = root.Long("dynamic_count") > 0,
            Vip = root.Long("vipStatus") == 1 || root.Prop("vip").Long("status") == 1,
        };
        var loggedIn = root.Bool("isLogin");

        if (user.Mid > 0)
        {
            try
            {
                var stat = await GetAsync("https://api.bilibili.com/x/relation/stat",
                        new Dictionary<string, string> { ["vmid"] = user.Mid.ToString() }, RefererMain, ct)
                    .ConfigureAwait(false);
                var s = (JsonElement?)stat;
                user.Follower = s.Long("follower");
                user.Following = s.Long("following");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[bili] relation stat failed: {ex.Message}");
            }
        }

        return (user, loggedIn);
    }

    public async Task<QRCode> QrGenerateAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://passport.bilibili.com/x/passport-login/web/qrcode/generate",
            new Dictionary<string, string> { ["source"] = "main-fe-header" }, RefererMain, ct).ConfigureAwait(false);
        var root = (JsonElement?)data;
        return new QRCode { Url = root.Str("url"), Key = root.Str("qrcode_key") };
    }

    public async Task<QRState> QrPollAsync(string key, CancellationToken ct = default)
    {
        var data = await GetAsync("https://passport.bilibili.com/x/passport-login/web/qrcode/poll",
            new Dictionary<string, string> { ["qrcode_key"] = key, ["source"] = "main-fe-header" },
            RefererMain, ct).ConfigureAwait(false);
        var root = (JsonElement?)data;
        var code = root.Long("code");
        switch (code)
        {
            case 86101:
                return new QRState { State = "waiting" };
            case 86090:
                return new QRState { State = "scanned" };
            case 86038:
                return new QRState { State = "expired" };
            case 0:
            {
                var url = root.Str("url");
                if (url.Contains('?'))
                {
                    var query = url[(url.IndexOf('?') + 1)..];
                    var pairs = new Dictionary<string, string>();
                    foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var eq = part.IndexOf('=');
                        if (eq <= 0) continue;
                        pairs[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
                    }
                    SetCookies(pairs);
                }
                var (user, loggedIn) = await NavAsync(ct).ConfigureAwait(false);
                return new QRState { State = loggedIn ? "success" : "waiting", User = loggedIn ? user : null };
            }
            default:
                return new QRState { State = "waiting" };
        }
    }

    // -----------------------------------------------------------------------
    // Collect: history / watch later / favourites
    // -----------------------------------------------------------------------

    public async Task<FeedPage> WatchLaterAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/v2/history/toview", null, RefererMain, ct)
            .ConfigureAwait(false);
        var page = new FeedPage();
        foreach (var it in data.Arr("list"))
        {
            var card = new VideoCard
            {
                Kind = "video",
                Aid = it.Long("aid"),
                Bvid = it.Str("bvid"),
                Cid = it.Long("cid"),
                Title = it.Str("title"),
                Cover = it.Str("pic"),
                Duration = it.Long("duration"),
                Pubdate = it.Long("pubdate"),
                Badge = "稍后再看",
                Stat = new Stat { View = it.Prop("stat").Long("view") },
                Owner = new Owner
                {
                    Mid = it.Prop("owner").Long("mid"),
                    Name = it.Prop("owner").Str("name"),
                    Face = J.AbsUrl(it.Prop("owner").Str("face")),
                },
            };
            page.Items.Add(card);
        }
        page.HasMore = false;
        return page;
    }

    public async Task AddWatchLaterAsync(long aid, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        await PostFormAsync("https://api.bilibili.com/x/v2/history/toview/add",
            new Dictionary<string, string> { ["aid"] = aid.ToString(), ["csrf"] = csrf }, RefererMain, ct)
            .ConfigureAwait(false);
    }

    public async Task DeleteWatchLaterAsync(long aid, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (aid <= 0) throw new BiliException(-400, "视频标识无效");
        await PostFormAsync("https://api.bilibili.com/x/v2/history/toview/del",
            new Dictionary<string, string> { ["aid"] = aid.ToString(), ["csrf"] = csrf }, RefererMain, ct)
            .ConfigureAwait(false);
    }

    public async Task DeleteHistoryAsync(string kid, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        // The delete endpoint takes a composite key such as archive_123 or live_456,
        // not the numeric target id returned at the root of a cursor item.
        if (string.IsNullOrWhiteSpace(kid) || !kid.Contains('_')) throw new BiliException(-400, "记录标识无效");
        await PostFormAsync("https://api.bilibili.com/x/v2/history/delete",
            new Dictionary<string, string> { ["kid"] = kid, ["csrf"] = csrf }, RefererMain, ct)
            .ConfigureAwait(false);
    }

    public async Task<List<FavFolder>> FavFoldersAsync(CancellationToken ct = default)
    {
        var mid = CookieValue("DedeUserID");
        if (mid.Length == 0) return new List<FavFolder>();
        var list = new List<FavFolder>();
        for (var page = 1; page <= 10; page++)
        {
            var data = await GetAsync("https://api.bilibili.com/x/v3/fav/folder/created/list",
                new Dictionary<string, string>
                {
                    ["up_mid"] = mid,
                    ["pn"] = page.ToString(),
                    ["ps"] = "20",
                }, RefererMain, ct).ConfigureAwait(false);
            var rows = data.Arr("list");
            foreach (var it in rows)
            {
                var id = it.Long("id");
                if (id <= 0) continue;
                list.Add(new FavFolder
                {
                    Id = id,
                    Title = it.Str("title"),
                    Count = it.Long("media_count"),
                    View = it.Long("view_count"),
                    Created = it.Long("ctime"),
                    Cover = J.AbsUrl(it.Str("cover")),
                    OwnerName = it.Prop("upper").Str("name"),
                    OwnerFace = J.AbsUrl(it.Prop("upper").Str("face")),
                    IsDefault = (it.Long("attr") & 2) == 0,
                    IsCollection = it.Long("type") == 21,
                    Intro = it.Str("intro"),
                    IsPrivate = (it.Long("attr") & 1) == 1,
                });
            }
            if (rows.Count < 20) break;
        }
        return list;
    }

    /// <summary>Favorite folders and UGC collections the account has subscribed to.</summary>
    public async Task<List<FavFolder>> CollectedFavFoldersAsync(CancellationToken ct = default)
    {
        var mid = CookieValue("DedeUserID");
        if (mid.Length == 0) return new List<FavFolder>();
        var list = new List<FavFolder>();
        for (var page = 1; page <= 10; page++)
        {
            var data = await GetAsync("https://api.bilibili.com/x/v3/fav/folder/collected/list",
                new Dictionary<string, string>
                {
                    ["up_mid"] = mid,
                    ["pn"] = page.ToString(),
                    ["ps"] = "20",
                    ["platform"] = "web",
                }, RefererMain, ct).ConfigureAwait(false);
            var rows = data.Arr("list");
            foreach (var it in rows)
            {
                var id = it.Long("id");
                if (id <= 0) continue;
                list.Add(new FavFolder
                {
                    Id = id,
                    Title = it.Str("title"),
                    Count = it.Long("media_count"),
                    View = it.Long("view_count"),
                    Cover = J.AbsUrl(it.Str("cover")),
                    OwnerName = it.Prop("upper").Str("name"),
                    OwnerFace = J.AbsUrl(it.Prop("upper").Str("face")),
                    IsCollection = it.Long("type") == 21,
                    Intro = it.Str("intro"),
                    IsPrivate = (it.Long("attr") & 1) == 1,
                });
            }
            if (rows.Count < 20) break;
        }
        return list;
    }

    /// <summary>Edit one of the signed-in account's own created favorite folders. The title is
    /// required and must not be blank; intro is always sent. isPrivate maps to the endpoint's
    /// privacy flag (true = private); when null the field is omitted so Bilibili keeps the
    /// folder's current visibility.</summary>
    public async Task EditFavFolderAsync(long mediaId, string title, string intro, bool? isPrivate = null,
        CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (mediaId <= 0) throw new BiliException(-400, "收藏夹标识无效");
        var name = (title ?? "").Trim();
        if (name.Length == 0) throw new BiliException(-400, "收藏夹标题不能为空");
        var form = new Dictionary<string, string>
        {
            ["media_id"] = mediaId.ToString(),
            ["title"] = name,
            ["intro"] = intro ?? "",
            ["csrf"] = csrf,
        };
        if (isPrivate is bool privacy) form["privacy"] = privacy ? "1" : "0";
        await PostFormAsync("https://api.bilibili.com/x/v3/fav/folder/edit", form, RefererMain, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Delete one of the signed-in account's own created favorite folders. The default
    /// favorite folder cannot be deleted; Bilibili rejects it with a non-zero code.</summary>
    public async Task DeleteFavFolderAsync(long mediaId, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (mediaId <= 0) throw new BiliException(-400, "收藏夹标识无效");
        await PostFormAsync("https://api.bilibili.com/x/v3/fav/folder/del",
            new Dictionary<string, string> { ["media_ids"] = mediaId.ToString(), ["csrf"] = csrf },
            RefererMain, ct).ConfigureAwait(false);
    }

    /// <summary>Unsubscribe from a collected favorite folder. UGC collections (type 21) use the
    /// season endpoint via SetCollectionSubscribedAsync; ordinary collected folders use
    /// fav/folder/unfav with the folder id as media_id.</summary>
    public async Task UnsubscribeCollectedFavFolderAsync(long mediaId, bool isCollection, CancellationToken ct = default)
    {
        if (mediaId <= 0) throw new BiliException(-400, "收藏夹标识无效");
        if (isCollection)
        {
            await SetCollectionSubscribedAsync(mediaId, false, ct).ConfigureAwait(false);
            return;
        }
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        await PostFormAsync("https://api.bilibili.com/x/v3/fav/folder/unfav",
            new Dictionary<string, string> { ["media_id"] = mediaId.ToString(), ["csrf"] = csrf },
            RefererMain, ct).ConfigureAwait(false);
    }

    public async Task<FeedPage> FavItemsAsync(long mediaId, int page, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/v3/fav/resource/list",
            new Dictionary<string, string>
            {
                ["media_id"] = mediaId.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = "24",
                ["platform"] = "web",
            }, RefererMain, ct).ConfigureAwait(false);

        var result = new FeedPage { Cursor = (page + 1).ToString(), HasMore = data.Bool("has_more") };
        foreach (var it in data.Arr("medias"))
        {
            var card = new VideoCard
            {
                Kind = "video",
                Aid = it.Long("id"),
                Bvid = it.Str("bvid"),
                Title = it.Str("title"),
                Cover = it.Str("cover"),
                Duration = it.Long("duration"),
                Pubdate = it.Long("pubtime"),
            };
            card.Owner.Mid = it.Prop("upper").Long("mid");
            card.Owner.Name = it.Prop("upper").Str("name");
            card.Owner.Face = J.AbsUrl(it.Prop("upper").Str("face"));
            card.Stat.View = it.Prop("cnt_info").Long("play");
            card.Stat.Fav = it.Prop("cnt_info").Long("collect");
            result.Items.Add(card);
        }
        if (result.Items.Count == 0) result.HasMore = false;
        return result;
    }

    /// <summary>Videos inside a subscribed UGC collection.</summary>
    public async Task<FeedPage> FavSeasonItemsAsync(long seasonId, int page, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/space/fav/season/list",
            new Dictionary<string, string>
            {
                ["season_id"] = seasonId.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = "20",
            }, RefererMain, ct).ConfigureAwait(false);

        var result = new FeedPage { Cursor = (page + 1).ToString(), HasMore = data.Bool("has_more") };
        foreach (var it in data.Arr("medias"))
        {
            var card = new VideoCard
            {
                Kind = "video",
                Aid = it.Long("id"),
                Bvid = it.Str("bvid"),
                Title = it.Str("title"),
                Cover = it.Str("cover"),
                Duration = it.Long("duration"),
                Pubdate = it.Long("pubtime"),
            };
            card.Owner.Mid = it.Prop("upper").Long("mid");
            card.Owner.Name = it.Prop("upper").Str("name");
            card.Owner.Face = J.AbsUrl(it.Prop("upper").Str("face"));
            card.Stat.View = it.Prop("cnt_info").Long("play");
            card.Stat.Danmaku = it.Prop("cnt_info").Long("danmaku");
            result.Items.Add(card);
        }
        if (result.Items.Count == 0) result.HasMore = false;
        return result;
    }

    /// <summary>Followed bangumi (type 1) or cinema (type 2) seasons of the signed-in account.</summary>
    public async Task<FeedPage> FollowedPgcAsync(int type, int page, CancellationToken ct = default)
    {
        var mid = CookieValue("DedeUserID");
        if (mid.Length == 0) return new FeedPage();
        var data = await GetAsync("https://api.bilibili.com/x/space/bangumi/follow/list",
            new Dictionary<string, string>
            {
                ["vmid"] = mid,
                ["type"] = type.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = "20",
            }, RefererMain, ct).ConfigureAwait(false);

        var total = data.Long("total");
        var result = new FeedPage
        {
            Cursor = (page + 1).ToString(),
            HasMore = page * 20 < total,
        };
        foreach (var it in data.Arr("list"))
        {
            var indexShow = it.Str("index_show");
            var progress = it.Str("progress");
            var totalCount = it.Long("total_count");
            var seasonType = it.Long("season_type");
            var seasonTypeName = it.Str("season_type_name");
            var seasonVersion = it.Str("season_version");
            var isFinish = it.Long("is_finish") == 1;
            var newEpShow = it.Prop("new_ep").Str("index_show");
            var newEpTitle = it.Prop("new_ep").Str("title");
            var isMovie = seasonType == 2 || seasonTypeName == "电影" || seasonVersion == "movie" || newEpShow.EndsWith("上映", StringComparison.Ordinal);
            string followLabel;
            if (isMovie)
            {
                // Cinema movies have no episode count; show their release date instead.
                var release = it.Prop("publish").Str("release_date_show");
                if (release.Length == 0) release = it.Prop("publish").Str("release_date");
                followLabel = release.Length > 0
                    ? release + (release.EndsWith("上映", StringComparison.Ordinal) ? "" : "上映")
                    : newEpShow;
                followLabel = NormalizeDateLabel(followLabel);
            }
            else if (totalCount > 0)
            {
                var unit = seasonTypeName is "番剧" or "国创" ? "话" : "集";
                followLabel = $"全{totalCount}{unit}";
            }
            else
            {
                if (newEpShow.StartsWith("全", StringComparison.Ordinal))
                {
                    followLabel = newEpShow;
                }
                else if (isFinish && int.TryParse(newEpTitle, out var lastEp) && lastEp > 0)
                {
                    // Some region-limited seasons report total_count = -1 even after finishing;
                    // the final episode title is still a reliable total for finished shows.
                    var unit = seasonTypeName is "番剧" or "国创" ? "话" : "集";
                    followLabel = $"全{lastEp}{unit}";
                }
                else
                {
                    followLabel = "";
                }
            }
            var card = new VideoCard
            {
                Kind = type == 2 ? "cinema" : "bangumi",
                SeasonId = it.Long("season_id"),
                Epid = it.Prop("new_ep").Long("ep_id"),
                Title = it.Str("title"),
                Cover = J.AbsUrl(it.Str("cover")),
                Desc = progress,
                SubTitle = indexShow,
                Badge = progress,
                Score = it.Str("rating"),
                FollowLabel = followLabel,
            };
            card.Owner.Name = indexShow;
            result.Items.Add(card);
        }
        if (result.Items.Count == 0) result.HasMore = false;
        return result;
    }

    /// <summary>Bilibili PGC dates arrive as yyyy年M月d日; render calendar dates as YYYY-MM-DD while keeping 上映.</summary>
    private static string NormalizeDateLabel(string text)
    {
        var suffix = text.EndsWith("上映", StringComparison.Ordinal) ? "上映" : "";
        var raw = (suffix.Length > 0 ? text[..^2] : text).Trim();
        if (System.DateTime.TryParseExact(raw,
                new[] { "yyyy年M月d日", "yyyy年MM月dd日", "yyyy-M-d", "yyyy-MM-dd" },
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var date))
        {
            return date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + suffix;
        }
        return text;
    }

    /// <summary>
    /// Followed PGC seasons with the rich fields used by the web "我的追番" page.
    /// type: 1 = 番剧, 2 = 追剧; followStatus: 0 = 全部, 1 = 想看, 2 = 在看, 3 = 看过.
    /// </summary>
    public async Task<PgcFollowPage> FollowedPgcDetailAsync(int type, int followStatus, int page, int pageSize = 24,
        CancellationToken ct = default)
    {
        var mid = CookieValue("DedeUserID");
        if (mid.Length == 0) return new PgcFollowPage();
        var pageSafe = Math.Max(1, page);
        var sizeSafe = Math.Clamp(pageSize, 1, 48);
        var data = await GetAsync("https://api.bilibili.com/x/space/bangumi/follow/list",
            new Dictionary<string, string>
            {
                ["vmid"] = mid,
                ["type"] = type == 2 ? "2" : "1",
                ["pn"] = pageSafe.ToString(),
                ["ps"] = sizeSafe.ToString(),
                ["playform"] = "web",
                ["follow_status"] = Math.Clamp(followStatus, 0, 3).ToString(),
            }, "https://space.bilibili.com/", ct).ConfigureAwait(false);

        var result = new PgcFollowPage { Total = (int)Math.Max(0, data.Long("total")) };
        foreach (var it in data.Arr("list"))
        {
            var e = (JsonElement?)it;
            if (e is null) continue;
            var badge = e.Prop("badge_info");
            var areas = e.Arr("areas");
            var area = areas.Count > 0 ? ((JsonElement?)areas[0]).Str("name") : "";
            var item = new PgcFollowItem
            {
                SeasonId = e.Long("season_id"),
                SeasonType = e.Long("season_type"),
                FollowStatus = e.Int("follow_status"),
                Title = e.Str("title").Trim(),
                Summary = e.Str("summary").Trim(),
                Cover = J.AbsUrl(e.Str("cover")),
                SeasonTypeName = e.Str("season_type_name").Trim(),
                Area = area.Trim(),
                NewEpShow = e.Prop("new_ep").Str("index_show").Trim(),
                Progress = e.Str("progress").Trim(),
                BadgeText = badge.Str("text").Trim(),
                BadgeImage = J.AbsUrl(badge.Str("img")),
                BadgeColor = badge.Str("bg_color").Trim(),
                BothFollow = e.Bool("both_follow"),
            };
            if (item.Title.Length == 0) item.Title = e.Str("translated_title").Trim();
            if (item.SeasonId > 0) result.Items.Add(item);
        }
        return result;
    }

    /// <summary>Sets the follow/watch status of a PGC season (1 想看, 2 在看, 3 看过).</summary>
    public async Task SetPgcFollowStatusAsync(long seasonId, int status, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (seasonId <= 0) throw new BiliException(-400, "番剧标识无效");
        if (status is < 1 or > 3) throw new BiliException(-400, "追番状态无效");
        var data = await PostFormAsync("https://api.bilibili.com/pgc/web/follow/status/update",
            new Dictionary<string, string>
            {
                ["season_id"] = seasonId.ToString(),
                ["status"] = status.ToString(),
                ["csrf"] = csrf,
            }, RefererMain, ct).ConfigureAwait(false);
        if (data.ValueKind is JsonValueKind.False ||
            (data.ValueKind is JsonValueKind.Number && data.TryGetInt64(out var n) && n <= 0))
            throw new BiliException(0, "更新追番状态失败，请稍后重试");
    }

    /// <summary>Unfollows a followed season, sending the season_type the web page sends.</summary>
    public async Task UnfollowPgcByTypeAsync(long seasonId, long seasonType, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (seasonId <= 0) throw new BiliException(-400, "番剧标识无效");
        var form = new Dictionary<string, string>
        {
            ["season_id"] = seasonId.ToString(),
            ["csrf"] = csrf,
        };
        if (seasonType > 0) form["season_type"] = seasonType.ToString();
        var data = await PostFormAsync("https://api.bilibili.com/pgc/web/follow/del", form, RefererMain, ct)
            .ConfigureAwait(false);
        if (data.ValueKind is JsonValueKind.False ||
            (data.ValueKind is JsonValueKind.Number && data.TryGetInt64(out var n) && n <= 0))
            throw new BiliException(0, "取消追番失败，请稍后重试");
    }

    /// <summary>Unfollow a followed PGC bangumi (type 1) or cinema (type 2) season.</summary>
    public async Task UnfollowPgcAsync(long seasonId, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (seasonId <= 0) throw new BiliException(-400, "番剧标识无效");
        // PostFormAsync throws for any non-zero envelope code; code 0 is Bilibili's only
        // success marker here (data is normally null, older replies carry result instead).
        var data = await PostFormAsync("https://api.bilibili.com/pgc/web/follow/del",
            new Dictionary<string, string> { ["season_id"] = seasonId.ToString(), ["csrf"] = csrf },
            RefererMain, ct).ConfigureAwait(false);
        // An explicit false/numbered failure in data must not be mistaken for success.
        if (data.ValueKind is JsonValueKind.False ||
            (data.ValueKind is JsonValueKind.Number && data.TryGetInt64(out var n) && n <= 0))
            throw new BiliException(0, "取消追番失败，请稍后重试");
    }

    // -----------------------------------------------------------------------
    // CDN mirrors
    // -----------------------------------------------------------------------

    public static readonly IReadOnlyList<CDNNode> Nodes = new List<CDNNode>
    {
        new() { Key = "auto", Provider = "自动", Label = "自动（不锁定）", Host = "", Region = "original" },
        new() { Key = "ali", Provider = "阿里云", Label = "阿里云 · 主镜像", Host = "upos-sz-mirrorali.bilivideo.com", Region = "domestic" },
        new() { Key = "alib", Provider = "阿里云", Label = "阿里云 · 备用镜像", Host = "upos-sz-mirroralib.bilivideo.com", Region = "domestic" },
        new() { Key = "alio1", Provider = "阿里云", Label = "阿里云 · O1 节点", Host = "upos-sz-mirroralio1.bilivideo.com", Region = "domestic" },
        new() { Key = "hw", Provider = "华为云", Label = "华为云 · 融合主节点", Host = "upos-sz-mirrorhw.bilivideo.com", Region = "domestic" },
        new() { Key = "hwb", Provider = "华为云", Label = "华为云 · 融合备用", Host = "upos-sz-mirrorhwb.bilivideo.com", Region = "domestic" },
        new() { Key = "hwo1", Provider = "华为云", Label = "华为云 · O1 节点", Host = "upos-sz-mirrorhwo1.bilivideo.com", Region = "domestic" },
        new() { Key = "08c", Provider = "华为云", Label = "华为云 · 08c 融合", Host = "upos-sz-mirror08c.bilivideo.com", Region = "domestic" },
        new() { Key = "08h", Provider = "华为云", Label = "华为云 · 08h 融合", Host = "upos-sz-mirror08h.bilivideo.com", Region = "domestic" },
        new() { Key = "08ct", Provider = "华为云", Label = "华为云 · 08ct 融合", Host = "upos-sz-mirror08ct.bilivideo.com", Region = "domestic" },
        new() { Key = "cos", Provider = "腾讯云", Label = "腾讯云 · 主镜像", Host = "upos-sz-mirrorcos.bilivideo.com", Region = "domestic" },
        new() { Key = "cosb", Provider = "腾讯云", Label = "腾讯云 · VOD 点播加速", Host = "upos-sz-mirrorcosb.bilivideo.com", Region = "domestic" },
        new() { Key = "coso1", Provider = "腾讯云", Label = "腾讯云 · O1 节点", Host = "upos-sz-mirrorcoso1.bilivideo.com", Region = "domestic" },
        new() { Key = "akamai", Provider = "海外", Label = "Akamai · 海外", Host = "upos-hz-mirrorakam.akamaized.net", Region = "overseas" },
        new() { Key = "aliov", Provider = "海外", Label = "阿里云 · 海外加速", Host = "upos-sz-mirroraliov.bilivideo.com", Region = "overseas" },
        new() { Key = "cosov", Provider = "海外", Label = "腾讯云 · 海外加速", Host = "upos-sz-mirrorcosov.bilivideo.com", Region = "overseas" },
        new() { Key = "hwov", Provider = "海外", Label = "华为云 · 海外加速", Host = "upos-sz-mirrorhwov.bilivideo.com", Region = "overseas" },
    };

    public static CDNNode? NodeByKey(string key) => Nodes.FirstOrDefault(n => n.Key == key);

    public static bool IsPcdn(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var u)) return false;
        var host = u.Host;
        foreach (var part in u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!part.StartsWith("os=", StringComparison.Ordinal)) continue;
            if (part[3..] == "mcdn") return true;
        }
        foreach (var pat in new[] { "mcdn.bilivideo", "szbdyd.com", "mountaintoys.cn", "xycdn.com" })
            if (host.Contains(pat)) return true;

        var parts = host.Split('.');
        if (parts.Length == 4 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return true;
        return false;
    }

    public static string ApplyNode(string rawUrl, string key)
    {
        var node = NodeByKey(key);
        if (node is null || node.Host.Length == 0 || rawUrl.Length == 0) return rawUrl;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var u)) return rawUrl;
        if (u.Host.Contains("akamaized") && node.Key != "akamai") return rawUrl;
        if (u.AbsolutePath.Contains("/v1/resource/")) return rawUrl;

        // A PCDN URL may carry its own port (4483/8082). Standard CDN mirrors listen on the
        // scheme's default port, so swapping only the hostname would leave a rewritten URL
        // pointing at e.g. upos-sz-mirror08c.bilivideo.com:4483, which refuses connections.
        var builder = new UriBuilder(u) { Host = node.Host, Port = -1 };
        return builder.Uri.ToString();
    }

    public async Task<List<CDNResult>> TestCdnAsync(string sampleUrl, IEnumerable<string>? keys = null, int maxConcurrency = 3,
        int testSeconds = 3, CancellationToken ct = default)
    {
        var list = keys?.Where(k => k.Length > 0).ToList();
        if (list is null or { Count: 0 })
            list = Nodes.Where(n => n.Region == "domestic").Select(n => n.Key).ToList();

        if (maxConcurrency <= 0) maxConcurrency = 3;
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = list.Select(async key =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try { return await TestOneAsync(sampleUrl, key, testSeconds, ct).ConfigureAwait(false); }
            finally { gate.Release(); }
        }).ToArray();
        var results = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
        return results.OrderByDescending(r => r.Ok).ThenByDescending(r => r.Speed).ToList();
    }

    private async Task<CDNResult> TestOneAsync(string sampleUrl, string key, int testSeconds, CancellationToken ct)
    {
        var node = NodeByKey(key);
        if (node is null || node.Host.Length == 0)
            return new CDNResult { Key = key, Error = "unknown node" };

        var target = ApplyNode(sampleUrl, key);
        if (target == sampleUrl)
            return new CDNResult { Key = key, Error = "url not rewritable" };

        var seconds = Math.Clamp(testSeconds, 1, 10);
        var duration = TimeSpan.FromSeconds(seconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(duration);
        var token = timeoutCts.Token;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, target);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
            // 固定时长测速：不限制为 256KB，测速时间到后由取消令牌中止读取。
            req.Headers.TryAddWithoutValidation("Range", "bytes=0-");

            var start = Stopwatch.StartNew();
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if ((int)resp.StatusCode >= 400)
                return new CDNResult { Key = key, Error = $"HTTP {(int)resp.StatusCode}" };
            var firstByte = start.ElapsedMilliseconds;

            await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long total = 0;
            try
            {
                while (start.Elapsed < duration)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    if (read <= 0) break;
                    total += read;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 固定测速时间到：已经读到的字节照常计入速度。
            }
            catch (IOException) when (start.Elapsed >= duration && !ct.IsCancellationRequested)
            {
                // 取消读取时底层流可能抛出 IOException，同样按测速时间到处理。
            }
            var elapsed = Math.Min(start.Elapsed.TotalSeconds, seconds);
            if (total < 1024) return new CDNResult { Key = key, Error = "no data" };
            if (elapsed <= 0) elapsed = 0.001;
            return new CDNResult
            {
                Key = key,
                Ok = true,
                Latency = firstByte,
                Speed = total / 1024.0 / elapsed,
                Bytes = total,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CDNResult { Key = key, Error = "超时" };
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            if (msg.Length > 120) msg = msg[..120];
            return new CDNResult { Key = key, Error = msg };
        }
    }

    public async Task<string> PlaySampleUrlAsync(string bvid, long cid, CancellationToken ct = default)
    {
        PlayUrlData p;
        try
        {
            p = await PlayUrlAsync(bvid, cid, 32, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bili] play sample failed: {ex.Message}");
            return "";
        }
        var candidates = new List<string>();
        foreach (var v in p.Dash.Video)
        {
            if (v.BaseUrl.Length > 0) candidates.Add(v.BaseUrl);
            foreach (var backup in v.BackupUrl) if (backup.Length > 0) candidates.Add(backup);
        }
        foreach (var u in p.Durl) if (u.Length > 0) candidates.Add(u);
        foreach (var candidate in candidates)
        {
            if (IsRewritableSample(candidate)) return candidate;
        }
        return "";
    }

    /// <summary>Only hosts the mirror nodes can actually replace make a usable speed-test sample.</summary>
    private static bool IsRewritableSample(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Host.Contains("akamaized") || u.AbsolutePath.Contains("/v1/resource/")) return false;
        return ApplyNode(url, "ali") != url || ApplyNode(url, "hwb") != url;
    }

    public void Dispose()
    {
        _http.Dispose();
        GC.SuppressFinalize(this);
    }
}
