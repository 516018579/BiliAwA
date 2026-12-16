using System;
using System.Collections.Generic;
using System.Linq;

namespace BiliAwA.UI;

/// <summary>Shared tokenizer for live danmaku: both the chat list and the player overlay
/// render the same inline picture tokens in the same order.</summary>
public static class LiveEmotes
{
    public readonly record struct Part(string Text, LiveEmote? Emote);

    // Split around the longest matching emote token first, like BiliSail's
    // LiveChatContent; unknown bracket text stays readable as plain text.
    public static List<Part> Split(LiveMsg m)
    {
        var result = new List<Part>();
        var text = m.Text ?? "";
        if (text.Length == 0) return result;
        if (m.Emotes.Count == 0) { result.Add(new Part(text, null)); return result; }
        var tokens = m.Emotes.Keys.Where(k => k.Length > 0 && text.Contains(k, StringComparison.Ordinal))
            .OrderByDescending(k => k.Length).ToList();
        if (tokens.Count == 0) { result.Add(new Part(text, null)); return result; }
        var cursor = 0;
        while (cursor < text.Length)
        {
            var bestAt = text.Length;
            string? best = null;
            foreach (var token in tokens)
            {
                var at = text.IndexOf(token, cursor, StringComparison.Ordinal);
                if (at >= 0 && at < bestAt) { bestAt = at; best = token; }
            }
            if (best is null)
            {
                result.Add(new Part(text[cursor..], null));
                break;
            }
            if (bestAt > cursor) result.Add(new Part(text[cursor..bestAt], null));
            result.Add(new Part(best, m.Emotes[best]));
            cursor = bestAt + best.Length;
        }
        return result;
    }
}
