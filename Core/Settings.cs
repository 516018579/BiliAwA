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
    /// <summary>自动把繁体弹幕转换为简体显示（OpenCC 简繁转换）。</summary>
    public bool AutoSimplify { get; set; }
    /// <summary>开启后播放视频时自动从弹弹play 搜索并载入第三方弹幕（与原生弹幕去重合并）。</summary>
    public bool ThirdParty { get; set; }
    public List<string> BlockKeywords { get; set; } = new();
    public List<string> BlockRegex { get; set; } = new();
    public List<string> BlockUsers { get; set; } = new();
    public int MinLevel { get; set; }
}

public sealed class RecommendSettings
{
    public string Source { get; set; } = "web";
    public bool FilterAds { get; set; } = true;
    public bool ShowLive { get; set; } = true;
    public bool ShowBangumi { get; set; } = true;
    public bool HideHero { get; set; }
    public bool HoverPreview { get; set; } = true;
    public bool RememberScroll { get; set; } = true;
    public List<string> BlockedKeywords { get; set; } = new();
    public List<string> BlockedUps { get; set; } = new();
}

/// <summary>设置 → 动态：关注动态时间线的屏蔽规则。</summary>
public sealed class DynamicSettings
{
    /// <summary>隐藏 UP 主投稿的直播回放动态。</summary>
    public bool BlockLiveReplay { get; set; }
    /// <summary>隐藏未开通充电时只能看到“充电专属”标记的充电动态。</summary>
    public bool BlockCharging { get; set; }
    public List<string> BlockedUps { get; set; } = new();
    public List<string> BlockedKeywords { get; set; } = new();
    /// <summary>正在浏览动态页面时，检测到关注的 UP 有新动态就自动刷新页面。</summary>
    public bool AutoRefresh { get; set; }
}

public sealed class PlayerSettings
{
    public long Quality { get; set; } = 80;
    public bool AutoPlay { get; set; } = true;
    public int Volume { get; set; } = 70;
    public double Speed { get; set; } = 1;
    /// <summary>音量记忆：off（每次用默认音量）/ all（统一记忆）/ window（窗口内记忆，关闭窗口后重置）。</summary>
    public string VolumeMemory { get; set; } = "off";
    /// <summary>倍速记忆：off（每次用默认倍速）/ all（统一记忆）/ window（窗口内记忆，关闭窗口后重置）。</summary>
    public string SpeedMemory { get; set; } = "off";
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
    /// <summary>WebGPU super resolution: "off", "performance" (lighter sharpen) or "quality".</summary>
    public string SuperResolution { get; set; } = "off";
    /// <summary>Super resolution model: "auto" (by video type), "general" or "anime" (Anime4K).</summary>
    public string SuperResolutionModel { get; set; } = "auto";
    /// <summary>Super resolution scale factor: 2 or 3 (capped by the displayed size).</summary>
    public int SuperResolutionScale { get; set; } = 2;
    /// <summary>Frame interpolation mode: "off" or "flow" (block motion compensation).</summary>
    public string FrameInterpolation { get; set; } = "off";
    /// <summary>Upper limit of the interpolated output frame rate: 60, 120 or 144.</summary>
    public int FrameInterpolationFps { get; set; } = 120;
    /// <summary>WebGPU HDR look: expands the tonal range and colour of SDR video frames.</summary>
    public bool Hdr { get; set; }
}

