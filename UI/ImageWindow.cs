using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace BiliAwA.UI;

/// <summary>
/// Picture viewer that lives in its own window. The playback page hosts a native
/// WebView above the AwAUI canvas, so an in-page lightbox would be hidden behind the
/// video; a separate window stays above it.
/// </summary>
public static class ImageWindow
{
    private static Window? s_window;
    private static ImageWindowHost? s_host;
    private static System.Threading.Timer? s_closeTimer;

    /// <summary>Opens (or replaces) the picture viewer window for the given images.</summary>
    public static void Show(List<string> images, int index, string title = "评论图片", Window? owner = null)
    {
        var list = images.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0) return;
        if (index < 0 || index >= list.Count) index = 0;

        var manager = Application.Current?.WindowManager;
        if (manager is null) return;

        // A viewer is already showing: swap the picture in place instead of closing and reopening.
        if (s_window is { IsClosed: false } open && s_host is not null)
        {
            CancelScheduledClose();
            s_host.Update(list, index, title);
            open.BringToFront();
            open.Activate();
            return;
        }

        var options = Application.Current?.MainWindowOptions.Clone() ?? new WindowOptions();
        options.Title = title;
        // Use the OS title bar (the player page overrides it with a custom one).
        options.Decorations = WindowDecorations.System;
        // Match the native title bar to the app theme instead of the OS appearance.
        options.Theme = AppState.IsDark ? (WindowTheme)2 : (WindowTheme)1;
        options.Size = new Size(1100, 800);
        options.MinWidth = 480;
        options.MinHeight = 360;
        options.MaxWidth = null;
        options.MaxHeight = null;
        options.ShowInTaskbar = true;
        options.ShowActivated = true;
        options.CanActivate = true;
        options.StartupLocation = WindowStartupLocation.Manual;
        // Centre over the window that hosts the playback page (which may be a detached player window).
        var anchor = owner is { IsClosed: false } ? owner : manager.MainWindow;
        var winW = Math.Min(1100, Math.Max(480, anchor?.ClientSize.Width ?? 1100));
        var winH = Math.Min(800, Math.Max(360, anchor?.ClientSize.Height ?? 800));
        options.Size = new Size(winW, winH);
        options.Position = new Point(
            (anchor?.Position.X ?? 80) + Math.Max(0, ((anchor?.ClientSize.Width ?? winW) - winW) / 2),
            (anchor?.Position.Y ?? 60) + Math.Max(0, ((anchor?.ClientSize.Height ?? winH) - winH) / 2));

        Window? window = null;
        var host = new ImageWindowHost
        {
            Images = list,
            Index = index,
            Title = title,
            ShowHeader = false,
            OnClose = () => window?.Close(),
        };
        window = new Window(options) { Content = host };
        s_window = window;
        s_host = host;
        var w = window;
        var wm = manager;
        // Switching to any other window (including clicking the playback window) dismisses the viewer.
        var armed = false;
        void OnActiveWindowChanged(Window? active)
        {
            if (ReferenceEquals(active, w)) { armed = true; return; }
            // Give a thumbnail click in another window a moment to request a new image;
            // Show() reuses this window when it arrives before the delay expires.
            if (armed && !w.IsClosed) ScheduleClose(w);
        }
        w.Closed += _ =>
        {
            wm.ActiveWindowChanged -= OnActiveWindowChanged;
            CancelScheduledClose();
            if (ReferenceEquals(s_window, w)) s_window = null;
            if (ReferenceEquals(s_host, host)) s_host = null;
        };
        wm.ActiveWindowChanged += OnActiveWindowChanged;
        manager.Show(window);
        window.BringToFront();
        window.Activate();
    }

    private static void ScheduleClose(Window window)
    {
        CancelScheduledClose();
        s_closeTimer = new System.Threading.Timer(_ =>
        {
            var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
            if (dispatcher is null) return;
            dispatcher.Post((Action)(() => { if (!window.IsClosed) window.Close(); }));
        }, null, 260, System.Threading.Timeout.Infinite);
    }

    private static void CancelScheduledClose()
    {
        s_closeTimer?.Dispose();
        s_closeTimer = null;
    }

    /// <summary>Installs the HTTP image resolver on this window's root and hosts the viewer.</summary>
    private sealed class ImageWindowHost : Component
    {
        public List<string> Images = new();
        public int Index;
        public string Title = "评论图片";
        public bool ShowHeader;
        public Action? OnClose;

        protected override void OnMount()
        {
            base.OnMount();
            RemoteImages.Install(Root);
        }

        public void Update(List<string> images, int index, string title)
        {
            Images = images;
            Index = index;
            Title = title;
            Invalidate();
        }

        protected override Node Build()
        {
            return new ImageLightbox
            {
                Images = Images,
                StartIndex = Index,
                Title = Title,
                ShowHeader = ShowHeader,
                OnClose = OnClose,
            };
        }
    }
}