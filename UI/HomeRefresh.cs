namespace BiliAwA.UI;

/// <summary>Cross-component signal used by the home refresh FAB (React's refreshKey prop).</summary>
public static class HomeRefresh
{
    // The home page stays mounted in the shell's cache between routes; re-entering it from
    // the menu after this idle window reloads the current column instead of showing old cards.
    private static readonly RefreshGate Gate = new(TimeSpan.FromMinutes(2));

    public static event Action? Bumped
    {
        add => Gate.Bumped += value;
        remove => Gate.Bumped -= value;
    }

    public static void Bump() => Gate.Bump();

    public static void RefreshIfStale() => Gate.RefreshIfStale();
}
