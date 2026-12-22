using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BiliAwA.UI;

/// <summary>
/// Measures and clears the WKWebView/WebView2 network cache that the embedded player fills with
/// video segments, and runs the size-based automatic cleanup.
///
/// AwAUI 0.3.1 leaves <c>WebViewInstance.ClearBrowsingDataAsync</c> at its no-op base
/// implementation on macOS and Windows, so macOS talks to WebKit's <c>WKWebsiteDataStore</c>
/// directly through the Objective-C runtime. Only the memory and disk caches are removed;
/// cookies, local storage and app settings stay untouched.
/// </summary>
public static class WebViewCache
{
    /// <summary>Threshold choices offered in the settings page, in megabytes.</summary>
    public static readonly int[] Limits = { 32, 64, 128, 256 };

    private static readonly object Gate = new();
    private static AwAUI.Threading.IDispatcher? _ui;
    private static System.Threading.Timer? _timer;
    private static int _shells;
    private static bool _started;
    private static bool _clearing;
    private static long _lastCheckTicks = long.MinValue / 2;

    /// <summary>Raised with the freshly measured cache size after it may have changed.</summary>
    public static event Action<long>? Changed;

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        var kb = bytes / 1024d;
        if (kb < 1024) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        var mb = kb / 1024d;
        if (mb < 1024) return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        return (mb / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>Starts the periodic size check. Call once on the UI thread when the shell mounts.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            _shells++;
            if (_started) return;
            _started = true;
        }
        _ui = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
        // A short delay lets the first window paint before the (one-off) WebKit lookup.
        _lastCheckTicks = long.MinValue / 2;
        _timer = new System.Threading.Timer(_ => PostCheck(), null, TimeSpan.FromSeconds(6), TimeSpan.FromMinutes(2));
    }

    /// <summary>Stops the periodic check when the shell unmounts.</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (_shells > 0) _shells--;
            if (_shells > 0) return;
            if (!_started) return;
            _started = false;
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Asks for an automatic check after a player page closed (throttled).</summary>
    public static void RequestCheck()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) < 20_000) return;
        PostCheck();
    }

    private static void PostCheck()
    {
        var ui = _ui;
        if (ui is null) return;
        lock (Gate)
        {
            if (!_started) return;
        }
        if (ui.CheckAccess()) _ = CheckAsync();
        else ui.Post((Action)(() => _ = CheckAsync()));
    }

    private static async Task CheckAsync()
    {
        try
        {
            Interlocked.Exchange(ref _lastCheckTicks, Environment.TickCount64);
            if (_clearing) return;
            var settings = AppServices.Settings.Current.WebViewCache;
            var bytes = Measure();
            RaiseChanged(bytes);
            if (!settings.AutoClear) return;
            if (bytes < (long)settings.MaxSizeMB * 1024L * 1024L) return;
            // Clearing while a player is attached could interrupt the stream it is fetching.
            // The next timer tick (or the player unmounting) retries once the page is gone.
            if (PlayerHost.HasPlayer) return;
            // Automatic cleanup is silent by design: the settings page still shows the
            // fresh size through Changed, and only the manual button reports a toast.
            if (!await ClearCoreAsync()) return;
            var after = Measure();
            RaiseChanged(after);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[webview-cache] auto check failed: " + ex);
        }
    }

    /// <summary>Clears the cache immediately (settings button) and reports the freed space.</summary>
    public static async Task<bool> ClearManuallyAsync()
    {
        var before = Measure();
        var ok = await ClearCoreAsync();
        var after = Measure();
        RaiseChanged(after);
        if (ok)
            AppState.Toast("已清理 WebView 缓存，释放 " + FormatBytes(Math.Max(0, before - after)));
        else
            AppState.Toast("清理 WebView 缓存失败");
        return ok;
    }

    private static async Task<bool> ClearCoreAsync()
    {
        lock (Gate)
        {
            if (_clearing) return false;
            _clearing = true;
        }
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    if (await Mac.ClearAsync().ConfigureAwait(false)) return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[webview-cache] native clear failed: " + ex);
                }
            }
            // Fallback (and the Windows path): drop the cache directories from disk. The caller
            // only reaches this while no player surface is attached.
            return DeleteCacheDirectories();
        }
        finally
        {
            _clearing = false;
        }
    }

    private static void RaiseChanged(long bytes)
    {
        var handlers = Changed;
        if (handlers is null) return;
        var ui = _ui;
        if (ui is null || ui.CheckAccess()) handlers(bytes);
        else ui.Post((Action)(() => handlers.Invoke(bytes)));
    }

    /// <summary>Current on-disk size of the WebView network cache in bytes.</summary>
    public static long Measure()
    {
        long total = 0;
        try
        {
            foreach (var dir in CacheDirectories()) total += DirectoryBytes(dir);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[webview-cache] measure failed: " + ex.Message);
        }
        return total;
    }

    private static IEnumerable<string> CacheDirectories()
    {
        if (OperatingSystem.IsMacOS())
            return Mac.StoreCacheDirectories();
        if (OperatingSystem.IsWindows())
            return WindowsCacheDirectories();
        return Array.Empty<string>();
    }

    private static long DirectoryBytes(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[webview-cache] size walk failed: " + ex.Message);
        }
        return total;
    }

    private static bool DeleteCacheDirectories()
    {
        var removed = false;
        foreach (var dir in CacheDirectories())
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); removed = true; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                             .OrderByDescending(path => path.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                removed = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[webview-cache] delete failed: " + ex.Message);
            }
        }
        return removed;
    }

    // ---------- Windows (WebView2) ----------

    /// <summary>Where the Win32 backend puts its WebView2 profile (see PlayerHost).</summary>
    private static string WindowsProfileRoot() => Path.Combine(AppServices.DataDir, "webview");

    private static IEnumerable<string> WindowsCacheDirectories()
    {
        var root = Path.Combine(WindowsProfileRoot(), "EBWebView");
        yield return Path.Combine(root, "Default", "Cache");
        yield return Path.Combine(root, "Default", "Code Cache");
        yield return Path.Combine(root, "Default", "GPUCache");
        yield return Path.Combine(root, "Default", "DawnCache");
        yield return Path.Combine(root, "Default", "DawnGraphiteCache");
        yield return Path.Combine(root, "GPUCache");
        yield return Path.Combine(root, "DawnCache");
        yield return Path.Combine(root, "DawnGraphiteCache");
    }

    // ---------- macOS (WKWebView) ----------

    /// <summary>
    /// Minimal Objective-C bridge to WebKit's default <c>WKWebsiteDataStore</c>. The nested
    /// class is only initialized the first time macOS code touches it.
    /// </summary>
    private static class Mac
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BlockDescriptor
        {
            public nuint Reserved;
            public nuint Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlockLiteral
        {
            public nint Isa;
            public int Flags;
            public int Reserved;
            public nint Invoke;
            public nint Descriptor;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint Send0(nint self, nint sel);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint Send1(nint self, nint sel, nint arg);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SendVoid3(nint self, nint sel, nint a, nint b, nint c);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint RegisterSelector(nint name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint GetClass(nint name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint PoolPush();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void PoolPop(nint pool);

        private static readonly nint Objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
        private static readonly Send0 Msg0 = Bind<Send0>("objc_msgSend");
        private static readonly Send1 Msg1 = Bind<Send1>("objc_msgSend");
        private static readonly SendVoid3 MsgVoid3 = Bind<SendVoid3>("objc_msgSend");
        private static readonly RegisterSelector Selector = Bind<RegisterSelector>("sel_registerName");
        private static readonly GetClass ClassOf = Bind<GetClass>("objc_getClass");
        private static readonly PoolPush PushPool = Bind<PoolPush>("objc_autoreleasePoolPush");
        private static readonly PoolPop PopPool = Bind<PoolPop>("objc_autoreleasePoolPop");
        private static readonly nint WebKitHandle = LoadWebKit();
        private static readonly nint GlobalBlockIsa = LoadGlobalBlockIsa();
        private static readonly nint Descriptor = MakeDescriptor();
        // The completion block must outlive the send call: it is handed to WebKit and invoked
        // after an IPC round-trip. Keep it in unmanaged memory instead of a stack local (which
        // is already clobbered by the time WebKit calls it).
        private static readonly nint BlockStorage = CreateBlock();

        private static readonly Dictionary<string, nint> Selectors = new(StringComparer.Ordinal);

        private static TaskCompletionSource<bool>? _completion;

        private static nint LoadWebKit()
        {
            NativeLibrary.TryLoad("/System/Library/Frameworks/WebKit.framework/WebKit", out var handle);
            return handle;
        }

        private static nint LoadGlobalBlockIsa()
        {
            if (NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var handle)
                && NativeLibrary.TryGetExport(handle, "_NSConcreteGlobalBlock", out var address))
                return address;
            return 0;
        }

        private static unsafe nint MakeDescriptor()
        {
            var pointer = Marshal.AllocHGlobal(sizeof(BlockDescriptor));
            *(BlockDescriptor*)pointer = new BlockDescriptor
            {
                Reserved = 0,
                Size = (nuint)sizeof(BlockLiteral),
            };
            return pointer;
        }

        private static unsafe nint CreateBlock()
        {
            if (GlobalBlockIsa == 0) return 0;
            var pointer = Marshal.AllocHGlobal(sizeof(BlockLiteral));
            *(BlockLiteral*)pointer = new BlockLiteral
            {
                Isa = GlobalBlockIsa,
                Flags = 0x10000000, // BLOCK_IS_GLOBAL
                Reserved = 0,
                Invoke = (nint)(delegate* unmanaged[Cdecl]<nint, void>)(&OnCleared),
                Descriptor = Descriptor,
            };
            return pointer;
        }

        private static T Bind<T>(string symbol) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Objc, symbol));

        private static nint Sel(string name)
        {
            if (Selectors.TryGetValue(name, out var cached)) return cached;
            var raw = Marshal.StringToHGlobalAnsi(name);
            try
            {
                var selector = Selector(raw);
                Selectors[name] = selector;
                return selector;
            }
            finally
            {
                Marshal.FreeHGlobal(raw);
            }
        }

        private static nint NSString(string value)
        {
            var raw = Marshal.StringToHGlobalAnsi(value);
            try
            {
                return Msg1(ClassOf(Sel("NSString")), Sel("stringWithUTF8String:"), raw);
            }
            finally
            {
                Marshal.FreeHGlobal(raw);
            }
        }

        private static string BundleIdentifier()
        {
            try
            {
                var bundle = Msg0(ClassOf(Sel("NSBundle")), Sel("mainBundle"));
                if (bundle == 0) return "";
                var ident = Msg0(bundle, Sel("bundleIdentifier"));
                if (ident == 0) return "";
                var utf8 = Msg0(ident, Sel("UTF8String"));
                return utf8 == 0 ? "" : Marshal.PtrToStringUTF8(utf8) ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// The default WKWebsiteDataStore stores its disk cache under
        /// <c>~/Library/Caches/&lt;bundle id&gt;/WebKit/NetworkCache</c>. The bundle id depends on
        /// how the app was started (apphost / dotnet host / published bundle), so resolve it at
        /// runtime and fall back to the process name and the app name.
        /// </summary>
        public static IEnumerable<string> StoreCacheDirectories()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var ids = new List<string>();
            void Add(string? id)
            {
                if (string.IsNullOrEmpty(id) || ids.Contains(id!, StringComparer.Ordinal)) return;
                ids.Add(id!);
            }
            Add(BundleIdentifier());
            Add(Process.GetCurrentProcess().ProcessName);
            Add("BiliAwA");
            foreach (var id in ids)
            {
                var dir = Path.Combine(home, "Library", "Caches", id, "WebKit", "NetworkCache");
                if (!Directory.Exists(dir)) continue;
                yield return dir;
                yield break;
            }
            yield return Path.Combine(home, "Library", "Caches", ids[0], "WebKit", "NetworkCache");
        }

        /// <summary>
        /// Removes the memory and disk cache from the default data store via
        /// <c>-[WKWebsiteDataStore removeDataOfTypes:modifiedSince:completionHandler:]</c>.
        /// Returns false when WebKit could not be reached (the caller then falls back to files).
        /// </summary>
        public static async Task<bool> ClearAsync()
        {
            if (WebKitHandle == 0 || BlockStorage == 0) return false;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _completion = completion;
            if (!SendClearRequest()) return false;
            var winner = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            return ReferenceEquals(winner, completion.Task) && completion.Task.IsCompletedSuccessfully && completion.Task.Result;
        }

        /// <summary>Builds the ObjC objects and hands the removal request to WebKit.</summary>
        private static unsafe bool SendClearRequest()
        {
            var pool = PushPool();
            try
            {
                var store = Msg0(ClassOf(Sel("WKWebsiteDataStore")), Sel("defaultDataStore"));
                if (store == 0) return false;
                var disk = NSString("WKWebsiteDataTypeDiskCache");
                var memory = NSString("WKWebsiteDataTypeMemoryCache");
                var set = Msg1(ClassOf(Sel("NSSet")), Sel("setWithObject:"), disk);
                set = Msg1(set, Sel("setByAddingObject:"), memory);
                var date = Msg0(ClassOf(Sel("NSDate")), Sel("distantPast"));
                MsgVoid3(store, Sel("removeDataOfTypes:modifiedSince:completionHandler:"), set, date, BlockStorage);
                return true;
            }
            finally
            {
                PopPool(pool);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnCleared(nint block) => _completion?.TrySetResult(true);
    }
}
