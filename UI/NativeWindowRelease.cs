using System.Runtime.InteropServices;

namespace BiliAwA.UI;

internal readonly record struct NativeWindowRefs(nint Window, nint View, nint Delegate)
{
    public bool Valid => Window != 0;
}

/// <summary>
/// Sends the releases AwAUI 0.3.16's macOS backend never sends after a window closes.
///
/// The backend creates the NSWindow, the AwAUIView content view and the AwAUIWindowDelegate
/// with alloc/init (each one owned reference) and sets releasedWhenClosed:NO, but OnWillClose
/// only removes them from its registries - it never sends the matching release. The managed
/// Window is collected, so heap snapshots show only the open windows, while the native window,
/// view, delegate, CAMetalLayer and its IOSurface drawables stay alive. A closed live window
/// keeps three 3064x1500 surfaces (~54 MB) forever and a video window three 3352x1550 surfaces
/// (~60 MB), which is why opening and closing player windows grows the footprint towards 1 GB.
///
/// The handles must be captured while the window is open (TryGetPlatformHandle returns null
/// once AwAUI has marked it closed). The releases are posted to the UI dispatcher so they run
/// after OnWillClose has finished touching the layer and the platform registries.
/// </summary>
internal static class NativeWindowRelease
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint SendSelector(nint target, nint selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint RegisterSelector(string name);

    private static bool _initialized;
    private static SendSelector? _send;
    private static nint _releaseSelector;
    private static nint _contentViewSelector;
    private static nint _delegateSelector;

    public static NativeWindowRefs Capture(Window? window)
    {
        if (!OperatingSystem.IsMacOS() || window is null) return default;
        try
        {
            var handle = window.TryGetPlatformHandle();
            if (handle is not { IsValid: true } native || native.Handle == 0) return default;
            if (!string.Equals(native.HandleDescriptor, "NSWindow", StringComparison.Ordinal)) return default;
            if (!EnsureInitialized() || _send is null) return default;

            var view = Call(native.Handle, _contentViewSelector);
            var del = Call(native.Handle, _delegateSelector);
            return new NativeWindowRefs(native.Handle, view, del);
        }
        catch
        {
            return default;
        }
    }

    /// <summary>Sends the creation references' releases after the current close callback unwinds.</summary>
    public static void Release(NativeWindowRefs refs)
    {
        if (!OperatingSystem.IsMacOS() || !refs.Valid) return;
        if (!EnsureInitialized() || _send is null) return;
        try
        {
            var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
            if (dispatcher is not null)
            {
                // Give AppKit's close teardown (layer removal, WebView, pending autoreleases)
                // a moment to finish before releasing; releasing inside the Closed callback
                // can race with references AppKit is still handing around.
                _ = new System.Threading.Timer(
                    _ => dispatcher.Post((Action)(() => DoRelease(refs))),
                    null,
                    350,
                    System.Threading.Timeout.Infinite);
            }
            else
            {
                DoRelease(refs);
            }
        }
        catch
        {
            // Never let a platform quirk break window closing; the worst case is the
            // pre-existing leak instead of a crash.
        }
    }

    private static void DoRelease(NativeWindowRefs refs)
    {
        try
        {
            if (refs.Window != 0) Call(refs.Window, _releaseSelector);
            if (refs.View != 0) Call(refs.View, _releaseSelector);
            if (refs.Delegate != 0) Call(refs.Delegate, _releaseSelector);
        }
        catch
        {
        }
    }

    private static nint Call(nint target, nint selector)
    {
        if (target == 0 || selector == 0 || _send is null) return 0;
        return _send(target, selector);
    }

    private static bool EnsureInitialized()
    {
        if (_initialized) return _send is not null;
        _initialized = true;
        try
        {
            var objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
            _send = Marshal.GetDelegateForFunctionPointer<SendSelector>(
                NativeLibrary.GetExport(objc, "objc_msgSend"));
            var register = Marshal.GetDelegateForFunctionPointer<RegisterSelector>(
                NativeLibrary.GetExport(objc, "sel_registerName"));
            _releaseSelector = register("release");
            _contentViewSelector = register("contentView");
            _delegateSelector = register("delegate");
            return true;
        }
        catch
        {
            _send = null;
            return false;
        }
    }
}
