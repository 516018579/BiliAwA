using System;
using System.IO;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;
using BiliAwA.Core;

namespace BiliAwA;

public static class Program
{
    private static void Log(string message) => ProgramLog.Write(message);

    // WebView2 is a COM control and must be created on an STA UI thread.
    [STAThread]
    public static int Main(string[] args)
    {
        if (!SingleInstance.TryAcquire(args))
        {
            // A second launch reuses the open window instead of creating another
            // renderer, WebView, media server and background sync loop.
            SingleInstance.Release();
            return 0;
        }

        // Chromium only exposes HEVC in Media Source Extensions when platform
        // (hardware) decoding is available. Bilibili's 4K live tiers exist only as
        // HEVC, so the player's hls.js + MSE pipeline needs the platform decoder:
        // keep hardware video decoding on (do not append --disable-accelerated-video-decode)
        // and enable PlatformHEVCDecoderSupport. WebView2 reads this variable when it
        // creates the browser process, so set it here and preserve any flags an
        // external launcher already supplied.
        if (OperatingSystem.IsWindows())
        {
            const string hevcFeature = "PlatformHEVCDecoderSupport";
            var browserArgs = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") ?? "";
            if (browserArgs.IndexOf(hevcFeature, StringComparison.OrdinalIgnoreCase) < 0)
            {
                // Fold the feature into an existing --enable-features list instead of
                // appending a second switch (which would override the launcher's list).
                var enableFeatures = System.Text.RegularExpressions.Regex.Match(browserArgs, @"--enable-features=(\S+)");
                if (enableFeatures.Success)
                {
                    var insertAt = enableFeatures.Index + "--enable-features=".Length + enableFeatures.Groups[1].Length;
                    browserArgs = browserArgs.Insert(insertAt, "," + hevcFeature);
                }
                else
                {
                    var trimmed = browserArgs.TrimEnd();
                    browserArgs = (trimmed.Length > 0 ? trimmed + " " : "") + "--enable-features=" + hevcFeature;
                }
                Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", browserArgs);
            }
        }

        // Keep a small crash log next to the app's own data so a failure on a user
        // machine is diagnosable without a debugger attached.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log("UNHANDLED " + (e.ExceptionObject as Exception));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("UNOBSERVED " + e.Exception);
            e.SetObserved();
        };

        // A page mounts dozens of image tiles at once. AwAUI resolves images synchronously and
        // the local image proxy needs pool continuations to finish those requests. With a floor
        // of 64 a cold weekly grid blocked its own completions and waited on pool injection for
        // seconds, so leave enough ready workers for the largest poster grids.
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 256), Math.Max(io, 64));

        AppServices.Initialize();
        // Windows loads the player over the loopback HTTP server instead of a string
        // document: it gets a real, secure 127.0.0.1 origin for MSE and avoids the
        // NavigateToString size limit. The macOS WKWebView keeps its inline document.
        if (OperatingSystem.IsWindows())
        {
            AppServices.Media.PlayerPage = () => BiliAwA.UI.PlayerHtml.Content;
        }

        // AwAUI ships the platform WebView backends as separate packages and does not
        // auto-register them; without this the video player fails with
        // WebViewFailureReason.BackendNotRegistered and renders an empty surface.
#if BILIAWA_MACOS
        AwAUI.WebView.WebViewRegistry.RegisterDefault(new AwAUI.WebView.MacOS.MacWebViewBackend());
#elif BILIAWA_WINDOWS
        AwAUI.WebView.WebViewRegistry.RegisterDefault(new AwAUI.WebView.Win32.Win32WebViewBackend());
