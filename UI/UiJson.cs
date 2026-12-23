using System.Collections.Generic;
using System.Text.Json.Serialization;
using BiliAwA.Core;

namespace BiliAwA.UI;

// AOT-safe metadata for the small JSON files the UI keeps on disk (feed filters,
// resume points, CDN speed history, search history). NativeAOT cannot build these
// closed generic converters at runtime.
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    WriteIndented = false)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<CDNResult>))]
[JsonSerializable(typeof(FeedFilter.Store))]
[JsonSerializable(typeof(Dictionary<string, VideoProgress.Saved>))]
internal sealed partial class UiJsonContext : JsonSerializerContext
{
}
