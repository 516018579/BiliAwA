using System.Text;
using TinyPinyin;

namespace BiliAwA.Core;

/// <summary>
/// Name search used by the following list: ordinary substring matching plus
/// case-insensitive pinyin initials (for example zsft → 作手峰途).
/// </summary>
public static class PinyinSearch
{
    // TinyPinyin assigns one common reading to each character. These are
    // additional initials for established surname/phrase readings (not tones),
    // so names such as 曾小贤 or 重庆 can also be found with their usual reading.
    private static readonly Dictionary<char, string> AdditionalInitials = new()
    {
        ['曾'] = "z",
        ['单'] = "sc",
        ['解'] = "x",
        ['仇'] = "q",
        ['区'] = "o",
        ['查'] = "z",
        ['覃'] = "q",
        ['乐'] = "y",
        ['种'] = "c",
        ['秘'] = "b",
        ['繁'] = "p",
        ['召'] = "s",
        ['折'] = "s",
        ['祭'] = "z",
        ['尉'] = "y",
        ['俟'] = "q",
        ['翟'] = "d",
        ['重'] = "c",
        ['长'] = "c",
        ['行'] = "h",
    };

    /// <summary>Returns true when the query occurs in the name or its pinyin initials.</summary>
    public static bool Matches(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query)) return false;

        var keyword = query.Trim();
        if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;

        // Initials are compared without spaces or punctuation, so both "zsft"
        // and "zs ft" work for names containing spaces.
        var needle = AsciiLettersOrDigits(keyword);
        if (needle.Length == 0) return false;

        // Keep one column per letter-producing character. A column lists every
        // acceptable initial for that character, avoiding combinatorial expansion.
        var columns = new List<string>(name.Length);
        foreach (var ch in name)
        {
            var options = InitialOptions(ch);
            if (options.Length > 0) columns.Add(options);
        }

        if (needle.Length > columns.Count) return false;
        for (var start = 0; start + needle.Length <= columns.Count; start++)
        {
            var matched = 0;
            while (matched < needle.Length && columns[start + matched].IndexOf(needle[matched]) >= 0)
                matched++;
            if (matched == needle.Length) return true;
        }
        return false;
    }

    private static string InitialOptions(char ch)
    {
        var raw = PinyinHelper.GetPinyinInitials(ch.ToString());
        var options = AsciiLettersOrDigits(raw);
        if (!AdditionalInitials.TryGetValue(ch, out var extra)) return options;

        var combined = new StringBuilder(options);
        foreach (var alternative in extra)
            if (combined.ToString().IndexOf(alternative) < 0) combined.Append(alternative);
        return combined.ToString();
    }

    private static string AsciiLettersOrDigits(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var ch in text)
            if (char.IsAsciiLetterOrDigit(ch)) result.Append(char.ToLowerInvariant(ch));
        return result.ToString();
    }
}
