namespace BiliAwA.UI;

/// <summary>Signals the cached dynamic timeline to reload using the same idle rule as home.</summary>
public static class DynamicRefresh
{
    // The dynamic page stays mounted in the shell's cache between routes; re-entering it from
    // the menu after this idle window reloads the timeline instead of showing old posts.
    private static readonly RefreshGate Gate = new(TimeSpan.FromMinutes(2));

    public static event Action? Bumped
    {
        add => Gate.Bumped += value;
        remove => Gate.Bumped -= value;
    }

    public static void Bump() => Gate.Bump();

    public static void RefreshIfStale() => Gate.RefreshIfStale();
}
