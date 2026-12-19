using System;
using System.Collections.Generic;

namespace BiliAwA.UI;

/// <summary>Finds web links in plain chat text without disturbing surrounding characters.</summary>
public static class MessageLinks
{
    public readonly record struct Segment(string Text, string? Href);

    // Bare domains are only recognized for common web TLDs, so names such as
    // "BiliAwA.cs" or "Node.js" in ordinary chat text stay plain text.
    private static readonly HashSet<string> CommonTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "cn", "net", "org", "tv", "io", "cc", "me", "co", "app", "dev", "link",
        "top", "xyz", "info", "biz", "site", "online", "live", "club", "wiki", "moe", "ai",
        "edu", "gov", "cloud", "tech", "shop", "video", "art", "design", "pro", "gg",
    };

    public static List<Segment> Split(string text)
    {
        var segments = new List<Segment>();
        if (string.IsNullOrEmpty(text)) return segments;

        // Some comment / dynamic bodies contain real or entity-escaped HTML anchors.
        // Decode those first so the anchor's own label is shown instead of its href.
        var source = text;
        if (source.IndexOf("&lt;a", StringComparison.OrdinalIgnoreCase) >= 0
            && source.IndexOf("&lt;/a&gt;", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            source = System.Net.WebUtility.HtmlDecode(source);
        }

        var plainStart = 0;
        var i = 0;
        while (i < source.Length)
        {
            if (source[i] == '<' && TryAnchorAt(source, i, out var anchorEnd, out var anchorText, out var anchorHref))
            {
                if (i > plainStart) AppendPlain(segments, source[plainStart..i]);
                if (anchorText.Length > 0) segments.Add(new Segment(anchorText, anchorHref));
                i = anchorEnd;
                plainStart = i;
            }
            else
            {
                i++;
            }
        }
        if (plainStart < source.Length) AppendPlain(segments, source[plainStart..]);
        return segments;
    }

    private static void AppendPlain(List<Segment> segments, string text)
    {
        if (text.Length == 0) return;
        var plainStart = 0;
        var i = 0;
        while (i < text.Length)
        {
            if (TryLinkAt(text, i, out var end, out var href))
            {
                if (i > plainStart) segments.Add(new Segment(text[plainStart..i], null));
                segments.Add(new Segment(text[i..end], href));
                i = end;
                plainStart = i;
            }
            else
            {
                i++;
            }
        }
        if (plainStart < text.Length) segments.Add(new Segment(text[plainStart..], null));
    }

    /// <summary>Parses one literal &lt;a href="..."&gt;label&lt;/a&gt; starting at start; returns false to leave malformed tags as text.</summary>
    private static bool TryAnchorAt(string text, int start, out int end, out string label, out string? href)
    {
        end = start;
        label = "";
        href = null;
        if (start + 2 >= text.Length || text[start] != '<') return false;
        if (text[start + 1] != 'a' && text[start + 1] != 'A') return false;
        var after = start + 2;
        if (after >= text.Length || (!char.IsWhiteSpace(text[after]) && text[after] != '>')) return false;

        char quote = '\0';
        var openEnd = -1;
        for (var j = after; j < text.Length; j++)
        {
            var c = text[j];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'') { quote = c; continue; }
            if (c == '>') { openEnd = j; break; }
            if (c == '<') return false;
        }
        if (openEnd < 0) return false;

        var closeStart = -1;
        var closeEnd = -1;
        var scan = openEnd + 1;
        while (scan < text.Length)
        {
            var lt = text.IndexOf('<', scan);
            if (lt < 0) break;
            if (lt + 3 <= text.Length && text[lt + 1] == '/' && (text[lt + 2] == 'a' || text[lt + 2] == 'A'))
            {
                var k = lt + 3;
                while (k < text.Length && char.IsWhiteSpace(text[k])) k++;
                if (k < text.Length && text[k] == '>') { closeStart = lt; closeEnd = k + 1; break; }
            }
            scan = lt + 1;
        }
        if (closeStart < 0) return false;

        var attributeText = text[(start + 2)..openEnd];
        var rawHref = ExtractAttribute(attributeText, "href");
        label = CleanAnchorText(text[(openEnd + 1)..closeStart]);
        href = NormalizeAnchorHref(rawHref);
        if (label.Length == 0)
        {
            if (string.IsNullOrEmpty(href)) return false;
            label = href;
        }
        end = closeEnd;
        return true;
    }

    private static string? ExtractAttribute(string attributes, string name)
    {
        var i = 0;
        while (i < attributes.Length)
        {
            while (i < attributes.Length && (char.IsWhiteSpace(attributes[i]) || attributes[i] == '/')) i++;
            var nameStart = i;
            while (i < attributes.Length && !char.IsWhiteSpace(attributes[i]) && attributes[i] != '=' && attributes[i] != '>' && attributes[i] != '/') i++;
            if (i == nameStart) { i++; continue; }
            var attrName = attributes[nameStart..i];
            while (i < attributes.Length && char.IsWhiteSpace(attributes[i])) i++;
            string? value = null;
            if (i < attributes.Length && attributes[i] == '=')
            {
                i++;
                while (i < attributes.Length && char.IsWhiteSpace(attributes[i])) i++;
                if (i < attributes.Length && (attributes[i] == '"' || attributes[i] == '\''))
                {
                    var q = attributes[i++];
                    var valueStart = i;
                    while (i < attributes.Length && attributes[i] != q) i++;
                    value = attributes[valueStart..i];
                    if (i < attributes.Length) i++;
                }
                else
                {
                    var valueStart = i;
                    while (i < attributes.Length && !char.IsWhiteSpace(attributes[i]) && attributes[i] != '>') i++;
                    value = attributes[valueStart..i];
                }
            }
            if (attrName.Equals(name, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return null;
    }

    private static string CleanAnchorText(string inner)
    {
        if (string.IsNullOrEmpty(inner)) return "";
        var sb = new System.Text.StringBuilder(inner.Length);
        var inTag = false;
        foreach (var ch in inner)
        {
            if (ch == '<') { inTag = true; continue; }
            if (ch == '>') { inTag = false; continue; }
            if (!inTag) sb.Append(ch);
        }
        return System.Net.WebUtility.HtmlDecode(sb.ToString()).Trim();
    }

    private static string? NormalizeAnchorHref(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = System.Net.WebUtility.HtmlDecode(raw).Trim();
        if (value.Length == 0) return null;
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return IsWebUrl(value, out _) ? value : null;
        }
        // Reject other schemes (javascript:, data:, mailto:, ...). Bare domains are allowed.
        if (value.IndexOf(':') >= 0) return null;
        var withScheme = "https://" + value;
        return IsWebUrl(withScheme, out var uri) && uri is not null && IsBareHost(uri.Host) ? withScheme : null;
    }

    private static bool TryLinkAt(string text, int start, out int end, out string href)
    {
        end = start;
        href = "";
        var c = text[start];
        if (!IsAsciiLetterOrDigit(c)) return false;

        // Do not start in the middle of a word, an e-mail address, or another path.
        if (start > 0)
        {
            var prev = text[start - 1];
            if (IsAsciiLetterOrDigit(prev) || prev is '@' or '_' or '.' or '-' or '/' or ':' or '\\') return false;
        }

        var explicitScheme = StartsWith(text, start, "https://") || StartsWith(text, start, "http://");

        var runEnd = start;
        while (runEnd < text.Length && IsUrlChar(text[runEnd])) runEnd++;
        runEnd = TrimTrailingPunctuation(text, start, runEnd);
        if (runEnd <= start) return false;

        var candidate = text[start..runEnd];
        if (explicitScheme)
        {
            if (!IsWebUrl(candidate, out _)) return false;
            end = runEnd;
            href = candidate;
            return true;
        }

        // Bare domains: www.example.com, example.com/path, b23.tv/abc, bilibili.com.
        var authorityEnd = candidate.IndexOfAny(new[] { '/', '?', '#' });
        var authority = authorityEnd < 0 ? candidate : candidate[..authorityEnd];
        var colon = authority.LastIndexOf(':');
        if (colon >= 0)
        {
            // Only a numeric port is allowed here; userinfo is intentionally not a bare domain.
            var port = authority[(colon + 1)..];
            if (port.Length == 0 || port.Length > 5 || !IsAsciiDigits(port)) return false;
            authority = authority[..colon];
        }
        if (!IsBareHost(authority)) return false;
        var withScheme = "https://" + candidate;
        if (!IsWebUrl(withScheme, out _)) return false;
        end = runEnd;
        href = withScheme;
        return true;
    }

    private static bool IsUrlChar(char c)
    {
        // ASCII URLs only: this keeps Chinese sentences and punctuation after a link out of the href.
        return c > 0x20 && c < 0x7f && c is not ('<' or '>' or '"' or '\'' or '`' or '\\' or '|' or '^' or '{' or '}' or '[' or ']');
    }

    private static int TrimTrailingPunctuation(string text, int start, int end)
    {
        while (end > start)
        {
            var last = text[end - 1];
            if (last is '.' or ',' or '!' or '?' or ';' or ':' or '\'' or '"')
            {
                end--;
                continue;
            }
            if (last == ')')
            {
                var opens = 0;
                var closes = 0;
                for (var j = start; j < end; j++)
                {
                    if (text[j] == '(') opens++;
                    else if (text[j] == ')') closes++;
                }
                if (closes > opens)
                {
                    end--;
                    continue;
                }
            }
            break;
        }
        return end;
    }

    private static bool IsBareHost(string host)
    {
        if (host.Length == 0 || host.Length > 253) return false;
        var labels = host.Split('.');
        if (labels.Length < 2) return false;
        foreach (var label in labels)
        {
            if (label.Length == 0 || label.Length > 63) return false;
            if (!IsAsciiLetterOrDigit(label[0]) || !IsAsciiLetterOrDigit(label[^1])) return false;
            foreach (var ch in label)
            {
                if (!IsAsciiLetterOrDigit(ch) && ch != '-') return false;
            }
        }
        return CommonTlds.Contains(labels[^1]);
    }

    private static bool IsWebUrl(string candidate, out Uri? uri)
    {
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri)) return false;
        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host);
    }

    private static bool StartsWith(string text, int start, string value)
        => start + value.Length <= text.Length && string.Compare(text, start, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) == 0;

    private static bool IsAsciiLetterOrDigit(char c)
        => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';

    private static bool IsAsciiDigits(string value)
    {
        foreach (var c in value) if (c is < '0' or > '9') return false;
        return true;
    }
}
