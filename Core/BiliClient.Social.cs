using System.Text.Json;

namespace BiliAwA.Core;

public partial class BiliClient
{
    internal long SelfMid()
        => long.TryParse(CookieValue("DedeUserID"), out var mid) ? mid : 0;

    // Private-message senders are rendered with their name/avatar, so remember
    // resolved identities on disk. Both upstream card endpoints are rate
    // limited/flaky, and a restart should not turn known contacts into
    // "系统通知" placeholders.
    private static readonly object DmCacheSync = new();
    private string DmCachePath => Path.Combine(DataDir, "dm-cards.json");

    private Dictionary<long, MessageSession> LoadDmCache()
    {
        lock (DmCacheSync)
        {
            try
            {
                if (!File.Exists(DmCachePath)) return new Dictionary<long, MessageSession>();
                return JsonSerializer.Deserialize(File.ReadAllText(DmCachePath), AppJsonContext.Default.DictionaryInt64MessageSession)
                       ?? new Dictionary<long, MessageSession>();
            }
            catch
            {
                return new Dictionary<long, MessageSession>();
            }
        }
    }

    private void SaveDmCache(Dictionary<long, MessageSession> resolved)
    {
        if (resolved.Count == 0) return;
        lock (DmCacheSync)
        {
            try
            {
                var stored = File.Exists(DmCachePath)
                    ? JsonSerializer.Deserialize(File.ReadAllText(DmCachePath), AppJsonContext.Default.DictionaryInt64MessageSession)
                      ?? new Dictionary<long, MessageSession>()
                    : new Dictionary<long, MessageSession>();
                foreach (var kv in resolved)
                {
                    if (kv.Key <= 0 || string.IsNullOrWhiteSpace(kv.Value.Uname)) continue;
                    stored[kv.Key] = new MessageSession { Id = kv.Key, Uname = kv.Value.Uname, Face = kv.Value.Face };
                }
                File.WriteAllText(DmCachePath, JsonSerializer.Serialize(stored, AppJsonContext.Default.DictionaryInt64MessageSession));
            }
            catch
            {
                // The cache is only an optimisation.
            }
        }
    }

    // -----------------------------------------------------------------------
    // Private messages
    // -----------------------------------------------------------------------

