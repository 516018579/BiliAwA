using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BiliAwA.Core;

/// <summary>One danmaku episode matched on 弹弹play for a video part.</summary>
public sealed class DandanplayMatch
{
    public long EpisodeId { get; set; }
    public string AnimeTitle { get; set; } = "";
    public string EpisodeTitle { get; set; } = "";
    public List<Danmaku> Comments { get; set; } = new();
}

/// <summary>
/// Best-effort client for 弹弹play's open danmaku database (through a public relay).
/// A Bilibili title is cleaned into candidate keywords (fan-sub, quality tags and episode
/// markers stripped), the closest anime and episode are chosen conservatively, and the
/// episode's danmaku are returned in the same shape as Bilibili's own.
/// </summary>
public static class Dandanplay
{
    // Public relay in front of api.dandanplay.net; it needs no app-id/secret handshake.
    private const string BaseUrl = "https://ddplay.retr0.xyz";
    private const string ProxyToken = "8TUf1AYTwQFjGv";
    // Animeko's public subject index accepts Chinese and Japanese titles; used only to
    // resolve aliases, because the 弹弹play search endpoint indexes official titles only.
    private static readonly string[] AniBaseUrls =
    {
        "https://api.animeko.org",
        "https://danmaku-cn.myani.org",
    };
    private const int AniSubjectLimit = 2;

    /// <summary>Generate at most this many search requests for one title.</summary>
    private const int MaxKeywordTries = 12;
    /// <summary>A result whose longest common substring with the keyword is shorter is irrelevant.</summary>
    private const int MinLcs = 3;
    private const int MinKeywordLen = 3;
    private const int WindowMinLen = 6;
    private const int WindowMaxLen = 14;

    private static readonly HttpClient Http = CreateHttp();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MissTtl = TimeSpan.FromMinutes(2);

