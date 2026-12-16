using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace BiliAwA;

/// <summary>
/// Keeps one BiliAwA process per signed-in user with an exclusive lock file.
/// Unlike a thread-owned mutex, an open file lock stays held for the lifetime
/// of the process even when the UI runtime moves work between threads. The
/// owner also publishes its PID so a later launch can raise its window.
/// </summary>
internal static class SingleInstance
{
    // Keep the exclusive handle open for the lifetime of the process.
    private static FileStream? _gate;
    private static string? _ownerFile;
    private static PosixSignalRegistration? _activationSignal;
    private static Action? _bringOwnerToFront;
    private static int _activationPending;

    // The lock must not live under Path.GetTempPath(): TMPDIR is inherited from
    // the launching process and differs between Finder, terminals, tests and
    // sandboxes. Each environment would otherwise lock a different file and
    // could start another full instance. Use the same per-user data root as the
    // rest of the app instead.
    private static string LockDirectory()
    {
        var dataDir = OperatingSystem.IsMacOS()
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "BiliAwA")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BiliAwA");
        return Path.Combine(dataDir, "runtime");
    }

    public static bool TryAcquire()
    {
        var user = UserKey();
        var dir = LockDirectory();
        Directory.CreateDirectory(dir);
        var lockPath = Path.Combine(dir, "instance-" + user + ".lock");

        FileStream gate;
        try
        {
            gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Another live BiliAwA holds the lock.
            return false;
        }

        _gate = gate;
        if (!OperatingSystem.IsWindows())
        {
            // Register before publishing the PID so a quick second launch can
            // wake this process. SIGWINCH is handled by .NET and is otherwise
            // ignored by this windowed app (and by default before registration).
            _activationSignal = PosixSignalRegistration.Create(PosixSignal.SIGWINCH, OnActivateSignal);
        }

        try
        {
            _ownerFile = Path.Combine(dir, "instance-" + user + ".pid");
            var staging = _ownerFile + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(staging, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(staging, _ownerFile, overwrite: true);
        }
        catch
        {
            // Publishing the PID only enables focusing the first window.
            _ownerFile = null;
        }

        return true;
    }

    private static string UserKey() =>
        Convert.ToHexString(Encoding.UTF8.GetBytes(Environment.UserName ?? "default"));

    /// <summary>Called by the owner once its main window can be raised.</summary>
    public static void EnableActivation(Action bringToFront)
    {
        Volatile.Write(ref _bringOwnerToFront, bringToFront);
        RaiseOwnerIfRequested();
    }

    private static void OnActivateSignal(PosixSignalContext context)
    {
        // The duplicate asks us to raise our own window. macOS only lets the
        // owning application bring itself to the foreground reliably.
        context.Cancel = true;
        Interlocked.Exchange(ref _activationPending, 1);
        RaiseOwnerIfRequested();
    }

    private static void RaiseOwnerIfRequested()
    {
        var activate = Volatile.Read(ref _bringOwnerToFront);
        if (activate is null || Interlocked.Exchange(ref _activationPending, 0) == 0)
        {
            return;
        }

        try
        {
            activate();
        }
        catch
        {
            // A failed focus request must not affect the running instance.
        }
    }

    /// <summary>Activates and raises the window of the already running instance.</summary>
    public static void ActivateExisting()
    {
        var pid = WaitForOwnerPid();
        if (pid <= 0 || pid == Environment.ProcessId)
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            {
                SendSignal(pid, 28); // SIGWINCH on both Darwin and Linux
            }
            else if (OperatingSystem.IsWindows())
            {
                ActivateWindows(pid);
            }
        }
        catch
        {
            // A failed focus request must not prevent the duplicate from exiting.
        }
    }

    private static int WaitForOwnerPid()
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                var dir = LockDirectory();
                var path = Path.Combine(dir, "instance-" + UserKey() + ".pid");
                if (File.Exists(path)
                    && int.TryParse(File.ReadAllText(path).Trim(), out var pid)
                    && pid > 0)
                {
                    using var owner = Process.GetProcessById(pid);
                    if (!owner.HasExited)
                    {
                        return pid;
                    }
                }
            }
            catch
            {
                // The first instance may still be writing its PID file.
            }

            Thread.Sleep(15);
        }

        return 0;
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SendSignal(int pid, int signal);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    private static void ActivateWindows(int pid)
    {
        using var process = Process.GetProcessById(pid);
        var hwnd = process.MainWindowHandle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        const int restore = 9;
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, restore);
        }

        SetForegroundWindow(hwnd);
    }
}
