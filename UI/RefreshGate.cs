namespace BiliAwA.UI;

/// <summary>Tracks one cached feed's last refresh and signals a reload once it has gone stale.</summary>
public sealed class RefreshGate
{
    private readonly TimeSpan _staleAfter;
    private long _lastRefreshTick = Environment.TickCount64;

    public RefreshGate(TimeSpan staleAfter) => _staleAfter = staleAfter;

    public event Action? Bumped;

    public void Bump()
    {
        Interlocked.Exchange(ref _lastRefreshTick, Environment.TickCount64);
        Bumped?.Invoke();
    }

    public void RefreshIfStale()
    {
        var elapsed = Environment.TickCount64 - Interlocked.Read(ref _lastRefreshTick);
        if (elapsed < (long)_staleAfter.TotalMilliseconds) return;
        Bump();
    }
}
