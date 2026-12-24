using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Smooth scrolling for AwAUI scroll containers. Mirrors BiliSail's
/// WheelScrollAnimation modes: spring (damped spring), chromium (Chromium's
/// inverse-delta ease-in-out / distance-based impulse with velocity-preserving
/// retargeting) and multiplatform (easeOutQuart, 380ms base, 2x distance).
/// Handles both mouse wheel and precise trackpad scrolling; modifier chords and
/// non-scrollable targets stay on the native path.
/// </summary>
internal static class ScrollMotion
{
    private const double MaxPendingPx = 1500;
    private const double SpringMass = 1;
    private const double SpringStiffness = 1600;
    private const double SpringRestDistance = 0.25;
    private const double SpringRestVelocity = 2;
    private const double SpringMaxSubstepSeconds = 0.004;
    // Constants ported from Chromium's ScrollOffsetAnimationCurve via scroll_animator 0.3.0.
    private const double ChromiumInverseDeltaOffset = 14.0;
    private const double ChromiumInverseDeltaSlope = 1.0 / 60.0;
    private const double ChromiumMinDurationFrames = 6.0;
    private const double ChromiumMaxDurationFrames = 12.0;
    private const double ChromiumImpulseMsPerPx = 1.5;
    private const double ChromiumImpulseMinMs = 200.0;
    private const double ChromiumImpulseMaxMs = 500.0;
    private const double ChromiumDurationDivisor = 60.0;
    // A discrete mouse-wheel notch is a large one-shot jump (240px at the default
    // distance). The inverse-delta curve only gives it 167ms before the user's
    // duration multiplier (~217ms at 1.3x), so even one late frame becomes a 40px+
    // hop. Stretch only discrete input and leave frame-rate trackpad deltas alone.
    private const double DiscreteWheelDurationScale = 1.8;
    // A trackpad already streams pixel deltas at display rate; full wheel-sized
    // durations (200ms+) feel like the content is trailing the fingers. Keep the
    // Chromium retargeting math but shorten its clock for precise input.
    private const double PreciseDurationScale = 0.4;
    // Chromium's stock ease-in-out starts with zero slope, which reads as input
    // latency on a discrete wheel notch. Starting at average speed keeps the
    // eased deceleration while moving on the first frame.
    private const double EaseInOutFreshSlope = 1.0;
    private const double MultiplatformBaseMs = 380;
    private const double MultiplatformSpeed = 2.0;
    private const double ExternalScrollTolerance = 0.75;

    private static readonly KeyModifiers BlockedModifiers =
        KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;

    private static UIRoot? _root;
    private static ScrollController? _ctl;
    private static bool _running;
    private static string _mode = "spring";
    private static bool _frameHooked;
    private static bool _keepAliveQueued;
    private static int _generation;
    private static long _lastTickFrame = -1;

    // Position state shared by all modes. Spring integrates _current/_velocity;
    // timed modes interpolate _from -> _target between _startedAt and duration.
    private static double _current;
    private static double _from;
    private static double _target;
    private static double _velocity;
    private static double _lastApplied;
    private static double _lastWheelDelta;
    private static double _dampingRatio = 1.3;
    private static double _durationMs;
    private static double _durationMultiplier = 1.3;
    private static TimeSpan _startedAt;
    private static TimeSpan _lastTick;

    // Chromium animation state (times in unscaled seconds; clock time is divided
    // by the duration multiplier, so real duration = base duration x multiplier).
    private static double _chronInit;
    private static double _chronTarget;
    private static double _chronTotal;
    private static double _chronLastRetarget;
    private static bool _impulse;
    private static bool _preciseInput;

    // Chromium cubic-bezier control points.
    private static double _x1, _y1, _x2, _y2;

    public static bool IsAnimating => _running;

