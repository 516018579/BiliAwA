using System.Text.Json;

namespace BiliAwA.Core;

public partial class BiliClient
{
    // -----------------------------------------------------------------------
    // Heartbeat (watch-history reporting)
    // -----------------------------------------------------------------------

    public async Task HeartbeatAsync(string bvid, long aid, long cid, long played, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var form = new Dictionary<string, string>
        {
            ["aid"] = aid.ToString(),
            ["bvid"] = bvid,
            ["cid"] = cid.ToString(),
            ["mid"] = CookieValue("DedeUserID"),
            ["csrf"] = CookieValue("bili_jct"),
            ["played_time"] = played.ToString(),
            ["realtime"] = played.ToString(),
            ["start_ts"] = now,
            ["type"] = "3",
            ["dt"] = "2",
            ["play_type"] = "0",
        };
        await PostFormAsync("https://api.bilibili.com/x/click-interface/web/heartbeat", form,
            "https://www.bilibili.com/video/" + bvid, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Last watched position (seconds) Bilibili stored for this exact part, or 0 when
    /// there is none. The player API reports milliseconds and uses -1 for finished;
    /// last_play_cid guards multi-part videos against resuming another part.
    /// </summary>
    public async Task<double> LastPlayTimeAsync(string bvid, long aid, long cid, CancellationToken ct = default)
    {
        if (aid <= 0 || cid <= 0) return 0;
        var query = new Dictionary<string, string>
        {
            ["aid"] = aid.ToString(),
            ["cid"] = cid.ToString(),
        };
        var data = await GetAsync("https://api.bilibili.com/x/player/v2", query,
            "https://www.bilibili.com/video/" + bvid, ct).ConfigureAwait(false);
        var lastCid = data.Long("last_play_cid");
        if (lastCid > 0 && lastCid != cid) return 0;
        var milliseconds = data.Long("last_play_time");
        return milliseconds > 0 ? milliseconds / 1000.0 : 0;
    }

    // -----------------------------------------------------------------------
    // playurl
    // -----------------------------------------------------------------------

    /// <summary>Posts a video danmaku at the current playback position (milliseconds).</summary>
    public async Task SendVideoDanmakuAsync(long aid, string bvid, long cid, string text, long progressMs,
        int mode, int fontSize, int color, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "请先登录");
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new BiliException(-400, "弹幕不能为空");
        if (text.Length > 100) throw new BiliException(-400, "弹幕不能超过100个字符");
        if (cid <= 0 || (aid <= 0 && string.IsNullOrWhiteSpace(bvid)))
            throw new BiliException(-400, "视频标识无效");
        ValidateDanmakuStyle(mode, fontSize, color);

        var form = new Dictionary<string, string>
        {
            ["type"] = "1",
            ["oid"] = cid.ToString(),
            ["msg"] = text,
            ["progress"] = Math.Max(0, progressMs).ToString(),
            ["mode"] = mode.ToString(),
            ["fontsize"] = fontSize.ToString(),
            ["color"] = color.ToString(),
            ["pool"] = "0",
            ["csrf"] = csrf,
            // Without rnd Bilibili enforces a 90 second cooldown; this is its web client's value.
            ["rnd"] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000).ToString(),
        };
        if (aid > 0) form["aid"] = aid.ToString();
        if (!string.IsNullOrWhiteSpace(bvid)) form["bvid"] = bvid.Trim();
        await PostFormAsync("https://api.bilibili.com/x/v2/dm/post", form, RefererFor(bvid), ct)
            .ConfigureAwait(false);
    }

    private static void ValidateDanmakuStyle(int mode, int fontSize, int color)
    {
        if (mode is not (1 or 4 or 5)) throw new BiliException(-400, "不支持的弹幕位置");
        if (fontSize is not (12 or 16 or 18 or 25 or 36 or 45 or 64))
            throw new BiliException(-400, "不支持的弹幕字号");
        if (color is < 0 or > 0xFFFFFF) throw new BiliException(-400, "弹幕颜色无效");
    }

    public async Task<PlayUrlData> PlayUrlAsync(string bvid, long cid, long qn, CancellationToken ct = default)
    {
        if (qn == 0) qn = 80;
        var query = new Dictionary<string, string>
        {
            ["bvid"] = bvid,
            ["cid"] = cid.ToString(),
            ["qn"] = qn.ToString(),
            ["fnval"] = "4048",
            ["fourk"] = "1",
            ["fnver"] = "0",
        };
        var data = await GetWbiAsync("https://api.bilibili.com/x/player/wbi/playurl", query,
            "https://www.bilibili.com/video/" + bvid, ct).ConfigureAwait(false);

        return ParsePlayUrl(data);
    }

