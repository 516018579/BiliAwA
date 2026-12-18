using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BiliAwA.UI;

public readonly record struct PageResult<T>(List<T> Items, bool HasMore);

/// <summary>
/// Port of src/components/PagedList.tsx: append-only pager with reset generation, used by
/// the home/search/live feeds. The owner passes an invalidate callback that bumps a State
/// so AwAUI re-renders.
/// </summary>
public sealed class Pager<T>
{
    private readonly Action _invalidate;
    private Func<long, Task<PageResult<T>>>? _load;
    private Func<T, string?>? _keyOf;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private long _page;
    private int _initialPages = 1;
    private bool _busy;
    private int _generation;

    public Pager(Action invalidate) => _invalidate = invalidate;

    public List<T> Items { get; private set; } = new();
    public bool Loading { get; private set; }
    public bool Initial { get; private set; } = true;
    public string Error { get; private set; } = "";
    public bool HasMore { get; private set; } = true;
    public long Page => _page;
    public bool Empty => Initial && !Loading && Error.Length == 0 && Items.Count == 0;

    /// <summary>
    /// Start a fresh feed. An initial page count above one fetches that many pages
    /// concurrently and commits them together; later pages stay one at a time.
    /// keyOf lets concurrently fetched pages be merged without duplicate cards.
    /// </summary>
    public void Reset(Func<long, Task<PageResult<T>>> load, int initialPages = 1, Func<T, string?>? keyOf = null)
    {
        _load = load;
        _keyOf = keyOf;
        _initialPages = Math.Max(1, initialPages);
        _seen.Clear();
        _generation++;
        _page = 0;
        _busy = false;
        Items = new List<T>();
        Error = "";
        HasMore = true;
        Loading = true;
        Initial = true;
        _invalidate();
        _ = FetchAsync(_generation, _initialPages);
    }

    public void Retry()
    {
        if (_load == null) return;
        HasMore = true;
        Error = "";
        _invalidate();
        _ = FetchAsync(_generation, _page == 0 ? _initialPages : 1);
    }

    public void More()
    {
        if (_busy || !HasMore || _load == null) return;
        _ = FetchAsync(_generation, 1);
    }

    public void AppendLocal(T item)
    {
        if (_keyOf?.Invoke(item) is { Length: > 0 } key && !_seen.Add(key)) return;
        Items.Insert(0, item);
        _invalidate();
    }

    private async Task FetchAsync(int generation, int pages)
    {
        if (_busy || !HasMore || _load == null) return;
        pages = Math.Max(1, pages);
        _busy = true;
        Loading = true;
        _invalidate();
        try
        {
            var firstPage = _page + 1;
            PageResult<T>[] results;
            if (pages == 1)
            {
                results = new[] { await _load(firstPage).ConfigureAwait(false) };
            }
            else
            {
                var tasks = new Task<PageResult<T>>[pages];
                for (var i = 0; i < pages; i++) tasks[i] = _load(firstPage + i);
                results = await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            if (generation != _generation) return;
            // Only commit after every requested page has succeeded: an initial batch
            // either appears all at once or leaves the previous state untouched.
            var merged = new List<T>();
            foreach (var res in results)
            {
                foreach (var item in res.Items)
                {
                    if (_keyOf != null)
                    {
                        var key = _keyOf(item);
                        if (!string.IsNullOrEmpty(key) && !_seen.Add(key)) continue;
                    }
                    merged.Add(item);
                }
            }
            _page = firstPage + pages - 1;
            var tail = results[^1];
            HasMore = tail.HasMore && tail.Items.Count > 0;
            Items.AddRange(merged);
            Error = "";
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            Error = ex.Message;
            HasMore = false;
        }
        finally
        {
            if (generation == _generation)
            {
                _busy = false;
                Loading = false;
                Initial = false;
                _invalidate();
            }
        }
    }
}
