using System.Globalization;
using AwAUI.UI;

namespace BiliAwA.UI;

/// <summary>
/// Covers respond to the pointer with the same Snappy spring as Cloudy's home cards:
/// hover lifts and enlarges the artwork slightly, pressing dips it, and an interrupted
/// motion keeps its velocity. The spring is solved analytically so a delayed frame tick
/// lands on the same trajectory instead of changing the motion.
///
/// The pose is written straight to the cover's visual/style overrides on the UI clock.
/// It deliberately does not go through a <see cref="State{T}"/>: assigning state from a
/// background timer invalidated the owning component and could restyle/repaint far more
/// of the card list than the one cover under the pointer, which made wheel scrolling
/// stutter whenever the cursor happened to cross a card.
/// </summary>
public sealed class CardMotionAnimator : IDisposable
{
    private const int FrameMs = 15;
    private const double SpringSeconds = 0.5;
    private const double Bounce = 0.15;
    private const double HoverLift = -5;
    private const double HoverScale = 1.015;
    private const double PressLift = -1;
    private const double PressScale = 0.97;
    private const double MinFrameSeconds = 0.001;
    private const double MaxFrameSeconds = 0.032;

    // SwiftUI-style duration/bounce, as used by mygo's ui.Snappy (mass 1).
    private static readonly double Omega = 2 * Math.PI / SpringSeconds;
    private static readonly double Damping = Omega * (1 - Bounce);
    private static readonly double DampedOmega = Math.Sqrt(Omega * Omega - Damping * Damping);

    private Element? _thumb;
    private Element? _image;
    private UIClock? _clock;
    private IDisposable? _frame;
    private TimeSpan _last;
    private bool _hovered;
    private bool _pressed;
    private bool _presented;
    private bool _disposed;
    private bool _thumbStylesApplied;
    private bool _imageStylesApplied;
    private bool _shadowApplied;
    private string? _shadowValue;

    private double _lift;
    private double _liftVelocity;
    private double _scale = 1;
    private double _scaleVelocity;
    private double _glow;
    private double _glowVelocity;

    public void Enter(Element? thumb, Element? image, UIClock? clock)
    {
        if (_disposed) return;
        if (!ReferenceEquals(_thumb, thumb) || !ReferenceEquals(_image, image))
        {
            if (_presented) RestorePose();
            _presented = false;
            _thumb = thumb;
            _image = image;
        }
        if (!ReferenceEquals(_clock, clock))
        {
            _frame?.Dispose();
            _frame = null;
            _clock = clock;
        }
        Retarget(hovered: true, pressed: null);
    }

    public void Leave()
    {
        if (!_disposed) Retarget(hovered: false, pressed: false);
    }

    public void Press()
    {
        if (!_disposed) Retarget(hovered: null, pressed: true);
    }

    public void Release()
    {
        if (!_disposed) Retarget(hovered: null, pressed: false);
    }

    private void Retarget(bool? hovered, bool? pressed)
    {
        if (_disposed) return;
        if (hovered is { } h) _hovered = h;
        if (pressed is { } p) _pressed = p;
        var moving = Math.Abs(_lift) > 0.000001 || Math.Abs(_scale - 1) > 0.000000001 || Math.Abs(_glow) > 0.000000001
            || Math.Abs(_liftVelocity) > 1e-9 || Math.Abs(_scaleVelocity) > 1e-9 || Math.Abs(_glowVelocity) > 1e-9;
        var active = _hovered || _pressed;

        // Apply the pose immediately; otherwise the stylesheet's old hover transform can
        // flash for a frame before the spring takes over. A leave/cancel that arrives at
        // rest does no work and leaves the stylesheet untouched.
        if (!active && !moving)
        {
            if (_presented) RestorePose();
            _presented = false;
            return;
        }
        _presented = true;
        if (ScrollMotion.IsAnimating)
        {
            _glow = _hovered ? 1 : 0;
            _glowVelocity = 0;
        }
        EnsurePoseStyles();
        ApplyPose();
        UpdateShadow();
        if (_frame is null && _clock is { } clock)
        {
            _last = clock.Now;
            _frame = clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
        }
    }

    /// <summary>Snaps to rest and stops this card's frame loop.</summary>
    public void Reset()
    {
        if (_disposed) return;
        _frame?.Dispose();
        _frame = null;
        if (_presented) RestorePose();
        _presented = false;
        _hovered = _pressed = false;
        _lift = _liftVelocity = _scaleVelocity = _glow = _glowVelocity = 0;
        _scale = 1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Reset();
        _disposed = true;
        _thumb = null;
        _image = null;
        _clock = null;
    }

