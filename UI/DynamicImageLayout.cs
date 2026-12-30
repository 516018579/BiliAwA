using System.Globalization;

namespace BiliAwA.UI;

/// <summary>
/// A one-image dynamic uses the official dynamic-home preview size algorithm
/// (`resolveOnePicSize`), since AwAUI's macOS backend has no CSS aspect-ratio
/// sizing. Forwarded posts keep their compact 108px square thumbnail.
/// </summary>
internal static class DynamicImageLayout
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string SingleStyle(DynamicImage image, bool small)
    {
        if (small) return "width:108px;height:108px;";
        if (image.Width <= 0 || image.Height <= 0) return "width:360px;height:203px;";

        var t = (double)image.Width;
        var n = (double)image.Height;
        double w;
        double h;
        if (t <= 360 && n <= 280)
        {
            w = t;
            h = n;
        }
        else if (n <= 280)
        {
            var r = Math.Round(n / 2, MidpointRounding.AwayFromZero);
            w = Math.Min(3 * r, Math.Round(t / 2, MidpointRounding.AwayFromZero));
            h = r;
        }
        else
        {
            var ratio = t / n;
            var inverse = n / t;
            if (ratio <= 2 && inverse <= 2 && (t > 360 || n > 280))
            {
                var widthFactor = t / 360;
                var heightFactor = n / 280;
                if (widthFactor > heightFactor)
                {
                    w = 360;
                    h = n / widthFactor;
                }
                else
                {
                    w = t / heightFactor;
                    h = 280;
                }
            }
            else if (inverse > 3)
            {
                w = 140;
                h = 280;
            }
            else if ((ratio > 2 || inverse > 2) && (t > 360 || n > 280))
            {
                if (t / 360 > n / 280)
                {
                    w = 360;
                    h = 180;
                }
                else
                {
                    w = 140;
                    h = 280;
                }
            }
            else if (t < 360)
            {
                if (ratio >= 1)
                {
                    w = 180;
                    h = w / ratio;
                }
                else if (ratio < 0.75)
                {
                    h = 240;
                    w = h * ratio;
                }
                else
                {
                    w = 240;
                    h = w / ratio;
                }
            }
            else if (t > 960)
            {
                if (ratio >= 1)
                {
                    w = 320;
                    h = w / ratio;
                }
                else if (ratio < 0.75)
                {
                    w = 240;
                    h = 320;
                }
                else
                {
                    w = 240;
                    h = w / ratio;
                }
            }
            else
            {
                if (ratio >= 1)
                {
                    w = 240;
                    h = w / ratio;
                }
                else if (ratio < 0.75)
                {
                    w = 240;
                    h = 320;
                }
                else
                {
                    w = 240;
                    h = w / ratio;
                }
            }
        }
        // The official page rounds the resolved preview box to whole pixels.
        return $"width:{Px(Math.Round(w, MidpointRounding.AwayFromZero))};height:{Px(Math.Round(h, MidpointRounding.AwayFromZero))};";
    }

    private static string Px(double value) => value.ToString("0.###", Inv) + "px";
}