/// <summary>字幕显示偏好：语言、双语与外观。</summary>
public sealed class SubtitleSettings
{
    /// <summary>初始为关闭；用户点 CC 图标后才开启，并记住该选择。</summary>
    public bool Enabled { get; set; }
    /// <summary>首选字幕语言代码（如 zh-Hans / en-US）；空字符串表示自动选择。</summary>
    public string Lan { get; set; } = "";
    /// <summary>是否显示第二字幕（双语字幕）。</summary>
    public bool Bilingual { get; set; }
    /// <summary>第二字幕的语言代码。</summary>
    public string SecondLan { get; set; } = "";
    /// <summary>字幕大小百分比：60 最小 / 80 较小 / 100 适中 / 130 较大 / 160 最大。</summary>
    public int FontScale { get; set; } = 100;
    /// <summary>背景不透明度百分比（官方默认 87）。</summary>
    public int Opacity { get; set; } = 87;
    /// <summary>字幕颜色：24 位 RGB 的十进制值（官方默认 16777215 = #FFFFFF）。</summary>
    public string Color { get; set; } = "16777215";
    /// <summary>描边方式：0 无描边 / 1 重墨 / 2 描边 / 3 45°投影。</summary>
    public int Shadow { get; set; }
    /// <summary>默认位置：bottom-left / bottom-center / bottom-right / top-left / top-center / top-right。</summary>
    public string Position { get; set; } = "bottom-center";
    /// <summary>等比缩放：字号随画面高度缩放。</summary>
    public bool Scale { get; set; } = true;
    /// <summary>粗体字幕：关闭为常规字重，开启为粗体。</summary>
    public bool Bold { get; set; }
    /// <summary>淡入淡出。</summary>
    public bool Fade { get; set; }
}

public sealed class AssistSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowButton { get; set; } = true;
    /// <summary>Use community annotations from BilibiliSponsorBlock for the current video.</summary>
    public bool SponsorBlock { get; set; } = true;
    /// <summary>BilibiliSponsorBlock category ids the user elected to skip. Empty by
    /// default: annotations and the manual skip pill still show, but nothing jumps on its own.</summary>
    public List<string> SponsorCategories { get; set; } = new();
    /// <summary>Every skip category the player understands.</summary>
    public static readonly string[] AllSponsorCategories =
    {
        "sponsor", "selfpromo", "interaction", "intro", "outro",
        "preview", "music_offtopic", "filler", "padding",
    };
    /// <summary>Empty uses the built-in BilibiliSponsorBlock nodes; otherwise a custom server origin.</summary>
    public string SponsorServer { get; set; } = "";
    /// <summary>Colour the community-marked segments on the seek bar.</summary>
    public bool SponsorMarkers { get; set; } = true;
    /// <summary>Match "空降 mm:ss" danmaku near their timestamp and offer a jump.</summary>
    public bool DanmakuSkip { get; set; } = true;
    /// <summary>Jump immediately on a matched danmaku time; off only shows the skip pill.</summary>
    public bool DanmakuAuto { get; set; }
}

public sealed class CdnSettings
{
    public string Mode { get; set; } = "auto";
    public string Node { get; set; } = "auto";
    public bool BlockPCDN { get; set; } = true;
    public bool TestOnPlay { get; set; }
    public bool Fallback { get; set; } = true;
    /// <summary>Maximum nodes probed at the same time during CDN speed tests.</summary>
    public int TestConcurrency { get; set; } = 3;
    /// <summary>How many of the previous fastest nodes to retest; 0 means every node.</summary>
    public int TestCount { get; set; } = 5;
    /// <summary>Fixed per-node CDN speed test duration in seconds.</summary>
    public int TestSeconds { get; set; } = 3;
}

public sealed class MessagesSettings
{
    public bool Popup { get; set; }
}

/// <summary>Automatic housekeeping for the embedded player's WebView network cache.</summary>
public sealed class WebViewCacheSettings
{
    /// <summary>Clear the cache automatically once it grows past <see cref="MaxSizeMB"/>.</summary>
    public bool AutoClear { get; set; } = true;
    /// <summary>Cache size limit in MB; one of 32, 64, 128 or 256.</summary>
    public int MaxSizeMB { get; set; } = 64;
}

