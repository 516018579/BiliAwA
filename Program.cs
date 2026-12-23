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

        // WebView2 windows share one GPU process. With hardware video decoding
        // enabled, playing two videos at once (for example a live stream and a
        // VOD) can stall both decoders even though the pages and the media proxy
        // remain responsive. Decode in software instead, while keeping GPU
        // compositing and AwAUI's own renderer setting unchanged. WebView2 reads
        // this variable when it creates the browser process, so set it here and
        // preserve any flags an external launcher already supplied.
        if (OperatingSystem.IsWindows())
        {
            const string disableHardwareDecode = "--disable-accelerated-video-decode";
            var browserArgs = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS");
            if (string.IsNullOrWhiteSpace(browserArgs))
                browserArgs = disableHardwareDecode;
            else if (browserArgs.IndexOf(disableHardwareDecode, StringComparison.OrdinalIgnoreCase) < 0)
                browserArgs += " " + disableHardwareDecode;
            Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", browserArgs);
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

        // A page mounts dozens of image tiles at once. With the default pool the HTTP
        // continuations queue behind decode work and a playurl call can sit for seconds, so
        // keep a generous floor of worker threads.
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), Math.Max(io, 64));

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
                var window = new Window(new WindowOptions
                {
                    Title = "BiliAwA",
                    Icon = BiliAwA.UI.AppIcon.Shared,
                    Size = new Size(1320, 905),
                    MinWidth = 390,
                    MinHeight = 844,
                    Decorations = WindowDecorations.ExtendClientArea,
                    // Opaque on every platform: see the note at UseWindowOptions.
                    TransparentBackground = false,
                    TextAntialiasing = TextAntialiasingMode.Auto,
                    ShowInTaskbar = true,
                })
                {
                    Content = new WindowRoot { Context = WindowContext.Main },
                };
                // A later launch signals this instance; it raises its own window
                // (restoring it first if it was minimized).
                window.Opened += _ => SingleInstance.EnableActivation(window.BringToFront);
                desktop.MainWindow = window;
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new WindowRoot { Context = WindowContext.Main };
                break;
        }
    }

}
