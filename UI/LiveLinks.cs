using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Right-click support shared by every live-room link: a right click opens that room in a
/// fresh standalone popup window, independent of the shared live slot used by multi-window
/// mode. Call <see cref="RightClick"/> from the element's pointerdown handler.
/// </summary>
public static class LiveLinks
{
    private static long _rightClickAt;

    /// <summary>Returns true when the right click was handled (and must not start a press animation).</summary>
    public static bool RightClick(PointerEvent e, long roomId)
    {
        if (roomId <= 0 || e.Button != PointerButtons.Right) return false;
        e.StopPropagation();
        e.PreventDefault();
        _rightClickAt = Environment.TickCount64;
        DetachedWindows.OpenLiveInNewWindow(roomId);
        return true;
    }

    /// <summary>
    /// Swallows the trailing click AwAUI may emit after the right-button gesture so the
    /// current window does not also navigate to the same room.
    /// </summary>
    public static bool SwallowTrailingClick()
        => Environment.TickCount64 - Volatile.Read(ref _rightClickAt) < 700;
}
