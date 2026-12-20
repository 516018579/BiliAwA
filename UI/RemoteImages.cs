using System.Collections.Concurrent;
using System.Net.Http;
using AwAUI.UI;

namespace BiliAwA.UI;

/// <summary>
/// AwAUI's desktop backend has no HTTP image loader: it asks ImageCache.ResourceResolver for a
/// stream for every URI. Remote covers therefore need this resolver, or every picture renders as
/// an empty frame.
/// </summary>
public static class RemoteImages
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    private static readonly ConcurrentDictionary<string, byte[]> Cache = new();
    private static int _cachedBytes;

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

    private static Stream Resolve(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Stream.Null;

        if (Cache.TryGetValue(key, out var bytes)) return new MemoryStream(bytes, writable: false);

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
            using var request = new HttpRequestMessage(HttpMethod.Get, key);
            request.Headers.Referrer = new Uri("https://www.bilibili.com/");
            using var response = Http.Send(request, HttpCompletionOption.ResponseContentRead);
            if (!response.IsSuccessStatusCode) return Stream.Null;
            var data = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            if (data.Length == 0) return Stream.Null;
            Remember(key, data);
            return new MemoryStream(data, writable: false);
        }
        catch
        {
            return Stream.Null;
        }
    }

    private static void Remember(string key, byte[] data)
    {
        // Bounded, FIFO-ish cache: covers are tiny and revisiting a page should not re-download.
        if (Interlocked.Add(ref _cachedBytes, data.Length) > 24 * 1024 * 1024 || Cache.Count > 160)
        {
            Cache.Clear();
            Interlocked.Exchange(ref _cachedBytes, 0);
        }
        Cache[key] = data;
    }
}
