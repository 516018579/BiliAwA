using System.Globalization;
using System.Text.Json;

namespace BiliAwA.Core;

/// <summary>
/// Tolerant JSON accessors. Bilibili returns numbers, numeric strings and nulls
/// interchangeably, so every read is defensive and never throws.
/// </summary>
internal static class J
{
    public static JsonElement? Prop(this JsonElement? e, string name)
    {
        if (e is not { ValueKind: JsonValueKind.Object }) return null;
        // Go decodes `"x": null` into a nil pointer, so callers test `!= nil` and get false.
        // Mirror that here, otherwise an explicitly-null object reads as an empty one.
        if (!e.Value.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.Null ? null : v;
    }

    public static IReadOnlyList<JsonElement> Items(this JsonElement? e)
        => e is { ValueKind: JsonValueKind.Array }
            ? e.Value.EnumerateArray().ToArray()
            : Array.Empty<JsonElement>();

    public static IReadOnlyList<JsonElement> Arr(this JsonElement? e, string name)
        => e.Prop(name).Items();

    public static string Str(this JsonElement? e, string name)
        => e.Prop(name).Text();

    public static string StrOr(this JsonElement? e, string name, string fallback)
    {
        var s = e.Str(name);
        return s.Length == 0 ? fallback : s;
    }

    public static string Text(this JsonElement? e)
    {
        if (e is null) return "";
        var v = e.Value;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    public static long Long(this JsonElement? e, string name) => e.Prop(name).Long();
    public static long Long(this JsonElement? e) => ParseLong(e.Text());
    public static int Int(this JsonElement? e, string name) => (int)e.Long(name);
    public static int Int(this JsonElement? e) => (int)e.Long();
    public static double Dbl(this JsonElement? e, string name) => ParseDouble(e.Str(name));
    public static double Dbl(this JsonElement? e) => ParseDouble(e.Text());

    public static bool Bool(this JsonElement? e, string name)
    {
        var v = e.Prop(name);
        if (v is null) return false;
        return v.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => v.Value.GetDouble() != 0,
            JsonValueKind.String => v.Value.GetString() is { } s && (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    public static List<string> StrList(this JsonElement? e, string name)
    {
        var list = new List<string>();
        foreach (var it in e.Arr(name))
        {
            var s = ((JsonElement?)it).Text();
            if (s.Length > 0) list.Add(s);
        }
        return list;
    }

    public static long ParseLong(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        if (long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return double.IsNaN(d) || double.IsInfinity(d) ? 0 : (long)d;
        return 0;
    }

    public static int ParseInt(string s) => (int)ParseLong(s);

    public static double ParseDouble(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return double.IsNaN(d) || double.IsInfinity(d) ? 0 : d;
        return 0;
    }

    /// <summary>Go's absURL: protocol-relative to https, keep absolute http(s), prefix anything else.</summary>
    public static string AbsUrl(string u)
    {
        if (string.IsNullOrEmpty(u)) return "";
        if (u.Length > 1 && u[0] == '/' && u[1] == '/') return "https:" + u;
        if (u.Length > 4 && u.StartsWith("http", StringComparison.Ordinal)) return u;
        return "https:" + u;
    }

    /// <summary>Parses content.jump_url into raw-URL -> highlighted link [title, icon] entries.</summary>
    public static Dictionary<string, CommentJumpLink> JumpLinks(JsonElement? content)
    {
        var map = new Dictionary<string, CommentJumpLink>(StringComparer.Ordinal);
        if (content.Prop("jump_url") is not { ValueKind: JsonValueKind.Object } raw) return map;
        foreach (var entry in raw.EnumerateObject())
        {
            var title = entry.Value.Str("title").Trim();
            var icon = entry.Value.Str("prefix_icon");
            if (icon.Length == 0) icon = entry.Value.Str("prefixIcon");
            if (entry.Name.Length == 0 || (title.Length == 0 && icon.Length == 0)) continue;
            map[entry.Name] = new CommentJumpLink
            {
                Url = entry.Name,
                Title = title,
                PrefixIcon = AbsUrl(icon),
            };
        }
        return map;
    }

    // -----------------------------------------------------------------------
    // Non-nullable receivers. C# will not bind an extension declared on T? to a
    // T receiver, but a JsonElement can come straight out of GetAsync, so every
    // helper needs the plain-struct overload as well.
    // -----------------------------------------------------------------------

    public static JsonElement? Prop(this JsonElement e, string name) => ((JsonElement?)e).Prop(name);
    public static IReadOnlyList<JsonElement> Items(this JsonElement e) => ((JsonElement?)e).Items();
    public static IReadOnlyList<JsonElement> Arr(this JsonElement e, string name) => ((JsonElement?)e).Arr(name);
    public static string Str(this JsonElement e, string name) => ((JsonElement?)e).Str(name);
    public static string StrOr(this JsonElement e, string name, string fallback) => ((JsonElement?)e).StrOr(name, fallback);
    public static string Text(this JsonElement e) => ((JsonElement?)e).Text();
    public static long Long(this JsonElement e, string name) => ((JsonElement?)e).Long(name);
    public static long Long(this JsonElement e) => ((JsonElement?)e).Long();
    public static int Int(this JsonElement e, string name) => ((JsonElement?)e).Int(name);
    public static int Int(this JsonElement e) => ((JsonElement?)e).Int();
    public static double Dbl(this JsonElement e, string name) => ((JsonElement?)e).Dbl(name);
    public static double Dbl(this JsonElement e) => ((JsonElement?)e).Dbl();
    public static bool Bool(this JsonElement e, string name) => ((JsonElement?)e).Bool(name);
    public static List<string> StrList(this JsonElement e, string name) => ((JsonElement?)e).StrList(name);
}
