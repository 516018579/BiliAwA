using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// Geometry shared by the anime home banner and its loading skeleton. Mirroring bilibili.com/anime:
/// the hero is a 3:1 stage (fixed 440px tall when the window is narrow), the seven thumbnails keep
/// the site's 1.792:1 ratio and sit on a 14px gap inside a breakpoint-dependent centered body,
/// and the selected thumb grows by 34x19px while keeping its bottom edge anchored.
/// </summary>
internal static class AnimeBannerMetrics
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public const double ThumbRatio = 0.5579;
    public const double ThumbGap = 14;
    public const double ThumbGrowWidth = 34;
    public const double ThumbGrowHeight = 19;
    public const int DefaultColumns = 7;

    public readonly record struct Layout(
        double StageHeight,
        double HeadInset,
        double BodyInset,
        double ThumbWidth,
        double ThumbHeight,
        int Columns);

    public static Layout Compute(double contentWidth, double viewport, int itemCount)
    {
        if (viewport <= 1) viewport = contentWidth + 150;
        if (contentWidth <= 1) contentWidth = Math.Max(0, viewport - 150);
        if (viewport <= 1) viewport = 1280;
        if (contentWidth <= 1) contentWidth = Math.Max(0, viewport - 150);

        var columns = viewport >= 1400 ? 7 : 6;
        if (itemCount > 0) columns = Math.Min(columns, itemCount);
        if (columns < 1) columns = 1;

        var bodyWidth = viewport switch
        {
            <= 1139.8 => 1026,
            <= 1300.8 => viewport - 114,
            <= 1399.8 => 1186,
            <= 1559.8 => viewport - 274,
            <= 2060.8 => viewport - 280,
            _ => 1786,
        };
        var headWidth = viewport switch
        {
            <= 1139.8 => 1020,
            <= 1300.8 => viewport - 120,
            <= 1399.8 => 1180,
            <= 1559.8 => viewport - 120,
            <= 2060.8 => viewport - 280,
            _ => 1780,
        };
        bodyWidth = Math.Min(bodyWidth, contentWidth);
        headWidth = Math.Min(headWidth, contentWidth);
        bodyWidth = Math.Max(bodyWidth, 1);
        headWidth = Math.Max(headWidth, 1);

        var thumbWidth = Math.Max(1, (bodyWidth - (columns - 1) * ThumbGap) / columns);
        var thumbHeight = thumbWidth * ThumbRatio;
        var stageHeight = viewport <= 1320 ? 440 : contentWidth / 3.0;
        return new Layout(
            stageHeight,
            Math.Max(0, (contentWidth - headWidth) / 2),
            Math.Max(0, (contentWidth - bodyWidth) / 2),
            thumbWidth,
            thumbHeight,
            columns);
    }

    public static string Px(double value) => value.ToString("0.###", Inv) + "px";
}
