using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BiliAwA.Core;

public sealed class DanmakuSettings
{
    public bool Enabled { get; set; } = true;
    public double Opacity { get; set; } = 0.92;
    public int FontSize { get; set; } = 25;
    public int Speed { get; set; } = 6;
    public int Density { get; set; } = 70;
    public int Area { get; set; } = 40;
    public bool ShowScroll { get; set; } = true;
    public bool ShowTop { get; set; } = true;
    public bool ShowBottom { get; set; } = true;
    public bool Bold { get; set; } = true;
    public int Stroke { get; set; } = 2;
    public bool MergeSame { get; set; } = true;
    public List<string> BlockKeywords { get; set; } = new();
    public List<string> BlockRegex { get; set; } = new();
    public List<string> BlockUsers { get; set; } = new();
    public int MinLevel { get; set; }
}

public sealed class RecommendSettings
{
    public bool FilterAds { get; set; } = true;
    public bool ShowLive { get; set; } = true;
    public bool ShowBangumi { get; set; } = true;
    public bool HideHero { get; set; }
    public bool HoverPreview { get; set; } = true;
    public bool RememberScroll { get; set; } = true;
    public List<string> BlockedKeywords { get; set; } = new();
    public List<string> BlockedUps { get; set; } = new();
}

public sealed class PlayerSettings
{
    public long Quality { get; set; } = 80;
    public bool AutoPlay { get; set; } = true;
    public int Volume { get; set; } = 70;
    public double Speed { get; set; } = 1;
    public bool SkipOpEd { get; set; }
    public bool RememberTime { get; set; } = true;
    public bool RoundedCorners { get; set; } = true;
    public bool Mirror { get; set; }
    public bool LoopSingle { get; set; }
    public bool LoopList { get; set; }
    /// <summary>End-of-video action: "pause" (播完暂停, default) or "auto" (自动切集).</summary>
    public string PlayMode { get; set; } = "pause";
    /// <summary>Forced display ratio: "auto", "4:3" or "16:9".</summary>
    public string AspectRatio { get; set; } = "auto";
    /// <summary>Preferred video codec: "default", "av1", "hevc" or "avc".</summary>
    public string PlayStrategy { get; set; } = "default";
    /// <summary>Audio level balancing: "standard", "high" or "off".</summary>
    public string VolumeBalance { get; set; } = "standard";
}

public sealed class AssistSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoSkipOP { get; set; }
    public bool AutoSkipED { get; set; } = true;
    public bool ShowButton { get; set; } = true;
    public int MinVotes { get; set; } = 3;
    public bool UseChapters { get; set; } = true;
}

public sealed class CdnSettings
{
    public string Mode { get; set; } = "auto";
    public string Node { get; set; } = "auto";
    public bool BlockPCDN { get; set; } = true;
    public bool TestOnPlay { get; set; }
    public bool Fallback { get; set; } = true;
}

public sealed class MessagesSettings
{
    public bool Popup { get; set; }
}

/// <summary>Persisted configuration. JSON keys match BiliGo's settings.json exactly.</summary>
public sealed class SettingsModel
{
    public string Theme { get; set; } = "dark";
    /// <summary>界面字体，保存 UiFonts 中的稳定键；未知值回退到默认字体。</summary>
    public string UiFont { get; set; } = UiFonts.DefaultKey;
    public string Accent { get; set; } = "#fb7299";
    public int Glass { get; set; } = 70;
    public bool Motion { get; set; } = true;
    public bool CompactSidebar { get; set; }
    public string WindowMode { get; set; } = "single";
    public string VideoLayout { get; set; } = "web";
    public RecommendSettings Recommend { get; set; } = new();
    public DanmakuSettings Danmaku { get; set; } = new();
    public DanmakuSettings LiveDanmaku { get; set; } = new() { FontSize = 18, Area = 100, Density = 90 };
    public PlayerSettings Player { get; set; } = new();
    public AssistSettings Assist { get; set; } = new();
    public CdnSettings Cdn { get; set; } = new();
    public MessagesSettings Messages { get; set; } = new();
    public bool DanmakuPopup { get; set; } = true;

    internal static SettingsModel Default() => new();

