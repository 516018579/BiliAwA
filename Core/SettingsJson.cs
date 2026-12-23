using System.Text.Json.Serialization;

namespace BiliAwA.Core;

/// <summary>
/// Source-generated metadata for the settings model. Native AOT cannot create the
/// closed generic converters (for example <c>List&lt;string&gt;</c>) that reflection-based
/// <see cref="System.Text.Json"/> needs at runtime, so the store resolves its types
/// through this context instead.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(SettingsModel))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}
