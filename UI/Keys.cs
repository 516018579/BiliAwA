namespace BiliAwA.UI;

/// <summary>
/// Keyboard-key helpers. AwAUI surfaces native key names (macOS reports the
/// Return key as "Return", and the numeric keypad as "NumpadEnter"), so plain
/// comparisons against "Enter" never fire. Everything funnels through here.
/// </summary>
public static class Keys
{
    public static bool IsEnter(AwAUI.UI.KeyEvent e) => e.Key is "Enter" or "Return" or "NumpadEnter";

    public static bool IsEscape(AwAUI.UI.KeyEvent e) => e.Key is "Escape" or "Esc";

    /// <summary>Enter without Shift — used by chat/reply boxes to mean "send".</summary>
    public static bool IsPlainEnter(AwAUI.UI.KeyEvent e) => IsEnter(e) && !e.Modifiers.HasFlag(AwAUI.Platform.KeyModifiers.Shift);
}
