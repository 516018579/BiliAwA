using AwAUI.Graphics;

namespace BiliAwA.UI;

/// <summary>
/// Circular theme reveal, modelled on cloudy's themeReveal effect: the window as it was is
/// frozen before the palette changes, the new theme paints underneath, and the new frame is
/// uncovered through a circle growing out of the control that switched it. The old and new
/// frames are read back from AwAUI's software surface, so this uses no extra native surface
/// and cannot disturb the D3D11 present path.
/// </summary>
public sealed class ThemeRevealLayer : Component
{
    private const double GrowMs = 460;
    private const double CaptureDelayMs = 48;
    private const double TickMs = 15;
    private const double CaptureRetryMs = 24;
    private const double CaptureDeadlineMs = 320;

    private enum RevealPhase
    {
        Idle,
        Covering,
        Playing,
    }

    private static ThemeRevealLayer? s_active;
    private static readonly Dictionary<UIRoot, ThemeRevealLayer> s_layers = new();
    private static UIRoot? s_originRoot;
    private static ThemeRevealLayer? s_pendingLayer;
    private static float s_originX;
    private static float s_originY;
    private static bool s_hasOrigin;

    private readonly Ref<Element> _surface = new();
    private UIRoot? _root;
    private UIClock? _clock;
    private Bitmap? _oldFrame;
    private Bitmap? _newFrame;
    private IDisposable? _timer;
    private RevealPhase _phase;
    private int _generation;
    private double _startedAtMs;
    private float _originX;
    private float _originY;
    private float _paintWidth;
    private float _paintHeight;
    private bool _geometryChanged;

    /// <summary>
    /// Remembers the logical window position of the control that asked for a theme change.
    /// The reveal starts from this point; without one it grows from the window centre.
    /// </summary>
    public static void SetOrigin(UIRoot? root, float x, float y)
    {
        s_originRoot = root;
        s_originX = x;
        s_originY = y;
        s_hasOrigin = true;
    }

