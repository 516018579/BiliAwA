using System.Runtime.InteropServices;

namespace BiliAwA.UI;

/// <summary>
/// macOS zooms a window with a ~0.3s native animation that repaints the entire window on
/// every frame. On the heavy home feed AwAUI can only manage ~7fps for that animation, which
/// reads as a stutter on restore. Turning off AppKit's zoom animation for the main window
/// makes maximize / restore land in one frame; the card grid then supplies the motion with
/// its own spring transition.
/// </summary>
internal static class MacWindowAnimation
{
    private const long AnimationBehaviorNone = 2;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SendSelector(IntPtr target, IntPtr selector, IntPtr argument);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr RegisterSelector(string name);

    private static readonly IntPtr ObjC = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
    private static readonly IntPtr SetAnimationBehaviorSelector = Register("setAnimationBehavior:");

    private static IntPtr Register(string name)
    {
        var register = Marshal.GetDelegateForFunctionPointer<RegisterSelector>(
            NativeLibrary.GetExport(ObjC, "sel_registerName"));
        return register(name);
    }

    /// <summary>Disables the native zoom animation for the AwAUI NSWindow, when available.</summary>
    public static void DisableZoomAnimation(Window? window)
    {
        if (!OperatingSystem.IsMacOS() || window is null) return;
        try
        {
            var handle = window.TryGetPlatformHandle();
            if (handle is not { IsValid: true } native || native.Handle == IntPtr.Zero) return;
            if (!string.Equals(native.HandleDescriptor, "NSWindow", StringComparison.Ordinal)) return;
            var send = Marshal.GetDelegateForFunctionPointer<SendSelector>(
                NativeLibrary.GetExport(ObjC, "objc_msgSend"));
            send(native.Handle, SetAnimationBehaviorSelector, new IntPtr(AnimationBehaviorNone));
        }
        catch
        {
            // Never let a platform quirk break window chrome; keep AwAUI's default animation.
        }
    }
}
