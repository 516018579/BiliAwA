using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BiliAwA.Core;

public partial class BiliClient
{
    private const string AppUserAgent =
        "Mozilla/5.0 BiliDroid/9.21.0 (bbcallen@gmail.com) os/android model/android mobi_app/android build/9210300 channel/master innerVer/9210300 osVer/15 network/2";
    private const string AppKey = "1d8b6e7d45233436";
    private const string AppSecret = "560c52ccd288fed045859ed18bffd973";
    private const string BvTable = "FcwAPNKTMug3GV5Lj7EJnHpWsx4tb8haYeviqBz6rkCy12mUSDQX9RdoZf";
    private const long BvMask = 2275242641476827L;

    private readonly object _feedStateMu = new();
    private bool _appFeedCold = true;
    private bool _desktopFeedCold = true;

    // -----------------------------------------------------------------------
    // Raw feed item -> VideoCard
    // -----------------------------------------------------------------------

    private static string ReasonText(JsonElement? item)
    {
        var reason = item.Prop("rcmd_reason");
        if (reason is null) return "";
        if (reason.Value.ValueKind == System.Text.Json.JsonValueKind.String)
            return reason.Value.GetString() ?? "";
        return reason.Str("content");
    }

    private static VideoCard Card(JsonElement it)
    {
        var e = (JsonElement?)it;
        var cover = e.Str("cover");
        if (cover.Length == 0) cover = e.Str("pic");

        var card = new VideoCard
        {
            Kind = "video",
            Bvid = e.Str("bvid"),
            Aid = e.Long("aid"),
            Cid = e.Long("cid"),
            Title = e.Str("title"),
            Cover = J.AbsUrl(cover),
            Desc = e.Str("desc"),
            Duration = e.Long("duration"),
            Pubdate = e.Long("pubdate"),
            Owner = new Owner
            {
                Mid = e.Prop("owner").Long("mid"),
                Name = e.Prop("owner").Str("name"),
                Face = J.AbsUrl(e.Prop("owner").Str("face")),
            },
            Stat = new Stat
            {
                View = e.Prop("stat").Long("view"),
                Danmaku = e.Prop("stat").Long("danmaku"),
                Like = e.Prop("stat").Long("like"),
                Reply = e.Prop("stat").Long("reply"),
                Fav = e.Prop("stat").Long("favorite"),
            },
            Badge = e.Str("badge"),
            Reason = ReasonText(e),
            Rid = e.Prop("args").Long("rid"),
            Rname = e.Prop("args").Str("rname"),
        };

        switch (e.Str("goto"))
        {
            case "live":
                card.Kind = "live";
                card.RoomId = e.Long("id");
                break;
            case "bangumi":
            case "pgc":
                card.Kind = "bangumi";
                break;
            case "cinema":
                card.Kind = "cinema";
                break;
        }

        if (card.Aid == 0 && card.Bvid.Length == 0 && e.Long("id") > 0 && card.Kind == "video")
            card.Aid = e.Long("id");
        if (card.Title.Length == 0) card.Title = e.Str("index_show");
        if (card.Desc.Length == 0) card.Desc = e.Str("index_show");
        if (card.Kind == "video" && card.Owner.Mid == 0 && e.Prop("args").Long("up_id") > 0)
        {
            card.Owner.Mid = e.Prop("args").Long("up_id");
            card.Owner.Name = e.Prop("args").Str("up_name");
        }
        return card;
    }

    private static bool IsAd(JsonElement it)
    {
        var e = (JsonElement?)it;
        var gotoName = e.Str("goto").ToLowerInvariant();
        var cardGoto = e.Str("card_goto").ToLowerInvariant();
        if (gotoName is "ad" or "cm" || cardGoto is "ad_web" or "ad_av") return true;
        if (e.Str("card_type").ToLowerInvariant().Contains("cm") && e.Str("bvid").Length == 0 && e.Long("id") == 0)
            return true;
        if (e.Str("bvid").Length == 0 && gotoName is not ("live" or "bangumi" or "pgc")) return true;
        return false;
    }

    // -----------------------------------------------------------------------
    // Feeds
    // -----------------------------------------------------------------------

    public Task<FeedPage> RecommendAsync(string cursor, bool fresh, string source, CancellationToken ct = default)
        => source switch
        {
            "app" => AppRecommendAsync(cursor, fresh, ct),
            "desktop" => DesktopRecommendAsync(cursor, fresh, ct),
            _ => WebRecommendAsync(cursor, fresh, ct),
        };

    private async Task<FeedPage> WebRecommendAsync(string cursor, bool fresh, CancellationToken ct)
    {
        var freshIdx = 1;
        if (cursor.Length > 0 && int.TryParse(cursor, out var n) && n > 0) freshIdx = n;

        var p = new Dictionary<string, string>
        {
            ["web_location"] = "1430650",
            ["y_num"] = "5",
            ["fresh_type"] = "4",
            ["feed_version"] = "V8",
            ["fresh_idx"] = freshIdx.ToString(),
            ["fresh_idx_1h"] = freshIdx.ToString(),
            ["fetch_row"] = "1",
            ["brush"] = fresh ? "0" : freshIdx.ToString(),
            ["homepage_ver"] = "1",
            ["ps"] = "14",
            ["last_y_num"] = "5",
            ["screen"] = "1920-1080",
            ["seo_info"] = "{}",
        };

        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/index/top/feed/rcmd", p,
            RefererMain, ct).ConfigureAwait(false);

