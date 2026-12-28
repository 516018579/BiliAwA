using System.Collections.Generic;
using System.Text.Json.Serialization;
using BiliAwA.Core;

namespace BiliAwA.UI;

// Wire shapes for the JSON messages the native shell posts into the embedded player.
// Player/player.js reads these camelCase fields, so every DTO mirrors that contract and is
// serialized through PlayerJsonContext. Anonymous types cannot be serialized under
// NativeAOT (their converter instantiations are created at runtime and have no native code).

internal sealed class PlayerLoadMessage
{
    public string Type { get; set; } = "load";
    public PlayerPayloadDto Payload { get; set; } = new();
}

internal sealed class PlayerPayloadDto
{
    public string Kind { get; set; } = "dash";
    public string CdnNode { get; set; } = "";
    public string CdnHost { get; set; } = "";
    public PlayerCdnDto Cdn { get; set; } = new();
    public string Bvid { get; set; } = "";
    public int Page { get; set; } = 1;
    public long Aid { get; set; }
    /// <summary>Animation-like video; the automatic super-resolution model then uses Anime4K.</summary>
    public bool Anime { get; set; }
    public string Url { get; set; } = "";
    public string? AudioUrl { get; set; }
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Poster { get; set; } = "";
    public double Duration { get; set; }
    public double StartTime { get; set; }
    public long CurrentQn { get; set; }
    public List<QualityDto> Qualities { get; set; } = new();
    public List<ChapterDto> Chapters { get; set; } = new();
    public List<SponsorSegmentDto> Sponsors { get; set; } = new();
    public HeatDto? Heat { get; set; }
    public StoryboardDto? Storyboard { get; set; }
    public List<DanmakuDto> Danmaku { get; set; } = new();
    public List<SubtitleDto> Subtitles { get; set; } = new();
    public PlayerSettingsDto Settings { get; set; } = new();
}

internal sealed class PlayerCdnDto
{
    public string CurrentKey { get; set; } = "auto";
    public List<CdnNodeDto> Nodes { get; set; } = new();
    public List<CdnResultDto> Results { get; set; } = new();
}

internal sealed class CdnNodeDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Host { get; set; } = "";
    public string Region { get; set; } = "";
}

internal sealed class CdnResultDto
{
    public string Key { get; set; } = "";
    public bool Ok { get; set; }
    public double Speed { get; set; }
    public long Latency { get; set; }
    public string Error { get; set; } = "";
}

internal sealed class QualityDto
{
    public long Qn { get; set; }
    public string Desc { get; set; } = "";
}

internal sealed class ChapterDto
{
    public long From { get; set; }
    public long To { get; set; }
    public long Type { get; set; }
    public string Content { get; set; } = "";
}

internal sealed class SponsorSegmentDto
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Category { get; set; } = "";
}

internal sealed class HeatDto
{
    public double StepSec { get; set; }
    public double MaxTime { get; set; }
    public List<double> Values { get; set; } = new();
}

internal sealed class StoryboardDto
{
    public long XLen { get; set; }
    public long YLen { get; set; }
    public long XSize { get; set; }
    public long YSize { get; set; }
    public List<string> Images { get; set; } = new();
    public List<long> Index { get; set; } = new();
}

internal sealed class DanmakuDto
{
    public double Time { get; set; }
    public int Mode { get; set; }
    public int Size { get; set; }
    public uint Color { get; set; }
    public string Text { get; set; } = "";
}

