#if BILIAWA_MACOS
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AwAUI.UI;

namespace BiliAwA;

/// <summary>
/// Rounds the native macOS window backing layer. AwAUI 0.2.16 only clips its
/// GPU swap chain in software, so opaque pixels otherwise cover the transparent
/// corners of the styled shell. The native mask makes those corners truly clear.
/// </summary>
internal static class MacWindowShape
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";

    // Slightly larger than the 18px CSS silhouette so antialiasing along the
    // old square renderer edge stays outside the visible window.
    private const double RadiusPoints = 20.0;

    [DllImport(ObjectiveC)]
    private static extern IntPtr sel_registerName(string selector);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendPointer(IntPtr receiver, IntPtr selector);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern void SendBool(IntPtr receiver, IntPtr selector, byte value);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern void SendCGFloat(IntPtr receiver, IntPtr selector, double value);

    [SupportedOSPlatform("macos")]
    public static void Apply(Window window)
    {
        if (window.Host?.Window is not AwAUI.MacOS.MacWindow macWindow)
        {
            return;
        }

        var view = macWindow.ViewHandle;
        if (view == IntPtr.Zero)
        {
            return;
        }

        var layer = SendPointer(view, sel_registerName("layer"));
        if (layer == IntPtr.Zero)
        {
            return;
        }

        SendBool(layer, sel_registerName("setMasksToBounds:"), 1);
        SendCGFloat(layer, sel_registerName("setCornerRadius:"), RadiusPoints);
    }
}
#endif
