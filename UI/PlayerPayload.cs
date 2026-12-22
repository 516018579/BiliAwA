using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BiliAwA.UI;

/// <summary>Composes the JSON `load` message understood by Player/player.js.</summary>
public static class PlayerPayload
{
    private static readonly JsonSerializerOptions Camel = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static readonly JsonSerializerOptions CdnFileOptions = new() { PropertyNameCaseInsensitive = true };

    private static List<CDNResult> LoadCdnResults()
    {
        try
        {
            var path = Path.Combine(AppServices.DataDir, "cdn-results.json");
            if (!File.Exists(path)) return new List<CDNResult>();
            return JsonSerializer.Deserialize<List<CDNResult>>(File.ReadAllText(path), CdnFileOptions) ?? new List<CDNResult>();
        }
        catch
        {
            return new List<CDNResult>();
        }
    }

    /// <summary>Wire shape of one danmaku item, shared by the initial payload and late pushes.</summary>
    private static object ToJsonDanmaku(Danmaku d) =>
        new { time = d.Time, mode = d.Mode, size = d.Size, color = d.Color, text = d.Text };

    /// <summary>Serializes a danmaku batch on its own so it can be appended after playback starts.</summary>
    public static string DanmakuJson(List<Danmaku>? list) =>
        JsonSerializer.Serialize((list ?? new List<Danmaku>()).Select(ToJsonDanmaku).ToList(), Camel);

    /// <summary>Serializes the storyboard block (or "null") for a late push.</summary>
    public static string StoryboardJson(Storyboard? storyboard)
    {
        if (storyboard is null || storyboard.Images.Count == 0) return "null";
        var media = AppServices.Media;
        return JsonSerializer.Serialize(new
        {
            xLen = storyboard.XLen,
            yLen = storyboard.YLen,
            xSize = storyboard.XSize,
            ySize = storyboard.YSize,
            images = storyboard.Images.Select(media.Image).ToList(),
            index = storyboard.Index,
        }, Camel);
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
        int page = 1)
    {
        var media = AppServices.Media;
        var cdnResults = LoadCdnResults();
        var cdnNodes = new List<object>();
        foreach (var n in BiliClient.Nodes)
        {
            if (n.Key == "auto" || n.Host.Length == 0) continue;
            cdnNodes.Add(new { key = n.Key, label = n.Label, provider = n.Provider, host = n.Host, region = n.Region });
        }
        var cdnResultList = new List<object>();
        foreach (var r in cdnResults)
            cdnResultList.Add(new { key = r.Key, ok = r.Ok, speed = r.Speed, latency = r.Latency, error = r.Error });
        var payload = new
        {
            kind = string.IsNullOrEmpty(play.Kind) ? "dash" : play.Kind,
            cdnNode = settings.Cdn.Mode == "manual"
                ? (BiliClient.NodeByKey(settings.Cdn.Node)?.Label ?? settings.Cdn.Node)
                : "自动选择",
            cdnHost = play.CdnHost,
            cdn = new
            {
                currentKey = settings.Cdn.Mode == "manual" ? settings.Cdn.Node : "auto",
                nodes = cdnNodes,
                results = cdnResultList,
            },
            bvid,
            page = Math.Max(1, page),
            aid = detail?.Aid ?? 0,
            url = play.Url,
            audioUrl = string.IsNullOrEmpty(play.AudioUrl) ? null : play.AudioUrl,
            title,
            subtitle = detail?.Owner?.Name ?? "",
            poster = detail == null ? "" : Fmt.Img(detail.Cover, 1280),
            duration = play.Duration,
            startTime,
            currentQn,
            qualities = play.Qualities.Select(q => new { qn = q.Qn, desc = string.IsNullOrEmpty(q.Desc) ? q.Qn.ToString() : q.Desc }).ToList(),
            chapters = (marks ?? new List<ViewPoint>())
                .Select(m => new { from = m.From, to = m.To, type = m.Type, content = m.Content })
                .ToList(),
            heat = heat == null ? null : new { stepSec = heat.StepSec, maxTime = heat.MaxTime, values = heat.Values },
            storyboard = storyboard == null ? null : new
            {
                xLen = storyboard.XLen,
                yLen = storyboard.YLen,
                xSize = storyboard.XSize,
                ySize = storyboard.YSize,
                images = storyboard.Images.Select(media.Image).ToList(),
                index = storyboard.Index,
            },
            danmaku = (danmaku ?? new List<Danmaku>())
                .Select(ToJsonDanmaku)
                .ToList(),
            subtitles = ToJsonSubtitles(subtitles),
            settings = new
            {
                volume = settings.Player.Volume / 100.0,
                speed = settings.Player.Speed <= 0 ? 1 : settings.Player.Speed,
                autoPlay = settings.Player.AutoPlay,
                skipOpEd = settings.Player.SkipOpEd,
                rememberTime = settings.Player.RememberTime,
                roundedCorners = settings.Player.RoundedCorners,
                mirror = settings.Player.Mirror,
                loopSingle = settings.Player.LoopSingle,
                loopList = settings.Player.LoopList,
                playMode = settings.Player.PlayMode,
                motion = settings.Motion,
                aspectRatio = settings.Player.AspectRatio,
                playStrategy = settings.Player.PlayStrategy,
                volumeBalance = settings.Player.VolumeBalance,
                danmaku = new
                {
                    enabled = settings.Danmaku.Enabled,
                    opacity = settings.Danmaku.Opacity,
                    fontSize = settings.Danmaku.FontSize,
                    speed = settings.Danmaku.Speed,
                    density = settings.Danmaku.Density,
                    area = settings.Danmaku.Area,
                    showScroll = settings.Danmaku.ShowScroll,
                    showTop = settings.Danmaku.ShowTop,
                    showBottom = settings.Danmaku.ShowBottom,
                    bold = settings.Danmaku.Bold,
                    stroke = settings.Danmaku.Stroke,
                    mergeSame = settings.Danmaku.MergeSame,
                },
                assist = new
                {
                    enabled = settings.Assist.Enabled,
                    autoSkipOp = settings.Assist.AutoSkipOP,
                    autoSkipEd = settings.Assist.AutoSkipED,
                    showButton = settings.Assist.ShowButton,
                    minVotes = settings.Assist.MinVotes,
                    useChapters = settings.Assist.UseChapters,
                },
                subtitle = new
                {
                    enabled = settings.Subtitle.Enabled,
                    lan = settings.Subtitle.Lan,
                    bilingual = settings.Subtitle.Bilingual,
                    secondLan = settings.Subtitle.SecondLan,
                    fontScale = settings.Subtitle.FontScale,
                    opacity = settings.Subtitle.Opacity,
                    color = settings.Subtitle.Color,
                    shadow = settings.Subtitle.Shadow,
                    position = settings.Subtitle.Position,
                    scale = settings.Subtitle.Scale,
                    fade = settings.Subtitle.Fade,
                },
            },
        };
        return JsonSerializer.Serialize(new { type = "load", payload }, Camel);
    }

    private static List<object> ToJsonSubtitles(List<SubtitleTrack>? tracks) =>
        (tracks ?? new List<SubtitleTrack>()).Select(t => (object)new
        {
            lan = t.Lan,
            lanDoc = string.IsNullOrEmpty(t.LanDoc) ? t.Lan : t.LanDoc,
            url = t.Url,
            ai = t.Type == 1 || t.AiType > 0,
        }).ToList();

    /// <summary>Serializes the official subtitle track list for a late push.</summary>
    public static string SubtitlesJson(List<SubtitleTrack>? list) =>
        JsonSerializer.Serialize(ToJsonSubtitles(list), Camel);
}