/// <summary>Live-room behaviour: lottery helpers and quality memory.</summary>
public sealed class LiveSettings
{
    /// <summary>Hide the text danmaku required by a running 天选 when its condition asks for one.</summary>
    public bool BlockLotteryDanmaku { get; set; } = true;
    /// <summary>Join a 天选 automatically when it starts (no effect while logged out).</summary>
    public bool AutoJoinLottery { get; set; }
    /// <summary>When auto-joining, only join lotteries in rooms whose anchor the account follows.
    /// Other rooms still offer the manual participation popup.</summary>
    public bool AutoJoinFollowedOnly { get; set; }
    /// <summary>Reuse the last manually chosen live quality when entering the next live room.</summary>
    public bool RememberQuality { get; set; } = true;
    /// <summary>Last live qn the user explicitly selected.</summary>
    public long Quality { get; set; } = 10000;
    /// <summary>Id of the last 天选 joined successfully, so re-entering the room or
    /// restarting does not send the join request (and an error toast) again.</summary>
    public long LastJoinedLotteryId { get; set; }
    /// <summary>Where Super Chats are shown: "top" (the default, a strip of price
    /// capsules above the chat list that expands on click, like the official site)
    /// or "room" (over the video, the original behaviour). Both keep the inline
    /// card in the scrolling chat list.</summary>
    public string SuperChatDisplay { get; set; } = "top";
    /// <summary>直播音量记忆：off（每次用默认音量）/ all（统一记忆）/ room（按直播间记忆）。</summary>
    public string VolumeMemory { get; set; } = "off";
    /// <summary>统一记忆的直播音量（百分比）；-1 表示还没记录过，使用默认音量。</summary>
    public int Volume { get; set; } = -1;
    /// <summary>按直播间记忆的音量：直播间房间号 → 百分比。</summary>
    public Dictionary<string, int> RoomVolumes { get; set; } = new();
}

/// <summary>Outer window size (DIPs) of one detached player window.</summary>
public sealed class WindowSizeSettings
{
    public double Width { get; set; } = 1240;
    public double Height { get; set; } = 780;
}

/// <summary>Main window bounds remembered between launches (size in DIPs, position absolute).</summary>
public sealed class MainWindowSettings
{
    public double Width { get; set; } = 1320;
    public double Height { get; set; } = 905;
    public double? X { get; set; }
    public double? Y { get; set; }
}

/// <summary>Application network proxy. The scope decides which hosts are routed
/// through the explicit proxy; an empty URL leaves the OS proxy in use.</summary>
public sealed class NetworkSettings
{
    /// <summary>Proxy address, e.g. http://127.0.0.1:7890 or socks5://127.0.0.1:1080.</summary>
    public string ProxyUrl { get; set; } = "";
    /// <summary>off、bahamut (default, only gamer/bahamut hosts) or all.</summary>
    public string ProxyMode { get; set; } = NetworkProxy.ModeBahamut;
}

