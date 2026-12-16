using System.Diagnostics;
using System.Runtime.InteropServices;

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
            const uint rrfRtRegDword = 0x00000010;
            var user = unchecked((IntPtr)(int)0x80000001); // HKEY_CURRENT_USER
            uint value = 1;
            uint size = sizeof(uint);
            // RegGetValueW is privacy-friendly: it reads the value without opening a mutable key.
            var result = RegGetValueW(
                user,
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                rrfRtRegDword,
                out value,
                ref size);
            return result == 0 && value != 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string subKey,
        string valueName,
        uint flags,
        out uint data,
        ref uint dataSize);
}
