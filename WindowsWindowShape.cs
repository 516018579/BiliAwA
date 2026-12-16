#if BILIAWA_WINDOWS
using System.Runtime.InteropServices;
using AwAUI.UI;

namespace BiliAwA;

/// <summary>
/// Keeps the borderless Win32 window stable under GPU resize storms by coalescing
/// WM_SIZE notifications. Resizing is handled in the UI (Shell.awaui hot zones
/// calling Window.BeginDragResize). Straight edge cursors come from CSS; the
/// four corner cursors are supplied here until AwAUI's diagonal CursorShape
/// values ship in a NuGet release.
/// </summary>
internal static class WindowsWindowShape
{
    private const uint WmSize = 0x0005;
    private const uint WmTimer = 0x0113;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmSetCursor = 0x0020;
    private const int HtClient = 1;
    private const int IdcSizeNwse = 32642;
    private const int IdcSizeNesw = 32643;
    private const double CornerWidthDip = 30.0;
    private const double NorthEastCornerHeightDip = 11.0;
    private const uint SizeRestored = 0;
    private static readonly IntPtr ResizeTimerId = new(0x42494C4A);
    private static readonly IntPtr CursorTimerId = new(0x42494C4B);
    // Released AwAUI maps diagonal CSS cursors to Arrow, and its UI thread calls
    // SetCursor(Arrow) a frame after WM_SETCURSOR when entering a corner from an
    // edge. Re-apply the native corner cursor briefly so that frame cannot win.
    private const int CursorCorrectionIntervalMs = 8;
    private const int CursorCorrectionTicks = 24;
    private static bool _cursorTimerRunning;
    private static int _cursorCorrectionTicks;
    // Long enough to span a drag's stream of WM_SIZE notifications, short enough that the
    // final frame lands promptly after the mouse is released.
    private const int GpuResizeCoalesceDelayMs = 150;
    // 0 forwards every resize immediately (software renderer); --gpu enables coalescing.
    private static int _resizeCoalesceDelayMs;
    private static bool _hasPendingResize;
    private static IntPtr _pendingResizeLParam;
    private static IntPtr _sizeNwseCursor;
    private static IntPtr _sizeNeswCursor;
    private static readonly UIntPtr SubclassId = new(0x42494C49);
    private static readonly SubclassProc RootedProc = OnMessage;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, IntPtr timerProc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);

    /// <summary>
    /// AwAUI 0.2.19's D3D11 swapchain can crash in native code when WM_SIZE resizes arrive
    /// faster than frames complete. On the opt-in GPU path, hold intermediate
    /// WM_SIZE(SIZE_RESTORED) notifications and forward only the latest once input settles.
    /// The rounded region is refreshed when the trailing notification is forwarded.
    /// </summary>
    internal static void EnableGpuResizeCoalescing()
    {
        _resizeCoalesceDelayMs = GpuResizeCoalesceDelayMs;
    }

    public static bool Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (window.Host?.Window is not AwAUI.Win32.Win32Window native) return false;
        var hwnd = native.Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (!SetWindowSubclass(hwnd, RootedProc, SubclassId, IntPtr.Zero)) return false;
        return true;
    }

    private static IntPtr OnMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (msg == WmSetCursor && (lParam.ToInt64() & 0xFFFF) == HtClient)
        {
            if (TryGetCornerCursor(hWnd, out var cornerCursor))
            {
                SetCursor(cornerCursor);
                StartCursorCorrection(hWnd);
                return new IntPtr(1);
            }
            StopCursorCorrection(hWnd);
        }

        if (msg == WmTimer && wParam == CursorTimerId)
        {
            if (TryGetCornerCursor(hWnd, out var cornerCursor))
            {
                SetCursor(cornerCursor);
                if (--_cursorCorrectionTicks > 0) return IntPtr.Zero;
            }
            StopCursorCorrection(hWnd);
            return IntPtr.Zero;
        }

        if (msg == WmNcDestroy)
        {
            StopCursorCorrection(hWnd);
            if (_hasPendingResize)
            {
                KillTimer(hWnd, (UIntPtr)ResizeTimerId);
                _hasPendingResize = false;
            }
            RemoveWindowSubclass(hWnd, RootedProc, id);
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        if (_resizeCoalesceDelayMs > 0)
        {
            if (msg == WmSize)
            {
                if (wParam == (IntPtr)SizeRestored)
                {
                    _pendingResizeLParam = lParam;
                    _hasPendingResize = true;
                    if (SetTimer(hWnd, (UIntPtr)ResizeTimerId, (uint)_resizeCoalesceDelayMs, IntPtr.Zero) != UIntPtr.Zero)
                    {
                        return IntPtr.Zero;
                    }
                    _hasPendingResize = false;
                }
                else if (_hasPendingResize)
                {
                    KillTimer(hWnd, (UIntPtr)ResizeTimerId);
                    _hasPendingResize = false;
                }
            }
            else if (msg == WmTimer && wParam == ResizeTimerId)
            {
                KillTimer(hWnd, (UIntPtr)ResizeTimerId);
                if (!_hasPendingResize) return IntPtr.Zero;
                _hasPendingResize = false;
                var trailingLParam = _pendingResizeLParam;
                _pendingResizeLParam = IntPtr.Zero;
                return DefSubclassProc(hWnd, WmSize, (IntPtr)SizeRestored, trailingLParam);
            }
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private static void StartCursorCorrection(IntPtr hWnd)
    {
        _cursorCorrectionTicks = CursorCorrectionTicks;
        if (_cursorTimerRunning) return;
        _cursorTimerRunning = SetTimer(
            hWnd,
            (UIntPtr)CursorTimerId,
            CursorCorrectionIntervalMs,
            IntPtr.Zero) != UIntPtr.Zero;
    }

    private static void StopCursorCorrection(IntPtr hWnd)
    {
        if (!_cursorTimerRunning) return;
        KillTimer(hWnd, (UIntPtr)CursorTimerId);
        _cursorTimerRunning = false;
        _cursorCorrectionTicks = 0;
    }

    private static bool TryGetCornerCursor(IntPtr hWnd, out IntPtr cursor)
    {
        cursor = IntPtr.Zero;
        if (IsZoomed(hWnd)) return false;
        if (!GetClientRect(hWnd, out var rect) || !GetCursorPos(out var point)) return false;
        if (!ScreenToClient(hWnd, ref point)) return false;

        var dpi = GetDpiForWindow(hWnd);
        if (dpi == 0) dpi = 96;
        var scale = dpi / 96.0;
        var corner = CornerWidthDip * scale;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var x = point.X;
        var y = point.Y;

        if (x < corner && y < corner)
        {
            cursor = GetCursorHandle(ref _sizeNwseCursor, IdcSizeNwse);
            return cursor != IntPtr.Zero;
        }
        if (x < corner && y >= height - corner)
        {
            cursor = GetCursorHandle(ref _sizeNeswCursor, IdcSizeNesw);
            return cursor != IntPtr.Zero;
        }
        if (x >= width - corner && y < NorthEastCornerHeightDip * scale)
        {
            cursor = GetCursorHandle(ref _sizeNeswCursor, IdcSizeNesw);
            return cursor != IntPtr.Zero;
        }
        if (x >= width - corner && y >= height - corner)
        {
            cursor = GetCursorHandle(ref _sizeNwseCursor, IdcSizeNwse);
            return cursor != IntPtr.Zero;
        }
        return false;
    }

    private static IntPtr GetCursorHandle(ref IntPtr cache, int cursorId)
    {
        if (cache == IntPtr.Zero)
        {
            cache = LoadCursorW(IntPtr.Zero, new IntPtr(cursorId));
        }
        return cache;
    }

}
#endif
