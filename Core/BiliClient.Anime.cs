using System.Text;
using System.Text.Json;

namespace BiliAwA.Core;

/// <summary>The anime home page (bilibili.com/anime) modules and its paginated feed.</summary>
public partial class BiliClient
{
    private const string RefererAnime = "https://www.bilibili.com/anime/";

    public async Task<AnimeHome> AnimeHomeAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/pgc/page/web/v3",
            new Dictionary<string, string> { ["name"] = "anime" }, RefererAnime, ct).ConfigureAwait(false);
        var home = new AnimeHome();
        foreach (var mod in data.Arr("modules"))
        {
            var m = (JsonElement?)mod;
            var style = m.Str("style");
            if (style == "web_banner_v4")
            {
                CollectBannerModule(mod, home.Banners);
            }
            else if (style == "web_index_v3")
            {
                foreach (var it in mod.Arr("items"))
                {
                    var e = (JsonElement?)it;
                    var row = new AnimeIndexRow
                    {
                        Name = e.Str("name"),
                        Field = e.Str("field"),
                        All = new AnimeIndexValue
                        {
                            Keyword = e.Prop("all").Str("keyword"),
                            Name = e.Prop("all").Str("name"),
                        },
                    };
                    if (row.All.Keyword.Length == 0) row.All.Keyword = "-1";
                    if (row.All.Name.Length == 0) row.All.Name = "全部";
                    foreach (var v in e.Arr("values"))
                    {
                        var ve = (JsonElement?)v;
                        row.Values.Add(new AnimeIndexValue { Keyword = ve.Str("keyword"), Name = ve.Str("name") });
                    }
                    if (row.Field.Length > 0) home.IndexRows.Add(row);
                }
            }
            else if (style == "web_rank_v3")
            {
                if (m.Str("title").Length > 0) home.RankTitle = m.Str("title");
                foreach (var it in mod.Arr("items"))
                {
                    var card = AnimeCard(it);
                    if (card.Title.Length > 0) home.Rank.Add(card);
                }
            }
            else if (style == "web_follow_v3")
            {
                var ft = m.Str("title").Trim();
                if (ft.Length > 0) home.FollowTitle = ft;
                var headers = mod.Arr("headers");
                if (headers.Count > 0)
                {
                    var h = (JsonElement?)headers[0];
                    home.FollowMoreTitle = h.Str("title").Trim();
                    home.FollowUrl = J.AbsUrl(h.Str("url"));
                }
                foreach (var it in mod.Arr("items"))
                {
                    var e = (JsonElement?)it;
                    var link = e.Str("link");
                    var newEp = e.Prop("follow").Prop("new_ep");
                    var cover = J.AbsUrl(e.Str("cover"));
                    if (cover.Length == 0) cover = J.AbsUrl(newEp.Str("cover"));
                    var item = new AnimeFollowItem
                    {
                        SeasonId = e.Long("season_id"),
                        Epid = EpFromLink(link),
                        Title = e.Str("title").Trim(),
                        Cover = cover,
                        SubTitle = e.Str("sub_title").Trim(),
                        IndexShow = newEp.Str("index_show").Trim(),
                        ProgressPercent = (int)Math.Clamp(e.Dbl("progress_percent"), 0, 100),
                        SeasonType = e.Long("season_type"),
                        Link = link,
                    };
                    if (item.SeasonId == 0) item.SeasonId = SsFromLink(link);
                    if (item.Title.Length > 0) home.Follow.Add(item);
                }
            }
            else if (style == "web_hot_v3")
            {
                if (m.Str("title").Length > 0) home.HotTitle = m.Str("title");
                foreach (var it in mod.Arr("items"))
                {
                    var card = AnimeCard(it);
                    if (card.Title.Length > 0) home.Hot.Add(card);
                }
            }
            else if (style == "web_feed_v3")
            {
                if (m.Str("title").Length > 0) home.FeedTitle = m.Str("title");
                foreach (var it in mod.Arr("items")) CollectFeedCards(it, home.Feed);
                home.FeedCursor = m.Str("coursor");
                home.FeedHasMore = m.Bool("has_next");
            }
        }
        // The JSON API omits the banner for some accounts (it serves the "正在追" module instead);
        // the rendered /anime page embeds the banner in its initial state, so use that as a fallback.
        if (home.Banners.Count == 0)
        {
            var banners = await AnimeBannerFallbackAsync(ct).ConfigureAwait(false);
            home.Banners.AddRange(banners);
        }
        return home;
    }

    private static void CollectBannerModule(JsonElement? mod, List<AnimeBannerItem> into)
    {
        foreach (var it in mod.Arr("items"))
        {
            var e = (JsonElement?)it;
            var banner = new AnimeBannerItem
            {
                SeasonId = e.Long("season_id"),
                Epid = EpFromLink(e.Str("link")),
                Title = e.Str("title").Trim(),
                Subtitle = e.Str("play_title").Trim(),
                BigCover = J.AbsUrl(e.Str("big_cover")),
                Cover = J.AbsUrl(e.Str("cover")),
                TitleLogo = J.AbsUrl(e.Str("title_logo")),
            };
            if (banner.BigCover.Length == 0) banner.BigCover = banner.Cover;
            if (banner.Title.Length > 0) into.Add(banner);
        }
    }

    private async Task<List<AnimeBannerItem>> AnimeBannerFallbackAsync(CancellationToken ct)
    {
        var list = new List<AnimeBannerItem>();
        try
        {
            var bytes = await SendAsync(HttpMethod.Get, "https://www.bilibili.com/anime/", null, null,
                RefererAnime, ct, 8 << 20).ConfigureAwait(false);
            var html = Encoding.UTF8.GetString(bytes);
            const string marker = "window.__INITIAL_STATE__=";
            var i = html.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return list;
            var start = i + marker.Length;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            if (end < 0) return list;
            var segBytes = Encoding.UTF8.GetBytes(html.Substring(start, end - start));
            // The state is followed by an inline script; measure exactly where the first JSON value ends.
            var reader = new Utf8JsonReader(segBytes);
            long consumed = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == 0)
                {
                    consumed = reader.BytesConsumed;
                    break;
                }
            }
            if (consumed <= 0) return list;
            using var doc = JsonDocument.Parse(segBytes.AsMemory(0, (int)consumed));
            if (!doc.RootElement.TryGetProperty("modules", out var mods)) return list;
            if (mods.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in mods.EnumerateObject()) CollectBannerModule(p.Value, list);
            }
            else if (mods.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in mods.EnumerateArray()) CollectBannerModule(m, list);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A missing banner must not break the page.
        }
        return list;
    }

    public async Task<FeedPage> AnimeFeedAsync(string cursor, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string> { ["name"] = "anime" };
        if (cursor.Length > 0) query["coursor"] = cursor;
        var data = await GetAsync("https://api.bilibili.com/pgc/page/web/v3/feed", query, RefererAnime, ct)
            .ConfigureAwait(false);
        var page = new FeedPage
        {
            Cursor = data.Str("coursor"),
            HasMore = data.Bool("has_next"),
        };
        foreach (var it in data.Arr("items")) CollectFeedCards(it, page.Items);
        if (page.Items.Count == 0) page.HasMore = false;
        return page;
    }

    private static void CollectFeedCards(JsonElement it, List<VideoCard> into)
    {
        var subs = ((JsonElement?)it).Arr("sub_items");
        if (subs.Count > 0)
        {
            foreach (var sub in subs) CollectFeedCards(sub, into);
            return;
        }
        var card = AnimeCard(it);
        if (card.Title.Length > 0) into.Add(card);
    }

    private static VideoCard AnimeCard(JsonElement it)
    {
        var e = (JsonElement?)it;
        var hover = e.Prop("hover");
        var card = new VideoCard
        {
            Kind = "bangumi",
            SeasonId = e.Long("season_id"),
            Epid = e.Long("episode_id"),
            Title = e.Str("title").Trim(),
            Cover = J.AbsUrl(e.Str("cover")),
            SubTitle = e.Str("sub_title"),
            Evaluate = e.Str("evaluate"),
            Score = e.Str("rating"),
            RatingCount = e.Long("rating_count"),
            HoverImage = J.AbsUrl(hover.Str("img")),
            Tags = hover.StrList("text"),
            Stat = new Stat { View = e.Prop("stat").Long("view") },
        };
        if (card.Epid == 0) card.Epid = e.Prop("inline").Long("ep_id");
        return card;
    }

    private static long EpFromLink(string link)
    {
        if (link.Length == 0) return 0;
        var i = link.IndexOf("/play/ep", StringComparison.Ordinal);
        if (i < 0) return 0;
        var s = link.Substring(i + 8);
        var n = 0;
        while (n < s.Length && char.IsDigit(s[n])) n++;
        return n == 0 ? 0 : J.ParseLong(s.Substring(0, n));
    }

    private static long SsFromLink(string link)
    {
        if (link.Length == 0) return 0;
        var i = link.IndexOf("/play/ss", StringComparison.Ordinal);
        if (i < 0) return 0;
        var s = link.Substring(i + 8);
        var n = 0;
        while (n < s.Length && char.IsDigit(s[n])) n++;
        return n == 0 ? 0 : J.ParseLong(s.Substring(0, n));
    }
}