#endif

        // Hardware rendering is the default on every platform. --software opts
        // into the software rasterizer (which may use native ClearType on
        // Windows for opaque, unclipped text); --gpu stays accepted as the
        // explicit hardware choice. The AwAUI 0.2.22 resize-crash workaround
        // hooks remain removed.
        bool forceSoftware = Array.IndexOf(args, "--software") >= 0;
        bool preferGpu = !forceSoftware;

        // AwAUI's macOS GPU backend defaults to a triple-buffered CAMetalLayer. A
        // full-size Retina window keeps one full IOSurface per drawable, so the third
        // buffer costs tens of megabytes for a mostly idle window. The backend also
        // supports double buffering; use it unless the environment explicitly asks
        // for another count (for example AWAUI_METAL_MAX_DRAWABLES=3).
        if (OperatingSystem.IsMacOS() && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AWAUI_METAL_MAX_DRAWABLES")))
            Environment.SetEnvironmentVariable("AWAUI_METAL_MAX_DRAWABLES", "2");

        var builder = AwAppBuilder.Create()
            .UseGpuRenderer(preferGpu)
            .UseWindowOptions(new WindowOptions
            {
                Title = "BiliAwA",
                Icon = BiliAwA.UI.AppIcon.Shared,
                Size = new Size(1320, 905),
                MinWidth = 390,
                MinHeight = 844,
                // Native AppKit/Win32 window frame with our custom title bar content
                // extended into it; the OS keeps ownership of the traffic lights/caption.
                Decorations = WindowDecorations.ExtendClientArea,
                // Keep the host window opaque. A maximized transparent 5K window
                // makes WindowServer composite the whole display continuously
                // (GPU pinned at 100% while idle), so trade the rounded window
                // corners for idle GPU and use the opaque desktop backdrop.
                TransparentBackground = false,
                // Opt into subpixel (LCD) glyph coverage where the renderer can
                // honour it; AwAUI still falls back to grayscale otherwise.
                TextAntialiasing = TextAntialiasingMode.Auto,
                ShowInTaskbar = true,
            })
            .ConfigureHost((host, ctx) =>
            {
                // The Win32 host defaults to the classic (always-visible) scrollbar.
                // BiliAwA follows the native overlay scrollbar: fade out at rest,
                // reveal on scroll and widen on hover.
                host.Pipeline.ScrollbarStyle = ScrollbarStyle.Overlay;

                // F12 opens the built-in DevTools panel. The panel is attached to the
                // real window host so it can dock next to the app and inspect the
                // AwAUI scene; --devtools opens it immediately on launch.
                // Trimmed/AOT release builds compile diagnostics out behind the
                // AwAUI.Diagnostics.Enabled feature switch, and attaching then throws.
                DevToolsPanel? devTools = null;
                try
                {
                    devTools = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
                }
                catch (InvalidOperationException)
                {
                    // Diagnostics are disabled in this build; the app runs without F12.
                }
                if (devTools is not null && Array.IndexOf(args, "--devtools") >= 0) devTools.Open();
                // Enumerate installed font families in the background so the first
                // settings render does not wait for the OS font catalogue.
                _ = Task.Run(() => BiliAwA.UI.FontCatalog.Installed);
            });

        try
        {
            return builder.RunApplication(new BiliApplication(args), args);
        }
        catch (Exception ex)
        {
            Log("RUN FAILED " + ex);
            throw;
        }
    }
}

public static class ProgramLog
{
    private static readonly object Gate = new();

    private static string FilePath
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = OperatingSystem.IsMacOS()
                ? Path.Combine(home, "Library", "Logs", "BiliAwA")
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BiliAwA",
                    "Logs");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "crash.log");
        }
    }

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // A crash logger must never throw.
        }
    }
}

public sealed class BiliApplication : Application
{
    private readonly string[] _args;
    private Window? _mainWindow;
    private System.Threading.Timer? _placementTimer;
    private readonly object _placementGate = new();
    private double _placementWidth, _placementHeight, _placementX, _placementY;
    private bool _placementDirty, _placementKnown;

    public BiliApplication(string[] args)
    {
        _args = args;
    }

    public override void Initialize()
    {
        ShadcnTheme.Register();

    }

