using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BiliAwA.Core;

/// <summary>
/// Picks the super-resolution model for a video when the user leaves the choice on "auto".
/// The rules mirror Bili-Space's auto detection: animation zones first, then the zone name and
/// tags for animation-only wording (MAD/AMV/MMD, hand-drawn, virtual idols, ...).
/// </summary>
public static class AnimeClassifier
{
    // Bilibili zones: 动画, MAD·AMV, MMD·3D, 动画综合, 短片·手书·配音, 番剧, 连载/完结动画,
    // 国创 and their sub-zones.
    private static readonly HashSet<long> AnimeZones = new()
    {
        1, 24, 25, 27, 47, 253, 13, 33, 32, 51, 152, 167, 153, 168, 169, 195, 170,
    };

    private static readonly Regex Wording = new(
        "动画|番剧|国创|动漫|MAD|AMV|MMD|手书|虚拟UP|VUP|二次元",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>True when the video should use the Anime4K model under the automatic choice.</summary>
    public static bool IsAnime(long tid, string? tname, IReadOnlyList<string>? tags)
    {
        if (AnimeZones.Contains(tid)) return true;
        var text = (tname ?? "") + " " + string.Join(" ", tags ?? Array.Empty<string>());
        return Wording.IsMatch(text);
    }
}