    /// <summary>Parses a UGC or PGC playurl payload (both share the quality/dash/durl shape).</summary>
    private static PlayUrlData ParsePlayUrl(JsonElement data)
    {
        var result = new PlayUrlData
        {
            Qn = data.Long("quality"),
            Duration = data.Long("timelength") / 1000,
            Format = data.Str("format"),
        };

        foreach (var du in data.Arr("durl"))
        {
            var e = (JsonElement?)du;
            var u = e.Str("url");
            if (u.Length > 0) result.Durl.Add(u);
            result.DurlSize.Add(e.Long("size"));
        }

        var dashEl = data.Prop("dash");
        if (dashEl is not null)
        {
            if (result.Duration == 0) result.Duration = (long)dashEl.Value.Dbl("duration");

            if (dashEl.Value.Arr("video").Count > 0)
            {
                var dash = new DashInfo { Duration = dashEl.Value.Dbl("duration") };
                foreach (var vEl in dashEl.Value.Arr("video"))
                {
                    var v = (JsonElement?)vEl;
                    var baseUrl = v.Str("baseUrl");
                    if (baseUrl.Length == 0) baseUrl = v.Str("base_url");
                    var backup = v.StrList("backupUrl");
                    if (backup.Count == 0) backup = v.StrList("backup_url");

                    var init = v.Prop("SegmentBase").Str("initialization");
                    var index = v.Prop("SegmentBase").Str("indexRange");
                    if (init.Length == 0)
                    {
                        init = v.Prop("segment_base").Str("initialization");
                        index = v.Prop("segment_base").Str("index_range");
                    }

                    dash.Video.Add(new DashStream
                    {
                        Id = v.Long("id"),
                        BaseUrl = baseUrl,
                        BackupUrl = backup,
                        Bandwidth = v.Long("bandwidth"),
                        Codecs = v.Str("codecs"),
                        Width = v.Long("width"),
                        Height = v.Long("height"),
                        FrameRate = v.Str("frameRate"),
                        MimeType = v.Str("mimeType"),
                        InitRange = init,
                        IndexRange = index,
                        StartWithSap = (int)v.Long("startWithSap"),
                        Codecid = v.Long("codecid"),
                    });
                }
                foreach (var aEl in dashEl.Value.Arr("audio"))
                {
                    var a = (JsonElement?)aEl;
                    var baseUrl = a.Str("baseUrl");
                    if (baseUrl.Length == 0) baseUrl = a.Str("base_url");
                    var backup = a.StrList("backupUrl");
                    if (backup.Count == 0) backup = a.StrList("backup_url");

                    var init = a.Prop("segment_base").Str("initialization");
                    var index = a.Prop("segment_base").Str("index_range");
                    if (init.Length == 0)
                    {
                        init = a.Prop("SegmentBase").Str("initialization");
                        index = a.Prop("SegmentBase").Str("indexRange");
                    }

                    dash.Audio.Add(new DashStream
                    {
                        Id = a.Long("id"),
                        BaseUrl = baseUrl,
                        BackupUrl = backup,
                        Bandwidth = a.Long("bandwidth"),
                        Codecs = a.Str("codecs"),
                        MimeType = a.Str("mimeType"),
                        InitRange = init,
                        IndexRange = index,
                    });
                }
                result.Dash = dash;
            }
        }

        var accepts = data.Arr("accept_quality");
        var descs = data.StrList("accept_description");
        for (var i = 0; i < accepts.Count; i++)
        {
            result.Qualities.Add(new Quality
            {
                Qn = ((JsonElement?)accepts[i]).Long(),
                Desc = i < descs.Count ? descs[i] : "",
            });
        }

        // Fall back to support_formats when the accept_* arrays are absent.
        if (result.Qualities.Count == 0)
        {
            foreach (var f in data.Arr("support_formats"))
            {
                var e = (JsonElement?)f;
                var qn2 = e.Long("quality");
                if (qn2 == 0) continue;
                result.Qualities.Add(new Quality
                {
                    Qn = qn2,
                    Desc = e.Str("new_description"),
                });
                result.SupportFormats.Add(e.Str("format"));
            }
        }
        return result;
    }

    /// <summary>
    /// Resolves stream addresses for one PGC episode. The endpoint lives on pgc/player and
    /// wraps its payload in "result"; its dash shape matches the UGC player.
    /// </summary>
    public async Task<PlayUrlData> PgcPlayUrlAsync(long epId, long cid, long qn, CancellationToken ct = default)
    {
        if (epId <= 0) throw new BiliException(-400, "剧集标识无效");
        if (qn == 0) qn = 80;
        var query = new Dictionary<string, string>
        {
            ["ep_id"] = epId.ToString(),
            ["cid"] = cid.ToString(),
            ["qn"] = qn.ToString(),
            ["fnval"] = "4048",
            ["fourk"] = "1",
            ["fnver"] = "0",
        };
        var data = await GetResultAsync("https://api.bilibili.com/pgc/player/web/playurl", query,
            "https://www.bilibili.com/bangumi/play/ep" + epId, ct).ConfigureAwait(false);
        return ParsePlayUrl(data);
    }

    // -----------------------------------------------------------------------
    // PGC season (番剧 / 电影 / 国创 / 纪录片 …)
    // -----------------------------------------------------------------------

