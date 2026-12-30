using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BiliAwA.Core;

public partial class BiliClient
{
    private const string RefererDynamic = "https://t.bilibili.com/";

    // -----------------------------------------------------------------------
    // Timeline / space feed
    // -----------------------------------------------------------------------

    public async Task<DynamicPage> DynamicTimelineAsync(string offset, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string>
        {
            ["type"] = "all",
            ["page"] = "1",
            ["features"] = "itemOpusStyle",
            ["timezone_offset"] = "-480",
        };
        if (offset.Length > 0) query["offset"] = offset;

        var data = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/all", query,
            RefererMain, ct).ConfigureAwait(false);
        var page = ParseDynamicPage(data);
        await EnrichChargingDynamicsAsync(page, ct).ConfigureAwait(false);
        return page;
    }

    public async Task<DynamicPage> DynamicSpaceAsync(long uid, string offset, CancellationToken ct = default)
    {
        var mid = uid.ToString();
        var data = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/space",
            new Dictionary<string, string>
            {
                ["host_mid"] = mid,
                ["offset"] = offset,
                ["features"] = "itemOpusStyle",
                ["timezone_offset"] = "-480",
            }, "https://space.bilibili.com/" + mid + "/dynamic", ct).ConfigureAwait(false);
        var page = ParseDynamicPage(data);
        await EnrichChargingDynamicsAsync(page, ct).ConfigureAwait(false);
        return page;
    }

    /// <summary>
    /// Change probe for the auto-refresh setting: the ids of the first page of the feed the
    /// timeline currently shows (all followed UPs, or one UP's space when uid &gt; 0). It skips
    /// the charging-detail enrichment because nothing from this response is rendered.
    /// </summary>
    public async Task<List<string>> DynamicLatestIdsAsync(long uid, CancellationToken ct = default)
    {
        if (uid > 0)
        {
            var mid = uid.ToString();
            var data = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/space",
                new Dictionary<string, string>
                {
                    ["host_mid"] = mid,
                    ["offset"] = "",
                    ["features"] = "itemOpusStyle",
                    ["timezone_offset"] = "-480",
                }, "https://space.bilibili.com/" + mid + "/dynamic", ct).ConfigureAwait(false);
            return ParseDynamicPage(data).Items.Select(i => i.Id).ToList();
        }

        var timeline = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/all",
            new Dictionary<string, string>
            {
                ["type"] = "all",
                ["page"] = "1",
                ["features"] = "itemOpusStyle",
                ["timezone_offset"] = "-480",
            }, RefererMain, ct).ConfigureAwait(false);
        return ParseDynamicPage(timeline).Items.Select(i => i.Id).ToList();
    }

    /// <summary>
    /// The official dynamic page's "我的关注" strip. The portal endpoint supplies the
    /// same ordered list of recently-active / priority followed UPs that the website shows
    /// at the top of the feed, including whether each one has an update.
    /// </summary>
    public async Task<DynamicPortal> DynamicPortalAsync(bool more, CancellationToken ct = default)
    {
        var query = more ? new Dictionary<string, string> { ["up_list_more"] = "1" } : null;
        var data = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/portal",
            query, RefererDynamic, ct).ConfigureAwait(false);
        var portal = new DynamicPortal { UpListMore = data.Bool("up_list_more") };
        foreach (var item in data.Arr("up_list"))
        {
            var u = (JsonElement?)item;
            var mid = u.Long("mid");
            if (mid <= 0) continue;
            portal.UpList.Add(new DynamicUp
            {
                Mid = mid,
                Uname = u.Str("uname"),
                Face = J.AbsUrl(u.Str("face")),
                HasUpdate = u.Bool("has_update"),
                IsReserveRecall = u.Bool("is_reserve_recall"),
            });
        }
        return portal;
    }

    /// <summary>
    /// The timeline feed omits module_dynamic for locked charging posts. Their web detail
    /// carries the price tier ("30元充电" / "30元档包月充电") in major.blocked; fill only
    /// those empty placeholders so regular items pay no extra request.
    /// </summary>
    private async Task EnrichChargingDynamicsAsync(DynamicPage page, CancellationToken ct)
    {
        var targets = page.Items.Where(i => i.Type != "blocked" && i.Badge.Contains("充电", StringComparison.Ordinal)
            && i.Text.Length == 0 && i.Images.Count == 0 && i.Video is null && i.Orig is null).ToList();
        if (targets.Count == 0) return;
        using var gate = new SemaphoreSlim(3);
        var tasks = targets.Select(async item =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var detail = await GetAsync("https://api.bilibili.com/x/polymer/web-dynamic/v1/detail",
                    new Dictionary<string, string>
                    {
                        ["id"] = item.Id,
                        ["features"] = "itemOpusStyle",
                        ["timezone_offset"] = "-480",
                    }, RefererDynamic + item.Id, ct).ConfigureAwait(false);
                var rawItem = detail.Prop("item");
                if (rawItem is null) return;
                using var wrapped = JsonDocument.Parse("{\"items\":[" + rawItem.Value.GetRawText() + "]}");
                var full = ParseDynamicPage(wrapped.RootElement).Items.FirstOrDefault();
                if (full is null || (full.Blocked is null && full.Video is null && full.Images.Count == 0 && full.Text.Length == 0)) return;
                item.Type = full.Type;
                if (full.Badge.Length > 0) item.Badge = full.Badge;
                if (full.Blocked is not null) item.Blocked = full.Blocked;
                if (full.Text.Length > 0) item.Text = full.Text;
                if (full.Video is not null) item.Video = full.Video;
                if (full.Images.Count > 0) item.Images = full.Images;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[dynamic] charging detail {item.Id} failed: {ex.Message}");
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static DynamicPage ParseDynamicPage(JsonElement data)
    {
        var page = new DynamicPage
        {
            Offset = data.Str("offset"),
            HasMore = data.Bool("has_more"),
        };

        foreach (var itEl in data.Arr("items"))
        {
            var parsed = ParseDynamicItem(itEl, 0);
            if (parsed is not null) page.Items.Add(parsed);
        }
        return page;
    }

    private static DynamicItem? ParseDynamicItem(JsonElement itEl, int depth)
    {
        var it = (JsonElement?)itEl;
        var modules = it.Prop("modules");
            var author = modules.Prop("module_author");
            var dyn = modules.Prop("module_dynamic");
            var major = dyn.Prop("major");
            var basic = it.Prop("basic");
            var type = it.Str("type");

            var item = new DynamicItem
            {
                Id = it.Str("id_str"),
                Time = author.Long("pub_ts"),
                Owner = new Owner
                {
                    Mid = author.Long("mid"),
                    Name = author.Str("name"),
                    Face = J.AbsUrl(author.Str("face")),
                },
                CommentId = basic.Str("comment_id_str"),
                CommentType = basic.Int("comment_type"),
                IsTop = type.Contains("TOP", StringComparison.Ordinal),
                PubAction = author.Str("pub_action"),
                IsOnlyFans = basic.Bool("is_only_fans"),
                Like = modules.Prop("module_stat").Prop("like").Long("count"),
                Liked = it.Bool("has_like"),
                Comment = modules.Prop("module_stat").Prop("comment").Long("count"),
                Forward = modules.Prop("module_stat").Prop("forward").Long("count"),
            };

            // 充电专属 / blocked dynamics: same placeholder card the page renders.
            var badge = author.Prop("icon_badge").Str("text");
            var tagText = modules.Prop("module_tag").Str("text");
            if (tagText.Contains("充电", StringComparison.Ordinal)) badge = tagText;
            if (badge.Length == 0 && basic.Bool("is_only_fans")) badge = "充电专属";
            item.Badge = badge;

            var blockedEl = major.Prop("blocked");
            var upowerEl = major.Prop("upower_common");
            var noneEl = major.Prop("none");

            if (blockedEl is not null)
            {
                var b = blockedEl.Value;
                var blob = b.Str("title") + b.Str("hint_message") + b.Str("text") + b.Str("sub_title");
                var charging = b.Int("blocked_type") is 3 or 4 || basic.Bool("is_only_fans") ||
                               blob.Contains("充电", StringComparison.Ordinal);
                var title = b.Str("title");
                var hint = b.Str("hint_message");
                if (hint.Length == 0) hint = b.Str("text");
                var sub = b.Str("sub_title");
                if (sub.Length > 0) hint = (hint + " · " + sub).Trim();
                var action = "";
                var jump = b.Str("jump_url");
                if (b.Prop("button") is { } button)
                {
                    action = button.Str("text");
                    jump = button.Str("jump_url");
                }

                if (charging)
                {
                    if (title.Length == 0)
                    {
                        var amount = Regex.Match(action + " " + blob, @"\d+(?:\.\d+)?\s*元").Value;
                        title = amount.Length > 0 ? "充电专属动态 · " + amount : "充电专属动态";
                    }
                    if (action.Length == 0) action = "去充电查看";
                    if (hint.Length == 0) hint = "该动态为充电专属，未开启充电时无法直接展示正文，前往原动态页可查看详情或开通充电";
                    if (item.Badge.Length == 0) item.Badge = "充电专属";
                }
                else
                {
                    if (title.Length == 0) title = "内容暂不可见";
                    if (action.Length == 0) action = "查看详情";
                    if (hint.Length == 0) hint = "前往原动态页查看详情";
                }

                item.Blocked = new DynamicBlocked
                {
                    Title = title,
                    Hint = hint,
                    Action = action,
                    Url = jump,
                    Charging = charging,
                };
                item.Type = "blocked";
            }
            else if (upowerEl is not null)
            {
                var u = upowerEl.Value;
                var title = (u.Str("title_prefix").Trim(' ', '·') + " · " + u.Str("title")).Trim(' ', '·');
                if (title.Length == 0) title = "充电专属动态";
                var hint = u.Str("sub_title");
                if (hint.Length == 0) hint = "该动态为充电专属内容，前往原动态页查看详情";
                var action = "查看详情";
                var jump = u.Str("jump_url");
                if (u.Prop("button") is { } button)
                {
                    action = button.Str("text");
                    jump = button.Str("jump_url");
                }
                if (item.Badge.Length == 0)
                {
                    item.Badge = u.Str("title_prefix").Trim(' ', '·');
                    if (item.Badge.Length == 0) item.Badge = "充电专属";
                }
                item.Blocked = new DynamicBlocked
                {
                    Title = title,
                    Hint = hint,
                    Action = action,
                    Url = jump,
                    Charging = true,
                };
                item.Type = "blocked";
            }
            else if (noneEl is not null && noneEl.Value.Str("tips").Length > 0)
            {
                var tips = noneEl.Value.Str("tips");
                var charging = basic.Bool("is_only_fans") ||
                               (tips + item.Badge).Contains("充电", StringComparison.Ordinal);
                var title = charging ? "充电专属动态" : "动态暂不可见";
                var action = charging ? "去充电查看" : "";
                if (charging && item.Badge.Length == 0) item.Badge = "充电专属";
                item.Blocked = new DynamicBlocked
                {
                    Title = title,
                    Hint = tips,
                    Action = action,
                    Charging = charging,
                };
                item.Type = "blocked";
            }

            if (item.Type != "blocked")
            {
                if (type.Contains("AV", StringComparison.Ordinal)) item.Type = "video";
                else if (type.Contains("DRAW", StringComparison.Ordinal)) item.Type = "draw";
                else if (type.Contains("FORWARD", StringComparison.Ordinal)) item.Type = "forward";
                else if (type.Contains("ARTICLE", StringComparison.Ordinal)) item.Type = "article";
                else item.Type = "text";
            }

            if (dyn.Prop("desc") is { } desc) item.Text = DynamicText(desc);
            CollectDynamicEmotes(dyn.Prop("desc"), item.Emotes);

            if (major.Prop("archive") is { } archive)
            {
                item.Video = new VideoCard
                {
                    Kind = "video",
                    Bvid = archive.Str("bvid"),
                    Title = archive.Str("title"),
                    Cover = J.AbsUrl(archive.Str("cover")),
                    Desc = archive.Str("desc"),
                    Duration = ParseDuration(archive.Str("duration_text")),
                    PlayText = archive.Prop("stat").Str("play"),
                };
                var archiveBadge = archive.Prop("badge").Str("text");
                if (archiveBadge.Contains("限时免费", StringComparison.Ordinal)) item.ArchiveBadge = archiveBadge;
                if (item.Text.Length == 0) item.Text = item.Video.Title;
            }

            if (major.Prop("draw") is { } draw)
            {
                foreach (var im in draw.Arr("items"))
                {
                    var raw = (JsonElement?)im;
                    var src = J.AbsUrl(raw.Str("src"));
                    if (src.Length > 0)
                    {
                        item.Images.Add(new DynamicImage
                        {
                            Url = src,
                            Width = raw.Int("width"),
                            Height = raw.Int("height"),
                        });
                    }
                }
            }

            if (major.Prop("opus") is { } opus)
            {
                foreach (var im in opus.Arr("pics"))
                {
                    var raw = (JsonElement?)im;
                    var src = J.AbsUrl(raw.Str("url"));
                    if (src.Length > 0)
                    {
                        item.Images.Add(new DynamicImage
                        {
                            Url = src,
                            Width = raw.Int("width"),
                            Height = raw.Int("height"),
                        });
                    }
                }
                if (item.Text.Length == 0) item.Text = DynamicText(opus.Prop("summary"));
                CollectDynamicEmotes(opus.Prop("summary"), item.Emotes);
            }

            var liveDirect = major.Prop("live");
            if (liveDirect is { ValueKind: JsonValueKind.Object })
            {
                item.Live = ReadDynamicLive(liveDirect);
            }
            else
            {
                var liveRcmd = major.Prop("live_rcmd")
                    ?? major.Prop("subscription_new").Prop("live_rcmd");
                if (liveRcmd is { ValueKind: JsonValueKind.Object } rcmd)
                {
                    var content = rcmd.Str("content");
                    if (content.Length > 0 && content.Length <= 65536)
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(content);
                            if (doc.RootElement.Prop("live_play_info") is { ValueKind: JsonValueKind.Object } info)
                                item.Live = ReadDynamicLive(info);
                        }
                        catch (JsonException)
                        {
                            // malformed live payload; leave the card empty
                        }
                    }
                }
            }
            if (item.Live is not null) item.Type = "live";

            if (dyn.Prop("additional") is { ValueKind: JsonValueKind.Object } additional
                && additional.Str("type") == "ADDITIONAL_TYPE_RESERVE"
                && additional.Prop("reserve") is { ValueKind: JsonValueKind.Object } reserve)
            {
                item.Reserve = ReadDynamicReservation(reserve);
            }

            if (it.Prop("orig") is { } orig && depth < 2)
            {
                var o = ParseDynamicItem(orig, depth + 1);
                if (o is not null)
                {
                    // A forward of a forward carries its visible content in the inner
                    // original; flatten it so the single-level repost card stays filled.
                    if (o.Text.Length == 0 && o.Images.Count == 0 && o.Video is null && o.Orig is { } inner)
                        o = inner;
                    item.Orig = o;
                }
            }

            return item;
    }

    private static string DynamicText(JsonElement? body)
    {
        if (body is null) return "";
        var text = body.Value.Str("text");
        if (text.Length > 0) return text;
        var sb = new StringBuilder();
        foreach (var raw in body.Value.Arr("rich_text_nodes"))
        {
            var node = (JsonElement?)raw;
            var part = node.Str("text");
            if (part.Length == 0) part = node.Str("orig_text");
            sb.Append(part);
        }
        return sb.ToString();
    }

    private static DynamicLive? ReadDynamicLive(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } info) return null;
        var roomId = info.Long("room_id");
        if (roomId <= 0) roomId = info.Long("id");
        if (roomId <= 0) return null;
        var watched = info.Prop("watched_show");
        var live = new DynamicLive
        {
            RoomId = roomId,
            Uid = info.Long("uid"),
            Title = info.Str("title"),
            Cover = J.AbsUrl(info.Str("cover")),
            Area = info.Str("area_name"),
            ParentArea = info.Str("parent_area_name"),
            Online = info.Long("online"),
            OnlineText = watched.Bool("switch") ? watched.Str("text_small") : "",
            LiveStatus = info.Int("live_status"),
        };
        if (live.Title.Length == 0) live.Title = info.Str("desc_first");
        if (live.OnlineText.Length == 0) live.OnlineText = watched.Str("text_large");
        if (live.Cover.Length == 0) live.Cover = J.AbsUrl(info.Str("user_cover"));
        return live;
    }

    private static void CollectDynamicEmotes(JsonElement? body, Dictionary<string, MessageEmote> into)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b) return;
        foreach (var raw in b.Arr("rich_text_nodes"))
        {
            var node = (JsonElement?)raw;
            if (!node.Str("type").Contains("EMOJI", StringComparison.Ordinal)) continue;
            if (node.Prop("emoji") is not { ValueKind: JsonValueKind.Object } emoji) continue;
            var text = emoji.Str("text");
            if (text.Length == 0) text = node.Str("text");
            if (text.Length == 0) continue;
            var url = emoji.Str("webp_url");
            if (url.Length == 0) url = emoji.Str("gif_url");
            if (url.Length == 0) url = emoji.Str("icon_url");
            url = J.AbsUrl(url);
            if (url.Length == 0) continue;
            into.TryAdd(text, new MessageEmote
            {
                Text = text,
                Url = url,
                Width = 32,
                Height = 32,
                Big = emoji.Int("size") == 2,
            });
        }
    }

    private static DynamicReservation? ReadDynamicReservation(JsonElement rv)
    {
        var button = rv.Prop("button");
        var check = button.Prop("check");
        var uncheck = button.Prop("uncheck");
        var checkedText = check.Str("text");
        if (checkedText.Length == 0) checkedText = "已预约";
        var uncheckedText = uncheck.Str("text");
        if (uncheckedText.Length == 0) uncheckedText = "预约";
        var reserve = new DynamicReservation
        {
            ReserveId = rv.Long("rid"),
            Title = rv.Str("title"),
            TimeText = rv.Prop("desc1").Str("text"),
            CountText = rv.Prop("desc2").Str("text"),
            RewardText = rv.Prop("desc3").Str("text"),
            CheckedText = checkedText,
            UncheckedText = uncheckedText,
            JumpUrl = rv.Str("jump_url"),
            Total = rv.Long("reserve_total"),
            Status = button.Int("status"),
            ButtonType = button.Int("type"),
            Ended = rv.Int("state") == -1 || uncheck.Int("disable") == 1,
        };
        if (reserve.ReserveId <= 0 && reserve.Title.Length == 0) return null;
        return reserve;
    }

    // -----------------------------------------------------------------------
    // Interactions
    // -----------------------------------------------------------------------

    public async Task DynLikeAsync(string dynId, bool up, CancellationToken ct = default)
    {
        var url = "https://api.bilibili.com/x/dynamic/feed/dyn/thumb?csrf=" +
                  GoEscape(CookieValue("bili_jct"));
        await PostJsonAsync(url, new JsonObject
        {
            ["dyn_id_str"] = dynId,
            ["up"] = up ? 1 : 2,
        }, RefererDynamic + dynId, ct).ConfigureAwait(false);
    }

    public async Task DynRepostAsync(string dynId, string content, CancellationToken ct = default)
    {
        var url = "https://api.bilibili.com/x/dynamic/feed/dyn/republish?csrf=" +
                  GoEscape(CookieValue("bili_jct"));
        await PostJsonAsync(url, new JsonObject
        {
            ["dyn_id_str"] = dynId,
            ["content"] = content,
        }, RefererDynamic + dynId, ct).ConfigureAwait(false);
    }

    /// <summary>Uploads one picture for a new dynamic (upload_bfs with biz=new_dyn).</summary>
    public Task<MessageImageUpload> DynUploadImageAsync(byte[] bytes, string fileName, string mime,
        CancellationToken ct = default)
        => UploadBfsImageAsync(bytes, fileName, mime, "new_dyn", ct);

    /// <summary>Publishes a new dynamic. Text-only posts use scene 1, picture posts use scene 2.</summary>
    public async Task<string> DynPublishAsync(string text, IReadOnlyList<MessageImageUpload> images,
        CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        text = (text ?? "").Trim();
        if (text.Length == 0 && images.Count == 0) throw new BiliException(-1, "请输入动态内容");
        if (images.Count > 9) throw new BiliException(-1, "最多选择 9 张图片");
        var contents = new JsonArray();
        if (text.Length > 0) contents.Add((JsonNode)new JsonObject { ["raw_text"] = text });
        var pics = new JsonArray();
        foreach (var img in images)
        {
            var src = WebUrl(img.Url);
            if (src is null || img.Width <= 0 || img.Height <= 0)
                throw new BiliException(-1, "图片信息无效，请重新选择");
            pics.Add((JsonNode)new JsonObject
            {
                ["img_src"] = src,
                ["img_width"] = img.Width,
                ["img_height"] = img.Height,
                ["img_size"] = img.Size,
            });
        }
        var payload = new JsonObject
        {
            ["dyn_req"] = new JsonObject
            {
                ["content"] = new JsonObject { ["contents"] = contents },
                ["scene"] = images.Count > 0 ? 2 : 1,
                ["pics"] = pics,
                ["option"] = new JsonObject(),
                ["meta"] = new JsonObject
                {
                    ["app_meta"] = new JsonObject
                    {
                        ["from"] = "create.dynamic.web",
                        ["mobi_app"] = "web",
                    },
                },
            },
        };
        // The csrf token has to sit in the query string: sending it only in the JSON body
        // makes the endpoint answer -111.
        var url = "https://api.bilibili.com/x/dynamic/feed/create/dyn?csrf=" + GoEscape(csrf);
        var data = await PostJsonDataAsync(url, payload, RefererDynamic, ct).ConfigureAwait(false);
        return data.Str("dyn_id_str");
    }

    public async Task<DynamicReserveUpdate> DynReserveAsync(string dynId, string reserveId, int curStatus,
        long total, CancellationToken ct = default)
    {
        var csrf = CookieValue("bili_jct");
        if (csrf.Length == 0) throw new BiliException(-101, "账号未登录");
        var url = "https://api.bilibili.com/x/dynamic/feed/reserve/click?csrf=" + GoEscape(csrf);
        var data = await PostJsonDataAsync(url, new JsonObject
        {
            ["reserve_id"] = reserveId,
            ["cur_btn_status"] = curStatus,
            ["dynamic_id_str"] = dynId,
            ["reserve_total"] = total,
        }, RefererDynamic + dynId, ct).ConfigureAwait(false);
        return new DynamicReserveUpdate
        {
            FinalBtnStatus = data.Int("final_btn_status"),
            ReserveUpdate = data.Long("reserve_update"),
            DescUpdate = data.Str("desc_update"),
        };
    }

    public Task DynReplyAsync(string oid, int type, string message, CancellationToken ct = default,
        Dictionary<string, long>? mentions = null)
        => DynReplyToAsync(oid, type, message, 0, 0, ct, mentions);

    public async Task DynReplyToAsync(string oid, int type, string message, long root, long parent,
        CancellationToken ct = default, Dictionary<string, long>? mentions = null)
    {
        if (type == 0) type = 11;
        var form = new Dictionary<string, string>
        {
            ["oid"] = oid,
            ["type"] = type.ToString(),
            ["message"] = message,
            ["plat"] = "1",
            ["csrf"] = CookieValue("bili_jct"),
        };
        if (root > 0)
        {
            form["root"] = root.ToString();
            form["parent"] = parent.ToString();
        }
        if (mentions is { Count: > 0 })
        {
            // The @name text alone is cosmetic to Bilibili. Without this mapping
            // the target receives no mention notification and the name is not linked.
            var map = new JsonObject();
            foreach (var mention in mentions) map[mention.Key] = mention.Value;
            form["at_name_to_mid"] = map.ToJsonString();
        }
        await PostFormAsync("https://api.bilibili.com/x/v2/reply/add", form,
            RefererMain + "/", ct).ConfigureAwait(false);
    }

    public async Task<List<DynamicReply>> DynRepliesAsync(string oid, int type, CancellationToken ct = default)
    {
        var page = await DynRepliesPageAsync(oid, type, 1, ct).ConfigureAwait(false);
        return page.Items;
    }

    public async Task<ReplyPage> DynRepliesPageAsync(string oid, int type, int pn, CancellationToken ct = default)
    {
        if (pn < 1) pn = 1;
        var offset = "";
        var result = new ReplyPage();
        for (var i = 0; i < pn; i++)
        {
            ReplyPage page;
            string next;
            try
            {
                (page, next) = await DynamicReplyOffsetPageAsync(oid, type, offset, ct).ConfigureAwait(false);
            }
            catch (BiliException ex)
            {
                if (i == 0)
                {
                    if (ex.Code == -404) return new ReplyPage();
                    throw;
                }
                return result;
            }

            if (page.Total > 0) result.Total = page.Total;
            if (!page.HasMore)
            {
                if (i == pn - 1) result = page;
                break;
            }
            if (i == pn - 1)
            {
                result = page;
                // The hot-reply cursor often reports is_end=false with a next_offset
                // even on the last page, and that offset returns no roots at all.
                // (all_count can exceed the roots returned because it also counts
                // nested replies.) Probe the next page so "load more" is only shown
                // when there is actually something to append.
                try
                {
                    var (following, _) = await DynamicReplyOffsetPageAsync(oid, type, next, ct).ConfigureAwait(false);
                    result.HasMore = following.Items.Count > 0;
                }
                catch (BiliException)
                {
                    // Keep the cursor value on a transient failure; loading more can retry.
                }
                break;
            }
            offset = next;
        }
        return result;
    }

    private async Task<(ReplyPage Page, string Next)> DynamicReplyOffsetPageAsync(string oid, int type,
        string offset, CancellationToken ct)
    {
        if (type == 0) type = 11;
        var pagination = JsonSerializer.Serialize(new Dictionary<string, string> { ["offset"] = offset },
            AppJsonContext.Default.DictionaryStringString);
        var data = await GetWbiAsync("https://api.bilibili.com/x/v2/reply/wbi/main",
            new Dictionary<string, string>
            {
                ["oid"] = oid,
                ["type"] = type.ToString(),
                ["mode"] = "3",
                ["plat"] = "1",
                ["web_location"] = "1315875",
                ["pagination_str"] = pagination,
            }, RefererMain + "/", ct).ConfigureAwait(false);

        var page = new ReplyPage { Total = data.Prop("cursor").Int("all_count") };
        foreach (var r in data.Arr("replies")) page.Items.Add(ReplyItem(r));

        var cursor = data.Prop("cursor");
        var next = cursor.Prop("pagination_reply").Str("next_offset");
        page.HasMore = !cursor.Bool("is_end") && next.Length > 0;
        return (page, next);
    }

    public async Task<List<DynamicReply>> DynReplyChildrenAsync(string oid, int type, long root, int pn,
        CancellationToken ct = default)
    {
        if (type == 0) type = 11;
        var data = await GetAsync("https://api.bilibili.com/x/v2/reply/reply",
            new Dictionary<string, string>
            {
                ["oid"] = oid,
                ["type"] = type.ToString(),
                ["root"] = root.ToString(),
                ["ps"] = "20",
                ["pn"] = pn.ToString(),
            }, RefererMain + "/", ct).ConfigureAwait(false);

        var list = new List<DynamicReply>();
        foreach (var r in data.Arr("replies")) list.Add(ReplyItem(r));
        return list;
    }

    private static DynamicReply ReplyItem(JsonElement? r)
    {
        var content = r.Prop("content");
        var outReply = new DynamicReply
        {
            Id = r.Long("rpid"),
            Mid = r.Prop("member").Long("mid"),
            Name = r.Prop("member").Str("uname"),
            Face = J.AbsUrl(r.Prop("member").Str("avatar")),
            Text = content.Str("message"),
            Time = r.Long("ctime"),
            Likes = r.Long("like"),
            Level = r.Prop("member").Prop("level_info").Int("current_level"),
            Location = r.Prop("reply_control").Str("location"),
            SubCount = r.Int("rcount"),
            JumpLinks = J.JumpLinks(content),
        };
        foreach (var p in content.Arr("pictures"))
        {
            var src = J.AbsUrl(((JsonElement?)p).Str("img_src"));
            if (src.Length > 0) outReply.Pictures.Add(src);
        }
        // Replies carry the stickers actually used in content.emote, just like messages.
        // Keep their tokens in the text and replace them with images in the comment renderer.
        if (content.Prop("emote") is { ValueKind: JsonValueKind.Object } rawEmotes)
        {
            foreach (var entry in rawEmotes.EnumerateObject())
            {
                var emote = ParseMessageEmote(entry.Value);
                if (emote is null) continue;
                var token = entry.Name.Length > 0 ? entry.Name : emote.Text;
                outReply.Emotes.TryAdd(token, emote);
            }
        }
        foreach (var sub in r.Arr("replies")) outReply.Replies.Add(ReplyItem(sub));
        return outReply;
    }
}
