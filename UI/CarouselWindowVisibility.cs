using AwAUI.Platform;

namespace BiliAwA.UI;

/// <summary>
/// Keeps an auto-advancing carousel in sync with its host window's visibility.
/// A minimized or hidden window is not visible to the user, so the carousel must stop
/// advancing until it is shown again. Focus changes alone do not count as invisible.
/// </summary>
internal sealed class CarouselWindowVisibility : IDisposable
{
    private readonly Window? _window;
    private readonly Action<bool> _changed;
    private bool _visible;

    public CarouselWindowVisibility(Window? window, Action<bool> changed)
    {
        _window = window;
        _changed = changed;
        _visible = IsVisible;
        if (window is null) return;
        window.StateChanged += OnWindowStateChanged;
        window.IsActiveChanged += OnWindowActiveChanged;
    }

    public bool IsVisible => IsWindowVisible(_window);

    public static bool IsWindowVisible(Window? window) =>
        window is null
        || (!window.IsClosed
            && window.IsVisible
            && window.WindowState != WindowState.Minimized);

    private void OnWindowStateChanged(Window window) => Sync();

    private void OnWindowActiveChanged(Window window, bool active) => Sync();

    private void Sync()
    {
        var visible = IsVisible;
        if (visible == _visible) return;
        _visible = visible;
        _changed(visible);
    }

    public void Dispose()
    {
        if (_window is null) return;
        _window.StateChanged -= OnWindowStateChanged;
        _window.IsActiveChanged -= OnWindowActiveChanged;
    }
}
