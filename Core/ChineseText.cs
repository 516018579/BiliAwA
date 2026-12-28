using OpenccNetLib;

namespace BiliAwA.Core;

/// <summary>Traditional → Simplified Chinese conversion for danmaku text (OpenCC).</summary>
public static class ChineseText
{
    private static readonly object Gate = new();
    private static Opencc? _converter;
    private static bool _failed;

    /// <summary>
    /// Converts Traditional Chinese text to Simplified Chinese. Simplified text passes
    /// through unchanged and any conversion failure falls back to the original string.
    /// </summary>
    public static string ToSimplified(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        lock (Gate)
        {
            if (_failed) return text;
            try
            {
                _converter ??= new Opencc(OpenccConfig.T2S);
                return _converter.T2S(text);
            }
            catch
            {
                _failed = true;
                return text;
            }
        }
    }
}
