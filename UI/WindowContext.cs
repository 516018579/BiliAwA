namespace BiliAwA.UI;

/// <summary>
/// Per-window UI state: the route history this window shows and its player-fullscreen flag.
/// Every window provides one to its component tree through AwAUI's inherited context, so a
/// detached player window and the main window can show different pages at the same time.
/// </summary>
public sealed class WindowContext
{
    public static WindowContext Main { get; } = new("/home", popup: false);

    public WindowContext(string route, bool popup)
    {
        Route = new RouteScope(route, popup);
    }

    public RouteScope Route { get; }

    /// <summary>The player bridge channel owned by this window.</summary>
    public PlayerChannel Player { get; } = new();

    /// <summary>
    /// 窗口记忆的倍速（倍速记忆设置为「窗口记忆」时使用）：同一窗口中打开的视频沿用这个值。
    /// 它只活在 <see cref="WindowContext"/> 上，窗口关闭后随上下文一起丢弃，即回到默认倍速。
    /// </summary>
    public double? SpeedMemory { get; set; }

    /// <summary>
    /// 窗口记忆的音量（音量记忆设置为「窗口记忆」时使用）：同一窗口中打开的视频沿用这个值（0–1）。
    /// 它只活在 <see cref="WindowContext"/> 上，窗口关闭后随上下文一起丢弃，即回到默认音量。
    /// </summary>
    public double? VolumeMemory { get; set; }

    /// <summary>
    /// 播放页左右分割面板的当前宽度（像素）：同一窗口中切换视频时立即沿用；
    /// 持久化由设置中的 <see cref="BiliAwA.Core.SettingsModel.SidePanelWidth"/> 负责。
    /// </summary>
    public double? SidePanelWidth { get; set; }

    public State<bool> PlayerFullscreen { get; } = new(false);

    public event Action<bool>? PlayerFullscreenChanged;

    public void SetPlayerFullscreen(bool on)
    {
        if (PlayerFullscreen.Value == on) return;
        PlayerFullscreen.Value = on;
        PlayerFullscreenChanged?.Invoke(on);
    }

    /// <summary>
    /// The player's theater mode: the player fills the current page area (the shell chrome
    /// stays) without touching the native window state.
    /// </summary>
    public State<bool> PlayerTheater { get; } = new(false);

    public void SetPlayerTheater(bool on)
    {
        if (PlayerTheater.Value == on) return;
        PlayerTheater.Value = on;
    }
}

/// <summary>
/// Root node of every app window. Provides that window's <see cref="WindowContext"/> to the
/// <see cref="Shell"/> component tree below it (AwAUI's inherited context).
/// </summary>
public sealed class WindowRoot : Component
{
    public WindowContext Context { get; set; } = WindowContext.Main;

    protected override Node Build()
    {
        UiThread.Capture();
        return Provide(Context, new Shell());
    }
}
