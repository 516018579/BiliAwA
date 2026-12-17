using System;
using System.Runtime.InteropServices;

namespace BiliAwA.UI;

/// <summary>
/// Keeps a native child view on the rectangle the browser just laid out for it.
/// AwAUI already positions the WKWebView on width changes, but a window-height-only resize
/// leaves its bottom-origin clip frame at the old Y. The video then rides up into the title
/// bar instead of moving with the player placeholder. The native frame is also applied here
/// in the same layout pass so it does not trail behind the shell during a drag.
/// </summary>
internal static class MacNativeViewFrames
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public double X, Y, Width, Height;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate NativeRect ReadFrame(IntPtr view, IntPtr selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WriteFrame(IntPtr view, IntPtr selector, NativeRect frame);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SendView(IntPtr view, IntPtr selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr RegisterSelector(string name);

    private static readonly IntPtr ObjC = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
    private static readonly IntPtr FrameSelector = Register("frame");
    private static readonly IntPtr SetFrameSelector = Register("setFrame:");
    private static readonly IntPtr SuperviewSelector = Register("superview");
    private static readonly ReadFrame Read = Bind<ReadFrame>("objc_msgSend");
    private static readonly WriteFrame Write = Bind<WriteFrame>("objc_msgSend");
    private static readonly SendView Send = Bind<SendView>("objc_msgSend");

    private static IntPtr Register(string name)
    {
        var register = Bind<RegisterSelector>("sel_registerName");
        return register(name);
    }

    private static T Bind<T>(string symbol) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(ObjC, symbol));

    /// <summary>
    /// Aligns the WKWebView and its clipping superview with the laid-out host. All coordinates
    /// are in the window content view, whose origin is bottom-left on macOS.
    /// </summary>
    public static void TrySync(IntPtr webView, double hostX, double hostTop, double width, double height)
    {
        if (webView == IntPtr.Zero || width <= 0 || height <= 0) return;
        try
        {
            var clip = Send(webView, SuperviewSelector);
            if (clip == IntPtr.Zero) return;
            var root = Send(clip, SuperviewSelector);
            if (root == IntPtr.Zero) return;
            var rootFrame = Read(root, FrameSelector);
            var wantedClip = new NativeRect
            {
                X = hostX,
                Y = rootFrame.Height - hostTop - height,
                Width = width,
                Height = height,
            };
            // The WKWebView fills the clip view; the clip is what moves with the player.
            var wantedChild = new NativeRect { Width = width, Height = height };
            if (!Close(Read(clip, FrameSelector), wantedClip))
                Write(clip, SetFrameSelector, wantedClip);
            if (!Close(Read(webView, FrameSelector), wantedChild))
                Write(webView, SetFrameSelector, wantedChild);
        }
        catch (Exception)
        {
            // A platform quirk must never take down the player; AwAUI keeps managing the view.
        }
    }

    private static bool Close(NativeRect a, NativeRect b) =>
        Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01
        && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;
}
