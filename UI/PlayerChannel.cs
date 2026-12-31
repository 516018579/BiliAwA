using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// Per-window state for the embedded player. AwAUI rebuilds child components on every parent
/// render and keeps whichever instance mounted first, so a payload assigned after that first
/// render never reaches the mounted host through props. These pending envelopes therefore live
/// on a channel owned by the window (through <see cref="WindowContext"/>) instead of on
/// process-wide statics, so every window can drive its own player.
/// </summary>
public sealed class PlayerChannel
{
    internal PlayerHost? Host;
    internal string PendingLoad = "";
    internal string PendingStoryboard = "";
    internal string PendingSettings = "";
    internal bool? PendingFullscreen;
    internal string ViewerMessage = "";
    internal string LiveLottery = "";
    internal bool PendingRail = true;
    internal bool? PendingSidebarCollapsed;

    /// <summary>Hands a freshly built payload to the mounted host (none yet is fine).</summary>
    public void SetLoad(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        PendingLoad = json;
        // A load starts a new playback episode; the previous video's storyboard must not
        // leak into it. Its own storyboard arrives later through PushStoryboard.
        PendingStoryboard = "";
        Host?.Pump();
    }

    /// <summary>
    /// Drops a payload that belonged to the page being left. A host mounted later starts empty
    /// and waits for its own page's SetLoad instead of replaying the previous video.
    /// </summary>
    public void ClearPendingLoad()
    {
        PendingLoad = "";
        PendingStoryboard = "";
        LiveLottery = "";
    }