    private async Task<List<MessageSession>> LegacyMessageSessionsAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.vc.bilibili.com/session_svr/v1/session_svr/get_sessions",
            SessionQuery(), RefererMain, ct).ConfigureAwait(false);

        var sessions = data.Arr("session_list");
        var missing = new List<long>();
        foreach (var sEl in sessions)
        {
            var s = (JsonElement?)sEl;
            var talker = s.Long("talker_id");
            if (talker <= 0) continue;
            var info = s.Prop("account_info");
            if (info is not null && info.Value.Str("name").Length > 0) continue;
            missing.Add(talker);
        }
        var cards = await UserCardsAsync(missing, ct).ConfigureAwait(false);

        var result = new List<MessageSession>();
        foreach (var sEl in sessions)
        {
            var s = (JsonElement?)sEl;
            var talker = s.Long("talker_id");
            var text = ChatText(s.Prop("last_msg").Str("content"), s.Prop("last_msg").Int("msg_type"));
            var name = s.Str("group_name");
            var avatar = s.Str("group_cover");

            if (s.Prop("account_info") is { } info)
            {
                if (info.Str("name").Length > 0) name = info.Str("name");
                var pic = info.Str("pic_url");
                if (pic.Length > 0) avatar = pic;
                else if (info.Str("face").Length > 0) avatar = info.Str("face");
            }

            if (cards.TryGetValue(talker, out var card))
            {
                name = card.Uname;
                avatar = card.Face;
            }

            // Placeholder sessions the API returns for folded notices.
            if (name.Trim().Length == 0 && text.Trim().Length == 0) continue;

            result.Add(new MessageSession
            {
                Id = talker,
                Uname = name,
                Face = J.AbsUrl(avatar),
                LastMsg = text,
                Timestamp = UnixSeconds(s.Long("session_ts")),
                Unread = s.Int("unread_count"),
            });
        }
        return result;
    }

    private async Task<int> LegacyMessageUnreadAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.vc.bilibili.com/session_svr/v1/session_svr/get_sessions",
            SessionQuery(), RefererMain, ct).ConfigureAwait(false);
        var total = 0;
        foreach (var s in data.Arr("session_list")) total += ((JsonElement?)s).Int("unread_count");
        return total;
    }

    private async Task<ChatMessage> LegacyMessageSendAsync(long talkerId, string text, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length == 0) throw new BiliException(-1, "消息不能为空");

        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "未登录");

        var content = JsonSerializer.Serialize(new Dictionary<string, string> { ["content"] = text },
            AppJsonContext.Default.DictionaryStringString);
        var me = SelfMid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var form = new Dictionary<string, string>
        {
            ["msg[sender_uid]"] = me.ToString(),
            ["msg[receiver_id]"] = talkerId.ToString(),
            ["msg[receiver_type]"] = "1",
            ["msg[msg_type]"] = "1",
            ["msg[msg_status]"] = "0",
            ["msg[timestamp]"] = now.ToString(),
            ["msg[dev_id]"] = DeviceId(),
            ["msg[content]"] = content,
            ["csrf"] = csrf,
            ["csrf_token"] = csrf,
            ["build"] = "0",
            ["mobi_app"] = "web",
        };

        await PostFormAsync("https://api.vc.bilibili.com/web_im/v1/web_im/send_msg", form,
            "https://message.bilibili.com/", ct).ConfigureAwait(false);

        return new ChatMessage
        {
            SenderId = me,
            Mine = true,
            Content = text,
            Timestamp = now,
        };
    }

    private async Task<List<ChatMessage>> LegacyMessageHistoryAsync(long talkerId, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.vc.bilibili.com/svr_sync/v1/svr_sync/fetch_session_msgs",
            new Dictionary<string, string>
            {
                ["talker_id"] = talkerId.ToString(),
                ["session_type"] = "1",
                ["size"] = "30",
                ["sender_device_id"] = "1",
                ["build"] = "0",
                ["mobi_app"] = "web",
            }, RefererMain, ct).ConfigureAwait(false);

        var me = SelfMid();
        var messages = data.Arr("messages");
        var others = new List<long>();
        foreach (var mEl in messages)
        {
            var sender = ((JsonElement?)mEl).Long("sender_uid");
            if (sender != me) others.Add(sender);
        }
        var cards = await UserCardsAsync(others, ct).ConfigureAwait(false);

        var result = new List<ChatMessage>(messages.Count);
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var m = (JsonElement?)messages[i];
            var sender = m.Long("sender_uid");
            var msg = new ChatMessage
            {
                SenderId = sender,
                Mine = sender == me,
                Content = ChatText(m.Str("content"), m.Int("msg_type")),
                Timestamp = UnixSeconds(m.Long("timestamp")),
            };
            if (cards.TryGetValue(sender, out var card))
            {
                msg.Uname = card.Uname;
                msg.Face = card.Face;
            }
            result.Add(msg);
        }
        return result;
    }

    private static Dictionary<string, string> SessionQuery() => new()
    {
        ["session_type"] = "1",
        ["group_fold"] = "1",
        ["unfold_fold"] = "0",
        ["sort_rule"] = "2",
        ["build"] = "0",
        ["mobi_app"] = "web",
    };

    /// <summary>Resolves names and avatars for many mids at once (50 per batch).</summary>
    private async Task<Dictionary<long, MessageSession>> UserCardsAsync(List<long> mids, CancellationToken ct)
    {
        var result = new Dictionary<long, MessageSession>();
        var seen = new HashSet<long>();
        var uniq = new List<long>();
        foreach (var id in mids)
        {
            if (id <= 0 || !seen.Add(id)) continue;
            uniq.Add(id);
        }
        if (uniq.Count == 0) return result;

        var cached = LoadDmCache();
        foreach (var id in uniq)
        {
            if (cached.TryGetValue(id, out var known) && !string.IsNullOrWhiteSpace(known.Uname))
                result[id] = new MessageSession { Id = id, Uname = known.Uname, Face = known.Face };
        }
        // Cached identities are enough for polling; only ask the network for unknown senders.
        uniq = uniq.Where(id => !result.ContainsKey(id)).ToList();
        if (uniq.Count == 0) return result;

        for (var start = 0; start < uniq.Count; start += 50)
        {
            var end = Math.Min(start + 50, uniq.Count);
            var joined = string.Join(",", uniq.GetRange(start, end - start));
            JsonElement data;
            try
            {
                data = await GetAsync("https://api.vc.bilibili.com/account/v1/user/cards",
                    new Dictionary<string, string> { ["uids"] = joined }, RefererMain, ct).ConfigureAwait(false);
            }
            catch (BiliException ex)
            {
                System.Diagnostics.Debug.WriteLine($"[bili] user cards failed: {ex.Message}");
                continue;
            }

            // Bare array most of the time, but {"code":0,"data":[...]} also shows up.
            var list = data.ValueKind == JsonValueKind.Array ? data.Items() : data.Arr("data");
            foreach (var uEl in list)
            {
                var u = (JsonElement?)uEl;
                var mid = u.Long("mid");
                if (mid <= 0) continue;
                result[mid] = new MessageSession
                {
                    Id = mid,
                    Uname = u.Str("name"),
                    Face = J.AbsUrl(u.Str("face")),
                };
            }
        }
        SaveDmCache(result);

        // The vc user/cards batch endpoint intermittently answers HTTP 412 /
        // risk-control responses. The following list is a cheaper, more stable
        // source that carries uname/face for every account we follow.
        if (uniq.Any(id => !result.ContainsKey(id)) && SelfMid() > 0)
        {
            try
            {
                var self = SelfMid();
                for (var pn = 1; pn <= 10; pn++)
                {
                    var data = await GetAsync("https://api.bilibili.com/x/relation/followings",
                        new Dictionary<string, string>
                        {
                            ["vmid"] = self.ToString(),
                            ["pn"] = pn.ToString(),
                            ["ps"] = "50",
                            ["order"] = "desc",
                        }, RefererMain, ct).ConfigureAwait(false);
                    var list = data.Arr("list");
                    if (list.Count == 0) break;
                    foreach (var uEl in list)
                    {
                        var u = (JsonElement?)uEl;
                        var mid = u.Long("mid");
                        if (mid <= 0) continue;
                        var name = u.Str("uname");
                        if (name.Length == 0) continue;
                        var entry = new MessageSession
                        {
                            Id = mid,
                            Uname = name,
                            Face = J.AbsUrl(u.Str("face")),
                        };
                        lock (result) result[mid] = entry;
                    }
                    if (uniq.All(result.ContainsKey)) break;
                    // This endpoint omits has_more; a full page means another page.
                    if (list.Count < 50) break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[bili] followings fallback failed: {ex.Message}");
            }
        }
        SaveDmCache(result);

        // A last resort for people who are in the inbox but not followed: the
        // public web card endpoint. It may also be risk-controlled (-352).
        var pending = uniq.Where(id => !result.ContainsKey(id)).ToList();
        if (pending.Count > 0)
        {
            using var gate = new SemaphoreSlim(4);
            var tasks = pending.Select(async mid =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var card = await GetAsync($"https://api.bilibili.com/x/web-interface/card?mid={mid}",
                        null, RefererMain, ct).ConfigureAwait(false);
                    var info = card.Prop("card");
                    if (info is null) return;
                    var name = info.Value.Str("name");
                    if (name.Length == 0) return;
                    var entry = new MessageSession
                    {
                        Id = mid,
                        Uname = name,
                        Face = J.AbsUrl(info.Value.Str("face")),
                    };
                    lock (result) result[mid] = entry;
                }
                catch (Exception)
                {
                    // Leave the session unnamed rather than fail the whole list.
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            SaveDmCache(result);
        }
        return result;
    }

    /// <summary>
    /// Collapses the mixed timestamp units Bilibili uses: session lists answer in
    /// microseconds, message rows in seconds, some in milliseconds.
    /// </summary>
    internal static long UnixSeconds(long ts)
    {
        if (ts > 100_000_000_000_000L) return ts / 1_000_000;
        if (ts > 100_000_000_000L) return ts / 1_000;
        return ts;
    }

    /// <summary>
    /// Turns the JSON envelope most private messages use into a readable line.
    /// System notices carry whole config blobs, so unknown shapes degrade to a
    /// placeholder instead of spilling raw JSON into the bubble.
    /// </summary>
    internal static string ChatText(string content, int msgType)
    {
        var trimmed = content.Trim();
        if (msgType == 2)
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var url = doc.RootElement.Str("url");
                if (url.Length > 0) return "[图片] " + url;
            }
            catch (JsonException)
            {
                // not an image envelope
            }
        }

        if (!trimmed.StartsWith('{')) return content;

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "[暂不支持的消息]";
            foreach (var key in new[] { "content", "text", "title", "desc", "summary" })
            {
                if (doc.RootElement.TryGetProperty(key, out var v) &&
                    v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length > 0)
                    return v.GetString()!;
            }
            if (msgType == 2 && doc.RootElement.TryGetProperty("url", out var u) &&
                u.ValueKind == JsonValueKind.String)
                return "[图片] " + u.GetString();
            return "[系统消息]";
        }
        catch (JsonException)
        {
            return "[暂不支持的消息]";
        }
    }

    // -----------------------------------------------------------------------
    // Follow / unfollow an uploader from a video
    // -----------------------------------------------------------------------

    /// <summary>Whether the signed-in account currently follows this user. Guests read as false.</summary>
    public async Task<bool> IsFollowingAsync(long mid, CancellationToken ct = default)
    {
        if (mid <= 0) return false;
        if (SelfMid() == 0 || SelfMid() == mid) return false;
        var data = await GetAsync("https://api.bilibili.com/x/relation",
            new Dictionary<string, string> { ["fid"] = mid.ToString() },
            "https://space.bilibili.com/" + mid, ct).ConfigureAwait(false);
        // attribute bit 1 (value 2) is following; 6 is friends (mutual).
        return (data.Int("attribute") & 2) != 0;
    }

    /// <summary>Public follower count of an uploader; 0 when the id is missing.</summary>
    public async Task<long> FollowerCountAsync(long mid, CancellationToken ct = default)
    {
        if (mid <= 0) return 0;
        var data = await GetAsync("https://api.bilibili.com/x/relation/stat",
            new Dictionary<string, string> { ["vmid"] = mid.ToString() },
            "https://space.bilibili.com/" + mid, ct).ConfigureAwait(false);
        return data.Long("follower");
    }

    /// <summary>Follow or unfollow an uploader. Requires the signed-in web CSRF token.
    /// The caller only changes its button state after this call succeeds.</summary>
    public Task SetFollowingAsync(long mid, bool following, CancellationToken ct = default)
        => ModifyRelationAsync(mid, following ? 1 : 2, "不能关注该账号", ct);

    /// <summary>Remove one of the account's followers without blocking them; they may follow again.</summary>
    public Task RemoveFollowerAsync(long mid, CancellationToken ct = default)
        => ModifyRelationAsync(mid, 7, "不能移除该账号", ct);

    private async Task ModifyRelationAsync(long mid, int act, string invalidMessage, CancellationToken ct)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        if (mid <= 0 || mid == SelfMid()) throw new BiliException(-400, invalidMessage);
        await PostFormAsync("https://api.bilibili.com/x/relation/modify",
            new Dictionary<string, string>
            {
                ["fid"] = mid.ToString(),
                ["act"] = act == 1 ? "1" : act == 2 ? "2" : "7",
                ["re_src"] = "11",
                ["csrf"] = csrf,
            }, "https://space.bilibili.com/" + mid, ct).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Followings
    // -----------------------------------------------------------------------

    public async Task<FollowingPage> FollowingsAsync(int page, CancellationToken ct = default, long mid = 0)
    {
        var result = new FollowingPage();
        var me = mid > 0 ? mid : SelfMid();
        if (me == 0) return result;
        if (page < 1) page = 1;
        const int size = 30;

        var data = await GetAsync("https://api.bilibili.com/x/relation/followings",
            new Dictionary<string, string>
            {
                ["vmid"] = me.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = size.ToString(),
                ["order"] = "desc",
                ["order_type"] = "attention",
            }, RefererMain, ct).ConfigureAwait(false);

        foreach (var fEl in data.Arr("list"))
        {
            result.Items.Add(ParseRelationUser(fEl));
        }
        var total = data.Int("total");
        result.Total = total;
        result.HasMore = page * size < total;
        return result;
    }

    public async Task<FollowingPage> FollowersAsync(int page, CancellationToken ct = default, long mid = 0)
    {
        var result = new FollowingPage();
        var me = mid > 0 ? mid : SelfMid();
        if (me == 0) return result;
        if (page < 1) page = 1;
        const int size = 30;

        var data = await GetAsync("https://api.bilibili.com/x/relation/followers",
            new Dictionary<string, string>
            {
                ["vmid"] = me.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = size.ToString(),
                ["order"] = "desc",
            }, RefererMain, ct).ConfigureAwait(false);

        foreach (var fEl in data.Arr("list"))
        {
            result.Items.Add(ParseRelationUser(fEl));
        }
        var total = data.Int("total");
        result.Total = total;
        result.HasMore = page * size < total;
        return result;
    }

    private static Following ParseRelationUser(JsonElement element)
    {
        var f = (JsonElement?)element;
        var tags = new List<long>();
        foreach (var tagEl in f.Arr("tag"))
        {
            var tagId = ((JsonElement?)tagEl).Long();
            if (tagId != 0 && !tags.Contains(tagId)) tags.Add(tagId);
        }
        if (f.Bool("special") && !tags.Contains(-10)) tags.Add(-10);
        return new Following
        {
            Mid = f.Long("mid"),
            Name = f.Str("uname"),
            Face = J.AbsUrl(f.Str("face")),
            Sign = f.Str("sign"),
            Level = f.Int("level"),
            TagIds = tags,
        };
    }

    /// <summary>The signed-in account's follow relation groups (special, default and custom).</summary>
    public async Task<List<RelationGroup>> RelationGroupsAsync(CancellationToken ct = default)
    {
        var groups = new List<RelationGroup>();
        if (SelfMid() == 0) return groups;
        var data = await GetAsync("https://api.bilibili.com/x/relation/tags", null, RefererMain, ct)
            .ConfigureAwait(false);
        foreach (var item in data.Items())
        {
            var g = (JsonElement?)item;
            var tagId = g.Long("tagid");
            var name = g.Str("name").Trim();
            if (name.Length == 0) name = tagId == 0 ? "默认分组" : tagId == -10 ? "特别关注" : "未命名分组";
            groups.Add(new RelationGroup
            {
                TagId = tagId,
                Name = name,
                Tip = g.Str("tip"),
                Count = Math.Max(0, g.Int("count")),
            });
        }
        return groups;
    }

    /// <summary>Members of one follow group. The upstream endpoint has no total; a full page
    /// means another page may still exist. tagId 0 = default, -10 = special, -20 = all.</summary>
    public async Task<FollowingPage> RelationGroupMembersAsync(long tagId, int page, CancellationToken ct = default)
    {
        var result = new FollowingPage();
        if (SelfMid() == 0) return result;
        if (page < 1) page = 1;
        const int size = 30;
        var data = await GetAsync("https://api.bilibili.com/x/relation/tag",
            new Dictionary<string, string>
            {
                ["tagid"] = tagId.ToString(),
                ["pn"] = page.ToString(),
                ["ps"] = size.ToString(),
            }, RefererMain, ct).ConfigureAwait(false);
        var rows = data.ValueKind == JsonValueKind.Array ? data.Items() : data.Arr("list");
        foreach (var fEl in rows) result.Items.Add(ParseRelationUser(fEl));
        result.HasMore = result.Items.Count >= size;
        result.Total = -1;
        return result;
    }

    /// <summary>Search the followed uploaders by name. The upstream API only serves the first
    /// five pages, each with up to 50 matches; every item includes its relation group ids.</summary>
    public async Task<FollowingPage> SearchFollowingsAsync(string keyword, int page, CancellationToken ct = default)
    {
        var result = new FollowingPage();
        var me = SelfMid();
        if (me == 0) return result;
        if (page < 1) page = 1;
        const int size = 50;
        var data = await GetAsync("https://api.bilibili.com/x/relation/followings/search",
            new Dictionary<string, string>
            {
                ["vmid"] = me.ToString(),
                ["name"] = keyword,
                ["pn"] = page.ToString(),
                ["ps"] = size.ToString(),
            }, RefererMain, ct).ConfigureAwait(false);
        foreach (var fEl in data.Arr("list")) result.Items.Add(ParseRelationUser(fEl));
        var total = Math.Max(0L, data.Long("total"));
        result.Total = total;
        result.HasMore = page * size < total;
        return result;
    }

    /// <summary>The non-default relation groups a followed user currently belongs to.
    /// An empty result means the user is in the default group.</summary>
    public async Task<List<long>> RelationUserGroupIdsAsync(long mid, CancellationToken ct = default)
    {
        var ids = new List<long>();
        if (mid <= 0 || SelfMid() == 0) return ids;
        var data = await GetAsync("https://api.bilibili.com/x/relation/tag/user",
            new Dictionary<string, string> { ["fid"] = mid.ToString() }, RefererMain, ct).ConfigureAwait(false);
        if (data.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in data.EnumerateObject())
            {
                if (!long.TryParse(prop.Name, out var id) || id == 0) continue;
                if (id == -10 || id > 0) ids.Add(id);
            }
        }
        return ids;
    }

    private string RequireRelationCsrf()
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        return csrf;
    }

    private static string ValidRelationGroupName(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new BiliException(-400, "分组名称不能为空");
        if (trimmed.Length > 16) throw new BiliException(-400, "分组名称最多 16 个字符");
        return trimmed;
    }

    /// <summary>Create a custom follow group and return its id.</summary>
    public async Task<long> CreateRelationGroupAsync(string name, CancellationToken ct = default)
    {
        var csrf = RequireRelationCsrf();
        var tag = ValidRelationGroupName(name);
        var data = await PostFormAsync("https://api.bilibili.com/x/relation/tag/create",
            new Dictionary<string, string> { ["tag"] = tag, ["csrf"] = csrf }, RefererMain, ct)
            .ConfigureAwait(false);
        var tagId = data.Long("tagid");
        if (tagId <= 0) throw new BiliException(-500, "创建分组失败");
        return tagId;
    }

    public async Task RenameRelationGroupAsync(long tagId, string name, CancellationToken ct = default)
    {
        var csrf = RequireRelationCsrf();
        if (tagId <= 0) throw new BiliException(-400, "默认分组和特别关注不能重命名");
        var tag = ValidRelationGroupName(name);
        await PostFormAsync("https://api.bilibili.com/x/relation/tag/update",
            new Dictionary<string, string>
            {
                ["tagid"] = tagId.ToString(),
                ["name"] = tag,
                ["csrf"] = csrf,
            }, RefererMain, ct).ConfigureAwait(false);
    }

    public async Task DeleteRelationGroupAsync(long tagId, CancellationToken ct = default)
    {
        var csrf = RequireRelationCsrf();
        if (tagId <= 0) throw new BiliException(-400, "默认分组和特别关注不能删除");
        await PostFormAsync("https://api.bilibili.com/x/relation/tag/del",
            new Dictionary<string, string> { ["tagid"] = tagId.ToString(), ["csrf"] = csrf }, RefererMain, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Replace a followed user's relation groups. 0 (or an empty list) moves the user
    /// back to the default group; -10 keeps/assigns special attention.</summary>
    public async Task SetRelationGroupsAsync(long mid, IReadOnlyList<long> tagIds, CancellationToken ct = default)
    {
        var csrf = RequireRelationCsrf();
        if (mid <= 0 || mid == SelfMid()) throw new BiliException(-400, "不能修改该账号的分组");
        var cleaned = tagIds.Where(id => id == -10 || id > 0).Distinct().ToList();
        var value = tagIds.Contains(0) || cleaned.Count == 0 ? "0" : string.Join(",", cleaned);
        await PostFormAsync("https://api.bilibili.com/x/relation/tags/addUsers",
            new Dictionary<string, string>
            {
                ["fids"] = mid.ToString(),
                ["tagids"] = value,
                ["csrf"] = csrf,
            }, "https://space.bilibili.com/" + mid, ct).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Space
    // -----------------------------------------------------------------------

    public async Task<User> SpaceProfileAsync(long mid, CancellationToken ct = default)
    {
        var m = mid.ToString();
        var data = await GetWbiAsync("https://api.bilibili.com/x/space/wbi/acc/info",
            new Dictionary<string, string> { ["mid"] = m, ["platform"] = "web" },
            "https://space.bilibili.com/" + m, ct).ConfigureAwait(false);

        var user = new User
        {
            Mid = data.Long("mid"),
            Name = data.Str("name"),
            Face = J.AbsUrl(data.Str("face")),
            Sign = data.Str("sign"),
            Level = data.Int("level"),
            Vip = data.Prop("vip").Int("status") == 1,
        };

        try
        {
            var stat = await GetAsync("https://api.bilibili.com/x/relation/stat",
                new Dictionary<string, string> { ["vmid"] = m }, RefererMain, ct).ConfigureAwait(false);
            user.Follower = stat.Long("follower");
            user.Following = stat.Long("following");
        }
        catch (BiliException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[bili] relation stat failed: {ex.Message}");
        }
        return user;
    }

    public async Task<FeedPage> SpaceVideosAsync(long mid, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var m = mid.ToString();
        var data = await GetWbiAsync("https://api.bilibili.com/x/space/wbi/arc/search",
            new Dictionary<string, string>
            {
                ["mid"] = m,
                ["ps"] = "30",
                ["pn"] = page.ToString(),
                ["order"] = "pubdate",
            }, "https://space.bilibili.com/" + m + "/video", ct).ConfigureAwait(false);

        var result = new FeedPage { Cursor = (page + 1).ToString() };
        foreach (var vEl in data.Prop("list").Arr("vlist"))
        {
            var v = (JsonElement?)vEl;
            result.Items.Add(new VideoCard
            {
                Kind = "video",
                Bvid = v.Str("bvid"),
                Aid = v.Long("aid"),
                Title = v.Str("title"),
                Cover = J.AbsUrl(v.Str("pic")),
                Duration = v.Long("duration"),
                Pubdate = v.Long("created"),
                Owner = new Owner { Mid = v.Long("mid"), Name = v.Str("author") },
                Stat = new Stat { View = v.Long("play"), Danmaku = v.Long("comment") },
            });
        }
        result.HasMore = page * 30 < data.Prop("page").Int("count");
        return result;
    }

    /// <summary>Collections (合集) and series (系列) created by a space owner.</summary>
    public async Task<SpaceCollectionPage> SpaceCollectionsAsync(long mid, int page, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var m = mid.ToString();
        var data = await GetAsync("https://api.bilibili.com/x/polymer/web-space/seasons_series_list",
            new Dictionary<string, string>
            {
                ["mid"] = m,
                ["page_num"] = page.ToString(),
                ["page_size"] = "20",
            }, "https://space.bilibili.com/" + m + "/channel/collection", ct).ConfigureAwait(false);

        var lists = data.Prop("items_lists");
        var total = lists.Prop("page").Long("total");
        var result = new SpaceCollectionPage { Total = total };
        foreach (var isSeries in new[] { false, true })
        {
            foreach (var row in lists.Arr(isSeries ? "series_list" : "seasons_list"))
            {
                var meta = ((JsonElement?)row).Prop("meta");
                var id = meta.Long(isSeries ? "series_id" : "season_id");
                if (id <= 0) continue;
                result.Items.Add(new SpaceCollection
                {
                    Id = id,
                    IsSeries = isSeries,
                    Title = meta.Str("name"),
                    Description = meta.Str("description"),
                    Cover = J.AbsUrl(meta.Str("cover")),
                    Count = meta.Long("total"),
                });
            }
        }
        result.HasMore = page * 20 < total;
        return result;
    }

    /// <summary>Videos inside a space collection (合集) or series (系列).</summary>
    public async Task<FeedPage> SpaceCollectionVideosAsync(long mid, long id, bool isSeries, int page,
        CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        var m = mid.ToString();
        JsonElement data;
        if (isSeries)
        {
            data = await GetAsync("https://api.bilibili.com/x/series/archives",
                new Dictionary<string, string>
                {
                    ["mid"] = m,
                    ["series_id"] = id.ToString(),
                    ["pn"] = page.ToString(),
                    ["ps"] = "30",
                    ["sort"] = "desc",
                }, "https://space.bilibili.com/" + m + "/channel/series", ct).ConfigureAwait(false);
        }
        else
        {
            data = await GetAsync("https://api.bilibili.com/x/polymer/web-space/seasons_archives_list",
                new Dictionary<string, string>
                {
                    ["mid"] = m,
                    ["season_id"] = id.ToString(),
                    ["page_num"] = page.ToString(),
                    ["page_size"] = "30",
                    ["sort_reverse"] = "false",
                }, "https://space.bilibili.com/" + m + "/channel/collectiondetail", ct).ConfigureAwait(false);
        }

        var result = new FeedPage { Cursor = (page + 1).ToString() };
        foreach (var raw in data.Arr("archives"))
        {
            var it = (JsonElement?)raw;
            var card = new VideoCard
            {
                Kind = "video",
                Aid = it.Long("aid"),
                Bvid = it.Str("bvid"),
                Title = it.Str("title"),
                Cover = J.AbsUrl(it.Str("pic")),
                Duration = it.Long("duration"),
                Pubdate = it.Long("pubdate"),
                Owner = new Owner { Mid = mid, Name = it.Str("author") },
            };
            card.Stat.View = it.Prop("stat").Long("view");
            card.Stat.Danmaku = it.Prop("stat").Long("danmaku");
            result.Items.Add(card);
        }
        var total = data.Prop("page").Long("total");
        result.HasMore = page * 30 < total && result.Items.Count > 0;
        return result;
    }
}