internal sealed class SubtitleDto
{
    public string Lan { get; set; } = "";
    public string LanDoc { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Ai { get; set; }
}

internal sealed class PlayerSettingsDto
{
    public double Volume { get; set; }
    public double Speed { get; set; } = 1;
    public bool AutoPlay { get; set; }
    public bool SkipOpEd { get; set; }
    public bool RememberTime { get; set; }
    public bool RoundedCorners { get; set; }
    public bool Mirror { get; set; }
    public bool LoopSingle { get; set; }
    public bool LoopList { get; set; }
    public string PlayMode { get; set; } = "";
    public bool Motion { get; set; }
    public string AspectRatio { get; set; } = "";
    public string PlayStrategy { get; set; } = "";
    public string VolumeBalance { get; set; } = "";
    public string SuperResolution { get; set; } = "off";
    public string SuperResolutionModel { get; set; } = "auto";
    public int SuperResolutionScale { get; set; } = 2;
    public string FrameInterpolation { get; set; } = "off";
    public int FrameInterpolationFps { get; set; } = 120;
    public bool Hdr { get; set; }
    public PlayerDanmakuDto Danmaku { get; set; } = new();
    public PlayerAssistDto Assist { get; set; } = new();
    public PlayerSubtitleDto Subtitle { get; set; } = new();
}

internal sealed class PlayerDanmakuDto
{
    public bool Enabled { get; set; }
    public double Opacity { get; set; }
    public int FontSize { get; set; }
    public int Speed { get; set; }
    public int Density { get; set; }
    public int Area { get; set; }
    public bool ShowScroll { get; set; }
    public bool ShowTop { get; set; }
    public bool ShowBottom { get; set; }
    public bool Bold { get; set; }
    public int Stroke { get; set; }
    public bool MergeSame { get; set; }
    public bool AutoSimplify { get; set; }
    public bool ThirdParty { get; set; }
}

internal sealed class PlayerAssistDto
{
    public bool Enabled { get; set; }
    public bool ShowButton { get; set; }
    public bool SponsorBlock { get; set; }
    public bool SponsorMarkers { get; set; }
    public List<string> SponsorCategories { get; set; } = new();
    public bool DanmakuSkip { get; set; }
    public bool DanmakuAuto { get; set; }
}

internal sealed class PlayerSubtitleDto
{
    public bool Enabled { get; set; }
    public string Lan { get; set; } = "";
    public bool Bilingual { get; set; }
    public string SecondLan { get; set; } = "";
    public int FontScale { get; set; }
    public int Opacity { get; set; }
    public string Color { get; set; } = "";
    public int Shadow { get; set; }
    public string Position { get; set; } = "";
    public bool Scale { get; set; }
    public bool Fade { get; set; }
}

internal sealed class LiveLoadMessage
{
    public string Type { get; set; } = "load";
    public LivePayloadDto Payload { get; set; } = new();
}

internal sealed class LivePayloadDto
{
    public string Kind { get; set; } = "flv";
    public string Url { get; set; } = "";
    public bool IsLive { get; set; } = true;
    public bool Quiet { get; set; }
    public long RoomId { get; set; }
    public long LiveStart { get; set; }
    public string CdnNode { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Poster { get; set; } = "";
    public int Duration { get; set; }
    public int StartTime { get; set; }
    public long CurrentQn { get; set; }
    public List<QualityDto> Qualities { get; set; } = new();
    public List<ChapterDto> Chapters { get; set; } = new();
    public HeatDto? Heat { get; set; }
    public StoryboardDto? Storyboard { get; set; }
    public List<DanmakuDto> Danmaku { get; set; } = new();
    public LiveSettingsDto Settings { get; set; } = new();
}

internal sealed class LiveSettingsDto
{
    public double Volume { get; set; }
    public double Speed { get; set; } = 1;
    public bool AutoPlay { get; set; }
    public bool SkipOpEd { get; set; }
    public bool RoundedCorners { get; set; }
    public PlayerDanmakuDto Danmaku { get; set; } = new();
    public PlayerAssistDto Assist { get; set; } = new();
}

internal sealed class LiveLotteryMessage
{
    public bool Active { get; set; }
    public long Id { get; set; }
    public long RoomId { get; set; }
    public string AwardName { get; set; } = "";
    public int AwardNum { get; set; }
    public string AwardImage { get; set; } = "";
    public string RequireText { get; set; } = "";
    public int RequireType { get; set; }
    public string GiftName { get; set; } = "";
    public int GiftNum { get; set; }
    public int JoinType { get; set; }
    public int DanmuType { get; set; }
    public string JoinTypeText { get; set; } = "";
    public List<string> DanmuList { get; set; } = new();
    public string DanmuView { get; set; } = "";
    public long EndsAt { get; set; }
    public bool Ended { get; set; }
    public bool Awarded { get; set; }
    public bool Joined { get; set; }
    public bool Busy { get; set; }
    public bool Open { get; set; }
    public List<LiveLotteryWinnerDto> Winners { get; set; } = new();
    public int WinnerCount { get; set; }
    public bool IWon { get; set; }
}

internal sealed class LiveLotteryWinnerDto
{
    public long Uid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
}

internal sealed class CdnTestMessage
{
    public string Region { get; set; } = "";
    public List<CdnResultDto> Results { get; set; } = new();
    public string? BestKey { get; set; }
    public string? BestLabel { get; set; }
    public string? Error { get; set; }
}

// Source-generated metadata for every player wire shape. NativeAOT can only serialize
// types with statically generated metadata; the reflection fallback throws for generics
// over anonymous types.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlayerLoadMessage))]
[JsonSerializable(typeof(List<DanmakuDto>))]
[JsonSerializable(typeof(List<SponsorSegmentDto>))]
[JsonSerializable(typeof(HeatDto))]
[JsonSerializable(typeof(List<ChapterDto>))]
[JsonSerializable(typeof(StoryboardDto))]
[JsonSerializable(typeof(List<SubtitleDto>))]
[JsonSerializable(typeof(List<CDNResult>))]
[JsonSerializable(typeof(LiveLoadMessage))]
[JsonSerializable(typeof(LiveLotteryMessage))]
[JsonSerializable(typeof(CdnTestMessage))]
internal sealed partial class PlayerJsonContext : JsonSerializerContext
{
}
