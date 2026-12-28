using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Multi-window mode: video and live pages open in their own detached player windows while
/// the main window keeps its list page. Video playback and live rooms each own one window:
/// re-opening the content a window already shows just brings it to the front, while choosing
/// another video / room switches that same window to the new route.
/// </summary>
public static class DetachedWindows
{
    private const string KeyPrefix = "detached-route:";
    private const double MinPopupWidth = 900;
    private const double MinPopupHeight = 560;

    private sealed class Slot
    {
        public string Kind = "";
        public Window? Window;
        public RouteScope? Scope;
        public double NormalWidth = 1240;
        public double NormalHeight = 780;
        public bool SizeDirty;
        public NativeWindowRefs NativeRefs;
    }

    private static readonly Slot VideoSlot = new() { Kind = "video" };
    private static readonly Slot LiveSlot = new() { Kind = "live" };
    // Right-click "open live in a new window" windows are deliberately not slots: each
    // request gets its own window and never shares the multi-window live window.
    private static readonly List<Window> ExtraLiveWindows = new();
    private static readonly object SizeSaveGate = new();
    private static Timer? _sizeSaveTimer;
    private static Timer? _sizePollTimer;

    /// <summary>Routes that open in a detached player window in multi-window mode.</summary>
    public static bool IsDetachable(Route route) =>
        route.Name == "video" || (route.Name == "live" && route.Part(1) is not null);

    public static bool IsOpen =>
        VideoSlot.Window is { IsClosed: false } || LiveSlot.Window is { IsClosed: false };

    private static Slot SlotFor(Route route) => route.Name == "video" ? VideoSlot : LiveSlot;

    /// <summary>
    /// Opens or focuses the detached player window for this route. Returns false when the
    /// route should navigate normally (single-window mode, unsupported route, or no window
    /// manager that supports multiple windows).
    /// </summary>
    public static bool TryOpen(Route target)
    {
        if (AppServices.Settings.Current.WindowMode != "multi") return false;
        if (!IsDetachable(target) || target.Get("popup") == "1") return false;
        var manager = Application.Current?.WindowManager;
        if (manager is null || !manager.SupportsMultipleWindows) return false;

        var slot = SlotFor(target);
        var key = KeyPrefix + slot.Kind + ":" + target.Hash;
        if (slot.Window is { IsClosed: false } open)
        {
            // The player window can navigate on its own (parts, related videos, back). Its
            // entry key only records what the main window opened first, so compare the live
            // route instead of trusting a key that went stale.
            var current = slot.Scope?.Current.Value.Hash ?? "";
            if (StripPopup(current) != target.Hash)
            {
                open.Key = key;
                // Navigate (not Replace) so the window keeps the history of the videos / rooms
                // opened in it.
                slot.Scope?.Navigate(target.Hash);
            }
            open.BringToFront();
            open.Activate();
            return true;
        }
        slot.Window = null;
        slot.Scope = null;

        var context = new WindowContext(target.Hash, popup: true);
        var size = PopupSize(slot.Kind);
        try
        {
            var window = manager.OpenOrActivate(key, () =>
            {
                slot.Scope = context.Route;
                return new Window(PopupOptions(manager, size))
                {
                    Content = new WindowRoot { Context = context },
                };
            });
            slot.Window = window;
            slot.NativeRefs = NativeWindowRelease.Capture(window);
            slot.NormalWidth = size.Width;
            slot.NormalHeight = size.Height;
            slot.SizeDirty = false;
            window.PositionChanged += _ => OnWindowGeometryChanged(slot, window);
            window.StateChanged += _ => OnWindowGeometryChanged(slot, window);
            window.Deactivated += _ => OnWindowGeometryChanged(slot, window);
            window.Closed += _ => OnWindowClosed(slot, window);
            EnsureSizePoll();
            window.BringToFront();
            window.Activate();
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[multi-window] open failed: " + ex);
            slot.Scope = null;
            return false;
        }
    }

    /// <summary>Removes the popup marker a detached window appends to every route.</summary>
    private static string StripPopup(string hash) =>
        hash.Replace("?popup=1", "", StringComparison.Ordinal)
            .Replace("&popup=1", "", StringComparison.Ordinal);

    /// <summary>Closes both detached windows (leaving multi-window mode, or closing the main window).</summary>
    public static void CloseIfAny()
    {
        if (VideoSlot.Window is { IsClosed: false } video) video.Close();
        if (LiveSlot.Window is { IsClosed: false } live) live.Close();
    }

    /// <summary>Closes the detached slots and every standalone right-click live window.</summary>
    public static void CloseAll()
    {
        CloseIfAny();
        Window[] extras;
        lock (ExtraLiveWindows) extras = ExtraLiveWindows.ToArray();
        foreach (var window in extras)
        {
            if (!window.IsClosed) window.Close();
        }
    }

    /// <summary>
    /// Opens a live room in a brand-new popup window. Unlike <see cref="TryOpen"/> this never
    /// reuses or replaces the shared multi-window live slot, so the original stays independent.
    /// </summary>
    public static bool OpenLiveInNewWindow(long roomId)
    {
        if (UiThread.Defer(() => OpenLiveInNewWindow(roomId))) return true;
        if (roomId <= 0) return false;
        var manager = Application.Current?.WindowManager;
        if (manager is null || !manager.SupportsMultipleWindows) return false;
        var context = new WindowContext($"/live/{roomId}", popup: true);
        var size = PopupSize("live");
        try
        {
            var window = new Window(PopupOptions(manager, size))
            {
                Content = new WindowRoot { Context = context },
            };
            lock (ExtraLiveWindows) ExtraLiveWindows.Add(window);
            manager.Show(window);
            var native = NativeWindowRelease.Capture(window);
            window.Closed += _ =>
            {
                lock (ExtraLiveWindows) ExtraLiveWindows.Remove(window);
                NativeWindowRelease.Release(native);
            };
            window.BringToFront();
            window.Activate();
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[right-click live] open failed: " + ex);
            return false;
        }
    }

