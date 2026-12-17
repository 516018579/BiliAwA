namespace BiliAwA.Core;

/// <summary>
/// Curated interface-font choices. Keys (not raw CSS) are what gets persisted in
/// settings.json, so a settings file can never inject arbitrary CSS and an unknown
/// or removed font simply falls back to the default on the next launch.
/// </summary>
public static class UiFonts
{
    public const string DefaultKey = "harmony";

    public sealed record Choice(string Key, string Label, string LatinName, string Note, string Stack);

    public static readonly IReadOnlyList<Choice> All =
    [
        new("harmony", "HarmonyOS Sans SC", "HarmonyOS Sans", "应用默认 · 现代几何黑体，字重层次丰富",
            "\"HarmonyOS Sans SC\", \"SF Pro Text\", \"PingFang SC\", \"Helvetica Neue\", \"Segoe UI\", \"Microsoft YaHei UI\", system-ui, sans-serif"),
        new("yahei", "微软雅黑", "Microsoft YaHei UI", "Windows 常见界面字体，笔画均匀、适配成熟",
            "\"Microsoft YaHei UI\", \"Microsoft YaHei\", \"PingFang SC\", \"Noto Sans SC\", sans-serif"),
        new("dengxian", "等线", "DengXian", "笔画清晰挺拔，小字号较利落",
            "\"DengXian\", \"Microsoft YaHei UI\", \"PingFang SC\", sans-serif"),
        new("noto", "思源黑体", "Noto Sans SC", "开放字形，结构饱满、易读",
            "\"Noto Sans SC\", \"Noto Sans CJK SC\", \"Source Han Sans SC\", \"PingFang SC\", sans-serif"),
        new("simhei", "黑体", "SimHei", "传统屏显黑体，笔画硬朗、对比明确",
            "\"SimHei\", \"Microsoft YaHei UI\", \"PingFang SC\", sans-serif"),
        new("simsun", "宋体", "SimSun", "带衬线的屏显字形，横细竖粗、点阵感明显",
            "\"SimSun\", \"Songti SC\", \"Microsoft YaHei UI\", serif"),
    ];

    /// <summary>Canonical persisted key for a (possibly null, stale or oddly-cased) value.</summary>
    public static string NormalizeKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            foreach (var choice in All)
            {
                if (string.Equals(choice.Key, key.Trim(), StringComparison.OrdinalIgnoreCase))
                    return choice.Key;
            }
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
        return All[0];
    }
}