    /// <summary>
    /// Handles a bubbling wheel event from the shell root. Returns true when the
    /// event was consumed by the smooth scroll animation.
    /// </summary>
    public static bool HandleWheel(WheelEvent e, UIRoot? root)
    {
        if (root is null) return false;
        var settings = AppState.Settings.Value;
        var mode = settings.ScrollAnimation;
        if (!settings.Motion || mode is not ("spring" or "chromium" or "multiplatform"))
        {
            Cancel();
            return false;
        }
        if ((e.Modifiers & BlockedModifiers) != 0)
        {
            Cancel();
            return false;
        }
        if (e.DeltaY == 0) return false;
        _preciseInput = e.IsPrecise;

        var ctl = FindVerticalScroller(e.Target);
        if (ctl is null) return false;
        if (_running && (!ReferenceEquals(_ctl, ctl) || !ReferenceEquals(_root, root) || _mode != mode))
            Cancel();
        // The scrollbar, keyboard or a precise gesture moved the container: let the user win.
        if (_running && Math.Abs(ctl.OffsetY - _lastApplied) > ExternalScrollTolerance)
            Cancel();

        var max = ctl.MaxOffset.Y;
        if (max <= 0.5) return false;
        var pixels = ToPixels(e, ctl);
        if (!double.IsFinite(pixels) || Math.Abs(pixels) < 0.0001) return false;
        if (!double.IsFinite(settings.ScrollDistanceMultiplier) || settings.ScrollDistanceMultiplier <= 0)
            return false;

        var speed = mode == "multiplatform" ? MultiplatformSpeed : 1.0;
        var delta = Math.Clamp(pixels * settings.ScrollDistanceMultiplier * speed, -MaxPendingPx, MaxPendingPx);
        if (Math.Abs(delta) < 0.0001) return false;

        var clock = root.Clock;
        if (clock is null) return false;
        var now = clock.Now;
        var position = _running
            ? (_mode == "spring" ? _current : CurrentAt(now))
            : ctl.OffsetY;
        position = Math.Clamp(position, 0, max);

        var travel = _target - position;
        var reversing = _running && (
            (_mode == "spring" && Math.Abs(_velocity) > 0.001 && Math.Sign(_velocity) != Math.Sign(delta))
            || (Math.Abs(travel) > 0.01 && Math.Sign(travel) != Math.Sign(delta))
            || (_lastWheelDelta != 0 && Math.Sign(_lastWheelDelta) != Math.Sign(delta)));

        var baseTarget = _running && !reversing ? _target : position;
        var nextTarget = Math.Clamp(baseTarget + delta, 0, max);
        if (!_running && Math.Abs(nextTarget - position) < 0.001)
            return false; // At an edge: leave the event to the native platform path.
        if (_running && !reversing && Math.Abs(nextTarget - _target) < 0.001)
        {
            // Already heading toward that edge; consume the event while settling.
            e.PreventDefault();
            return true;
        }

        if (_running)
        {
            if (mode == "chromium" && !reversing)
            {
                var tScaled = (now - _startedAt).TotalSeconds / _durationMultiplier;
                ChromiumUpdateTarget(tScaled, nextTarget);
                _current = position;
            }
            else
            {
                if (reversing) _velocity = 0;
                _current = position;
                _target = nextTarget;
                if (mode == "chromium")
                {
                    InitChromium(position, nextTarget, settings.ChromiumScrollCurve, now);
                }
                else
                {
                    _from = position;
                    _startedAt = now;
                    _durationMultiplier = ClampMultiplier(settings.ScrollDurationMultiplier);
                    _durationMs = DurationFor(mode, settings.ScrollDurationMultiplier);
                    _dampingRatio = Math.Clamp(settings.ScrollDampingRatio, 0.5, 2);
                    ApplyCurve(mode, settings.ChromiumScrollCurve);
                }
            }
        }
        else
        {
            Start(root, ctl, mode, settings, position, nextTarget, now);
        }
        _lastWheelDelta = delta;
        e.PreventDefault();
        return true;
    }

    /// <summary>Stops any in-flight scroll animation without moving the container.</summary>
    public static void Cancel()
    {
        if (!_running && !_frameHooked) return;
        Stop();
    }

    /// <summary>
    /// The virtualized feed compensated the scroll offset for a measured row-height
    /// change above the viewport. Shift the in-flight animation by the same delta so
    /// this anchoring correction is not mistaken for the user grabbing the scrollbar
    /// (which would cancel the smooth scroll mid-gesture and look like a stutter).
    /// </summary>
    public static void ShiftForContentAdjustment(ScrollController ctl, double delta)
    {
        if (!_running || !ReferenceEquals(_ctl, ctl) || Math.Abs(delta) < 0.0001) return;
        _current += delta;
        _from += delta;
        _target += delta;
        _chronInit += delta;
        _chronTarget += delta;
        _lastApplied += delta;
    }