    private static void OnWindowClosed(Slot slot, Window window)
    {
        if (!ReferenceEquals(slot.Window, window)) return;
        // Do not read ClientSize here: AwAUI already reports the window's initial/default
        // size during Closed, which overwrote the size the user had dragged to (so the
        // next open came back at 1240x780). The last Normal size is captured while the
        // window is still alive by geometry events and the 500ms poll.
        slot.Window = null;
        slot.Scope = null;
        var native = slot.NativeRefs;
        slot.NativeRefs = default;
        NativeWindowRelease.Release(native);
        FlushSizeSave();
    }

    private static Size PopupSize(string kind)
    {
        var saved = kind == "video" ? AppServices.Settings.Current.DetachedVideo : AppServices.Settings.Current.DetachedLive;
        return new Size(
            (float)Math.Clamp(saved.Width, MinPopupWidth, 8192),
            (float)Math.Clamp(saved.Height, MinPopupHeight, 8192));
    }

    private static void OnWindowGeometryChanged(Slot slot, Window window)
    {
        if (!ReferenceEquals(slot.Window, window)) return;
        if (CaptureSize(slot, window)) ScheduleSizeSave();
    }

    /// <summary>Records the current outer size, ignoring maximized/fullscreen geometry.</summary>
    private static bool CaptureSize(Slot slot, Window window)
    {
        if (window.WindowState != AwAUI.Platform.WindowState.Normal) return false;
        var size = window.ClientSize;
        var width = Math.Round(size.Width);
        var height = Math.Round(size.Height);
        if (width < MinPopupWidth || height < MinPopupHeight) return false;
        lock (SizeSaveGate)
        {
            if (Math.Abs(width - slot.NormalWidth) < 0.5 && Math.Abs(height - slot.NormalHeight) < 0.5) return false;
            slot.NormalWidth = width;
            slot.NormalHeight = height;
            slot.SizeDirty = true;
            return true;
        }
    }

    private static void ScheduleSizeSave()
    {
        lock (SizeSaveGate)
        {
            _sizeSaveTimer ??= new Timer(_ => FlushSizeSave(), null, Timeout.Infinite, Timeout.Infinite);
            _sizeSaveTimer.Change(600, Timeout.Infinite);
        }
    }

    /// <summary>
    /// AwAUI does not expose a resize event (only position/state changes), so poll the
    /// two detached windows' client sizes while either is open. The poll runs on the UI
    /// dispatcher, and stops itself once both windows are closed.
    /// </summary>
    private static void EnsureSizePoll()
    {
        lock (SizeSaveGate)
        {
            _sizePollTimer ??= new Timer(_ => PostSizePoll(), null, 500, 500);
        }
    }

    private static void PostSizePoll()
    {
        try
        {
            var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) PollSizes();
            else dispatcher.Post((Action)(() => PollSizes()));
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[multi-window] size poll failed: " + ex.Message);
        }
    }

    private static void PollSizes()
    {
        var changed = false;
        foreach (var slot in new[] { VideoSlot, LiveSlot })
        {
            if (slot.Window is { IsClosed: false } window && CaptureSize(slot, window)) changed = true;
        }
        if (changed) ScheduleSizeSave();
        lock (SizeSaveGate)
        {
            if (VideoSlot.Window is not { IsClosed: false } && LiveSlot.Window is not { IsClosed: false })
            {
                _sizePollTimer?.Dispose();
                _sizePollTimer = null;
            }
        }
    }

    private static void FlushSizeSave()
    {
        string? patch = null;
        lock (SizeSaveGate)
        {
            _sizeSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            var parts = new List<string>();
            foreach (var slot in new[] { VideoSlot, LiveSlot })
            {
                if (!slot.SizeDirty) continue;
                slot.SizeDirty = false;
                var key = slot.Kind == "video" ? "detachedVideo" : "detachedLive";
                parts.Add("\"" + key + "\":{\"width\":"
                    + slot.NormalWidth.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"height\":"
                    + slot.NormalHeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}");
            }
            if (parts.Count > 0) patch = "{" + string.Join(",", parts) + "}";
        }
        if (patch is not null) _ = AppState.UpdateSettingsJsonAsync(patch);
    }

    private static WindowOptions PopupOptions(WindowManager manager, Size size)
    {
        var options = Application.Current?.MainWindowOptions.Clone() ?? new WindowOptions();
        options.Title = "BiliAwA";
        options.Size = size;
        options.MinWidth = 900;
        options.MinHeight = 560;
        options.MaxWidth = null;
        options.MaxHeight = null;
        options.ShowInTaskbar = true;
        options.ShowActivated = true;
        options.CanActivate = true;
        options.StartupLocation = WindowStartupLocation.Manual;
        // Cascade from the main window instead of covering it exactly.
        var anchor = manager.MainWindow;
        var offset = 40 + 34 * Math.Max(0, manager.Windows.Count - 1);
        options.Position = new Point(
            (anchor?.Position.X ?? 80) + offset,
            (anchor?.Position.Y ?? 60) + offset);
        return options;
    }
}
