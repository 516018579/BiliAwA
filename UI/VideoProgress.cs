using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BiliAwA.UI;

/// <summary>Per-video resume points, mirroring the localStorage keys of BiliGo.</summary>
public static class VideoProgress
{
    public readonly record struct Saved(double Time, long Cid, long At);

    private static readonly object Gate = new();
    private static Dictionary<string, Saved>? _cache;

    private static string FilePath => Path.Combine(AppServices.DataDir, "video-progress.json");

    private static Dictionary<string, Saved> Load()
    {
        lock (Gate)
        {
            if (_cache != null) return _cache;
            try
            {
                if (File.Exists(FilePath))
                {
                    _cache = JsonSerializer.Deserialize(File.ReadAllText(FilePath), UiJsonContext.Default.DictionaryStringSaved)
                             ?? new Dictionary<string, Saved>();
                }
                else
                {
                    _cache = new Dictionary<string, Saved>();
                }
            }
            catch
            {
                _cache = new Dictionary<string, Saved>();
            }
            return _cache;
        }
    }

    public static Saved? Get(string bvid)
    {
        var map = Load();
        lock (Gate)
        {
            if (map.TryGetValue(bvid, out var saved) && saved.Time > 0) return saved;
        }
        return null;
    }

    public static void Set(string bvid, Saved saved)
    {
        var map = Load();
        string json;
        lock (Gate)
        {
            map[bvid] = saved;
            // keep the file bounded, like an LRU of the last 400 videos
            if (map.Count > 400)
            {
                var oldest = new List<KeyValuePair<string, Saved>>(map);
                oldest.Sort((a, b) => a.Value.At.CompareTo(b.Value.At));
                for (var i = 0; i < oldest.Count - 400; i++) map.Remove(oldest[i].Key);
            }
            json = JsonSerializer.Serialize(map, UiJsonContext.Default.DictionaryStringSaved);
        }
        try
        {
            Directory.CreateDirectory(AppServices.DataDir);
            File.WriteAllText(FilePath, json);
        }
        catch { /* resume points are best-effort */ }
    }
}
