using System.Diagnostics;

namespace BiliAwA.Core;

/// <summary>
/// Single façade the UI talks to: wraps <see cref="BiliClient"/>, applies the
/// stored settings (feed filters, preferred quality, CDN pinning) and routes
/// media through the loopback proxy. Mirrors BiliGo's internal/app services.
/// </summary>
public sealed class BiliService
{
    private readonly BiliClient _bili;
    private readonly SettingsStore _settings;
    private readonly MediaServer _media;

    private readonly object _chatMu = new();
    private readonly Dictionary<long, CancellationTokenSource> _chats = new();

    private readonly object _accountMu = new();
    private AuthStatus _account = new();

    public BiliService(BiliClient bili, SettingsStore settings, MediaServer media)
    {
        _bili = bili;
        _settings = settings;
        _media = media;
    }

    internal BiliClient Client => _bili;
    internal MediaServer Server => _media;

    // -----------------------------------------------------------------------
    // Auth
    // -----------------------------------------------------------------------

    public async Task<AuthStatus> AuthStatus(CancellationToken ct = default)
    {
        var (user, loggedIn) = await _bili.NavAsync(ct).ConfigureAwait(false);
        var status = new AuthStatus { LoggedIn = loggedIn, User = user };
        lock (_accountMu) _account = status;
        return status;
    }

    public Task<QRCode> QrGenerate(CancellationToken ct = default) => _bili.QrGenerateAsync(ct);

    public Task<QRState> QrPoll(string key, CancellationToken ct = default) => _bili.QrPollAsync(key, ct);

    public Task Logout(CancellationToken ct = default)
    {
        _bili.Logout();
        lock (_accountMu) _account = new AuthStatus();
        return Task.CompletedTask;
    }

