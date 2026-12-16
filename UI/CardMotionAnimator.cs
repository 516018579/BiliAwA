using System.Globalization;

namespace BiliAwA.UI;

/// <summary>One frame of a cover card's pose. Lift is in CSS pixels; scale is a multiplier.</summary>
public readonly record struct CardMotionPose(bool Posed, double Lift, double Scale, double Glow);

/// <summary>
/// Covers respond to the pointer with the same Snappy spring as Cloudy's home cards:
/// hover lifts and enlarges the artwork slightly, pressing dips it, and an interrupted
/// motion keeps its velocity. The spring is solved analytically so a delayed timer tick
/// lands on the same trajectory instead of changing the motion.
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

    // SwiftUI-style duration/bounce, as used by mygo's ui.Snappy (mass 1).
    private static readonly double Omega = 2 * Math.PI / SpringSeconds;
    private static readonly double Damping = Omega * (1 - Bounce);
    private static readonly double DampedOmega = Math.Sqrt(Omega * Omega - Damping * Damping);
    private static readonly CardMotionPose Still = new(false, 0, 1, 0);

    private readonly object _gate = new();
    private readonly State<CardMotionPose> _pose = new(Still);
    private System.Threading.Timer? _timer;
    private long _lastTick;
    private bool _hovered;
    private bool _pressed;
    private bool _disposed;

    private double _lift;
    private double _liftVelocity;
    private double _scale = 1;
    private double _scaleVelocity;
    private double _glow;
    private double _glowVelocity;

    /// <summary>Reading subscribes the current render to this card's pose.</summary>
    public CardMotionPose Pose => _pose.Value;

    public void Enter() => Retarget(hovered: true, pressed: null);

    public void Leave() => Retarget(hovered: false, pressed: false);

    public void Press() => Retarget(hovered: null, pressed: true);

    public void Release() => Retarget(hovered: null, pressed: false);

    private void Retarget(bool? hovered, bool? pressed)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (hovered is { } h) _hovered = h;
            if (pressed is { } p) _pressed = p;
            var moving = Math.Abs(_lift) > 0.000001 || Math.Abs(_scale - 1) > 0.000000001 || Math.Abs(_glow) > 0.000000001
                || Math.Abs(_liftVelocity) > 1e-9 || Math.Abs(_scaleVelocity) > 1e-9 || Math.Abs(_glowVelocity) > 1e-9;
            // Apply the inline pose immediately; otherwise the stylesheet's old hover
            // transform can flash for a frame before the spring takes over. A leave/cancel
            // that arrives at rest starts no timer and leaves the stylesheet untouched.
            // Holding a pose also needs the solver, even at zero velocity: Enter/Press from
            // rest must start the spring, while a Leave already at rest stays asleep.
            var active = _hovered || _pressed;
            _pose.Value = new CardMotionPose(active || moving, _lift, _scale, _glow);
            if ((active || moving) && _timer is null)
            {
                _lastTick = Stopwatch.GetTimestamp();
                _timer = new System.Threading.Timer(_ => Tick(), null, FrameMs, FrameMs);
            }
        }
    }

    /// <summary>Snaps to rest and stops this card's frame loop.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            if (_disposed) return;
            StopTimer();
            _hovered = _pressed = false;
            _lift = _liftVelocity = _scaleVelocity = _glow = _glowVelocity = 0;
            _scale = 1;
            _pose.Value = Still;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopTimer();
        }
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = Stopwatch.GetTimestamp();
            var dt = (now - _lastTick) / (double)Stopwatch.Frequency;
            _lastTick = now;
            if (dt <= 0) return;
            var targetLift = _pressed ? PressLift : _hovered ? HoverLift : 0;
            var targetScale = _pressed ? PressScale : _hovered ? HoverScale : 1;
            var targetGlow = _hovered ? 1 : 0;

            Step(ref _lift, ref _liftVelocity, targetLift, dt);
            Step(ref _scale, ref _scaleVelocity, targetScale, dt);
            Step(ref _glow, ref _glowVelocity, targetGlow, dt);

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
            }

            var posed = _hovered || _pressed || !asleep;
            _pose.Value = new CardMotionPose(posed, _lift, _scale, _glow);
            if (asleep) StopTimer();
        }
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

/// <summary>Builds inline cover styles from the animated pose: lift, scale and a shadow only.</summary>
public static class CardMotionPaint
{
    public static string Thumb(CardMotionPose pose)
    {
        if (!pose.Posed) return string.Empty;
        var glow = Math.Clamp(pose.Glow, 0, 1);
        var dark = AppState.IsDark;
        // Interpolate the resting --shadow-sm and the stylesheet's hover shadow.
        var baseR = dark ? 0 : 20;
        var baseG = dark ? 0 : 24;
        var baseB = dark ? 0 : 40;
        var baseA = dark ? 0.32 : 0.10;
        var baseBlur = dark ? 24 : 20;
        var shadow = $"0 {F(8 + 14 * glow)}px {F(baseBlur + (44 - baseBlur) * glow)}px rgba({F(baseR * (1 - glow))}, {F(baseG * (1 - glow))}, {F(baseB * (1 - glow))}, {F(baseA + (0.45 - baseA) * glow)})";
        // Cloudy lifts the cover with a plain shadow only. No accent ring or halo:
        // extra color around the edge reads as a border appearing under the pointer.
        return $"transform:translateY({F(pose.Lift)}px) scale({F(pose.Scale, 5)});box-shadow:{shadow};transition:none;";
    }

    /// <summary>The whole artwork springs as one piece, with no separate inner-image zoom.</summary>
    public static string Cover(CardMotionPose pose) => pose.Posed ? "transform:none;transition:none;" : string.Empty;

    private static string F(double value, int decimals = 3) => Math.Round(value, decimals).ToString("0.#####", CultureInfo.InvariantCulture);
}
