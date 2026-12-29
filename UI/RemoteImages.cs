using System.Collections.Concurrent;
using System.Net.Http;
using AwAUI.UI;
using BiliAwA.Core;

namespace BiliAwA.UI;

/// <summary>
/// AwAUI's desktop backend has no HTTP image loader: it asks ImageCache.ResourceResolver for a
/// stream for every URI. Remote covers therefore need this resolver, or every picture renders as
/// an empty frame.
/// </summary>
public static class RemoteImages
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { UseProxy = true, Proxy = NetworkProxy.Shared };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    }

    // Encoded cover images are small (most are well under 100 KB), so the old 160-entry policy
    // filled up during a normal home visit and then cleared every entry at once. Covers for pages
    // still open elsewhere were lost with it, and returning to a feed caused a burst of downloads.
    // Keep recent images with LRU eviction and one-at-a-time eviction rather than wiping the cache.
    private const int MaxCachedEntries = 512;
    private const long MaxCachedBytes = 24L * 1024 * 1024;
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> Lru = new();
    private static long _cachedBytes;

    // ImageCache may call the resolver more than once for the same URI before the first response
    // arrives. Coalesce those calls so they share one download instead of racing each other.
    private static readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> Inflight = new(StringComparer.Ordinal);

    private sealed class CacheEntry
    {
        public required byte[] Data { get; init; }
        public required LinkedListNode<string> Node { get; init; }
    }

    private static bool _uaSet;

    public static void Install(UIRoot? root)
    {
        if (!_uaSet)
        {
            _uaSet = true;
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/133.0.0.0 Safari/537.36");
        }
        if (root?.Images is { } cache)
        {
            cache.ResourceResolver = Resolve;
            // Cover images are decoded on demand and released when they leave
            // the virtual viewport; keep only a small LRU instead of the 32 MB
            // decoded + 64 MB encoded defaults.
            cache.MaxRetainedDecodedBytes = 16L * 1024 * 1024;
            cache.MaxEncodedBytes = 32L * 1024 * 1024;
        }
    }

    private static byte[]? TryGetCached(string key)
    {
        lock (CacheGate)
        {
            if (!Cache.TryGetValue(key, out var entry)) return null;
            Lru.Remove(entry.Node);
            Lru.AddFirst(entry.Node);
            return entry.Data;
        }
    }

    private static Stream Resolve(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Stream.Null;

        if (TryGetCached(key) is { } cached) return new MemoryStream(cached, writable: false);

        if (!key.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return File.Exists(key) ? File.OpenRead(key) : Stream.Null;
            }
            catch
            {
                return Stream.Null;
            }
        }

        try
        {
            // Join the same asynchronous download that Prefetch started. The pool has room for
            // these waits, while the HTTP continuations no longer have to wait behind them.
            var data = StartFetch(key).GetAwaiter().GetResult();
            return data is { Length: > 0 } ? new MemoryStream(data, writable: false) : Stream.Null;
        }
        catch
        {
            return Stream.Null;
        }
    }

    private static async Task<byte[]?> StartFetch(string key)
    {
        var lazy = Inflight.GetOrAdd(key, static k => new Lazy<Task<byte[]?>>(
            () => FetchCoreAsync(k), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return await lazy.Value.ConfigureAwait(false);
        }
        finally
        {
            // Success is already in Cache; a failure is removed so a later Resolve can retry.
            if (lazy.Value.IsCompleted)
                Inflight.TryRemove(new KeyValuePair<string, Lazy<Task<byte[]?>>>(key, lazy));
        }
    }

    private static HttpRequestMessage CreateRequest(string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, key);
        request.Headers.Referrer = new Uri("https://www.bilibili.com/");
        return request;
    }

    /// <summary>
    /// Starts asynchronous downloads for known covers. Do not wait for them before rendering:
    /// cards can appear as soon as their data arrives and Resolve joins the same in-flight task
    /// when their image controls mount. Failures are harmless; a later Resolve retries.
    /// </summary>
    public static void Prefetch(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            if (TryGetCached(key) is null) _ = StartFetch(key);
        }
    }

    private static async Task<byte[]?> FetchCoreAsync(string key)
    {
        using var timeout = new CancellationTokenSource();
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = CreateRequest(key);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (data.Length == 0) return null;
            Remember(key, data);
            return data;
        }
        catch
        {
            // Covers are optional; the synchronous resolver still handles a miss.
            return null;
        }
    }

    private static void Remember(string key, byte[] data)
    {
        if (data.LongLength > MaxCachedBytes) return;
        lock (CacheGate)
        {
            if (Cache.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing.Node);
                Cache.Remove(key);
                _cachedBytes -= existing.Data.LongLength;
            }
            while (Lru.Count > 0 && (Lru.Count >= MaxCachedEntries || _cachedBytes + data.LongLength > MaxCachedBytes))
            {
                var oldest = Lru.Last;
                if (oldest is null) break;
                Lru.RemoveLast();
                if (Cache.Remove(oldest.Value, out var removed)) _cachedBytes -= removed.Data.LongLength;
            }
            var node = Lru.AddFirst(key);
            Cache[key] = new CacheEntry { Data = data, Node = node };
            _cachedBytes += data.LongLength;
        }
    }
}
