using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BiliAwA.Core;

/// <summary>One danmaku source attached to a video part (cid).</summary>
public sealed class DanmakuSource
{
    public string Id { get; init; } = "";
    /// <summary>native, dandanplay, url or bahamut.</summary>
    public string Kind { get; init; } = "url";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public long EpisodeId { get; init; }
    /// <summary>Per-source timeline offset in seconds; positive delays the comments.</summary>
    public double OffsetSeconds { get; internal set; }
    public List<Danmaku> Comments { get; internal set; } = new();
}

/// <summary>
/// In-memory registry of the danmaku sources of each video part (keyed by cid).
/// Bilibili's own list plus any third-party / manually added lists live side by side so
/// each keeps its own timeline offset and the player always receives their merged result.
/// </summary>
public static class DanmakuSources
{
    public const string NativeId = "native";
    public const string DandanplayId = "dandanplay";
    public const string NativeName = "哔哩哔哩";
    public const string DandanplayName = "弹弹play";

    private const double MaxOffset = 86400;
    private static readonly object Gate = new();
    private static readonly Dictionary<long, List<DanmakuSource>> Parts = new();

    /// <summary>Raised after a part's source list, timeline or merged comments changed.</summary>
    public static event Action<long>? Changed;

    public static void SetNative(long cid, List<Danmaku>? comments, bool notify = true)
    {
        if (cid <= 0) return;
        var list = comments is null ? new List<Danmaku>() : new List<Danmaku>(comments);
        Raise(cid, notify, parts =>
        {
            var existing = parts.FirstOrDefault(s => s.Id == NativeId);
            if (existing is null)
            {
                parts.Insert(0, new DanmakuSource
                {
                    Id = NativeId,
                    Kind = "native",
                    Name = NativeName,
                    Comments = list,
                });
            }
            else
            {
                existing.Comments = list;
            }
        });
    }

    /// <summary>Adds or refreshes the 弹弹play source. A different episode resets the offset.</summary>
    public static DanmakuSource? SetDandanplay(long cid, long episodeId, string animeTitle,
        string episodeTitle, List<Danmaku>? comments)
    {
        if (cid <= 0) return null;
        var anime = (animeTitle ?? "").Trim();
        var episode = (episodeTitle ?? "").Trim();
        var name = anime.Length == 0 ? DandanplayName
            : episode.Length == 0 ? anime
            : anime + " · " + episode;
        var list = comments is null ? new List<Danmaku>() : new List<Danmaku>(comments);
        DanmakuSource? result = null;
        Raise(cid, parts =>
        {
            var existing = parts.FirstOrDefault(s => s.Id == DandanplayId);
            if (existing is null)
            {
                result = new DanmakuSource
                {
                    Id = DandanplayId,
                    Kind = "dandanplay",
                    Name = name,
                    EpisodeId = episodeId,
                    Comments = list,
                };
                parts.Add(result);
            }
            else
            {
                if (existing.EpisodeId != episodeId) existing.OffsetSeconds = 0;
                existing.Comments = list;
                result = new DanmakuSource
                {
                    Id = existing.Id,
                    Kind = existing.Kind,
                    Name = name,
                    EpisodeId = episodeId,
                    OffsetSeconds = existing.OffsetSeconds,
                    Comments = existing.Comments,
                };
            }
        });
        return result;
    }

    /// <summary>Adds or refreshes a manually entered danmaku URL; re-adding keeps its offset.</summary>
    public static DanmakuSource? SetUrl(long cid, string url, List<Danmaku>? comments, string kind = "url")
    {
        if (cid <= 0) return null;
        var raw = (url ?? "").Trim();
        if (raw.Length == 0) return null;
        var sourceKind = kind == "bahamut" ? "bahamut" : "url";
        var id = "url:" + raw;
        var list = comments is null ? new List<Danmaku>() : new List<Danmaku>(comments);
        DanmakuSource? result = null;
        Raise(cid, parts =>
        {
            var existing = parts.FirstOrDefault(s => s.Id == id);
            if (existing is null)
            {
                result = new DanmakuSource
                {
                    Id = id,
                    Kind = sourceKind,
                    Name = raw,
                    Url = raw,
                    Comments = list,
                };
                parts.Add(result);
            }
            else
            {
                existing.Comments = list;
                result = new DanmakuSource
                {
                    Id = existing.Id,
                    Kind = existing.Kind,
                    Name = existing.Name,
                    Url = existing.Url,
                    OffsetSeconds = existing.OffsetSeconds,
                    Comments = existing.Comments,
                };
            }
        });
        return result;
    }

