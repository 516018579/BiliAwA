using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BiliAwA.Core;

public partial class BiliClient
{
    private static readonly object EmoteSync = new();
    private static readonly Dictionary<string, MessageEmote> KnownEmotes = new(StringComparer.Ordinal);
    private const string RefererMessage = "https://message.bilibili.com/";

    // -----------------------------------------------------------------------
    // Rich private-message content (ported from BiliGo + MARGIN / BiliSail)
    // -----------------------------------------------------------------------

    private static string? WebUrl(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return null;
        if (s.StartsWith("//", StringComparison.Ordinal)) s = "https:" + s;
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s[7..];
        return Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.Length > 0 ? s : null;
    }

    private static string CleanMarkup(string? s) =>
        string.IsNullOrEmpty(s) ? "" : Regex.Replace(s, @"#\{([^}]*)\}\{[^}]*\}", "$1");

    private static bool IsAutoReplySource(int source) => source is 8 or 9 or 10 or 11;

    private static MessageEmote? ParseMessageEmote(JsonElement raw, bool panel = false)
    {
        if (raw.ValueKind != JsonValueKind.Object) return null;
        var text = raw.Str("text");
        if (text.Length == 0) return null;
        if (panel && raw.Int("type") == 4)
            return new MessageEmote { Text = text, Url = text, IsText = true, Width = 26, Height = 26 };
        string[] keys = panel
            ? new[] { "webp_url", "gif_url", "url", "uri" }
            : new[] { "gif_url", "url", "uri" };
        string? url = null;
        foreach (var key in keys) { url = WebUrl(raw.Str(key)); if (url is not null) break; }
        if (url is null) return null;
        var size = raw.Prop("meta").Int("size");
        if (size == 0) size = raw.Int("size");
        return new MessageEmote { Text = text, Url = url, Width = 32, Height = 32, Big = size == 2 };
    }

    private static void RegisterEmotes(IEnumerable<MessageEmote> emotes)
    {
        lock (EmoteSync)
        {
            foreach (var e in emotes)
            {
                if (e.IsText || e.Url.Length == 0 || e.Text.Length == 0) continue;
                if (KnownEmotes.Count > 5000 && !KnownEmotes.ContainsKey(e.Text)) continue;
                KnownEmotes[e.Text] = e;
            }
        }
    }

