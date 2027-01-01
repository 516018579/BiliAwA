using System.Globalization;
using System.Text;

using System.Text.Json;
using System.Text.Json.Nodes;
using BiliAwA.Core;
using CoreApp = BiliAwA.Core.AppServices;

namespace BiliAwA.UI;

public sealed class ToastItem
{
    public long Id { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>Global app state: settings/auth/toasts/login dialog, mirroring src/state/app.tsx.</summary>
public static class AppState
{
    private static long _toastSeq;
    private static readonly object Gate = new();

    public static State<SettingsModel> Settings { get; private set; } = new(new SettingsModel());
    public static State<AuthStatus> Auth { get; } = new(new AuthStatus());
    public static State<bool> Ready { get; } = new(false);
    public static State<bool> LoginOpen { get; } = new(false);
    /// <summary>In-window private-message popup opened from the sidebar.</summary>
    public static State<bool> MessagesOpen { get; } = new(false);
    public static State<List<ToastItem>> Toasts { get; } = new(new List<ToastItem>());
    public static State<bool> Unread { get; } = new(false);
    /// <summary>Dynamic feed filter shared with the title bar segment control.</summary>
    public static State<string> DynamicFilter { get; } = new("all");
    /// <summary>Selected popular-page subsection, kept when the idle page is unloaded.</summary>
    public static State<string> PopularTab { get; } = new("hot");
    /// <summary>Selected "mine" page tab, shared with the title bar segment control.</summary>
    public static State<string> MineTab { get; } = new("history");
    /// <summary>Mine page lists, shared so the title bar counts stay in sync with the page.</summary>
    public static State<List<VideoCard>?> MineHistory { get; } = new((List<VideoCard>?)null);
    public static State<List<VideoCard>?> MineLater { get; } = new((List<VideoCard>?)null);
    public static State<List<FavFolder>?> MineFolders { get; } = new((List<FavFolder>?)null);
    /// <summary>Selected message-center category, shared with the title bar tabs.</summary>
    public static State<string> MessageCategory { get; } = new("chat");
    /// <summary>Message lists/unread shared so the title bar badges stay in sync.</summary>
    public static State<MessageUnreadSummary> MessageUnread { get; } = new(new MessageUnreadSummary());
    public static State<List<MessageSession>?> MessageSessions { get; } = new((List<MessageSession>?)null);

    public static event Action? AuthChanged;
    public static event Action? SettingsChanged;
    /// <summary>Raised by the title bar category tabs so the message page can load that tab.</summary>
    public static event Action<string>? MessageCategoryRequested;
    public static void RequestMessageCategory(string key) => MessageCategoryRequested?.Invoke(key);
    /// <summary>Raised on the UI thread after the shell scrolls (legacy video page layout).</summary>
    public static event Action<double, double>? MainScrolled;
    public static void NotifyMainScrolled(double offset, double maxOffset) => MainScrolled?.Invoke(offset, maxOffset);
    /// <summary>Asks the title bar to retract an expanded search box after a click elsewhere.</summary>
    public static event Action? SearchDismissRequested;
    public static void RequestSearchDismiss() => SearchDismissRequested?.Invoke();
    /// <summary>
    /// A pointer landed outside the floating page panels (favorite chooser etc.).
    /// Raised both for AwAUI clicks (the shell) and clicks inside the native player page.
    /// </summary>
    public static event Action? FloatingPanelsDismissRequested;
    public static void RequestFloatingPanelsDismiss() => FloatingPanelsDismissRequested?.Invoke();
    public static Route Route => WindowContext.Main.Route.Current.Value;

    /// <summary>Conversations that were opened in this process; used to damp the unread badge.</summary>
    public static Dictionary<long, long> SeenConversations { get; } = new();

    public static event Action? MessagesRead;

    /// <summary>
    /// Runs a state commit on the UI dispatcher. AwAUI's State&lt;T&gt; setter posts asynchronously
    /// when called from a pool thread, so an event raised right after the assignment would still
    /// show the previous value to subscribers. Commits therefore happen on the UI thread where
    /// the setter is synchronous and listeners observe the new snapshot.
    /// </summary>
    private static AwAUI.Threading.IDispatcher? _ui;

    private static void Commit(Action action)
    {
        var d = AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher ?? _ui;
        if (d is null || d.CheckAccess()) action();
        else d.Post((Action)(() => action()));
    }

    public static void RaiseMessagesRead()
    {
        var handlers = MessagesRead;
        if (handlers is null) return;
        Commit(() => handlers.Invoke());
    }

    public static void LoadSettings()
    {
        _ui ??= AwAUI.UI.Reactive.CurrentThreadDispatcher ?? AwAUI.UI.Reactive.DefaultDispatcher;
        var next = CoreApp.Settings.Current;
        NetworkProxy.Configure(next.Network);
        Commit(() => { Settings.Value = next; SettingsChanged?.Invoke(); });
    }

    public static Task UpdateSettingsAsync(JsonNode patch) => UpdateSettingsJsonAsync(patch.ToJsonString());

    public static Task UpdateThemeAsync(string theme)
        => UpdateSettingsJsonAsync("{\"theme\":" + JsonText.Quote(theme) + "}");

    public static Task UpdateRecommendListAsync(string field, List<string> items)
        => UpdateSettingsJsonAsync("{\"recommend\":{\"" + field + "\":" +
            JsonSerializer.Serialize(items, UiJsonContext.Default.ListString) + "}}");

    public static async Task UpdateSettingsJsonAsync(string patchJson)
    {
        try
        {
            var next = await Task.Run(() => CoreApp.Bili.UpdateSettings(patchJson));
            Commit(() =>
            {
                ApplySettings(next);
            });
        }
        catch (Exception ex)
        {
            Toast("保存设置失败：" + ex.Message);
        }
    }

    public static async Task ResetSettingsAsync()
    {
        var next = await Task.Run(() => CoreApp.Bili.ResetSettings());
        Commit(() =>
        {
            ApplySettings(next);
        });
        Toast("已恢复默认设置");
    }

    /// <summary>
    /// Commits a settings snapshot on the UI thread. Only a real light/dark change triggers
    /// the circular theme reveal: the previously presented frame is frozen before the new
    /// palette becomes visible, then the overlay grows the new frame out of the control that
    /// asked for the switch. Other setting edits (accent, glass, toggles) still commit
    /// instantly, as before.
    /// </summary>
    private static void ApplySettings(SettingsModel next)
    {
        NetworkProxy.Configure(next.Network);
        var appearanceChanged = IsDarkTheme(next.Theme) != IsDark;
        // The interface-motion switch also disables the reveal: keep the theme change instant.
        var frozen = appearanceChanged && next.Motion ? ThemeRevealLayer.BeforeThemeChange() : null;
        if (appearanceChanged && frozen is null) ThemeRevealLayer.AfterThemeChange(null);
        try
        {
            Settings.Value = next;
            SettingsChanged?.Invoke();
        }
        catch
        {
            frozen?.Dispose();
            throw;
        }
        if (appearanceChanged) ThemeRevealLayer.AfterThemeChange(frozen);
    }

    public static void Toast(string text)
    {
        ToastItem item;
        lock (Gate) item = new ToastItem { Id = ++_toastSeq, Text = text };
        Toasts.Value = new List<ToastItem>(Toasts.Value.Append(item).TakeLast(3));
        _ = HideToastAsync(item.Id);
    }

    private static async Task HideToastAsync(long id)
    {
        await Task.Delay(2800);
        Toasts.Value = Toasts.Value.Where(t => t.Id != id).ToList();
    }

    public static async Task RefreshAuthAsync()
    {
        try
        {
            var status = await CoreApp.Bili.AuthStatus();
            Commit(() => { Auth.Value = status; AuthChanged?.Invoke(); });
        }
        catch
        {
            // offline: keep the previous state
        }
    }

    public static void SetLoggedIn(User user)
    {
        Commit(() => { Auth.Value = new AuthStatus { LoggedIn = true, User = user }; AuthChanged?.Invoke(); });
    }

    /// <summary>Updates the cached own following/follower counts after a relation write
    /// without raising AuthChanged, so open relation lists keep their loaded pages.</summary>
    public static void AdjustRelationCounts(int followingDelta, int followerDelta)
    {
        if (followingDelta == 0 && followerDelta == 0) return;
        Commit(() =>
        {
            var status = Auth.Value;
            var current = status.User;
            if (!status.LoggedIn || current is null) return;
            var next = new User
            {
                Mid = current.Mid, Name = current.Name, Face = current.Face, Level = current.Level,
                Vip = current.Vip, Coins = current.Coins, Dynamic = current.Dynamic,
                Follower = Math.Max(0, current.Follower + followerDelta),
                Following = Math.Max(0, current.Following + followingDelta),
                Sign = current.Sign,
            };
            Auth.Value = new AuthStatus { LoggedIn = true, User = next };
        });
    }

    public static async Task LogoutAsync()
    {
        await CoreApp.Bili.Logout();
        Commit(() => { Auth.Value = new AuthStatus(); AuthChanged?.Invoke(); });
        Toast("已退出登录");
    }

    // theme -----------------------------------------------------------------

    public static string AccentName
    {
        get
        {
            var hex = Settings.Value.Accent;
            return hex switch
            {
                "#e8ebf2" => "snow",
                "#7aa2ff" => "blue",
                "#4fd1a5" => "mint",
                "#ff9f45" => "orange",
                "#a78bfa" => "violet",
                "#ff5f7e" => "cherry",
                "#b6e64a" => "lime",
                "#00aeec" => "bili",
                _ => "pink",
            };
        }
    }

    public static string AccentHex
    {
        get
        {
            var hex = Settings.Value.Accent;
            return hex.Length == 7 && hex[0] == '#' ? hex : "#fb7299";
        }
    }

    private static bool IsDarkTheme(string? theme)
    {
        if (theme == "light") return false;
        if (theme == "auto")
        {
            try { return !AppStyle.IsSystemLight; } catch { return true; }
        }
        return true;
    }

    public static bool IsDark => IsDarkTheme(Settings.Value.Theme);

    public static string ShellClass => $"shell accent-{AccentName}" + (IsDark ? "" : " theme-light");

    private static readonly HashSet<string> NamedAccentHexes = new(StringComparer.OrdinalIgnoreCase)
    {
        "#e8ebf2", "#7aa2ff", "#4fd1a5", "#ff9f45", "#a78bfa", "#ff5f7e", "#b6e64a",
        "#00aeec",
    };

    /// <summary>
    /// A palette the stylesheet has no class for. The tint families (
    /// <c>--accent-a8</c>…<c>--accent-a75</c>) are derived here and applied inline on the shell
    /// because CSS custom properties cannot be computed from one another at runtime.
    /// </summary>
    public static string ShellVars
    {
        get
        {
            var hex = AccentHex;
            var dark = IsDark;
            if (NamedAccentHexes.Contains(hex) && !dark) return GlassVars;
            return GlassVars + AccentVars(hex, dark);
        }
    }

    private static string GlassVars
    {
        get
        {
            var glass = Math.Clamp(Settings.Value.Glass, 0, 100);
            // 字体栈来自内置字体、系统检测结果或已校验的本机字体族名，可安全写入内联自定义属性。
            var font = FontCatalog.StackFor(Settings.Value);
            return $" --glass-blur:{(int)(glass * 0.3)}px; --ui-font:{font};";
        }
    }

    private static string AccentVars(string hex, bool dark)
    {
        if (!TryParseHex(hex, out var r, out var g, out var b)) return "";
        var ink = 0.2126 * r + 0.7152 * g + 0.0722 * b > 186 ? "#14151b" : "#ffffff";
        static string Mix(byte v, int add) => ((int)Math.Clamp(v + add, 0, 255)).ToString();
        // Full-strength accent reads as neon on the dark glass; solid selection fills
        // get a slightly dimmed version while text/icon accents stay at full strength.
        static string Dim(byte v) => ((int)Math.Round(v * 0.78)).ToString("x2", CultureInfo.InvariantCulture);
        var fill = dark ? $"#{Dim(r)}{Dim(g)}{Dim(b)}" : hex;
        // The brighter w* highlight tones of the selected-tab gradients follow the
        // dimmed fill in dark theme so gradients do not end in a neon pink stop.
        byte wr = dark ? (byte)Math.Round(r * 0.78) : r;
        byte wg = dark ? (byte)Math.Round(g * 0.78) : g;
        byte wb = dark ? (byte)Math.Round(b * 0.78) : b;

        var sb = new StringBuilder($" --accent:{hex}; --accent-ink:{ink}; --accent-fill:{fill};");
        foreach (var alpha in new[] { 8, 10, 12, 14, 16, 18, 22, 26, 30, 34, 36, 38, 40, 42, 44, 45, 55, 60, 62, 66, 72, 75 })
        {
            sb.Append($" --accent-a{alpha}:rgba({r},{g},{b},0.{alpha:00});");
        }
        sb.Append($" --accent-w72:rgb({Mix(wr, 12)},{Mix(wg, 12)},{Mix(wb, 12)});");
        sb.Append($" --accent-w75:rgb({Mix(wr, 16)},{Mix(wg, 16)},{Mix(wb, 16)});");
        sb.Append($" --accent-w60:rgb({Mix(wr, 26)},{Mix(wg, 26)},{Mix(wb, 26)});");
        sb.Append($" --accent-w260:rgb({Mix(wr, 10)},{Mix(wg, 10)},{Mix(wb, 10)});");
        sb.Append($" --accent-w272:rgb({Mix(wr, 6)},{Mix(wg, 6)},{Mix(wb, 6)});");
        return sb.ToString();
    }

    private static bool TryParseHex(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (hex is not { Length: 7 } || hex[0] != '#') return false;
        return byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static string AccentClass => "accent-" + AccentName + (IsDark ? "" : " theme-light");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public static string Patch(JsonNode patch) => patch.ToJsonString(JsonOpts);
}