    private static void Start(UIRoot root, ScrollController ctl, string mode, SettingsModel settings,
        double position, double target, TimeSpan now)
    {
        var clock = root.Clock;
        if (clock is null) return;
        _root = root;
        _ctl = ctl;
        _mode = mode;
        _current = position;
        _velocity = 0;
        _lastApplied = ctl.OffsetY;
        _lastWheelDelta = 0;
        _dampingRatio = Math.Clamp(settings.ScrollDampingRatio, 0.5, 2);
        _durationMultiplier = ClampMultiplier(settings.ScrollDurationMultiplier);
        ApplyCurve(mode, settings.ChromiumScrollCurve);
        if (mode == "chromium")
        {
            InitChromium(position, target, settings.ChromiumScrollCurve, now);
        }
        else
        {
            _from = position;
            _target = target;
            _durationMs = DurationFor(mode, settings.ScrollDurationMultiplier);
            _startedAt = now;
        }
        _lastTick = now;
        _lastTickFrame = -1;
        _generation++;
        _keepAliveQueued = false;
        _running = true;
        if (!_frameHooked)
        {
            root.FrameRequested += OnFrameRequested;
            _frameHooked = true;
        }
        EnsureKeepAlive(root);
    }

    private static void Stop()
    {
        _running = false;
        _generation++;
        _keepAliveQueued = false;
        if (_frameHooked && _root is not null)
        {
            _root.FrameRequested -= OnFrameRequested;
        }
        _frameHooked = false;
        _ctl = null;
        _root = null;
        _velocity = 0;
        _lastWheelDelta = 0;
        _lastTickFrame = -1;
    }

    /// <summary>
    /// Keeps the host displaying frames for the duration of the animation. AwAUI only
    /// starts a new vsync frame when the tree still has pending work, so one tiny
    /// after-layout callback stays queued until the scroll settles.
    /// </summary>
    private static void EnsureKeepAlive(UIRoot root)
    {
        if (_keepAliveQueued) return;
        _keepAliveQueued = true;
        var generation = _generation;
        root.RequestAfterLayout(() => KeepAliveTick(generation));
    }

    private static void KeepAliveTick(int generation)
    {
        if (generation != _generation) return;
        _keepAliveQueued = false;
        if (!_running || _root is null) return;
        EnsureKeepAlive(_root);
    }

    /// <summary>
    /// Advances the animation on AwAUI's frame clock (vsync) instead of a timer, at
    /// most once per rendered frame, and requests the next frame while still moving.
    /// </summary>
    private static void OnFrameRequested(UIRoot root)
    {
        if (!_running || !ReferenceEquals(root, _root)) return;
        if (root.FrameNumber == _lastTickFrame)
        {
            EnsureKeepAlive(root);
            return;
        }
        _lastTickFrame = root.FrameNumber;
        Advance(root);
        if (_running) EnsureKeepAlive(root);
    }

