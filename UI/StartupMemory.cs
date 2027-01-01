using System.Runtime;

namespace BiliAwA.UI;

/// <summary>
/// One compacting collection after startup has replaced its skeletons and laid out the
/// first real feed. Compacting the large-object heap here returns the transient first-frame
/// pages to the OS early instead of waiting for a later gen2 that may never run while idle.
/// Requests are debounced: the window-opened timer and the first feed load ask for the same
/// single collection, and it always runs off the UI thread.
/// </summary>
internal static class StartupMemory
{
    private static readonly object Gate = new();
    private static Timer? _timer;

    public static void RequestTrim(int delayMs = 800)
    {
        try
        {
            lock (Gate)
            {
                if (_timer is null)
                    _timer = new Timer(static _ => Trim(), null, delayMs, Timeout.Infinite);
                else
                    _timer.Change(delayMs, Timeout.Infinite);
            }
        }
        catch (Exception ex)
        {
            ProgramLog.Write("[memory] startup trim scheduling failed: " + ex.Message);
        }
    }

    private static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        catch (Exception ex)
        {
            ProgramLog.Write("[memory] startup trim failed: " + ex.Message);
        }
    }
}
