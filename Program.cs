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
        if (!SingleInstance.TryAcquire())
        {
            // A second launch reuses the open window instead of creating another
            // renderer, WebView, media server and background sync loop.
            SingleInstance.ActivateExisting();
            return 0;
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
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
            .UseWindowOptions(new WindowOptions
            {
                Title = "BiliAwA",
                Icon = BiliAwA.UI.AppIcon.Shared,
                Size = new Size(1320, 905),
                MinWidth = 390,
                MinHeight = 844,
                Decorations = WindowDecorations.None,
                // macOS composites transparent pixels; Windows is clipped natively instead.
                TransparentBackground = OperatingSystem.IsMacOS(),
                // Opt into subpixel (LCD) glyph coverage where the renderer can
                // honour it; AwAUI still falls back to grayscale otherwise.
                TextAntialiasing = TextAntialiasingMode.Auto,
                ShowInTaskbar = true,
            })
            .ConfigureHost((host, ctx) =>
            {
                // F12 opens the built-in DevTools panel. The panel is attached to the
                // real window host so it can dock next to the app and inspect the
                // AwAUI scene; --devtools opens it immediately on launch.
                var devTools = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
                if (Array.IndexOf(args, "--devtools") >= 0) devTools.Open();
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
                    Decorations = WindowDecorations.None,
                    TransparentBackground = OperatingSystem.IsMacOS(),
                    TextAntialiasing = TextAntialiasingMode.Auto,
                    ShowInTaskbar = true,
                })
                {
                    Content = new Shell(),
                };
                // The native surface is created when the window opens, so its host
                // is not available until the Opened callback runs.
                window.Opened += ConfigureTransparentWindow;
                // A later launch signals this instance; it raises its own window
                // (restoring it first if it was minimized).
                window.Opened += _ => SingleInstance.EnableActivation(window.BringToFront);
                desktop.MainWindow = window;
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new Shell();
                break;
        }
    }

    // AwAUI clears every frame to opaque white by default. macOS clears
    // transparently and clips the native backing layer to the rounded shell;
    // Windows keeps the default rectangular window.
    internal static void ConfigureTransparentWindow(Window window)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (window.Host is { } host)
            {
                host.ClearColor = AwAUI.Color.Transparent;
            }
#if BILIAWA_MACOS
            MacWindowShape.Apply(window);
#endif
        }
    }
}
