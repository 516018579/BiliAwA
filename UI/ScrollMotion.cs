using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Smooth scrolling for AwAUI scroll containers. Mirrors BiliSail's
/// WheelScrollAnimation modes: spring (damped spring), chromium (eased duration)
/// and multiplatform (easeOutQuart, 380ms base, 2x distance). Handles both mouse
/// wheel and precise trackpad scrolling; modifier chords and non-scrollable
/// targets stay on the native path.
/// </summary>
internal static class ScrollMotion
{
    private const double FrameMs = 15;
    private const double MaxPendingPx = 1500;
    private const double SpringMass = 1;
    private const double SpringStiffness = 1600;
    private const double SpringRestDistance = 0.25;
    private const double SpringRestVelocity = 2;
    private const double SpringMaxSubstepSeconds = 0.004;
    private const double ChromiumBaseMs = 280;
    private const double MultiplatformBaseMs = 380;
    private const double MultiplatformSpeed = 2.0;
    private const double ExternalScrollTolerance = 0.75;

    private static readonly KeyModifiers BlockedModifiers =
        KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;

    private static UIRoot? _root;
    private static ScrollController? _ctl;
    private static IDisposable? _frame;
    private static bool _running;
    private static string _mode = "spring";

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
    private static TimeSpan _startedAt;
    private static TimeSpan _lastTick;

    // Chromium cubic-bezier control points; multiplatform uses easeOutQuart.
    private static bool _easeOutQuart;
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
            if (reversing) _velocity = 0;
            _current = position;
            _from = position;
            _target = nextTarget;
            _startedAt = now;
            _durationMs = DurationFor(mode, settings.ScrollDurationMultiplier);
            _dampingRatio = Math.Clamp(settings.ScrollDampingRatio, 0.5, 2);
            ApplyCurve(mode, settings.ChromiumScrollCurve);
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
        if (!_running && _frame is null) return;
        Stop();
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
        _from = position;
        _target = target;
        _velocity = 0;
        _lastApplied = ctl.OffsetY;
        _lastWheelDelta = 0;
        _dampingRatio = Math.Clamp(settings.ScrollDampingRatio, 0.5, 2);
        _durationMs = DurationFor(mode, settings.ScrollDurationMultiplier);
        ApplyCurve(mode, settings.ChromiumScrollCurve);
        _startedAt = now;
        _lastTick = now;
        _running = true;
        _frame?.Dispose();
        _frame = clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
    }

    private static void Stop()
    {
        _running = false;
        _frame?.Dispose();
        _frame = null;
        _ctl = null;
        _root = null;
        _velocity = 0;
        _lastWheelDelta = 0;
    }

    private static void Tick()
    {
        _frame = null;
        if (!_running) return;
        var root = _root;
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
                var eased = _easeOutQuart
                    ? 1 - Math.Pow(1 - p, 4)
                    : CubicBezier(p, _x1, _y1, _x2, _y2);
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
            return;
        }
        _frame = clock.Schedule(TimeSpan.FromMilliseconds(FrameMs), Tick);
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
        if (_durationMs <= 0) return _target;
        var p = Math.Clamp((now - _startedAt).TotalMilliseconds / _durationMs, 0, 1);
        if (p >= 1) return _target;
        var eased = _easeOutQuart
            ? 1 - Math.Pow(1 - p, 4)
            : CubicBezier(p, _x1, _y1, _x2, _y2);
        return _from + (_target - _from) * eased;
    }

    private static double DurationFor(string mode, double multiplier)
    {
        var m = double.IsFinite(multiplier) && multiplier > 0 ? Math.Clamp(multiplier, 0.25, 3) : 1.3;
        return mode switch
        {
            "chromium" => ChromiumBaseMs * m,
            "multiplatform" => MultiplatformBaseMs * m,
            _ => 0,
        };
    }

    private static void ApplyCurve(string mode, string curve)
    {
        if (mode == "multiplatform")
        {
            _easeOutQuart = true;
            return;
        }
        _easeOutQuart = false;
        if (mode == "chromium" && curve == "impulse")
        {
            _x1 = 0.25; _y1 = 0.1; _x2 = 0.25; _y2 = 1;
        }
        else
        {
            _x1 = 0.42; _y1 = 0; _x2 = 0.58; _y2 = 1;
        }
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

    private static double CubicBezier(double p, double x1, double y1, double x2, double y2)
    {
        if (p <= 0) return 0;
        if (p >= 1) return 1;
        var u = p;
        for (var i = 0; i < 8; i++)
        {
            var x = BezierAxis(u, x1, x2);
            var dx = BezierDerivative(u, x1, x2);
            if (Math.Abs(dx) < 1e-6) break;
            var next = u - (x - p) / dx;
            if (next < 0 || next > 1) break;
            u = next;
        }
        if (Math.Abs(BezierAxis(u, x1, x2) - p) > 1e-4)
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
        return BezierAxis(u, y1, y2);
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
