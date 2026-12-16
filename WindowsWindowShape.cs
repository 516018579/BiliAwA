#if BILIAWA_WINDOWS
using System.Runtime.InteropServices;
using AwAUI.UI;

namespace BiliAwA;

/// <summary>
/// Shapes the borderless Win32 window with a native rounded region. AwAUI 0.2.16
/// renders Windows windows as opaque rectangles (TransparentBackground is a macOS
/// feature), so the region both clips the corners and lets the desktop show through.
/// The region follows resize and DPI changes and is removed while maximized/minimized.
/// </summary>
internal static class WindowsWindowShape
{
    // Slightly larger than the 18px CSS silhouette, matching the macOS native mask.
    private const double RadiusDip = 20.0;
    private const uint WmSize = 0x0005;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmNcDestroy = 0x0082;
    private static readonly UIntPtr SubclassId = new(0x42494C49);
    private static readonly SubclassProc RootedProc = OnMessage;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr region, bool redraw);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public static bool Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (window.Host?.Window is not AwAUI.Win32.Win32Window native) return false;
        var hwnd = native.Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (!SetWindowSubclass(hwnd, RootedProc, SubclassId, IntPtr.Zero)) return false;
        UpdateShape(hwnd);
        return true;
    }

    private static IntPtr OnMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (msg == WmNcDestroy)
        {
            RemoveWindowSubclass(hWnd, RootedProc, id);
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        var result = DefSubclassProc(hWnd, msg, wParam, lParam);
        if (msg == WmSize || msg == WmDpiChanged) UpdateShape(hWnd);
        return result;
    }

    private static void UpdateShape(IntPtr hwnd)
    {
        // Snap/maximized windows must fill the work area square; a minimized window needs no region.
        if (IsZoomed(hwnd) || IsIconic(hwnd))
        {
            SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }

        if (!GetWindowRect(hwnd, out var rect)) return;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return;

        var dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        var radius = (int)Math.Round(RadiusDip * dpi / 96.0);
        if (radius < 1) radius = 1;
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        if (region == IntPtr.Zero) return;
        if (SetWindowRgn(hwnd, region, true) == 0)
        {
            // Ownership only moves to the window when SetWindowRgn succeeds.
            DeleteObject(region);
        }
    }
}
#endif

