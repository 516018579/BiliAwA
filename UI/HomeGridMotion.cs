using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// Home gallery columns, following Cloudy's grid: every column is an equal share of the
/// available width. The count only changes when another column of at least the minimum
/// width fits, so cards stretch directly with the window. During a resize the current
/// column count is held while available width changes; once the resize has been quiet for
/// a moment the pending count commits as a normal layout change, letting card motion
/// animate to static destinations instead of chasing a target that moves under the pointer.
/// </summary>
public sealed class HomeGridMotion : IDisposable
{
    private const double ColumnGap = 16;
    private const double LandscapeMinWidth = 236;
    private const double PosterMinWidth = 168;
    private const int SettleMs = 110;

    private readonly Ref<Element> _grid;
    private readonly double _minWidth;
    private UIRoot? _root;
    private Element? _element;
    private IDisposable? _settleTimer;
    private int _columns;
    private double _width;
    private bool _disposed;

    public HomeGridMotion(Ref<Element> grid, bool poster = false)
    {
        _grid = grid;
        _minWidth = poster ? PosterMinWidth : LandscapeMinWidth;
    }

    public void Attach(UIRoot? root)
    {
        if (_disposed || root is null || ReferenceEquals(_root, root)) return;
        Detach();
        _root = root;
        root.LayoutCompleted += OnLayout;
    }

    /// <summary>Stop observing while the page is cached away; a later Attach resumes cleanly.</summary>
    public void Detach()
    {
        if (_root is not null) _root.LayoutCompleted -= OnLayout;
        _root = null;
        _settleTimer?.Dispose();
        _settleTimer = null;
        if (_element is not null) _element.SetStyleOverride("grid-template-columns", null);
        if (_element is not null) _element.SetStyleOverride("justify-content", null);
        _element = null;
        _columns = 0;
        _width = 0;
    }

    private void OnLayout(UIRoot root)
    {
        if (_disposed || _grid.Current is not { IsAttached: true } el) return;
        var available = el.BoundingRect.Width;
        if (available <= 0.01) return;
        var (columns, width) = Choose(available);

        if (!ReferenceEquals(el, _element) || _columns == 0)
        {
            _settleTimer?.Dispose();
            _settleTimer = null;
            ApplyGrid(el, columns, width);
            return;
        }

        // Same column count: the cards simply stretch at the same rate as the window.
        if (columns == _columns)
        {
            _settleTimer?.Dispose();
            _settleTimer = null;
            ApplyGrid(el, _columns, width);
            return;
        }

        var heldWidth = Math.Max(0, (available - ColumnGap * (_columns - 1)) / _columns);
        if (WindowResizeTracker.IsResizeFrame(root) && root.Clock is { } clock)
        {
            // Keep the old count for now and restart the quiet-period timer on every resize frame.
            ApplyGrid(el, _columns, heldWidth);
            _settleTimer?.Dispose();
            _settleTimer = clock.Schedule(TimeSpan.FromMilliseconds(SettleMs), Settle);
            return;
        }
        // A non-resize layout round may arrive while waiting for the timer (for example a
        // hover change or another pass in the same frame). It must not commit early.
        if (_settleTimer is not null)
        {
            ApplyGrid(el, _columns, heldWidth);
            return;
        }
        // A layout change unrelated to resizing (sidebar, navigation) still reflows at once.
        ApplyGrid(el, columns, width);
    }

    private void Settle()
    {
        _settleTimer = null;
        if (_disposed || _grid.Current is not { IsAttached: true } el || !ReferenceEquals(el, _element)) return;
        var available = el.BoundingRect.Width;
        if (available <= 0.01) return;
        var (columns, width) = Choose(available);
        ApplyGrid(el, columns, width);
    }

    private void ApplyGrid(Element el, int columns, double width)
    {
        if (ReferenceEquals(el, _element) && columns == _columns && Math.Abs(width - _width) < 0.001) return;
        _element = el;
        _columns = columns;
        _width = width;
        var value = "repeat(" + columns.ToString(CultureInfo.InvariantCulture) + ", "
            + width.ToString("0.###", CultureInfo.InvariantCulture) + "px)";
        el.SetStyleOverride("grid-template-columns", value);
        el.SetStyleOverride("justify-content", "center");
    }

    private (int Columns, double Width) Choose(double available)
    {
        var pitch = _minWidth + ColumnGap;
        // Same count as CSS auto-fill minmax(min, 1fr) would choose, but the equal share
        // is computed here so every column stretches or shrinks in lockstep with the grid.
        var columns = Math.Max(1, (int)Math.Floor((available + ColumnGap + 0.05) / pitch));
        var width = Math.Max(0, (available - ColumnGap * (columns - 1)) / columns);
        return (columns, width);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Detach();
        _disposed = true;
    }
}
