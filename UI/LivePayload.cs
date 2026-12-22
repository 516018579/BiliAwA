using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BiliAwA.UI;

/// <summary>
/// Composes the JSON `load` message understood by Player/player.js for a LIVE room.
/// Mirrors <see cref="PlayerPayload"/>, but sets isLive/roomId so the player hides the
/// seek bar and shows the LIVE badge, and styles the overlay with the live danmaku config
/// (BiliGo passes <c>danmakuConfig={settings.liveDanmaku}</c>).
/// </summary>
public static class LivePayload
{
    private static readonly JsonSerializerOptions Camel = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Build(PlayResult play, LiveRoom? room, long roomId, SettingsModel settings, bool quiet = false)
    {
        var dm = settings.LiveDanmaku ?? settings.Danmaku;
        var poster = room == null
            ? ""
            : Fmt.Img(string.IsNullOrEmpty(room.Keyframe) ? room.Cover : room.Keyframe, 1280);
        // The live stream URL still carries the real CDN host (the page only sees the loopback
        // proxy URL), so surface it for the right-click 视频统计信息 panel.
        var liveHost = "";
        if (room != null && System.Uri.TryCreate(room.LiveUrl, System.UriKind.Absolute, out var liveUri))
            liveHost = liveUri.Host;

        var payload = new
        {
            kind = string.IsNullOrEmpty(play.Kind) ? "flv" : play.Kind,
            url = play.Url,
            isLive = true,
            quiet,
            roomId,
            liveStart = room?.LiveStart ?? 0,
            cdnNode = string.IsNullOrEmpty(play.CdnHost) ? liveHost : play.CdnHost,
            title = room?.Title ?? "",
            subtitle = room?.Uname ?? "",
            poster,
            duration = 0,
            startTime = 0,
            currentQn = play.Qn,
            qualities = play.Qualities
                .Select(q => new { qn = q.Qn, desc = string.IsNullOrEmpty(q.Desc) ? q.Qn.ToString() : q.Desc })
                .ToList(),
            chapters = new List<object>(),
            heat = (object?)null,
            storyboard = (object?)null,
            // Live danmaku have no timeline: the socket forwards each new batch to the
            // player's live-danmaku command, which spawns it directly on the overlay.
            danmaku = new List<object>(),
            settings = new
            {
                volume = settings.Player.Volume / 100.0,
                speed = 1,
                autoPlay = true,
                skipOpEd = false,
                roundedCorners = settings.Player.RoundedCorners,
                danmaku = new
                {
                    enabled = dm.Enabled,
                    opacity = dm.Opacity,
                    fontSize = dm.FontSize,
                    speed = dm.Speed,
                    density = dm.Density,
                    area = dm.Area,
                    showScroll = dm.ShowScroll,
                    showTop = dm.ShowTop,
                    showBottom = dm.ShowBottom,
                    bold = dm.Bold,
                    stroke = dm.Stroke,
                    mergeSame = dm.MergeSame,
                },
                assist = new
                {
                    enabled = false,
                    autoSkipOp = false,
                    autoSkipEd = false,
                    showButton = false,
                    minVotes = 0,
                    useChapters = false,
                },
            },
        };
        return JsonSerializer.Serialize(new { type = "load", payload }, Camel);
    }
}
