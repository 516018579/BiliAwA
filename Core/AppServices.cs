using System.Diagnostics;

namespace BiliAwA.Core;

/// <summary>
/// Process-wide composition root: data dir, settings store, HTTP client and the
/// loopback media proxy. The UI calls <see cref="Initialize"/> once at startup
/// and <see cref="Start"/> when it is ready to load the saved account.
/// </summary>
public static class AppServices
{
    private static readonly object Mu = new();
    private static bool _initialized;
    private static bool _started;

    /// <summary>Streams live-room chat messages to the UI.</summary>
    public static event Action<LiveMsg>? LiveMessage;

    public static string DataDir { get; private set; } = DefaultDataDir();

    public static SettingsStore Settings { get; private set; } = null!;

    public static BiliClient Client { get; private set; } = null!;

    public static MediaServer Media { get; private set; } = null!;

    public static BiliService Bili { get; private set; } = null!;

    /// <summary>
    /// Data lives in a <c>data</c> folder next to the executable, so the whole
    /// program (including cookies and settings) stays portable with its folder.
    /// </summary>
    private static string DefaultDataDir() => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>The per-user location used by builds before the data dir moved beside the app.</summary>
    private static string LegacyDataDir()
    {
        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "BiliAwA");
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BiliAwA");
    }

    /// <summary>
    /// One-time move from the legacy per-user folder: when the new data dir has
    /// no settings yet, copy the old files over (the old folder is left as-is).
    /// </summary>
    private static void MigrateLegacyData()
    {
        try
        {
            var legacy = LegacyDataDir();
            if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(DataDir), StringComparison.Ordinal)) return;
            if (File.Exists(Path.Combine(DataDir, "settings.json"))) return;
            if (!File.Exists(Path.Combine(legacy, "settings.json"))) return;
            CopyDirectory(legacy, DataDir);
            Debug.WriteLine($"[app] migrated legacy data {legacy} -> {DataDir}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[app] cannot migrate legacy data: {ex.Message}");
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from))
        {
            // runtime/ holds the old AwAUI instance lock — never copy it.
            if (string.Equals(Path.GetFileName(dir), "runtime", StringComparison.OrdinalIgnoreCase)) continue;
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
        foreach (var file in Directory.EnumerateFiles(from))
        {
            var dest = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(dest)) File.Copy(file, dest);
        }
    }

    /// <summary>Creates the data dir and wires the object graph. Safe to call twice.</summary>
    public static void Initialize()
    {
        lock (Mu)
        {
            if (_initialized) return;

            try
            {
                Directory.CreateDirectory(DataDir);
                MigrateLegacyData();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[app] cannot create data dir {DataDir}: {ex.Message}");
            }

            Settings = new SettingsStore(DataDir);
            Client = new BiliClient(DataDir);
            Media = new MediaServer();
            Media.Start();
            Bili = new BiliService(Client, Settings, Media);
            _initialized = true;
        }
    }

    /// <summary>Starts the media server (idempotent) and refreshes the saved account.</summary>
    public static void Start()
    {
        Initialize();

        lock (Mu)
        {
            if (_started) return;
            _started = true;
        }

        try
        {
            Media.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[app] media server failed: {ex.Message}");
        }

        // Load the saved account in the background: the window should open even
        // when the network is down.
        _ = Task.Run(async () =>
        {
            try
            {
                await Bili.RefreshAccount().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[app] load account failed: {ex.Message}");
            }
        });
    }

    /// <summary>Raises <see cref="LiveMessage"/> for one live-room message.</summary>
    internal static void PublishLiveMessage(LiveMsg msg)
    {
        try
        {
            LiveMessage?.Invoke(msg);
        }
        catch (Exception ex)
        {
            // A broken handler must not kill the websocket loop.
            Debug.WriteLine($"[app] live message handler failed: {ex.Message}");
        }
    }

    /// <summary>Stops background work; the UI calls this when the window closes.</summary>
    public static void Shutdown()
    {
        lock (Mu)
        {
            if (!_initialized) return;
        }
        try
        {
            Bili?.LiveStopAllChats();
            Media?.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[app] shutdown failed: {ex.Message}");
        }
        LiveMessage = null;
    }
}
