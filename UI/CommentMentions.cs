namespace BiliAwA.UI;

/// <summary>A selectable account for the @ picker in every comment composer.</summary>
public sealed class CommentMentionUser
{
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string Face { get; set; } = "";
}

public static class CommentMentions
{
    public const int MaxVisible = 8;

    /// <summary>
    /// Finds a whitespace-delimited @token ending at the caret (Chinese names can
    /// contain letters, so only whitespace closes a token). The query excludes @.
    /// </summary>
    public static bool TryActiveToken(string text, int caret, out int start, out string query)
    {
        start = -1; query = "";
        if (string.IsNullOrEmpty(text)) return false;
        if (caret < 0) caret = 0;
        if (caret > text.Length) caret = text.Length;
        var at = caret - 1;
        while (at >= 0 && text[at] != '@' && !char.IsWhiteSpace(text[at])) at--;
        if (at < 0 || text[at] != '@') return false;
        if (at > 0)
        {
            var prev = text[at - 1];
            if (char.IsLetterOrDigit(prev) || prev is '_' or '@') return false;
        }
        var value = text[(at + 1)..caret];
        if (value.Length > 30) return false;
        start = at; query = value;
        return true;
    }

    public static List<CommentMentionUser> Filter(string query, IEnumerable<CommentMentionUser> source)
    {
        var q = query.Trim();
        return source
            .Where(u => u.Mid > 0 && !string.IsNullOrWhiteSpace(u.Name))
            .Where(u => q.Length == 0 || u.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            .GroupBy(u => u.Mid)
            .Select(g => g.First())
            .Take(MaxVisible)
            .ToList();
    }

    public static List<CommentMentionUser> Merge(List<CommentMentionUser> first, IEnumerable<CommentMentionUser> second)
    {
        var result = new List<CommentMentionUser>();
        var seen = new HashSet<long>();
        foreach (var u in first.Concat(second))
        {
            if (u.Mid <= 0 || string.IsNullOrWhiteSpace(u.Name) || !seen.Add(u.Mid)) continue;
            result.Add(u);
            if (result.Count >= MaxVisible) break;
        }
        return result;
    }

    /// <summary>Only names still present in the message are sent as real mentions.</summary>
    public static Dictionary<string, long> ActiveMap(string text, IReadOnlyDictionary<string, long> chosen)
    {
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var kv in chosen)
        {
            if (text.Contains("@" + kv.Key, StringComparison.Ordinal)) map[kv.Key] = kv.Value;
        }
        return map;
    }
}