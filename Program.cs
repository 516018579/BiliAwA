using System;
using System.IO;
using AwAUI;
using AwAUI.Desktop;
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

        // Default to the hardware GPU renderer; --software opts out on every platform.
        // On Windows, AwAUI 0.2.19's D3D11 backend can crash in native code when a rapid
        // flurry of WM_SIZE resizes reaches it (including with layout animations off).
        // WindowsWindowShape coalesces those notifications so the GPU renderer receives
        // only the settled size instead of every intermediate size. (--gpu remains a
        // harmless explicit spelling of the default.)
        bool preferGpu = Array.IndexOf(args, "--software") < 0;
#if BILIAWA_WINDOWS
        if (preferGpu)
        {
            // WindowsWindowShape.EnableGpuResizeCoalescing(); // 暂时注释：关闭 GPU resize 的 150ms 合并延迟
        }
#endif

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
                ShowInTaskbar = true,
            })
            .ConfigureHost((host, ctx) =>
            {
                _ = ctx;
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
    // Windows keeps the default rectangular window and only installs the
    // resize/stability helpers.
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
        else if (OperatingSystem.IsWindows())
        {
#if BILIAWA_WINDOWS
            WindowsWindowShape.Apply(window);
#endif
        }
    }
}
