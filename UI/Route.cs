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
        if (name is not ("home" or "video" or "live" or "space" or "search" or "dynamic" or "mine" or "messages" or "settings"))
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

public static class Router
{
    private const int HistoryMax = 50;
    private static readonly List<string> Stack = new();

    public static State<Route> Current { get; } = new(Route.Parse("/home"));

    /// <summary>Raised after the current route changes (navigation, replace, or back).</summary>
    public static event Action? Changed;

    public static bool CanGoBack => Stack.Count > 0;

    public static void Navigate(string to)
    {
        var next = Route.Parse(to);
        var prev = Current.Value;
        if (prev.Hash == next.Hash)
        {
            Current.Value = next;
            Changed?.Invoke();
            return;
        }
        Stack.Add(prev.Hash);
        if (Stack.Count > HistoryMax) Stack.RemoveAt(0);
        Current.Value = next;
        Changed?.Invoke();
    }

    public static void Replace(string to)
    {
        Current.Value = Route.Parse(to);
        Changed?.Invoke();
    }

    public static void Back()
    {
        if (Stack.Count == 0)
        {
            Current.Value = Route.Parse("/home");
            Changed?.Invoke();
            return;
        }
        var hash = Stack[^1];
        Stack.RemoveAt(Stack.Count - 1);
        Current.Value = Route.Parse(hash);
        Changed?.Invoke();
    }
}
