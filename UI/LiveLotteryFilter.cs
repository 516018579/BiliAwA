using BiliAwA.Core;

namespace BiliAwA.UI;

/// <summary>
/// Live 天选 (ANCHOR_LOT) events with a "send this danmaku" condition flood the chat with
/// that exact text. When the "屏蔽天选弹幕" live setting is on, those messages are hidden
/// from both the danmaku overlay and the chat list until the event ends. A per-room
/// registry keeps concurrently open live rooms (multi-window) from affecting each other.
/// </summary>
public static class LiveLotteryFilter
{
    private static readonly object Gate = new();
    private static readonly Dictionary<long, LiveLottery> Active = new();

    /// <summary>Registers the room's current lottery, or clears it when none is running.</summary>
    public static void Update(long roomId, LiveLottery? lottery)
    {
        if (roomId <= 0) return;
        lock (Gate)
        {
            if (lottery is null || !RequiresTextDanmu(lottery)) Active.Remove(roomId);
            else Active[roomId] = lottery;
        }
    }

    public static void Clear(long roomId)
    {
        if (roomId <= 0) return;
        lock (Gate) Active.Remove(roomId);
    }

    /// <summary>True when the message is the required lottery danmaku and its event still runs.</summary>
    public static bool ShouldBlock(long roomId, LiveMsg message)
    {
        if (message.Kind != "chat" || string.IsNullOrEmpty(message.Text)) return false;
        if (!AppState.Settings.Value.Live.BlockLotteryDanmaku) return false;
        LiveLottery? lottery;
        lock (Gate)
        {
            if (!Active.TryGetValue(roomId, out lottery)) return false;
        }
        // Check the clock on every message so a deadline that passes without a lottery-end
        // frame also stops the filter, as required ("天选结束后就不屏蔽了").
        if (!IsRunning(lottery)) return false;
        var text = message.Text.Trim();
        foreach (var candidate in Candidates(lottery))
            if (string.Equals(candidate, text, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// A text-danmaku participation condition (official join_type 0, danmu_type 0) with
    /// at least one accepted danmaku text. Emoji-danmaku and gift/game tasks do not match.
    /// </summary>
    private static bool RequiresTextDanmu(LiveLottery lottery)
        => lottery.Id > 0 && lottery.JoinType == 0 && lottery.DanmuType != 1 && Candidates(lottery).Count > 0;

    private static bool IsRunning(LiveLottery lottery)
        => !lottery.Ended && !lottery.Awarded &&
           !(lottery.HasDeadline && lottery.EndsAt <= DateTimeOffset.UtcNow);

    private static List<string> Candidates(LiveLottery lottery)
    {
        var list = new List<string>();
        foreach (var text in lottery.DanmuTexts) Add(list, text);
        Add(list, lottery.Danmu);
        return list;
    }

    private static void Add(List<string> list, string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length > 0 && !list.Contains(trimmed)) list.Add(trimmed);
    }
}
