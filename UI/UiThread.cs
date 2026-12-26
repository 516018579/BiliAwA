namespace BiliAwA.UI;

/// <summary>
/// Runs window/route work on the thread that owns the AwAUI windows.
///
/// AppKit only lets the main thread create an NSWindow. A route change requested from a
/// pool thread (a sync callback, timer, or automation trigger) could reach
/// <see cref="DetachedWindows.TryOpen"/> there; <c>new Window(...)</c> then threw
/// "NSWindow should only be instantiated on the main thread!" across the native boundary and
/// aborted the whole process while a live stream was open. Callers that can be reached from
/// any thread hop back to the UI dispatcher first.
/// </summary>
internal static class UiThread
{
    private static AwAUI.Threading.IDispatcher? _dispatcher;

    /// <summary>
    /// Remembers the UI dispatcher. AwAUI publishes it as the thread-local
    /// <see cref="AwAUI.UI.Reactive.CurrentThreadDispatcher"/> while a window is built, which
    /// happens on the UI thread.
    /// </summary>
    public static void Capture()
    {
        var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
        if (dispatcher is not null) _dispatcher = dispatcher;
    }

    /// <summary>
    /// Returns false when the caller is already on the UI thread (or no dispatcher has been
    /// captured yet) and may run inline. Returns true when <paramref name="action"/> was
    /// posted to the UI dispatcher instead; the caller must then stop, the posted action will
    /// re-enter it on the UI thread.
    /// </summary>
    public static bool Defer(Action action)
    {
        var dispatcher = _dispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return false;
        dispatcher.Post(action);
        return true;
    }
}