    /// <summary>
    /// Tells a player waiting on retry() that re-resolving the VOD failed, so it can show
    /// its own error overlay (with its retry button) instead of waiting for the timeout.
    /// </summary>
    public void PushStreamRefreshFailed(string message) =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"stream-refresh-failed\",\"value\":" +
                   JsonText.Quote(message) + "}");

    /// <summary>
    /// Stops the old stream as soon as another video is opened. Waiting for its replacement
    /// must not leave the previous video playing under the new title and comments.
    /// </summary>
    public void PrepareVideoLoad() =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"prepare-video-load\"}");

    /// <summary>Hands a settings envelope to the mounted host.</summary>
    public void SetSettings(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        PendingSettings = json;
        Host?.Pump();
    }

    /// <summary>Mirrors the shell's fullscreen state back into the player page.</summary>
    public void SetFullscreen(bool on)
    {
        PendingFullscreen = on;
        Host?.Pump();
    }

    /// <summary>Tells the player page whether the page sidebar is collapsed (its toggle icon reflects it).</summary>
    public void SetSidebarCollapsed(bool on)
    {
        PendingSidebarCollapsed = on;
        Host?.Pump();
    }

    /// <summary>Mirrors the page-level theater state back into the player page.</summary>
    public void SetTheater(bool on) =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"theater\",\"value\":" + (on ? "true" : "false") + "}");

    /// <summary>Closes any open quality, speed or danmaku panel on the player page.</summary>
    public void DismissPlayerPanels() =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"dismiss-popovers\"}");

    /// <summary>Returns the result of a danmaku the page posted, so its composer can clear or retry.</summary>
    public void PushDanmakuSendResult(bool ok, string requestId)
    {
        var id = JsonText.Quote(requestId);
        Host?.Send("{\"type\":\"cmd\",\"name\":\"danmaku-send-result\",\"value\":{\"ok\":" +
                   (ok ? "true" : "false") + ",\"requestId\":" + id + "}}");
    }

    /// <summary>Sends player-side CDN speed test results back to the mounted page.</summary>
    public void PushCdnResults(string json) =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"cdn-results\",\"value\":" + json + "}");

    /// <summary>Restarts the current stream from its first frame (单集循环 / 列表循环).</summary>
    public void Replay() =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"replay\"}");

    /// <summary>Appends a danmaku batch to the mounted player (used when the fetch outlives the load).</summary>
    public void PushDanmaku(string danmakuJson) =>
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"danmaku-append\",\"value\":{danmakuJson}}}");
    /// <summary>Replaces the mounted player's timeline danmaku (e.g. after the text script setting changed).</summary>
    public void PushDanmakuReplace(string danmakuJson) =>
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"danmaku-replace\",\"value\":{danmakuJson}}}");

    /// <summary>
    /// Hands newly received live-room danmaku to the mounted player. Unlike timeline
    /// danmaku these are not pre-fetched: the overlay spawns each batch on arrival.
    /// </summary>
    public void PushLiveDanmaku(string danmakuJson) =>
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"live-danmaku\",\"value\":{danmakuJson}}}");

    /// <summary>Pins newly received live Super Chats on the stage; the page keeps them until the room changes.</summary>
    public void PushLiveSuperChat(string superChatJson) =>
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"live-superchat\",\"value\":{superChatJson}}}");

    /// <summary>Removes every Super Chat card still pinned on the stage.</summary>
    public void ClearLiveSuperChat() =>
        Host?.Send("{\"type\":\"cmd\",\"name\":\"live-superchat-clear\"}");

    /// <summary>
    /// Hands the current 天选福袋 state (or {"active":false}) to the player page. The latest
    /// envelope is remembered so a page that is still booting or reloads still receives it.
    /// </summary>
    public void PushLiveLottery(string valueJson)
    {
        if (string.IsNullOrEmpty(valueJson)) valueJson = "{\"active\":false}";
        LiveLottery = $"{{\"type\":\"cmd\",\"name\":\"live-lottery\",\"value\":{valueJson}}}";
        Host?.Pump();
    }

    /// <summary>Updates the VOD audience badge. Pushing a count never wakes idle controls.</summary>
    public void PushViewerCount(long count)
    {
        ViewerMessage = $"{{\"type\":\"cmd\",\"name\":\"viewer-count\",\"value\":{Math.Max(0, count).ToString(CultureInfo.InvariantCulture)}}}";
        Host?.Pump();
    }

    /// <summary>Supplies the storyboard after playback already started.</summary>
    public void PushStoryboard(string storyboardJson)
    {
        if (storyboardJson is null or "null") return;
        // Remember the latest envelope instead of sending it straight to the page: the
        // storyboard usually resolves while the page is still booting (not "ready" yet),
        // where an immediate command would be dropped. Pump delivers it once ready and
        // again after every reload of the page.
        PendingStoryboard = storyboardJson;
        Host?.Pump();
    }

    /// <summary>Supplies the energy curve when it finishes after playback already started.</summary>
    public void PushHeat(string heatJson)
    {
        if (heatJson is null or "null") return;
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"heat\",\"value\":{heatJson}}}");
    }

    /// <summary>Supplies chapter markers when they finish after playback already started.</summary>
    public void PushChapters(string chaptersJson)
    {
        if (string.IsNullOrEmpty(chaptersJson)) return;
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"chapters\",\"value\":{chaptersJson}}}");
    }

    /// <summary>Supplies the official subtitle track list when the player API answers after playback began.</summary>
    public void PushSubtitles(string subtitlesJson)
    {
        if (string.IsNullOrEmpty(subtitlesJson)) return;
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"subtitles\",\"value\":{subtitlesJson}}}");
    }

    /// <summary>Supplies the community skip segments when BilibiliSponsorBlock answers after playback began.</summary>
    public void PushSponsorSegments(string sponsorsJson)
    {
        if (string.IsNullOrEmpty(sponsorsJson)) return;
        Host?.Send($"{{\"type\":\"cmd\",\"name\":\"sponsor-segments\",\"value\":{sponsorsJson}}}");
    }

    /// <summary>
    /// Paints a still of the player before a portal starts using the native overlay.
    /// Otherwise the automatic occlusion snapshot hides the live surface a few frames early.
    /// </summary>
    public Task<bool> PrepareOverlaySnapshotAsync()
    {
        var ctl = Host?.Controller;
        if (ctl is null || ctl.State != WebViewState.Ready) return Task.FromResult(false);
        return ctl.SuspendToSnapshotAsync();
    }

    /// <summary>Returns a manually frozen player to its live native surface.</summary>
    public void ReleaseOverlaySnapshot()
    {
        Host?.Controller?.ResumeFromSnapshot();
    }
}
