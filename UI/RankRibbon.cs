using System.Collections.Concurrent;
using AwAUI.Svg;

namespace BiliAwA.UI;

/// <summary>Vector corner ribbons for the ranking posters. Keeps the curved silhouette and gradients identical on every host renderer.</summary>
public static class RankRibbon
{
    private static readonly ConcurrentDictionary<int, SvgDocument> Cache = new();

    public static SvgDocument Art(int rank)
    {
        var key = rank >= 1 && rank <= 3 ? rank : 0;
        return Cache.GetOrAdd(key, _ => Icons.Parse(Markup(key)));
    }

    private static string Markup(int medal)
    {
        // The ribbon is narrower at the bottom; the right side sweeps inward in a soft S-curve.
        const string outline = "M 0 7 Q 0 0 7 0 L 32 0 Q 39 0 39 7 Q 39 11 36.5 15.5 L 29 28.5 Q 26 34 20 34 L 7 34 Q 0 34 0 27 Z";
        var fill = medal switch
        {
            1 => "url(#rb)",
            2 => "url(#rb)",
            3 => "url(#rb)",
            _ => "#7c869b"
        };
        var stops = medal switch
        {
            1 => "<stop offset='0' stop-color='#fff58c'/><stop offset='.18' stop-color='#ffea6e'/><stop offset='.42' stop-color='#ffdb5f'/><stop offset='.68' stop-color='#ffc23a'/><stop offset='1' stop-color='#ffa526'/>",
            2 => "<stop offset='0' stop-color='#c5f3ff'/><stop offset='.2' stop-color='#b8e7fa'/><stop offset='.45' stop-color='#a8d8ef'/><stop offset='.82' stop-color='#96bfe1'/><stop offset='1' stop-color='#91b2dc'/>",
            3 => "<stop offset='0' stop-color='#ffddbd'/><stop offset='.2' stop-color='#ffd4b7'/><stop offset='.45' stop-color='#fbc3ae'/><stop offset='.72' stop-color='#f6b39e'/><stop offset='1' stop-color='#f09b90'/>",
            _ => string.Empty
        };
        var defs = stops.Length == 0 ? string.Empty : "<defs><linearGradient id='rb' x1='0' y1='0' x2='0' y2='1'>" + stops + "</linearGradient></defs>";
        return "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='34' viewBox='0 0 40 34'>" + defs + "<path d='" + outline + "' fill='" + fill + "'/></svg>";
    }
}