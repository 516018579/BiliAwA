using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BiliAwA.UI;

/// <summary>Composes the JSON `load` message understood by Player/player.js.</summary>
public static class PlayerPayload
{
    private static List<CDNResult> LoadCdnResults()
    {
        try
        {
            var path = Path.Combine(AppServices.DataDir, "cdn-results.json");
            if (!File.Exists(path)) return new List<CDNResult>();
            return JsonSerializer.Deserialize(File.ReadAllText(path), PlayerJsonContext.Default.ListCDNResult) ?? new List<CDNResult>();
        }
        catch
        {
            return new List<CDNResult>();
        }
    }

    /// <summary>Wire shape of one danmaku item, shared by the initial payload and late pushes.</summary>
    private static DanmakuDto ToJsonDanmaku(Danmaku d, bool simplify) =>
        new()
        {
            Time = d.Time, Mode = d.Mode, Size = d.Size, Color = d.Color,
            Text = simplify ? ChineseText.ToSimplified(d.Text) : d.Text,
        };

    private static List<DanmakuDto> ToJsonDanmaku(List<Danmaku>? list, bool simplify) =>
        (list ?? new List<Danmaku>()).Select(d => ToJsonDanmaku(d, simplify)).ToList();

    /// <summary>Serializes a danmaku batch on its own so it can be appended after playback starts.</summary>
    public static string DanmakuJson(List<Danmaku>? list) =>
        JsonSerializer.Serialize(
            ToJsonDanmaku(list, AppState.Settings.Value.Danmaku.AutoSimplify),
            PlayerJsonContext.Default.ListDanmakuDto);

    /// <summary>Serializes the energy curve when it finishes after playback has already started.</summary>
    public static string HeatJson(HighEnergy heat) =>
        JsonSerializer.Serialize(new HeatDto
        {
            StepSec = heat.StepSec,
            MaxTime = heat.MaxTime,
            Values = new List<double>(heat.Values),
        }, PlayerJsonContext.Default.HeatDto);

    /// <summary>Serializes chapter markers for the seek bar's late update.</summary>
    public static string ChaptersJson(List<ViewPoint> marks) =>
        JsonSerializer.Serialize(marks.Select(m => new ChapterDto
        {
            From = m.From,
            To = m.To,
            Type = m.Type,
            Content = m.Content,
        }).ToList(), PlayerJsonContext.Default.ListChapterDto);

    /// <summary>Serializes the community skip segments pushed after playback already started.</summary>
    public static string SponsorsJson(List<SponsorSegment>? list) =>
        JsonSerializer.Serialize(
            (list ?? new List<SponsorSegment>()).Select(s => new SponsorSegmentDto
            {
                Start = s.Start,
                End = s.End,
                Category = s.Category,
            }).ToList(),
            PlayerJsonContext.Default.ListSponsorSegmentDto);

    private static StoryboardDto ToJsonStoryboard(Storyboard storyboard) =>
        new()
        {
            XLen = storyboard.XLen,
            YLen = storyboard.YLen,
            XSize = storyboard.XSize,
            YSize = storyboard.YSize,
            Images = storyboard.Images.Select(AppServices.Media.Image).ToList(),
            Index = storyboard.Index,
        };

    /// <summary>Serializes the storyboard block (or "null") for a late push.</summary>
    public static string StoryboardJson(Storyboard? storyboard)
    {
        if (storyboard is null || storyboard.Images.Count == 0) return "null";
        return JsonSerializer.Serialize(ToJsonStoryboard(storyboard), PlayerJsonContext.Default.StoryboardDto);
    }