    /// <summary>Re-reads the account behind the stored cookies.</summary>
    public async Task RefreshAccount(CancellationToken ct = default)
    {
        if (_bili.CookieValue("SESSDATA").Length == 0)
        {
            lock (_accountMu) _account = new AuthStatus();
            return;
        }
        try
        {
            await AuthStatus(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is BiliException or HttpRequestException)
        {
            Debug.WriteLine($"[bili] refresh account failed: {ex.Message}");
        }
    }

    public AuthStatus Account
    {
        get
        {
            lock (_accountMu) return _account;
        }
    }

    // -----------------------------------------------------------------------
    // History / watch later / favourites
    // -----------------------------------------------------------------------

    /// <summary>Watch history for one business type: video, live, article or pgc.</summary>
    public Task<FeedPage> History(string kind, CancellationToken ct = default)
        => History(kind, "", ct);

    /// <summary>Continuation of <see cref="History(string, CancellationToken)"/> using a <see cref="FeedPage.Cursor"/>.</summary>
    public Task<FeedPage> History(string kind, string cursor, CancellationToken ct = default)
    {
        var business = kind switch
        {
            "live" => "live",
            "article" => "article",
            "pgc" => "pgc",
            _ => "archive",
        };
        var (max, viewAt) = ParseHistoryCursor(cursor);
        return _bili.WatchHistoryBusinessAsync(business, 24, max, viewAt, ct);
    }

    public Task DeleteHistory(string kid, CancellationToken ct = default) => _bili.DeleteHistoryAsync(kid, ct);

    /// <summary>Remote watch-history search. <paramref name="kind"/> uses the page filter ids.</summary>
    public Task<FeedPage> SearchHistory(string kind, string keyword, int page, CancellationToken ct = default)
    {
        var business = kind switch
        {
            "all" => "all",
            "video" => "archive",
            "live" => "live",
            "article" => "article",
            "pgc" => "pgc",
            "bangumi" => "pgc",
            _ => "",
        };
        return _bili.SearchWatchHistoryAsync(keyword, business, page, ct);
    }

    public async Task<List<VideoCard>> WatchLater(CancellationToken ct = default)
        => (await _bili.WatchLaterAsync(ct).ConfigureAwait(false)).Items;

    public Task AddWatchLater(long aid, CancellationToken ct = default) => _bili.AddWatchLaterAsync(aid, ct);

    public Task DeleteWatchLater(long aid, CancellationToken ct = default) => _bili.DeleteWatchLaterAsync(aid, ct);

    /// <summary>Subscription state of the collection that contains this video.</summary>
    public Task<bool> CollectionSubscribed(long aid, string bvid, CancellationToken ct = default)
        => _bili.CollectionSubscribedAsync(aid, bvid, ct);

    /// <summary>Subscribe to or unsubscribe from a collection, preserving its id across episode switches.</summary>
    public Task SetCollectionSubscribed(long seasonId, bool subscribed, CancellationToken ct = default)
        => _bili.SetCollectionSubscribedAsync(seasonId, subscribed, ct);

    /// <summary>Current audience count for a VOD part, or 0 when unavailable/hidden.</summary>
    public Task<long> Viewers(long aid, long cid, CancellationToken ct = default)
        => _bili.ViewersAsync(aid, cid, ct);

    /// <summary>Whether the signed-in account follows this uploader.</summary>
    public Task<bool> IsFollowing(long mid, CancellationToken ct = default)
        => _bili.IsFollowingAsync(mid, ct);

    /// <summary>Public follower count of an uploader (shown under the UP name in the video rail).</summary>
    public Task<long> FollowerCount(long mid, CancellationToken ct = default)
        => _bili.FollowerCountAsync(mid, ct);

    /// <summary>Follow or unfollow an uploader (CSRF-protected write).</summary>
    public Task SetFollowing(long mid, bool following, CancellationToken ct = default)
        => _bili.SetFollowingAsync(mid, following, ct);

    /// <summary>Remove a follower from the account (CSRF-protected write; does not block them).</summary>
    public Task RemoveFollower(long mid, CancellationToken ct = default)
        => _bili.RemoveFollowerAsync(mid, ct);

    public Task<List<FavFolder>> FavFolders(CancellationToken ct = default) => _bili.FavFoldersAsync(ct);

    public Task<List<FavFolder>> CollectedFavFolders(CancellationToken ct = default)
        => _bili.CollectedFavFoldersAsync(ct);

    /// <summary>Edit one of the account's own created favorite folders. title must not be
    /// blank; isPrivate=true makes it private, null omits privacy so the server keeps it.</summary>
    public Task EditFavFolder(long mediaId, string title, string intro, bool? isPrivate = null, CancellationToken ct = default)
        => _bili.EditFavFolderAsync(mediaId, title, intro, isPrivate, ct);

    /// <summary>Delete one of the account's own created favorite folders.</summary>
    public Task DeleteFavFolder(long mediaId, CancellationToken ct = default)
        => _bili.DeleteFavFolderAsync(mediaId, ct);

    /// <summary>Unsubscribe from a collected folder or UGC collection described by the list model.
    /// IsCollection selects the season endpoint; otherwise fav/folder/unfav is used.</summary>
    public Task UnsubscribeCollectedFavFolder(FavFolder folder, CancellationToken ct = default)
    {
        if (folder is null) throw new BiliException(-400, "收藏夹标识无效");
        return _bili.UnsubscribeCollectedFavFolderAsync(folder.Id, folder.IsCollection, ct);
    }

    /// <summary>Unsubscribe from a collected folder by id; pass isCollection for type 21 UGC collections.</summary>
    public Task UnsubscribeCollectedFavFolder(long mediaId, bool isCollection, CancellationToken ct = default)
        => _bili.UnsubscribeCollectedFavFolderAsync(mediaId, isCollection, ct);

    public Task<FeedPage> FavItems(long mediaId, int page, CancellationToken ct = default)
        => _bili.FavItemsAsync(mediaId, page, ct);

    public Task<FeedPage> FavSeasonItems(long seasonId, int page, CancellationToken ct = default)
        => _bili.FavSeasonItemsAsync(seasonId, page, ct);

    public Task<FeedPage> FollowedPgc(int type, int page, CancellationToken ct = default)
        => _bili.FollowedPgcAsync(type, page, ct);

    public Task<PgcFollowPage> FollowedPgcDetail(int type, int followStatus, int page, int pageSize = 24,
        CancellationToken ct = default)
        => _bili.FollowedPgcDetailAsync(type, followStatus, page, pageSize, ct);

    public Task SetPgcFollowStatus(long seasonId, int status, CancellationToken ct = default)
        => _bili.SetPgcFollowStatusAsync(seasonId, status, ct);

    public Task UnfollowPgcByType(long seasonId, long seasonType, CancellationToken ct = default)
        => _bili.UnfollowPgcByTypeAsync(seasonId, seasonType, ct);

    /// <summary>Unfollow a followed PGC bangumi or cinema season (CSRF-protected write).</summary>
    public Task UnfollowPgc(long seasonId, CancellationToken ct = default)
        => _bili.UnfollowPgcAsync(seasonId, ct);

    /// <summary>Loads a PGC season (番剧/电影/纪录片…) by episode id or season id.</summary>
    public Task<PgcSeason> PgcSeason(long epId, long seasonId, CancellationToken ct = default)
        => _bili.PgcSeasonAsync(epId, seasonId, ct);

    /// <summary>Follows or unfollows a PGC season (追番 / 追剧 / 想看).</summary>
    public Task SetPgcFollow(long seasonId, bool follow, CancellationToken ct = default)
        => _bili.PgcFollowAsync(seasonId, follow, ct);

    /// <summary>Reports a PGC episode heartbeat (type=4) for history/progress sync.</summary>
    public Task PgcHeartbeat(string bvid, long aid, long cid, long epId, long seasonId, long played, int subType,
        CancellationToken ct = default)
        => _bili.PgcHeartbeatAsync(bvid, aid, cid, epId, seasonId, played, subType, ct);

    // -----------------------------------------------------------------------
    // Feeds
    // -----------------------------------------------------------------------

    public async Task<FeedPage> Recommend(string cursor, bool fresh, CancellationToken ct = default)
    {
        var source = _settings.Get().Recommend.Source;
        return FilterFeed(await _bili.RecommendAsync(cursor, fresh, source, ct).ConfigureAwait(false));
    }

    public async Task<FeedPage> Popular(int page, CancellationToken ct = default)
        => FilterFeed(await _bili.PopularAsync(page, ct).ConfigureAwait(false));

    public Task<FeedPage> Weekly(int number, CancellationToken ct = default) => _bili.WeeklyAsync(number, ct);

    public Task<List<WeeklyIssue>> WeeklyIssues(CancellationToken ct = default) => _bili.WeeklyIssuesAsync(ct);

    public Task<FeedPage> Precious(int page, CancellationToken ct = default) => _bili.PreciousAsync(page, ct);

    public Task<FeedPage> CinemaList(long seasonType, string order, long page, CancellationToken ct = default)
        => _bili.CinemaListAsync(seasonType, order, page, ct);

    public Task<FeedPage> CinemaFilter(long page, CinemaFilter filter, CancellationToken ct = default)
        => _bili.PgcFilterAsync(page, filter, ct);

    public Task<List<HotWord>> HotWords(CancellationToken ct = default) => _bili.HotWordsAsync(ct);

    public Task<List<string>> SearchSuggestions(string term, CancellationToken ct = default)
        => _bili.SearchSuggestionsAsync(term, ct);

    public Task<FeedPage> Ranking(long rid, CancellationToken ct = default) => _bili.RankingAsync(rid, ct);

    public Task<FeedPage> RankPgc(int seasonType, CancellationToken ct = default) => _bili.RankPgcAsync(seasonType, ct);

    public Task<FeedPage> Bangumi(long page, CancellationToken ct = default) => _bili.BangumiAsync(page, ct);

    public Task<AnimeHome> AnimeHome(CancellationToken ct = default) => _bili.AnimeHomeAsync(ct);

    public Task<FeedPage> AnimeFeed(string cursor, CancellationToken ct = default) => _bili.AnimeFeedAsync(cursor, ct);

    public Task<FeedPage> Cinema(long page, CancellationToken ct = default) => _bili.CinemaAsync(page, ct);

    public Task<FeedPage> Region(long rid, int page, CancellationToken ct = default)
        => _bili.RegionAsync(rid, page, ct);

    /// <summary>Synchronous because the UI builds its sidebar before anything is awaited.</summary>
    public List<Channel> Channels()
    {
        try
        {
            return _bili.ChannelsAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is BiliException or HttpRequestException)
        {
            Debug.WriteLine($"[bili] channels failed: {ex.Message}");
            return new List<Channel>();
        }
    }

    public Task<SearchResult> Search(string keyword, int page, string order, CancellationToken ct = default)
        => _bili.SearchAsync(keyword, page, order, ct);

    public Task<SearchAll> SearchAll(string keyword, int page, CancellationToken ct = default)
        => _bili.SearchAllAsync(keyword, page, ct);

    public Task<SearchResult> SearchLive(string keyword, int page, CancellationToken ct = default)
        => _bili.SearchLiveAsync(keyword, page, ct);

    public Task<SearchResult> SearchArticles(string keyword, int page, CancellationToken ct = default)
        => _bili.SearchArticlesAsync(keyword, page, ct);

    public Task<SearchResult> SearchFiltered(string keyword, int page, string order, long duration, long tid,
        CancellationToken ct = default)
        => _bili.SearchFilteredAsync(keyword, page, order, duration, tid, ct);

    public Task<List<UserCard>> SearchUsers(string keyword, int page, CancellationToken ct = default)
        => _bili.SearchUsersAsync(keyword, page, ct);

    /// <summary>Drops blank/ad cards and anything matching the blocked lists.</summary>
    private FeedPage FilterFeed(FeedPage page)
    {
        var cfg = _settings.Get();
        if (!cfg.Recommend.FilterAds) return page;

        var kept = new List<VideoCard>(page.Items.Count);
        foreach (var item in page.Items)
        {
            if (item.Title.Length == 0 && item.Bvid.Length == 0 && item.RoomId == 0) continue;
            if (Blocked(item.Title, cfg.Recommend.BlockedKeywords)) continue;
            if (Blocked(item.Owner?.Name ?? "", cfg.Recommend.BlockedUps)) continue;
            kept.Add(item);
        }
        page.Items = kept;
        return page;
    }

    private static bool Blocked(string text, List<string> words)
    {
        if (text.Length == 0 || words.Count == 0) return false;
        var lower = text.ToLowerInvariant();
        foreach (var raw in words)
        {
            var word = raw.Trim();
            if (word.Length == 0) continue;
            if (lower.Contains(word.ToLowerInvariant(), StringComparison.Ordinal)) return true;
        }
        return false;
    }

    // -----------------------------------------------------------------------
    // Video
    // -----------------------------------------------------------------------

    /// <summary>Last watched position (seconds) stored by Bilibili for this part, or 0.</summary>
    public Task<double> LastPlayTime(string bvid, long aid, long cid, CancellationToken ct = default)
        => _bili.LastPlayTimeAsync(bvid, aid, cid, ct);

    public async Task Heartbeat(string bvid, long aid, long cid, long played, CancellationToken ct = default)
    {
        // Anonymous heartbeats are rejected upstream; skip them like BiliGo does.
        if (_bili.CookieValue("SESSDATA").Length == 0) return;
        await _bili.HeartbeatAsync(bvid, aid, cid, played, ct).ConfigureAwait(false);
    }

    public async Task<Storyboard> Storyboard(string bvid, long cid, CancellationToken ct = default)
    {
        var shot = await _bili.StoryboardAsync(bvid, cid, ct).ConfigureAwait(false);
        for (var i = 0; i < shot.Images.Count; i++) shot.Images[i] = _media.Image(shot.Images[i]);
        return shot;
    }

    public Task<VideoDetail> Detail(string bvid, CancellationToken ct = default) => _bili.DetailAsync(bvid, ct);

    public Task<VideoEngagement> VideoEngagement(long aid, string bvid, CancellationToken ct = default)
        => _bili.VideoEngagementAsync(aid, bvid, ct);
    public Task LikeVideo(long aid, string bvid, bool liked, CancellationToken ct = default)
        => _bili.LikeVideoAsync(aid, bvid, liked, ct);
    public Task CoinVideo(long aid, string bvid, int count, bool alsoLike, CancellationToken ct = default)
        => _bili.CoinVideoAsync(aid, bvid, count, alsoLike, ct);
    public Task<VideoTripleResult> TripleVideo(long aid, string bvid, CancellationToken ct = default)
        => _bili.TripleVideoAsync(aid, bvid, ct);
    public Task<List<FavFolder>> FavoriteFolders(long aid, string bvid, CancellationToken ct = default)
        => _bili.FavoriteFoldersAsync(aid, bvid, ct);
    public Task SetFavoriteFolders(long aid, string bvid, IEnumerable<long> addIds, IEnumerable<long> delIds, CancellationToken ct = default)
        => _bili.SetFavoriteFoldersAsync(aid, bvid, addIds, delIds, ct);

    /// <summary>
    /// Resolves a playback session: picks the requested quality, pins the
    /// configured CDN and builds a loopback DASH manifest.
    /// </summary>
    public async Task<PlayResult> Play(string bvid, long cid, long qn, CancellationToken ct = default)
    {
        var cfg = _settings.Get();
        if (qn == 0) qn = cfg.Player.Quality;
        if (qn == 0) qn = 80;

        if (cid == 0)
        {
            var detail = await _bili.DetailAsync(bvid, ct).ConfigureAwait(false);
            cid = detail.Cid;
        }

        var data = await _bili.PlayUrlAsync(bvid, cid, qn, ct).ConfigureAwait(false);
        return BuildPlayResult(data, cfg);
    }

    /// <summary>Resolves a PGC (番剧/电影/…) episode stream the same way as a UGC video.</summary>
    public async Task<PlayResult> PlayPgc(long epId, string bvid, long aid, long cid, long qn, CancellationToken ct = default)
    {
        var cfg = _settings.Get();
        if (qn == 0) qn = cfg.Player.Quality;
        if (qn == 0) qn = 80;
        var data = await _bili.PgcPlayUrlAsync(epId, cid, qn, ct).ConfigureAwait(false);
        return BuildPlayResult(data, cfg);
    }

    private PlayResult BuildPlayResult(PlayUrlData data, SettingsModel cfg)
    {
        var res = new PlayResult { Qn = data.Qn, Duration = data.Duration, Qualities = data.Qualities };

        if (data.Dash is null || data.Dash.Video.Count == 0)
        {
            if (data.Durl.Count > 0)
            {
                // durl is a progressive container: MP4 for PGC and newer archive replies,
                // FLV for legacy archive replies. They need different players in the webview.
                res.Kind = data.Format.Contains("flv", StringComparison.OrdinalIgnoreCase) ? "flv" : "mp4";
                var durl = Rewrite(data.Durl[0], cfg.Cdn);
                res.CdnHost = HostOf(durl);
                res.Url = _media.Proxy(durl);
                return res;
            }
            throw new BiliException(-1, "没有可用的播放地址，可能需要在网页版登录后重试");
        }

        var video = PickVideo(data.Dash.Video, data.Qn, cfg.Player.PlayStrategy);
        var audio = PickAudio(data.Dash.Audio);
        if (video.BaseUrl.Length == 0)
            throw new BiliException(-1, "没有可用的播放地址，可能需要在网页版登录后重试");

        video.BaseUrl = Rewrite(video.BaseUrl, cfg.Cdn);
        if (audio.BaseUrl.Length > 0) audio.BaseUrl = Rewrite(audio.BaseUrl, cfg.Cdn);
        // Keep every signed backup mirror available to the proxy so one dead CDN node does
        // not abort playback while the other candidates can still serve the same byte ranges.
        for (var i = 0; i < video.BackupUrl.Count; i++) video.BackupUrl[i] = Rewrite(video.BackupUrl[i], cfg.Cdn);
        for (var i = 0; i < audio.BackupUrl.Count; i++) audio.BackupUrl[i] = Rewrite(audio.BackupUrl[i], cfg.Cdn);

        res.Kind = "dash";
        res.Cdn = cfg.Cdn.Node;
        res.CdnHost = HostOf(video.BaseUrl);
        res.Url = _media.BuildMpd(data, video, audio);
        _media.Proxy(video.BaseUrl, video.BackupUrl);
        res.AudioUrl = audio.BaseUrl.Length > 0 ? _media.Proxy(audio.BaseUrl, audio.BackupUrl) : "";
        if (data.Qn > 0) res.Qn = video.Id;
        return res;
    }

    private static string HostOf(string url) =>
        System.Uri.TryCreate(url, System.UriKind.Absolute, out var uri) ? uri.Host : "";

    /// <summary>Applies the CDN pin and the PCDN block to one media URL.</summary>
    private static string Rewrite(string raw, CdnSettings cdn)
    {
        if (raw.Length == 0) return raw;
        if (cdn.Mode == "manual" && cdn.Node.Length > 0 && cdn.Node != "auto")
            return BiliClient.ApplyNode(raw, cdn.Node);
        if (cdn.BlockPCDN && BiliClient.IsPcdn(raw))
            return BiliClient.ApplyNode(raw, "08c");
        return raw;
    }

    /// <summary>Chooses the track for the requested quality, honouring the persisted codec strategy.</summary>
    private static DashStream PickVideo(List<DashStream> streams, long want, string strategy)
    {
        var best = new DashStream();
        var bestScore = long.MinValue;

        // Bilibili DASH codec ids: 7 = AVC, 12 = HEVC, 13 = AV1. "默认" keeps the
        // long-standing AVC preference; an explicit strategy outranks quality so the
        // chosen codec wins, and the remaining order still falls back to AVC then
        // whatever is available when that codec is missing from the response.
        var prefer = strategy switch { "av1" => 13, "hevc" => 12, _ => 7 };
        long Score(DashStream s) => (s.Codecid == prefer ? 100000 : 0) + s.Id * 10 + (s.Codecid == 7 ? 1000 : 0);

        foreach (var s in streams)
        {
            if (s.Id > want) continue;
            if (best.BaseUrl.Length == 0 || Score(s) > bestScore)
            {
                best = s;
                bestScore = Score(s);
            }
        }
        if (best.BaseUrl.Length == 0)
        {
            foreach (var s in streams)
            {
                if (best.BaseUrl.Length == 0 || Score(s) > bestScore)
                {
                    best = s;
                    bestScore = Score(s);
                }
            }
        }
        return best;
    }

    private static DashStream PickAudio(List<DashStream> streams)
    {
        var best = new DashStream();
        foreach (var s in streams)
        {
            // Dolby and Hi-Res cannot be decoded by the webview.
            if (s.Id is 30250 or 30251) continue;
            if (best.BaseUrl.Length == 0 || s.Bandwidth > best.Bandwidth) best = s;
        }
        return best;
    }

    public Task<List<Danmaku>> Danmaku(long cid, CancellationToken ct = default) => _bili.DanmakuAsync(cid, ct);

    /// <summary>Loads danmaku from a Bilibili page link or a direct XML/JSON danmaku address.</summary>
    public Task<DanmakuFetchResult> DanmakuFromUrl(string rawUrl, CancellationToken ct = default)
        => DanmakuUrl.FetchSourceAsync(rawUrl, _bili, ct);

    public Task VideoSendDanmaku(long aid, string bvid, long cid, string text, long progressMs,
        int mode, int fontSize, int color, CancellationToken ct = default)
        => _bili.SendVideoDanmakuAsync(aid, bvid, cid, text, progressMs, mode, fontSize, color, ct);

    public Task<List<ViewPoint>> Viewpoints(string bvid, long cid, CancellationToken ct = default)
        => _bili.ViewpointsAsync(bvid, cid, ct);

    /// <summary>Official CC subtitle tracks for one part (empty when the video has none).</summary>
    public Task<List<SubtitleTrack>> Subtitles(string bvid, long cid, CancellationToken ct = default)
        => _bili.SubtitlesAsync(bvid, cid, ct);

    public Task<HighEnergy?> Heat(string bvid, long aid, long cid, CancellationToken ct = default)
        => _bili.HighEnergyAsync(bvid, aid, cid, ct);

    public Task<List<VideoCard>> Related(string bvid, CancellationToken ct = default)
        => _bili.RelatedAsync(bvid, ct);

    public Task<CommentPage> Comments(long aid, int page, string sort = "hot", CancellationToken ct = default)
        => _bili.CommentsAsync(aid, page, sort, ct);

    public Task<CommentPage> PgcComments(long aid, string cursor, string sort = "hot", CancellationToken ct = default)
        => _bili.PgcCommentsAsync(aid, cursor, sort, ct);

    // -----------------------------------------------------------------------
    // Live
    // -----------------------------------------------------------------------

    public Task<FeedPage> LiveList(int page, CancellationToken ct = default) => _bili.LiveListAsync(page, ct);

    public Task<LiveRoom> LiveInfo(long roomId, CancellationToken ct = default)
        => _bili.LiveRoomInfoAsync(roomId, ct);

    /// <summary>直播间当前在线观众数（onlineNum）；-1 表示暂不可得。</summary>
    public Task<long> LiveOnline(long roomId, long anchorUid, CancellationToken ct = default)
        => _bili.LiveOnlineAsync(roomId, anchorUid, ct);

    public Task<List<LiveFollow>> LiveFollows(CancellationToken ct = default) => _bili.LiveFollowsAsync(ct);

    public Task<List<LiveAreaGroup>> LiveAreas(CancellationToken ct = default) => _bili.LiveAreasAsync(ct);

    public Task<FeedPage> LiveAreaRooms(long parentId, long areaId, int page, CancellationToken ct = default)
        => _bili.LiveAreaRoomsAsync(parentId, areaId, page, ct);

    public async Task<PlayResult> LivePlay(long roomId, long qn = 10000, CancellationToken ct = default)
    {
        var room = await _bili.LivePlayUrlAsync(roomId, qn, ct).ConfigureAwait(false);
        var res = new PlayResult { Kind = "flv", Qn = room.Qn, Qualities = room.Qualities, CdnHost = HostOf(room.LiveUrl) };
        if (room.Format == "hls")
        {
            res.Kind = "hls";
            res.Url = _media.ProxyHls(room.LiveUrl);
        }
        else
        {
            res.Url = _media.Proxy(room.LiveUrl, room.LiveUrls.Skip(1));
        }
        return res;
    }

    /// <summary>
    /// Opens the danmaku websocket of a room and forwards messages through
    /// <see cref="AppServices.LiveMessage"/> until <see cref="LiveStopChat"/>.
    /// </summary>
    public Task LiveStartChat(long roomId, CancellationToken ct = default)
    {
        CancellationTokenSource cts;
        lock (_chatMu)
        {
            if (_chats.ContainsKey(roomId)) return Task.CompletedTask;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _chats[roomId] = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var attempt = 0;
                while (!cts.IsCancellationRequested)
                {
                    var started = DateTime.UtcNow;
                    try
                    {
                        // Tag every broadcast with its source room: with several live windows
                        // open the global LiveMessage event fans out to all of them.
                        Action<LiveMsg> publish = msg =>
                        {
                            if (msg.RoomId == 0) msg.RoomId = roomId;
                            AppServices.PublishLiveMessage(msg);
                        };
                        await _bili.LiveChatAsync(roomId, publish, cts.Token).ConfigureAwait(false);
                        if (cts.IsCancellationRequested) break;
                        Debug.WriteLine($"[live] chat {roomId} socket closed by server, reconnecting");
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[live] chat {roomId} closed: {ex.Message}");
                        AppServices.PublishLiveMessage(new LiveMsg { Kind = "system", RoomId = roomId, Text = "弹幕连接中断，正在重连…" });
                    }

                    // A connection that lasted a while means the network is healthy again; do
                    // not keep the backoff from a previous outage.
                    if ((DateTime.UtcNow - started).TotalSeconds > 30) attempt = 0;
                    attempt++;
                    var delayMs = Math.Min(15000, (int)(800 * Math.Pow(1.8, Math.Min(attempt, 8))));
                    try
                    {
                        await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                lock (_chatMu)
                {
                    if (_chats.TryGetValue(roomId, out var current) && current == cts) _chats.Remove(roomId);
                }
                cts.Dispose();
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    public void LiveStopChat(long roomId)
    {
        CancelChat(roomId);
    }

    private void CancelChat(long roomId)
    {
        CancellationTokenSource? cts;
        lock (_chatMu)
        {
            if (!_chats.TryGetValue(roomId, out cts)) return;
            _chats.Remove(roomId);
        }
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already torn down by the reader loop.
        }
    }

    /// <summary>Closes every chat socket; used when the window goes away.</summary>
    public void LiveStopAllChats()
    {
        long[] rooms;
        lock (_chatMu) rooms = _chats.Keys.ToArray();
        foreach (var room in rooms) CancelChat(room);
    }

    public Task LiveSendDanmaku(long roomId, string text, int mode, int fontSize, int color,
        CancellationToken ct = default)
        => _bili.SendDanmakuAsync(roomId, text, mode, fontSize, color, ct);

    /// <summary>该直播间的醒目留言档位（价格、时长、字数上限、官方配色）。需要登录。</summary>
    public Task<SuperChatConfig> LiveSuperChatConfig(long roomId, long anchorUid, long parentAreaId, long areaId,
        CancellationToken ct = default)
        => _bili.SuperChatConfigAsync(roomId, anchorUid, parentAreaId, areaId, ct);

    /// <summary>下单并发送醒目留言；费用从账号的电池余额中扣除。</summary>
    public Task<SuperChatOrderResult> SendLiveSuperChat(long roomId, long anchorUid, long parentAreaId, long areaId,
        SuperChatConfig config, SuperChatTier tier, string message, CancellationToken ct = default)
        => _bili.SendSuperChatAsync(roomId, anchorUid, parentAreaId, areaId, config, tier, message, ct);

    /// <summary>当前房间进行中的天选时刻/天选福袋；没有时返回 null。</summary>
    public Task<LiveLottery?> LiveLotteryCheck(long roomId, CancellationToken ct = default)
        => _bili.LiveLotteryCheckAsync(roomId, ct);

    public Task LiveLotteryJoin(long id, long giftId, int giftNum, CancellationToken ct = default)
        => _bili.LiveLotteryJoinAsync(id, giftId, giftNum, ct);

    // -----------------------------------------------------------------------
    // Dynamic
    // -----------------------------------------------------------------------

    public Task<DynamicPage> DynamicTimeline(string offset, CancellationToken ct = default)
        => _bili.DynamicTimelineAsync(offset, ct);

    public Task<DynamicPage> DynamicSpace(long uid, string offset, CancellationToken ct = default)
        => _bili.DynamicSpaceAsync(uid, offset, ct);

    public Task<DynamicPortal> DynamicPortal(bool more = false, CancellationToken ct = default)
        => _bili.DynamicPortalAsync(more, ct);

    public Task<List<string>> DynamicLatestIds(long uid, CancellationToken ct = default)
        => _bili.DynamicLatestIdsAsync(uid, ct);

    public Task<DynamicReserveUpdate> DynReserve(string dynId, string reserveId, int curStatus, long total,
        CancellationToken ct = default)
        => _bili.DynReserveAsync(dynId, reserveId, curStatus, total, ct);

    public Task<FollowingPage> Followings(int page, long mid = 0, CancellationToken ct = default)
        => _bili.FollowingsAsync(page, ct, mid);

    public Task<FollowingPage> Followers(int page, long mid = 0, CancellationToken ct = default)
        => _bili.FollowersAsync(page, ct, mid);

    public Task<List<RelationGroup>> RelationGroups(CancellationToken ct = default)
        => _bili.RelationGroupsAsync(ct);

    public Task<FollowingPage> RelationGroupMembers(long tagId, int page, CancellationToken ct = default)
        => _bili.RelationGroupMembersAsync(tagId, page, ct);

    public Task<FollowingPage> SearchFollowings(string keyword, int page, CancellationToken ct = default)
        => _bili.SearchFollowingsAsync(keyword, page, ct);

    public Task<List<long>> RelationUserGroupIds(long mid, CancellationToken ct = default)
        => _bili.RelationUserGroupIdsAsync(mid, ct);

    public Task<long> CreateRelationGroup(string name, CancellationToken ct = default)
        => _bili.CreateRelationGroupAsync(name, ct);

    public Task RenameRelationGroup(long tagId, string name, CancellationToken ct = default)
        => _bili.RenameRelationGroupAsync(tagId, name, ct);

    public Task DeleteRelationGroup(long tagId, CancellationToken ct = default)
        => _bili.DeleteRelationGroupAsync(tagId, ct);

    public Task SetRelationGroups(long mid, IReadOnlyList<long> tagIds, CancellationToken ct = default)
        => _bili.SetRelationGroupsAsync(mid, tagIds, ct);

    public Task DynLike(string dynId, bool up, CancellationToken ct = default)
        => _bili.DynLikeAsync(dynId, up, ct);

    public Task DynRepost(string dynId, string content, CancellationToken ct = default)
        => _bili.DynRepostAsync(dynId, content, ct);

    public Task<MessageImageUpload> DynUploadImage(byte[] bytes, string fileName, string mime,
        CancellationToken ct = default)
        => _bili.DynUploadImageAsync(bytes, fileName, mime, ct);

    public Task<string> DynPublish(string text, IReadOnlyList<MessageImageUpload> images,
        CancellationToken ct = default)
        => _bili.DynPublishAsync(text, images, ct);

    public Task DynReply(string oid, int type, string message, CancellationToken ct = default,
        Dictionary<string, long>? mentions = null)
        => _bili.DynReplyAsync(oid, type, message, ct, mentions);

    public Task<ReplyPage> DynRepliesPage(string oid, int type, int pn, CancellationToken ct = default)
        => _bili.DynRepliesPageAsync(oid, type, pn, ct);

    public Task<List<DynamicReply>> DynReplyChildren(string oid, int type, long root, int pn,
        CancellationToken ct = default)
        => _bili.DynReplyChildrenAsync(oid, type, root, pn, ct);

    public Task DynReplyTo(string oid, int type, string message, long root, long parent,
        CancellationToken ct = default, Dictionary<string, long>? mentions = null)
        => _bili.DynReplyToAsync(oid, type, message, root, parent, ct, mentions);

    public Task<List<DynamicReply>> DynReplies(string oid, int type, CancellationToken ct = default)
        => _bili.DynRepliesAsync(oid, type, ct);

    public Task<FeedPage> DynHistory(CancellationToken ct = default) => DynHistory("", ct);

    /// <summary>Continuation of <see cref="DynHistory(CancellationToken)"/> using a <see cref="FeedPage.Cursor"/>.</summary>
    public Task<FeedPage> DynHistory(string cursor, CancellationToken ct = default)
    {
        var (max, viewAt) = ParseHistoryCursor(cursor);
        return _bili.WatchHistoryAsync(max, viewAt, ct);
    }

    // -----------------------------------------------------------------------
    // Space / messages
    // -----------------------------------------------------------------------

    public Task<User> SpaceProfile(long mid, CancellationToken ct = default) => _bili.SpaceProfileAsync(mid, ct);

    public Task<FeedPage> SpaceVideos(long mid, int page, CancellationToken ct = default)
        => _bili.SpaceVideosAsync(mid, page, ct);

    public Task<SpaceCollectionPage> SpaceCollections(long mid, int page, CancellationToken ct = default)
        => _bili.SpaceCollectionsAsync(mid, page, ct);

    public Task<FeedPage> SpaceCollectionVideos(long mid, long id, bool isSeries, int page,
        CancellationToken ct = default)
        => _bili.SpaceCollectionVideosAsync(mid, id, isSeries, page, ct);

    public Task<List<MessageSession>> MessageSessions(CancellationToken ct = default)
        => _bili.MessageSessionsAsync(ct);

    public Task<int> MessageUnread(CancellationToken ct = default) => _bili.MessageUnreadAsync(ct);

    public Task<ChatMessage> MessageSend(long talkerId, string text, CancellationToken ct = default)
        => _bili.MessageSendAsync(talkerId, text, ct);

    public Task<List<ChatMessage>> MessageHistory(long talkerId, CancellationToken ct = default)
        => _bili.MessageHistoryAsync(talkerId, ct);

    public Task<MessageUnreadSummary> MessageUnreadSummary(CancellationToken ct = default)
        => _bili.MessageUnreadSummaryAsync(ct);

    /// <summary>Splits a watch-history cursor of the form "max:view_at".</summary>
    private static (long Max, long ViewAt) ParseHistoryCursor(string cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return (0, 0);
        var sep = cursor.IndexOf(':');
        if (sep <= 0) return (0, 0);
        long.TryParse(cursor.AsSpan(0, sep), out var max);
        long.TryParse(cursor.AsSpan(sep + 1), out var viewAt);
        return (max, viewAt);
    }

    public Task<MessageNoticePage> MessageNotices(string kind, long cursorId, long cursorTime, CancellationToken ct = default)
        => _bili.MessageNoticesAsync(kind, cursorId, cursorTime, ct);

    public Task MessageAck(long talkerId, long sequence, CancellationToken ct = default)
        => _bili.MessageAckAsync(talkerId, sequence, ct);

    public Task<int> MessageReadAll(CancellationToken ct = default)
        => _bili.MessageReadAllAsync(ct);

    public Task<List<MessageEmotePack>> MessageEmotes(CancellationToken ct = default)
        => _bili.MessageEmotesAsync(ct);

    public Task<MessageImageUpload> MessageUploadImage(byte[] bytes, string fileName, string mime, CancellationToken ct = default)
        => _bili.MessageUploadImageAsync(bytes, fileName, mime, ct);

    public Task<ChatMessage> MessageSendImage(long talkerId, MessageImageUpload image, CancellationToken ct = default)
        => _bili.MessageSendImageAsync(talkerId, image, ct);

    // -----------------------------------------------------------------------
    // Settings
    // -----------------------------------------------------------------------

    public SettingsModel GetSettings() => _settings.Get();

    public SettingsModel UpdateSettings(string patchJson) => _settings.Update(patchJson);

    public SettingsModel ResetSettings() => _settings.Reset();

    // -----------------------------------------------------------------------
    // CDN
    // -----------------------------------------------------------------------

    public List<CDNNode> CdnNodes() => BiliClient.Nodes.ToList();

    public Task<List<CDNResult>> TestCdn(string bvid, long cid, CancellationToken ct = default)
        => TestCdnRegion("domestic", bvid, cid, ct);

    /// <summary>Tests either the domestic or the overseas CDN mirror group.</summary>
    public async Task<List<CDNResult>> TestCdnRegion(string region, string bvid, long cid, CancellationToken ct = default,
        IReadOnlyList<string>? keys = null)
    {
        var sample = await ResolveCdnSampleAsync(bvid, cid, ct).ConfigureAwait(false);
        if (sample.Length == 0)
            throw new BiliException(-1, "无法获取测速样本，请检查网络后重试");
        var selected = new List<string>();
        if (keys is { Count: > 0 })
        {
            foreach (var key in keys)
            {
                var node = BiliClient.NodeByKey(key);
                if (node is null || node.Host.Length == 0) continue;
                if (!string.Equals(node.Region, region, StringComparison.OrdinalIgnoreCase)) continue;
                if (!selected.Contains(key)) selected.Add(key);
            }
        }
        if (selected.Count == 0)
        {
            foreach (var node in BiliClient.Nodes)
            {
                if (node.Host.Length == 0) continue;
                if (!string.Equals(node.Region, region, StringComparison.OrdinalIgnoreCase)) continue;
                selected.Add(node.Key);
            }
        }
        var concurrency = Math.Clamp(_settings.Get().Cdn.TestConcurrency, 1, 10);
        var seconds = Math.Clamp(_settings.Get().Cdn.TestSeconds, 1, 10);
        return await _bili.TestCdnAsync(sample, selected.Count > 0 ? selected : null, concurrency, seconds, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// CDN 测速需要一个带签名、可改写的媒体地址；设置页没有当前播放页，因此这里
    /// 依次尝试传入的视频、固定的公开测试视频和当前热门列表，自行解析出 bvid + cid。
    /// </summary>
    private async Task<string> ResolveCdnSampleAsync(string bvid, long cid, CancellationToken ct)
    {
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async Task<string> TryVideoAsync(string id, long knownCid)
        {
            if (string.IsNullOrWhiteSpace(id) || !tried.Add(id)) return "";
            var useCid = knownCid;
            if (useCid <= 0)
            {
                try
                {
                    var detail = await _bili.DetailAsync(id, ct).ConfigureAwait(false);
                    useCid = detail.Cid;
                    if (useCid <= 0 && detail.Pages.Count > 0) useCid = detail.Pages[0].Cid;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { return ""; }
            }
            if (useCid <= 0) return "";
            return await _bili.PlaySampleUrlAsync(id, useCid, ct).ConfigureAwait(false);
        }

        // 1. The caller may hand us the video currently open in the player.
        var sample = await TryVideoAsync(bvid, cid).ConfigureAwait(false);
        if (sample.Length > 0) return sample;

        // 2. Known public sample video (CID is resolved from the view API, never hardcoded).
        sample = await TryVideoAsync("BV1GJ411x7h7", 0).ConfigureAwait(false);
        if (sample.Length > 0) return sample;

        // 3. Fall back to a currently popular video, which also carries its first CID.
        try
        {
            var feed = await _bili.PopularAsync(1, ct).ConfigureAwait(false);
            foreach (var card in feed.Items)
            {
                if (string.IsNullOrWhiteSpace(card.Bvid)) continue;
                sample = await TryVideoAsync(card.Bvid, card.Cid).ConfigureAwait(false);
                if (sample.Length > 0) return sample;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* fall through to the friendly error */ }
        return "";
    }

    // -----------------------------------------------------------------------
    // Proxy helpers
    // -----------------------------------------------------------------------

    public string Proxy(string raw) => _media.Proxy(raw);

    public string Image(string raw) => _media.Image(raw);

    public string ProxyHls(string raw) => _media.ProxyHls(raw);

}
