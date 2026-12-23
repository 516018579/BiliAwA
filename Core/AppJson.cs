using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace BiliAwA.Core;

// AOT-safe metadata for the small JSON stores and request bodies that used the
// reflection serializer. NativeAOT cannot create converter instantiations for
// closed generics at runtime, so these types are resolved statically instead.
[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<long, MessageSession>))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