/// <summary>Persisted configuration. JSON keys match BiliGo's settings.json exactly.</summary>
public sealed class SettingsModel
{
    /// <summary>Schema version for one-time settings migrations (not shown in the UI).</summary>
    public int ConfigVersion { get; set; }
    public string Theme { get; set; } = "dark";
    /// <summary>界面字体键：system、内置字体键或 local:&lt;本机字体族名&gt;。</summary>
    public string UiFont { get; set; } = UiFonts.DefaultKey;
    /// <summary>用户从本机字体中添加的字体族名（保留添加顺序）。</summary>
    public List<string> UiFontsAdded { get; set; } = new();
    /// <summary>用户从内置字体卡片中删除的字体键（隐藏，不删除内置定义）。</summary>
    public List<string> UiFontsRemoved { get; set; } = new();
    public string Accent { get; set; } = "#fb7299";
    public int Glass { get; set; } = 70;
    public bool Motion { get; set; } = true;
    /// <summary>Wheel/trackpad scroll animation: "spring" (default), "chromium", "multiplatform" or "off".</summary>
    public string ScrollAnimation { get; set; } = "spring";
    /// <summary>Chromium-mode curve: "easeInOut" (default) or "impulse".</summary>
    public string ChromiumScrollCurve { get; set; } = "easeInOut";
    /// <summary>Wheel distance multiplier (0.25–4, default 1).</summary>
    public double ScrollDistanceMultiplier { get; set; } = 1;
    /// <summary>Animation duration multiplier for Chromium/multiplatform modes (0.25–3, default 1.3).</summary>
    public double ScrollDurationMultiplier { get; set; } = 1.3;
    /// <summary>Damping ratio for the spring mode (0.5–2, default 1.3).</summary>
    public double ScrollDampingRatio { get; set; } = 1.3;
    public bool CompactSidebar { get; set; }
    public string WindowMode { get; set; } = "single";
    public string VideoLayout { get; set; } = "web";
    /// <summary>播放页右侧面板宽度（CSS 像素）；0 表示使用当前布局的默认宽度。</summary>
    public double SidePanelWidth { get; set; }
    public RecommendSettings Recommend { get; set; } = new();
    public DynamicSettings Dynamic { get; set; } = new();
    public DanmakuSettings Danmaku { get; set; } = new();
    public DanmakuSettings LiveDanmaku { get; set; } = new() { FontSize = 18, Area = 100, Density = 90 };
    public PlayerSettings Player { get; set; } = new();
    public SubtitleSettings Subtitle { get; set; } = new();
    public AssistSettings Assist { get; set; } = new();
    public CdnSettings Cdn { get; set; } = new();
    public NetworkSettings Network { get; set; } = new();
    public MessagesSettings Messages { get; set; } = new();
    public WebViewCacheSettings WebViewCache { get; set; } = new();
    public LiveSettings Live { get; set; } = new();
    // Detached player windows remember their sizes separately per kind.
    public WindowSizeSettings DetachedVideo { get; set; } = new();
    public WindowSizeSettings DetachedLive { get; set; } = new();
    public MainWindowSettings MainWindow { get; set; } = new();
    public bool DanmakuPopup { get; set; } = true;

    internal static SettingsModel Default() => new();

