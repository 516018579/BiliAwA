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
        // 直播音量记忆：统一记忆用上次调好的直播音量，按直播间记忆则查该房间的记录；
        // 没记录过（或记忆关闭）时回退到播放设置里的默认音量。
        var volume = settings.Player.Volume;
        var live = settings.Live;
        if (live.VolumeMemory == "all" && live.Volume >= 0)
            volume = live.Volume;
        else if (live.VolumeMemory == "room"
                 && live.RoomVolumes != null
                 && live.RoomVolumes.TryGetValue(roomId.ToString(System.Globalization.CultureInfo.InvariantCulture), out var roomVolume))
            volume = roomVolume;

        var payload = new LivePayloadDto
        {
            Kind = string.IsNullOrEmpty(play.Kind) ? "flv" : play.Kind,
            Url = play.Url,
            Quiet = quiet,
            RoomId = roomId,
            LiveStart = room?.LiveStart ?? 0,
            CdnNode = string.IsNullOrEmpty(play.CdnHost) ? liveHost : play.CdnHost,
            Title = room?.Title ?? "",
            Subtitle = room?.Uname ?? "",
            Poster = poster,
            CurrentQn = play.Qn,
            Qualities = play.Qualities
                .Select(q => new QualityDto { Qn = q.Qn, Desc = string.IsNullOrEmpty(q.Desc) ? q.Qn.ToString() : q.Desc })
                .ToList(),
            // Live danmaku have no timeline: the socket forwards each new batch to the
            // player's live-danmaku command, which spawns it directly on the overlay.
            Settings = new LiveSettingsDto
            {
                Volume = volume / 100.0,
                AutoPlay = true,
                RoundedCorners = settings.Player.RoundedCorners,
                Danmaku = new PlayerDanmakuDto
                {
                    Enabled = dm.Enabled,
                    Opacity = dm.Opacity,
                    FontSize = dm.FontSize,
                    Speed = dm.Speed,
                    Density = dm.Density,
                    Area = dm.Area,
                    ShowScroll = dm.ShowScroll,
                    ShowTop = dm.ShowTop,
                    ShowBottom = dm.ShowBottom,
                    Bold = dm.Bold,
                    Stroke = dm.Stroke,
                    MergeSame = dm.MergeSame,
                },
                Assist = new PlayerAssistDto
                {
                    Enabled = false,
                    ShowButton = false,
                },
            },
        };
        return JsonSerializer.Serialize(new LiveLoadMessage { Payload = payload }, PlayerJsonContext.Default.LiveLoadMessage);
    }
}
