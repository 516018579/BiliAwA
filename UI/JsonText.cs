namespace BiliAwA.UI;

/// <summary>Quotes a string as a JSON literal using source-generated metadata.</summary>
public static class JsonText
{
    public static string Quote(string? value)
        => System.Text.Json.JsonSerializer.Serialize(value ?? "", UiJsonContext.Default.String);
}