    /// <summary>
    /// Freezes the presented frame before AppState applies a new theme. Returns null when
    /// there is nothing to animate (not mounted, no presented frame, or a reveal is already
    /// running -- a second switch while busy therefore applies immediately, as in cloudy).
    /// </summary>
    public static Bitmap? BeforeThemeChange()
    {
        var layer = ResolveLayer();
        s_pendingLayer = layer;
        if (layer is null) return null;
        var root = layer._root ?? layer.Root;
        if (root is null) return null;
        if (layer._phase != RevealPhase.Idle)
        {
            layer.FinishReveal();
            return null;
        }
        try
        {
            return root.CaptureSnapshot();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Shows the frozen frame over the newly applied theme and starts the reveal.</summary>
    public static void AfterThemeChange(Bitmap? oldFrame)
    {
        var layer = s_pendingLayer ?? ResolveLayer();
        s_pendingLayer = null;
        if (layer is null || oldFrame is null)
        {
            oldFrame?.Dispose();
            layer?.CancelReveal();
            return;
        }
        layer.BeginReveal(oldFrame);
    }

    /// <summary>The window that asked for the switch owns the reveal, not whichever window mounted last.</summary>
    private static ThemeRevealLayer? ResolveLayer()
    {
        if (s_originRoot is not null && s_layers.TryGetValue(s_originRoot, out var layer)) return layer;
        return s_active;
    }

    protected override Node Build()
    {
        return new DrawingSurface
        {
            Key = "theme-reveal-surface",
            Class = "theme-reveal",
            Ref = _surface,
            Draw = PaintReveal,
            ClipToBounds = false,
        };
    }

    protected override void OnMount()
    {
        base.OnMount();
        _root = Root;
        _clock = _root?.Clock;
        if (_root is not null) s_layers[_root] = this;
        s_active = this;
        HideSurface();
    }

    protected override void OnUnmount()
    {
        if (_root is not null && s_layers.TryGetValue(_root, out var registered) && ReferenceEquals(registered, this))
            s_layers.Remove(_root);
        if (ReferenceEquals(s_originRoot, _root)) s_originRoot = null;
        if (ReferenceEquals(s_pendingLayer, this)) s_pendingLayer = null;
        if (ReferenceEquals(s_active, this)) s_active = null;
        ++_generation;
        CancelTimer();
        DisposeFrames();
        _phase = RevealPhase.Idle;
        base.OnUnmount();
    }

    private DrawingSurfaceElement? Surface
    {
        get
        {
            if (_surface.Current is DrawingSurfaceElement surface) return surface;
            return null;
        }
    }

    private double NowMs => _clock?.Now.TotalMilliseconds ?? Environment.TickCount64;

    private void BeginReveal(Bitmap oldFrame)
    {
        DisposeFrames();
        CancelTimer();
        _oldFrame = oldFrame;
        _phase = RevealPhase.Covering;
        _geometryChanged = false;
        _paintWidth = 0;
        _paintHeight = 0;
        if (s_hasOrigin)
        {
            _originX = s_originX;
            _originY = s_originY;
            s_hasOrigin = false;
        }
        else
        {
            _originX = float.NaN;
            _originY = float.NaN;
        }

        _startedAtMs = NowMs;
        var generation = ++_generation;
        ShowSurface();
        Surface?.InvalidatePaint();
        Schedule(CaptureDelayMs, () => CaptureNewFrame(generation));
    }

    private void Schedule(double delayMs, Action callback)
    {
        CancelTimer();
        if (_clock is not null)
        {
            _timer = _clock.Schedule(TimeSpan.FromMilliseconds(delayMs), () =>
            {
                _timer = null;
                callback();
            });
            return;
        }
        // The root always exposes a clock in a live window; this only keeps the state
        // machine safe in a headless test double without one.
        _timer = new System.Threading.Timer(_ => callback(), null, (int)delayMs, Timeout.Infinite);
    }

    private void CancelTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void DisposeFrames()
    {
        _oldFrame?.Dispose();
        _oldFrame = null;
        _newFrame?.Dispose();
        _newFrame = null;
    }

    private void ShowSurface()
    {
        var surface = Surface;
        if (surface is null) return;
        surface.SetStyleOverride("display", "block");
    }

    private void HideSurface()
    {
        var surface = Surface;
        if (surface is null) return;
        surface.SetStyleOverride("display", "none");
    }

    private void CaptureNewFrame(int generation)
    {
        if (generation != _generation || _phase != RevealPhase.Covering) return;
        var root = _root ?? Root;
        if (root is null)
        {
            FinishReveal(generation);
            return;
        }

        Bitmap? fresh = null;
        try
        {
            var surface = Surface;
            HashSet<Element>? exclude = surface is null ? null : new HashSet<Element> { surface };
            fresh = root.CaptureSubtreeSnapshot(root.RootElement, null, null, exclude);
        }
        catch
        {
            fresh = null;
        }

        if (generation != _generation)
        {
            fresh?.Dispose();
            return;
        }
        if (fresh is null)
        {
            if (NowMs - _startedAtMs < CaptureDeadlineMs)
            {
                Schedule(CaptureRetryMs, () => CaptureNewFrame(generation));
            }
            else
            {
                FinishReveal(generation);
            }
            return;
        }

        _newFrame = fresh;
        _phase = RevealPhase.Playing;
        _startedAtMs = NowMs;
        _geometryChanged = false;
        Surface?.InvalidatePaint();
        Schedule(TickMs, () => OnTick(generation));
    }

    private void OnTick(int generation)
    {
        if (generation != _generation || _phase != RevealPhase.Playing) return;
        if (_geometryChanged || NowMs - _startedAtMs >= GrowMs)
        {
            FinishReveal(generation);
            return;
        }
        Surface?.InvalidatePaint();
        Schedule(TickMs, () => OnTick(generation));
    }

    private void CancelReveal()
    {
        if (_phase != RevealPhase.Idle) FinishReveal();
    }

    /// <summary>Ends the reveal, leaving the live new-theme surface visible underneath.</summary>
    private void FinishReveal(int? generation = null)
    {
        if (generation is int expected && expected != _generation) return;
        ++_generation;
        CancelTimer();
        _phase = RevealPhase.Idle;
        HideSurface();
        DisposeFrames();
        _geometryChanged = false;
    }

    private void PaintReveal(DrawingSurfacePaintContext context)
    {
        if (_phase == RevealPhase.Idle || _oldFrame is null) return;
        var content = context.ContentBox;
        var width = content.Width;
        var height = content.Height;
        if (width <= 0 || height <= 0) return;
        if (_paintWidth > 0 && (MathF.Abs(width - _paintWidth) > 0.5f || MathF.Abs(height - _paintHeight) > 0.5f))
        {
            _geometryChanged = true;
        }
        _paintWidth = width;
        _paintHeight = height;

        var dc = context.DrawingContext;
        var whole = new Rect(0, 0, width, height);
        if (_phase == RevealPhase.Covering || _newFrame is null)
        {
            dc.DrawImage(_oldFrame, whole);
            return;
        }

        var elapsed = Math.Max(0, NowMs - _startedAtMs);
        var t = (float)Math.Min(1.0, elapsed / GrowMs);
        if (t >= 1f)
        {
            dc.DrawImage(_newFrame, whole);
            return;
        }

        var originX = float.IsNaN(_originX) ? width * 0.5f : _originX;
        var originY = float.IsNaN(_originY) ? height * 0.5f : _originY;
        originX = Math.Clamp(originX, 0f, width);
        originY = Math.Clamp(originY, 0f, height);

        // Cloudy's quick-at-first, settling at the far corner curve.
        var grow = 1f - (1f - t) * (1f - t) * (1f - t);
        var far = 0f;
        far = MathF.Max(far, MathF.Sqrt(originX * originX + originY * originY));
        far = MathF.Max(far, MathF.Sqrt((width - originX) * (width - originX) + originY * originY));
        far = MathF.Max(far, MathF.Sqrt(originX * originX + (height - originY) * (height - originY)));
        far = MathF.Max(far, MathF.Sqrt((width - originX) * (width - originX) + (height - originY) * (height - originY)));
        var radius = far * grow;

        dc.DrawImage(_oldFrame, whole);
        if (radius <= 0.01f) return;

        var path = new PathBuilder().AddCircle(new Point(originX, originY), radius).ToPath();
        dc.Save();
        try
        {
            dc.ClipPath(path, true);
            dc.DrawImage(_newFrame, whole);
        }
        finally
        {
            dc.Restore();
        }
    }
}