    /// <summary>Loads a PGC season by episode id (preferred) or season id.</summary>
    public async Task<PgcSeason> PgcSeasonAsync(long epId, long seasonId, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string>();
        if (epId > 0) query["ep_id"] = epId.ToString();
        else if (seasonId > 0) query["season_id"] = seasonId.ToString();
        else throw new BiliException(-400, "番剧标识无效");

        var data = await GetResultAsync("https://api.bilibili.com/pgc/view/web/season", query,
            RefererMain, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object) throw new BiliException(-404, "番剧信息不存在或已下架");

        var season = new PgcSeason
        {
            SeasonId = data.Long("season_id"),
            MediaId = data.Long("media_id"),
            Title = data.Str("title"),
            Cover = J.AbsUrl(data.Str("cover")),
            Desc = data.Str("evaluate"),
            Subtitle = data.Str("subtitle"),
            Type = (int)data.Long("type"),
            ShowSeasonType = (int)data.Long("show_season_type"),
            NewEpDesc = data.Prop("new_ep").Str("desc"),
        };
        if (season.ShowSeasonType == 0)
        {
            // Older replies omit show_season_type; "type" carries the category in that case.
            season.ShowSeasonType = season.Type;
        }

        var rating = data.Prop("rating");
        season.Score = rating.Dbl("score");
        season.RatingCount = rating.Long("count");

        var up = data.Prop("up_info");
        season.Owner = new Owner
        {
            Mid = up.Long("mid"),
            Name = up.Str("uname"),
            Face = J.AbsUrl(up.Str("avatar")),
        };
        season.Follower = up.Long("follower");

        var stat = data.Prop("stat");
        season.Stat = new Stat
        {
            View = stat.Long("views"),
            Danmaku = stat.Long("danmakus"),
            Like = stat.Long("likes"),
            Coin = stat.Long("coins"),
            Reply = stat.Long("reply"),
            Fav = stat.Long("favorites") > 0 ? stat.Long("favorites") : stat.Long("favorite"),
        };

        var userStatus = data.Prop("user_status");
        season.Followed = userStatus.Long("follow") == 1 || userStatus.Long("follow_status") > 0;

        var pubTime = data.Prop("publish").Str("pub_time");
        if (pubTime.Length > 0 && System.DateTime.TryParseExact(pubTime, "yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var published))
        {
            season.Pubdate = new System.DateTimeOffset(published).ToUnixTimeSeconds();
        }

        foreach (var el in data.Arr("episodes"))
        {
            var ep = ParsePgcEpisode(el);
            if (ep.EpId > 0) season.Episodes.Add(ep);
        }
        foreach (var secEl in data.Arr("section"))
        {
            var sec = secEl.Prop("");
            var section = new PgcEpisodeSection { Title = secEl.Str("title") };
            foreach (var el in secEl.Arr("episodes"))
            {
                var ep = ParsePgcEpisode(el);
                if (ep.EpId > 0) section.Episodes.Add(ep);
            }
            if (section.Episodes.Count > 0)
            {
                if (section.Title.Length == 0) section.Title = "更多";
                season.Sections.Add(section);
            }
        }
        if (season.SeasonId <= 0) throw new BiliException(-404, "番剧信息不存在或已下架");
        return season;
    }

    private static PgcEpisode ParsePgcEpisode(JsonElement e)
    {
        var epId = e.Long("ep_id");
        if (epId <= 0) epId = e.Long("id");
        var title = e.Str("title");
        var showTitle = e.Str("show_title");
        if (showTitle.Length == 0)
        {
            showTitle = long.TryParse(title, out var number) && number > 0 ? $"第{number}话" : title;
        }
        return new PgcEpisode
        {
            EpId = epId,
            Aid = e.Long("aid"),
            Bvid = e.Str("bvid"),
            Cid = e.Long("cid"),
            Title = title,
            LongTitle = e.Str("long_title"),
            ShowTitle = showTitle,
            Cover = J.AbsUrl(e.Str("cover")),
            Duration = e.Long("duration"),
            Pubdate = e.Long("pub_time"),
            Badge = e.Str("badge"),
            Status = (int)e.Long("status"),
            SectionType = (int)e.Long("section_type"),
        };
    }

    /// <summary>Reports a PGC episode heartbeat (type=4, sub_type=category) so history/progress syncs.</summary>
    public async Task PgcHeartbeatAsync(string bvid, long aid, long cid, long epId, long seasonId, long played,
        int subType, CancellationToken ct = default)
    {
        if (epId <= 0 || cid <= 0) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var form = new Dictionary<string, string>
        {
            ["aid"] = aid.ToString(),
            ["bvid"] = bvid,
            ["cid"] = cid.ToString(),
            ["epid"] = epId.ToString(),
            ["sid"] = seasonId.ToString(),
            ["mid"] = CookieValue("DedeUserID"),
            ["csrf"] = CookieValue("bili_jct"),
            ["played_time"] = played.ToString(),
            ["realtime"] = played.ToString(),
            ["start_ts"] = now,
            ["type"] = "4",
            ["sub_type"] = (subType > 0 ? subType : 1).ToString(),
            ["dt"] = "2",
            ["play_type"] = "0",
        };
        await PostFormAsync("https://api.bilibili.com/x/click-interface/web/heartbeat", form,
            "https://www.bilibili.com/bangumi/play/ep" + epId, ct).ConfigureAwait(false);
    }

    /// <summary>Follows or unfollows a PGC season (追番 / 追剧 / 想看).</summary>
    public async Task PgcFollowAsync(long seasonId, bool follow, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "请先登录");
        if (seasonId <= 0) throw new BiliException(-400, "番剧标识无效");
        var data = await PostFormAsync("https://api.bilibili.com/pgc/web/follow/" + (follow ? "add" : "del"),
            new Dictionary<string, string> { ["season_id"] = seasonId.ToString(), ["csrf"] = csrf },
            "https://www.bilibili.com/bangumi/play/ss" + seasonId, ct).ConfigureAwait(false);
        if (data.ValueKind is JsonValueKind.False ||
            (data.ValueKind is JsonValueKind.Number && data.TryGetInt64(out var n) && n <= 0))
            throw new BiliException(0, follow ? "追番失败，请稍后重试" : "取消追番失败，请稍后重试");
    }

    // -----------------------------------------------------------------------
    // Detail
    // -----------------------------------------------------------------------

    public async Task<VideoDetail> DetailAsync(string bvid, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/view",
            new Dictionary<string, string> { ["bvid"] = bvid }, RefererMain, ct).ConfigureAwait(false);
        // Tags only refine the automatic super-resolution choice (animation wording such as
        // MAD/手书/虚拟UP), so fetch them in parallel with the detail instead of delaying it.
        var tagsTask = TagNamesAsync(bvid, ct);

        var detail = new VideoDetail
        {
            Bvid = data.Str("bvid"),
            Aid = data.Long("aid"),
            Cid = data.Long("cid"),
            Title = data.Str("title"),
            Desc = data.Str("desc"),
            Cover = J.AbsUrl(data.Str("pic")),
            Pubdate = data.Long("pubdate"),
            Tid = data.Long("tid"),
            Tname = data.Str("tname"),
            IsUpowerExclusive = data.Bool("is_upower_exclusive"),
            IsUpowerPlay = data.Bool("is_upower_play"),
            Owner = new Owner
            {
                Mid = data.Prop("owner").Long("mid"),
                Name = data.Prop("owner").Str("name"),
                Face = J.AbsUrl(data.Prop("owner").Str("face")),
            },
            Stat = new Stat
            {
                View = data.Prop("stat").Long("view"),
                Danmaku = data.Prop("stat").Long("danmaku"),
                Like = data.Prop("stat").Long("like"),
                Coin = data.Prop("stat").Long("coin"),
                Reply = data.Prop("stat").Long("reply"),
                Fav = data.Prop("stat").Long("favorite"),
            },
        };

        foreach (var p in data.Arr("pages"))
        {
            var e = (JsonElement?)p;
            detail.Pages.Add(new VideoPage
            {
                Cid = e.Long("cid"),
                Page = e.Int("page"),
                Part = e.Str("part"),
                Duration = e.Long("duration"),
            });
        }
        // A video can belong to a creator's UGC collection (合集). The detail API
        // already embeds the whole episode catalogue, so opening a collection does
        // not need another request (and keeps working for multi-section seasons).
        if (data.Prop("ugc_season") is { } season)
        {
            var collection = new VideoCollection
            {
                Id = season.Long("id"),
                Title = season.StrOr("title", detail.Title),
                Cover = J.AbsUrl(season.Str("cover")),
                Intro = season.Str("intro"),
                Mid = season.Long("mid"),
                View = season.Prop("stat").Long("view"),
                EpCount = season.Long("ep_count"),
            };
            var seenEpisodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in season.Arr("sections"))
            {
                var sec = (JsonElement?)section;
                var sectionTitle = sec.Str("title");
                foreach (var item in sec.Arr("episodes"))
                {
                    var ep = (JsonElement?)item;
                    var arc = ep.Prop("arc");
                    var bvidEp = ep.StrOr("bvid", arc.Str("bvid"));
                    var aidEp = ep.Long("aid");
                    if (aidEp <= 0) aidEp = arc.Long("aid");
                    var key = bvidEp.Length > 0 ? bvidEp : "av" + aidEp;
                    if ((bvidEp.Length == 0 && aidEp <= 0) || !seenEpisodes.Add(key)) continue;
                    var duration = arc.Long("duration");
                    if (duration <= 0) duration = ep.Prop("page").Long("duration");
                    collection.Episodes.Add(new VideoCollectionEpisode
                    {
                        Id = ep.Long("id"),
                        Aid = aidEp,
                        Cid = ep.Long("cid"),
                        Bvid = bvidEp,
                        Title = ep.StrOr("title", arc.Str("title")),
                        Cover = J.AbsUrl(arc.StrOr("pic", ep.Str("cover"))),
                        SectionTitle = sectionTitle,
                        Duration = duration,
                    });
                }
            }
            if (collection.EpCount <= 0) collection.EpCount = collection.Episodes.Count;
            if (collection.Episodes.Count > 0) detail.Collection = collection;
        }
        if (data.Prop("desc_v2") is { } descV2 && descV2.Items() is { Count: > 0 })
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in descV2.Items())
            {
                var t = ((JsonElement?)item).Str("raw_text");
                if (t.Length > 0) sb.Append(t);
            }
            if (sb.Length > 0) detail.Desc = sb.ToString();
        }
        // Exclusive 充电 videos carry no playable stream until the account unlocks
        // them; the paywall card (price tier + UP's package name) only comes from
        // elec/show, so ask for it just in this case (other videos answer 62001).
        if (detail.IsUpowerExclusive && !detail.IsUpowerPlay)
        {
            detail.Charge = await LoadChargeInfoAsync(detail, ct).ConfigureAwait(false);
        }
        try
        {
            detail.IsAnime = AnimeClassifier.IsAnime(detail.Tid, detail.Tname, await tagsTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Tags are optional; a failure simply falls back to the zone-only decision.
        }
        return detail;
    }

    /// <summary>User-facing tags of a video, used by the automatic super-resolution model.</summary>
    private async Task<List<string>> TagNamesAsync(string bvid, CancellationToken ct)
    {
        var data = await GetAsync("https://api.bilibili.com/x/tag/archive/tags",
            new Dictionary<string, string> { ["bvid"] = bvid }, RefererMain, ct).ConfigureAwait(false);
        var names = new List<string>();
        foreach (var tag in data.Items()) names.Add(tag.Str("tag_name"));
        return names;
    }

    private async Task<VideoChargeInfo?> LoadChargeInfoAsync(VideoDetail detail, CancellationToken ct)
    {
        try
        {
            var data = await GetAsync("https://api.bilibili.com/x/web-interface/elec/show",
                new Dictionary<string, string>
                {
                    ["mid"] = detail.Owner.Mid.ToString(),
                    ["bvid"] = detail.Bvid,
                },
                $"https://www.bilibili.com/video/{detail.Bvid}/", ct).ConfigureAwait(false);
            if (data.Prop("show_info").Prop("high_level") is not { ValueKind: JsonValueKind.Object } level)
                return null;
            var jump = level.Prop("jump_url");
            var info = new VideoChargeInfo
            {
                Title = level.Str("title"),
                SubTitle = level.Str("sub_title"),
                ButtonText = level.StrOr("button_text", "去开通"),
                PaywallUrl = jump.Str("paywall_link"),
                Intro = level.Str("intro"),
            };
            if (info.PaywallUrl.Length == 0) info.PaywallUrl = jump.Str("up_link");
            if (info.ButtonText.Length == 0) info.ButtonText = "去开通";
            return info;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // A missing card must not hide the exclusive notice itself.
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // Danmaku (protobuf DmSegMobileReply + XML fallback)
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // UGC collection subscription (合集订阅)
    // -----------------------------------------------------------------------

    /// <summary>Reads whether the signed-in account follows the collection that owns this video.
    /// The public ugc_season payload has no favorite flag; the archive relation endpoint does.</summary>
    public async Task<bool> CollectionSubscribedAsync(long aid, string bvid, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string>();
        if (aid > 0) query["aid"] = aid.ToString();
        if (!string.IsNullOrWhiteSpace(bvid)) query["bvid"] = bvid.Trim();
        if (query.Count == 0) throw new BiliException(-400, "视频标识无效");
        var referer = string.IsNullOrWhiteSpace(bvid) ? RefererMain : "https://www.bilibili.com/video/" + bvid.Trim();
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/archive/relation", query, referer, ct)
            .ConfigureAwait(false);
        var state = data.Prop("season_fav");
        if (state is null || state.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BiliException(0, "未能读取合集订阅状态");
        return state.Value.GetBoolean();
    }

    /// <summary>Subscribe to or unsubscribe from a UGC collection. Uses the Web cookie and CSRF
    /// form exactly once; the caller keeps the previous state until this call succeeds.</summary>
    public async Task SetCollectionSubscribedAsync(long seasonId, bool subscribed, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (seasonId <= 0) throw new BiliException(-400, "合集标识无效");
        var endpoint = subscribed ? "fav" : "unfav";
        var form = new Dictionary<string, string>
        {
            ["season_id"] = seasonId.ToString(),
            ["platform"] = "web",
            ["csrf"] = csrf,
        };
        await PostFormAsync("https://api.bilibili.com/x/v3/fav/season/" + endpoint, form, RefererMain, ct)
            .ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Archive engagement: the signed-in account's like, coins and favorites.
    // These are account actions, not the public statistics returned by view.
    // -----------------------------------------------------------------------

    public async Task<VideoEngagement> VideoEngagementAsync(long aid, string bvid, CancellationToken ct = default)
    {
        if (CookieValue("SESSDATA").Length == 0) throw new BiliException(-101, "账号未登录");
        var query = new Dictionary<string, string>();
        if (aid > 0) query["aid"] = aid.ToString();
        else if (!string.IsNullOrWhiteSpace(bvid)) query["bvid"] = bvid.Trim();
        else throw new BiliException(-400, "视频标识无效");
        var referer = string.IsNullOrWhiteSpace(bvid) ? RefererMain : "https://www.bilibili.com/video/" + bvid.Trim();
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/archive/relation", query, referer, ct)
            .ConfigureAwait(false);
        // A public view returns zero/default fields. Do not mistake that for a signed-out account.
        var liked = data.Prop("like");
        var favorited = data.Prop("favorite");
        if (liked is null || favorited is null || liked.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BiliException(0, "未能读取点赞收藏状态");
        return new VideoEngagement
        {
            Liked = liked.Value.GetBoolean(),
            Coined = (int)Math.Clamp(data.Long("coin"), 0, 2),
            Favorited = favorited.Value.GetBoolean(),
        };
    }

    /// <summary>Like (true) or cancel the like (false).</summary>
    public async Task LikeVideoAsync(long aid, string bvid, bool liked, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (aid <= 0) throw new BiliException(-400, "视频标识无效");
        var form = new Dictionary<string, string>
        {
            ["aid"] = aid.ToString(), ["like"] = liked ? "1" : "2", ["csrf"] = csrf,
        };
        await PostFormAsync("https://api.bilibili.com/x/web-interface/archive/like", form, RefererFor(bvid), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Give one or two coins to an archive. Coins cannot be refunded by the API.</summary>
    public async Task CoinVideoAsync(long aid, string bvid, int count, bool alsoLike, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (aid <= 0) throw new BiliException(-400, "视频标识无效");
        if (count is < 1 or > 2) throw new BiliException(-400, "投币数量只能为 1 或 2");
        var form = new Dictionary<string, string>
        {
            ["aid"] = aid.ToString(), ["multiply"] = count.ToString(),
            ["selectLike"] = alsoLike ? "1" : "0", ["csrf"] = csrf,
        };
        await PostFormAsync("https://api.bilibili.com/x/web-interface/coin/add", form, RefererFor(bvid), ct)
            .ConfigureAwait(false);
    }

    /// <summary>One request to Bilibili's own web triple action: like, give the video up to two coins,
    /// and save it in the default favorite folder. The service may report partial per-action results;
    /// callers must apply only the flags that came back true. A request can spend coins irreversibly.</summary>
    public async Task<VideoTripleResult> TripleVideoAsync(long aid, string bvid, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (CookieValue("SESSDATA").Length == 0 || csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (aid <= 0 && string.IsNullOrWhiteSpace(bvid)) throw new BiliException(-400, "视频标识无效");
        var form = new Dictionary<string, string> { ["csrf"] = csrf };
        if (aid > 0) form["aid"] = aid.ToString();
        else form["bvid"] = bvid.Trim();
        var data = await PostFormAsync("https://api.bilibili.com/x/web-interface/archive/like/triple", form, RefererFor(bvid), ct)
            .ConfigureAwait(false);
        return new VideoTripleResult
        {
            Liked = TripleFlag(data, "like"),
            Coined = TripleFlag(data, "coin"),
            Favorited = TripleFlag(data, "fav"),
            Multiply = (int)Math.Clamp(data.Long("multiply"), 0, 2),
        };
    }

    private static bool TripleFlag(JsonElement data, string name)
    {
        var value = data.Prop(name);
        if (value is null || value.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BiliException(0, "一键三连返回结果异常，请刷新后确认互动状态");
        return value.Value.GetBoolean();
    }

    /// <summary>The signed-in account's favorite folders, marked with membership of this video.</summary>
    public async Task<List<FavFolder>> FavoriteFoldersAsync(long aid, string bvid, CancellationToken ct = default)
    {
        var mid = CookieValue("DedeUserID");
        if (CookieValue("SESSDATA").Length == 0 || mid.Length == 0) throw new BiliException(-101, "账号未登录");
        var query = new Dictionary<string, string> { ["up_mid"] = mid, ["type"] = "2" };
        if (aid > 0) query["rid"] = aid.ToString();
        var data = await GetAsync("https://api.bilibili.com/x/v3/fav/folder/created/list-all", query, RefererFor(bvid), ct)
            .ConfigureAwait(false);
        var folders = new List<FavFolder>();
        foreach (var row in data.Arr("list"))
        {
            var f = (JsonElement?)row;
            var id = f.Long("id");
            if (id <= 0) continue;
            folders.Add(new FavFolder
            {
                Id = id, Title = f.Str("title"), Count = f.Long("media_count"), Selected = f.Long("fav_state") != 0,
                IsDefault = (f.Long("attr") & 2) == 0,
            });
        }
        if (aid > 0 && folders.Count > 0)
        {
            // The folder list does not reliably fill fav_state for a supplied rid.
            // Read each folder's resource ids so the chooser starts from real membership.
            var memberships = await Task.WhenAll(folders.Select(async folder =>
            {
                if (folder.Count <= 0) return false;
                var ids = await GetAsync("https://api.bilibili.com/x/v3/fav/resource/ids",
                    new Dictionary<string, string>
                    {
                        ["media_id"] = folder.Id.ToString(),
                        ["platform"] = "web",
                    }, RefererFor(bvid), ct).ConfigureAwait(false);
                // GetAsync unwraps the envelope: data itself is the array of resources.
                return ids.Items().Any(row => row.Long("id") == aid);
            })).ConfigureAwait(false);
            for (var i = 0; i < folders.Count; i++) folders[i].Selected = memberships[i];
        }
        return folders;
    }

    /// <summary>Add this archive to and/or remove it from the named favorite folders in one request.</summary>
    public async Task SetFavoriteFoldersAsync(long aid, string bvid, IEnumerable<long> addIds, IEnumerable<long> delIds,
        CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (aid <= 0) throw new BiliException(-400, "视频标识无效");
        var add = addIds.Where(id => id > 0).Distinct().ToList();
        var del = delIds.Where(id => id > 0).Distinct().ToList();
        if (add.Count == 0 && del.Count == 0) return;
        var form = new Dictionary<string, string>
        {
            ["rid"] = aid.ToString(), ["type"] = "2",
            ["add_media_ids"] = string.Join(",", add), ["del_media_ids"] = string.Join(",", del), ["csrf"] = csrf,
        };
        // The web v3 endpoint can answer code=0 without changing anything (success_num=0).
        // The gateway endpoint is the one shared by the web and mobile clients.
        await PostFormAsync("https://api.bilibili.com/medialist/gateway/coll/resource/deal", form, RefererFor(bvid), ct)
            .ConfigureAwait(false);
        // A successful envelope does not guarantee that every folder accepted the change.
        foreach (var (folderId, wanted) in add.Select(id => (id, true)).Concat(del.Select(id => (id, false))))
        {
            var ids = await GetAsync("https://api.bilibili.com/x/v3/fav/resource/ids",
                new Dictionary<string, string> { ["media_id"] = folderId.ToString(), ["platform"] = "web" },
                RefererFor(bvid), ct).ConfigureAwait(false);
            if (ids.Items().Any(row => row.Long("id") == aid) != wanted)
                throw new BiliException(0, "收藏夹未能更新，该收藏夹可能受B站保护，请稍后重试");
        }
    }

    private static string RefererFor(string? bvid) =>
        string.IsNullOrWhiteSpace(bvid) ? RefererMain : "https://www.bilibili.com/video/" + bvid.Trim();

    // -----------------------------------------------------------------------
    // Live audience figure shown by the VOD player while its controls are up
    // -----------------------------------------------------------------------

    /// <summary>Returns the number of people watching this video part right now, or 0 when
    /// the API hides its audience figure. This is an audience metric, not a play counter.</summary>
    public async Task<long> ViewersAsync(long aid, long cid, CancellationToken ct = default)
    {
        if (aid <= 0 || cid <= 0) return 0;
        var data = await GetAsync("https://api.bilibili.com/x/player/online/total",
            new Dictionary<string, string>
            {
                ["aid"] = aid.ToString(),
                ["cid"] = cid.ToString(),
            }, RefererMain, ct).ConfigureAwait(false);
        var visibility = data.Prop("show_switch");
        if (visibility is { ValueKind: JsonValueKind.Object } sw &&
            sw.Prop("total") is { ValueKind: JsonValueKind.False }) return 0;
        var raw = data.Str("total");
        if (raw.Length == 0) raw = data.Str("count");
        return ParseAudience(raw);
    }

    private static long ParseAudience(string raw)
    {
        // Values arrive as strings, sometimes abbreviated: "1", "1000+", "1.2万".
        raw = raw.Trim().Replace(",", "").TrimEnd('+');
        if (raw.Length == 0) return 0;
        double scale = 1;
        if (raw.EndsWith('万')) { scale = 10_000; raw = raw[..^1].Trim(); }
        else if (raw.EndsWith('亿')) { scale = 100_000_000; raw = raw[..^1].Trim(); }
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return 0;
        return (long)Math.Min(long.MaxValue / 2, Math.Round(value * scale));
    }

    private sealed class SegDanmaku
    {
        public ulong Id;
        public Danmaku Value = new();
    }

    /// <summary>Resolves the part cid of a video page without loading tags or other detail extras.</summary>
    public async Task<(long Cid, string Bvid, string Title, int Page, int PageCount)> DanmakuTargetAsync(
        string bvid, long aid, int page, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(bvid)) query["bvid"] = bvid.Trim();
        else if (aid > 0) query["aid"] = aid.ToString();
        else throw new BiliException(-400, "视频标识无效");

        var data = await GetAsync("https://api.bilibili.com/x/web-interface/view", query,
            RefererMain, ct).ConfigureAwait(false);
        var pages = data.Arr("pages");
        var pageCount = pages.Count;
        var wanted = page > 0 ? page : 1;
        long cid = 0;
        if (pageCount > 0)
        {
            if (wanted > pageCount)
                throw new BiliException(0, "该视频只有 " + pageCount + " P");
            foreach (var el in pages)
            {
                if (el.Int("page") != wanted) continue;
                cid = el.Long("cid");
                break;
            }
            if (cid <= 0) throw new BiliException(0, "未找到第 " + wanted + " P");
        }
        else if (wanted == 1)
        {
            cid = data.Long("cid");
        }
        else
        {
            throw new BiliException(0, "该视频只有 1 P");
        }

        var resolvedBvid = data.Str("bvid");
        if (resolvedBvid.Length == 0) resolvedBvid = bvid.Trim();
        return (cid, resolvedBvid, data.Str("title"), wanted, pageCount);
    }

    public async Task<List<Danmaku>> DanmakuAsync(long cid, CancellationToken ct = default)
    {
        var referer = "https://www.bilibili.com/video/av" + cid;
        var list = new List<Danmaku>();
        var seen = new HashSet<ulong>();

        for (var seg = 1; seg <= 12; seg++)
        {
            byte[] body;
            try
            {
                body = await RawGetAsync(
                    $"https://api.bilibili.com/x/v2/dm/web/seg.so?type=1&oid={cid}&segment_index={seg}",
                    referer, ct).ConfigureAwait(false);
            }
            catch (BiliException)
            {
                if (list.Count > 0) break;
                return await DanmakuXmlAsync(cid, ct).ConfigureAwait(false);
            }

            if (body.Length == 0) break;
            var elems = ParseSegment(body);
            if (elems.Count == 0) break;
            foreach (var d in elems)
            {
                if (!seen.Add(d.Id)) continue;
                list.Add(d.Value);
            }
            if (list.Count >= 20000) break;
        }

        if (list.Count == 0) return await DanmakuXmlAsync(cid, ct).ConfigureAwait(false);
        return list.OrderBy(d => d.Time).ToList();
    }

    private static List<SegDanmaku> ParseSegment(byte[] body)
    {
        var list = new List<SegDanmaku>(2048);
        var pos = 0;
        while (pos < body.Length)
        {
            var key = ReadVarint(body, ref pos, out var ok);
            if (!ok) break;
            var field = key >> 3;
            var wire = key & 7;

            if (wire == 2)
            {
                var size = ReadVarint(body, ref pos, out ok);
                if (!ok || size > (ulong)(body.Length - pos)) break;
                var payload = new ReadOnlySpan<byte>(body, pos, (int)size);
                pos += (int)size;
                if (field == 1)
                {
                    var d = DecodeElem(payload.ToArray());
                    if (d is not null) list.Add(d);
                }
                continue;
            }

            var skip = SkipField(body, ref pos, wire);
            if (skip < 0) break;
            pos += skip;
        }
        return list;
    }

    private static SegDanmaku? DecodeElem(byte[] payload)
    {
        var result = new SegDanmaku();
        var pos = 0;
        ulong progress = 0;
        var hasText = false;

        while (pos < payload.Length)
        {
            var key = ReadVarint(payload, ref pos, out var ok);
            if (!ok) return null;
            var field = key >> 3;
            var wire = key & 7;

            switch (wire)
            {
                case 0:
                {
                    var v = ReadVarint(payload, ref pos, out ok);
                    if (!ok) return null;
                    switch (field)
                    {
                        case 1:
                            result.Id = v;
                            break;
                        case 2:
                            progress = v;
                            break;
                        case 3:
                            result.Value.Mode = (int)v;
                            break;
                        case 4:
                            result.Value.Size = (int)v;
                            break;
                        case 5:
                            result.Value.Color = (uint)v;
                            break;
                    }
                    break;
                }
                case 2:
                {
                    var size = ReadVarint(payload, ref pos, out ok);
                    if (!ok || size > (ulong)(payload.Length - pos)) return null;
                    var val = new ReadOnlySpan<byte>(payload, pos, (int)size);
                    pos += (int)size;
                    if (field == 7)
                    {
                        result.Value.Text = System.Text.Encoding.UTF8.GetString(val);
                        hasText = true;
                    }
                    break;
                }
                default:
                {
                    var skip = SkipField(payload, ref pos, wire);
                    if (skip < 0) return null;
                    pos += skip;
                    break;
                }
            }
        }

        result.Value.Time = progress / 1000.0;
        return hasText ? result : null;
    }

    private static ulong ReadVarint(byte[] b, ref int pos, out bool ok)
    {
        ulong v = 0;
        var shift = 0;
        var i = 0;
        ok = false;
        while (pos + i < b.Length && i < 10)
        {
            var c = b[pos + i];
            v |= (ulong)(c & 0x7f) << shift;
            shift += 7;
            i++;
            if (c < 0x80)
            {
                pos += i;
                ok = true;
                return v;
            }
        }
        return 0;
    }

    private static int SkipField(byte[] b, ref int pos, ulong wire)
    {
        switch (wire)
        {
            case 0:
            {
                var before = pos;
                ReadVarint(b, ref pos, out var ok);
                return ok ? pos - before : -1;
            }
            case 1:
                return 8;
            case 5:
                return 4;
            default:
                return -1;
        }
    }

    private async Task<List<Danmaku>> DanmakuXmlAsync(long cid, CancellationToken ct)
    {
        var referer = "https://www.bilibili.com/video/av" + cid;
        var body = await RawGetAsync($"https://api.bilibili.com/x/v1/dm/list.so?oid={cid}", referer, ct)
            .ConfigureAwait(false);
        if (body.Length == 0) return new List<Danmaku>();

        if (body.Length > 2 && body[0] != (byte)'<')
        {
            try
            {
                await using var input = new MemoryStream(body);
                await using var zlib = new System.IO.Compression.ZLibStream(
                    input, System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                await zlib.CopyToAsync(output, ct).ConfigureAwait(false);
                body = output.ToArray();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[bili] danmaku inflate failed: {ex.Message}");
            }
        }

        var text = System.Text.Encoding.UTF8.GetString(body);
        var result = new List<Danmaku>();
        var search = 0;
        while (true)
        {
            var open = text.IndexOf("<d ", search, StringComparison.Ordinal);
            if (open < 0) break;
            var pStart = text.IndexOf("p=\"", open, StringComparison.Ordinal);
            if (pStart < 0) break;
            pStart += 3;
            var pEnd = text.IndexOf('"', pStart);
            if (pEnd < 0) break;
            var attr = text.Substring(pStart, pEnd - pStart);
            var close = text.IndexOf('>', pEnd);
            if (close < 0) break;
            var end = text.IndexOf("</d>", close, StringComparison.Ordinal);
            if (end < 0) break;
            var content = text.Substring(close + 1, end - close - 1);
            search = end + 4;

            var parts = attr.Split(',');
            if (parts.Length < 7) continue;
            result.Add(new Danmaku
            {
                Time = double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 0,
                Mode = int.TryParse(parts[1], out var mode) ? mode : 0,
                Size = int.TryParse(parts[2], out var size) ? size : 0,
                Color = uint.TryParse(parts[3], out var color) ? color : 0,
                Uid = long.TryParse(parts[6], out var uid) ? uid : 0,
                Text = content,
            });
            if (result.Count >= 20000) break;
        }
        return result;
    }

    // -----------------------------------------------------------------------
    // High energy (PBP curve)
    // -----------------------------------------------------------------------

    public async Task<HighEnergy?> HighEnergyAsync(string bvid, long aid, long cid, CancellationToken ct = default)
    {
        var url = "https://bvc.bilivideo.com/pbp/data?aid=" + aid + "&cid=" + cid +
                  "&bvid=" + Uri.EscapeDataString(bvid) + "&r=loader";
        var body = await RawGetAsync(url, RefererMain, ct).ConfigureAwait(false);
        if (body.Length == 0) return null;

        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var root = doc.RootElement;
        foreach (var module in root.Arr("modules"))
        {
            var m = (JsonElement?)module;
            if (m.Str("name") != "pbp") continue;

            var data = m.Prop("params").Prop("data");
            var stepSec = data.Dbl("step_sec");
            var values = data.Prop("events").Prop("default").Items();
            if (values.Count < 2 || !(stepSec > 0)) return null;

            var clean = new List<double>(values.Count);
            for (var i = 0; i < values.Count; i++)
            {
                var v = ((JsonElement?)values[i]).Dbl();
                if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) v = 0;
                clean.Add(v);
            }
            return new HighEnergy
            {
                StepSec = stepSec,
                MaxTime = values.Count * stepSec,
                Values = clean,
            };
        }
        return null;
    }

    // -----------------------------------------------------------------------
    // Viewpoints
    // -----------------------------------------------------------------------

    public async Task<List<ViewPoint>> ViewpointsAsync(string bvid, long cid, CancellationToken ct = default)
    {
        var data = await GetWbiAsync("https://api.bilibili.com/x/player/wbi/v2",
            new Dictionary<string, string> { ["bvid"] = bvid, ["cid"] = cid.ToString() }, RefererMain, ct)
            .ConfigureAwait(false);
        var list = new List<ViewPoint>();
        foreach (var v in data.Arr("view_points"))
        {
            var e = (JsonElement?)v;
            list.Add(new ViewPoint
            {
                From = e.Long("from"),
                To = e.Long("to"),
                Type = (int)e.Long("type"),
                Content = e.Str("content"),
            });
        }
        return list;
    }

    // -----------------------------------------------------------------------
    // Official subtitles (CC)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Subtitle tracks for one part: official multilingual subtitles plus the AI
    /// subtitle. The two player endpoints expose different sets (wbi/v2 carries the
    /// official tracks, player/v2 the AI-generated one), so both are queried and
    /// merged. Best effort: either endpoint failing yields whatever the other has.
    /// </summary>
    public async Task<List<SubtitleTrack>> SubtitlesAsync(string bvid, long cid, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string> { ["bvid"] = bvid, ["cid"] = cid.ToString() };
        var referer = "https://www.bilibili.com/video/" + bvid;
        var list = new List<SubtitleTrack>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var wbiTask = GetWbiAsync("https://api.bilibili.com/x/player/wbi/v2", query, referer, ct);
        var aiTask = GetAsync("https://api.bilibili.com/x/player/v2", query, referer, ct);
        try
        {
            AppendSubtitles(await wbiTask.ConfigureAwait(false), list, seen);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[bili] official subtitles failed: {ex.Message}"); }
        try
        {
            AppendSubtitles(await aiTask.ConfigureAwait(false), list, seen);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[bili] ai subtitles failed: {ex.Message}"); }
        return list;
    }

    private static void AppendSubtitles(JsonElement data, List<SubtitleTrack> list, HashSet<string> seen)
    {
        var sub = data.Prop("subtitle");
        if (sub is null) return;
        foreach (var item in sub.Value.Arr("subtitles"))
        {
            var e = (JsonElement?)item;
            var lan = e.Str("lan").Trim();
            var url = J.AbsUrl(e.Str("subtitle_url").Trim());
            if (lan.Length == 0 || url.Length == 0 || !seen.Add(lan)) continue;
            list.Add(new SubtitleTrack
            {
                Id = e.Long("id"),
                Lan = lan,
                LanDoc = e.Str("lan_doc").Trim(),
                Url = url,
                Type = (int)e.Long("type"),
                AiType = (int)e.Long("ai_type"),
            });
        }
    }

    // -----------------------------------------------------------------------
    // Related
    // -----------------------------------------------------------------------

    public async Task<List<VideoCard>> RelatedAsync(string bvid, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/web-interface/archive/related",
            new Dictionary<string, string> { ["bvid"] = bvid }, RefererMain, ct).ConfigureAwait(false);
        var list = new List<VideoCard>();
        foreach (var it in data.Items())
        {
            if (IsAd(it)) continue;
            list.Add(Card(it));
        }
        return list;
    }

    // -----------------------------------------------------------------------
    // Comments
    // -----------------------------------------------------------------------

    public async Task<CommentPage> CommentsAsync(long aid, int page, string sort = "hot", CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.bilibili.com/x/v2/reply",
            new Dictionary<string, string>
            {
                ["type"] = "1",
                ["oid"] = aid.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = "20",
                // 0 = 按时间（最新）, 2 = 按热度（最热）
                ["sort"] = sort == "new" ? "0" : "2",
            }, RefererMain, ct).ConfigureAwait(false);

        var result = new CommentPage { Next = page + 1 };
        foreach (var r in data.Arr("replies"))
        {
            result.Items.Add(ParseComment((JsonElement?)r));
        }
        var count = data.Prop("page").Long("count");
        result.Total = count;
        result.HasMore = page * 20L < count;
        return result;
    }

    /// <summary>
    /// PGC (bangumi / cinema) episode root comments. The legacy pn-based endpoint only returns the
    /// pinned handful for these oids, so use the cursor-based reply feed the web player itself uses.
    /// </summary>
    public async Task<CommentPage> PgcCommentsAsync(long aid, string cursor, string sort = "hot", CancellationToken ct = default)
    {
        var pagination = JsonSerializer.Serialize(new Dictionary<string, string> { ["offset"] = cursor ?? "" },
            AppJsonContext.Default.DictionaryStringString);
        var data = await GetWbiAsync("https://api.bilibili.com/x/v2/reply/wbi/main",
            new Dictionary<string, string>
            {
                ["oid"] = aid.ToString(),
                ["type"] = "1",
                ["mode"] = sort == "new" ? "2" : "3",
                ["plat"] = "1",
                ["web_location"] = "1315875",
                ["pagination_str"] = pagination,
            }, "https://www.bilibili.com/bangumi/", ct).ConfigureAwait(false);

        var header = data.Prop("cursor");
        var result = new CommentPage { Total = header.Int("all_count") };
        foreach (var r in data.Arr("replies")) result.Items.Add(ParseComment((JsonElement?)r));
        result.NextCursor = header.Prop("pagination_reply").Str("next_offset");
        result.HasMore = !header.Bool("is_end") && result.NextCursor.Length > 0;
        return result;
    }

    private static Comment ParseComment(JsonElement? e)
    {
        var content = e.Prop("content");
        var control = e.Prop("reply_control");
        var maxLine = control.Int("max_line");
        if (maxLine <= 0) maxLine = content.Int("max_line");
        var comment = new Comment
        {
            Rpid = e.Long("rpid"),
            Mid = e.Prop("member").Long("mid"),
            Uname = e.Prop("member").Str("uname"),
            Face = J.AbsUrl(e.Prop("member").Str("avatar")),
            Message = content.Str("message"),
            Like = e.Long("like"),
            Ctime = e.Long("ctime"),
            Count = e.Long("rcount"),
            IsPinned = control.Bool("is_up_top") || control.Bool("is_top"),
            MaxLine = maxLine > 0 ? maxLine : 6,
            JumpLinks = J.JumpLinks(content),
        };
        foreach (var p in content.Arr("pictures"))
        {
            var src = J.AbsUrl(((JsonElement?)p).Str("img_src"));
            if (src.Length > 0) comment.Pictures.Add(src);
        }
        if (content.Prop("emote") is { ValueKind: JsonValueKind.Object } rawEmotes)
        {
            foreach (var entry in rawEmotes.EnumerateObject())
            {
                var emote = ParseMessageEmote(entry.Value);
                if (emote is null) continue;
                var token = entry.Name.Length > 0 ? entry.Name : emote.Text;
                comment.Emotes.TryAdd(token, emote);
            }
        }
        return comment;
    }

    // -----------------------------------------------------------------------
    // Storyboard (hover preview sprites)
    // -----------------------------------------------------------------------

    public async Task<Storyboard> StoryboardAsync(string bvid, long cid, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/player/videoshot",
            new Dictionary<string, string>
            {
                ["bvid"] = bvid,
                ["cid"] = cid.ToString(),
                ["index"] = "1",
            }, "https://www.bilibili.com/video/" + bvid, ct).ConfigureAwait(false);

        var result = new Storyboard
        {
            XLen = (int)data.Long("img_x_len"),
            YLen = (int)data.Long("img_y_len"),
            XSize = (int)data.Long("img_x_size"),
            YSize = (int)data.Long("img_y_size"),
        };
        foreach (var i in data.Arr("index")) result.Index.Add(((JsonElement?)i).Long());
        foreach (var u in data.StrList("image"))
        {
            var abs = J.AbsUrl(u);
            if (abs.Length > 0) result.Images.Add(abs);
        }
        if (result.XLen <= 0) result.XLen = 10;
        if (result.YLen <= 0) result.YLen = 10;
        return result;
    }
}
