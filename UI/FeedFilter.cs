using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BiliAwA.Core;

namespace BiliAwA.UI;

/// <summary>Port of src/lib/feedhide.ts — per-device hidden videos and blocked uploaders.</summary>
public static class FeedFilter
{
    internal sealed class Store
    {
        public List<string> Hidden { get; set; } = new();
        public List<string> BlockedUps { get; set; } = new();
    }

    private static readonly object Gate = new();
    private static Store? _store;

    public static event Action? Changed;

    private static string FilePath => Path.Combine(AppServices.DataDir, "feed-hidden.json");

    private static Store LoadStore()
    {
        lock (Gate)
        {
            if (_store != null) return _store;
            try
            {
                _store = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), UiJsonContext.Default.Store) ?? new Store()
                    : new Store();
            }
            catch { _store = new Store(); }
            return _store;
        }
    }

    private static void Save(Store store)
    {
        try
        {
            Directory.CreateDirectory(AppServices.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(store, UiJsonContext.Default.Store));
        }
        catch { /* storage disabled */ }
    }

    private static string KeyOf(VideoCard v) =>
        !string.IsNullOrEmpty(v.Bvid) ? v.Bvid : v.Aid > 0 ? "av" + v.Aid : "";

    public static bool IsHidden(VideoCard v)
    {
        var s = LoadStore();
        lock (Gate) return s.Hidden.Contains(KeyOf(v));
    }

    public static List<VideoCard> Visible(IEnumerable<VideoCard> items, SettingsModel settings)
    {
        var s = LoadStore();
        var blocked = new HashSet<string>(s.BlockedUps);
        HashSet<string> hidden;
        lock (Gate) hidden = new HashSet<string>(s.Hidden);
        var rec = settings.Recommend;
        if (rec.BlockedUps is { Count: > 0 })
        {
            foreach (var up in rec.BlockedUps) blocked.Add(up);
        }

        var list = new List<VideoCard>();
        foreach (var v in items)
        {
            if (hidden.Contains(KeyOf(v))) continue;
            if (blocked.Contains(v.Owner?.Name ?? "")) continue;
            if (rec.FilterAds && string.IsNullOrEmpty(v.Bvid) && v.Kind == "ad") continue;
            if (!rec.ShowLive && v.Kind == "live") continue;
            if (!rec.ShowBangumi && (v.Kind == "bangumi" || v.Kind == "cinema")) continue;
            list.Add(v);
        }
        return list;
    }

    public static void Hide(VideoCard v)
    {
        var k = KeyOf(v);
        if (k.Length == 0) return;
        var s = LoadStore();
        lock (Gate)
        {
            if (!s.Hidden.Contains(k)) s.Hidden.Add(k);
        }
        Save(s);
        Changed?.Invoke();
    }

    public static void BlockUp(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var s = LoadStore();
        lock (Gate)
        {
            if (!s.BlockedUps.Contains(name)) s.BlockedUps.Add(name);
        }
        Save(s);
        var ups = new List<string>(AppState.Settings.Value.Recommend.BlockedUps ?? new List<string>());
        if (!ups.Contains(name)) ups.Add(name);
        _ = AppState.UpdateSettingsJsonAsync(
            $"{{\"recommend\":{{\"blockedUps\":{JsonSerializer.Serialize(ups, UiJsonContext.Default.ListString)}}}}}");
        Changed?.Invoke();
    }
}