    private static void Advance(UIRoot root)
    {
        if (!_running) return;
        var ctl = _ctl;
        if (root is null || ctl is null || ctl.Element is null || !ctl.Element.IsAttached)
        {
            Cancel();
            return;
        }
        var settings = AppState.Settings.Value;
        var mode = settings.ScrollAnimation;
        if (!settings.Motion || mode != _mode || mode is not ("spring" or "chromium" or "multiplatform"))
        {
            Cancel();
            return;
        }
        var max = ctl.MaxOffset.Y;
        if (max <= 0.5)
        {
            Cancel();
            return;
        }
        // Any scroll not applied by this animator belongs to the user (bar drag, keys, ...).
        if (Math.Abs(ctl.OffsetY - _lastApplied) > ExternalScrollTolerance)
        {
            Cancel();
            return;
        }

        var clock = root.Clock;
        if (clock is null)
        {
            Cancel();
            return;
        }
        var now = clock.Now;
        double y;
        var done = false;
        if (_target > max) _target = max;
        else if (_target < 0) _target = 0;

        if (_mode == "spring")
        {
            var dt = Math.Clamp((now - _lastTick).TotalSeconds, 0.001, 0.05);
            _lastTick = now;
            StepSpring(dt);
            if (_current < 0)
            {
                _current = 0;
                _velocity = Math.Max(0, _velocity);
            }
            else if (_current > max)
            {
                _current = max;
                _velocity = Math.Min(0, _velocity);
            }
            y = _current;
            done = Math.Abs(_target - _current) < SpringRestDistance
                && Math.Abs(_velocity) < SpringRestVelocity;
            if (done)
            {
                y = _target;
                _current = _target;
                _velocity = 0;
            }
        }
        else if (_mode == "chromium")
        {
            var tScaled = (now - _startedAt).TotalSeconds / _durationMultiplier;
            if (tScaled >= _chronTotal)
            {
                y = _chronTarget;
                done = true;
            }
            else
            {
                y = ChromiumValueAt(tScaled);
            }
        }
        else
        {
            var elapsedMs = (now - _startedAt).TotalMilliseconds;
            var p = _durationMs <= 0 ? 1 : Math.Clamp(elapsedMs / _durationMs, 0, 1);
            if (p >= 1)
            {
                y = _target;
                done = true;
            }
            else
            {
                var eased = 1 - Math.Pow(1 - p, 4);
                y = _from + (_target - _from) * eased;
            }
        }

        var clamped = Math.Clamp(y, 0, max);
        if (Math.Abs(clamped - y) > 0.001)
        {
            // Both timed curves and the spring stay inside the scrollable range.
            y = clamped;
            _current = clamped;
            _velocity = 0;
            _target = clamped;
            done = true;
        }

        ctl.JumpTo(ctl.OffsetX, y);
        _current = y;
        _lastApplied = y;
        if (done)
        {
            Stop();
        }
    }

    private static void StepSpring(double dtSeconds)
    {
        var stiffness = SpringStiffness / SpringMass;
        var damping = 2 * _dampingRatio * Math.Sqrt(SpringStiffness * SpringMass);
        var steps = Math.Max(1, (int)Math.Ceiling(dtSeconds / SpringMaxSubstepSeconds));
        var h = dtSeconds / steps;
        for (var i = 0; i < steps; i++)
        {
            var acceleration = (_target - _current) * stiffness - _velocity * damping;
            _velocity += acceleration * h;
            _current += _velocity * h;
        }
    }

    private static double CurrentAt(TimeSpan now)
    {
        if (_mode == "spring") return _current;
        if (_mode == "chromium")
        {
            var tScaled = (now - _startedAt).TotalSeconds / _durationMultiplier;
            return tScaled >= _chronTotal ? _chronTarget : ChromiumValueAt(tScaled);
        }
        if (_durationMs <= 0) return _target;
        var p = Math.Clamp((now - _startedAt).TotalMilliseconds / _durationMs, 0, 1);
        if (p >= 1) return _target;
        var eased = 1 - Math.Pow(1 - p, 4);
        return _from + (_target - _from) * eased;
    }

    private static double DurationFor(string mode, double multiplier)
    {
        return mode == "multiplatform" ? MultiplatformBaseMs * ClampMultiplier(multiplier) : 0;
    }

    private static void ApplyCurve(string mode, string curve)
    {
        _impulse = mode == "chromium" && curve == "impulse";
    }

    private static double ClampMultiplier(double multiplier)
        => double.IsFinite(multiplier) && multiplier > 0 ? Math.Clamp(multiplier, 0.25, 3) : 1.3;

    private static void InitChromium(double position, double target, string curve, TimeSpan now)
    {
        _startedAt = now;
        _chronInit = position;
        _chronTarget = target;
        _chronLastRetarget = 0;
        var impulse = curve == "impulse";
        SetChronTiming(impulse, impulse ? 0 : EaseInOutFreshSlope);
        var delta = Math.Abs(target - position);
        _chronTotal = _impulse
            ? ImpulseSegmentDuration(delta, 0)
            : EaseInOutSegmentDuration(delta, 0);
        _target = target;
    }

    /// <summary>Builds Chromium's DifferentiableCubic timing with a given initial slope.</summary>
    private static void SetChronTiming(bool impulse, double slope)
    {
        _impulse = impulse;
        if (impulse)
        {
            if (!(slope >= 0) || double.IsInfinity(slope)) slope = 0;
            var x1 = 0.25;
            var y1 = 1.0;
            if (x1 * slope < 1.0) y1 = x1 * slope;
            else x1 = y1 / slope;
            _x1 = x1; _y1 = y1; _x2 = 0.0; _y2 = 1.0;
        }
        else
        {
            slope = double.IsFinite(slope) ? Math.Clamp(slope, -1000.0, 1000.0) : 0;
            _x1 = 0.42; _y1 = slope * 0.42; _x2 = 0.58; _y2 = 1.0;
        }
    }

