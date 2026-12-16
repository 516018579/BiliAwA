namespace BiliAwA.UI;

/// <summary>
/// Keeps a card visually continuous when its gallery cell changes during a window resize.
/// Layout still owns the final rectangle; the animator only paints the in-between rectangle
/// with a compositor transform, so a frame never rebuilds the card or reflows its text.
/// </summary>
public sealed class CardLayoutAnimator : IDisposable
{
    private const double FrameMs = 15;
    private const double SpringSeconds = 0.48;
    private const double Bounce = 0.12;
    private const double MinFrameSeconds = 0.001;
    private const double MaxFrameSeconds = 0.032;
    private static readonly double Omega = 2 * Math.PI / SpringSeconds;
    private static readonly double Damping = Omega * (1 - Bounce);
    private static readonly double DampedOmega = Math.Sqrt(Omega * Omega - Damping * Damping);

    private Element? _element;
    private UIClock? _clock;
    private IDisposable? _frame;
    private TimeSpan _last;
    private bool _hasBounds;
    private bool _running;
    private bool _disposed;
    private double _tx, _ty, _tw, _th;
    private double _x, _y, _w, _h;
    private double _vx, _vy, _vw, _vh;

    public bool IsAnimating => _running;

    /// <summary>Called from UIRoot.LayoutCompleted with the raw (untransformed) card bounds.</summary>
    public void Observe(Element element, Rect bounds, UIClock clock)
    {
        if (_disposed || bounds.Width <= 0.01 || bounds.Height <= 0.01) return;
        _element = element;
        _clock = clock;
        if (!_hasBounds)
        {
            _tx = _x = bounds.X;
            _ty = _y = bounds.Y;
            _tw = _w = bounds.Width;
            _th = _h = bounds.Height;
            _hasBounds = true;
            return;
        }
        if (Math.Abs(bounds.X - _tx) < 0.01 && Math.Abs(bounds.Y - _ty) < 0.01
            && Math.Abs(bounds.Width - _tw) < 0.01 && Math.Abs(bounds.Height - _th) < 0.01) return;

        // Re-aim the spring, keeping both the current painted rectangle and its momentum.
        _tx = bounds.X; _ty = bounds.Y; _tw = bounds.Width; _th = bounds.Height;
        // Invert the new layout immediately, before this layout is presented. There must be
        // no frame where the card is first drawn at its destination and only then springs back.
        Apply();
        if (!_running)
        {
            _running = true;
            _last = clock.Now;
            Schedule();
        }
    }

    private void Schedule()
    {
        if (!_disposed && _running && _clock is { } clock)
            _frame ??= clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
    }

    private void Tick()
    {
        _frame = null;
        if (_disposed || !_running || _clock is null || _element is null) return;
        var now = _clock.Now;
        var dt = Math.Clamp((now - _last).TotalSeconds, MinFrameSeconds, MaxFrameSeconds);
        _last = _clock.Now;

        Step(ref _x, ref _vx, _tx, dt);
        Step(ref _y, ref _vy, _ty, dt);
        Step(ref _w, ref _vw, _tw, dt);
        Step(ref _h, ref _vh, _th, dt);

        if (Settled(_x, _vx, _tx) && Settled(_y, _vy, _ty)
            && Settled(_w, _vw, _tw) && Settled(_h, _vh, _th))
        {
            _x = _tx; _y = _ty; _w = _tw; _h = _th;
            _vx = _vy = _vw = _vh = 0;
            _running = false;
            _element.ClearVisualOverride();
            return;
        }

        Apply();
        _frame = _clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
    }

    private static bool Settled(double value, double velocity, double target)
        => Math.Abs(value - target) < 0.04 && Math.Abs(velocity) < 0.25;

    /// <summary>Express the painted rectangle relative to the layout rectangle (CSS pixels).</summary>
    private void Apply()
    {
        if (_element is null || _tw <= 0 || _th <= 0) return;
        var dx = _x - _tx;
        var dy = _y - _ty;
        var sx = _w / _tw;
        var sy = _h / _th;
        if (Math.Abs(dx) < 0.002 && Math.Abs(dy) < 0.002 && Math.Abs(sx - 1) < 0.00001 && Math.Abs(sy - 1) < 0.00001)
        {
            _element.ClearVisualOverride();
            return;
        }
        var props = new VisualProps
        {
            TranslateX = (float)dx,
            TranslateY = (float)dy,
            ScaleX = (float)sx,
            ScaleY = (float)sy,
            OriginX = 0f,
            OriginY = 0f,
        };
        _element.SetVisualOverride(in props);
    }

    /// <summary>Exact damped-oscillator step, with velocity preserved when the destination moves.</summary>
    private static void Step(ref double value, ref double velocity, double target, double dt)
    {
        var x = value - target;
        var v = velocity;
        if (x == 0 && v == 0) return;
        var decay = Math.Exp(-Damping * dt);
        var angle = DampedOmega * dt;
        var sin = Math.Sin(angle);
        var cos = Math.Cos(angle);
        var b = (v + Damping * x) / DampedOmega;
        var y = x * cos + b * sin;
        value = target + y * decay;
        velocity = (DampedOmega * (-x * sin + b * cos) - Damping * y) * decay;
    }

    /// <summary>Snap to the final layout and release the compositor override.</summary>
    public void Reset()
    {
        _frame?.Dispose();
        _frame = null;
        _running = false;
        _hasBounds = false;
        _vx = _vy = _vw = _vh = 0;
        _element?.ClearVisualOverride();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Reset();
        _disposed = true;
        _element = null;
        _clock = null;
    }
}
