using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// AwAUI's macOS backend has no CSS aspect-ratio sizing, so a one-image dynamic
/// uses the original pixel dimensions returned by Bilibili to keep its natural
/// proportions inside the 420x340 (or 108-wide repost) image box.
/// </summary>
internal static class DynamicImageLayout
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string SingleStyle(DynamicImage image, bool small)
    {
        var maxW = small ? 108.0 : 420.0;
        var maxH = small ? 108.0 : 340.0;
        var w = image.Width;
        var h = image.Height;
        if (w <= 0 || h <= 0) return $"width:{Px(maxW)};height:{Px(small ? 108.0 : 236.0)};";
        var scale = Math.Min(1.0, Math.Min(maxW / w, maxH / h));
        return $"width:{Px(w * scale)};height:{Px(h * scale)};";
    }

    private static string Px(double value) => value.ToString("0.###", Inv) + "px";
}
