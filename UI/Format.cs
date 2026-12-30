using System.Globalization;
using System.Text.RegularExpressions;

namespace BiliAwA.UI;

/// <summary>Port of src/lib/format.ts and src/lib/media.ts.</summary>
public static class Fmt
{
    public static string Count(long n)
    {
        if (n <= 0) return "0";
        if (n >= 100_000_000) return Trim(n / 100_000_000.0) + "亿";
        if (n >= 10_000) return Trim(n / 10_000.0) + "万";
        return n.ToString(CultureInfo.InvariantCulture);
    }

    private static string Trim(double v)
    {
        var s = v.ToString("0.0", CultureInfo.InvariantCulture);
        return s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s;
    }

    public static string ShortCount(long n) =>
        n >= 10_000 ? Trim(n / 10_000.0) + "万" : n.ToString(CultureInfo.InvariantCulture);

    public static string Duration(long seconds)
    {
        if (seconds <= 0) return "";
        var h = seconds / 3600;
        var m = seconds % 3600 / 60;
        var s = seconds % 60;
        return h > 0
            ? $"{h}:{m:00}:{s:00}"
            : $"{m}:{s:00}";
    }

    public static string Duration(double seconds) => Duration((long)Math.Round(seconds));

    /// <summary>今天 / 昨天 / N 天前 / YYYY-MM-DD, matching BiliGo's fmtWatchDate with ISO dates.</summary>
    public static string WatchDate(long unix)
    {
        if (unix <= 0) return "";
        var d = System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().DateTime.Date;
        var today = System.DateTimeOffset.Now.ToLocalTime().DateTime.Date;
        var days = (int)System.Math.Round((today - d).TotalDays);
        if (days <= 0) return "今天";
        if (days == 1) return "昨天";
        if (days < 7) return days + " 天前";
        return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string DateTime(long unix)
    {
        if (unix <= 0) return "";
        var d = System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
        return d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Full publish timestamp formatted like the reference meta row: yyyy-MM-dd HH:mm:ss.</summary>
    public static string FullDateTime(long unix)
    {
        if (unix <= 0) return "";
        return System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>Compact publish time shown on the right of the UP row (BiliGo fmtPubDate).</summary>
    public static string PubDate(long unix)
    {
        if (unix <= 0) return "";
        var diff = System.DateTimeOffset.Now.ToUnixTimeSeconds() - unix;
        if (diff < 60) return "刚刚";
        if (diff < 3600) return $"{diff / 60} 分钟前";
        if (diff < 86400) return $"{diff / 3600} 小时前";
        var d = System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
        var now = System.DateTimeOffset.Now.ToLocalTime();
        var days = (int)System.Math.Round((now.Date - d.Date).TotalDays);
        if (days == 1) return "昨天";
        if (days < 7) return $"{days} 天前";
        return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Relative time (BiliGo timeAgo).</summary>
    public static string Ago(long unix)
    {
        if (unix <= 0) return "";
        var diff = System.DateTimeOffset.Now.ToUnixTimeSeconds() - unix;
        if (diff < 60) return "刚刚";
        if (diff < 3600) return $"{diff / 60} 分钟前";
        if (diff < 86400) return $"{diff / 3600} 小时前";
        if (diff < 86400 * 30) return $"{diff / 86400} 天前";
        var d = System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
        return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string Date(long unix) =>
        unix <= 0 ? "" : System.DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Truncates free text so single-line labels cannot overflow their column.</summary>
    public static string Cap(string? text, int max)
    {
        var t = (text ?? string.Empty).Trim();
        return t.Length <= max ? t : t[..max].TrimEnd() + "…";
    }

    /// <summary>Truncates by display width (a CJK glyph counts as two units). This engine
    /// paints text outside a fixed-height box instead of clipping it, so a rail tile title
    /// has to be shortened to what its two lines can hold.</summary>
    public static string Fit(string? text, int units)
    {
        var t = (text ?? string.Empty).Trim();
        var width = 0;
        for (var i = 0; i < t.Length; i++)
        {
            var w = t[i] > 0x2E80 ? 2 : 1;
            if (width + w > units) return t[..i].TrimEnd() + "…";
            width += w;
        }
        return t;
    }

    public static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;

    /// <summary>Appends the Bilibili image resizing suffix; hosts without /bfs are untouched.</summary>
    public static string Img(string? src, int width = 640)
    {
        if (string.IsNullOrWhiteSpace(src)) return "";
        var url = src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src;
        if (!url.Contains("/bfs/", StringComparison.Ordinal)) return url;
        var stripped = Regex.Replace(url, @"@[^/]*$", "");
        return BiliAwA.Core.AppServices.Media.Image(stripped + $"@{Math.Max(64, width)}w_{Math.Max(64, (int)(width * 0.6))}h_1c.webp");
    }

    /// <summary>Width-only resize preserves the source proportions; the layout or CSS supplies any later crop.</summary>
    public static string WidthImg(string? src, int width = 640)
    {
        if (string.IsNullOrWhiteSpace(src)) return "";
        var url = src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src;
        if (!url.Contains("/bfs/", StringComparison.Ordinal)) return url;
        var stripped = Regex.Replace(url, @"@[^/]*$", "");
        return BiliAwA.Core.AppServices.Media.Image(stripped + $"@{Math.Max(64, width)}w.webp");
    }

    /// <summary>Portrait poster thumbnail: a width-only resize keeps the source 3:4 framing;
    /// the landscape crop used by <see cref="Img"/> cuts off most of a poster cover.</summary>
    public static string PosterImg(string? src, int width = 480) => WidthImg(src, width);

    /// <summary>Loads the original picture (without the thumbnail crop suffix) for the comment viewer.</summary>
    public static string OriginalImg(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return "";
        var url = src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src;
        if (!url.Contains("/bfs/", StringComparison.Ordinal)) return url;
        var stripped = Regex.Replace(url, @"@[^/]*$", "");
        return BiliAwA.Core.AppServices.Media.Image(stripped);
    }

    /// <summary>Square avatar thumbnail (96x96, same 1:1 crop as Bilibili's own avatar URLs).</summary>
    public static string Face(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return "";
        var url = src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src;
        if (!url.Contains("/bfs/", StringComparison.Ordinal)) return url;
        var stripped = Regex.Replace(url, @"@[^/]*$", "");
        return BiliAwA.Core.AppServices.Media.Image(stripped + "@96w_96h_1c.webp");
    }

    public static string Esc(string? s) => s ?? "";

    public static string Timecode(double seconds)
    {
        var s = (long)Math.Floor(seconds);
        return $"{s / 60:00}:{s % 60:00}";
    }

    /// <summary>Image-only private messages keep the placeholder on its own line
    /// in the reference layout.</summary>
    public static string MsgText(string content)
    {
        if (string.IsNullOrEmpty(content)) return "";
        return content.Replace("[图片] http", "[图片]\nhttp");
    }
}
