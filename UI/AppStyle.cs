using System.Diagnostics;
using Microsoft.Win32;

namespace BiliAwA.UI;

/// <summary>OS appearance query used when the theme is set to "auto".</summary>
public static class AppStyle
{
    private static bool? _light;

    public static bool IsSystemLight
    {
        get
        {
            if (_light is { } known) return known;
            if (OperatingSystem.IsWindows())
            {
                _light = ReadWindowsLightTheme();
                return _light.Value;
            }
            try
            {
                var psi = new ProcessStartInfo("defaults", "read -g AppleInterfaceStyle")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                using var p = Process.Start(psi);
                if (p is not null)
                {
                    var text = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(300);
                    _light = !string.Equals(text, "Dark", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                _light = false;
            }
            return _light ?? false;
        }
    }

    /// <summary>Windows 10/11 stores the app light-mode preference as a DWORD (0 = dark).</summary>
    private static bool ReadWindowsLightTheme()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            // Read-only access through the BCL registry wrapper. The previous raw
            // RegGetValueW P/Invoke crashed natively on x64 when auto mode was selected,
            // which then also broke every following startup with theme="auto" saved.
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }
}
