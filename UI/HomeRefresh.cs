namespace BiliAwA.UI;

/// <summary>Cross-component signal used by the home refresh FAB (React's refreshKey prop).</summary>
public static class HomeRefresh
{
    public static event Action? Bumped;

    public static void Bump() => Bumped?.Invoke();
}