    private void Tick()
    {
        _frame = null;
        if (_disposed || !_presented || _thumb is null || _clock is null) return;
        var now = _clock.Now;
        var dt = (now - _last).TotalSeconds;
        _last = now;
        if (dt <= 0)
        {
            _frame = _clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
            return;
        }
        dt = Math.Clamp(dt, MinFrameSeconds, MaxFrameSeconds);

        var targetLift = _pressed ? PressLift : _hovered ? HoverLift : 0;
        var targetScale = _pressed ? PressScale : _hovered ? HoverScale : 1;
        var targetGlow = _hovered ? 1 : 0;

        Step(ref _lift, ref _liftVelocity, targetLift, dt);
        Step(ref _scale, ref _scaleVelocity, targetScale, dt);
        if (ScrollMotion.IsAnimating)
        {
            // Wheel scrolling already invalidates the whole gallery every frame. Drawing a
            // large, continuously changing blur shadow on top of that makes the frame miss
            // its budget, so settle the glow immediately and leave the cover transform
            // (the part that actually reads as motion) on the cheap compositor path.
            _glow = targetGlow;
            _glowVelocity = 0;
        }
        else
        {
            Step(ref _glow, ref _glowVelocity, targetGlow, dt);
        }

        var asleep = Math.Abs(_lift - targetLift) < 0.002 && Math.Abs(_liftVelocity) < 0.02
            && Math.Abs(_scale - targetScale) < 0.00002 && Math.Abs(_scaleVelocity) < 0.0002
            && Math.Abs(_glow - targetGlow) < 0.0002 && Math.Abs(_glowVelocity) < 0.002;
        if (asleep)
        {
            _lift = targetLift;
            _liftVelocity = 0;
            _scale = targetScale;
            _scaleVelocity = 0;
            _glow = targetGlow;
            _glowVelocity = 0;
            if (!_hovered && !_pressed)
            {
                RestorePose();
                _presented = false;
                return;
            }
            ApplyPose();
            return;
        }

        ApplyPose();
        UpdateShadow();
        _frame = _clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
    }

    /// <summary>
    /// The stylesheet's own hover transition is suppressed once while this animator owns
    /// the pose, so the two never fight or double-run. The per-frame work is limited to
    /// the cover's visual transform.
    /// </summary>
    private void EnsurePoseStyles()
    {
        if (_thumb is null) return;
        if (!_thumbStylesApplied)
        {
            _thumb.SetStyleOverride("transform", "none");
            _thumb.SetStyleOverride("transition", "none");
            _thumbStylesApplied = true;
        }
        if (_image is not null && !_imageStylesApplied)
        {
            _image.SetStyleOverride("transform", "none");
            _image.SetStyleOverride("transition", "none");
            _imageStylesApplied = true;
        }
    }

    private void ApplyPose()
    {
        if (_thumb is null) return;
        var props = new VisualProps
        {
            TranslateY = (float)_lift,
            ScaleX = (float)_scale,
            ScaleY = (float)_scale,
        };
        _thumb.SetVisualOverride(in props);
    }

    private void UpdateShadow()
    {
        if (_thumb is null) return;
        if (ScrollMotion.IsAnimating && !_hovered)
        {
            SetShadow(null);
            return;
        }
        var value = CardMotionPaint.Shadow(_glow);
        if (_shadowApplied && _shadowValue == value) return;
        _thumb.SetStyleOverride("box-shadow", value);
        _shadowApplied = true;
        _shadowValue = value;
    }

    private void SetShadow(string? value)
    {
        if (_thumb is null) return;
        if (value is null)
        {
            if (!_shadowApplied) return;
            _thumb.SetStyleOverride("box-shadow", null);
            _shadowApplied = false;
            _shadowValue = null;
            return;
        }
        if (_shadowApplied && _shadowValue == value) return;
        _thumb.SetStyleOverride("box-shadow", value);
        _shadowApplied = true;
        _shadowValue = value;
    }

    private void RestorePose()
    {
        if (_thumb is not null)
        {
            _thumb.ClearVisualOverride();
            if (_thumbStylesApplied)
            {
                _thumb.SetStyleOverride("transform", null);
                _thumb.SetStyleOverride("transition", null);
            }
            if (_shadowApplied) _thumb.SetStyleOverride("box-shadow", null);
        }
        if (_image is not null && _imageStylesApplied)
        {
            _image.SetStyleOverride("transform", null);
            _image.SetStyleOverride("transition", null);
        }
        _thumbStylesApplied = false;
        _imageStylesApplied = false;
        _shadowApplied = false;
        _shadowValue = null;
    }

    /// <summary>Exact damped-oscillator step (underdamped: Bounce 0.15 gives ratio 0.85).</summary>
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
}

/// <summary>Builds the cover's animated shadow from the spring's glow value.</summary>
public static class CardMotionPaint
{
    public static string Shadow(double progress)
    {
        var glow = Math.Clamp(progress, 0, 1);
        var dark = AppState.IsDark;
        // Interpolate the resting --shadow-sm and the stylesheet's hover shadow.
        var baseR = dark ? 0 : 20;
        var baseG = dark ? 0 : 24;
        var baseB = dark ? 0 : 40;
        var baseA = dark ? 0.32 : 0.10;
        var baseBlur = dark ? 24 : 20;
        // Cloudy lifts the cover with a plain shadow only. No accent ring or halo:
        // extra color around the edge reads as a border appearing under the pointer.
        return $"0 {F(8 + 14 * glow)}px {F(baseBlur + (44 - baseBlur) * glow)}px rgba({F(baseR * (1 - glow))}, {F(baseG * (1 - glow))}, {F(baseB * (1 - glow))}, {F(baseA + (0.45 - baseA) * glow)})";
    }

    private static string F(double value, int decimals = 3) => Math.Round(value, decimals).ToString("0.#####", CultureInfo.InvariantCulture);
}