    private static double EaseInOutSegmentDuration(double deltaAbs, double delayedBy)
    {
        var frames = Math.Clamp(
            ChromiumInverseDeltaOffset + deltaAbs * -ChromiumInverseDeltaSlope,
            ChromiumMinDurationFrames,
            ChromiumMaxDurationFrames);
        var seconds = frames / ChromiumDurationDivisor;
        if (_preciseInput) seconds *= PreciseDurationScale;
        else seconds *= DiscreteWheelDurationScale;
        return Math.Max(0, seconds - delayedBy);
    }

    private static double ImpulseSegmentDuration(double deltaAbs, double delayedBy)
    {
        var ms = Math.Clamp(deltaAbs * ChromiumImpulseMsPerPx, ChromiumImpulseMinMs, ChromiumImpulseMaxMs);
        if (_preciseInput) ms *= PreciseDurationScale;
        return Math.Max(0, ms / 1000.0 - delayedBy);
    }

    private static double ChromiumValueAt(double tScaled)
    {
        var duration = _chronTotal - _chronLastRetarget;
        var t = tScaled - _chronLastRetarget;
        if (duration <= 1e-9 || t >= duration) return _chronTarget;
        if (t <= 0) return _chronInit;
        var progress = BezierValue(t / duration, _x1, _y1, _x2, _y2);
        return _chronInit + (_chronTarget - _chronInit) * progress;
    }

    private static double ChromiumVelocityAt(double tScaled)
    {
        var duration = _chronTotal - _chronLastRetarget;
        if (duration <= 1e-9) return 0;
        var t = tScaled - _chronLastRetarget;
        if (t <= 0)
            return (_x1 > 1e-9 ? _y1 / _x1 : 0) * ((_chronTarget - _chronInit) / duration);
        if (t >= duration) return 0;
        var slope = BezierSlope(t / duration, _x1, _y1, _x2, _y2);
        return slope * ((_chronTarget - _chronInit) / duration);
    }

    /// <summary>
    /// Port of Chromium ScrollOffsetAnimationCurve.UpdateTarget: keeps the existing
    /// timeline, preserves velocity by adjusting the new segment's initial slope, and
    /// picks the duration from the new delta (inverse-delta for easeInOut / px-based
    /// for impulse). Scaling by durationMultiplier happens in the clock conversion.
    /// </summary>
    private static void ChromiumUpdateTarget(double tScaled, double newTarget)
    {
        var delayed = Math.Max(0, _chronLastRetarget - tScaled);
        var t = Math.Max(tScaled, _chronLastRetarget);
        if (!_impulse && Math.Abs(_chronTarget - newTarget) < 0.01)
        {
            _chronTarget = newTarget;
            _target = newTarget;
            return;
        }
        var current = ChromiumValueAt(t);
        var newDelta = newTarget - current;
        if (Math.Abs(newDelta) < 0.01)
        {
            _chronLastRetarget = t;
            _chronTotal = t;
            _chronTarget = newTarget;
            _target = newTarget;
            _current = current;
            return;
        }
        var oldDuration = _chronTotal - _chronLastRetarget;
        if (oldDuration <= 1e-9)
        {
            SetChronTiming(_impulse, _impulse ? 0 : EaseInOutFreshSlope);
            _chronInit = current;
            _chronTarget = newTarget;
            _target = newTarget;
            _chronTotal = t + (_impulse
                ? ImpulseSegmentDuration(Math.Abs(newDelta), delayed)
                : EaseInOutSegmentDuration(Math.Abs(newDelta), delayed));
            _current = current;
            return;
        }
        double newDuration;
        if (_impulse)
        {
            newDuration = ImpulseSegmentDuration(Math.Abs(newDelta), delayed);
        }
        else
        {
            var baseDuration = EaseInOutSegmentDuration(Math.Abs(newDelta), delayed);
            var velocity = ChromiumVelocityAt(t);
            var bound = double.PositiveInfinity;
            if (Math.Abs(velocity) >= 0.01)
            {
                var estimate = newDelta / velocity * 2.5;
                if (estimate >= 0) bound = estimate;
            }
            newDuration = Math.Min(baseDuration, bound);
        }
        if (newDuration < 0.01)
        {
            _chronTarget = newTarget;
            _target = newTarget;
            _chronTotal = t;
            _current = current;
            return;
        }
        var oldVelocity = ChromiumVelocityAt(t);
        // Chromium uses the signed maximum delta here: downward and upward travel
        // both keep the new segment moving in the same direction as the velocity.
        var newSlope = oldVelocity * (newDuration / newDelta);
        if (_impulse)
        {
            var oldDelta = _chronTarget - current;
            if ((oldDelta >= 0) != (newDelta >= 0)) newSlope = 0;
        }
        SetChronTiming(_impulse, newSlope);
        _chronInit = current;
        _chronTarget = newTarget;
        _target = newTarget;
        _chronTotal = t + newDuration;
        _chronLastRetarget = t;
        _current = current;
    }

