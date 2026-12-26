namespace BiliAwA.UI;

/// <summary>Cross-component signal used by the home refresh FAB (React's refreshKey prop).</summary>
public static class HomeRefresh
{
    // Refreshes only happen on an explicit tap of the current-column refresh button.
    // Returning to the home page must not silently replace a column the user was reading.
    public static event Action? Bumped;

    public static void Bump() => Bumped?.Invoke();
}
