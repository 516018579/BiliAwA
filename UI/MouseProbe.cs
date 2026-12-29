using System;
using System.Runtime.InteropServices;

namespace BiliAwA.UI;

/// <summary>
/// Reads the global cursor position and left-button state for splitter drags. A native
/// WebView paints above the shell and swallows DOM pointer moves once the cursor crosses the
/// video surface, so the drag keeps following the OS cursor without freezing or hiding it.
/// </summary>
internal static class MouseProbe
{
    public static bool TryGetCursorX(out double x)
    {
        if (OperatingSystem.IsMacOS()) return Mac.TryGetCursorX(out x);
        if (OperatingSystem.IsWindows())
        {
            if (GetCursorPos(out var point))
            {
                x = point.X;
                return true;
            }
        }
        x = 0;
        return false;
    }

    public static bool LeftButtonDown()
    {
        if (OperatingSystem.IsMacOS()) return Mac.LeftButtonDown();
        if (OperatingSystem.IsWindows()) return (GetAsyncKeyState(0x01) & 0x8000) != 0;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    /// <summary>AppKit lookups only initialize when the first cursor probe runs on macOS.</summary>
    private static class Mac
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct CGPoint
        {
            public double X;
            public double Y;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr ClassLookup(string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr SelectorRegister(string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate CGPoint SendPoint(IntPtr receiver, IntPtr selector);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nuint SendNUInt(IntPtr receiver, IntPtr selector);

        private static readonly IntPtr ObjC = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
        private static readonly SelectorRegister RegisterSelector =
            Marshal.GetDelegateForFunctionPointer<SelectorRegister>(NativeLibrary.GetExport(ObjC, "sel_registerName"));
        private static readonly ClassLookup LookupClass =
            Marshal.GetDelegateForFunctionPointer<ClassLookup>(NativeLibrary.GetExport(ObjC, "objc_getClass"));
        private static readonly SendPoint SendPointMessage =
            Marshal.GetDelegateForFunctionPointer<SendPoint>(NativeLibrary.GetExport(ObjC, "objc_msgSend"));
        private static readonly SendNUInt SendNUIntMessage =
            Marshal.GetDelegateForFunctionPointer<SendNUInt>(NativeLibrary.GetExport(ObjC, "objc_msgSend"));
        private static readonly IntPtr NSEventClass = LookupClass("NSEvent");
        private static readonly IntPtr MouseLocationSelector = RegisterSelector("mouseLocation");
        private static readonly IntPtr PressedMouseButtonsSelector = RegisterSelector("pressedMouseButtons");

        public static bool TryGetCursorX(out double x)
        {
            if (NSEventClass == IntPtr.Zero) { x = 0; return false; }
            x = SendPointMessage(NSEventClass, MouseLocationSelector).X;
            return true;
        }

        public static bool LeftButtonDown() =>
            NSEventClass != IntPtr.Zero
            && (SendNUIntMessage(NSEventClass, PressedMouseButtonsSelector) & 1) != 0;
    }
}