    private static double ToPixels(WheelEvent e, ScrollController ctl)
    {
        var dy = (double)e.DeltaY;
        return e.DeltaMode switch
        {
            // AwAUI's platform bridges already deliver pixel deltas for both
            // Pixel and Line modes (macOS multiplies wheel lines by 40 before
            // raising WheelEvent); only Page mode still needs viewport scaling.
            WheelDeltaMode.Page => dy * Math.Max(40.0, ctl.ViewportSize.Height * 0.875),
            _ => dy,
        };
    }

    /// <summary>
    /// Picks the nearest ancestor scroll container that can actually scroll vertically.
    /// GetScrollContainer also returns clipping/horizontal wrappers (for example inside
    /// the virtualized home feed), so walk past any container with no vertical range.
    /// </summary>
    private static ScrollController? FindVerticalScroller(Element? target)
    {
        var ctl = target?.GetScrollContainer();
        for (var guard = 0; ctl is not null && guard < 32; guard++)
        {
            var element = ctl.Element;
            if (element is null || !element.IsAttached) return null;
            if (ctl.MaxOffset.Y > 0.5) return ctl;
            var parent = element.Parent;
            if (parent is null) return null;
            var next = parent.GetScrollContainer();
            if (next is null || ReferenceEquals(next, ctl)) return null;
            ctl = next;
        }
        return null;
    }

    private static double SolveBezierU(double p, double x1, double x2)
    {
        if (p <= 0) return 0;
        if (p >= 1) return 1;
        var u = p;
        for (var i = 0; i < 8; i++)
        {
            var x = BezierAxis(u, x1, x2);
            var dx = BezierDerivative(u, x1, x2);
            if (Math.Abs(dx) < 1e-7) break;
            var next = u - (x - p) / dx;
            if (next < 0 || next > 1) break;
            u = next;
        }
        if (Math.Abs(BezierAxis(u, x1, x2) - p) > 1e-5)
        {
            var lo = 0.0;
            var hi = 1.0;
            for (var i = 0; i < 24; i++)
            {
                u = (lo + hi) * 0.5;
                if (BezierAxis(u, x1, x2) < p) lo = u;
                else hi = u;
            }
        }
        return u;
    }

    private static double BezierValue(double p, double x1, double y1, double x2, double y2)
    {
        if (p <= 0) return 0;
        if (p >= 1) return 1;
        return BezierAxis(SolveBezierU(p, x1, x2), y1, y2);
    }

    private static double BezierSlope(double p, double x1, double y1, double x2, double y2)
    {
        if (p <= 0) return x1 > 1e-9 ? y1 / x1 : 0;
        if (p >= 1) return x2 < 1 - 1e-9 ? (1 - y2) / (1 - x2) : 0;
        var u = SolveBezierU(p, x1, x2);
        var dx = BezierDerivative(u, x1, x2);
        if (Math.Abs(dx) < 1e-9) return 0;
        return BezierDerivative(u, y1, y2) / dx;
    }

    private static double BezierAxis(double u, double a1, double a2)
    {
        var v = 1 - u;
        return 3 * v * v * u * a1 + 3 * v * u * u * a2 + u * u * u;
    }

    private static double BezierDerivative(double u, double a1, double a2)
    {
        var v = 1 - u;
        return 3 * v * v * a1 + 6 * v * u * (a2 - a1) + 3 * u * u * (1 - a2);
    }
}
