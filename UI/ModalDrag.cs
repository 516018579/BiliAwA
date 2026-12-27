using System.Globalization;
using System.Runtime.CompilerServices;
using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Drag-by-surface for in-page modal dialogs. The Shell forwards its pointer events
/// here, so every <c>.modal</c> inside a <c>.modal-veil</c> is draggable by default:
/// pressing on any non-interactive part of the dialog and moving the pointer moves
/// the dialog with it. The move is a transform override on the dialog, so the
/// centered veil layout is untouched and a freshly opened dialog always starts
/// centered again. Pages hosting the native WebView (video / live) are skipped by
/// the Shell — their dialogs are anchored inside the page and never drag.
/// </summary>
internal static class ModalDrag
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed class Offset
    {
        public double X;
        public double Y;
    }

    private static readonly ConditionalWeakTable<Element, Offset> Offsets = new();

    private static Element? _modal;
    private static Offset? _offset;
    private static long _pointerId;
    private static double _startX;
    private static double _startY;
    private static double _baseX;
    private static double _baseY;

    public static void Down(PointerEvent e)
    {
        if (_modal is not null || !e.IsPrimary) return;
        if (e.PointerType == PointerType.Mouse && e.Button != PointerButtons.Left) return;
        if (e.Target is not { } target) return;

        var modal = FindModal(target);
        if (modal is null || HitsInteractive(target, modal)) return;

        var offset = Offsets.GetValue(modal, static _ => new Offset());
        _modal = modal;
        _offset = offset;
        _pointerId = e.PointerId;
        _startX = e.Position.X;
        _startY = e.Position.Y;
        _baseX = offset.X;
        _baseY = offset.Y;
        modal.SetPointerCapture(e.PointerId);
        // The opening animation owns `transform` while it runs (fill-mode: both),
        // so drop it once the user starts moving the dialog.
        modal.SetStyleOverride("animation", "none");
    }

    public static void Move(PointerEvent e)
    {
        if (_modal is not { } modal || _offset is not { } offset) return;
        if (e.PointerId != _pointerId) return;

        var x = _baseX + (e.Position.X - _startX);
        var y = _baseY + (e.Position.Y - _startY);
        if (x == offset.X && y == offset.Y) return;
        offset.X = x;
        offset.Y = y;
        modal.SetStyleOverride("transform",
            "translate(" + x.ToString("0.###", Inv) + "px," + y.ToString("0.###", Inv) + "px)");
    }

    public static void Up(PointerEvent e) => Finish(e.PointerId);

    public static void Cancel(PointerEvent e) => Finish(e.PointerId);

    private static void Finish(long pointerId)
    {
        if (_modal is not { } modal || pointerId != _pointerId) return;
        if (modal.HasPointerCapture(_pointerId)) modal.ReleasePointerCapture(_pointerId);
        _modal = null;
        _offset = null;
        _pointerId = 0;
    }

    /// <summary>The nearest <c>.modal</c> around the target, but only when it lives in a <c>.modal-veil</c>.</summary>
    private static Element? FindModal(Element target)
    {
        Element? modal = null;
        for (var e = target; e is not null; e = e.Parent)
        {
            if (e.HasClass("modal"))
            {
                modal = e;
                break;
            }
            if (e.HasClass("modal-veil")) return null;
        }
        if (modal is null) return null;
        for (var e = modal.Parent; e is not null; e = e.Parent)
            if (e.HasClass("modal-veil")) return modal;
        return null;
    }

    /// <summary>Controls keep their own pointer handling; everything else drags the dialog.</summary>
    private static bool HitsInteractive(Element target, Element modal)
    {
        for (var e = target; e is not null && !ReferenceEquals(e, modal); e = e.Parent)
        {
            switch (e.Tag)
            {
                case "button":
                case "input":
                case "textarea":
                case "select":
                case "option":
                case "a":
                case "label":
                    return true;
            }
            if (e.GetAttribute("data-no-drag") is not null) return true;
        }
        return false;
    }
}
