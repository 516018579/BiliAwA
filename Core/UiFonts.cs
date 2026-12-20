namespace BiliAwA.Core;

/// <summary>
/// Curated interface-font choices. Keys (not raw CSS) are what gets persisted in
/// settings.json. Built-in choices live here; user-added local fonts use a
/// "local:&lt;family&gt;" key and are only turned into a CSS font stack after the
/// family name has been checked against the fonts installed on this machine.
/// </summary>
public static class UiFonts
{
    public const string SystemKey = "system";
    public const string LocalPrefix = "local:";
    public const string DefaultKey = SystemKey;
    public const int MaxLocalFonts = 40;
    public const int MaxFamilyLength = 120;

    public sealed record Choice(string Key, string Label, string LatinName, string Note, string Stack)
    {
        /// <summary>Families whose presence on this machine makes the font available.</summary>
        public string[] PrimaryFamilies { get; init; } = Array.Empty<string>();
        public bool IsSystem => Key == SystemKey;
        public bool IsLocal => Key.StartsWith(LocalPrefix, StringComparison.Ordinal);
    }

    public const string SystemStack =
        "system-ui, -apple-system, \"SF Pro Text\", \"PingFang SC\", \"Helvetica Neue\", \"Segoe UI\", \"Microsoft YaHei UI\", sans-serif";

    public static readonly Choice SystemDefault = new(
        SystemKey, "系统默认", "System Default", "跟随系统设置，自动使用本机默认界面字体", SystemStack);

    public static readonly IReadOnlyList<Choice> All =
    [
        new("harmony", "HarmonyOS Sans SC", "HarmonyOS Sans", "现代几何黑体，字重层次丰富",
            "\"HarmonyOS Sans SC\", \"SF Pro Text\", \"PingFang SC\", \"Helvetica Neue\", \"Segoe UI\", \"Microsoft YaHei UI\", system-ui, sans-serif")
        { PrimaryFamilies = new[] { "HarmonyOS Sans SC" } },
        new("yahei", "微软雅黑", "Microsoft YaHei UI", "Windows 常见界面字体，笔画均匀、适配成熟",
            "\"Microsoft YaHei UI\", \"Microsoft YaHei\", \"PingFang SC\", \"Noto Sans SC\", sans-serif")
        { PrimaryFamilies = new[] { "Microsoft YaHei UI", "Microsoft YaHei" } },
        new("dengxian", "等线", "DengXian", "笔画清晰挺拔，小字号较利落",
            "\"DengXian\", \"Microsoft YaHei UI\", \"PingFang SC\", sans-serif")
        { PrimaryFamilies = new[] { "DengXian" } },
        new("noto", "思源黑体", "Noto Sans SC", "开放字形，结构饱满、易读",
            "\"Noto Sans SC\", \"Noto Sans CJK SC\", \"Source Han Sans SC\", \"PingFang SC\", sans-serif")
        { PrimaryFamilies = new[] { "Noto Sans SC", "Noto Sans CJK SC", "Source Han Sans SC" } },
        new("simhei", "黑体", "SimHei", "传统屏显黑体，笔画硬朗、对比明确",
            "\"SimHei\", \"Microsoft YaHei UI\", \"PingFang SC\", sans-serif")
        { PrimaryFamilies = new[] { "SimHei" } },
        new("simsun", "宋体", "SimSun", "带衬线的屏显字形，横细竖粗、点阵感明显",
            "\"SimSun\", \"Songti SC\", \"Microsoft YaHei UI\", serif")
        { PrimaryFamilies = new[] { "SimSun" } },
    ];

    public static bool IsLocalKey(string? key)
        => key is not null && key.StartsWith(LocalPrefix, StringComparison.OrdinalIgnoreCase);

    public static string LocalFamily(string key)
        => IsLocalKey(key) ? key.Substring(LocalPrefix.Length).Trim() : "";

    public static string QuoteFamily(string family)
    {
        var sb = new System.Text.StringBuilder(family.Length + 2);
        sb.Append('"');
        foreach (var ch in family)
        {
            if (char.IsControl(ch)) continue;
            if (ch is '"' or '\\') sb.Append('\\');
            sb.Append(ch);
        }
        sb.Append('"');
        return sb.ToString();
    }

    public static Choice Local(string family)
    {
        var clean = family.Trim();
        return new Choice(LocalPrefix + clean, clean, clean, "本机已安装字体",
            QuoteFamily(clean) + ", " + SystemStack)
        { PrimaryFamilies = new[] { clean } };
    }

    /// <summary>Canonical persisted key for a (possibly null, stale or oddly-cased) value.</summary>
    public static string NormalizeKey(string? key, IEnumerable<string>? added = null, IEnumerable<string>? removed = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return DefaultKey;
        var k = key.Trim();
        if (k.Equals(SystemKey, StringComparison.OrdinalIgnoreCase)) return SystemKey;
        foreach (var choice in All)
        {
            if (!string.Equals(choice.Key, k, StringComparison.OrdinalIgnoreCase)) continue;
            if (removed is not null && removed.Any(r => string.Equals(r, choice.Key, StringComparison.OrdinalIgnoreCase)))
                return DefaultKey;
            return choice.Key;
        }
        if (IsLocalKey(k))
        {
            var family = LocalFamily(k);
            if (family.Length == 0 || family.Length > MaxFamilyLength) return DefaultKey;
            if (added is not null)
            {
                var match = added.FirstOrDefault(a => string.Equals(a, family, StringComparison.OrdinalIgnoreCase));
                if (match is null) return DefaultKey;
                return LocalPrefix + match;
            }
            return LocalPrefix + family;
        }
        return DefaultKey;
    }

    public static Choice Resolve(string? key)
    {
        var normalized = NormalizeKey(key);
        foreach (var choice in All)
        {
            if (choice.Key == normalized) return choice;
        }
        if (IsLocalKey(normalized)) return Local(LocalFamily(normalized));
        return SystemDefault;
    }

    public static List<string> CleanFamilies(IEnumerable<string>? families)
    {
        var list = new List<string>();
        if (families is null) return list;
        foreach (var raw in families)
        {
            if (raw is null) continue;
            var clean = new string(raw.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
            if (clean.Length == 0 || clean.Length > MaxFamilyLength) continue;
            if (list.Any(x => string.Equals(x, clean, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(clean);
            if (list.Count >= MaxLocalFonts) break;
        }
        return list;
    }

    public static List<string> CleanRemoved(IEnumerable<string>? keys)
    {
        var list = new List<string>();
        if (keys is null) return list;
        foreach (var raw in keys)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var k = raw.Trim();
            foreach (var choice in All)
            {
                if (!string.Equals(choice.Key, k, StringComparison.OrdinalIgnoreCase)) continue;
                if (!list.Contains(choice.Key)) list.Add(choice.Key);
                break;
            }
        }
        return list;
    }
}