    public override void OnFrameworkInitializationCompleted()
    {
        AppServices.Start();

        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                var saved = AppServices.Settings.Current.MainWindow;
                var options = new WindowOptions
                {
                    Title = "BiliAwA",
                    Icon = BiliAwA.UI.AppIcon.Shared,
                    Size = new Size((float)saved.Width, (float)saved.Height),
                    MinWidth = 390,
                    MinHeight = 844,
                    Decorations = WindowDecorations.ExtendClientArea,
                    // Opaque on every platform: see the note at UseWindowOptions.
                    TransparentBackground = false,
                    TextAntialiasing = TextAntialiasingMode.Auto,
                    ShowInTaskbar = true,
                };
                if (saved.X is double sx && saved.Y is double sy)
                {
                    options.StartupLocation = WindowStartupLocation.Manual;
                    options.Position = new Point((float)sx, (float)sy);
                }
                var window = new Window(options)
                {
                    Content = new WindowRoot { Context = WindowContext.Main },
                };
                // A later launch signals this instance; it raises its own window
                // (restoring it first if it was minimized).
                window.Opened += _ =>
                {
                    if (window.CurrentScreen is { } screen) window.EnsureOnScreen(screen);
                    SingleInstance.EnableActivation(window.BringToFront);
                    ScheduleStartupTrim();
                };
                desktop.MainWindow = window;
                AttachMainWindowPlacement(window);
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new WindowRoot { Context = WindowContext.Main };
                break;
        }
    }

    /// <summary>
    /// The first frame builds and then discards a large amount of style, layout and
    /// image data (the initial skeletons especially), which leaves dead objects in
    /// the large-object heap. A single compacting collection shortly after the first
    /// feed settles returns those pages to the OS instead of keeping them for the
    /// lifetime of the process. StartupMemory debounces this with the feed's own
    /// post-load request so slow networks still get trimmed after their first cards.
    /// </summary>
    private static void ScheduleStartupTrim()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(2500)).ConfigureAwait(false);
                UI.StartupMemory.RequestTrim();
            }
            catch (Exception ex)
            {
                ProgramLog.Write("[memory] startup trim failed: " + ex.Message);
            }
        });
    }

    private void AttachMainWindowPlacement(Window window)
    {
        _mainWindow = window;
        window.PositionChanged += _ => CaptureMainWindowPlacement();
        window.StateChanged += _ => CaptureMainWindowPlacement();
        window.Deactivated += _ => CaptureMainWindowPlacement();
        window.Closed += _ =>
        {
            CaptureMainWindowPlacement();
            FlushMainWindowPlacement();
            _placementTimer?.Dispose();
            _placementTimer = null;
            _mainWindow = null;
        };
        _placementTimer = new System.Threading.Timer(_ => PollMainWindowPlacement(), null, 500, 500);
        CaptureMainWindowPlacement();
    }

    private void PollMainWindowPlacement()
    {
        try
        {
            var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                CaptureMainWindowPlacement();
                FlushMainWindowPlacement();
            }
            else
            {
                dispatcher.Post((Action)(() =>
                {
                    CaptureMainWindowPlacement();
                    FlushMainWindowPlacement();
                }));
            }
        }
        catch (Exception ex)
        {
            ProgramLog.Write("[window] placement poll failed: " + ex.Message);
        }
    }

    /// <summary>Only normal-state bounds are remembered; maximized/fullscreen is not persisted.</summary>
    private void CaptureMainWindowPlacement()
    {
        if (_mainWindow is not { IsClosed: false } window) return;
        if (window.WindowState != WindowState.Normal) return;
        var size = window.ClientSize;
        if (size.Width < 390 || size.Height < 844) return;
        var pos = window.Position;
        lock (_placementGate)
        {
            if (_placementKnown
                && Math.Abs(_placementWidth - size.Width) < 0.5
                && Math.Abs(_placementHeight - size.Height) < 0.5
                && Math.Abs(_placementX - pos.X) < 0.5
                && Math.Abs(_placementY - pos.Y) < 0.5) return;
            _placementWidth = size.Width;
            _placementHeight = size.Height;
            _placementX = pos.X;
            _placementY = pos.Y;
            _placementKnown = true;
            _placementDirty = true;
        }
    }

    private void FlushMainWindowPlacement()
    {
        string json;
        lock (_placementGate)
        {
            if (!_placementDirty || !_placementKnown) return;
            _placementDirty = false;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            json = "{\"mainWindow\":{\"width\":"
                + _placementWidth.ToString("0.###", inv)
                + ",\"height\":" + _placementHeight.ToString("0.###", inv)
                + ",\"x\":" + _placementX.ToString("0.###", inv)
                + ",\"y\":" + _placementY.ToString("0.###", inv)
                + "}}";
        }
        try { AppServices.Settings.Update(json); }
        catch (Exception ex) { ProgramLog.Write("[window] save placement failed: " + ex.Message); }
    }

}