    public static string Build(
        PlayResult play,
        List<Danmaku>? danmaku,
        HighEnergy? heat,
        List<ViewPoint>? marks,
        Storyboard? storyboard,
        List<SubtitleTrack>? subtitles,
        string title,
        VideoDetail? detail,
        double startTime,
        long currentQn,
        SettingsModel settings,
        string bvid = "",
        int page = 1,
        List<SponsorSegment>? sponsors = null,
        double speedOverride = 0,
        double volumeOverride = -1)
    {
        var cdnResults = LoadCdnResults();
        var payload = new PlayerPayloadDto
        {
            Kind = string.IsNullOrEmpty(play.Kind) ? "dash" : play.Kind,
            CdnNode = settings.Cdn.Mode == "manual"
                ? (BiliClient.NodeByKey(settings.Cdn.Node)?.Label ?? settings.Cdn.Node)
                : "自动选择",
            CdnHost = play.CdnHost,
            Cdn = new PlayerCdnDto
            {
                CurrentKey = settings.Cdn.Mode == "manual" ? settings.Cdn.Node : "auto",
                Nodes = BiliClient.Nodes
                    .Where(n => n.Key != "auto" && n.Host.Length > 0)
                    .Select(n => new CdnNodeDto { Key = n.Key, Label = n.Label, Provider = n.Provider, Host = n.Host, Region = n.Region })
                    .ToList(),
                Results = cdnResults
                    .Select(r => new CdnResultDto { Key = r.Key, Ok = r.Ok, Speed = r.Speed, Latency = r.Latency, Error = r.Error })
                    .ToList(),
            },
            Bvid = bvid,
            Page = Math.Max(1, page),
            Aid = detail?.Aid ?? 0,
            Anime = detail?.IsAnime ?? false,
            Url = play.Url,
            AudioUrl = string.IsNullOrEmpty(play.AudioUrl) ? null : play.AudioUrl,
            Title = title,
            Subtitle = detail?.Owner?.Name ?? "",
            Poster = detail == null ? "" : Fmt.Img(detail.Cover, 1280),
            Duration = play.Duration,
            StartTime = startTime,
            CurrentQn = currentQn,
            Qualities = play.Qualities
                .Select(q => new QualityDto { Qn = q.Qn, Desc = string.IsNullOrEmpty(q.Desc) ? q.Qn.ToString() : q.Desc })
                .ToList(),
            Chapters = (marks ?? new List<ViewPoint>())
                .Select(m => new ChapterDto { From = m.From, To = m.To, Type = m.Type, Content = m.Content })
                .ToList(),
            Sponsors = (sponsors ?? new List<SponsorSegment>())
                .Select(s => new SponsorSegmentDto { Start = s.Start, End = s.End, Category = s.Category })
                .ToList(),
            Heat = heat == null ? null : new HeatDto { StepSec = heat.StepSec, MaxTime = heat.MaxTime, Values = new List<double>(heat.Values) },
            Storyboard = storyboard == null ? null : ToJsonStoryboard(storyboard),
            Danmaku = ToJsonDanmaku(danmaku, settings.Danmaku.AutoSimplify),
            Subtitles = ToJsonSubtitles(subtitles),
            Settings = new PlayerSettingsDto
            {
                Volume = volumeOverride >= 0
                    ? Math.Clamp(volumeOverride, 0, 1)
                    : settings.Player.Volume / 100.0,
                Speed = speedOverride > 0 ? speedOverride : settings.Player.Speed <= 0 ? 1 : settings.Player.Speed,
                AutoPlay = settings.Player.AutoPlay,
                SkipOpEd = settings.Player.SkipOpEd,
                RememberTime = settings.Player.RememberTime,
                RoundedCorners = settings.Player.RoundedCorners,
                Mirror = settings.Player.Mirror,
                LoopSingle = settings.Player.LoopSingle,
                LoopList = settings.Player.LoopList,
                PlayMode = settings.Player.PlayMode,
                Motion = settings.Motion,
                AspectRatio = settings.Player.AspectRatio,
                PlayStrategy = settings.Player.PlayStrategy,
                VolumeBalance = settings.Player.VolumeBalance,
                SuperResolution = settings.Player.SuperResolution,
                SuperResolutionModel = settings.Player.SuperResolutionModel,
                SuperResolutionScale = settings.Player.SuperResolutionScale,
                FrameInterpolation = settings.Player.FrameInterpolation,
                FrameInterpolationFps = settings.Player.FrameInterpolationFps,
                Hdr = settings.Player.Hdr,
                Danmaku = new PlayerDanmakuDto
                {
                    Enabled = settings.Danmaku.Enabled,
                    Opacity = settings.Danmaku.Opacity,
                    FontSize = settings.Danmaku.FontSize,
                    Speed = settings.Danmaku.Speed,
                    Density = settings.Danmaku.Density,
                    Area = settings.Danmaku.Area,
                    ShowScroll = settings.Danmaku.ShowScroll,
                    ShowTop = settings.Danmaku.ShowTop,
                    ShowBottom = settings.Danmaku.ShowBottom,
                    Bold = settings.Danmaku.Bold,
                    Stroke = settings.Danmaku.Stroke,
                    MergeSame = settings.Danmaku.MergeSame,
                    AutoSimplify = settings.Danmaku.AutoSimplify,
                    ThirdParty = settings.Danmaku.ThirdParty,
                },
                Assist = new PlayerAssistDto
                {
                    Enabled = settings.Assist.Enabled,
                    ShowButton = settings.Assist.ShowButton,
                    SponsorBlock = settings.Assist.SponsorBlock,
                    SponsorMarkers = settings.Assist.SponsorMarkers,
                    SponsorCategories = new List<string>(settings.Assist.SponsorCategories),
                    DanmakuSkip = settings.Assist.DanmakuSkip,
                    DanmakuAuto = settings.Assist.DanmakuAuto,
                },
                Subtitle = new PlayerSubtitleDto
                {
                    Enabled = settings.Subtitle.Enabled,
                    Lan = settings.Subtitle.Lan,
                    Bilingual = settings.Subtitle.Bilingual,
                    SecondLan = settings.Subtitle.SecondLan,
                    FontScale = settings.Subtitle.FontScale,
                    Opacity = settings.Subtitle.Opacity,
                    Color = settings.Subtitle.Color,
                    Shadow = settings.Subtitle.Shadow,
                    Position = settings.Subtitle.Position,
                    Scale = settings.Subtitle.Scale,
                    Fade = settings.Subtitle.Fade,
                },
            },
        };
        return JsonSerializer.Serialize(new PlayerLoadMessage { Payload = payload }, PlayerJsonContext.Default.PlayerLoadMessage);
    }

    private static List<SubtitleDto> ToJsonSubtitles(List<SubtitleTrack>? tracks) =>
        (tracks ?? new List<SubtitleTrack>()).Select(t => new SubtitleDto
        {
            Lan = t.Lan,
            LanDoc = string.IsNullOrEmpty(t.LanDoc) ? t.Lan : t.LanDoc,
            Url = string.IsNullOrEmpty(t.Url) ? "" : AppServices.Media.Proxy(t.Url),
            Ai = t.Type == 1 || t.AiType > 0,
        }).ToList();

    /// <summary>Serializes the official subtitle track list for a late push.</summary>
    public static string SubtitlesJson(List<SubtitleTrack>? list) =>
        JsonSerializer.Serialize(ToJsonSubtitles(list), PlayerJsonContext.Default.ListSubtitleDto);
}
