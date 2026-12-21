using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace BiliAwA;

/// <summary>
/// Keeps one BiliAwA instance per user through AwAUI's platform single-instance guard:
/// a named mutex plus a local socket forward later launches to the running window.
/// </summary>
internal static class SingleInstance
{
    private static SingleInstanceGuard? _guard;
    private static IDispatcher? _ui;
    private static Action? _bringOwnerToFront;
    private static int _pending;

    /// <summary>True for the primary instance; false for a forwarded duplicate or failure.</summary>
    public static bool TryAcquire(string[] args)
    {
        _guard = SingleInstanceGuard.TryAcquire(
            "BiliAwA", args, OnActivated, forwardArguments: true, forwardTimeout: TimeSpan.FromSeconds(2));
        return _guard is { IsPrimaryInstance: true };
    }

    /// <summary>Releases a guard that will not become the primary instance.</summary>
    public static void Release()
    {
        _guard?.Dispose();
        _guard = null;
    }

    /// <summary>Called by the owner once its main window can be raised.</summary>
    public static void EnableActivation(Action bringToFront)
    {
        _ui = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        Volatile.Write(ref _bringOwnerToFront, bringToFront);
        RaiseOwnerIfRequested();
    }

    private static void OnActivated(SingleInstanceActivation activation)
    {
        Interlocked.Exchange(ref _pending, 1);
        RaiseOwnerIfRequested();
    }

    private static void RaiseOwnerIfRequested()
    {
        if (Volatile.Read(ref _bringOwnerToFront) is null || Volatile.Read(ref _pending) == 0) return;
        var ui = _ui;
        if (ui is not null && !ui.CheckAccess())
        {
            ui.Post(RaiseOwner);
            return;
        }
        RaiseOwner();
    }

    private static void RaiseOwner()
    {
        if (Interlocked.Exchange(ref _pending, 0) == 0) return;
        var activate = Volatile.Read(ref _bringOwnerToFront);
        if (activate is null)
        {
            Interlocked.Exchange(ref _pending, 1);
            return;
        }
        try
        {
            activate();
        }
        catch
        {
            // A failed focus request must not affect the running instance.
        }
    }
}
