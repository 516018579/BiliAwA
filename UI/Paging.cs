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
    private long _page;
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

    public void Reset(Func<long, Task<PageResult<T>>> load)
    {
        _load = load;
        _generation++;
        _page = 0;
        _busy = false;
        Items = new List<T>();
        Error = "";
        HasMore = true;
        Loading = true;
        Initial = true;
        _invalidate();
        _ = FetchAsync(_generation);
    }

    public void Retry()
    {
        if (_load == null) return;
        HasMore = true;
        Error = "";
        _invalidate();
        _ = FetchAsync(_generation);
    }

    public void More()
    {
        if (_busy || !HasMore || _load == null) return;
        _ = FetchAsync(_generation);
    }

    public void AppendLocal(T item)
    {
        Items.Insert(0, item);
        _invalidate();
    }

    private async Task FetchAsync(int generation)
    {
        if (_busy || !HasMore || _load == null) return;
        _busy = true;
        Loading = true;
        _invalidate();
        try
        {
            var res = await _load(_page + 1).ConfigureAwait(false);
            if (generation != _generation) return;
            _page++;
            HasMore = res.HasMore && res.Items.Count > 0;
            Items.AddRange(res.Items);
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