        var page = new FeedPage { Cursor = (freshIdx + 1).ToString() };
        foreach (var it in data.Arr("item"))
        {
            if (IsAd(it)) continue;
            var card = Card(it);
            if (card.Title.Length == 0 || card.Cover.Length == 0) continue;
            page.Items.Add(card);
        }
        page.HasMore = page.Items.Count > 0;
        return page;
    }

    private async Task<FeedPage> DesktopRecommendAsync(string cursor, bool fresh, CancellationToken ct)
    {
        var index = 1;
        if (cursor.Length > 0 && int.TryParse(cursor, out var n) && n > 0) index = n;

        var firstFresh = false;
        if (fresh)
        {
            lock (_feedStateMu)
            {
                if (_desktopFeedCold)
                {
                    _desktopFeedCold = false;
                    firstFresh = true;
                }
            }
        }

        var p = new Dictionary<string, string>
        {
            ["plat"] = "1",
            ["feed_version"] = "V1",
            ["ps"] = "30",
            ["x_num"] = "3",
            ["y_num"] = "4",
            ["fresh_type"] = fresh ? (firstFresh ? "0" : "3") : "4",
            ["fresh_idx"] = index.ToString(CultureInfo.InvariantCulture),
        };

        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/index/top/feed/rcmd", p,
            RefererMain, ct).ConfigureAwait(false);

        var page = new FeedPage { Cursor = (index + 1).ToString(CultureInfo.InvariantCulture) };
        foreach (var it in data.Arr("item"))
        {
            if (IsAd(it)) continue;
            var card = Card(it);
            if (card.Title.Length == 0 || card.Cover.Length == 0) continue;
            page.Items.Add(card);
        }
        page.HasMore = page.Items.Count > 0;
        return page;
    }

    private async Task<FeedPage> AppRecommendAsync(string cursor, bool fresh, CancellationToken ct)
    {
        var index = 0;
        if (cursor.Length > 0 && int.TryParse(cursor, out var n) && n > 1) index = n - 1;

        var cold = false;
        if (fresh)
        {
            lock (_feedStateMu)
            {
                if (_appFeedCold)
                {
                    _appFeedCold = false;
                    cold = true;
                }
            }
        }

        var p = new Dictionary<string, string>
        {
            ["build"] = "9210300",
            ["mobi_app"] = "android",
            ["platform"] = "android",
            ["c_locale"] = "zh_CN",
            ["s_locale"] = "zh_CN",
            ["splash_id"] = "",
            ["channel"] = "master",
            ["column"] = "2",
            ["device"] = "phone",
            ["device_name"] = "android",
            ["device_type"] = "0",
            ["disable_rcmd"] = "0",
            ["flush"] = cold || (!fresh && index == 0) ? "0" : fresh ? "7" : "8",
            ["idx"] = index.ToString(CultureInfo.InvariantCulture),
            ["pull"] = fresh ? "true" : "false",
            ["fnval"] = "976",
            ["fnver"] = "0",
            ["force_host"] = "2",
            ["fourk"] = "1",
            ["guidance"] = "0",
            ["https_url_req"] = "1",
            ["network"] = "wifi",
            ["player_net"] = "1",
            ["qn"] = "32",
            ["recsys_mode"] = "0",
            ["voice_balance"] = "0",
            ["statistics"] = "{\"appId\":1,\"platform\":3,\"version\":\"14.0.0\",\"abtest\":\"\"}",
        };
        if (cold) p["open_event"] = "cold";

        var data = await AppGetAsync("https://app.bilibili.com/x/v2/feed/index", p, ct).ConfigureAwait(false);
        var page = new FeedPage { Cursor = (index + 2).ToString(CultureInfo.InvariantCulture) };
        foreach (var it in data.Arr("items"))
        {
            var card = AppCard(it);
            if (card is not null) page.Items.Add(card);
        }
        page.HasMore = page.Items.Count > 0;
        return page;
    }

    private async Task<JsonElement> AppGetAsync(string url, Dictionary<string, string> query, CancellationToken ct)
    {
        var p = new Dictionary<string, string>(query)
        {
            ["appkey"] = AppKey,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        };
        var queryBuilder = new StringBuilder();
        foreach (var pair in p.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (queryBuilder.Length > 0) queryBuilder.Append('&');
            queryBuilder.Append(Uri.EscapeDataString(pair.Key)).Append('=').Append(Uri.EscapeDataString(pair.Value));
        }
        var canonical = queryBuilder.ToString();
        var sign = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(canonical + AppSecret))).ToLowerInvariant();
        var full = url + "?" + canonical + "&sign=" + sign;

        await EnsureBuvidAsync(ct).ConfigureAwait(false);
        var buvid = CookieValue("buvid3");
        if (buvid.Length == 0)
        {
            var dev = DeviceId();
            var a = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(dev)));
            var b = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(dev + "|buvid")));
            buvid = "XY" + a + b;
        }
        var headers = new Dictionary<string, string>
        {
            ["buvid"] = buvid,
            ["app-key"] = "android64",
        };
        var bytes = await SendAsync(HttpMethod.Get, full, null, null, RefererMain, ct, 32 << 20, headers,
            includeCookies: false, userAgent: AppUserAgent).ConfigureAwait(false);
        return ParseEnvelope(bytes);
    }

    private static VideoCard? AppCard(JsonElement it)
    {
        var e = (JsonElement?)it;
        var cardGoto = e.Str("card_goto").ToLowerInvariant();
        if (cardGoto is not ("av" or "av_inline_av_v2" or "inline_av_v2" or "vertical_av")) return null;
        if (e.Int("can_play") != 1 || e.Prop("ad_info") is not null) return null;

        var player = e.Prop("player_args");
        var args = e.Prop("args");
        var aid = player.Long("aid");
        if (aid <= 0) aid = args.Long("aid");
        if (aid <= 0) aid = e.Long("param");
        if (aid <= 0) return null;

        var title = e.Str("title");
        var cover = J.AbsUrl(e.Str("cover"));
        if (title.Length == 0 || cover.Length == 0) return null;

        var bvid = e.Str("bvid");
        if (bvid.Length == 0) bvid = BvFromAid(aid);
        var upName = args.Str("up_name");
        if (upName.Length == 0) upName = e.Prop("desc_button").Str("text");
        var reason = ReasonText(e);
        if (reason.Length == 0) reason = e.Prop("rcmd_reason_style").Str("text");

        var stat = new Stat();
        var t1 = CompactCount(e.Str("cover_left_text_1"));
        var t2 = CompactCount(e.Str("cover_left_text_2"));
        if (e.Int("cover_left_icon_1") == 3) stat.Danmaku = t1;
        else if (t1 > 0) stat.View = t1;
        if (e.Int("cover_left_icon_2") == 3) stat.Danmaku = t2;
        else if (t2 > 0) stat.View = t2;

        var duration = player.Long("duration");
        if (duration <= 0) duration = e.Long("duration");
        var cid = player.Long("cid");
        if (cid <= 0) cid = e.Long("cid");
        return new VideoCard
        {
            Kind = "video",
            Bvid = bvid,
            Aid = aid,
            Cid = cid,
            Title = title,
            Cover = cover,
            Duration = duration,
            Pubdate = e.Long("pubdate"),
            Owner = new Owner { Mid = args.Long("up_id"), Name = upName },
            Stat = stat,
            Reason = reason,
            Rid = args.Long("rid"),
            Rname = args.Str("rname"),
        };
    }

    private static long CompactCount(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0 || text == "-") return 0;
        var mult = 1d;
        if (text.EndsWith("万", StringComparison.Ordinal))
        {
            mult = 10000d;
            text = text[..^1];
        }
        else if (text.EndsWith("亿", StringComparison.Ordinal))
        {
            mult = 100000000d;
            text = text[..^1];
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (long)Math.Round(value * mult)
            : 0;
    }

    private static string BvFromAid(long aid)
    {
        var n = aid ^ BvMask;
        Span<char> digits = stackalloc char[9];
        for (var i = 0; i < digits.Length; i++)
        {
            digits[i] = BvTable[(int)(n % 58)];
            n /= 58;
        }
        (digits[2], digits[8]) = (digits[8], digits[2]);
        (digits[4], digits[7]) = (digits[7], digits[4]);
        digits.Reverse();
        return "BV1" + new string(digits);
    }

    public async Task<FeedPage> PopularAsync(int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/popular",
            new Dictionary<string, string> { ["ps"] = "20", ["pn"] = page.ToString() }, RefererMain, ct)
            .ConfigureAwait(false);

        var outPage = new FeedPage { Cursor = (page + 1).ToString() };
        var list = data.Arr("list");
        foreach (var it in list)
        {
            if (IsAd(it)) continue;
            outPage.Items.Add(Card(it));
        }
        outPage.HasMore = list.Count > 0;
        return outPage;
    }

    public async Task<FeedPage> WeeklyAsync(int number, CancellationToken ct = default)
    {
        if (number < 1) number = 1;
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/popular/series/one",
            new Dictionary<string, string> { ["number"] = number.ToString() }, RefererMain, ct).ConfigureAwait(false);
        var outPage = new FeedPage();
        foreach (var it in data.Arr("list")) outPage.Items.Add(Card(it));
        return outPage;
    }

    public async Task<List<WeeklyIssue>> WeeklyIssuesAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/popular/series/list", null,
            RefererMain, ct).ConfigureAwait(false);
        var list = new List<WeeklyIssue>();
        foreach (var it in data.Arr("list"))
        {
            var e = (JsonElement?)it;
            list.Add(new WeeklyIssue
            {
                Number = e.Int("number"),
                Subject = e.Str("subject"),
                Name = e.Str("name"),
            });
        }
        return list;
    }

    public async Task<FeedPage> PreciousAsync(int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/popular/precious",
            new Dictionary<string, string> { ["page"] = page.ToString(), ["page_size"] = "24" }, RefererMain, ct)
            .ConfigureAwait(false);
        var outPage = new FeedPage();
        foreach (var it in data.Arr("list")) outPage.Items.Add(Card(it));
        outPage.HasMore = outPage.Items.Count > 0;
        return outPage;
    }

    public async Task<FeedPage> RankingAsync(long rid, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/ranking/v2",
            new Dictionary<string, string> { ["rid"] = rid.ToString(), ["type"] = "all" }, RefererMain, ct)
            .ConfigureAwait(false);
        var outPage = new FeedPage();
        foreach (var it in data.Arr("list")) outPage.Items.Add(Card(it));
        return outPage;
    }

    /// <summary>Official PGC charts (anime 1, movie 2, documentary 3, guochuang 4, TV 5).</summary>
    public async Task<FeedPage> RankPgcAsync(int seasonType, CancellationToken ct = default)
    {
        if (seasonType is not (1 or 2 or 3 or 4 or 5 or 7))
            throw new ArgumentOutOfRangeException(nameof(seasonType));
        var data = await GetAsync("https://api.bilibili.com/pgc/season/rank/web/list",
            new Dictionary<string, string> { ["day"] = "3", ["season_type"] = seasonType.ToString() }, RefererMain, ct)
            .ConfigureAwait(false);
        var outPage = new FeedPage();
        foreach (var it in data.Arr("list"))
        {
            var e = (JsonElement?)it;
            var card = new VideoCard
            {
                Kind = "bangumi",
                SeasonId = e.Long("season_id"),
                Title = e.Str("title"),
                Cover = J.AbsUrl(e.Str("cover")),
                Desc = e.Str("desc"),
                SubTitle = e.Str("desc"),
                Score = e.Str("rating"),
                Badge = e.Str("badge"),
                Stat = new Stat
                {
                    View = e.Prop("stat").Long("view"),
                    Danmaku = e.Prop("stat").Long("danmaku"),
                },
            };
            if (card.Title.Length > 0) outPage.Items.Add(card);
        }
        return outPage;
    }

    public Task<FeedPage> BangumiAsync(long page, CancellationToken ct = default)
        => PgcIndexAsync(page, 1, "3", ct);

    public Task<FeedPage> CinemaAsync(long page, CancellationToken ct = default)
        => PgcIndexAsync(page, 1, "0", ct);

    public Task<FeedPage> CinemaListAsync(long seasonType, string order, long page, CancellationToken ct = default)
        => PgcIndexAsync(page, seasonType, order.Length == 0 ? "0" : order, ct);

    private async Task<FeedPage> PgcIndexAsync(long page, long seasonType, string order, CancellationToken ct)
    {
        if (page < 1) page = 1;
        var p = PgcParams(page, seasonType, order.Length == 0 ? "0" : order, new CinemaFilter(), 24);
        var data = await GetAsync("https://api.bilibili.com/pgc/season/index/result", p, RefererMain, ct)
            .ConfigureAwait(false);
        return PgcPage(data, page);
    }

    /// <summary>
    /// Filtered cinema index. SeasonType 0 ("全部") queries movie, TV, documentary and variety
    /// in parallel and interleaves their pages, because the upstream index has no combined type.
    /// </summary>
    public async Task<FeedPage> PgcFilterAsync(long page, CinemaFilter filter, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        const string url = "https://api.bilibili.com/pgc/season/index/result";
        if (filter.SeasonType > 0)
        {
            var data = await GetAsync(url, PgcParams(page, filter.SeasonType, filter.Order, filter, 28), RefererMain, ct)
                .ConfigureAwait(false);
            return PgcPage(data, page);
        }

        long[] types = { 2, 5, 3, 7 };
        var tasks = new Task<JsonElement>[types.Length];
        for (int i = 0; i < types.Length; i++)
            tasks[i] = GetAsync(url, PgcParams(page, types[i], filter.Order, filter, 14), RefererMain, ct);
        var pages = await Task.WhenAll(tasks).ConfigureAwait(false);

        var merged = new FeedPage { Cursor = (page + 1).ToString() };
        var lists = new IReadOnlyList<JsonElement>[pages.Length];
        int max = 0;
        for (int i = 0; i < pages.Length; i++)
        {
            lists[i] = pages[i].Arr("list");
            if (lists[i].Count > max) max = lists[i].Count;
            if (pages[i].Long("has_next") == 1) merged.HasMore = true;
        }
        for (int row = 0; row < max; row++)
        {
            for (int i = 0; i < lists.Length; i++)
            {
                if (row >= lists[i].Count) continue;
                var card = PgcCard(lists[i][row]);
                if (card.Title.Length > 0) merged.Items.Add(card);
            }
        }
        if (merged.Items.Count == 0) merged.HasMore = false;
        return merged;
    }

    private static Dictionary<string, string> PgcParams(long page, long seasonType, string order, CinemaFilter f, int pageSize)
    {
        // Movie/TV/documentary index by release date range; anime/variety index by year range.
        string date = "-1", year = "-1";
        if (f.YearKey.StartsWith("[", StringComparison.Ordinal))
        {
            year = f.YearKey;
        }
        else if (f.YearKey.Length > 0 && f.YearKey != "-1" && YearRange(f.YearKey) is var (from, to))
        {
            if (seasonType is 2 or 3 or 5)
                date = from < 0
                    ? $"[,{to}-01-01 00:00:00)"
                    : $"[{from}-01-01 00:00:00,{to}-01-01 00:00:00)";
            else
                year = from < 0 ? $"[,{to})" : $"[{from},{to})";
        }
        return new Dictionary<string, string>
        {
            ["st"] = "1",
            ["order"] = order.Length == 0 ? "0" : order,
            ["sort"] = f.Sort.Length == 0 ? "0" : f.Sort,
            ["season_version"] = f.SeasonVersion.Length == 0 ? "-1" : f.SeasonVersion,
            ["spoken_language_type"] = f.SpokenLanguage.Length == 0 ? "-1" : f.SpokenLanguage,
            ["area"] = f.Area.Length == 0 ? "-1" : f.Area,
            ["is_finish"] = f.IsFinish.Length == 0 ? "-1" : f.IsFinish,
            ["copyright"] = f.Copyright.Length == 0 ? "-1" : f.Copyright,
            ["season_status"] = f.SeasonStatus.Length == 0 ? "-1" : f.SeasonStatus,
            ["season_month"] = f.SeasonMonth.Length == 0 ? "-1" : f.SeasonMonth,
            ["year"] = year,
            ["style_id"] = f.StyleId.Length == 0 ? "-1" : f.StyleId,
            ["release_date"] = date,
            ["page"] = page.ToString(),
            ["season_type"] = seasonType.ToString(),
            ["pagesize"] = pageSize.ToString(),
            ["type"] = "1",
        };
    }

    private static (int From, int To)? YearRange(string key)
    {
        if (int.TryParse(key, out var y) && y >= 1900 && y <= 2100) return (y, y + 1);
        return key switch
        {
            "2015-2010" => (2010, 2016),
            "2009-2005" => (2005, 2010),
            "2004-2000" => (2000, 2005),
            "90s" => (1990, 2000),
            "80s" => (1980, 1990),
            "earlier" => (-1, 1980),
            _ => null,
        };
    }

    private static VideoCard PgcCard(JsonElement it)
    {
        var e = (JsonElement?)it;
        var cover = e.Str("cover").Replace("http://", "https://");
        return new VideoCard
        {
            Kind = "bangumi",
            SeasonId = e.Long("season_id"),
            Epid = e.Prop("first_ep").Long("ep_id"),
            Title = e.Str("title").Trim(),
            Cover = J.AbsUrl(cover),
            Desc = e.Str("index_show"),
            Badge = e.Str("badge"),
            Reason = e.Str("order"),
            Score = e.Str("score"),
            SubTitle = e.Str("subTitle"),
        };
    }

    private static FeedPage PgcPage(JsonElement data, long page)
    {
        var outPage = new FeedPage { Cursor = (page + 1).ToString(), HasMore = data.Long("has_next") == 1 };
        foreach (var it in data.Arr("list"))
        {
            var card = PgcCard(it);
            if (card.Title.Length > 0) outPage.Items.Add(card);
        }
        if (outPage.Items.Count == 0) outPage.HasMore = false;
        return outPage;
    }

    public async Task<FeedPage> RegionAsync(long rid, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/newlist",
            new Dictionary<string, string>
            {
                ["rid"] = rid.ToString(),
                ["ps"] = "20",
                ["pn"] = page.ToString(),
            }, RefererMain, ct).ConfigureAwait(false);

        var outPage = new FeedPage { Cursor = (page + 1).ToString(), HasMore = data.Arr("archives").Count > 0 };
        foreach (var it in data.Arr("archives")) outPage.Items.Add(Card(it));
        return outPage;
    }

    private static readonly (long Id, string Name)[] ChannelTable =
    {
        (1, "动画"), (3, "音乐"), (4, "游戏"), (5, "娱乐"), (36, "知识"), (188, "科技"),
        (119, "鬼畜"), (129, "舞蹈"), (181, "影视"), (160, "生活"), (211, "美食"),
        (217, "动物"), (155, "时尚"), (223, "汽车"), (234, "运动"), (202, "资讯"),
        (177, "纪录片"), (23, "电影"),
    };

    public async Task<List<Channel>> ChannelsAsync(CancellationToken ct = default)
    {
        List<Channel>? cached;
        lock (_chMu) cached = _chCache;
        if (cached is not null) return CloneChannels(cached);

        var tasks = ChannelTable.Select(ch => LoadChannelAsync(ch.Id, ch.Name, ct)).ToArray();
        var result = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();

        lock (_chMu) _chCache = result;
        return CloneChannels(result);
    }

    private static List<Channel> CloneChannels(List<Channel> src)
        => src.Select(c => new Channel { Id = c.Id, Name = c.Name, Cover = c.Cover, Count = c.Count }).ToList();

    private async Task<Channel> LoadChannelAsync(long id, string name, CancellationToken ct)
    {
        var ch = new Channel { Id = id, Name = name };
        try
        {
            var data = await GetAsync("https://api.bilibili.com/x/web-interface/newlist",
                new Dictionary<string, string> { ["rid"] = id.ToString(), ["ps"] = "1", ["pn"] = "1" },
                RefererMain, ct).ConfigureAwait(false);
            var archives = data.Arr("archives");
            if (archives.Count > 0) ch.Cover = J.AbsUrl(((JsonElement?)archives[0]).Str("pic"));
            ch.Count = data.Prop("page").Long("count");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[bili] channel {id} failed: {ex.Message}");
        }
        return ch;
    }

    public async Task<List<HotWord>> HotWordsAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/search/square",
            new Dictionary<string, string> { ["limit"] = "10" }, RefererMain, ct).ConfigureAwait(false);
        var list = new List<HotWord>();
        foreach (var it in data.Prop("trending").Arr("list"))
        {
            var e = (JsonElement?)it;
            var keyword = e.Str("keyword");
            list.Add(new HotWord
            {
                Keyword = keyword,
                Name = e.StrOr("show_name", keyword),
                Icon = J.AbsUrl(e.Str("icon")),
            });
        }
        return list;
    }

    // -----------------------------------------------------------------------
    // Search
    // -----------------------------------------------------------------------

    private static readonly Dictionary<string, string> SearchOrders = new()
    {
        [""] = "totalrank",
        ["totalrank"] = "totalrank",
        ["click"] = "click",
        ["pubdate"] = "pubdate",
        ["danmaku"] = "dm",
        ["favorites"] = "stow",
    };

    private static string SearchOrder(string order)
        => SearchOrders.TryGetValue(order, out var sort) && sort.Length > 0 ? sort : "totalrank";

    public Task<SearchResult> SearchAsync(string keyword, int page, string order, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var p = new Dictionary<string, string>
        {
            ["search_type"] = "video",
            ["keyword"] = keyword,
            ["page"] = page.ToString(),
            ["page_size"] = "30",
            ["order"] = SearchOrder(order),
        };
        return SearchVideosAsync(p, ct);
    }

    /// <summary>Bilibili search-box suggestions, deduplicated and capped at ten entries.</summary>
    public async Task<List<string>> SearchSuggestionsAsync(string term, CancellationToken ct = default)
    {
        var keyword = term.Trim();
        var items = new List<string>();
        if (keyword.Length == 0) return items;
        var result = await GetResultAsync("https://s.search.bilibili.com/main/suggest",
            new Dictionary<string, string>
            {
                ["term"] = keyword,
                ["main_ver"] = "v1",
            }, "https://search.bilibili.com/", ct).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in result.Arr("tag"))
        {
            var e = (JsonElement?)it;
            var text = StripTags(e.Str("value")).Trim();
            if (text.Length == 0) text = StripTags(e.Str("term")).Trim();
            if (text.Length == 0) text = StripTags(e.Str("name")).Trim();
            if (text.Length == 0 || !seen.Add(text)) continue;
            items.Add(text);
            if (items.Count >= 10) break;
        }
        return items;
    }

    private async Task<SearchResult> SearchVideosAsync(Dictionary<string, string> p, CancellationToken ct)
    {
        var page = int.TryParse(p.GetValueOrDefault("page", "1"), out var pg) ? pg : 1;
        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/search/type", p, RefererSearch, ct)
            .ConfigureAwait(false);
        var outResult = new SearchResult
        {
            Page = page,
            Total = data.Long("numResults"),
            HasMore = data.Arr("result").Count > 0,
        };
        foreach (var it in data.Arr("result"))
        {
            var e = (JsonElement?)it;
            outResult.Items.Add(new VideoCard
            {
                Kind = "video",
                Bvid = e.Str("bvid"),
                Aid = e.Long("aid"),
                Title = StripTags(e.Str("title")),
                Cover = J.AbsUrl(e.Str("pic")),
                Desc = StripTags(e.Str("description")),
                Duration = ParseDuration(e.Str("duration")),
                Pubdate = e.Long("pubdate"),
                Owner = new Owner { Mid = e.Long("mid"), Name = e.Str("author") },
                Stat = new Stat
                {
                    View = e.Long("play"),
                    Danmaku = e.Long("video_review"),
                    Fav = e.Long("favorites"),
                },
            });
        }
        return outResult;
    }

    public async Task<SearchAll> SearchAllAsync(string keyword, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/search/all/v2",
            new Dictionary<string, string> { ["keyword"] = keyword, ["page"] = page.ToString() }, RefererSearch, ct)
            .ConfigureAwait(false);

        var outResult = new SearchAll { Page = page, HasMore = page < 50 };
        outResult.Counts.Total = data.Long("numResults");

        long Count(string key) => data.Prop("pageinfo").Prop(key).Long("numResults");
        outResult.Counts.Video = Count("video");
        outResult.Counts.User = Count("bili_user");
        outResult.Counts.Live = Count("live_room");
        outResult.Counts.Article = Count("article");
        outResult.Counts.Media = Count("media_ft");
        outResult.Counts.Bangumi = Count("media_bangumi");

        foreach (var group in data.Arr("result"))
        {
            var g = (JsonElement?)group;
            switch (g.Str("result_type"))
            {
                case "video":
                    foreach (var it in g.Arr("data"))
                    {
                        var e = (JsonElement?)it;
                        outResult.Videos.Add(new VideoCard
                        {
                            Kind = "video",
                            Bvid = e.Str("bvid"),
                            Aid = e.Long("aid"),
                            Title = StripTags(e.Str("title")),
                            Cover = J.AbsUrl(e.Str("pic")),
                            Desc = StripTags(e.Str("description")),
                            Duration = ParseDuration(e.Str("duration")),
                            Pubdate = e.Long("pubdate"),
                            Owner = new Owner { Mid = e.Long("mid"), Name = e.Str("author") },
                            Stat = new Stat
                            {
                                View = e.Long("play"),
                                Danmaku = e.Long("video_review"),
                                Fav = e.Long("favorites"),
                            },
                        });
                    }
                    break;

                case "bili_user":
                    foreach (var it in g.Arr("data"))
                    {
                        var u = (JsonElement?)it;
                        outResult.Users.Add(new UserCard
                        {
                            Mid = u.Long("mid"),
                            Name = StripTags(u.Str("uname")),
                            Face = J.AbsUrl(u.Str("upic")),
                            Sign = StripTags(u.Str("usign")),
                            Fans = u.Long("fans"),
                            Videos = u.Long("videos"),
                            Level = u.Int("level"),
                        });
                    }
                    break;

                case "media_ft":
                case "media_bangumi":
                {
                    var kind = g.Str("result_type") == "media_bangumi" ? "bangumi" : "cinema";
                    foreach (var it in g.Arr("data"))
                    {
                        var m = (JsonElement?)it;
                        var item = new SearchMedia
                        {
                            Kind = kind,
                            Title = StripTags(m.Str("title")),
                            OrgTitle = StripTags(m.Str("org_title")),
                            Badge = m.Str("season_type_name"),
                            SeasonId = m.Long("season_id"),
                            Url = m.Str("url"),
                            ButtonText = m.Str("button_text"),
                            SeasonType = m.Long("season_type"),
                            Eps = m.Int("ep_size"),
                            Styles = m.Str("styles"),
                            Areas = m.Str("areas"),
                            IndexShow = m.Str("index_show"),
                            PubTime = m.Long("pubtime"),
                        };

                        var score = m.Prop("media_score").Dbl("score");
                        if (score > 0)
                        {
                            item.Score = score.ToString("0.0");
                            item.ScoreUsers = m.Prop("media_score").Long("user_count");
                        }
                        foreach (var di in m.Arr("display_info"))
                        {
                            var text = ((JsonElement?)di).Str("text").Trim();
                            if (text.Length > 0) item.Badges.Add(text);
                        }

                        var cover = J.AbsUrl(m.Str("cover"));
                        if (cover.Length > 0) item.Cover = cover;
                        if (item.Badge.Length == 0)
                            item.Badge = kind == "cinema" ? "影视" : "番剧";

                        var eps = m.Arr("eps");
                        if (eps.Count > 0)
                        {
                            item.Cover = J.AbsUrl(((JsonElement?)eps[0]).Str("cover"));
                            foreach (var epEl in eps.Take(20))
                            {
                                var ep = (JsonElement?)epEl;
                                var name = ep.Str("button_text").Trim();
                                if (name.Length == 0) name = ep.Str("index_title").Trim();
                                if (name.Length == 0) continue;
                                var vip = ep.Arr("badges").Any(b => ((JsonElement?)b).Str("text").Contains("会员"));
                                item.EpsList.Add(new SearchMediaEp
                                {
                                    Title = name,
                                    LongName = StripTags(ep.Str("long_title")),
                                    Url = J.AbsUrl(ep.Str("url")),
                                    Vip = vip,
                                });
                            }
                        }

                        var cv = m.Str("cv").Trim();
                        if (cv.Length > 0)
                        {
                            var fields = cv.Split(new[] { '\n', '/' }, StringSplitOptions.RemoveEmptyEntries)
                                .Take(3).ToList();
                            item.Desc = string.Join(" / ", fields);
                        }

                        outResult.Medias.Add(item);
                    }
                    break;
                }
            }
        }
        return outResult;
    }

    public async Task<SearchResult> SearchLiveAsync(string keyword, int page, CancellationToken ct = default)
    {
        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/search/type",
            new Dictionary<string, string>
            {
                ["search_type"] = "live_room",
                ["keyword"] = keyword,
                ["page"] = page.ToString(),
                ["page_size"] = "24",
            }, RefererSearch, ct).ConfigureAwait(false);

        var outResult = new SearchResult
        {
            Page = page,
            Total = data.Long("numResults"),
            HasMore = data.Arr("result").Count > 0,
        };
        foreach (var it in data.Arr("result"))
        {
            var r = (JsonElement?)it;
            outResult.Items.Add(new VideoCard
            {
                Kind = "live",
                RoomId = r.Long("roomid"),
                Title = StripTags(r.Str("title")),
                Cover = J.AbsUrl(r.Str("cover")),
                Owner = new Owner { Name = r.Str("uname"), Face = J.AbsUrl(r.Str("uface")) },
                Stat = new Stat { View = r.Long("online") },
                LiveStatus = r.Int("live_status"),
                Badge = "直播",
            });
        }
        return outResult;
    }

    public async Task<SearchResult> SearchArticlesAsync(string keyword, int page, CancellationToken ct = default)
    {
        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/search/type",
            new Dictionary<string, string>
            {
                ["search_type"] = "article",
                ["keyword"] = keyword,
                ["page"] = page.ToString(),
                ["page_size"] = "20",
            }, RefererSearch, ct).ConfigureAwait(false);

        var outResult = new SearchResult
        {
            Page = page,
            Total = data.Long("numResults"),
            HasMore = data.Arr("result").Count > 0,
        };
        foreach (var it in data.Arr("result"))
        {
            var a = (JsonElement?)it;
            var card = new VideoCard
            {
                Kind = "article",
                Aid = a.Long("id"),
                Title = StripTags(a.Str("title")),
                Desc = StripTags(a.Str("description")),
                Pubdate = a.Long("pubdate"),
                Owner = new Owner { Mid = a.Long("mid"), Name = a.Str("author") },
                Stat = new Stat { View = a.Long("view"), Like = a.Long("like"), Reply = a.Long("reply") },
                Badge = "专栏",
            };
            var images = a.StrList("image_urls");
            if (images.Count > 0) card.Cover = J.AbsUrl(images[0]);
            outResult.Items.Add(card);
        }
        return outResult;
    }

    public Task<SearchResult> SearchFilteredAsync(string keyword, int page, string order, long duration, long tid,
        CancellationToken ct = default)
    {
        var p = new Dictionary<string, string>
        {
            ["search_type"] = "video",
            ["keyword"] = keyword,
            ["page"] = page.ToString(),
            ["page_size"] = "30",
            ["order"] = SearchOrder(order),
        };
        if (duration > 0) p["duration"] = duration.ToString();
        if (tid > 0) p["tids"] = tid.ToString();
        return SearchVideosAsync(p, ct);
    }

    public async Task<List<UserCard>> SearchUsersAsync(string keyword, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetWbiAsync("https://api.bilibili.com/x/web-interface/wbi/search/type",
            new Dictionary<string, string>
            {
                ["search_type"] = "bili_user",
                ["keyword"] = keyword,
                ["page"] = page.ToString(),
                ["page_size"] = "20",
            }, RefererSearch, ct).ConfigureAwait(false);

        var list = new List<UserCard>();
        foreach (var it in data.Arr("result"))
        {
            var u = (JsonElement?)it;
            list.Add(new UserCard
            {
                Mid = u.Long("mid"),
                Name = StripTags(u.Str("uname")),
                Face = J.AbsUrl(u.Str("upic")),
                Sign = StripTags(u.Str("usign")),
                Fans = u.Long("fans"),
                Videos = u.Long("videos"),
                Level = u.Int("level"),
            });
        }
        return list;
    }

    // -----------------------------------------------------------------------
    // Watch history
    // -----------------------------------------------------------------------

    public Task<FeedPage> WatchHistoryAsync(long max, long viewAt, CancellationToken ct = default)
        => WatchHistoryBusinessAsync("", 20, max, viewAt, ct);

    public async Task<FeedPage> WatchHistoryBusinessAsync(string business, long ps, long max, long viewAt,
        CancellationToken ct = default)
    {
        var want = business is "archive" or "pgc" or "live" or "article" ? business : "";
        var curMax = max;
        var curView = viewAt;
        var outPage = new FeedPage();
        var pages = want.Length > 0 ? 5 : 1;

        for (var page = 0; page < pages; page++)
        {
            JsonElement data;
            try
            {
                data = await GetAsync("https://api.bilibili.com/x/web-interface/history/cursor",
                    new Dictionary<string, string>
                    {
                        ["max"] = curMax.ToString(),
                        ["view_at"] = curView.ToString(),
                        ["business"] = business,
                        ["ps"] = ps.ToString(),
                    }, RefererMain, ct).ConfigureAwait(false);
            }
            catch (BiliException) when (page > 0)
            {
                break;
            }

            var list = data.Arr("list");
            foreach (var it in list)
            {
                var card = ParseHistoryCard(it);
                if (want.Length == 0 || MatchHistoryKind(card, want)) outPage.Items.Add(card);
            }

            curMax = data.Prop("cursor").Long("max");
            curView = data.Prop("cursor").Long("view_at");
            if (list.Count == 0 || curMax <= 0 || outPage.Items.Count >= ps) break;
        }

        outPage.Cursor = curMax + ":" + curView;
        outPage.HasMore = curMax > 0;
        return outPage;
    }

    /// <summary>Server-side watch-history search, optionally narrowed to one business type.</summary>
    public async Task<FeedPage> SearchWatchHistoryAsync(string keyword, string business, int pn,
        CancellationToken ct = default)
    {
        var want = business is "archive" or "pgc" or "live" or "article" ? business : "";
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/history/search",
            new Dictionary<string, string>
            {
                ["keyword"] = keyword,
                ["business"] = want.Length > 0 ? want : "all",
                ["pn"] = Math.Max(1, pn).ToString(),
            }, RefererMain, ct).ConfigureAwait(false);

        var page = new FeedPage { HasMore = data.Bool("has_more") };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in data.Arr("list"))
        {
            var card = ParseHistoryCard(it);
            if (want.Length > 0 && !MatchHistoryKind(card, want)) continue;
            var key = card.Bvid + "|" + card.Kind + "|" + card.RoomId + "|" + card.Aid;
            if (!seen.Add(key)) continue;
            page.Items.Add(card);
        }
        return page;
    }

    private static VideoCard ParseHistoryCard(JsonElement it)
    {
        var e = (JsonElement?)it;
        // Both the cursor and search endpoints put video identifiers inside "history",
        // not at the item root. Retain the root as a fallback for older response shapes.
        var h = e.Prop("history");
        var oid = h.Long("oid");
        var bvid = h.Str("bvid");
        if (bvid.Length == 0) bvid = e.Str("bvid");
        var cid = h.Long("cid");
        if (cid <= 0) cid = e.Long("cid");
        var biz = h.Str("business");
        if (biz.Length == 0) biz = e.Str("business");
        if (biz.Length == 0 && bvid.Length > 0) biz = "archive";
        var deleteTarget = oid > 0 ? oid : e.Long("kid");
        var card = new VideoCard
        {
            Kind = "video",
            Bvid = bvid,
            Aid = oid > 0 ? oid : e.Long("aid"),
            Cid = cid,
            Title = e.Str("title"),
            Cover = J.AbsUrl(e.Str("cover")),
            Duration = e.Long("duration"),
            Pubdate = e.Long("view_at"),
            Owner = new Owner { Mid = e.Long("author_mid"), Name = e.Str("author_name") },
            Progress = e.Long("progress"),
            HistoryKid = biz.Length > 0 && deleteTarget > 0 ? biz + "_" + deleteTarget : "",
        };

        switch (biz)
        {
            case "live":
                card.Kind = "live";
                card.RoomId = oid;
                card.Bvid = "";
                card.Duration = 0;
                card.LiveStatus = e.Int("live_status");
                break;
            case "article":
                card.Kind = "article";
                card.Aid = oid;
                card.Bvid = "";
                card.Cid = 0;
                break;
            case "pgc":
                card.Kind = "bangumi";
                card.Epid = h.Long("epid");
                if (card.Epid <= 0) card.Epid = oid;
                card.Bvid = "";
                card.Cid = 0;
                var season = SeasonFromUri(e.Str("uri"));
                if (season > 0) card.SeasonId = season;
                break;
        }
        return card;
    }

    private static bool MatchHistoryKind(VideoCard v, string want) => want switch
    {
        "archive" => v.Kind is "video" or "bangumi" or "cinema",
        "pgc" => v.Kind is "bangumi" or "cinema",
        _ => v.Kind == want,
    };

    private static long SeasonFromUri(string uri)
    {
        var idx = uri.IndexOf("/ss", StringComparison.Ordinal);
        if (idx < 0) return 0;
        var sb = new System.Text.StringBuilder();
        for (var i = idx + 3; i < uri.Length; i++)
        {
            if (!char.IsAsciiDigit(uri[i])) break;
            sb.Append(uri[i]);
        }
        return sb.Length > 0 ? J.ParseLong(sb.ToString()) : 0;
    }

    // -----------------------------------------------------------------------
    // Text helpers
    // -----------------------------------------------------------------------

    internal static string StripTags(string s)
    {
        if (s.Length == 0) return s;
        var sb = new System.Text.StringBuilder(s.Length);
        var inTag = false;
        foreach (var r in s)
        {
            switch (r)
            {
                case '<':
                    inTag = true;
                    break;
                case '>':
                    inTag = false;
                    break;
                default:
                    if (!inTag) sb.Append(r);
                    break;
            }
        }
        return sb.ToString().Replace("&amp;", "&");
    }

    internal static long ParseDuration(string s)
    {
        long total = 0;
        foreach (var part in s.Trim().Split(':'))
        {
            if (!long.TryParse(part.Trim(), out var n)) return 0;
            total = total * 60 + n;
        }
        return total;
    }

}
