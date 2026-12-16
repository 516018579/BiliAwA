using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// Drives hover colour fades with the host dispatcher instead of CSS transitions.
/// One instance owns all slots of a list; slots are addressed by their visible index.
/// </summary>
public sealed class HoverAnimator : IDisposable
{
    private const double FadeMs = 180;
    private const int FrameMs = 15;

    private sealed class Slot
    {
        public double Linear;
        public double Target;
        public double Shown;
        public readonly State<double> Progress = new(0);
    }

    private readonly object _gate = new();
    private readonly List<Slot> _slots = new();
    private System.Threading.Timer? _timer;
    private long _lastTick;

    /// <summary>Reads the eased 0…1 fade progress; reading subscribes the current render.</summary>
    public double Progress(int index)
    {
        lock (_gate) return SlotAt(index).Progress.Value;
    }

    public void Enter(int index) => SetTarget(index, 1);

    public void Leave(int index) => SetTarget(index, 0);

    private void SetTarget(int index, double target)
    {
        if (index < 0) return;
        lock (_gate)
        {
            var slot = SlotAt(index);
            slot.Target = target;
            if (Math.Abs(slot.Linear - target) < 1e-9)
            {
                // Already at the requested end (e.g. a second enter): make sure the
                // resting colour is committed, but do not spin the timer.
                Commit(slot);
                return;
            }
            if (_timer is null)
            {
                _lastTick = Stopwatch.GetTimestamp();
                _timer = new System.Threading.Timer(_ => Tick(), null, FrameMs, FrameMs);
            }
        }
    }

    /// <summary>Snaps every slot back to its resting colour and stops the frame loop.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            foreach (var slot in _slots)
            {
                slot.Linear = slot.Target = slot.Shown = 0;
                slot.Progress.Value = 0;
            }
        }
    }

    public void Dispose() => Reset();

    private Slot SlotAt(int index)
    {
        while (_slots.Count <= index) _slots.Add(new Slot());
        return _slots[index];
    }

    private void Tick()
    {
        lock (_gate)
        {
            var now = Stopwatch.GetTimestamp();
            var elapsedMs = (now - _lastTick) * 1000.0 / Stopwatch.Frequency;
            _lastTick = now;
            // Clamp long gaps so an occluded/minimised window does not build up a
            // backlog of frames; one delayed tick simply finishes the fade.
            var step = Math.Min(1.0, Math.Max(0.0, elapsedMs) / FadeMs);
            var moving = false;
            foreach (var slot in _slots)
            {
                if (slot.Linear == slot.Target) continue;
                slot.Linear = Math.Clamp(slot.Linear + (slot.Target > slot.Linear ? step : -step), 0, 1);
                Commit(slot);
                if (slot.Linear != slot.Target) moving = true;
            }
            if (!moving)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    /// <summary>Ease-out: a quick, soft landing like the stylesheet's --ease.</summary>
    private static void Commit(Slot slot)
    {
        var eased = 1 - Math.Pow(1 - slot.Linear, 3);
        if (slot.Linear != slot.Target && Math.Abs(eased - slot.Shown) < 0.0005) return;
        if (Math.Abs(eased - slot.Shown) < 1e-9) return;
        slot.Shown = eased;
        slot.Progress.Value = eased;
    }
}

/// <summary>Theme-aware colour interpolation matching the stylesheet hover states.</summary>
public static class HoverPaint
{
    private readonly record struct Rgba(double R, double G, double B, double A)
    {
        // CSS interpolates colours in premultiplied space; doing the same keeps the
        // translucent panel tints from dipping through grey on their way to an accent.
        public static string Mix(Rgba from, Rgba to, double t)
        {
            t = Math.Clamp(t, 0, 1);
            var a = from.A + (to.A - from.A) * t;
            if (a <= 0.0001) return "rgba(0,0,0,0)";
            var r = (from.R * from.A * (1 - t) + to.R * to.A * t) / a;
            var g = (from.G * from.A * (1 - t) + to.G * to.A * t) / a;
            var b = (from.B * from.A * (1 - t) + to.B * to.A * t) / a;
            return $"rgba({(int)Math.Round(r)}, {(int)Math.Round(g)}, {(int)Math.Round(b)}, {a.ToString("0.###", CultureInfo.InvariantCulture)})";
        }
    }

    private static bool Accent(out Rgba colour)
    {
        var hex = AppState.AccentHex;
        if (hex.Length == 7 && byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            colour = new Rgba(r, g, b, 1);
            return true;
        }
        colour = new Rgba(251, 114, 153, 1);
        return false;
    }

    /// <summary>Search-history chip: panel-2/text-2 → accent tint/accent text/accent-a30 border.</summary>
    public static string Chip(double t)
    {
        Accent(out var accent);
        var dark = AppState.IsDark;
        var surface = new Rgba(255, 255, 255, dark ? 0.075 : 0.8);
        var ink = dark ? new Rgba(244, 245, 249, 0.64) : new Rgba(20, 21, 27, 0.62);
        var hoverSurface = accent with { A = 0.18 };
        var hoverInk = accent with { A = 1 };
        var border = accent with { A = 0.3 };
        var transparent = accent with { A = 0 };
        return $"background:{Rgba.Mix(surface, hoverSurface, t)};color:{Rgba.Mix(ink, hoverInk, t)};border-color:{Rgba.Mix(transparent, border, t)};";
    }

    /// <summary>Hot-search row: transparent/text-2 → panel-2/text.</summary>
    public static string HotRow(double t)
    {
        var dark = AppState.IsDark;
        var clear = new Rgba(255, 255, 255, 0);
        var surface = new Rgba(255, 255, 255, dark ? 0.075 : 0.8);
        var ink = dark ? new Rgba(244, 245, 249, 0.64) : new Rgba(20, 21, 27, 0.62);
        var hoverInk = dark ? new Rgba(244, 245, 249, 1) : new Rgba(20, 21, 27, 1);
        return $"background:{Rgba.Mix(clear, surface, t)};color:{Rgba.Mix(ink, hoverInk, t)};";
    }
}
