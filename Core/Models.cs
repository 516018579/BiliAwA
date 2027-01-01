using System.Text.Json.Serialization;

namespace BiliAwA.Core;

// ---------------------------------------------------------------------------
// Shared DTOs. Plain mutable classes so the UI layer can bind/inspect freely.
// Serializing with JsonSerializerDefaults.Web (camelCase) reproduces BiliGo's
// wire names (roomId, liveStatus, hasMore, ...).
// ---------------------------------------------------------------------------

public sealed class Owner
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
}

public sealed class Stat
{
    public long View { get; set; }
    public long Danmaku { get; set; }
    public long Like { get; set; }
    public long Coin { get; set; }
    public long Reply { get; set; }
    public long Fav { get; set; }
}

public sealed class VideoCard
{
    public string Kind { get; set; } = "";
    public string Bvid { get; set; } = "";
    public long Aid { get; set; }
    public long Cid { get; set; }
    public long RoomId { get; set; }
    public long SeasonId { get; set; }
    public long Epid { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Desc { get; set; } = "";
    public long Duration { get; set; }
    public long Pubdate { get; set; }
    public Owner Owner { get; set; } = new();
    public Stat Stat { get; set; } = new();
    public string Badge { get; set; } = "";
    /// <summary>Opaque deletion key for a cloud history entry, e.g. archive_123 or live_456.</summary>
    public string HistoryKid { get; set; } = "";
    public string PlayText { get; set; } = "";
    public string Score { get; set; } = "";
    public string SubTitle { get; set; } = "";
    /// <summary>Bottom-right overlay on followed PGC cards: total episodes, or a movie release date.</summary>
    public string FollowLabel { get; set; } = "";
    public string Reason { get; set; } = "";
    public long Rid { get; set; }
    public string Rname { get; set; } = "";
    public long LiveStatus { get; set; }

    /// <summary>Watched seconds for history cards; -1 means finished. 0 when not history.</summary>
    public long Progress { get; set; }

    /// <summary>Rating count / tags / landscape hover image / synopsis for PGC recommendation cards.</summary>
    public long RatingCount { get; set; }
    public List<string> Tags { get; set; } = new();
    public string HoverImage { get; set; } = "";
    public string Evaluate { get; set; } = "";
}

public sealed class FeedPage
{
    public List<VideoCard> Items { get; set; } = new();
    public string Cursor { get; set; } = "";
    public bool HasMore { get; set; }
}

/// <summary>Filters for the cinema index page. SeasonType 0 means every movie/TV/documentary/variety section.</summary>
public sealed class CinemaFilter
{
    public long SeasonType { get; set; } = 2;
    public string Order { get; set; } = "3";
    public string Sort { get; set; } = "0";
    public string Area { get; set; } = "-1";
    public string StyleId { get; set; } = "-1";
    /// <summary>UI year key: -1, a year like 2026, 2015-2010, 2009-2005, 2004-2000, 90s, 80s, earlier.</summary>
    public string YearKey { get; set; } = "-1";
    public string SeasonStatus { get; set; } = "-1";
    public string SeasonVersion { get; set; } = "-1";
    public string SpokenLanguage { get; set; } = "-1";
    public string IsFinish { get; set; } = "-1";
    public string Copyright { get; set; } = "-1";
    public string SeasonMonth { get; set; } = "-1";
}

public sealed class AnimeBannerItem
{
    public long SeasonId { get; set; }
    public long Epid { get; set; }
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string BigCover { get; set; } = "";
    public string Cover { get; set; } = "";
    public string TitleLogo { get; set; } = "";
}

public sealed class AnimeIndexValue
{
    public string Keyword { get; set; } = "-1";
    public string Name { get; set; } = "";
}

public sealed class AnimeIndexRow
{
    public string Name { get; set; } = "";
    public string Field { get; set; } = "";
    public AnimeIndexValue All { get; set; } = new();
    public List<AnimeIndexValue> Values { get; set; } = new();
}

public sealed class AnimeFollowItem
{
    public long SeasonId { get; set; }
    public long Epid { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string SubTitle { get; set; } = "";
    public string IndexShow { get; set; } = "";
    public int ProgressPercent { get; set; }
    public long SeasonType { get; set; }
    public string Link { get; set; } = "";
}

/// <summary>One entry of the account's followed seasons page (space.bilibili.com/.../bangumi).</summary>
public sealed class PgcFollowItem
{
    public long SeasonId { get; set; }
    public long SeasonType { get; set; }
    public int FollowStatus { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Cover { get; set; } = "";
    public string SeasonTypeName { get; set; } = "";
    public string Area { get; set; } = "";
    public string NewEpShow { get; set; } = "";
    public string Progress { get; set; } = "";
    public string BadgeText { get; set; } = "";
    public string BadgeImage { get; set; } = "";
    public string BadgeColor { get; set; } = "";
    public bool BothFollow { get; set; }
}

public sealed class PgcFollowPage
{
    public int Total { get; set; }
    public List<PgcFollowItem> Items { get; set; } = new();
}

/// <summary>The logged-in anime home page (bilibili.com/anime): banners, index shortcuts, charts and feed.</summary>
public sealed class AnimeHome
{
    public List<AnimeBannerItem> Banners { get; set; } = new();
    public List<AnimeIndexRow> IndexRows { get; set; } = new();
    public string FollowTitle { get; set; } = "正在追";
    public string FollowMoreTitle { get; set; } = "";
    public string FollowUrl { get; set; } = "";
    public List<AnimeFollowItem> Follow { get; set; } = new();
    public string RankTitle { get; set; } = "番剧热播榜";
    public List<VideoCard> Rank { get; set; } = new();
    public string HotTitle { get; set; } = "新热推荐";
    public List<VideoCard> Hot { get; set; } = new();
    public string FeedTitle { get; set; } = "猜你喜欢";
    public string FeedCursor { get; set; } = "";
    public bool FeedHasMore { get; set; }
    public List<VideoCard> Feed { get; set; } = new();
}

public sealed class Quality
{
    public long Qn { get; set; }
    public string Desc { get; set; } = "";
    public long Width { get; set; }
    public long Height { get; set; }
    public string Codecs { get; set; } = "";
}

public sealed class ViewPoint
{
    public long From { get; set; }
    public long To { get; set; }
    public long Type { get; set; }
    public string Content { get; set; } = "";
}

/// <summary>
/// One official subtitle track of a video part. The URL is a signed CDN link
/// that returns the cue list as JSON; the page fetches it when the track is selected.
/// </summary>
public sealed class SubtitleTrack
{
    public long Id { get; set; }
    public string Lan { get; set; } = "";
    public string LanDoc { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>0 = 人工上传, 1 = AI 生成 (AI 字幕).</summary>
    public int Type { get; set; }
    public int AiType { get; set; }
}

public sealed class HighEnergy
{
    public double StepSec { get; set; }
    public double MaxTime { get; set; }
    public List<double> Values { get; set; } = new();
}

public sealed class VideoDetail
{
    public string Bvid { get; set; } = "";
    public long Aid { get; set; }
    public long Cid { get; set; }
    public string Title { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Cover { get; set; } = "";
    public long Pubdate { get; set; }
    /// <summary>Bilibili zone id; the automatic super-resolution model uses it.</summary>
    public long Tid { get; set; }
    public string Tname { get; set; } = "";
    /// <summary>Looks like animation (zone or tags); picks Anime4K for the automatic model.</summary>
    public bool IsAnime { get; set; }
    public Owner Owner { get; set; } = new();
    public Stat Stat { get; set; } = new();
    public List<VideoPage> Pages { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    /// <summary>UGC collection (合集) this video belongs to, when the detail API provides one.</summary>
    public VideoCollection? Collection { get; set; }
    /// <summary>True for an exclusive 充电 (upower) video.</summary>
    public bool IsUpowerExclusive { get; set; }
    /// <summary>True when the signed-in account has already unlocked the exclusive video.</summary>
    public bool IsUpowerPlay { get; set; }
    /// <summary>Paywall card details for an exclusive video the account cannot watch yet.</summary>
    public VideoChargeInfo? Charge { get; set; }
}

/// <summary>The elec/show card shown when an exclusive charging video is locked.</summary>
public sealed class VideoChargeInfo
{
    /// <summary>Full sentence from the API, e.g. 该视频为「晚夏小梦包月会员」专属视频.</summary>
    public string Title { get; set; } = "";
    /// <summary>The price/tier hint, e.g. 开通「18元档包月充电」即可观看.</summary>
    public string SubTitle { get; set; } = "";
    public string ButtonText { get; set; } = "去开通";
    public string PaywallUrl { get; set; } = "";
    public string Intro { get; set; } = "";
}

/// <summary>The signed-in account's actions on one archive. It is unrelated to
/// the public counters in <see cref="Stat"/>.</summary>
public sealed class VideoEngagement
{
    public bool Liked { get; set; }
    /// <summary>Coins already given to this archive, 0–2.</summary>
    public int Coined { get; set; }
    public bool Favorited { get; set; }
}

/// <summary>Per-action outcome reported by Bilibili's native web "triple" endpoint
/// (like + up to two coins + favorite into the default folder).</summary>
public sealed class VideoTripleResult
{
    public bool Liked { get; set; }
    public bool Coined { get; set; }
    public bool Favorited { get; set; }
    /// <summary>Coin count requested by the service for this triple (normally 2).</summary>
    public int Multiply { get; set; }
}

public sealed class VideoCollection
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Intro { get; set; } = "";
    public long Mid { get; set; }
    public long View { get; set; }
    public long EpCount { get; set; }
    public List<VideoCollectionEpisode> Episodes { get; set; } = new();
}

public sealed class VideoCollectionEpisode
{
    public long Id { get; set; }
    public long Aid { get; set; }
    public long Cid { get; set; }
    public string Bvid { get; set; } = "";
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string SectionTitle { get; set; } = "";
    public long Duration { get; set; }
}

public sealed class VideoPage
{
    public long Cid { get; set; }
    public int Page { get; set; }
    public string Part { get; set; } = "";
    public long Duration { get; set; }
}

/// <summary>A PGC (番剧/电影/国创/纪录片…) season returned by pgc/view/web/season.</summary>
public sealed class PgcSeason
{
    public long SeasonId { get; set; }
    public long MediaId { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Subtitle { get; set; } = "";
    /// <summary>API "type" field (licensing type); kept for reference.</summary>
    public int Type { get; set; }
    /// <summary>Content category: 1番剧 2电影 3纪录片 4国创 5电视剧 7综艺.</summary>
    public int ShowSeasonType { get; set; }
    public double Score { get; set; }
    public long RatingCount { get; set; }
    public long Pubdate { get; set; }
    public Owner Owner { get; set; } = new();
    public long Follower { get; set; }
    public Stat Stat { get; set; } = new();
    public bool Followed { get; set; }
    public string NewEpDesc { get; set; } = "";
    public List<PgcEpisode> Episodes { get; set; } = new();
    public List<PgcEpisodeSection> Sections { get; set; } = new();

    /// <summary>Main episodes first, then the extras/预告 sections, in display order.</summary>
    public List<PgcEpisode> AllEpisodes()
    {
        var all = new List<PgcEpisode>(Episodes);
        foreach (var section in Sections) all.AddRange(section.Episodes);
        return all;
    }

    /// <summary>Like the web player, anime categories use 追番 while other series use 追剧.</summary>
    public bool IsAnimeType => ShowSeasonType is 1 or 4;

    public string FollowVerb => ShowSeasonType == 2 ? "想看" : IsAnimeType ? "追番" : "追剧";
}

public sealed class PgcEpisode
{
    public long EpId { get; set; }
    public long Aid { get; set; }
    public string Bvid { get; set; } = "";
    public long Cid { get; set; }
    public string Title { get; set; } = "";
    public string LongTitle { get; set; } = "";
    public string ShowTitle { get; set; } = "";
    public string Cover { get; set; } = "";
    /// <summary>Episode length in milliseconds.</summary>
    public long Duration { get; set; }
    public long Pubdate { get; set; }
    public string Badge { get; set; } = "";
    public int Status { get; set; }
    public int SectionType { get; set; }
    public string DisplayTitle => !string.IsNullOrWhiteSpace(ShowTitle)
        ? ShowTitle
        : !string.IsNullOrWhiteSpace(LongTitle)
            ? (string.IsNullOrWhiteSpace(Title) ? LongTitle : Title + " " + LongTitle)
            : Title;
}

public sealed class PgcEpisodeSection
{
    public string Title { get; set; } = "";
    public List<PgcEpisode> Episodes { get; set; } = new();
}

public sealed class Danmaku
{
    public double Time { get; set; }
    public int Mode { get; set; }
    public int Size { get; set; }
    public uint Color { get; set; }
    public string Text { get; set; } = "";
    public long Uid { get; set; }
}

public sealed class LiveRoom
{
    public long RoomId { get; set; }
    public long ShortId { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Keyframe { get; set; } = "";
    public long Online { get; set; }
    /// <summary>Watched/viewer count shown in the room's 「看过」 slot (watched_show.num).</summary>
    public long Watched { get; set; }
    public int LiveStatus { get; set; }
    /// <summary>Unix time (seconds) the current stream went live; 0 when unknown.</summary>
    public long LiveStart { get; set; }
    public string AreaName { get; set; } = "";
    /// <summary>动漫/游戏等一级分区 id (parent_area_id), needed by live super-chat APIs.</summary>
    public long ParentAreaId { get; set; }
    /// <summary>直播分区 id (area_id), needed by live super-chat APIs.</summary>
    public long AreaId { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public long Uid { get; set; }
    public long Attention { get; set; }
    public string Format { get; set; } = "";
    public string LiveUrl { get; set; } = "";
    /// <summary>All host candidates returned for the chosen live stream (first is primary).</summary>
    public List<string> LiveUrls { get; set; } = new();
    /// <summary>Quality actually returned by the playurl API (may differ from the request).</summary>
    public long Qn { get; set; }
    public List<Quality> Qualities { get; set; } = new();
}

/// <summary>One price tier of a live room's 「醒目留言」 product (av/v1/SuperChat/config).</summary>
public sealed class SuperChatTier
{
    public long Id { get; set; }
    public int Level { get; set; }
    /// <summary>Price in yuan (one 电池 = ¥0.1, so pay_gold = Price * 1000).</summary>
    public long Price { get; set; }
    public int Second { get; set; }
    /// <summary>Maximum message length in characters.</summary>
    public int Limit { get; set; } = 40;
    public string HeadColor { get; set; } = "#EDF5FF";
    public string BodyColor { get; set; } = "#2A60B2";
    public string PriceColor { get; set; } = "#7497CD";
}

/// <summary>The room's super-chat (醒目留言) product and its available price tiers.</summary>
public sealed class SuperChatConfig
{
    public string Title { get; set; } = "发送醒目留言";
    public string Placeholder { get; set; } = "通过醒目留言传递自己的心意吧！";
    public string ButtonText { get; set; } = "购买并发送";
    public string GiftName { get; set; } = "醒目留言";
    public long GoodsId { get; set; } = 12;
    /// <summary>Battery-to-yuan scale; 1000 means one yuan costs 1000 电池-equivalent gold units.</summary>
    public long Rate { get; set; } = 1000;
    public bool Limited { get; set; }
    public string LimitedTip { get; set; } = "";
    public List<SuperChatTier> Tiers { get; set; } = new();
}

/// <summary>Outcome of a manual super-chat order. Ok covers both immediate delivery and review.</summary>
public sealed class SuperChatOrderResult
{
    public bool Ok { get; set; }
    public long OrderId { get; set; }
    public int Status { get; set; }
    public string Message { get; set; } = "";
}

public sealed class Comment
{
    public long Rpid { get; set; }
    /// <summary>Author's uid, used when inserting an @ mention into a comment or reply.</summary>
    public long Mid { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>Inline pictures attached to the comment (content.pictures[].img_src).</summary>
    public List<string> Pictures { get; set; } = new();
    public long Like { get; set; }
    public long Count { get; set; }
    public long Ctime { get; set; }
    /// <summary>Pinned by the uploader (reply_control.is_up_top).</summary>
    public bool IsPinned { get; set; }
    /// <summary>Collapsed line count for pinned comments (reply_control.max_line).</summary>
    public int MaxLine { get; set; } = 6;
    /// <summary>Highlighted URL substitutions returned in content.jump_url (key = raw URL).</summary>
    public Dictionary<string, CommentJumpLink> JumpLinks { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Inline emoji returned in content.emote: bracketed token -> image.</summary>
    public Dictionary<string, MessageEmote> Emotes { get; set; } = new(StringComparer.Ordinal);
}

public sealed class CommentJumpLink
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string PrefixIcon { get; set; } = "";
}

public sealed class CommentPage
{
    public List<Comment> Items { get; set; } = new();
    public bool HasMore { get; set; }
    public long Next { get; set; }
    public long Total { get; set; }
    /// <summary>Cursor for the next page of the reply/wbi/main feed (PGC episodes).</summary>
    public string NextCursor { get; set; } = "";
}

public sealed class DynamicBlocked
{
    public string Title { get; set; } = "";
    public string Hint { get; set; } = "";
    public string Action { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Charging { get; set; }
}

public sealed class DynamicImage
{
    public string Url { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class DynamicItem
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public long Time { get; set; }
    public Owner Owner { get; set; } = new();
    public string Text { get; set; } = "";
    public List<DynamicImage> Images { get; set; } = new();
    /// <summary>Inline emoji tokens from rich_text_nodes, keyed by their bracketed text.</summary>
    public Dictionary<string, MessageEmote> Emotes { get; set; } = new(StringComparer.Ordinal);
    public VideoCard? Video { get; set; }
    public DynamicLive? Live { get; set; }
    public DynamicReservation? Reserve { get; set; }
    public DynamicItem? Orig { get; set; }
    public long Forward { get; set; }
    public long Comment { get; set; }
    public string CommentId { get; set; } = "";
    public int CommentType { get; set; }
    public long Like { get; set; }
    public bool Liked { get; set; }
    public bool IsTop { get; set; }
    public string Badge { get; set; } = "";
    /// <summary>视频卡片的“限时免费”角标（module_dynamic.major.archive.badge.text）。</summary>
    public string ArchiveBadge { get; set; } = "";
    /// <summary>module_author.pub_action，例如“投稿了直播回放”。</summary>
    public string PubAction { get; set; } = "";
    /// <summary>充电专属动态（basic.is_only_fans）；已开通充电的内容仍会带上该标记。</summary>
    public bool IsOnlyFans { get; set; }
    public DynamicBlocked? Blocked { get; set; }
}

public sealed class DynamicLive
{
    public long RoomId { get; set; }
    public long Uid { get; set; }
    public string Title { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Area { get; set; } = "";
    public string ParentArea { get; set; } = "";
    public string OnlineText { get; set; } = "";
    public long Online { get; set; }
    public int LiveStatus { get; set; }
}

public sealed class DynamicReservation
{
    public long ReserveId { get; set; }
    public string Title { get; set; } = "";
    public string TimeText { get; set; } = "";
    public string CountText { get; set; } = "";
    public string RewardText { get; set; } = "";
    public string CheckedText { get; set; } = "已预约";
    public string UncheckedText { get; set; } = "预约";
    public string JumpUrl { get; set; } = "";
    public long Total { get; set; }
    public int Status { get; set; }
    public int ButtonType { get; set; }
    public bool Ended { get; set; }
    public bool Checked => ButtonType > 0 && Status == ButtonType;
    public string ActionText => Ended ? "已结束" : Checked ? CheckedText : UncheckedText;
}

public sealed class DynamicReserveUpdate
{
    public int FinalBtnStatus { get; set; }
    public long ReserveUpdate { get; set; }
    public string DescUpdate { get; set; } = "";
}

public sealed class DynamicReply
{
    public long Id { get; set; }
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
    public string Text { get; set; } = "";
    public long Time { get; set; }
    public long Likes { get; set; }
    public int Level { get; set; }
    public string Location { get; set; } = "";
    public List<string> Pictures { get; set; } = new();
    /// <summary>Inline stickers returned in content.emote: bracketed token -> image.</summary>
    public Dictionary<string, MessageEmote> Emotes { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Highlighted URL substitutions returned in content.jump_url (key = raw URL).</summary>
    public Dictionary<string, CommentJumpLink> JumpLinks { get; set; } = new(StringComparer.Ordinal);
    public int SubCount { get; set; }
    public List<DynamicReply> Replies { get; set; } = new();
}

public sealed class ReplyPage
{
    public List<DynamicReply> Items { get; set; } = new();
    public int Total { get; set; }
    public bool HasMore { get; set; }
}

public sealed class DynamicPage
{
    public List<DynamicItem> Items { get; set; } = new();
    public string Offset { get; set; } = "";
    public bool HasMore { get; set; }
}

public sealed class Channel
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Cover { get; set; } = "";
    public long Count { get; set; }
}

public sealed class MessageSession
{
    public long Id { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public string LastMsg { get; set; } = "";
    public long Timestamp { get; set; }
    public long Unread { get; set; }
    /// <summary>Newest server sequence known for this conversation (max_seqno).</summary>
    public long Seq { get; set; }
    public bool LastMine { get; set; }
    public bool LastRevoked { get; set; }
    public bool AutoReply { get; set; }
}

public sealed class ChatMessage
{
    public long Id { get; set; }
    public long SenderId { get; set; }
    public bool Mine { get; set; }
    public string Content { get; set; } = "";
    public long Timestamp { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public int Type { get; set; } = 1;
    public string ImageUrl { get; set; } = "";
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string ActionLabel { get; set; } = "";
    public string ActionUrl { get; set; } = "";
    public List<NoticeAction> Actions { get; set; } = new();
    public List<MessageCardRow> Details { get; set; } = new();
    public MessageCard? Card { get; set; }
    public Dictionary<string, MessageEmote> Emotes { get; set; } = new();
    public bool Revoked { get; set; }
    public bool AutoReply { get; set; }
    public bool Failed { get; set; }
    public long Seqno { get; set; }
    public bool HasText => Content.Length > 0;
}

public sealed class MessageEmote
{
    public string Text { get; set; } = "";
    public string Url { get; set; } = "";
    public int Width { get; set; } = 30;
    public int Height { get; set; } = 30;
    public bool IsText { get; set; }
    public bool Big { get; set; }
}

public sealed class MessageEmotePack
{
    public long Id { get; set; }
    public string Name { get; set; } = "表情";
    public List<MessageEmote> Items { get; set; } = new();
}

public sealed class MessageCardRow
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class NoticeAction
{
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Primary { get; set; }
}

public sealed class MessageCard
{
    public string Title { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Url { get; set; } = "";
    public string Action { get; set; } = "";
    public List<MessageCardRow> Rows { get; set; } = new();
    public string Tone { get; set; } = "";
}

public sealed class MessageImageUpload
{
    public string Url { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string ImageType { get; set; } = "";
    public double Size { get; set; }
}

public sealed class NoticeUser
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
}

public sealed class MessageNotice
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public List<NoticeUser> Users { get; set; } = new();
    public int More { get; set; }
    public long Time { get; set; }
    public string Verb { get; set; } = "";
    public string Content { get; set; } = "";
    public string Quote { get; set; } = "";
    public string Title { get; set; } = "";
    public string Image { get; set; } = "";
    public string Url { get; set; } = "";
    public string Cover { get; set; } = "";
}

public sealed class MessageNoticePage
{
    public List<MessageNotice> Items { get; set; } = new();
    public long CursorId { get; set; }
    public long CursorTime { get; set; }
    public bool HasMore { get; set; }
}

public sealed class MessageUnreadSummary
{
    public long Reply { get; set; }
    public long At { get; set; }
    public long Like { get; set; }
    public long System { get; set; }
    public long Chat { get; set; }
}

public sealed class SearchResult
{
    public List<VideoCard> Items { get; set; } = new();
    public int Page { get; set; }
    public bool HasMore { get; set; }
    public long Total { get; set; }
}

public sealed class SearchCounts
{
    public long Total { get; set; }
    public long Video { get; set; }
    public long Media { get; set; }
    public long Bangumi { get; set; }
    public long Live { get; set; }
    public long Article { get; set; }
    public long User { get; set; }
}

public sealed class SearchMediaEp
{
    public string Title { get; set; } = "";
    public string LongName { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Vip { get; set; }
}

public sealed class SearchMedia
{
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string OrgTitle { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Badge { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Styles { get; set; } = "";
    public string Areas { get; set; } = "";
    public string IndexShow { get; set; } = "";
    public long PubTime { get; set; }
    public string Score { get; set; } = "";
    public long ScoreUsers { get; set; }
    public List<string> Badges { get; set; } = new();
    public long SeasonId { get; set; }
    public long Eps { get; set; }
    // Go keeps ep_size as int64; SeasonType is a season_type id, not a small enum.
    public string Url { get; set; } = "";
    public string ButtonText { get; set; } = "";
    public long SeasonType { get; set; }
    public List<SearchMediaEp> EpsList { get; set; } = new();
}

public sealed class SearchAll
{
    public SearchCounts Counts { get; set; } = new();
    public List<SearchMedia> Medias { get; set; } = new();
    public List<UserCard> Users { get; set; } = new();
    public List<VideoCard> Videos { get; set; } = new();
    public int Page { get; set; }
    public bool HasMore { get; set; }
}

public sealed class User
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
    public int Level { get; set; }
    public bool Vip { get; set; }
    public long Coins { get; set; }
    public bool Dynamic { get; set; }
    public long Follower { get; set; }
    public long Following { get; set; }
    public string Sign { get; set; } = "";
}

public sealed class UserCard
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
    public string Sign { get; set; } = "";
    public long Fans { get; set; }
    public long Videos { get; set; }
    public int Level { get; set; }
}

public sealed class QRCode
{
    public string Url { get; set; } = "";
    public string Key { get; set; } = "";
}

public sealed class QRState
{
    public string State { get; set; } = "";
    public User? User { get; set; }
}

public sealed class WeeklyIssue
{
    public int Number { get; set; }
    public string Subject { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class FavFolder
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public long Count { get; set; }
    /// <summary>Play count of a subscribed collection; 0 for ordinary folders.</summary>
    public long View { get; set; }
    /// <summary>Creation time (Unix seconds) of a folder created by the account; 0 when unavailable.</summary>
    public long Created { get; set; }
    public string Cover { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string OwnerFace { get; set; } = "";
    /// <summary>True for the account's built-in default favorite folder (API attr == 0).</summary>
    public bool IsDefault { get; set; }
    /// <summary>True for a subscribed UGC collection (API type == 21).</summary>
    public bool IsCollection { get; set; }
    /// <summary>Folder description shown on the favorites page.</summary>
    public string Intro { get; set; } = "";
    /// <summary>True when the folder is private (API attr &amp; 1).</summary>
    public bool IsPrivate { get; set; }
    /// <summary>When the folder list was queried for a video: whether that video is in this folder.</summary>
    public bool Selected { get; set; }
}

public sealed class Following
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
    public string Sign { get; set; } = "";
    public int Level { get; set; }
    /// <summary>关注分组 id（-10 为特别关注，正数为自定义分组）。仅接口返回分组信息时填充。</summary>
    public List<long> TagIds { get; set; } = new();
}

public sealed class FollowingPage
{
    public List<Following> Items { get; set; } = new();
    public bool HasMore { get; set; }
    public long Total { get; set; }
}

/// <summary>Bilibili follow relation group entry (/x/relation/tags).</summary>
public sealed class RelationGroup
{
    public long TagId { get; set; }
    public string Name { get; set; } = "";
    public string Tip { get; set; } = "";
    public int Count { get; set; }
    public bool IsSpecial => TagId == -10;
    public bool IsDefault => TagId == 0;
    public bool IsCustom => TagId > 0;
}

/// <summary>Official dynamic portal's "我的关注" item (up_list).</summary>
public sealed class DynamicUp
{
    public long Mid { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    /// <summary>The followed UP has a newer dynamic since the last visit.</summary>
    public bool HasUpdate { get; set; }
    /// <summary>特别关注 / 优先关注 (is_reserve_recall).</summary>
    public bool IsReserveRecall { get; set; }
}

public sealed class DynamicPortal
{
    public List<DynamicUp> UpList { get; set; } = new();
    public bool UpListMore { get; set; }
}

public sealed class SpaceCollection
{
    public long Id { get; set; }
    public bool IsSeries { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Cover { get; set; } = "";
    public long Count { get; set; }
}

public sealed class SpaceCollectionPage
{
    public List<SpaceCollection> Items { get; set; } = new();
    public long Total { get; set; }
    public bool HasMore { get; set; }
}

public sealed class HotWord
{
    public string Keyword { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
}

public sealed class LiveFollow
{
    public long Uid { get; set; }
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public long RoomId { get; set; }
    public string Title { get; set; } = "";
    public string Area { get; set; } = "";
    public string Parent { get; set; } = "";
    public long Online { get; set; }
    public bool Stopped { get; set; }
}

public sealed class LiveArea
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class LiveAreaGroup
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public List<LiveArea> List { get; set; } = new();
}

public sealed class LiveMsg
{
    public string Kind { get; set; } = "";
    /// <summary>Room whose chat connection produced this message (filters multi-room broadcasts).</summary>
    public long RoomId { get; set; }
    /// <summary>Danmaku layout: 1 scrolling, 4 bottom-fixed, 5 top-fixed (DANMU_MSG info[0][1]).</summary>
    public int Mode { get; set; } = 1;
    /// <summary>Sender's requested glyph size; the overlay scales it against the configured live font size.</summary>
    public int FontSize { get; set; } = 25;
    /// <summary>24-bit RGB text color from the live chat server.</summary>
    public uint Color { get; set; } = 0xFFFFFF;
    public string Id { get; set; } = "";
    public string Uname { get; set; } = "";
    public string Face { get; set; } = "";
    public long Uid { get; set; }
    public string Text { get; set; } = "";
    public string Medal { get; set; } = "";
    public int Level { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsVip { get; set; }
    public long Price { get; set; }
    public long Time { get; set; }
    /// <summary>Official Super Chat colors (SUPER_CHAT_MESSAGE); empty = derive from the price tier.</summary>
    public string ScHeadColor { get; set; } = "";
    public string ScBodyColor { get; set; } = "";
    public string ScPriceColor { get; set; } = "";
    public string ScTextColor { get; set; } = "";
    public long Online { get; set; }
    /// <summary>Set for lottery-start / lottery-end / lottery-award frames.</summary>
    public LiveLottery? Lottery { get; set; }
    public LiveEmote? Sticker { get; set; }
    public Dictionary<string, LiveEmote> Emotes { get; set; } = new();
}

public sealed class LiveLotteryWinner
{
    public long Uid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
}

/// <summary>An ANCHOR_LOT (天选时刻 / 天选福袋) event in a live room.</summary>
public sealed class LiveLottery
{
    public long Id { get; set; }
    public long RoomId { get; set; }
    public string AwardName { get; set; } = "";
    public int AwardNum { get; set; }
    public string AwardImage { get; set; } = "";
    public string AssetIcon { get; set; } = "";
    public string RequireText { get; set; } = "";
    public int RequireType { get; set; }
    public long RequireValue { get; set; }
    public string Danmu { get; set; } = "";
    /// <summary>0 = 弹幕, 1 = 投喂礼物, 2 = 游戏任务（official join_type）。</summary>
    public int JoinType { get; set; }
    /// <summary>0 = 文字弹幕, 1 = 表情弹幕（official danmu_type）。</summary>
    public int DanmuType { get; set; }
    public string JoinTypeText { get; set; } = "";
    /// <summary>Text conditions from danmu_new[].danmu; falls back to <see cref="Danmu"/>.</summary>
    public List<string> DanmuTexts { get; set; } = new();
    /// <summary>Emoji-danmu image from danmu_new[0].danmu_view.</summary>
    public string DanmuView { get; set; } = "";
    public string GiftName { get; set; } = "";
    public int GiftNum { get; set; }
    public long GiftId { get; set; }
    public long GiftPrice { get; set; }
    /// <summary>UTC draw time; <see cref="default"/> when the payload carries no deadline.</summary>
    public DateTimeOffset EndsAt { get; set; }
    public bool Ended { get; set; }
    public bool Awarded { get; set; }
    /// <summary>Anchor/Check for a signed-in request: this account already joined (status == 2).</summary>
    public bool Joined { get; set; }
    public List<LiveLotteryWinner> Winners { get; set; } = new();
    public bool HasDeadline => EndsAt != default;
}

public sealed class LiveEmote
{
    public string Text { get; set; } = "";
    public string Url { get; set; } = "";
    public int Width { get; set; } = 24;
    public int Height { get; set; } = 24;
}

public sealed class Storyboard
{
    public long XLen { get; set; }
    public long YLen { get; set; }
    public long XSize { get; set; }
    public long YSize { get; set; }
    public List<string> Images { get; set; } = new();
    public List<long> Index { get; set; } = new();
}

public sealed class CDNNode
{
    public string Key { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Label { get; set; } = "";
    public string Host { get; set; } = "";
    public string Region { get; set; } = "";
}

public sealed class CDNResult
{
    public string Key { get; set; } = "";
    public bool Ok { get; set; }
    public long Latency { get; set; }
    public double Speed { get; set; }
    public long Bytes { get; set; }
    public string Error { get; set; } = "";
}

public sealed class PlayResult
{
    public string Kind { get; set; } = "";
    public string Url { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public long Qn { get; set; }
    public double Duration { get; set; }
    public List<Quality> Qualities { get; set; } = new();
    public string Cdn { get; set; } = "";
    /// <summary>Real CDN host of the resolved media URL (the page only sees the loopback proxy).</summary>
    public string CdnHost { get; set; } = "";
}

public sealed class AuthStatus
{
    public bool LoggedIn { get; set; }
    public User? User { get; set; }
}

// ---------------------------------------------------------------------------
// playurl payloads
// ---------------------------------------------------------------------------

public sealed class DashStream
{
    public long Id { get; set; }
    public string BaseUrl { get; set; } = "";
    public List<string> BackupUrl { get; set; } = new();
    public long Bandwidth { get; set; }
    public string Codecs { get; set; } = "";
    public long Width { get; set; }
    public long Height { get; set; }
    public string FrameRate { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string InitRange { get; set; } = "";
    public string IndexRange { get; set; } = "";
    public long StartWithSap { get; set; }
    public long Codecid { get; set; }
}

public sealed class DashInfo
{
    public double Duration { get; set; }
    public List<DashStream> Video { get; set; } = new();
    public List<DashStream> Audio { get; set; } = new();
}

public sealed class PlayUrlData
{
    [JsonPropertyName("durl")]
    public List<string> Durl { get; set; } = new();
    public DashInfo? Dash { get; set; }
    /// <summary>Stream container reported by playurl ("mp4", "flv", "DASH"…); durl replies need it to pick a player.</summary>
    public string Format { get; set; } = "";
    public long Qn { get; set; }
    public double Duration { get; set; }
    public List<Quality> Qualities { get; set; } = new();
    public List<string> SupportFormats { get; set; } = new();

    /// <summary>Durl entries carry their byte size upstream; kept for parity with BiliGo.</summary>
    [JsonIgnore]
    public List<long> DurlSize { get; set; } = new();
}
