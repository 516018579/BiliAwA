using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BiliAwA.Core;

/// <summary>Resolved danmaku source: the fetched list and a stable identity for de-duplication.</summary>
public sealed class DanmakuFetchResult
{
    public string SourceUrl { get; init; } = "";
    /// <summary>url for manual sources, bahamut for a resolved 巴哈姆特动画疯 episode.</summary>
    public string Kind { get; init; } = "url";
    public List<Danmaku> Comments { get; init; } = new();
}

/// <summary>
/// Downloads a user-supplied danmaku address. Bilibili video/bangumi pages, 巴哈姆特动画疯
/// episode pages, Bilibili XML (including raw-deflate/zlib/gzip compressed lists), 弹弹play JSON
/// and plain JSON item arrays are accepted. The request is
/// deliberately separate from Bilibili's client so cookies are never sent to an arbitrary host.
/// </summary>
public static class DanmakuUrl
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxComments = 50000;
    private const string StopChars = "，。；、）】》'<>)]";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            Proxy = NetworkProxy.Shared,
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return client;
    }

    /// <summary>
    /// Accepts a Bilibili video/bangumi page link (including b23.tv short links or share text),
    /// a 巴哈姆特动画疯 episode/series page link, or falls back to downloading a direct XML/JSON address.
    /// </summary>
    public static async Task<DanmakuFetchResult> FetchSourceAsync(string rawUrl, BiliClient bili,
        CancellationToken ct = default)
    {
        var uri = NormalizeInput(rawUrl);
        if (IsShortHost(uri.Host))
        {
            uri = await ResolveRedirectAsync(uri, ct).ConfigureAwait(false)
                ?? throw new BiliException(0, "短链接解析失败，请粘贴完整的视频网址");
        }
        if (TryParseBilibiliPage(uri, out var page) && page is not null)
            return await FetchBilibiliPageAsync(page, bili, ct).ConfigureAwait(false);
        if (TryParseBahamutPage(uri, out var bahamut) && bahamut is not null)
            return await FetchBahamutPageAsync(bahamut, ct).ConfigureAwait(false);

        var comments = await FetchAsync(uri.AbsoluteUri, ct).ConfigureAwait(false);
        return new DanmakuFetchResult { SourceUrl = uri.AbsoluteUri, Comments = comments };
    }

    private static Uri NormalizeInput(string rawUrl)
    {
        var raw = (rawUrl ?? "").Trim();
        var http = raw.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        var https = raw.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        var start = http < 0 ? https : https < 0 ? http : Math.Min(http, https);
        if (start >= 0)
        {
            var end = start;
            while (end < raw.Length && !char.IsWhiteSpace(raw[end]) && StopChars.IndexOf(raw[end]) < 0) end++;
            raw = raw.Substring(start, end - start).Trim().Trim('"');
        }
        else
        {
            raw = raw.Trim();
            if (raw.StartsWith("//", StringComparison.Ordinal))
            {
                raw = "https:" + raw;
            }
            else if (!raw.Contains("://", StringComparison.Ordinal))
            {
                var slash = raw.IndexOf('/');
                var host = slash < 0 ? raw : raw.Substring(0, slash);
                if (host.Contains('.') && !host.StartsWith(".", StringComparison.Ordinal)) raw = "https://" + raw;
            }
        }
        while (raw.Length > 0 && (char.IsWhiteSpace(raw[^1]) || raw[^1] == '"' || StopChars.IndexOf(raw[^1]) >= 0))
            raw = raw[..^1];
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
            throw new BiliException(0, "请输入有效的视频网址或弹幕地址");
        return uri;
    }

    private static bool IsShortHost(string host)
    {
        var h = host.ToLowerInvariant();
        return h == "b23.tv" || h.EndsWith(".b23.tv", StringComparison.Ordinal) ||
               h == "bili2233.cn" || h.EndsWith(".bili2233.cn", StringComparison.Ordinal);
    }

    private static async Task<Uri?> ResolveRedirectAsync(Uri uri, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var final = response.RequestMessage?.RequestUri;
            if (final is null || final == uri) return null;
            return final;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BiliException(0, "短链接解析超时，请检查网络");
        }
        catch (HttpRequestException)
        {
            throw new BiliException(0, "短链接解析失败，请粘贴完整的视频网址");
        }
    }

    private sealed class BilibiliPageLink
    {
        public bool IsPgc;
        public string Bvid = "";
        public long Aid;
        public int Page = 1;
        public long EpId;
        public long SeasonId;
    }

    private static bool TryParseBilibiliPage(Uri uri, out BilibiliPageLink? link)
    {
        link = null;
        var host = uri.Host.ToLowerInvariant();
        if (host != "bilibili.com" && !host.EndsWith(".bilibili.com", StringComparison.Ordinal)) return false;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0].Equals("video", StringComparison.OrdinalIgnoreCase))
        {
            var id = parts[1];
            var page = new BilibiliPageLink();
            if (id.StartsWith("BV", StringComparison.OrdinalIgnoreCase) && id.Length > 2)
                page.Bvid = "BV" + id.Substring(2);
            else if (id.StartsWith("av", StringComparison.OrdinalIgnoreCase) &&
                     long.TryParse(id.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var aid) && aid > 0)
                page.Aid = aid;
            else return false;
            var p = QueryValue(uri.Query, "p");
            if (p.Length > 0 && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pn) && pn > 0)
                page.Page = pn;
            link = page;
            return true;
        }
        if (parts.Length >= 3 && parts[0].Equals("bangumi", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("play", StringComparison.OrdinalIgnoreCase))
        {
            var id = parts[2];
            var page = new BilibiliPageLink { IsPgc = true };
            if (id.StartsWith("ep", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(id.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var epId) && epId > 0)
            {
                page.EpId = epId;
                link = page;
                return true;
            }
            if (id.StartsWith("ss", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(id.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seasonId) && seasonId > 0)
            {
                page.SeasonId = seasonId;
                var ep = QueryValue(uri.Query, "ep_id");
                if (ep.Length > 0 &&
                    long.TryParse(ep, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epFromQuery) && epFromQuery > 0)
                    page.EpId = epFromQuery;
                link = page;
                return true;
            }
        }
        return false;
    }

    private static string QueryValue(string query, string key)
    {
        var q = query.TrimStart('?');
        if (q.Length == 0) return "";
        foreach (var part in q.Split('&'))
        {
            var eq = part.IndexOf('=');
            var name = eq < 0 ? part : part.Substring(0, eq);
            if (!name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (eq < 0) return "";
            return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
        }
        return "";
    }

    private static async Task<DanmakuFetchResult> FetchBilibiliPageAsync(BilibiliPageLink link, BiliClient bili,
        CancellationToken ct)
    {
        long cid;
        string canonical;
        if (link.IsPgc)
        {
            var season = await bili.PgcSeasonAsync(link.EpId, link.SeasonId, ct).ConfigureAwait(false);
            var target = link.EpId > 0
                ? season.AllEpisodes().FirstOrDefault(e => e.EpId == link.EpId)
                : season.Episodes.FirstOrDefault(e => e.Cid > 0) ?? season.AllEpisodes().FirstOrDefault(e => e.Cid > 0);
            if (target is null)
                throw new BiliException(0, link.EpId > 0 ? "未找到该剧集，请确认番剧链接有效" : "该番剧暂无可播放的剧集");
            if (target.Cid <= 0) throw new BiliException(0, "该剧集暂无可获取的弹幕");
            cid = target.Cid;
            canonical = "https://www.bilibili.com/bangumi/play/ep" + target.EpId;
        }
        else
        {
            var target = await bili.DanmakuTargetAsync(link.Bvid, link.Aid, link.Page, ct).ConfigureAwait(false);
            if (target.Cid <= 0) throw new BiliException(0, "该视频暂无可获取的弹幕");
            cid = target.Cid;
            var id = target.Bvid.Length > 0 ? target.Bvid : "av" + link.Aid;
            canonical = "https://www.bilibili.com/video/" + id + (link.Page > 1 ? "?p=" + link.Page : "");
        }
        var comments = await bili.DanmakuAsync(cid, ct).ConfigureAwait(false);
        if (comments.Count == 0) throw new BiliException(0, "该页面暂时没有可用的弹幕");
        return new DanmakuFetchResult { SourceUrl = canonical, Comments = comments };
    }

    private sealed class BahamutPageLink
    {
        public bool IsSeries;
        public long Sn;
    }

    private static bool TryParseBahamutPage(Uri uri, out BahamutPageLink? link)
    {
        link = null;
        if (!uri.Host.Equals("ani.gamer.com.tw", StringComparison.OrdinalIgnoreCase)) return false;
        var path = uri.AbsolutePath;
        var series = path.EndsWith("/animeRef.php", StringComparison.OrdinalIgnoreCase);
        var video = path.EndsWith("/animeVideo.php", StringComparison.OrdinalIgnoreCase);
        if (!series && !video) return false;
        var sn = QueryValue(uri.Query, "sn");
        if (!long.TryParse(sn, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0) return false;
        link = new BahamutPageLink { IsSeries = series, Sn = id };
        return true;
    }

    private static async Task<DanmakuFetchResult> FetchBahamutPageAsync(BahamutPageLink link, CancellationToken ct)
    {
        var videoSn = link.IsSeries
            ? await ResolveBahamutSeriesAsync(link.Sn, ct).ConfigureAwait(false)
            : link.Sn;
        var canonical = "https://ani.gamer.com.tw/animeVideo.php?sn=" + videoSn.ToString(CultureInfo.InvariantCulture);
        var api = "https://api.gamer.com.tw/anime/v1/danmu.php?geo=TW%2CHK&videoSn=" + videoSn.ToString(CultureInfo.InvariantCulture);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Referrer = new Uri(canonical);
            request.Headers.TryAddWithoutValidation("Origin", "https://ani.gamer.com.tw");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new BiliException(0, "巴哈姆特动画疯弹幕加载失败（HTTP " + (int)response.StatusCode + "）");
            var text = ReadText(await ReadBahamutBytesAsync(response, timeout.Token).ConfigureAwait(false));
            var comments = ParseBahamut(text);
            if (comments.Count == 0) throw new BiliException(0, "该页面暂时没有可用的弹幕");
            return new DanmakuFetchResult { SourceUrl = canonical, Kind = "bahamut", Comments = comments };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BiliException(0, "巴哈姆特动画疯弹幕加载超时，请检查网络或代理");
        }
        catch (BiliException) { throw; }
        catch (JsonException)
        {
            throw new BiliException(0, "巴哈姆特动画疯弹幕数据解析失败");
        }
        catch (HttpRequestException)
        {
            throw new BiliException(0, "无法访问巴哈姆特动画疯，请检查网络或代理（部分地区可能受限）");
        }
    }

    private static async Task<long> ResolveBahamutSeriesAsync(long animeSn, CancellationToken ct)
    {
        var url = "https://ani.gamer.com.tw/animeRef.php?sn=" + animeSn.ToString(CultureInfo.InvariantCulture);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Referrer = new Uri("https://ani.gamer.com.tw/");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (TryParseBahamutVideoSn(response.RequestMessage?.RequestUri) is { } redirected) return redirected;
            if (!response.IsSuccessStatusCode)
                throw new BiliException(0, "巴哈姆特动画疯番剧页面加载失败（HTTP " + (int)response.StatusCode + "）");
            var html = ReadText(await ReadBahamutBytesAsync(response, timeout.Token).ConfigureAwait(false));
            var match = Regex.Match(html, @"animefun\.videoSn\s*=\s*(\d+)");
            if (!match.Success) match = Regex.Match(html, @"data-ani-video-sn=[""'](\d+)[""']");
            if (!match.Success) match = Regex.Match(html, @"animeVideo\.php\?[^""'<>\s]*sn=(\d+)");
            if (match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var videoSn) && videoSn > 0)
                return videoSn;
            throw new BiliException(0, "未能从该番剧页面解析出可播放的集数，请粘贴具体单集播放页链接");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BiliException(0, "巴哈姆特动画疯页面加载超时，请检查网络或代理");
        }
        catch (BiliException) { throw; }
        catch (HttpRequestException)
        {
            throw new BiliException(0, "无法访问巴哈姆特动画疯，请检查网络或代理（部分地区可能受限）");
        }
    }

    private static long? TryParseBahamutVideoSn(Uri? uri)
    {
        if (uri is null || !uri.Host.Equals("ani.gamer.com.tw", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.AbsolutePath.EndsWith("/animeVideo.php", StringComparison.OrdinalIgnoreCase)) return null;
        var sn = QueryValue(uri.Query, "sn");
        return long.TryParse(sn, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    private static async Task<byte[]> ReadBahamutBytesAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength is > MaxBytes)
            throw new BiliException(0, "巴哈姆特接口返回内容过大");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), token).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > MaxBytes) throw new BiliException(0, "巴哈姆特接口返回内容过大");
            buffer.Write(chunk, 0, read);
        }
        if (total == 0) throw new BiliException(0, "巴哈姆特接口返回了空内容");
        return buffer.ToArray();
    }

    private static List<Danmaku> ParseBahamut(string text)
    {
        try
        {
            return ParseBahamutCore(text);
        }
        catch (JsonException)
        {
            throw new BiliException(0, "巴哈姆特动画疯弹幕数据解析失败");
        }
    }

    private static List<Danmaku> ParseBahamutCore(string text)
    {
        var list = new List<Danmaku>();
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new BiliException(0, "巴哈姆特动画疯弹幕数据解析失败");
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var message = Str(error, "message").Trim();
            if (message.Length > 0) throw new BiliException(0, "巴哈姆特动画疯弹幕加载失败：" + message);
        }
        var items = new List<JsonElement>();
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (TryArray(data, "danmu", out var direct))
            {
                items = direct;
            }
            else if (data.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object &&
                     TryArray(nested, "danmu", out var deep))
            {
                items = deep;
            }
        }
        if (items.Count == 0 && !root.TryGetProperty("data", out _))
            throw new BiliException(0, "巴哈姆特动画疯弹幕数据解析失败");
        foreach (var el in items)
        {
            if (list.Count >= MaxComments) break;
            var body = Str(el, "text");
            if (string.IsNullOrWhiteSpace(body)) continue;
            var time = 0.0;
            if (el.TryGetProperty("time", out var tv))
            {
                var rawTime = double.NaN;
                if (tv.ValueKind == JsonValueKind.Number)
                {
                    if (!tv.TryGetDouble(out var parsedTime)) parsedTime = double.NaN;
                    rawTime = parsedTime;
                }
                else if (tv.ValueKind == JsonValueKind.String)
                {
                    rawTime = TryDouble(tv.GetString() ?? "", out var parsedTime) ? parsedTime : double.NaN;
                }
                if (!(rawTime >= 0) || !double.IsFinite(rawTime)) continue;
                // 巴哈姆特 units are deciseconds (time=12340 means 1234.0s).
                time = rawTime / 10.0;
            }
            var position = 0;
            if (el.TryGetProperty("position", out var pv))
            {
                if (pv.ValueKind == JsonValueKind.Number) pv.TryGetInt32(out position);
                else if (pv.ValueKind == JsonValueKind.String) position = ParseInt(pv.GetString() ?? "", 0);
            }
            var mode = position == 1 ? 5 : position == 2 ? 4 : 1;
            var size = 25;
            if (el.TryGetProperty("size", out var sv))
            {
                var rawSize = 1;
                if (sv.ValueKind == JsonValueKind.Number) sv.TryGetInt32(out rawSize);
                else if (sv.ValueKind == JsonValueKind.String) rawSize = ParseInt(sv.GetString() ?? "", 1);
                size = rawSize switch
                {
                    0 => 18,
                    1 => 25,
                    2 => 32,
                    >= 12 and <= 64 => rawSize,
                    _ => 25,
                };
            }
            var color = 0xFFFFFFu;
            if (el.TryGetProperty("color", out var cv)) color = ParseColor(cv);
            var uid = long.TryParse(Str(el, "userid"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var parsedUid) ? parsedUid : 0;
            list.Add(new Danmaku
            {
                Time = time,
                Mode = mode,
                Size = size,
                Color = color,
                Text = body,
                Uid = uid,
            });
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }

    public static async Task<List<Danmaku>> FetchAsync(string rawUrl, CancellationToken ct = default)
    {
        var url = (rawUrl ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new BiliException(0, "请输入有效的视频网址或弹幕地址");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new BiliException(0, "弹幕地址加载失败（HTTP " + (int)response.StatusCode + "）");
            if (response.Content.Headers.ContentLength is > MaxBytes)
                throw new BiliException(0, "弹幕文件过大（超过 32MB）");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), timeout.Token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                if (total > MaxBytes) throw new BiliException(0, "弹幕文件过大（超过 32MB）");
                buffer.Write(chunk, 0, read);
            }
            if (total == 0) throw new BiliException(0, "该地址返回了空内容");

            var text = ReadText(buffer.ToArray());
            var list = Parse(text);
            if (list.Count == 0)
            {
                if (LooksLikeHtml(text))
                    throw new BiliException(0, "该链接是网页而不是弹幕数据；请粘贴 B站视频/番剧或巴哈姆特动画疯播放页链接，或 B站 XML / 弹弹play JSON 地址");
                throw new BiliException(0, "没有从该地址解析到弹幕，请确认是 B站 XML 或弹弹play JSON 格式");
            }
            return list;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BiliException(0, "弹幕地址加载超时，请检查链接或网络");
        }
        catch (BiliException) { throw; }
        catch (HttpRequestException)
        {
            throw new BiliException(0, "无法访问该弹幕地址，请检查链接或网络");
        }
    }

    private static string ReadText(byte[] bytes)
    {
        var text = DecodeText(bytes);
        if (LooksLikePayload(text)) return text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

        // Lists served as a .so / downloaded XML are often compressed without an HTTP
        // Content-Encoding header. Bilibili uses zlib/raw deflate, other sites use gzip.
        for (var kind = 0; kind < 3; kind++)
        {
            if (kind == 0 && (bytes.Length < 2 || bytes[0] != 0x1F || bytes[1] != 0x8B)) continue;
            if (TryInflate(bytes, kind, out var inflated)) return inflated;
        }
        return text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
    }

    private static bool LooksLikeHtml(string text)
    {
        var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("<html", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryInflate(byte[] bytes, int kind, out string text)
    {
        text = "";
        try
        {
            using var input = new MemoryStream(bytes);
            using Stream zip = kind == 0
                ? new GZipStream(input, CompressionMode.Decompress)
                : kind == 1
                    ? new ZLibStream(input, CompressionMode.Decompress)
                    : new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[81920];
            var total = 0;
            while (true)
            {
                var read = zip.Read(chunk, 0, chunk.Length);
                if (read <= 0) break;
                total += read;
                if (total > MaxBytes) return false;
                output.Write(chunk, 0, read);
            }
            var candidate = DecodeText(output.ToArray());
            if (!LooksLikePayload(candidate)) return false;
            text = candidate.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool LooksLikePayload(string text)
    {
        var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith("<", StringComparison.Ordinal) ||
               trimmed.StartsWith("{", StringComparison.Ordinal) ||
               trimmed.StartsWith("[", StringComparison.Ordinal);
    }

    private static List<Danmaku> Parse(string text)
    {
        if (text.StartsWith("<", StringComparison.Ordinal)) return ParseXml(text);
        if (text.StartsWith("{", StringComparison.Ordinal) || text.StartsWith("[", StringComparison.Ordinal))
            return ParseJson(text);
        throw new BiliException(0, "不支持的弹幕格式，请使用 B站 XML 或弹弹play JSON 地址");
    }

    private static List<Danmaku> ParseXml(string text)
    {
        var list = new List<Danmaku>();
        var search = 0;
        while (list.Count < MaxComments)
        {
            var open = text.IndexOf("<d ", search, StringComparison.Ordinal);
            if (open < 0) break;
            var pStart = text.IndexOf("p=\"", open, StringComparison.Ordinal);
            var quote = '"';
            if (pStart < 0)
            {
                pStart = text.IndexOf("p='", open, StringComparison.Ordinal);
                quote = '\'';
            }
            if (pStart < 0) break;
            pStart += 3;
            var pEnd = text.IndexOf(quote, pStart);
            if (pEnd < 0) break;
            var close = text.IndexOf('>', pEnd);
            if (close < 0) break;
            var end = text.IndexOf("</d>", close, StringComparison.Ordinal);
            if (end < 0) break;
            var attr = text.Substring(pStart, pEnd - pStart);
            var content = text.Substring(close + 1, end - close - 1);
            search = end + 4;

            var parts = attr.Split(',');
            if (parts.Length < 4) continue;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time)) continue;
            if (!(time >= 0) || double.IsInfinity(time)) continue;
            var comment = content.Length > 0 ? System.Net.WebUtility.HtmlDecode(content) : "";
            if (comment.Length == 0) continue;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode)) mode = 1;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size <= 0) size = 25;
            if (!uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var color)) color = 0xFFFFFF;
            if (color > 0xFFFFFF) color = 0xFFFFFF;
            var uid = parts.Length > 6 && long.TryParse(parts[6], out var parsedUid) ? parsedUid : 0;
            list.Add(new Danmaku
            {
                Time = time,
                Mode = mode,
                Size = Math.Clamp(size, 12, 64),
                Color = color,
                Text = comment,
                Uid = uid,
            });
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }

    private static List<Danmaku> ParseJson(string text)
    {
        var list = new List<Danmaku>();
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var items = FindItems(doc.RootElement);
            if (items is null) return list;
            foreach (var el in items)
            {
                if (list.Count >= MaxComments) break;
                var d = ParseJsonItem(el);
                if (d is not null) list.Add(d);
            }
        }
        catch (JsonException)
        {
            throw new BiliException(0, "弹幕 JSON 解析失败，请检查地址内容");
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }

    private static List<JsonElement>? FindItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            var arr = new List<JsonElement>();
            foreach (var el in root.EnumerateArray()) arr.Add(el);
            return arr;
        }
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (TryArray(root, "comments", out var comments)) return comments;
        if (TryArray(root, "danmaku", out var danmaku)) return danmaku;
        if (root.TryGetProperty("data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Array)
            {
                var arr = new List<JsonElement>();
                foreach (var el in data.EnumerateArray()) arr.Add(el);
                return arr;
            }
            if (data.ValueKind == JsonValueKind.Object && TryArray(data, "comments", out var nested))
                return nested;
        }
        return null;
    }

    private static bool TryArray(JsonElement obj, string name, out List<JsonElement> list)
    {
        list = new List<JsonElement>();
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return false;
        foreach (var el in arr.EnumerateArray()) list.Add(el);
        return true;
    }

    private static Danmaku? ParseJsonItem(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;

        // 弹弹play / Bilibili JSON exports: { "p": "time,mode,...", "m": "text" }
        var p = Str(el, "p");
        if (p.Length > 0)
        {
            var parts = p.Split(',');
            var text = Str(el, "m");
            if (text.Length == 0) text = Str(el, "text");
            if (text.Length == 0) return null;
            if (parts.Length >= 3 && TryDouble(parts[0], out var dTime) && dTime >= 0 && double.IsFinite(dTime))
            {
                if (HasProp(el, "m"))
                {
                    // 弹弹play p: time,type,color
                    var rawType = ParseInt(parts[1], 1);
                    var dpColor = TryUint(parts[2], out var dpRaw) ? (dpRaw > 0xFFFFFF ? 0xFFFFFF : dpRaw) : 0xFFFFFF;
                    return new Danmaku
                    {
                        Time = dTime,
                        Mode = rawType is 4 or 5 ? rawType : 1,
                        Size = 25,
                        Color = dpColor,
                        Text = text,
                    };
                }
                // Bilibili p: time,mode,size,color,...
                if (parts.Length >= 4)
                {
                    var biliMode = ParseInt(parts[1], 1);
                    var biliSize = ParseInt(parts[2], 25);
                    var biliColor = TryUint(parts[3], out var biliRaw) ? (biliRaw > 0xFFFFFF ? 0xFFFFFF : biliRaw) : 0xFFFFFF;
                    return new Danmaku
                    {
                        Time = dTime,
                        Mode = biliMode is >= 1 and <= 8 ? biliMode : 1,
                        Size = Math.Clamp(biliSize > 0 ? biliSize : 25, 12, 64),
                        Color = biliColor,
                        Text = text,
                    };
                }
            }
        }

        // Generic JSON records: { "time": 12.5, "text": "...", "mode": 1, "color": 16777215 }
        var body = Str(el, "text");
        if (body.Length == 0) body = Str(el, "m");
        if (body.Length == 0) body = Str(el, "content");
        if (body.Length == 0) return null;
        var time = 0.0;
        var foundTime = false;
        foreach (var name in new[] { "time", "t", "stime" })
        {
            if (!el.TryGetProperty(name, out var tv)) continue;
            if (tv.ValueKind == JsonValueKind.Number && tv.TryGetDouble(out var num)) { time = num; foundTime = true; break; }
            if (tv.ValueKind == JsonValueKind.String && TryDouble(tv.GetString() ?? "", out var parsed))
            {
                time = parsed; foundTime = true; break;
            }
        }
        if (!foundTime || !(time >= 0) || !double.IsFinite(time)) return null;

        var mode = 1;
        if (el.TryGetProperty("mode", out var mv) || el.TryGetProperty("type", out mv))
        {
            if (mv.ValueKind == JsonValueKind.Number && mv.TryGetInt32(out var mi)) mode = mi;
            else if (mv.ValueKind == JsonValueKind.String)
            {
                var ms = (mv.GetString() ?? "").Trim().ToLowerInvariant();
                mode = ms switch
                {
                    "top" or "5" => 5,
                    "bottom" or "4" => 4,
                    _ => int.TryParse(ms, out var parsedMode) ? parsedMode : 1,
                };
            }
        }
        var size = 25;
        if (el.TryGetProperty("size", out var sv) || el.TryGetProperty("fontSize", out sv))
        {
            if (sv.ValueKind == JsonValueKind.Number && sv.TryGetInt32(out var si)) size = si;
            else if (sv.ValueKind == JsonValueKind.String && int.TryParse(sv.GetString(), out var parsedSize)) size = parsedSize;
        }
        var colorValue = 0xFFFFFFu;
        if (el.TryGetProperty("color", out var cv) || el.TryGetProperty("colour", out cv))
            colorValue = ParseColor(cv);
        return new Danmaku
        {
            Time = time,
            Mode = mode is >= 1 and <= 8 ? mode : 1,
            Size = Math.Clamp(size, 12, 64),
            Color = colorValue,
            Text = body,
        };
    }

    private static bool HasProp(JsonElement el, string name) => el.TryGetProperty(name, out _);

    private static string Str(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    private static bool TryDouble(string raw, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static int ParseInt(string raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static bool TryUint(string raw, out uint value) =>
        uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static uint ParseColor(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetUInt32(out var num) ? (num > 0xFFFFFF ? 0xFFFFFF : num) : 0xFFFFFF;
        if (el.ValueKind != JsonValueKind.String) return 0xFFFFFF;
        var raw = (el.GetString() ?? "").Trim();
        if (raw.Length == 0) return 0xFFFFFF;
        if (raw.StartsWith("#", StringComparison.Ordinal)) raw = raw.Substring(1);
        else if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(2);
        if (uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return hex > 0xFFFFFF ? 0xFFFFFF : hex;
        if (uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
            return dec > 0xFFFFFF ? 0xFFFFFF : dec;
        return 0xFFFFFF;
    }
}
