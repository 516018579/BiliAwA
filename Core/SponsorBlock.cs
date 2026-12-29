using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace BiliAwA.Core;

/// <summary>One community-annotated skippable segment from BilibiliSponsorBlock.</summary>
public sealed class SponsorSegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Category { get; set; } = "";
}

/// <summary>
/// Minimal client for the BilibiliSponsorBlock (社区空降助手) skip database. Fetches the
/// segments of one video part and caches the result for a few minutes so switching
/// quality or reopening the same video does not hit the community server again.
/// </summary>
public static class SponsorBlock
{
    // Official read-write nodes from the public BilibiliSponsorBlock server list; a
    // failed node falls through to the next one within one shared timeout budget.
    private static readonly string[] Servers =
    {
        "https://bsb.prts.cc",
        "https://bsb.mugendaimewtype.com",
        "https://bsb.958008.xyz",
    };

    // Categories whose action is a time range skip. Mute-only and full-video labels
    // are not part of the player's skip feature.
    private static readonly HashSet<string> SkipCategories = new(StringComparer.Ordinal)
    {
        "sponsor", "selfpromo", "interaction", "intro", "outro",
        "preview", "filler", "padding", "music_offtopic",
    };

    private static readonly HttpClient Http = CreateHttp();
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private sealed class CacheEntry
    {
        public DateTime At;
        public List<SponsorSegment> Segments = new();
    }

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { UseProxy = true, Proxy = NetworkProxy.Shared };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BiliAwA/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        return client;
    }

    /// <summary>
    /// Segments for a video part (empty when the server has none or cannot be reached).
    /// Only the skip action is requested; <paramref name="cid"/> keeps multi-part
    /// videos from applying another part's timestamps.
    /// </summary>
    public static async Task<List<SponsorSegment>> SponsorSegmentsAsync(string bvid, long cid,
        string? server = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(bvid)) return new List<SponsorSegment>();
        // A manually entered address replaces the built-in node list; blank or invalid
        // input falls back to the defaults.
        var custom = NormalizeServer(server);
        var key = bvid + ":" + cid.ToString(CultureInfo.InvariantCulture) + ":" + (custom.Length > 0 ? custom : "auto");
        if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
            return hit.Segments;

        var result = new List<SponsorSegment>();
        var sawResponse = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var url = "/api/skipSegments?videoID=" + Uri.EscapeDataString(bvid);
            var nodes = custom.Length > 0 ? new[] { custom } : Servers;
            foreach (var node in nodes)
            {
                try
                {
                    using var resp = await Http.GetAsync(node + url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                        .ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.NotFound) { result = new List<SponsorSegment>(); sawResponse = true; break; }
                    if (!resp.IsSuccessStatusCode) continue;
                    var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    result = Parse(body, cid);
                    sawResponse = true;
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* unreachable node, try the next one */ }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* best effort: no annotations is the same as none found */ }

        // A total network failure must not keep an empty list cached for ten minutes.
        if (sawResponse) Cache[key] = new CacheEntry { At = DateTime.UtcNow, Segments = result };
        return result;
    }

    /// <summary>Reduces a user-typed server address to its origin (scheme + host + port).</summary>
    private static string NormalizeServer(string? server)
    {
        if (string.IsNullOrWhiteSpace(server)) return "";
        if (!Uri.TryCreate(server.Trim(), UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
        if (string.IsNullOrEmpty(uri.Host)) return "";
        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// Checks a server address (or the built-in nodes when blank) with a real lookup for a
    /// known public sample video. Returns the number of skip segments it serves.
    /// </summary>
    public static async Task<int> TestServerAsync(string? server = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(server))
        {
            var normalized = NormalizeServer(server);
            if (normalized.Length == 0) throw new InvalidOperationException("地址格式无效");
            server = normalized;
        }
        else server = "";
        var nodes = server.Length > 0 ? new[] { server } : Servers;
        var url = "/api/skipSegments?videoID=" + Uri.EscapeDataString("BV1bY4y1v7Mb");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var lastError = "";
        foreach (var node in nodes)
        {
            try
            {
                using var resp = await Http.GetAsync(node + url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound) return 0;
                if (!resp.IsSuccessStatusCode)
                {
                    lastError = "HTTP " + (int)resp.StatusCode;
                    continue;
                }
                var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    lastError = "返回内容不是片段列表";
                    continue;
                }
                return Parse(body, 564881041).Count;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { lastError = "请求超时"; }
            catch (JsonException) { lastError = "返回内容不是有效 JSON"; }
            catch (Exception ex) { lastError = ex.Message; }
        }
        throw new InvalidOperationException(lastError.Length > 0 ? lastError : "无法连接");
    }

    private static List<SponsorSegment> Parse(string json, long cid)
    {
        var list = new List<SponsorSegment>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var cidText = cid.ToString(CultureInfo.InvariantCulture);
            foreach (var item in ((JsonElement?)doc.RootElement).Items())
            {
                var action = item.Str("actionType");
                if (action.Length > 0 && action != "skip") continue;
                var category = item.Str("category");
                if (!SkipCategories.Contains(category)) continue;
                var segCid = item.Str("cid");
                if (segCid.Length > 0 && segCid != cidText) continue;
                var segment = item.Arr("segment");
                if (segment.Count < 2) continue;
                var start = ((JsonElement?)segment[0]).Dbl();
                var end = ((JsonElement?)segment[1]).Dbl();
                if (double.IsNaN(start) || double.IsNaN(end) || end <= start) continue;
                list.Add(new SponsorSegment { Start = start, End = end, Category = category });
            }
        }
        catch { /* malformed payload -> treat as no annotations */ }
        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        return list;
    }
}
