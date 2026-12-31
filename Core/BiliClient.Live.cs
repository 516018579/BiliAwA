using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BiliAwA.Core;

public partial class BiliClient
{
    // The recommendation list already carries watched_show.num, the same viewer count the
    // live socket later pushes as WATCHED_CHANGE.num. Keep it so the chat header can show
    // the room count immediately instead of 0 while the socket handshake is in flight.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, long> LiveWatched = new();

    private static void RememberLiveWatched(JsonElement? room)
    {
        var id = room.Long("roomid");
        var num = room.Prop("watched_show").Long("num");
        if (id > 0 && num > 0) LiveWatched[id] = num;
    }

    // -----------------------------------------------------------------------
    // Live rooms (REST)
    // -----------------------------------------------------------------------

    public async Task<FeedPage> LiveListAsync(int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.live.bilibili.com/room/v1/room/get_user_recommend",
            new Dictionary<string, string> { ["page"] = page.ToString(), ["page_size"] = "30" }, RefererLive, ct)
            .ConfigureAwait(false);

        var result = new FeedPage { Cursor = (page + 1).ToString() };
        foreach (var it in data.Items())
        {
            var e = (JsonElement?)it;
            RememberLiveWatched(e);
            var cover = e.Str("user_cover");
            if (cover.Length == 0) cover = e.Str("system_cover");
            result.Items.Add(new VideoCard
            {
                Kind = "live",
                RoomId = e.Long("roomid"),
                Title = e.Str("title"),
                Cover = J.AbsUrl(cover),
                Owner = new Owner
                {
                    Mid = e.Long("uid"),
                    Name = e.Str("uname"),
                    Face = J.AbsUrl(e.Str("face")),
                },
                Stat = new Stat { View = e.Long("online") },
                Rname = e.Str("areaName"),
            });
        }
        result.HasMore = result.Items.Count > 0;
        return result;
    }

    /// <summary>room/v1/Room/get_info reports live_time as a local "yyyy-MM-dd HH:mm:ss" string.</summary>
    private static long ParseLiveStart(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (DateTimeOffset.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var exact))
            return exact.ToUnixTimeSeconds();
        return DateTimeOffset.TryParse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out var parsed)
            ? parsed.ToUnixTimeSeconds()
            : 0;
    }

    public async Task<LiveRoom> LiveRoomInfoAsync(long roomId, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.live.bilibili.com/room/v1/Room/get_info",
            new Dictionary<string, string> { ["room_id"] = roomId.ToString() }, RefererLive, ct).ConfigureAwait(false);

        var room = new LiveRoom
        {
            RoomId = data.Long("room_id"),
            ShortId = data.Long("short_id"),
            Title = data.Str("title"),
            Cover = J.AbsUrl(data.Str("user_cover")),
            Keyframe = J.AbsUrl(data.Str("keyframe")),
            Online = data.Long("online"),
            Watched = LiveWatched.TryGetValue(data.Long("room_id"), out var watched) ? watched : 0,
            LiveStatus = data.Int("live_status"),
            LiveStart = ParseLiveStart(data.Str("live_time")),
            AreaName = data.Str("area_name"),
            ParentAreaId = data.Long("parent_area_id"),
            AreaId = data.Long("area_id"),
            Uid = data.Long("uid"),
            Attention = data.Long("attention"),
        };

        try
        {
            var anchor = await GetAsync("https://api.live.bilibili.com/live_user/v1/UserInfo/get_anchor_in_room",
                new Dictionary<string, string> { ["roomid"] = roomId.ToString() }, RefererLive, ct)
                .ConfigureAwait(false);
            var info = anchor.Prop("info");
            room.Uname = info.Str("uname");
            room.Face = J.AbsUrl(info.Str("face"));
            if (info.Long("uid") != 0) room.Uid = info.Long("uid");
        }
        catch (BiliException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[bili] live anchor lookup failed: {ex.Message}");
        }
        return room;
    }

    /// <summary>
    /// 直播间当前在线观众数。高能榜接口的 onlineNum 是独立的在线快照，
    /// 既不是人气（room_info.online），也不是累计「看过」（watched_show.num）。
    /// 接口需要主播 uid（ruid），未知时返回 -1。
    /// </summary>
    public async Task<long> LiveOnlineAsync(long roomId, long anchorUid, CancellationToken ct = default)
    {
        if (roomId <= 0 || anchorUid <= 0) return -1;
        var data = await GetAsync("https://api.live.bilibili.com/xlive/general-interface/v1/rank/getOnlineGoldRank",
            new Dictionary<string, string>
            {
                ["roomId"] = roomId.ToString(),
                ["ruid"] = anchorUid.ToString(),
                ["page"] = "1",
                ["pageSize"] = "1",
            }, RefererLive, ct).ConfigureAwait(false);
        return data.Prop("onlineNum") is { } n ? n.Long() : -1;
    }

    public async Task<LiveRoom> LivePlayUrlAsync(long roomId, long qn, CancellationToken ct = default)
    {
        if (qn == 0) qn = 10000;
        var data = await GetAsync("https://api.live.bilibili.com/xlive/web-room/v2/index/getRoomPlayInfo",
            new Dictionary<string, string>
            {
                ["room_id"] = roomId.ToString(),
                ["protocol"] = "0,1",
                ["format"] = "0,1,2",
                ["codec"] = "0,1",
                ["qn"] = qn.ToString(),
                ["platform"] = "web",
                ["ptype"] = "8",
                ["dolby"] = "5",
                // Official web player requests the richer quality labels: media_base_desc
                // carries e.g. "1080P 原画" plus the "高帧率" tag instead of plain "原画".
                ["qn_desc_more_ab"] = "1",
            }, RefererLive, ct).ConfigureAwait(false);

        var room = new LiveRoom { RoomId = roomId };

        var playurl = data.Prop("playurl_info").Prop("playurl");
        var qnLabels = new Dictionary<long, string>();
        foreach (var qEl in playurl.Arr("g_qn_desc"))
        {
            var qd = (JsonElement?)qEl;
            var labelQn = qd.Long("qn");
            var desc = qd.Str("desc");
            var detail = qd.Prop("media_base_desc").Prop("detail_desc");
            var detailDesc = detail.Str("desc");
            var label = desc;
            if (detailDesc.Length > 0)
            {
                label = detailDesc;
                var tags = detail.StrList("tag");
                if (tags.Count > 0) label += "（" + string.Join(" ", tags) + "）";
            }
            if (labelQn > 0 && label.Length > 0)
            {
                // The list can carry HDR variants of the same qn; keep the richer plain SDR
                // entry (the one with media_base_desc) when both are present.
                if (!qnLabels.TryGetValue(labelQn, out var existing) || detailDesc.Length > 0 || existing.Length == 0)
                    qnLabels[labelQn] = label;
            }
        }

        // Every playable codec is a candidate. HEVC streams carry tiers AVC does not (for
        // example qn 25000 原画真彩 / 4K), so the menu is the union of all accept_qn lists
        // like the official web player instead of just the first codec's list.
        var candidates = new List<(bool IsHls, string Format, string Codec, long Qn, List<long> Accept, List<string> Urls)>();
        foreach (var sEl in playurl.Arr("stream"))
        {
            var stream = (JsonElement?)sEl;
            var protocolName = stream.Str("protocol_name");
            foreach (var fEl in stream.Arr("format"))
            {
                var format = (JsonElement?)fEl;
                var formatName = format.Str("format_name");
                foreach (var cEl in format.Arr("codec"))
                {
                    var codec = (JsonElement?)cEl;
                    var urlInfo = codec.Arr("url_info");
                    if (urlInfo.Count == 0) continue;

                    var accept = new List<long>();
                    foreach (var aEl in codec.Arr("accept_qn"))
                    {
                        var acceptedQn = aEl.Long();
                        if (acceptedQn > 0) accept.Add(acceptedQn);
                    }
                    var currentQn = codec.Long("current_qn");
                    if (currentQn <= 0) currentQn = qn;

                    var urls = new List<string>();
                    foreach (var uiEl in urlInfo)
                    {
                        var ui = (JsonElement?)uiEl;
                        var candidateUrl = ui.Str("host") + codec.Str("base_url") + ui.Str("extra");
                        if (candidateUrl.Length > 0 && !urls.Contains(candidateUrl)) urls.Add(candidateUrl);
                    }
                    if (urls.Count == 0) continue;
                    var url = urls[0];
                    var lower = (protocolName + formatName + url).ToLowerInvariant();
                    var path = url.Split('?')[0];
                    var isHls = lower.Contains("m3u8") || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
                    candidates.Add((isHls, formatName.ToLowerInvariant(), codec.Str("codec_name").ToLowerInvariant(),
                        currentQn, accept, urls));
                }
            }
        }

        // Playback capabilities:
        //  - macOS: WKWebView plays HLS natively (AVC/HEVC, TS/fMP4); flv.js plays AVC FLV.
        //  - Windows: WebView2/Edge can play HLS natively on some runtimes; where it cannot
        //    (or where the native path reports the stream unsupported), the bundled hls.js
        //    plays HLS through MSE, including HEVC fMP4 when the platform decoder is
        //    available (Program.cs enables it). flv.js remains AVC-only, and the HEVC FLV/TS
        //    variants are not used there: MSE hvc1 playback only accepts the fMP4 packaging.
        var nativeHls = OperatingSystem.IsMacOS();
        var hlsJs = OperatingSystem.IsWindows();

        bool Playable((bool IsHls, string Format, string Codec, long Qn, List<long> Accept, List<string> Urls) candidate)
        {
            if (candidate.Codec == "hevc")
            {
                if (!candidate.IsHls) return false;
                return nativeHls || (hlsJs && candidate.Format == "fmp4");
            }
            // AVC: FLV on every platform; HLS only where something can play it (native on
            // macOS, hls.js on Windows).
            return !candidate.IsHls || nativeHls || hlsJs;
        }

        var acceptedUnion = new HashSet<long>();
        foreach (var candidate in candidates)
        {
            // Do not advertise tiers that exist only on streams this platform cannot play.
            // Portrait mobile rooms, for example, top out at 蓝光 (400) for AVC while 原画
            // (10000) is HEVC-only; on Windows HEVC fMP4 has to exist for 4K to be listed.
            if (!Playable(candidate)) continue;
            foreach (var q in candidate.Accept) acceptedUnion.Add(q);
        }

        // Pick a stream that really serves the requested tier. AVC FLV is the preferred
        // path (lightweight flv.js); tiers only HEVC offers (4K/2K) use HEVC HLS: native
        // HLS where the WebView supports it (macOS WKWebView / Edge WebView2), hls.js over
        // MSE as the Windows fallback, preferring fMP4 over TS for HEVC.
        // AVC HLS is the last resort when a room has no FLV candidate at all.
        int PickIndex()
        {
            int Find(Func<(bool IsHls, string Format, string Codec, long Qn, List<long> Accept, List<string> Urls), bool> pred)
            {
                for (var i = 0; i < candidates.Count; i++)
                    if (pred(candidates[i])) return i;
                return -1;
            }
            if (hlsJs)
            {
                // current_qn is the tier each codec could actually serve for this request,
                // so when 原画 is HEVC-only the AVC FLV candidate comes back as 蓝光/400.
                // Only an AVC FLV that really serves the requested tier beats HEVC HLS:
                // otherwise a 4K request would silently land on the 1080p FLV stream.
                var flv = Find(c => c.Qn == qn && !c.IsHls && c.Codec != "hevc");
                if (flv >= 0) return flv;
                // No AVC FLV at the requested tier (4K 原画·高帧率 is HEVC-only): take the
                // HEVC fMP4 HLS candidate, which hls.js/WebView2 decodes through MSE.
                // HEVC TS is deliberately excluded: MSE hvc1 playback only supports fMP4.
                var hevc = Find(c => c.Qn == qn && c.IsHls && c.Format == "fmp4" && c.Codec == "hevc");
                if (hevc >= 0) return hevc;
                // Rooms without any FLV stream: hls.js also handles AVC HLS.
                var hls = Find(c => c.Qn == qn && c.IsHls && c.Codec != "hevc");
                if (hls >= 0) return hls;
                // The requested tier is not served by any playable candidate right now:
                // fall back to the long-standing AVC FLV path, then to HEVC fMP4 HLS.
                flv = Find(c => !c.IsHls && c.Codec != "hevc");
                if (flv >= 0) return flv;
                hevc = Find(c => c.IsHls && c.Format == "fmp4" && c.Codec == "hevc");
                if (hevc >= 0) return hevc;
                return Find(c => c.IsHls && c.Codec != "hevc");
            }
            var idx = Find(c => c.Qn == qn && !c.IsHls && c.Codec != "hevc");
            if (idx < 0) idx = Find(c => c.Qn == qn && c.IsHls && c.Format == "fmp4");
            if (idx < 0) idx = Find(c => c.Qn == qn && c.IsHls);
            if (idx < 0) idx = Find(c => c.Qn == qn && !c.IsHls);
            if (idx < 0) idx = Find(c => !c.IsHls);
            if (idx < 0)
            {
                long bestQn = -1;
                for (var i = 0; i < candidates.Count; i++)
                    if (candidates[i].Qn > bestQn) { bestQn = candidates[i].Qn; idx = i; }
            }
            return idx;
        }

        var pickIdx = PickIndex();
        if (pickIdx >= 0)
        {
            var chosen = candidates[pickIdx];
            room.LiveUrl = chosen.Urls[0];
            room.Format = chosen.IsHls ? "hls" : "flv";
            room.LiveUrls = chosen.Urls;
            room.Qn = chosen.Qn > 0 ? chosen.Qn : qn;
        }
        else
        {
            room.Qn = qn;
        }

        // Offer the tiers the streams accept, ordered like the official live quality menu
        // (highest first) and labelled with g_qn_desc.
        var qualities = new List<Quality>();
        foreach (var candidate in qnLabels.Keys.OrderByDescending(k => k))
        {
            if (acceptedUnion.Count > 0 && !acceptedUnion.Contains(candidate)) continue;
            qualities.Add(new Quality { Qn = candidate, Desc = qnLabels[candidate] });
        }
        if (qualities.Count == 0 && acceptedUnion.Count > 0)
        {
            foreach (var candidate in acceptedUnion.OrderByDescending(k => k))
                qualities.Add(new Quality { Qn = candidate, Desc = LiveQualityLabel(candidate) });
        }
        if (!qualities.Any(q => q.Qn == room.Qn))
        {
            qualities.Insert(0, new Quality
            {
                Qn = room.Qn,
                Desc = qnLabels.TryGetValue(room.Qn, out var currentLabel)
                    ? currentLabel
                    : LiveQualityLabel(room.Qn),
            });
        }
        room.Qualities = qualities;
        return room;
    }

    private static string LiveQualityLabel(long qn) => qn switch
    {
        30000 => "杜比",
        20000 => "4K",
        15000 => "2K",
        10000 => "原画",
        400 => "蓝光",
        250 => "超清",
        150 => "高清",
        80 => "流畅",
        _ => qn.ToString(),
    };

    private const string LiveWebListUrl = "https://api.live.bilibili.com/xlive/web-ucenter/v1/xfetter/GetWebList";

    public async Task<List<LiveFollow>> LiveFollowsAsync(CancellationToken ct = default)
    {
        try
        {
            var official = await LiveFollowsViaWebListAsync(ct).ConfigureAwait(false);
            if (official != null) return official;
        }
        catch (BiliException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[bili] live web list failed, falling back to followings: {ex.Message}");
        }

        return await LiveFollowsViaFollowingsAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Official PC followed-live list. hit_ab=false carries real viewer counts, but depending
    /// on the current A/B it can cap rooms at 10 while data.count still reports the complete
    /// live count. In that case hit_ab=true supplies the full room set (with zeroed stats), and
    /// the first response remains the authoritative richer copy.
    /// </summary>
    private async Task<List<LiveFollow>?> LiveFollowsViaWebListAsync(CancellationToken ct)
    {
        var data = await GetAsync(LiveWebListUrl,
            new Dictionary<string, string> { ["hit_ab"] = "false" }, RefererLive, ct).ConfigureAwait(false);
        var rooms = ReadWebListRooms(data);
        if (rooms == null) return null;

        var expected = data.Long("count");
        if (expected <= 0 || rooms.Count >= expected)
            return rooms.OrderByDescending(x => x.Online).ToList();

        var fullData = await GetAsync(LiveWebListUrl,
            new Dictionary<string, string> { ["hit_ab"] = "true" }, RefererLive, ct).ConfigureAwait(false);
        var fullRooms = ReadWebListRooms(fullData);
        if (fullRooms == null) return null;

        var merged = new List<LiveFollow>(rooms);
        var seenRooms = new HashSet<long>(rooms.Select(x => x.RoomId));
        var missingOnline = new List<LiveFollow>();
        foreach (var room in fullRooms)
        {
            if (!seenRooms.Add(room.RoomId)) continue;
            merged.Add(room);
            if (room.Online <= 0) missingOnline.Add(room);
        }

        if (missingOnline.Count > 0)
            await FillLiveFollowDetailsAsync(missingOnline, ct).ConfigureAwait(false);

        // If both official variants still disagree with the reported live count, use the
        // paginated fallback instead of silently returning a truncated list.
        if (merged.Count < expected) return null;
        return merged.OrderByDescending(x => x.Online).ToList();
    }

    private static List<LiveFollow>? ReadWebListRooms(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        var roomsValue = data.Prop("rooms");
        var listValue = data.Prop("list");
        if (roomsValue is not { ValueKind: JsonValueKind.Array } &&
            listValue is not { ValueKind: JsonValueKind.Array }) return null;

        var rooms = new List<LiveFollow>();
        var seen = new HashSet<long>();
        void ReadArray(JsonElement? value)
        {
            foreach (var item in value.Items())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var room = ParseWebListRoom(item);
                if (room != null && seen.Add(room.RoomId)) rooms.Add(room);
            }
        }
        ReadArray(roomsValue);
        ReadArray(listValue);
        return rooms;
    }

    private static LiveFollow? ParseWebListRoom(JsonElement v)
    {
        // The endpoint describes itself as the live-room list, but never show a status-2
        // carousel room as an actual broadcast.
        if (v.Long("live_status") != 1) return null;
        var roomId = v.Long("room_id");
        if (roomId <= 0) roomId = v.Long("roomid");
        var uid = v.Long("uid");
        if (roomId <= 0 || uid <= 0) return null;

        return new LiveFollow
        {
            Uid = uid,
            Uname = FirstNonEmpty(v.Str("uname"), v.Str("nickname")),
            Face = J.AbsUrl(v.Str("face")),
            RoomId = roomId,
            Title = FirstNonEmpty(v.Str("title"), v.Str("roomname")),
            Area = v.Str("area_v2_name"),
            Parent = v.Str("area_v2_parent_name"),
            Online = v.Long("online"),
        };
    }

    private static string FirstNonEmpty(string preferred, string fallback)
        => preferred.Length > 0 ? preferred : fallback;

    /// <summary>
    /// hit_ab=true omits viewer counts. Re-read those rooms from the status endpoint; a failed
    /// enrichment keeps the complete room list rather than dropping followed creators.
    /// </summary>
    private async Task FillLiveFollowDetailsAsync(List<LiveFollow> rooms, CancellationToken ct)
    {
        for (var start = 0; start < rooms.Count; start += 50)
        {
            var batch = rooms.GetRange(start, Math.Min(50, rooms.Count - start));
            Dictionary<long, JsonElement> status;
            try
            {
                status = await GetLiveStatusAsync(batch.Select(x => x.Uid).ToList(), ct).ConfigureAwait(false);
            }
            catch (BiliException ex)
            {
                System.Diagnostics.Debug.WriteLine($"[bili] live room detail fill failed: {ex.Message}");
                continue;
            }

            foreach (var room in batch)
            {
                if (!status.TryGetValue(room.Uid, out var v)) continue;
                if (room.Online <= 0) room.Online = v.Long("online");
                if (room.Uname.Length == 0) room.Uname = v.Str("uname");
                if (room.Face.Length == 0) room.Face = J.AbsUrl(v.Str("face"));
                if (room.Title.Length == 0) room.Title = v.Str("title");
                if (room.Area.Length == 0) room.Area = v.Str("area_v2_name");
                if (room.Parent.Length == 0) room.Parent = v.Str("area_v2_parent_name");
            }
        }
    }

    private async Task<Dictionary<long, JsonElement>> GetLiveStatusAsync(IReadOnlyList<long> uids, CancellationToken ct)
    {
        var query = new List<string>(uids.Count);
        foreach (var uid in uids) query.Add("uids[]=" + uid);
        var url = "https://api.live.bilibili.com/room/v1/Room/get_status_info_by_uids?" +
                  string.Join("&", query);
        var data = await GetAsync(url, null, RefererLive, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object)
            throw new BiliException(0, "直播状态返回数据格式异常");

        var byUid = new Dictionary<long, JsonElement>();
        foreach (var prop in data.EnumerateObject())
        {
            var v = prop.Value;
            if (v.ValueKind != JsonValueKind.Object) continue;
            var uid = v.Long("uid");
            if (uid <= 0) uid = J.ParseLong(prop.Name.StartsWith("uid_", StringComparison.Ordinal) ? prop.Name[4..] : prop.Name);
            if (uid > 0) byUid[uid] = v;
        }
        return byUid;
    }

    /// <summary>
    /// Complete fallback: walk every following page and every live-status batch. Failures are
    /// propagated rather than returning the pages fetched so far.
    /// </summary>
    private async Task<List<LiveFollow>> LiveFollowsViaFollowingsAsync(CancellationToken ct)
    {
        var mids = new List<long>();
        var seenMids = new HashSet<long>();
        for (var page = 1; ; page++)
        {
            var res = await FollowingsAsync(page, ct).ConfigureAwait(false);
            foreach (var f in res.Items)
                if (f.Mid > 0 && seenMids.Add(f.Mid)) mids.Add(f.Mid);
            if (!res.HasMore) break;
            if (res.Items.Count == 0)
                throw new BiliException(0, "关注列表分页提前结束");
        }

        var result = new List<LiveFollow>();
        var seenRooms = new HashSet<long>();
        for (var start = 0; start < mids.Count; start += 50)
        {
            var batch = mids.GetRange(start, Math.Min(50, mids.Count - start));
            var status = await GetLiveStatusAsync(batch, ct).ConfigureAwait(false);
            foreach (var v in status.Values)
            {
                if (v.Long("live_status") != 1) continue;
                var roomId = v.Long("room_id");
                if (roomId <= 0 || !seenRooms.Add(roomId)) continue;
                result.Add(new LiveFollow
                {
                    Uid = v.Long("uid"),
                    Uname = v.Str("uname"),
                    Face = J.AbsUrl(v.Str("face")),
                    RoomId = roomId,
                    Title = v.Str("title"),
                    Area = v.Str("area_v2_name"),
                    Parent = v.Str("area_v2_parent_name"),
                    Online = v.Long("online"),
                });
            }
        }

        return result.OrderByDescending(x => x.Online).ToList();
    }

    public async Task<List<LiveAreaGroup>> LiveAreasAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.live.bilibili.com/xlive/web-interface/v1/index/getWebAreaList",
            new Dictionary<string, string> { ["source_id"] = "2" }, RefererLive, ct).ConfigureAwait(false);

        var list = new List<LiveAreaGroup>();
        foreach (var gEl in data.Arr("data"))
        {
            var g = (JsonElement?)gEl;
            var group = new LiveAreaGroup { Id = g.Long("id"), Name = g.Str("name") };
            foreach (var aEl in g.Arr("list"))
            {
                var a = (JsonElement?)aEl;
                group.List.Add(new LiveArea { Id = a.Long("id"), Name = a.Str("name") });
            }
            list.Add(group);
        }
        return list;
    }

    public async Task<FeedPage> LiveAreaRoomsAsync(long parentId, long areaId, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var data = await GetAsync("https://api.live.bilibili.com/room/v1/Area/getRoomList",
            new Dictionary<string, string>
            {
                ["platform"] = "web",
                ["parent_area_id"] = parentId.ToString(),
                ["area_id"] = areaId.ToString(),
                ["sort_type"] = "online",
                ["page"] = page.ToString(),
                ["page_size"] = "30",
            }, RefererLive, ct).ConfigureAwait(false);

        var result = new FeedPage { Cursor = (page + 1).ToString() };
        var items = data.Items();
        foreach (var it in items)
        {
            var e = (JsonElement?)it;
            RememberLiveWatched(e);
            var cover = e.Str("cover");
            if (cover.Length == 0) cover = e.Str("user_cover");
            result.Items.Add(new VideoCard
            {
                Kind = "live",
                RoomId = e.Long("roomid"),
                Title = e.Str("title"),
                Cover = J.AbsUrl(cover),
                Owner = new Owner
                {
                    Mid = e.Long("uid"),
                    Name = e.Str("uname"),
                    Face = J.AbsUrl(e.Str("face")),
                },
                Stat = new Stat { View = e.Long("online") },
                Rname = e.Str("area_v2_name"),
            });
        }
        result.HasMore = items.Count >= 30;
        return result;
    }

    public async Task SendDanmakuAsync(long roomId, string text, int mode, int fontSize, int color,
        CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "请先登录");
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new BiliException(-400, "弹幕不能为空");
        if (text.Length > 20) throw new BiliException(-400, "弹幕不能超过20个字符");
        ValidateDanmakuStyle(mode, fontSize, color);

        var form = new Dictionary<string, string>
        {
            ["bubble"] = "0",
            ["msg"] = text,
            ["color"] = color.ToString(),
            ["mode"] = mode.ToString(),
            ["fontsize"] = fontSize.ToString(),
            ["rnd"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["roomid"] = roomId.ToString(),
            ["csrf"] = csrf,
            ["csrf_token"] = csrf,
        };
        await PostFormAsync("https://api.live.bilibili.com/msg/send", form, RefererLive, ct).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Super chat (醒目留言) — mirrors the official H5 super-chat page's order flow.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Reads the room's super-chat price tiers. The endpoint needs a logged-in cookie
    /// (anonymous calls fail with code 3), so callers should show a login hint first.
    /// </summary>
    public async Task<SuperChatConfig> SuperChatConfigAsync(long roomId, long anchorUid, long parentAreaId,
        long areaId, CancellationToken ct = default)
    {
        if (roomId <= 0 || anchorUid <= 0) throw new BiliException(-1, "直播间信息不完整，请稍后重试");
        var data = await GetAsync("https://api.live.bilibili.com/av/v1/SuperChat/config",
            new Dictionary<string, string>
            {
                ["room_id"] = roomId.ToString(),
                ["ruid"] = anchorUid.ToString(),
                ["parent_area_id"] = parentAreaId.ToString(),
                ["area_id"] = areaId.ToString(),
            }, RefererLive, ct).ConfigureAwait(false);

        var cfg = new SuperChatConfig
        {
            Title = data.Str("title"),
            Placeholder = data.Str("placeholder"),
            ButtonText = data.Str("button_text"),
            GiftName = data.Str("gift_name"),
            Rate = data.Long("rate"),
        };
        var goods = data.Long("goods_id");
        if (goods > 0) cfg.GoodsId = goods;
        if (string.IsNullOrWhiteSpace(cfg.Title)) cfg.Title = "发送醒目留言";
        if (string.IsNullOrWhiteSpace(cfg.Placeholder)) cfg.Placeholder = "通过醒目留言传递自己的心意吧！";
        if (string.IsNullOrWhiteSpace(cfg.ButtonText)) cfg.ButtonText = "购买并发送";
        if (cfg.Rate <= 0) cfg.Rate = 1000;
        var ban = data.Prop("user_ban_info");
        cfg.Limited = ban.Bool("limited");
        cfg.LimitedTip = ban.Str("limited_tip");

        foreach (var t in data.Arr("price_configs"))
        {
            var tier = new SuperChatTier
            {
                Id = t.Long("id"),
                Level = t.Int("level"),
                Price = t.Long("price"),
                Second = t.Int("second"),
                Limit = t.Int("limit"),
                HeadColor = t.Str("background_color"),
                BodyColor = t.Str("background_bottom_color"),
                PriceColor = t.Str("background_price_color"),
            };
            if (tier.Id <= 0 || tier.Price <= 0) continue;
            if (tier.Limit <= 0) tier.Limit = 40;
            cfg.Tiers.Add(tier);
        }
        cfg.Tiers = cfg.Tiers.OrderBy(t => t.Price).ToList();
        return cfg;
    }

    /// <summary>
    /// Places a super-chat order, paying from the account's 电池 balance. The upstream
    /// flow returns status 5 for a paid order, 4 for a paid order awaiting review, and
    /// 2 for an order whose state must be confirmed through getMessage. A non-zero
    /// envelope code (1300012 = not enough balance) is surfaced as a <see cref="BiliException"/>.
    /// </summary>
    public async Task<SuperChatOrderResult> SendSuperChatAsync(long roomId, long anchorUid, long parentAreaId,
        long areaId, SuperChatConfig config, SuperChatTier tier, string message, CancellationToken ct = default)
    {
        if (roomId <= 0 || anchorUid <= 0) throw new BiliException(-1, "直播间信息不完整，请稍后重试");
        message = (message ?? "").Trim();
        if (message.Length == 0) throw new BiliException(-1, "请输入留言内容");
        if (tier.Price <= 0 || tier.Id <= 0) throw new BiliException(-1, "醒目留言档位无效");
        if (message.Length > tier.Limit) throw new BiliException(-1, $"留言不能超过 {tier.Limit} 个字符");

        var biz = new JsonObject
        {
            ["msg"] = message,
            ["level"] = tier.Level,
            ["trans_key"] = "",
            ["biz_id"] = tier.Id,
            ["sc_image_id"] = 0,
        };
        var liveStats = new JsonObject { ["pc_client"] = 1 };
        var stats = new JsonObject { ["platform"] = "pc", ["pc_client"] = 1 };
        var rate = config.Rate > 0 ? config.Rate : 1000;

        var form = new Dictionary<string, string>
        {
            ["parent_area_id"] = parentAreaId.ToString(),
            ["area_id"] = areaId.ToString(),
            ["context_id"] = roomId.ToString(),
            ["context_type"] = "1",
            ["ruid"] = anchorUid.ToString(),
            ["goods_id"] = (config.GoodsId > 0 ? config.GoodsId : 12).ToString(),
            ["goods_num"] = "1",
            ["mobile_app"] = "pc",
            ["pay_gold"] = (tier.Price * rate).ToString(),
            ["biz_extra"] = biz.ToJsonString(),
            ["platform"] = "pc",
            ["live_statistics"] = liveStats.ToJsonString(),
            ["statistics"] = stats.ToJsonString(),
        };

        JsonElement data;
        try
        {
            data = await PostFormAsync("https://api.live.bilibili.com/xlive/revenue/v1/order/createOrder",
                form, RefererLive, ct).ConfigureAwait(false);
        }
        catch (BiliException ex) when (ex.Code == 1300012)
        {
            throw new BiliException(1300012, "账户余额不足，请先到 B 站充值电池后再发送", ex);
        }

        var status = data.Int("status");
        var orderId = data.Long("order_id");
        if (status == 5) return new SuperChatOrderResult { Ok = true, Status = status, OrderId = orderId };
        if (status == 4)
            return new SuperChatOrderResult
            {
                Ok = true, Status = status, OrderId = orderId, Message = "醒目留言已提交，审核通过后展示",
            };
        if (status == 12) throw new BiliException(-1, "支付失败，请稍后重试");
        if (status == 2)
        {
            if (orderId <= 0) throw new BiliException(-1, "请重新进入直播间查看是否发送成功");
            try
            {
                await GetAsync("https://api.live.bilibili.com/av/v1/SuperChat/getMessage",
                    new Dictionary<string, string> { ["order_id"] = orderId.ToString() }, RefererLive, ct)
                    .ConfigureAwait(false);
                return new SuperChatOrderResult { Ok = true, Status = status, OrderId = orderId };
            }
            catch (BiliException)
            {
                throw new BiliException(-1, "订单已创建，请重新进入直播间确认是否发送成功");
            }
        }
        throw new BiliException(-1, "支付失败，请稍后重试");
    }

    // -----------------------------------------------------------------------
    // Anchor lottery (天选时刻 / 天选福袋)
    // -----------------------------------------------------------------------

    /// <summary>Reads one ANCHOR_LOT payload (WS data or Anchor/Check data).</summary>
    private static LiveLottery ParseLiveLottery(JsonElement? d)
    {
        var lot = new LiveLottery
        {
            Id = d.Long("id"),
            RoomId = d.Long("room_id"),
            AwardName = d.Str("award_name"),
            AwardNum = d.Int("award_num"),
            AwardImage = J.AbsUrl(d.Str("award_image")),
            AssetIcon = J.AbsUrl(d.Str("asset_icon")),
            RequireText = d.Str("require_text"),
            RequireType = d.Int("require_type"),
            RequireValue = d.Long("require_value"),
            Danmu = d.Str("danmu"),
            JoinType = d.Int("join_type"),
            DanmuType = d.Int("danmu_type"),
            JoinTypeText = d.Str("join_type_text"),
            GiftName = d.Str("gift_name"),
            GiftNum = d.Int("gift_num"),
            GiftId = d.Long("gift_id"),
            GiftPrice = d.Long("gift_price"),
            Joined = d.Int("status") == 2,
        };
        // Anchor/Check lists every accepted danmu in danmu_new; WS START only carries danmu.
        foreach (var it in d.Arr("danmu_new"))
        {
            var item = (JsonElement?)it;
            var text = item.Str("danmu");
            if (text.Length > 0) lot.DanmuTexts.Add(text);
            if (lot.DanmuView.Length == 0)
            {
                var view = item.Str("danmu_view");
                if (view.Length > 0)
                {
                    lot.DanmuView = view.StartsWith("http", StringComparison.OrdinalIgnoreCase) || view.StartsWith("//")
                        ? J.AbsUrl(view)
                        : view;
                }
            }
        }
        if (lot.DanmuTexts.Count == 0 && lot.Danmu.Length > 0) lot.DanmuTexts.Add(lot.Danmu);

        // WS START carries current_time (unix seconds) + time (remaining seconds).
        // Anchor/Check may only carry time and/or end_time, so accept both shapes.
        var now = DateTimeOffset.UtcNow;
        var timeProp = d.Prop("time");
        var endProp = d.Prop("end_time");
        var time = timeProp.Long();
        var endTime = endProp.Long();
        var currentTime = d.Long("current_time");
        if (time > 0)
        {
            lot.EndsAt = currentTime > 0
                ? DateTimeOffset.FromUnixTimeSeconds(currentTime + time)
                : now.AddSeconds(time);
        }
        else if (endTime > 0)
        {
            var unix = endTime > 1_000_000_000 ? endTime : now.ToUnixTimeSeconds() + endTime;
            lot.EndsAt = DateTimeOffset.FromUnixTimeSeconds(unix);
        }
        // Anchor/Check keeps status=1 after the draw and reports time=0 (with award_users
        // filled in), so status==2 alone is not enough to detect an expired lottery.
        // For a signed-in request `status` is per user (2 = the account already joined),
        // while `lot_status` is the event state (2 = drawn/ended). A present, non-positive
        // remaining time with no end_time also means it is over; a payload that carries
        // neither field still falls back to "进行中".
        var expired = timeProp is not null && time <= 0 && endProp is null;
        lot.Ended = d.Int("lot_status") == 2 || expired ||
            (lot.EndsAt != default && lot.EndsAt <= now);
        return lot;
    }

    /// <summary>
    /// Returns the lottery already running in a room (it may have started before the
    /// danmaku socket connected), or null when there is none / it already ended
    /// (status==2, a zero remaining time, or a deadline in the past).
    /// </summary>
    public async Task<LiveLottery?> LiveLotteryCheckAsync(long roomId, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.live.bilibili.com/xlive/lottery-interface/v1/Anchor/Check",
            new Dictionary<string, string> { ["roomid"] = roomId.ToString() }, RefererLive, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object) return null;
        var lot = ParseLiveLottery(data);
        if (lot.Id <= 0 || lot.Ended) return null;
        return lot;
    }

    public async Task LiveLotteryJoinAsync(long id, long giftId, int giftNum, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "请先登录");
        var form = new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["gift_id"] = giftId.ToString(),
            ["gift_num"] = giftNum.ToString(),
            ["csrf"] = csrf,
            ["csrf_token"] = csrf,
            ["visit_id"] = Guid.NewGuid().ToString("N")[..10],
            ["platform"] = "pc",
        };
        await PostFormAsync("https://api.live.bilibili.com/xlive/lottery-interface/v1/Anchor/Join",
            form, RefererLive, ct).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Live chat websocket
    // -----------------------------------------------------------------------

    internal sealed class DanmuInfo
    {
        public string WssUrl = "";
        public string Token = "";
    }

    internal async Task<DanmuInfo> LiveDanmuInfoAsync(long roomId, CancellationToken ct)
    {
        var data = await GetWbiAsync("https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo",
            new Dictionary<string, string> { ["id"] = roomId.ToString(), ["type"] = "0" }, RefererLive, ct)
            .ConfigureAwait(false);

        var host = "broadcastlv.chat.bilibili.com";
        var hosts = data.Arr("host_list");
        if (hosts.Count > 0)
        {
            var h = ((JsonElement?)hosts[0]).Str("host");
            if (h.Length > 0) host = h;
        }
        var env = Environment.GetEnvironmentVariable("BILIGO_LIVE_HOST");
        if (!string.IsNullOrEmpty(env)) host = env;

        return new DanmuInfo { WssUrl = "wss://" + host + "/sub", Token = data.Str("token") };
    }

    internal static byte[] PackPacket(int op, byte[]? body)
    {
        body ??= Array.Empty<byte>();
        var buf = new byte[16 + body.Length];
        var len = (uint)(16 + body.Length);
        buf[0] = (byte)(len >> 24);
        buf[1] = (byte)(len >> 16);
        buf[2] = (byte)(len >> 8);
        buf[3] = (byte)len;
        buf[4] = 0;
        buf[5] = 16;
        buf[6] = 0;
        buf[7] = 1;
        buf[8] = (byte)(op >> 24);
        buf[9] = (byte)(op >> 16);
        buf[10] = (byte)(op >> 8);
        buf[11] = (byte)op;
        buf[12] = 0;
        buf[13] = 0;
        buf[14] = 0;
        buf[15] = 1;
        body.CopyTo(buf, 16);
        return buf;
    }

    internal static List<(int Op, byte[] Body)> UnpackPackets(byte[] data)
    {
        var list = new List<(int, byte[])>();
        var pos = 0;
        while (data.Length - pos >= 16)
        {
            var plen = (int)((uint)data[pos] << 24 | (uint)data[pos + 1] << 16 |
                             (uint)data[pos + 2] << 8 | data[pos + 3]);
            if (plen < 16 || plen > data.Length - pos) break;
            var ver = data[pos + 6] << 8 | data[pos + 7];
            var op = data[pos + 8] << 24 | data[pos + 9] << 16 | data[pos + 10] << 8 | data[pos + 11];
            var body = new byte[plen - 16];
            Array.Copy(data, pos + 16, body, 0, body.Length);

            switch (ver)
            {
                case 2:
                {
                    var inner = Inflate(body, zlib: true);
                    if (inner is not null) list.AddRange(UnpackPackets(inner));
                    break;
                }
                case 3:
                {
                    var inner = Inflate(body, zlib: false);
                    if (inner is not null) list.AddRange(UnpackPackets(inner));
                    break;
                }
                default:
                    list.Add((op, body));
                    break;
            }
            pos += plen;
        }
        return list;
    }

    private static byte[]? Inflate(byte[] body, bool zlib)
    {
        try
        {
            using var input = new MemoryStream(body);
            using var output = new MemoryStream();
            using (Stream decomp = zlib
                       ? new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress)
                       : new System.IO.Compression.BrotliStream(input,
                           System.IO.Compression.CompressionMode.Decompress))
            {
                decomp.CopyTo(output);
            }
            return output.ToArray();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[bili] live packet inflate failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Connects to a room's danmaku server and streams messages until
    /// <paramref name="ct"/> is cancelled or the socket dies.
    /// </summary>
    public async Task LiveChatAsync(long roomId, Action<LiveMsg> onMsg, CancellationToken ct = default)
    {
        var info = await LiveDanmuInfoAsync(roomId, ct).ConfigureAwait(false);

        using var ws = new ClientWebSocket();
        ws.Options.Proxy = NetworkProxy.Shared;
        ws.Options.SetRequestHeader("User-Agent", UserAgent);
        ws.Options.SetRequestHeader("Referer", RefererLive);
        ws.Options.SetRequestHeader("Origin", "https://live.bilibili.com");

        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(15));
            await ws.ConnectAsync(new Uri(info.WssUrl), connectCts.Token).ConfigureAwait(false);
        }

        long.TryParse(CookieValue("DedeUserID"), out var uid);
        var auth = new JsonObject
        {
            ["uid"] = uid,
            ["roomid"] = roomId,
            ["protover"] = 2,
            ["platform"] = "web",
            ["type"] = 2,
            ["key"] = info.Token,
            ["buvid"] = CookieValue("buvid3"),
        };

        await ws.SendAsync(PackPacket(7, Encoding.UTF8.GetBytes(auth.ToJsonString())),
            WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);

        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = Task.Run(async () =>
        {
            try
            {
                while (!heartbeatCts.IsCancellationRequested)
                {
                    await Task.Delay(20_000, heartbeatCts.Token).ConfigureAwait(false);
                    await ws.SendAsync(PackPacket(2, null), WebSocketMessageType.Binary, true,
                        heartbeatCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException
                                           or ObjectDisposedException)
            {
                // socket closed or shutting down
            }
        }, CancellationToken.None);

        var buffer = new byte[1 << 16];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(60));

                using var frame = new MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    try
                    {
                        res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new BiliException(-1, "直播弹幕连接超时");
                    }
                    if (res.MessageType == WebSocketMessageType.Close) return;
                    frame.Write(buffer, 0, res.Count);
                } while (!res.EndOfMessage);

                var data = frame.ToArray();
                if (data.Length == 0) continue;
                foreach (var (op, body) in UnpackPackets(data))
                {
                    if (op != 5 || body.Length == 0) continue;
                    HandleLivePacket(body, onMsg);
                }
            }
        }
        finally
        {
            await heartbeatCts.CancelAsync().ConfigureAwait(false);
            try { await heartbeat.ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    private static void HandleLivePacket(byte[] body, Action<LiveMsg> onMsg)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        // Live sends suffixed variants such as DANMU_MSG:4:0:2:2:2:0.
        var cmd = root.Str("cmd").Split(':')[0];
        switch (cmd)
        {
            case "DANMU_MSG":
            {
                var info = root.Arr("info");
                if (info.Count < 3) return;

                var text = ((JsonElement?)info[1]).Text();
                var user = ((JsonElement?)info[2]).Items();
                var msg = new LiveMsg { Kind = "chat", Text = text };
                if (user.Count > 1)
                {
                    msg.Uid = ((JsonElement?)user[0]).Long();
                    msg.Uname = ((JsonElement?)user[1]).Text();
                }

                var meta = ((JsonElement?)info[0]).Items();
                // info[0] starts with [?, mode, font size, color, timestamp, ...]. Keep the
                // sender's presentation so the player overlay matches how the danmaku is meant to look.
                if (meta.Count > 3)
                {
                    msg.Mode = ((JsonElement?)meta[1]).Int();
                    msg.FontSize = ((JsonElement?)meta[2]).Int();
                    msg.Color = (uint)Math.Clamp(((JsonElement?)meta[3]).Long(), 0, 0xFFFFFF);
                }
                if (meta.Count > 9)
                {
                    msg.Level = ((JsonElement?)meta[3]).Int();
                    msg.IsAdmin = ((JsonElement?)meta[2]).Int() == 1;
                }

                if (user.Count > 2)
                {
                    var medal = ((JsonElement?)user[2]).Items();
                    if (medal.Count > 1) msg.Medal = ((JsonElement?)medal[1]).Text();
                }
                // info[0][13] is a picture sticker; info[0][15].extra.emots maps
                // bracketed tokens to inline emote images.
                if (meta.Count > 13) msg.Sticker = ParseLiveEmoteImage(meta[13]);
                if (meta.Count > 15)
                {
                    var metaObj = meta[15];
                    var extra = metaObj.Prop("extra");
                    if (extra is { ValueKind: JsonValueKind.String })
                    {
                        var rawExtra = extra.Value.GetString() ?? "";
                        if (rawExtra.Length is > 0 and < 65536)
                        {
                            try
                            {
                                using var extraDoc = JsonDocument.Parse(rawExtra);
                                ReadLiveEmotes(extraDoc.RootElement, text, msg);
                            }
                            catch (JsonException) { /* optional rich metadata */ }
                        }
                    }
                    else if (extra is { ValueKind: JsonValueKind.Object } extraObj)
                    {
                        ReadLiveEmotes(extraObj, text, msg);
                    }
                }
                onMsg(msg);
                break;
            }

            case "SUPER_CHAT_MESSAGE":
            {
                var d = root.Prop("data");
                if (d is null) return;
                var userInfo = d.Value.Prop("user_info");
                onMsg(new LiveMsg
                {
                    Kind = "superchat",
                    Uname = userInfo.Str("uname"),
                    Face = J.AbsUrl(userInfo.Str("face")),
                    Uid = d.Value.Long("uid"),
                    Text = d.Value.Str("message"),
                    Price = d.Value.Long("price"),
                    Time = SuperChatDuration(d.Value),
                    ScHeadColor = d.Value.Str("background_color"),
                    ScBodyColor = d.Value.Str("background_bottom_color"),
                    ScPriceColor = d.Value.Str("background_price_color"),
                    ScTextColor = d.Value.Str("message_font_color"),
                });
                break;
            }

            // 超管警告：部分房间以 WARNING 的顶层 msg 下发，也有 OPEN_LIVEROOM_WARNING
            // 包在 data.msg 里。两者都作为一条红色醒目留言显示在聊天栏。
            case "WARNING":
            case "OPEN_LIVEROOM_WARNING":
            {
                var text = cmd == "WARNING"
                    ? (root.Str("msg").Length > 0 ? root.Str("msg") : root.Str("message"))
                    : (root.Prop("data")?.Str("msg") ?? "");
                if (string.IsNullOrWhiteSpace(text)) return;
                onMsg(new LiveMsg
                {
                    Kind = "warning",
                    Uname = "超管警告",
                    Text = text.Trim(),
                });
                break;
            }

            // 主播下播 / 准备开播：直播间的流已经结束，房间进入未开播状态。
            case "PREPARING":
                onMsg(new LiveMsg { Kind = "preparing" });
                break;

            // 主播开播（轮播结束 / 重新开播）：可以让未开播页面重新拉流。
            case "LIVE":
                onMsg(new LiveMsg { Kind = "live-start" });
                break;

            case "WATCHED_CHANGE":
            {
                var d = root.Prop("data");
                if (d is null) return;
                onMsg(new LiveMsg { Kind = "online", Online = d.Value.Long("num") });
                break;
            }

            case "ANCHOR_LOT_START":
            {
                var d = root.Prop("data");
                if (d is null) return;
                var lot = ParseLiveLottery(d);
                if (lot.Id <= 0) return;
                onMsg(new LiveMsg { Kind = "lottery-start", Lottery = lot });
                break;
            }

            case "ANCHOR_LOT_END":
            {
                var d = root.Prop("data");
                if (d is null) return;
                onMsg(new LiveMsg
                {
                    Kind = "lottery-end",
                    Lottery = new LiveLottery { Id = d.Value.Long("id"), Ended = true },
                });
                break;
            }

            case "ANCHOR_LOT_AWARD":
            {
                var d = root.Prop("data");
                if (d is null) return;
                var lot = ParseLiveLottery(d);
                lot.Awarded = true;
                lot.Ended = true;
                foreach (var it in d.Value.Arr("award_users"))
                {
                    var u = (JsonElement?)it;
                    lot.Winners.Add(new LiveLotteryWinner
                    {
                        Uid = u.Long("uid"),
                        Name = u.Str("uname"),
                        Face = J.AbsUrl(u.Str("face")),
                    });
                }
                onMsg(new LiveMsg { Kind = "lottery-award", Lottery = lot });
                break;
            }

            // SEND_GIFT / COMBO_SEND / GUARD_BUY are intentionally ignored.
        }
    }

    // Bilibili sends the granted on-screen lifetime in data.time (seconds). Prefer
    // that over our own clock so a launch delay or clock skew cannot shorten or
    // stretch the countdown. Older/custom events without it fall back to end_time,
    // then to the published CNY duration tiers. The official ceiling is two hours.
    private static long SuperChatDuration(JsonElement data)
    {
        var seconds = data.Long("time");
        if (seconds <= 0)
        {
            var endTime = data.Long("end_time");
            if (endTime > 0) seconds = endTime - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        if (seconds <= 0)
        {
            var price = data.Long("price");
            seconds = price switch
            {
                >= 2000 => 7200,
                >= 1000 => 3600,
                >= 500 => 1800,
                >= 100 => 300,
                >= 50 => 120,
                >= 30 => 60,
                >= 2 => 5,
                _ => 60,
            };
        }
        return Math.Clamp(seconds, 1, 7200);
    }

    private static void ReadLiveEmotes(JsonElement container, string text, LiveMsg msg)
    {
        if (text.Length == 0) return;
        var emots = container.Prop("emots");
        if (emots is not { ValueKind: JsonValueKind.Object } obj) return;
        var count = 0;
        foreach (var prop in obj.EnumerateObject())
        {
            if (++count > 50) break;
            if (prop.Name.Length == 0 || prop.Name.Length > 100 || !text.Contains(prop.Name, StringComparison.Ordinal)) continue;
            var image = ParseLiveEmoteImage(prop.Value);
            if (image is null) continue;
            image.Text = prop.Name;
            msg.Emotes[prop.Name] = image;
        }
    }

    private static LiveEmote? ParseLiveEmoteImage(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj) return null;
        var url = obj.Str("url").Trim();
        if (url.Length == 0 || url.Length > 2048) return null;
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[7..];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host.Length == 0) return null;
        static int Dimension(JsonElement e, string key)
        {
            var n = e.Int(key);
            return n <= 0 ? 24 : Math.Clamp(n, 1, 4096);
        }
        return new LiveEmote { Url = url, Width = Dimension(obj, "width"), Height = Dimension(obj, "height") };
    }
}
