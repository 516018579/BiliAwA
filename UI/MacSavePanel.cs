#if BILIAWA_MACOS
using System.Runtime.InteropServices;

namespace BiliAwA.UI;

/// <summary>
/// Native AppKit save panel used by the danmaku export. AwAUI's macOS save picker calls
/// NSOpenPanel-only setters on an NSSavePanel, which raises an Objective-C exception and
/// terminates the process, so call the NSSavePanel API directly here.
/// </summary>
internal static class MacSavePanel
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Send0(nint self, nint selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Send1(nint self, nint selector, nint arg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetSelector(nint name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetClass(nint name);

    private delegate nint PoolPush();
    private delegate void PoolPop(nint pool);

    private static readonly nint ObjC = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
    private static readonly Send0 Msg0 = Bind<Send0>("objc_msgSend");
    private static readonly Send1 Msg1 = Bind<Send1>("objc_msgSend");
    private static readonly GetSelector Selector = Bind<GetSelector>("sel_registerName");
    private static readonly PoolPush PushPool = Bind<PoolPush>("objc_autoreleasePoolPush");
    private static readonly PoolPop PopPool = Bind<PoolPop>("objc_autoreleasePoolPop");
    private static readonly GetClass ClassOf = Bind<GetClass>("objc_getClass");
    private static readonly nint SavePanelClass = ClassName("NSSavePanel");
    private static readonly nint StringClass = ClassName("NSString");

    private static T Bind<T>(string symbol) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(ObjC, symbol));

    private static nint ClassName(string name)
    {
        var raw = Marshal.StringToCoTaskMemUTF8(name);
        try { return ClassOf(raw); }
        finally { Marshal.FreeCoTaskMem(raw); }
    }

    private static nint Sel(string name)
    {
        var raw = Marshal.StringToCoTaskMemUTF8(name);
        try { return Selector(raw); }
        finally { Marshal.FreeCoTaskMem(raw); }
    }

    private static nint NSString(string value)
    {
        var raw = Marshal.StringToCoTaskMemUTF8(value);
        try { return Msg1(StringClass, Sel("stringWithUTF8String:"), raw); }
        finally { Marshal.FreeCoTaskMem(raw); }
    }

    /// <summary>Shows the save panel and returns the chosen absolute path, or null when cancelled.</summary>
    public static async Task<string?> PickFileAsync(string title, string suggestedName)
    {
        var dispatcher = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return Show(title, suggestedName);
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            try { completion.TrySetResult(Show(title, suggestedName)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { completion.TrySetException(ex); }
        });
        return await completion.Task.ConfigureAwait(false);
    }

    private static string? Show(string title, string suggestedName)
    {
        var pool = PushPool();
        try
        {
            var panel = Msg0(SavePanelClass, Sel("savePanel"));
            if (panel == 0) return null;
            if (!string.IsNullOrEmpty(title))
            {
                var value = NSString(title);
                if (value != 0) Msg1(panel, Sel("setTitle:"), value);
            }
            if (!string.IsNullOrEmpty(suggestedName))
            {
                var value = NSString(suggestedName);
                if (value != 0) Msg1(panel, Sel("setNameFieldStringValue:"), value);
            }
            // NSModalResponseOK == 1. runModal spins AppKit's modal loop without returning to
            // AwAUI's dispatcher until the panel closes; cancellation returns 0.
            if (Msg0(panel, Sel("runModal")) != 1) return null;
            var url = Msg0(panel, Sel("URL"));
            if (url == 0) return null;
            var path = Msg0(url, Sel("path"));
            if (path == 0) return null;
            var utf8 = Msg0(path, Sel("UTF8String"));
            return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
        }
        finally { PopPool(pool); }
    }
}
#else
namespace BiliAwA.UI;

internal static class MacSavePanel
{
    public static Task<string?> PickFileAsync(string title, string suggestedName) =>
        Task.FromResult<string?>(null);
}
#endif