    public static void Remove(long cid, string sourceId)
    {
        if (cid <= 0 || string.IsNullOrEmpty(sourceId) || sourceId == NativeId) return;
        Raise(cid, parts =>
        {
            parts.RemoveAll(s => s.Id == sourceId);
        });
    }

    public static void SetOffset(long cid, string sourceId, double seconds)
    {
        if (cid <= 0 || string.IsNullOrEmpty(sourceId)) return;
        if (!double.IsFinite(seconds)) return;
        var value = Math.Round(Math.Clamp(seconds, -MaxOffset, MaxOffset), 2);
        lock (Gate)
        {
            if (!Parts.TryGetValue(cid, out var parts)) return;
            var source = parts.FirstOrDefault(s => s.Id == sourceId);
            if (source is null || Math.Abs(source.OffsetSeconds - value) < 0.0001) return;
            source.OffsetSeconds = value;
        }
        Changed?.Invoke(cid);
    }

    public static bool HasSource(long cid, string sourceId)
    {
        if (cid <= 0) return false;
        lock (Gate)
        {
            return Parts.TryGetValue(cid, out var parts) && parts.Any(s => s.Id == sourceId);
        }
    }

    public static bool HasSources(long cid)
    {
        if (cid <= 0) return false;
        lock (Gate)
        {
            return Parts.TryGetValue(cid, out var parts) && parts.Count > 0;
        }
    }

    public static List<DanmakuSource> Snapshot(long cid)
    {
        if (cid <= 0) return new List<DanmakuSource>();
        lock (Gate)
        {
            if (!Parts.TryGetValue(cid, out var parts)) return new List<DanmakuSource>();
            return parts.Select(s => new DanmakuSource
            {
                Id = s.Id,
                Kind = s.Kind,
                Name = s.Name,
                Url = s.Url,
                EpisodeId = s.EpisodeId,
                OffsetSeconds = s.OffsetSeconds,
                Comments = s.Comments,
            }).ToList();
        }
    }

    /// <summary>
    /// The merged list the player should show: native first, then each added source in
    /// insertion order, every list shifted by its own timeline offset and de-duplicated.
    /// </summary>
    public static List<Danmaku> Merged(long cid)
    {
        var snapshot = Snapshot(cid);
        if (snapshot.Count == 0) return new List<Danmaku>();
        var ordered = snapshot.Where(s => s.Kind == "native")
            .Concat(snapshot.Where(s => s.Kind != "native"));
        var merged = new List<Danmaku>();
        foreach (var source in ordered)
        {
            var shifted = Shift(source.Comments, source.OffsetSeconds);
            if (merged.Count == 0)
            {
                merged = shifted;
                continue;
            }
            merged = Dandanplay.Merge(merged, shifted);
        }
        merged.Sort((a, b) => a.Time.CompareTo(b.Time));
        return merged;
    }

    private static List<Danmaku> Shift(List<Danmaku>? comments, double offset)
    {
        if (comments is not { Count: > 0 }) return new List<Danmaku>();
        if (Math.Abs(offset) < 0.0001) return new List<Danmaku>(comments);
        var result = new List<Danmaku>(comments.Count);
        foreach (var d in comments)
        {
            var time = d.Time + offset;
            if (!(time >= 0)) continue;
            result.Add(new Danmaku
            {
                Time = Math.Round(time, 3),
                Mode = d.Mode,
                Size = d.Size,
                Color = d.Color,
                Text = d.Text,
                Uid = d.Uid,
            });
        }
        return result;
    }

    private static void Raise(long cid, Action<List<DanmakuSource>> mutate) => Raise(cid, true, mutate);

    private static void Raise(long cid, bool notify, Action<List<DanmakuSource>> mutate)
    {
        lock (Gate)
        {
            if (!Parts.TryGetValue(cid, out var parts)) Parts[cid] = parts = new List<DanmakuSource>();
            mutate(parts);
            if (parts.Count == 0) Parts.Remove(cid);
        }
        if (notify) Changed?.Invoke(cid);
    }
}
