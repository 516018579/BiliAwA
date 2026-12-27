using System;
using System.Collections.Generic;
using System.Linq;
using BiliAwA.Core;

namespace BiliAwA.UI;

/// <summary>
/// Applies 设置 → 动态 rules to the followed-dynamics timeline. Filtering is
/// presentation-only: pages keep coming from the original timeline cursor, so
/// changing a rule immediately reveals/hides the cards already loaded.
/// </summary>
public static class DynamicFeedFilter
{
    public static List<DynamicItem> Apply(IEnumerable<DynamicItem> items, DynamicSettings settings)
    {
        var ups = new HashSet<string>(
            settings.BlockedUps.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()),
            StringComparer.Ordinal);
        var keywords = settings.BlockedKeywords
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToList();
        var result = new List<DynamicItem>();
        foreach (var item in items)
        {
            if (settings.BlockLiveReplay && IsLiveReplay(item)) continue;
            if (settings.BlockCharging && IsLockedCharging(item)) continue;
            // 与推荐流一致：按 UP 名称精确匹配（忽略首尾空白）。
            if (ups.Count > 0 && ups.Contains((item.Owner?.Name ?? "").Trim())) continue;
            if (keywords.Count > 0 && MatchesKeyword(item, keywords)) continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>直播回放动态：module_author.pub_action = “投稿了直播回放”。转发的内容同样命中。</summary>
    public static bool IsLiveReplay(DynamicItem item)
    {
        if ((item.PubAction ?? "").Contains("直播回放", StringComparison.Ordinal)) return true;
        return item.Orig is { } orig && IsLiveReplay(orig);
    }

    /// <summary>
    /// 未开通充电时的充电专属动态：正文被平台隐藏，只剩“充电专属”标记和一个空壳。
    /// 已开通（或限时免费等能看到正文）的充电内容不带正文缺失的空壳，因此不会被隐藏。
    /// </summary>
    public static bool IsLockedCharging(DynamicItem item)
    {
        if (item.Blocked is { Charging: true }) return true;
        if (!item.IsOnlyFans && !(item.Badge ?? "").Contains("充电", StringComparison.Ordinal)) return false;
        return string.IsNullOrEmpty(item.Text) && item.Images.Count == 0 && item.Video is null &&
               item.Live is null && item.Orig is null && item.Reserve is null;
    }

    public static bool MatchesKeyword(DynamicItem item, IReadOnlyList<string> keywords)
    {
        var text = TextOf(item);
        if (item.Orig is { } orig) text += "\n" + TextOf(orig);
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string TextOf(DynamicItem item)
    {
        var parts = new List<string> { item.Text ?? "" };
        if (!string.IsNullOrEmpty(item.Video?.Title)) parts.Add(item.Video.Title);
        if (!string.IsNullOrEmpty(item.Live?.Title)) parts.Add(item.Live.Title);
        if (!string.IsNullOrEmpty(item.Reserve?.Title)) parts.Add(item.Reserve.Title);
        return string.Join("\n", parts);
    }
}
