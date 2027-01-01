using System.Text;

namespace BiliAwA.UI;

/// <summary>Hash-router port of src/lib/router.ts: /home, /video/BV..?p=1, /live/123 ...</summary>
public sealed class Route
{
    public string Name { get; init; } = "home";
    public string[] Parts { get; init; } = Array.Empty<string>();
    public Dictionary<string, string> Query { get; init; } = new();
    public string Hash { get; init; } = "/home";

    public string? Part(int i) => i < Parts.Length && Parts[i].Length > 0 ? Parts[i] : null;

    public string? Get(string key) => Query.TryGetValue(key, out var v) ? v : null;

    public int Int(string key, int fallback = 1) =>
        int.TryParse(Get(key), out var v) ? v : fallback;

    public long Long(string key, long fallback = 0) =>
        long.TryParse(Get(key), out var v) ? v : fallback;

    public override string ToString() => Hash;

    public static Route Parse(string? to)
    {
        var raw = (to ?? "/home").Trim();
        if (raw.StartsWith('#')) raw = raw[1..];
        // Hash is the full hash (path + query), matching BiliGo's parseHash. The
        // back stack depends on it so /search?q=... and /home?tab=... survive back.
        var hash = raw;
        var path = raw;
        var query = new Dictionary<string, string>();
        var qm = raw.IndexOf('?');
        if (qm >= 0)
        {
            path = raw[..qm];
            foreach (var pair in raw[(qm + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq < 0) query[Uri.UnescapeDataString(pair)] = "";
                else query[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }
        var parts = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length > 0 ? parts[0].ToLowerInvariant() : "home";
        if (name is not ("home" or "video" or "live" or "space" or "search" or "dynamic" or "mine" or "messages" or "settings" or "cinema" or "anime" or "follows" or "relations"))
            name = "home";
        return new Route
        {
            Name = name,
            Parts = parts,
            Query = query,
            Hash = hash.Length == 0 ? "/home" : hash,
        };
    }
}

/// <summary>
/// One window's navigation history and current route. The main window owns
/// <see cref="WindowContext.Main"/>'s scope; a detached player window gets its own, so the
/// two windows can show different pages at the same time.
/// </summary>
public sealed class RouteScope
{
    private const int HistoryMax = 50;
    private readonly List<string> _stack = new();

    public RouteScope(string initial = "/home", bool popup = false)
    {
        IsPopup = popup;
        Current = new(Route.Parse(popup ? AddPopupFlag(initial) : initial));
    }

    /// <summary>True for a detached player window: routes keep popup=1 and never open another window.</summary>
    public bool IsPopup { get; }

    public State<Route> Current { get; }

    /// <summary>Raised after the current route changes (navigation, replace, or back).</summary>
    public event Action? Changed;

    public bool CanGoBack => _stack.Count > 0;

    public void Navigate(string to)
    {
        if (UiThread.Defer(() => Navigate(to))) return;
        var next = Prepare(to);
        // In multi-window mode a video/live click in the main window opens (or focuses) the
        // detached player window instead of replacing the main window's page.
        if (!IsPopup && ReferenceEquals(this, WindowContext.Main.Route) && DetachedWindows.TryOpen(next))
            return;
        var prev = Current.Value;
        if (prev.Hash == next.Hash)
        {
            Current.Value = next;
            Changed?.Invoke();
            return;
        }
        _stack.Add(prev.Hash);
        if (_stack.Count > HistoryMax) _stack.RemoveAt(0);
        Current.Value = next;
        Changed?.Invoke();
    }

    public void Replace(string to)
    {
        if (UiThread.Defer(() => Replace(to))) return;
        Current.Value = Prepare(to);
        Changed?.Invoke();
    }

    public void Back()
    {
        if (UiThread.Defer(Back)) return;
        if (_stack.Count == 0)
        {
            if (IsPopup) return;
            Current.Value = Route.Parse("/home");
            Changed?.Invoke();
            return;
        }
        var hash = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        Current.Value = Route.Parse(hash);
        Changed?.Invoke();
    }

    /// <summary>A detached window stays detached: append popup=1 to every route it navigates to.</summary>
    private Route Prepare(string to)
    {
        var target = string.IsNullOrWhiteSpace(to) ? "/home" : to;
        return Route.Parse(IsPopup ? AddPopupFlag(target) : target);
    }

    private static string AddPopupFlag(string to)
    {
        if (to.Contains("popup=1", StringComparison.Ordinal)) return to;
        return to.Contains('?') ? to + "&popup=1" : to + "?popup=1";
    }
}