    /// <summary>Resolves bracketed emote tokens from the shared account emote dictionary.</summary>
    public static Dictionary<string, MessageEmote> KnownChatEmotesFor(string text)
    {
        var result = new Dictionary<string, MessageEmote>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text)) return result;
        lock (EmoteSync)
        {
            foreach (Match m in Regex.Matches(text, @"\[[^\]\r\n]{1,100}\]"))
                if (KnownEmotes.TryGetValue(m.Value, out var emote)) result[m.Value] = emote;
        }
        return result;
    }

    private static void AttachKnownEmotes(ChatMessage msg)
    {
        if (msg.Type != 1 || msg.Content.Length == 0) return;
        var known = KnownChatEmotesFor(msg.Content);
        if (known.Count == 0) return;
        var merged = new Dictionary<string, MessageEmote>(msg.Emotes, StringComparer.Ordinal);
        foreach (var kv in known) merged.TryAdd(kv.Key, kv.Value);
        msg.Emotes = merged;
    }

    private static string TipText(JsonElement raw)
    {
        var v = raw;
        if (v.ValueKind == JsonValueKind.Object)
        {
            if (v.TryGetProperty("content", out var c)) v = c;
            else if (v.TryGetProperty("text", out var t)) v = t;
            else return "";
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString() ?? "";
            var trimmed = s.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array) return CleanMarkup(TipText(doc.RootElement));
                }
                catch (JsonException) { }
            }
            return CleanMarkup(s);
        }
        if (v.ValueKind == JsonValueKind.Array)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var it in v.EnumerateArray())
            {
                if (it.ValueKind == JsonValueKind.Object) sb.Append(it.Str("text"));
                else if (it.ValueKind == JsonValueKind.String) sb.Append(it.GetString());
            }
            return sb.ToString();
        }
        return "";
    }

    private static string FirstString(JsonElement? e, params string[] names)
    {
        foreach (var n in names)
        {
            var s = e.Str(n);
            if (s.Trim().Length > 0) return s;
        }
        return "";
    }

    private static string MessageImageUrl(JsonElement c)
    {
        var url = WebUrl(FirstString(c, "url", "image_url", "img_url"));
        if (url is not null) return url;
        var list = c.Arr("image_urls");
        return list.Count > 0 ? WebUrl(list[0].Text()) ?? "" : "";
    }

    private static void FillChatBody(ChatMessage msg, int type, string raw)
    {
        msg.Type = type;
        var trimmed = (raw ?? "").Trim();
        if (type == 5)
        {
            msg.Revoked = true;
            return;
        }
        if (trimmed.Length == 0) { msg.Content = ""; return; }
        JsonDocument? doc = null;
        try
        {
            try { doc = JsonDocument.Parse(trimmed); } catch (JsonException) { }
            var root = doc?.RootElement;
            if (type == 18)
            {
                if (root is { } tipRoot) msg.Content = TipText(tipRoot);
                else msg.Content = CleanMarkup(trimmed);
                return;
            }
            if (root is not { ValueKind: JsonValueKind.Object } c)
            {
                if (type is 2 or 6) { var direct = WebUrl(trimmed); if (direct is not null) msg.ImageUrl = direct; else msg.Content = trimmed; }
                else msg.Content = trimmed;
                return;
            }
            var obj = c;
            if (type == 1)
            {
                msg.Content = FirstString(obj, "content", "text", "msg");
                if (msg.Content.Length == 0) msg.Content = raw;
                return;
            }
            if (type is 2 or 6)
            {
                msg.ImageUrl = MessageImageUrl(obj);
                msg.ImageWidth = obj.Int("width");
                msg.ImageHeight = obj.Int("height");
                if (msg.ImageUrl.Length == 0) msg.Content = "[图片]";
                return;
            }
            if (type == 10)
            {
                msg.Title = FirstString(obj, "title", "main_title", "name");
                msg.Content = CleanMarkup(FirstString(obj, "text", "content", "summary", "desc", "sub_title"));
                foreach (var mEl in obj.Arr("modules"))
                {
                    var m = mEl;
                    var label = m.Str("title");
                    var value = FirstString(m, "detail", "text", "value");
                    if (label.Length > 0 || value.Length > 0) msg.Details.Add(new MessageCardRow { Label = label, Value = value });
                }
                // System notices can carry several jump buttons: jump_text/jump_uri,
                // jump_text_2/jump_uri_2, … (for example 查看详情 + 领取奖励).
                msg.Actions.Clear();
                for (var i = 1; i <= 3; i++)
                {
                    var suffix = i == 1 ? "" : "_" + i;
                    var label = obj.Str("jump_text" + suffix).Trim();
                    var config = obj.Prop("jump_uri" + suffix + "_config");
                    if (config is { } cfg)
                    {
                        if (label.Length == 0) label = FirstString(cfg, "text", "title", "label").Trim();
                    }
                    var actionUrl = WebUrl(FirstString(obj, "jump_uri" + suffix, "jump_url" + suffix, "url" + suffix));
                    if (actionUrl is null && config is { } cfgUrl) actionUrl = WebUrl(FirstString(cfgUrl, "all_uri", "web_uri", "uri", "url"));
                    if (label.Length == 0 || actionUrl is null) continue;
                    if (msg.Actions.Any(a => a.Label == label && a.Url == actionUrl)) continue;
                    msg.Actions.Add(new NoticeAction { Label = label, Url = actionUrl });
                }
                if (msg.Actions.Count > 1) msg.Actions[^1].Primary = true;
                msg.ActionLabel = msg.Actions.Count > 0 ? msg.Actions[0].Label : "";
                msg.ActionUrl = msg.Actions.Count > 0 ? msg.Actions[0].Url : "";
                if (msg.Title.Length == 0 && msg.Content.Length == 0 && msg.Details.Count == 0) msg.Content = "[系统通知]";
                return;
            }
            // Share / video / article / picture / live cards.
            var title = FirstString(obj, "title", "main_title", "name");
            var desc = CleanMarkup(FirstString(obj, "text", "summary", "desc", "sub_title", "content", "author"));
            var cover = WebUrl(FirstString(obj, "cover", "thumb", "pic_url"));
            if (cover is null) { var iu = MessageImageUrl(obj); if (iu.Length > 0) cover = iu; }
            var url = WebUrl(FirstString(obj, "jump_uri", "jump_url", "url", "uri"));
            if (url is null)
            {
                var bvid = obj.Str("bvid");
                if (bvid.Length > 0) url = "https://www.bilibili.com/video/" + bvid;
                else if (obj.Long("id") > 0 && obj.Int("source") == 5) url = "https://www.bilibili.com/video/av" + obj.Long("id");
            }
            var card = new MessageCard
            {
                Title = title,
                Desc = desc,
                Cover = cover ?? "",
                Url = url ?? "",
                Action = FirstString(obj, "jump_text", "jump_text_2"),
            };
            foreach (var mEl in obj.Arr("modules"))
            {
                var m = mEl;
                var label = m.Str("title");
                var value = FirstString(m, "detail", "text", "value");
                if (label.Length > 0 || value.Length > 0) card.Rows.Add(new MessageCardRow { Label = label, Value = value });
            }
            if (card.Title.Length == 0 && card.Desc.Length == 0 && card.Cover.Length == 0 && card.Rows.Count == 0)
            {
                msg.Content = "[暂不支持的消息类型]";
                return;
            }
            msg.Card = card;
        }
        finally { doc?.Dispose(); }
    }

    private static ChatMessage ParseChatRow(JsonElement m, long me)
    {
        var sender = m.Long("sender_uid");
        var type = m.Int("msg_type");
        if (m.Int("msg_status") == 1 || type == 5) type = 5;
        var msg = new ChatMessage
        {
            Id = m.Long("msg_key"),
            SenderId = sender,
            Mine = sender == me,
            Timestamp = UnixSeconds(m.Long("timestamp")),
            Seqno = m.Long("msg_seqno"),
            AutoReply = IsAutoReplySource(m.Int("msg_source")),
        };
        FillChatBody(msg, type, m.Str("content"));
        AttachKnownEmotes(msg);
        return msg;
    }

    // -----------------------------------------------------------------------
    // Conversations, history, read state
    // -----------------------------------------------------------------------

    private static string MessageCacheBust() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();

    public async Task<List<MessageSession>> MessageSessionsAsync(CancellationToken ct = default)
    {
        var q = SessionQuery();
        q["_t"] = MessageCacheBust();
        var data = await GetAsync("https://api.vc.bilibili.com/session_svr/v1/session_svr/get_sessions", q,
            RefererMessage, ct).ConfigureAwait(false);
        var sessions = data.Arr("session_list");
        var missing = new List<long>();
        var me = SelfMid();
        foreach (var sEl in sessions)
        {
            var s = sEl;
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
            var s = sEl;
            var talker = s.Long("talker_id");
            var ts = UnixSeconds(s.Long("session_ts"));
            var last = s.Prop("last_msg");
            var msgType = last.Int("msg_type");
            var recalled = last.Int("msg_status") == 1 || msgType == 5;
            var mineLast = last.Long("sender_uid") == me;
            var auto = IsAutoReplySource(last.Int("msg_source"));
            var preview = new ChatMessage();
            string text;
            if (last is null) text = "";
            else if (recalled) text = mineLast ? "你撤回了一条消息" : "撤回了一条消息";
            else
            {
                FillChatBody(preview, msgType, last.Value.Str("content"));
                text = preview.Revoked ? (mineLast ? "你撤回了一条消息" : "撤回了一条消息")
                    : preview.Content.Length > 0 ? preview.Content
                    : preview.Card is { } pc ? "[卡片] " + (pc.Title.Length > 0 ? pc.Title : pc.Desc)
                    : preview.ImageUrl.Length > 0 ? "[图片]" : "[暂不支持的消息类型]";
                if (auto) text = "[自动回复]" + text;
                text = Regex.Replace(text, @"\s+", " ").Trim();
            }
            if (ts == 0) ts = UnixSeconds(last.Long("timestamp"));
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
            if (name.Trim().Length == 0 && text.Trim().Length == 0) continue;
            var seq = s.Long("max_seqno");
            if (seq == 0) seq = last.Long("msg_seqno");
            result.Add(new MessageSession
            {
                Id = talker, Uname = name, Face = J.AbsUrl(avatar), LastMsg = text, Timestamp = ts,
                Unread = s.Int("unread_count"), Seq = seq, LastMine = mineLast, LastRevoked = recalled, AutoReply = auto,
            });
        }
        return result;
    }

    public async Task<int> MessageUnreadAsync(CancellationToken ct = default)
    {
        var total = 0;
        foreach (var s in await MessageSessionsAsync(ct).ConfigureAwait(false)) total += (int)Math.Clamp(s.Unread, 0, int.MaxValue);
        return total;
    }

    public async Task<MessageUnreadSummary> MessageUnreadSummaryAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.vc.bilibili.com/x/im/web/msgfeed/unread",
            new Dictionary<string, string> { ["build"] = "0", ["mobi_app"] = "web", ["_t"] = MessageCacheBust() },
            RefererMessage, ct).ConfigureAwait(false);
        return new MessageUnreadSummary { Reply = data.Long("reply"), At = data.Long("at"), Like = data.Long("like"), System = data.Long("sys_msg") };
    }

    public async Task<List<MessageEmotePack>> MessageEmotesAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.bilibili.com/x/emote/user/panel/web",
            new Dictionary<string, string> { ["business"] = "reply", ["_t"] = MessageCacheBust() },
            RefererMessage, ct).ConfigureAwait(false);
        var packs = new List<MessageEmotePack>();
        foreach (var pEl in data.Arr("packages"))
        {
            var p = pEl;
            var pack = new MessageEmotePack { Id = p.Long("id"), Name = FirstString(p, "text", "name") };
            if (pack.Name.Length == 0) pack.Name = "表情";
            foreach (var eEl in p.Arr("emote"))
            {
                var e = ParseMessageEmote(eEl, true);
                if (e is not null) pack.Items.Add(e);
            }
            if (pack.Items.Count > 0)
            {
                RegisterEmotes(pack.Items);
                packs.Add(pack);
            }
        }
        return packs;
    }

    private async Task<JsonElement> PostSendMessageAsync(long talkerId, int msgType, string content, CancellationToken ct)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "未登录");
        var me = SelfMid();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var form = new Dictionary<string, string>
        {
            ["msg[sender_uid]"] = me.ToString(),
            ["msg[receiver_id]"] = talkerId.ToString(),
            ["msg[receiver_type]"] = "1",
            ["msg[msg_type]"] = msgType.ToString(),
            ["msg[msg_status]"] = "0",
            ["msg[timestamp]"] = now.ToString(),
            ["msg[dev_id]"] = DeviceId(),
            ["msg[content]"] = content,
            ["msg[new_face_version]"] = "0",
            ["from_firework"] = "0",
            ["csrf"] = csrf,
            ["csrf_token"] = csrf,
            ["build"] = "0",
            ["mobi_app"] = "web",
        };
        return await PostFormAsync("https://api.vc.bilibili.com/web_im/v1/web_im/send_msg", form,
            RefererMessage, ct).ConfigureAwait(false);
    }

    public async Task<ChatMessage> MessageSendAsync(long talkerId, string text, CancellationToken ct = default)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new BiliException(-1, "消息不能为空");
        if (text.Length > 1000) throw new BiliException(-1, "消息过长，最多 1000 字");
        var content = JsonSerializer.Serialize(new Dictionary<string, string> { ["content"] = text },
            AppJsonContext.Default.DictionaryStringString);
        var data = await PostSendMessageAsync(talkerId, 1, content, ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new ChatMessage
        {
            Id = data.Long("msg_key"),
            Seqno = data.Long("msg_seqno"),
            SenderId = SelfMid(),
            Mine = true,
            Type = 1,
            Content = text,
            Timestamp = now,
            Emotes = KnownChatEmotesFor(text),
        };
    }

    public async Task<MessageImageUpload> MessageUploadImageAsync(byte[] bytes, string fileName, string mime, CancellationToken ct = default)
        => await UploadBfsImageAsync(bytes, fileName, mime, "im", ct).ConfigureAwait(false);

    /// <summary>Shared upload_bfs helper for private-message images (biz=im) and dynamic pictures (biz=new_dyn).</summary>
    private async Task<MessageImageUpload> UploadBfsImageAsync(byte[] bytes, string fileName, string mime, string biz,
        CancellationToken ct = default)
    {
        mime = (mime ?? "").ToLowerInvariant();
        if (mime == "image/jpg") mime = "image/jpeg";
        if (mime is not ("image/jpeg" or "image/png" or "image/gif" or "image/webp"))
            throw new BiliException(-1, "请选择 JPG、PNG、GIF 或 WebP 图片");
        if (bytes.Length == 0) throw new BiliException(-1, "图片内容为空");
        if (bytes.Length > 20 * 1024 * 1024) throw new BiliException(-1, "图片大小不能超过 20 MB");
        if (mime == "image/gif" && bytes.Length > 1024 * 1024) throw new BiliException(-1, "GIF 图片不能超过 1 MB");
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "未登录");
        fileName = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "image" : fileName);
        if (fileName.Length == 0) fileName = "image";
        if (Path.GetExtension(fileName).Length == 0)
            fileName += mime switch { "image/png" => ".png", "image/gif" => ".gif", "image/webp" => ".webp", _ => ".jpg" };
        var fields = new Dictionary<string, string> { ["biz"] = biz, ["csrf"] = csrf, ["csrf_token"] = csrf };
        if (biz == "new_dyn") fields["category"] = "daily";
        var data = await PostFileAsync("https://api.bilibili.com/x/dynamic/feed/draw/upload_bfs", fields, "file_up",
            fileName, mime, bytes, "https://www.bilibili.com/", ct).ConfigureAwait(false);
        var url = WebUrl(data.Str("image_url"));
        if (url is null || Uri.TryCreate(url, UriKind.Absolute, out var uri) is false ||
            !(uri.Host == "biliimg.com" || uri.Host.EndsWith(".biliimg.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host == "hdslb.com" || uri.Host.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase)))
            throw new BiliException(-1, "图片上传结果无效，请重试");
        var w = data.Int("image_width");
        var h = data.Int("image_height");
        if (w <= 0 || h <= 0) throw new BiliException(-1, "图片上传结果不完整，请重试");
        var size = data.Dbl("img_size");
        if (size <= 0) size = bytes.Length / 1024.0;
        return new MessageImageUpload { Url = url, Width = w, Height = h, ImageType = mime.Split('/')[1], Size = size };
    }

    public async Task<ChatMessage> MessageSendImageAsync(long talkerId, MessageImageUpload image, CancellationToken ct = default)
    {
        var url = WebUrl(image.Url);
        if (url is null || image.Width <= 0 || image.Height <= 0) throw new BiliException(-1, "图片信息无效，请重新选择");
        var payload = new JsonObject
        {
            ["url"] = url, ["width"] = image.Width, ["height"] = image.Height,
            ["imageType"] = image.ImageType.Length > 0 ? image.ImageType : "jpeg", ["original"] = 1, ["size"] = image.Size,
        };
        var data = await PostSendMessageAsync(talkerId, 2, payload.ToJsonString(), ct).ConfigureAwait(false);
        return new ChatMessage
        {
            Id = data.Long("msg_key"), Seqno = data.Long("msg_seqno"), SenderId = SelfMid(), Mine = true, Type = 2,
            ImageUrl = url, ImageWidth = image.Width, ImageHeight = image.Height, Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
    }

    public async Task<List<ChatMessage>> MessageHistoryAsync(long talkerId, CancellationToken ct = default)
    {
        var data = await GetAsync("https://api.vc.bilibili.com/svr_sync/v1/svr_sync/fetch_session_msgs",
            new Dictionary<string, string>
            {
                ["talker_id"] = talkerId.ToString(), ["session_type"] = "1", ["size"] = "30",
                ["sender_device_id"] = "1", ["build"] = "0", ["mobi_app"] = "web", ["_t"] = MessageCacheBust(),
            }, RefererMessage, ct).ConfigureAwait(false);
        var localEmotes = new Dictionary<string, MessageEmote>(StringComparer.Ordinal);
        var eInfos = data.Prop("e_infos");
        if (eInfos is { } infos)
        {
            if (infos.ValueKind == JsonValueKind.Array)
            {
                foreach (var eEl in infos.EnumerateArray())
                {
                    var e = ParseMessageEmote(eEl);
                    if (e is not null) localEmotes[e.Text] = e;
                }
            }
            else if (infos.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in infos.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var e = ParseMessageEmote(prop.Value);
                    if (e is not null) localEmotes[e.Text] = e;
                }
            }
        }
        RegisterEmotes(localEmotes.Values);
        var me = SelfMid();
        var messages = data.Arr("messages");
        var others = new List<long>();
        foreach (var mEl in messages)
        {
            var sender = mEl.Long("sender_uid");
            if (sender != me) others.Add(sender);
        }
        var cards = await UserCardsAsync(others, ct).ConfigureAwait(false);
        var result = new List<ChatMessage>(messages.Count);
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var m = messages[i];
            var msg = ParseChatRow(m, me);
            if (msg.Type == 1)
            {
                foreach (var kv in localEmotes) if (msg.Content.Contains(kv.Key, StringComparison.Ordinal)) msg.Emotes.TryAdd(kv.Key, kv.Value);
            }
            if (cards.TryGetValue(msg.SenderId, out var card))
            {
                if (card.Uname.Length > 0) msg.Uname = card.Uname;
                if (card.Face.Length > 0) msg.Face = card.Face;
            }
            result.Add(msg);
        }
        return result;
    }

    public async Task MessageAckAsync(long talkerId, long sequence, CancellationToken ct = default)
    {
        if (talkerId <= 0 || sequence <= 0) return;
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "未登录");
        var form = new Dictionary<string, string>
        {
            ["talker_id"] = talkerId.ToString(), ["session_type"] = "1", ["ack_seqno"] = sequence.ToString(),
            ["build"] = "0", ["mobi_app"] = "web", ["csrf_token"] = csrf, ["csrf"] = csrf,
        };
        await PostFormAsync("https://api.vc.bilibili.com/session_svr/v1/session_svr/update_ack", form, RefererMessage, ct).ConfigureAwait(false);
    }

    /// <summary>Acknowledges every unread conversation across all pages, like the web inbox.</summary>
    public async Task<int> MessageReadAllAsync(CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "未登录");
        long endTs = 0;
        var done = 0;
        for (var page = 0; page < 30; page++)
        {
            var q = SessionQuery();
            q["_t"] = MessageCacheBust();
            if (endTs > 0) q["end_ts"] = endTs.ToString();
            var data = await GetAsync("https://api.vc.bilibili.com/session_svr/v1/session_svr/get_sessions", q, RefererMain, ct).ConfigureAwait(false);
            var raw = data.Arr("session_list");
            foreach (var s in raw)
            {
                if (s.Int("session_type") != 1 || s.Int("unread_count") <= 0) continue;
                await MessageAckAsync(s.Long("talker_id"), s.Long("max_seqno"), ct).ConfigureAwait(false);
                done++;
            }
            if (!data.Bool("has_more") || raw.Count == 0) break;
            var next = raw[raw.Count - 1].Long("session_ts");
            if (next <= 0 || next == endTs) break;
            endTs = next;
        }
        return done;
    }

    // -----------------------------------------------------------------------
    // Message-center categories: replies, mentions and likes
    // -----------------------------------------------------------------------

    private static string NoticeVerb(string kind, string type, string business, bool isMulti, int counts)
    {
        var subject = business.Length > 0 ? business : type switch { "video" => "视频", "reply" => "评论", "dynamic" => "动态", "article" => "专栏", "album" => "动态", _ => "内容" };
        if (kind == "at") return $"在{subject}中 @ 了我";
        if (kind == "like") return $"赞了我的{subject}";
        if (subject == "评论" || type == "danmu") return $"回复了我的{subject}";
        var quantity = counts > 1 ? $" {counts} 条" : "";
        return $"{(isMulti ? "等人" : "")}对我的{subject}发表了{quantity}评论";
    }

    private static string NoticeJumpUrl(JsonElement? item)
    {
        var u = WebUrl(item.Str("uri")) ?? WebUrl(item.Str("native_uri")) ?? "";
        if (u.Length == 0)
        {
            var native = item.Str("native_uri");
            var m = Regex.Match(native, @"^bilibili://video/(\d+)");
            if (m.Success) u = "https://www.bilibili.com/video/av" + m.Groups[1].Value;
        }
        return u;
    }

    public async Task<MessageNoticePage> MessageNoticesAsync(string kind, long cursorId, long cursorTime, CancellationToken ct = default)
    {
        var page = new MessageNoticePage();
        var name = kind == "at" ? "at" : kind == "like" ? "like" : "reply";
        var q = new Dictionary<string, string> { ["platform"] = "web", ["_t"] = MessageCacheBust() };
        if (cursorId > 0 && cursorTime > 0)
        {
            q["id"] = cursorId.ToString();
            q[name == "reply" ? "reply_time" : name == "at" ? "at_time" : "like_time"] = cursorTime.ToString();
        }
        var data = await GetAsync("https://api.bilibili.com/x/msgfeed/" + name, q, RefererMain, ct).ConfigureAwait(false);
        var source = name == "like" ? data.Prop("total") : data;
        foreach (var itEl in source.Arr("items"))
        {
            var it = itEl;
            var item = it.Prop("item");
            var n = new MessageNotice { Id = it.Str("id"), Kind = name };
            if (name == "like")
            {
                foreach (var uEl in it.Arr("users"))
                {
                    var u = uEl;
                    n.Users.Add(new NoticeUser { Mid = u.Long("mid"), Name = u.Str("nickname"), Face = WebUrl(u.Str("avatar")) ?? "" });
                }
                n.More = Math.Max(0, it.Int("counts") - n.Users.Count);
                n.Time = it.Long("like_time");
                n.Verb = NoticeVerb(name, item.Str("type"), item.Str("business"), false, 0);
                n.Quote = item.Str("title");
                n.Title = item.Str("title");
                n.Image = WebUrl(item.Str("image")) ?? "";
                n.Url = NoticeJumpUrl(item);
            }
            else
            {
                var u = it.Prop("user");
                n.Users.Add(new NoticeUser { Mid = u.Long("mid"), Name = u.Str("nickname"), Face = WebUrl(u.Str("avatar")) ?? "" });
                n.Time = name == "at" ? it.Long("at_time") : it.Long("reply_time");
                n.Verb = NoticeVerb(name, item.Str("type"), item.Str("business"), it.Int("is_multi") == 1, it.Int("counts"));
                n.Content = item.Str("source_content");
                n.Quote = FirstString(item, "target_reply_content", "root_reply_content", "title");
                n.Title = item.Str("title");
                n.Image = WebUrl(item.Str("image")) ?? "";
                n.Url = NoticeJumpUrl(item);
            }
            page.Items.Add(n);
        }
        var cursor = source.Prop("cursor");
        if (cursor is { } c && !c.Bool("is_end"))
        {
            page.HasMore = true;
            page.CursorId = c.Long("id");
            page.CursorTime = c.Long("time");
        }
        return page;
    }
}
