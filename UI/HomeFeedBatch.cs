using System;
using System.Collections.Generic;

namespace BiliAwA.UI;

/// <summary>
/// Works out how many cards the current window shows from the real initial skeleton
/// layout, before the feed is committed to the page. Keeping this on layout geometry
/// means wide, tall, split or narrow windows each get the right initial batch.
/// </summary>
public static class HomeFeedBatch
{
    // A safety ceiling for pathological geometry (or a temporarily detached viewport).
    public const int MaxInitialPages = 8;

    /// <param name="grid">The rendered skeleton grid.</param>
    /// <param name="leadingCards">Hero/feature cards rendered outside the grid.</param>
    /// <param name="cardsPerPage">Visible cards a normal API page supplies.</param>
    /// <param name="actualRowPitch">Loaded-grid row pitch; skeletons can be shorter than real cards.</param>
    public static int PagesForGrid(Element grid, int leadingCards, int cardsPerPage, double actualRowPitch = 0, int extraCards = 0)
    {
        if (cardsPerPage <= 0 || !grid.IsAttached || !grid.IsRendered) return 1;
        var controller = grid.GetScrollContainer();
        var gridRect = grid.GetBoundingClientRect();
        if (controller == null || gridRect.Width <= 0 || gridRect.Height <= 0) return 1;
        var viewport = controller.Element?.GetBoundingClientRect() ?? default;
        var viewHeight = controller.ViewportSize.Height;
        if (viewHeight <= 0) viewHeight = viewport.Height;
        if (viewHeight <= 0) return 1;

        var top = double.PositiveInfinity;
        var cols = 0;
        var firstRowTop = double.NaN;
        var nextRowTop = double.PositiveInfinity;
        var firstCardHeight = 0.0;
        var tops = new List<double>();
        foreach (var child in grid.Children)
        {
            if (!child.IsAttached || !child.IsRendered) continue;
            var rect = child.GetBoundingClientRect();
            if (rect.Width <= 0.5 || rect.Height <= 0.5) continue;
            if (double.IsNaN(firstRowTop)) firstRowTop = rect.Top;
            if (Math.Abs(rect.Top - firstRowTop) < 1)
            {
                cols++;
                if (rect.Height > firstCardHeight) firstCardHeight = rect.Height;
            }
            else if (rect.Top > firstRowTop + 1 && rect.Top < nextRowTop)
            {
                nextRowTop = rect.Top;
            }
            tops.Add(rect.Top);
            if (rect.Top < top) top = rect.Top;
        }
        if (cols <= 0 || double.IsNaN(firstRowTop)) return 1;

        var rowPitch = nextRowTop < double.PositiveInfinity ? nextRowTop - firstRowTop : 0;
        // Skeletons often omit a final title line, so never let their pitch understate
        // the loaded cards and cause the last visible row to fall short.
        rowPitch = Math.Max(rowPitch, actualRowPitch);
        if (rowPitch <= 0) rowPitch = firstCardHeight + 20;
        if (rowPitch <= 0) return 1;

        // Measure in scroll-content coordinates so a retained scroll offset on tab
        // return still asks for every card through the bottom of the viewport.
        var viewTop = viewport.Height > 0 ? viewport.Top : 0;
        var contentTop = Math.Max(0, gridRect.Top - viewTop + controller.OffsetY);
        var visibleBottom = controller.OffsetY + viewHeight;
        var remaining = visibleBottom - contentTop;
        if (remaining <= 0) return 1;

        var rows = (int)Math.Ceiling(remaining / rowPitch);
        rows = Math.Clamp(rows, 1, 64);
        var slots = rows * cols;
        var pages = (int)Math.Ceiling((leadingCards + Math.Max(0, extraCards) + slots) / (double)cardsPerPage);
        return Math.Clamp(pages, 1, MaxInitialPages);
    }
}
