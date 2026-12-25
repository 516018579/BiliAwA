using System.Threading;

namespace BiliAwA.UI;

/// <summary>Cross-component signal used by the home refresh FAB (React's refreshKey prop).</summary>
public static class HomeRefresh
{
    // The home page stays mounted in the shell's cache between routes; re-entering it from
    // the menu after this idle window reloads the current column instead of showing old cards.
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);
    private static long s_lastRefreshTick = Environment.TickCount64;

    public static event Action? Bumped;

    public static void Bump()
    {
        Interlocked.Exchange(ref s_lastRefreshTick, Environment.TickCount64);
        Bumped?.Invoke();
    }

    public static void RefreshIfStale()
    {
        var elapsed = Environment.TickCount64 - Interlocked.Read(ref s_lastRefreshTick);
        if (elapsed < (long)StaleAfter.TotalMilliseconds) return;
        Bump();
    }
}