    internal static SettingsModel Normalize(SettingsModel s)
    {
        var d = Default();
        if (s.Theme.Length == 0) s.Theme = d.Theme;
        s.UiFontsAdded = UiFonts.CleanFamilies(s.UiFontsAdded);
        s.UiFontsRemoved = UiFonts.CleanRemoved(s.UiFontsRemoved);
        s.UiFont = UiFonts.NormalizeKey(s.UiFont, s.UiFontsAdded, s.UiFontsRemoved);
        if (s.Accent.Length == 0) s.Accent = d.Accent;
        if (s.WindowMode is not ("single" or "multi")) s.WindowMode = d.WindowMode;
        if (s.VideoLayout is not ("web" or "client")) s.VideoLayout = d.VideoLayout;
        if (!double.IsFinite(s.SidePanelWidth) || s.SidePanelWidth < 240 || s.SidePanelWidth > 4096)
            s.SidePanelWidth = 0;
        if (s.Glass <= 0) s.Glass = d.Glass;
        if (s.ScrollAnimation is not ("spring" or "chromium" or "multiplatform" or "off"))
            s.ScrollAnimation = d.ScrollAnimation;
        if (s.ChromiumScrollCurve is not ("easeInOut" or "impulse"))
            s.ChromiumScrollCurve = d.ChromiumScrollCurve;
        s.ScrollDistanceMultiplier = double.IsFinite(s.ScrollDistanceMultiplier) && s.ScrollDistanceMultiplier > 0
            ? Math.Clamp(s.ScrollDistanceMultiplier, 0.25, 4)
            : d.ScrollDistanceMultiplier;
        s.ScrollDurationMultiplier = double.IsFinite(s.ScrollDurationMultiplier) && s.ScrollDurationMultiplier > 0
            ? Math.Clamp(s.ScrollDurationMultiplier, 0.25, 3)
            : d.ScrollDurationMultiplier;
        s.ScrollDampingRatio = double.IsFinite(s.ScrollDampingRatio) && s.ScrollDampingRatio > 0
            ? Math.Clamp(s.ScrollDampingRatio, 0.5, 2)
            : d.ScrollDampingRatio;
        s.Recommend ??= new RecommendSettings();
        if (s.Recommend.Source is not ("web" or "app" or "desktop")) s.Recommend.Source = "web";
        s.Recommend.BlockedKeywords ??= new List<string>();
        s.Recommend.BlockedUps ??= new List<string>();
        s.Dynamic ??= new DynamicSettings();
        s.Dynamic.BlockedKeywords ??= new List<string>();
        s.Dynamic.BlockedUps ??= new List<string>();
        s.Danmaku ??= new DanmakuSettings();
        s.LiveDanmaku ??= new DanmakuSettings { FontSize = 18, Area = 100, Density = 90 };
        s.Player ??= new PlayerSettings();
        s.Subtitle ??= new SubtitleSettings();
        s.Assist ??= new AssistSettings();
        s.Assist.SponsorCategories = (s.Assist.SponsorCategories ?? new List<string>())
            .Where(c => Array.IndexOf(AssistSettings.AllSponsorCategories, c) >= 0)
            .Distinct().ToList();
        if (s.ConfigVersion < 1)
        {
            // The first community-skip build pre-selected all nine categories and wrote that
            // list to disk, which made every annotated video jump by itself. Treat that exact
            // implicit default as opt-out on upgrade; picking categories still works.
            if (s.Assist.SponsorCategories.Count == AssistSettings.AllSponsorCategories.Length)
                s.Assist.SponsorCategories.Clear();
            s.ConfigVersion = 1;
        }
        // 众包跳过 now only picks which categories auto-skip. The seek-bar annotations
        // (and their preview labels) stay visible regardless of that selection.
        if (!s.Assist.SponsorBlock) s.Assist.SponsorCategories.Clear();
        s.Assist.SponsorBlock = true;
        s.Cdn ??= new CdnSettings();
        s.Network ??= new NetworkSettings();
        s.Network.ProxyUrl = (s.Network.ProxyUrl ?? "").Trim();
        if (s.Network.ProxyUrl.Length > 0 && NetworkProxy.TryNormalizeProxyUrl(s.Network.ProxyUrl, out var normalizedProxy, out _))
            s.Network.ProxyUrl = normalizedProxy;
        if (s.Network.ProxyMode is not (NetworkProxy.ModeOff or NetworkProxy.ModeBahamut or NetworkProxy.ModeAll))
            s.Network.ProxyMode = d.Network.ProxyMode;
        s.Messages ??= new MessagesSettings();
        s.WebViewCache ??= new WebViewCacheSettings();
        s.Live ??= new LiveSettings();
        if (s.Live.Quality <= 0) s.Live.Quality = d.Live.Quality;
        if (s.Live.LastJoinedLotteryId < 0) s.Live.LastJoinedLotteryId = 0;
        if (s.Live.SuperChatDisplay != "room") s.Live.SuperChatDisplay = "top";
        s.Live.VolumeMemory = s.Live.VolumeMemory is "all" or "room" ? s.Live.VolumeMemory : d.Live.VolumeMemory;
        s.Live.Volume = Math.Clamp(s.Live.Volume, -1, 100);
        s.Live.RoomVolumes = (s.Live.RoomVolumes ?? new Dictionary<string, int>())
            .Where(kv => kv.Key.Length > 0 && kv.Value >= 0 && kv.Value <= 100)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        s.DetachedVideo ??= new WindowSizeSettings();
        s.DetachedLive ??= new WindowSizeSettings();
        NormalizeWindowSize(s.DetachedVideo, d.DetachedVideo.Width, d.DetachedVideo.Height);
        NormalizeWindowSize(s.DetachedLive, d.DetachedLive.Width, d.DetachedLive.Height);
        s.MainWindow ??= new MainWindowSettings();
        if (!double.IsFinite(s.MainWindow.Width) || s.MainWindow.Width < 390 || s.MainWindow.Width > 8192)
            s.MainWindow.Width = d.MainWindow.Width;
        if (!double.IsFinite(s.MainWindow.Height) || s.MainWindow.Height < 844 || s.MainWindow.Height > 8192)
            s.MainWindow.Height = d.MainWindow.Height;
        if (s.MainWindow.X is not double mx || !double.IsFinite(mx) || Math.Abs(mx) > 100000)
            s.MainWindow.X = null;
        if (s.MainWindow.Y is not double my || !double.IsFinite(my) || Math.Abs(my) > 100000)
            s.MainWindow.Y = null;
        if (s.MainWindow.X is null) s.MainWindow.Y = null;
        s.WebViewCache.MaxSizeMB = s.WebViewCache.MaxSizeMB is 32 or 64 or 128 or 256
            ? s.WebViewCache.MaxSizeMB
            : d.WebViewCache.MaxSizeMB;
        if (s.Danmaku.FontSize == 0) s.Danmaku = new DanmakuSettings();
        if (s.LiveDanmaku.FontSize == 0) s.LiveDanmaku = new DanmakuSettings { FontSize = 18, Area = 100, Density = 90 };
        s.Player.Volume = Math.Clamp(s.Player.Volume, 0, 100);
        if (s.Player.Quality == 0) s.Player.Quality = d.Player.Quality;
        if (s.Player.Speed == 0) s.Player.Speed = d.Player.Speed;
        s.Player.VolumeMemory = s.Player.VolumeMemory is "all" or "window" ? s.Player.VolumeMemory : d.Player.VolumeMemory;
        s.Player.SpeedMemory = s.Player.SpeedMemory is "all" or "window" ? s.Player.SpeedMemory : d.Player.SpeedMemory;
        s.Player.PlayMode = s.Player.PlayMode is "auto" or "pause" ? s.Player.PlayMode : d.Player.PlayMode;
        s.Player.AspectRatio = s.Player.AspectRatio is "4:3" or "16:9" ? s.Player.AspectRatio : d.Player.AspectRatio;
        s.Player.PlayStrategy = s.Player.PlayStrategy is "av1" or "hevc" or "avc" ? s.Player.PlayStrategy : d.Player.PlayStrategy;
        s.Player.VolumeBalance = s.Player.VolumeBalance is "high" or "off" ? s.Player.VolumeBalance : d.Player.VolumeBalance;
        s.Player.SuperResolution = s.Player.SuperResolution is "performance" or "quality" ? s.Player.SuperResolution : d.Player.SuperResolution;
        s.Player.SuperResolutionModel = s.Player.SuperResolutionModel is "auto" or "general" or "anime" ? s.Player.SuperResolutionModel : d.Player.SuperResolutionModel;
        s.Player.SuperResolutionScale = s.Player.SuperResolutionScale is 2 or 3 ? s.Player.SuperResolutionScale : d.Player.SuperResolutionScale;
        s.Player.FrameInterpolation = s.Player.FrameInterpolation is "flow" ? s.Player.FrameInterpolation : d.Player.FrameInterpolation;
        s.Player.FrameInterpolationFps = s.Player.FrameInterpolationFps is 60 or 120 or 144 ? s.Player.FrameInterpolationFps : d.Player.FrameInterpolationFps;
        s.Subtitle.Lan = (s.Subtitle.Lan ?? "").Trim();
        s.Subtitle.SecondLan = (s.Subtitle.SecondLan ?? "").Trim();
        if (s.Subtitle.FontScale <= 0) s.Subtitle.FontScale = d.Subtitle.FontScale;
        if (s.Subtitle.Opacity <= 0) s.Subtitle.Opacity = d.Subtitle.Opacity;
        s.Subtitle.FontScale = Math.Clamp(s.Subtitle.FontScale, 60, 160);
        s.Subtitle.Opacity = Math.Clamp(s.Subtitle.Opacity, 10, 100);
        s.Subtitle.Color ??= d.Subtitle.Color;
        if (!uint.TryParse(s.Subtitle.Color, out var subtitleColor) || subtitleColor > 0xFFFFFF)
            s.Subtitle.Color = d.Subtitle.Color;
        else
            s.Subtitle.Color = subtitleColor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        s.Subtitle.Shadow = Math.Clamp(s.Subtitle.Shadow, 0, 3);
        s.Subtitle.Position = s.Subtitle.Position is "bottom-left" or "bottom-right" or "top-left" or "top-center" or "top-right"
            ? s.Subtitle.Position : d.Subtitle.Position;
        if (s.Cdn.Mode.Length == 0) s.Cdn = new CdnSettings();
        if (s.Cdn.TestConcurrency <= 0) s.Cdn.TestConcurrency = d.Cdn.TestConcurrency;
        s.Cdn.TestConcurrency = Math.Clamp(s.Cdn.TestConcurrency, 1, 10);
        if (s.Cdn.TestCount < 0) s.Cdn.TestCount = 0;
        s.Cdn.TestCount = Math.Clamp(s.Cdn.TestCount, 0, 30);
        if (s.Cdn.TestSeconds <= 0) s.Cdn.TestSeconds = d.Cdn.TestSeconds;
        s.Cdn.TestSeconds = Math.Clamp(s.Cdn.TestSeconds, 1, 10);
        s.Danmaku.BlockKeywords ??= new List<string>();
        s.Danmaku.BlockRegex ??= new List<string>();
        s.Danmaku.BlockUsers ??= new List<string>();
        s.LiveDanmaku.BlockKeywords ??= new List<string>();
        s.LiveDanmaku.BlockRegex ??= new List<string>();
        s.LiveDanmaku.BlockUsers ??= new List<string>();
        return s;
    }