    /// <summary>One anime returned by 弹弹play's search API.</summary>
    public sealed class DandanplayAnime
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>One episode of a <see cref="DandanplayAnime"/>.</summary>
    public sealed class DandanplayEpisode
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime At, List<DandanplayAnime> Value)> SearchCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (DateTime At, List<DandanplayEpisode> Value)> EpisodeCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<long, (DateTime At, List<Danmaku> Value)> CommentCache = new();
    private static readonly Dictionary<string, (DateTime At, DandanplayMatch? Value)> ResultCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (DateTime At, List<(string Name, string Cn)> Value)> SubjectCache = new(StringComparer.Ordinal);

    private static readonly Regex[] EpisodeMarkers =
    {
        // Ranges first, otherwise "第1~4话" would only lose its second half.
        new Regex("第\\s*[0-9]+(?:\\.[0-9]+)?\\s*[~～\\-–—至到]\\s*[0-9]+(?:\\.[0-9]+)?\\s*[集话話期回]"),
        new Regex("第\\s*[0-9]+(?:\\.[0-9]+)?\\s*[集话話期回]"),
        new Regex("全\\s*[0-9]+\\s*[集话話期回]"),
        new Regex("[0-9]+(?:\\.[0-9]+)?\\s*[~～\\-–—至到]\\s*[0-9]+(?:\\.[0-9]+)?\\s*[集话話期回]"),
        new Regex("\\[\\s*[0-9]+(?:\\.[0-9]+)?\\s*\\]"),
        // ECMAScript semantics for \b, so CJK neighbours behave like the reference JS.
        new Regex("\\bEP?\\.?\\s*[0-9]+\\b", RegexOptions.IgnoreCase | RegexOptions.ECMAScript),
    };

    private static readonly Regex StatusWords =
        new("(?:每周|每週|周更|週更|周更新|更新至|更新到|连载中|連載中|已完结|已完結)");

    private static readonly Regex TechTags =
        new("\\b(?:4K|8K|1080P|720P|2160P|HDR|HEVC|AVC|BDRip|BluRay|WEB-?DL)\\b",
            RegexOptions.IgnoreCase | RegexOptions.ECMAScript);

    private static readonly Regex TechTagsCn =
        new("(?:超清|蓝光(?:原盘)?|高清|极清|原画|杜比视界|60帧|120帧)");

    private const string EdgePunct = "[\\s\\/／\\-–—_：:、,，.。!！?？|~～【】［］\\[\\]（）()《》<>『』「」“”\"'‘’]+";
    private const string SquashChars = "[\\s\\u3000\\-–—_：:、,，.。!！?？|~～【】\\[\\]（）()《》<>『』「」“”・·'’\"]+";
    private const string SegmentsSep = "[\\s\\u3000\\-–—_:：、,，.。!！?？|~～【】\\[\\]（）()《》<>『』「」“”・·]+";

    private static readonly Regex SquashRegex = new(SquashChars);
    private static readonly Regex SegmentsRegex = new(SegmentsSep);
    private static readonly Regex WhitespaceRegex = new("\\s+");

    private static readonly (string Open, string Close)[] BracketPairs =
    {
        ("【", "】"), ("［", "］"), ("[", "]"), ("（", "）"), ("(", ")"),
        ("《", "》"), ("<", ">"), ("『", "』"), ("「", "」"), ("〖", "〗"),
    };

    private static readonly Dictionary<string, int> CnDigits = new()
    {
        ["零"] = 0, ["一"] = 1, ["二"] = 2, ["两"] = 2, ["三"] = 3, ["四"] = 4,
        ["五"] = 5, ["六"] = 6, ["七"] = 7, ["八"] = 8, ["九"] = 9,
    };

    private static readonly Dictionary<int, string> Roman = new()
    {
        [2] = "II", [3] = "III", [4] = "IV", [5] = "V",
        [6] = "VI", [7] = "VII", [8] = "VIII", [9] = "IX", [10] = "X",
    };

    private static readonly Dictionary<string, int> RomanToNumber =
        Roman.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { UseProxy = true, Proxy = NetworkProxy.Shared };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BiliAwA/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        return client;
    }

    /// <summary>
    /// Searches 弹弹play for the video part described by <paramref name="title"/> /
    /// <paramref name="partName"/> and returns the matched episode's danmaku, or null when
    /// nothing matches confidently. Never throws for network / parsing problems.
    /// </summary>
    public static async Task<DandanplayMatch?> FetchAsync(string title, string partName, int pageNo,
        int pageCount, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        var compound = SplitCompoundTitle(title);
        var seriesName = compound?.SeriesName ?? title;
        string episode = EpisodeOf(partName, pageNo, pageCount);
        if (episode.Length == 0) episode = compound?.Episode ?? "";

        var cacheKey = (seriesName + "|" + episode).ToLowerInvariant();
        lock (Gate)
        {
            if (ResultCache.TryGetValue(cacheKey, out var hit))
            {
                var ttl = hit.Value is null ? MissTtl : CacheTtl;
                if (DateTime.UtcNow - hit.At < ttl) return hit.Value;
            }
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        DandanplayMatch? result = null;
        try
        {
            result = await ResolveAsync(seriesName, episode, budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { result = null; }
        catch { result = null; }

        lock (Gate)
        {
            if (ResultCache.Count > 64) ResultCache.Clear();
            ResultCache[cacheKey] = (DateTime.UtcNow, result);
        }
        return result;
    }

    /// <summary>
    /// Manual search: searches 弹弹play with the keyword exactly as typed (no candidate
    /// generation) and sorts the hits by similarity to the keyword, so the popup can show
    /// the user a small, relevant list to pick the anime and episode from.
    /// </summary>
    public static async Task<List<DandanplayAnime>> SearchAsync(string keyword, CancellationToken ct = default)
    {
        var text = (keyword ?? "").Trim();
        if (Squash(text).Length < 2) return new List<DandanplayAnime>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var list = await SearchAnimeAsync(text, budget.Token).ConfigureAwait(false);
        // 弹弹play only indexes its official titles, so a Chinese alias such as 「魂环」
        // finds nothing there. Resolve the query to official names via Animeko's subject
        // index and search each alias, like Animeko does for its fuzzy matching.
        if (list.Count == 0)
        {
            var aliases = await SearchByAliasesAsync(text, budget.Token).ConfigureAwait(false);
            if (aliases.Count > 0) return aliases;
        }
        list.Sort((a, b) =>
            LongestCommonSubstring(text, b.Name).CompareTo(LongestCommonSubstring(text, a.Name)));
        return list;
    }

    /// <summary>Episode list of one anime picked from <see cref="SearchAsync"/>.</summary>
    public static Task<List<DandanplayEpisode>> EpisodesOfAsync(string animeId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(animeId)) return Task.FromResult(new List<DandanplayEpisode>());
        return EpisodesAsync(animeId, ct);
    }

    /// <summary>Danmaku of one episode picked from <see cref="EpisodesOfAsync"/>.</summary>
    public static Task<List<Danmaku>> CommentsOfAsync(long episodeId, CancellationToken ct = default)
    {
        if (episodeId <= 0) return Task.FromResult(new List<Danmaku>());
        return CommentsAsync(episodeId, ct);
    }

    /// <summary>Best guess of a search keyword for a Bilibili title (fan-sub / quality / episode
    /// markers stripped); used to prefill the manual search box.</summary>
    public static string GuessKeyword(string title)
    {
        var raw = (title ?? "").Trim();
        if (raw.Length == 0) return "";
        var compound = SplitCompoundTitle(raw);
        return CleanTitle(compound?.SeriesName ?? raw);
    }

    private static async Task<DandanplayMatch?> ResolveAsync(string seriesName, string episode, CancellationToken ct)
    {
        var keywords = BuildKeywords(seriesName);
        if (keywords.Count == 0) return null;
        var title = CleanTitle(seriesName);

        foreach (var keyword in keywords)
        {
            if (ct.IsCancellationRequested) return null;
            List<DandanplayAnime> list;
            try
            {
                list = await SearchAnimeAsync(keyword, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return null; }
            catch { continue; }

            var need = Math.Min(MinLcs, Squash(keyword).Length);
            var relevant = list.Where(o => LongestCommonSubstring(keyword, o.Name) >= need).ToList();
            // A single result is probably the right one even when the title uses an alias.
            if (relevant.Count == 0 && list.Count == 1) relevant = list;
            if (relevant.Count == 0) continue;

            var want = SeasonOf(title);
            var ranked = relevant
                .OrderByDescending(o => want is not null && SeasonOf(o.Name) == want)
                .ThenByDescending(o => LongestCommonSubstring(title, o.Name))
                .ToList();

            var anime = ChooseAnime(ranked, seriesName);
            if (anime is null) continue;

            List<DandanplayEpisode> episodes;
            try
            {
                episodes = await EpisodesAsync(anime.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return null; }
            catch { continue; }
            if (episodes.Count == 0) continue;

            var chosen = ChooseEpisode(episodes, episode);
            if (chosen is null) continue;

            List<Danmaku> comments;
            try
            {
                comments = await CommentsAsync(chosen.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return null; }
            catch { continue; }
            if (comments.Count == 0) continue;

            return new DandanplayMatch
            {
                EpisodeId = chosen.Id,
                AnimeTitle = anime.Name,
                EpisodeTitle = chosen.Name,
                Comments = comments,
            };
        }
        return null;
    }

    private static DandanplayAnime? ChooseAnime(List<DandanplayAnime> animes, string seriesName)
    {
        var target = NormalizeName(seriesName);
        if (target.Length > 0)
        {
            foreach (var a in animes)
                if (NormalizeName(a.Name) == target) return a;
        }

        var want = SeasonOf(seriesName);
        if (want is not null)
        {
            var same = animes.Where(o => SeasonOf(o.Name) == want).ToList();
            if (same.Count == 1) return same[0];
            if (same.Count > 1) return null;

            // Some libraries keep every season in one entry (no season marker).
            var seasonless = animes.Where(o => SeasonOf(o.Name) is null).ToList();
            if (seasonless.Count == 1 && seasonless.Count == animes.Count) return seasonless[0];
            return null;
        }

        return animes.Count == 1 ? animes[0] : null;
    }

    private static DandanplayEpisode? ChooseEpisode(List<DandanplayEpisode> episodes, string episode)
    {
        if (episode.Length > 0)
        {
            var number = Regex.Match(episode, "[0-9]+(?:\\.[0-9]+)?");
            if (number.Success)
            {
                if (double.TryParse(number.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    var target = value.ToString(CultureInfo.InvariantCulture);
                    var escaped = Regex.Escape(target);
                    var strong = new Regex("第\\s*0*" + escaped + "\\s*[集话話期回]");
                    foreach (var e in episodes) if (strong.IsMatch(e.Name)) return e;
                    var loose = new Regex("(^|[^0-9])0*" + escaped + "([^0-9]|$)");
                    foreach (var e in episodes) if (loose.IsMatch(e.Name)) return e;
                }
            }
            else
            {
                foreach (var e in episodes)
                    if (e.Name.Contains(episode, StringComparison.Ordinal)) return e;
            }
        }
        return episodes.Count == 1 ? episodes[0] : null;
    }

    /// <summary>Episode label derived from the part name; multi-part pages use their part title.</summary>
    private static string EpisodeOf(string partName, int pageNo, int pageCount)
    {
        if (pageCount <= 1) return "";
        var raw = (partName ?? "").Trim();
        if (Regex.IsMatch(raw, "^[0-9]+(?:\\.[0-9]+)?$")
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return value.ToString(CultureInfo.InvariantCulture);
        return raw.Length > 0 ? raw : pageNo.ToString(CultureInfo.InvariantCulture);
    }

    private static (string SeriesName, string Episode)? SplitCompoundTitle(string raw)
    {
        var title = (raw ?? "").Trim();
        if (title.Length == 0) return null;

        var marker = new Regex("第\\s*([0-9]+(?:\\.[0-9]+)?|[零一二两三四五六七八九十]+)\\s*[集话話期回]");
        var marks = new List<(int Index, int End, string Episode)>();
        foreach (Match match in marker.Matches(title))
        {
            var num = match.Groups[1].Value;
            var episode = Regex.IsMatch(num, "^[0-9]")
                && double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value.ToString(CultureInfo.InvariantCulture)
                : num;
            marks.Add((match.Index, match.Index + match.Length, episode));
        }
        if (marks.Count == 0) return null;

        var last = marks[^1];
        var prevEnd = marks.Count > 1 ? marks[^2].End : 0;
        var series = title.Substring(prevEnd, last.Index - prevEnd);
        series = StripBracketChars(series);
        if (marks.Count > 1)
        {
            var parts = Segments(series);
            if (parts.Count > 0)
            {
                var longest = parts[0];
                foreach (var p in parts) if (p.Length > longest.Length) longest = p;
                series = longest;
            }
        }
        series = series.Trim();
        if (CleanTitle(series).Length == 0)
            series = CleanTitle(title.Substring(last.End));
        if (series.Length == 0) return null;
        return (series, last.Episode);
    }

    private static string StripBracketChars(string text)
    {
        var output = text;
        foreach (var (open, close) in BracketPairs)
            output = output.Replace(open, " ").Replace(close, " ");
        return output;
    }

    private static string CleanTitle(string? raw)
    {
        var title = (raw ?? "").Trim();
        foreach (var pattern in EpisodeMarkers) title = pattern.Replace(title, " ");
        title = StatusWords.Replace(title, " ");
        title = DropTechTags(title);
        title = Regex.Replace(title, "\\s*[-_|]\\s*(在线观看|線上看|免费观看|高清).*$", " ");
        title = StripBracketChars(title);
        title = Regex.Replace(title, "^" + EdgePunct, "");
        title = Regex.Replace(title, EdgePunct + "$", "");
        title = DropTechTags(title);
        title = Regex.Replace(title, "^" + EdgePunct, "");
        title = Regex.Replace(title, EdgePunct + "$", "");
        return WhitespaceRegex.Replace(title, " ").Trim();
    }

    /// <summary>Drops whole segments that consist only of quality/codec tags.</summary>
    private static string DropTechTags(string title)
    {
        var parts = Regex.Split(title, "([\\s\\u3000\\/／|·、]+)");
        var touched = false;
        var kept = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Trim().Length == 0)
            {
                kept.Add(part);
                continue;
            }
            var stripped = TechTagsCn.Replace(TechTags.Replace(part, " "), " ").Trim();
            if (stripped.Length == 0)
            {
                touched = true;
                kept.Add(" ");
            }
            else kept.Add(part);
        }
        return touched ? string.Join(" ", kept) : title;
    }

    private static string Squash(string? title) => SquashRegex.Replace(title ?? "", "");

    private static List<string> Segments(string title) =>
        SegmentsRegex.Split(title).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    private static string Half(string text, bool head)
    {
        var middle = (int)Math.Ceiling(text.Length / 2.0);
        return head ? text.Substring(0, middle) : text.Substring(middle);
    }

    private static bool IsNoiseSegment(string text)
    {
        var key = Squash(text);
        if (key.Length == 0) return true;
        if (Regex.IsMatch(key, "^第?[0-9一二两三四五六七八九十]+[季期部]$")) return true;
        if (Regex.IsMatch(key, "^[0-9]{1,3}$")) return true;
        var trimmed = text.Trim();
        foreach (var marker in EpisodeMarkers)
        {
            // Reuse the marker pattern with anchors; ECMAScript flags keep \b JS-like.
            var anchored = new Regex("^(?:" + marker + ")$", marker.Options);
            if (anchored.IsMatch(trimmed)) return true;
        }
        return DropTechTags(text).Trim().Length == 0;
    }

    private static int? ParseCount(string text)
    {
        if (Regex.IsMatch(text, "^[0-9]+$"))
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        var tensAt = text.IndexOf('十');
        if (tensAt < 0)
            return text.Length == 1 && CnDigits.TryGetValue(text, out var d) ? d : null;
        var head = text.Substring(0, tensAt);
        var tail = text.Substring(tensAt + 1);
        int? tens = head.Length > 0 ? (CnDigits.TryGetValue(head, out var t) ? t : null) : 1;
        int? ones = tail.Length > 0 ? (CnDigits.TryGetValue(tail, out var o) ? o : null) : 0;
        if (tens is null || ones is null) return null;
        return tens * 10 + ones;
    }

    private static int? SeasonNumber(string title)
    {
        var match = Regex.Match(title, "第\\s*([0-9]+|[零一二两三四五六七八九十]+)\\s*[季期部]");
        return match.Success ? ParseCount(match.Groups[1].Value) : null;
    }

    private static List<string> SeasonVariants(string title)
    {
        var variants = new List<string>();
        var season = SeasonNumber(title);
        if (season is null) return variants;
        var marked = Regex.Match(title, "第\\s*(?:[0-9]+|[零一二两三四五六七八九十]+)\\s*[季期部]");
        if (!marked.Success) return variants;
        var head = title.Substring(0, marked.Index).Trim();
        var tail = title.Substring(marked.Index + marked.Length).Trim();
        if (head.Length == 0) return variants;
        var joined = tail.Length > 0 ? head + " " + tail : head;
        variants.Add($"{joined} {season}");
        if (Roman.TryGetValue(season.Value, out var roman)) variants.Add($"{joined} {roman}");
        variants.Add($"{joined} Season {season}");
        variants.Add($"{joined} S{season}");
        return variants;
    }

    private static int? SeasonOf(string title)
    {
        var marked = Regex.Match(title, "第\\s*([0-9]+|[零一二两三四五六七八九十]+)\\s*[季期部]");
        if (marked.Success) return ParseCount(marked.Groups[1].Value);
        var english = Regex.Match(title, "\\b(?:season|s)\\s*([0-9]{1,2})\\b",
            RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
        if (english.Success && int.TryParse(english.Groups[1].Value, out var s)) return s;
        var roman = Regex.Match(title,
            "(?:^|[\\s\\u3000：:·・、,，\\-–—_~～])(II|III|IV|V|VI|VII|VIII|IX|X)$",
            RegexOptions.IgnoreCase);
        if (roman.Success && RomanToNumber.TryGetValue(roman.Groups[1].Value, out var r)) return r;
        var trailing = Regex.Match(title, "(?:^|[\\s\\u3000：:·・、,，\\-–—_~～])([2-9])$");
        return trailing.Success ? trailing.Groups[1].Value[0] - '0' : null;
    }

    private static string NormalizeName(string name) => Squash(name).ToLowerInvariant();

    private static int LongestCommonSubstring(string a, string b)
    {
        var x = Squash(a);
        var y = Squash(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        var prev = new int[y.Length + 1];
        var cur = new int[y.Length + 1];
        var best = 0;
        for (var i = 1; i <= x.Length; i++)
        {
            Array.Clear(cur, 0, cur.Length);
            for (var j = 1; j <= y.Length; j++)
            {
                if (x[i - 1] != y[j - 1]) continue;
                cur[j] = prev[j - 1] + 1;
                if (cur[j] > best) best = cur[j];
            }
            (prev, cur) = (cur, prev);
        }
        return best;
    }

    /// <summary>Generates candidate keywords, most exact first; the list is capped.</summary>
    private static List<string> BuildKeywords(string rawTitle)
    {
        var result = new List<string>();
        var title = CleanTitle(rawTitle);
        if (title.Length == 0) return result;

        var all = Segments(title);
        var meaningful = all.Where(s => !IsNoiseSegment(s)).ToList();
        var pool = meaningful.Count > 0 ? meaningful : all;
        if (pool.Count == 0) return result;

        var longest = pool.OrderByDescending(s => s.Length).First();
        var first = pool[0];

        var candidates = new List<string> { title, Squash(title) };
        candidates.AddRange(SeasonVariants(title));
        candidates.Add(longest);
        if (longest.Length >= 6) candidates.Add(Half(longest, true));
        candidates.Add(first);
        if (longest.Length >= 6) candidates.Add(Half(longest, false));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Push(string? raw, int minLength)
        {
            var text = (raw ?? "").Trim();
            if (text.Length < minLength) return;
            var key = Squash(text);
            if (key.Length == 0 || !seen.Add(key)) return;
            result.Add(text);
        }

        for (var i = 0; i < candidates.Count && result.Count < MaxKeywordTries; i++)
            Push(candidates[i], i == 0 ? 2 : MinKeywordLen);

        if (longest.Length > 0 && result.Count < MaxKeywordTries)
        {
            var budget = MaxKeywordTries - result.Count;
            var length = Math.Max(WindowMinLen, Math.Min(WindowMaxLen, longest.Length / 2));
            var total = longest.Length - length + 1;
            if (total > 0)
            {
                var stride = Math.Max(1, (int)Math.Ceiling((double)total / budget));
                for (var offset = 0; offset < total && result.Count < MaxKeywordTries; offset += stride)
                    Push(longest.Substring(offset, length), MinKeywordLen);
            }
        }
        return result;
    }

    private static string JsonString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };
    }

    private static async Task<T?> GetAsync<T>(string path, Func<string, T?> parse, CancellationToken ct)
        where T : class
    {
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        reqCts.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        request.Headers.TryAddWithoutValidation("X-Proxy-Token", ProxyToken);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, reqCts.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var body = await response.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        try { return parse(body); }
        catch (JsonException) { return null; }
    }

    private static async Task<T?> GetAbsoluteAsync<T>(string url, Func<string, T?> parse, CancellationToken ct)
        where T : class
    {
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        reqCts.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, reqCts.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var body = await response.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        try { return parse(body); }
        catch (JsonException) { return null; }
    }

    private static async Task<List<DandanplayAnime>> SearchByAliasesAsync(string keyword, CancellationToken ct)
    {
        var allSubjects = await SearchAniSubjectsAsync(keyword, ct).ConfigureAwait(false);
        if (allSubjects.Count == 0) return new List<DandanplayAnime>();
        // The subject index is fuzzy, so only accept subjects that actually share part of
        // the query title; otherwise a nonsense query pulls in an unrelated anime.
        var squashed = Squash(keyword);
        var need = Math.Min(2, squashed.Length);
        var subjects = allSubjects.Where(s =>
            LongestCommonSubstring(squashed, Squash(s.Name)) >= need ||
            LongestCommonSubstring(squashed, Squash(s.Cn)) >= need).ToList();
        if (subjects.Count == 0) return new List<DandanplayAnime>();

        var result = new List<DandanplayAnime>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var subject in subjects.Take(AniSubjectLimit))
        {
            var friendly = subject.Cn.Length > 0 ? subject.Cn : subject.Name;
            var aliases = new List<string>();
            if (subject.Name.Length > 0) aliases.Add(subject.Name);
            if (subject.Cn.Length > 0 && !string.Equals(subject.Cn, subject.Name, StringComparison.OrdinalIgnoreCase))
                aliases.Add(subject.Cn);

            foreach (var alias in aliases)
            {
                if (string.Equals(alias, keyword, StringComparison.OrdinalIgnoreCase)) continue;
                List<DandanplayAnime> hits;
                try
                {
                    hits = await SearchAnimeAsync(alias, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return result; }
                catch { continue; }

                foreach (var hit in hits)
                {
                    if (!seen.Add(hit.Id)) continue;
                    var title = hit.Name;
                    if (friendly.Length > 0 && !string.Equals(friendly, title, StringComparison.OrdinalIgnoreCase))
                        title = friendly + " · " + title;
                    result.Add(new DandanplayAnime { Id = hit.Id, Name = title });
                }
            }
        }
        return result;
    }

    private static async Task<List<(string Name, string Cn)>> SearchAniSubjectsAsync(string keyword, CancellationToken ct)
    {
        var key = keyword.ToLowerInvariant();
        lock (Gate)
        {
            if (SubjectCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
                return new List<(string Name, string Cn)>(hit.Value);
        }

        foreach (var baseUrl in AniBaseUrls)
        {
            if (ct.IsCancellationRequested) return new List<(string Name, string Cn)>();
            var url = baseUrl + "/v2/subjects/search?q=" + Uri.EscapeDataString(keyword) + "&limit=" + AniSubjectLimit;
            List<(string Name, string Cn)>? items = null;
            try
            {
                items = await GetAbsoluteAsync(url, body =>
                {
                    using var doc = JsonDocument.Parse(body);
                    var list = new List<(string Name, string Cn)>();
                    if (!doc.RootElement.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
                        return list;
                    foreach (var el in arr.EnumerateArray())
                    {
                        var name = JsonString(el, "name").Trim();
                        var cn = JsonString(el, "nameCn").Trim();
                        if (name.Length == 0 && cn.Length == 0) continue;
                        list.Add((name, cn));
                    }
                    return list;
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) return new List<(string Name, string Cn)>();
                continue;
            }
            catch { continue; }

            if (items is null) continue;
            lock (Gate)
            {
                if (SubjectCache.Count > 100) SubjectCache.Clear();
                SubjectCache[key] = (DateTime.UtcNow, items);
            }
            return new List<(string Name, string Cn)>(items);
        }
        return new List<(string Name, string Cn)>();
    }

    private static async Task<List<DandanplayAnime>> SearchAnimeAsync(string keyword, CancellationToken ct)
    {
        var key = keyword.ToLowerInvariant();
        lock (Gate)
        {
            if (SearchCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
                return new List<DandanplayAnime>(hit.Value);
        }

        var list = new List<DandanplayAnime>();
        var fetched = await GetAsync("/api/v2/search/anime?keyword=" + Uri.EscapeDataString(keyword), body =>
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("animes", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            var rows = new List<(string Id, string Name, string Type)>();
            foreach (var el in arr.EnumerateArray())
            {
                var id = JsonString(el, "bangumiId");
                var name = JsonString(el, "animeTitle");
                if (id.Length == 0 || name.Length == 0) continue;
                rows.Add((id, name, JsonString(el, "typeDescription")));
            }
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
                counts[row.Name] = counts.TryGetValue(row.Name, out var c) ? c + 1 : 1;
            foreach (var row in rows)
            {
                var name = counts[row.Name] > 1 && row.Type.Length > 0 ? $"{row.Name}({row.Type})" : row.Name;
                list.Add(new DandanplayAnime { Id = row.Id, Name = name });
            }
            return list;
        }, ct).ConfigureAwait(false);

        lock (Gate)
        {
            if (SearchCache.Count > 200) SearchCache.Clear();
            SearchCache[key] = (DateTime.UtcNow, list);
        }
        return fetched is null ? new List<DandanplayAnime>() : new List<DandanplayAnime>(list);
    }

    private static async Task<List<DandanplayEpisode>> EpisodesAsync(string animeId, CancellationToken ct)
    {
        lock (Gate)
        {
            if (EpisodeCache.TryGetValue(animeId, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
                return new List<DandanplayEpisode>(hit.Value);
        }

        var list = new List<DandanplayEpisode>();
        await GetAsync("/api/v2/bangumi/" + Uri.EscapeDataString(animeId), body =>
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("bangumi", out var bg) || bg.ValueKind != JsonValueKind.Object)
                return list;
            if (!bg.TryGetProperty("episodes", out var eps) || eps.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var el in eps.EnumerateArray())
            {
                if (!el.TryGetProperty("episodeId", out var idEl)) continue;
                long id = idEl.ValueKind == JsonValueKind.Number
                    ? idEl.GetInt64()
                    : long.TryParse(idEl.GetString(), out var parsed) ? parsed : 0;
                if (id <= 0) continue;
                list.Add(new DandanplayEpisode { Id = id, Name = JsonString(el, "episodeTitle") });
            }
            return list;
        }, ct).ConfigureAwait(false);

        lock (Gate)
        {
            if (EpisodeCache.Count > 100) EpisodeCache.Clear();
            EpisodeCache[animeId] = (DateTime.UtcNow, list);
        }
        return new List<DandanplayEpisode>(list);
    }

    private static async Task<List<Danmaku>> CommentsAsync(long episodeId, CancellationToken ct)
    {
        lock (Gate)
        {
            if (CommentCache.TryGetValue(episodeId, out var hit) && DateTime.UtcNow - hit.At < CacheTtl)
                return new List<Danmaku>(hit.Value);
        }

        var list = new List<Danmaku>();
        await GetAsync($"/api/v2/comment/{episodeId}?chConvert=1&withRelated=true", body =>
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("comments", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var el in arr.EnumerateArray())
            {
                var text = JsonString(el, "m");
                var p = JsonString(el, "p");
                if (text.Length == 0 || p.Length == 0) continue;
                var parts = p.Split(',');
                if (parts.Length < 3) continue;
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time)) continue;
                if (time < 0) continue;
                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type)) type = 1;
                if (!uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var color))
                    color = 0xFFFFFF;
                list.Add(new Danmaku
                {
                    Time = time,
                    Mode = type is 4 or 5 ? type : 1,
                    Size = 25,
                    Color = color > 0xFFFFFF ? 0xFFFFFF : color,
                    Text = text,
                    Uid = 0,
                });
            }
            return list;
        }, ct).ConfigureAwait(false);

        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        lock (Gate)
        {
            if (CommentCache.Count > 6) CommentCache.Clear();
            CommentCache[episodeId] = (DateTime.UtcNow, list);
        }
        return new List<Danmaku>(list);
    }

    /// <summary>
    /// Merges third-party danmaku into Bilibili's own list. Entries only count as duplicates
    /// when their display type and trimmed text are identical and they fall inside the dedupe
    /// window, so a real repeated comment is never removed by fuzzy matching.
    /// </summary>
    public static List<Danmaku> Merge(List<Danmaku>? native, List<Danmaku>? extra)
    {
        var result = new List<Danmaku>();
        if (native is { Count: > 0 }) result.AddRange(native);
        if (extra is not { Count: > 0 })
        {
            result.Sort((a, b) => a.Time.CompareTo(b.Time));
            return result;
        }

        var nativeTimes = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var d in native ?? new List<Danmaku>())
        {
            var key = DedupeKey(d);
            if (!nativeTimes.TryGetValue(key, out var times)) nativeTimes[key] = times = new List<double>();
            times.Add(d.Time);
        }

        var injectedTimes = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var sortedExtra = extra.OrderBy(d => d.Time).ToList();
        foreach (var d in sortedExtra)
        {
            var key = DedupeKey(d);
            if (HasNear(nativeTimes, key, d.Time, 1.5)) continue;
            if (HasNear(injectedTimes, key, d.Time, 1.8)) continue;
            if (!injectedTimes.TryGetValue(key, out var times)) injectedTimes[key] = times = new List<double>();
            times.Add(d.Time);
            result.Add(d);
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    private static string DedupeKey(Danmaku d)
    {
        var mode = d.Mode is >= 1 and <= 3 ? 1 : d.Mode;
        return mode.ToString(CultureInfo.InvariantCulture) + "|" + (d.Text ?? "").Trim();
    }

    private static bool HasNear(Dictionary<string, List<double>> map, string key, double time, double tolerance)
    {
        if (!map.TryGetValue(key, out var times)) return false;
        foreach (var t in times)
            if (Math.Abs(t - time) <= tolerance) return true;
        return false;
    }
}