    internal static SettingsModel Normalize(SettingsModel s)
    {
        var d = Default();
        if (s.Theme.Length == 0) s.Theme = d.Theme;
        s.UiFont = UiFonts.NormalizeKey(s.UiFont);
        if (s.Accent.Length == 0) s.Accent = d.Accent;
        if (s.WindowMode is not ("single" or "multi")) s.WindowMode = d.WindowMode;
        if (s.VideoLayout is not ("web" or "client")) s.VideoLayout = d.VideoLayout;
        if (s.Glass <= 0) s.Glass = d.Glass;
        s.Recommend ??= new RecommendSettings();
        s.Recommend.BlockedKeywords ??= new List<string>();
        s.Recommend.BlockedUps ??= new List<string>();
        s.Danmaku ??= new DanmakuSettings();
        s.LiveDanmaku ??= new DanmakuSettings { FontSize = 18, Area = 100, Density = 90 };
        s.Player ??= new PlayerSettings();
        s.Assist ??= new AssistSettings();
        s.Cdn ??= new CdnSettings();
        s.Messages ??= new MessagesSettings();
        if (s.Danmaku.FontSize == 0) s.Danmaku = new DanmakuSettings();
        if (s.LiveDanmaku.FontSize == 0) s.LiveDanmaku = new DanmakuSettings { FontSize = 18, Area = 100, Density = 90 };
        if (s.Player.Volume == 0) s.Player.Volume = d.Player.Volume;
        if (s.Player.Quality == 0) s.Player.Quality = d.Player.Quality;
        if (s.Player.Speed == 0) s.Player.Speed = d.Player.Speed;
        s.Player.PlayMode = s.Player.PlayMode is "auto" or "pause" ? s.Player.PlayMode : d.Player.PlayMode;
        s.Player.AspectRatio = s.Player.AspectRatio is "4:3" or "16:9" ? s.Player.AspectRatio : d.Player.AspectRatio;
        s.Player.PlayStrategy = s.Player.PlayStrategy is "av1" or "hevc" or "avc" ? s.Player.PlayStrategy : d.Player.PlayStrategy;
        s.Player.VolumeBalance = s.Player.VolumeBalance is "high" or "off" ? s.Player.VolumeBalance : d.Player.VolumeBalance;
        if (s.Cdn.Mode.Length == 0) s.Cdn = new CdnSettings();
        s.Danmaku.BlockKeywords ??= new List<string>();
        s.Danmaku.BlockRegex ??= new List<string>();
        s.Danmaku.BlockUsers ??= new List<string>();
        s.LiveDanmaku.BlockKeywords ??= new List<string>();
        s.LiveDanmaku.BlockRegex ??= new List<string>();
        s.LiveDanmaku.BlockUsers ??= new List<string>();
        return s;
    }
}

/// <summary>JSON file backed settings store with Go-compatible defaults and deep-merge updates.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly object _lock = new();
    private SettingsModel _current;

    public SettingsStore(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(dir);
        Path = System.IO.Path.Combine(dir, "settings.json");
        _current = SettingsModel.Default();
        LoadFromDisk();
    }

    public string Dir { get; }
    public string Path { get; }

    public SettingsModel Current
    {
        get { lock (_lock) return Clone(_current); }
    }

    public SettingsModel Get() => Current;

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(Path)) return;
            var text = File.ReadAllText(Path);
            if (string.IsNullOrWhiteSpace(text)) return;
            var stored = JsonNode.Parse(text);
            if (stored is null) return;
            var defaults = JsonNode.Parse(JsonSerializer.Serialize(SettingsModel.Default(), Options));
            var merged = Merge(defaults, stored);
            var loaded = merged.Deserialize<SettingsModel>(Options);
            if (loaded is not null) _current = SettingsModel.Normalize(loaded);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[settings] load failed: {ex.Message}");
        }
    }

    public SettingsModel Update(string patchJson)
    {
        JsonObject patch;
        try
        {
            patch = JsonNode.Parse(string.IsNullOrWhiteSpace(patchJson) ? "{}" : patchJson) as JsonObject
                ?? new JsonObject();
        }
        catch (JsonException)
        {
            throw new BiliException(0, "设置数据格式无效");
        }

        lock (_lock)
        {
            var baseNode = JsonNode.Parse(JsonSerializer.Serialize(_current, Options));
            var merged = Merge(baseNode, patch);
            var next = merged?.Deserialize<SettingsModel>(Options) ?? SettingsModel.Default();
            _current = SettingsModel.Normalize(next);
            SaveLocked(_current);
            return Clone(_current);
        }
    }

    public SettingsModel Reset()
    {
        lock (_lock)
        {
            _current = SettingsModel.Default();
            SaveLocked(_current);
            return Clone(_current);
        }
    }

    private void SaveLocked(SettingsModel model)
    {
        var json = JsonSerializer.Serialize(model, Options);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, Path, true);
    }

    private static SettingsModel Clone(SettingsModel s)
        => JsonSerializer.Deserialize<SettingsModel>(JsonSerializer.Serialize(s, Options), Options) ?? new SettingsModel();

    /// <summary>Recursively merges patch onto base. Objects merge key-wise, everything else replaces.</summary>
    internal static JsonNode? Merge(JsonNode? baseNode, JsonNode? patch)
    {
        if (baseNode is JsonObject bo && patch is JsonObject po)
        {
            foreach (var kv in po)
            {
                if (bo.TryGetPropertyValue(kv.Key, out var existing))
                    bo[kv.Key] = Merge(existing, kv.Value);
                else
                    bo[kv.Key] = kv.Value?.DeepClone();
            }
            return bo;
        }
        return patch?.DeepClone();
    }
}