    private static void NormalizeWindowSize(WindowSizeSettings size, double defaultWidth, double defaultHeight)
    {
        // Match the detached windows' MinWidth / MinHeight; bad or tiny values fall back.
        if (!double.IsFinite(size.Width) || size.Width < 900 || size.Width > 8192) size.Width = defaultWidth;
        if (!double.IsFinite(size.Height) || size.Height < 560 || size.Height > 8192) size.Height = defaultHeight;
    }
}

/// <summary>JSON file backed settings store with Go-compatible defaults and deep-merge updates.</summary>
public sealed class SettingsStore
{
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
            var defaults = JsonNode.Parse(JsonSerializer.Serialize(SettingsModel.Default(), SettingsJsonContext.Default.SettingsModel));
            var merged = Merge(defaults, stored);
            var loaded = merged is null
                ? null
                : JsonSerializer.Deserialize(merged.ToJsonString(), SettingsJsonContext.Default.SettingsModel);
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
            var baseNode = JsonNode.Parse(JsonSerializer.Serialize(_current, SettingsJsonContext.Default.SettingsModel));
            var merged = Merge(baseNode, patch);
            var next = (merged is null
                ? null
                : JsonSerializer.Deserialize(merged.ToJsonString(), SettingsJsonContext.Default.SettingsModel))
                ?? SettingsModel.Default();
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
        var json = JsonSerializer.Serialize(model, SettingsJsonContext.Default.SettingsModel);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, Path, true);
    }

    private static SettingsModel Clone(SettingsModel s)
        => JsonSerializer.Deserialize(
               JsonSerializer.Serialize(s, SettingsJsonContext.Default.SettingsModel),
               SettingsJsonContext.Default.SettingsModel) ?? new SettingsModel();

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
