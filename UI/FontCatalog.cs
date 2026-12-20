using System.Runtime.InteropServices;
using BiliAwA.Core;

namespace BiliAwA.UI;

/// <summary>
/// Runtime font catalogue: the families actually installed on this machine plus
/// the "system default" choice derived from them. Core/UiFonts deliberately does
/// not know what is installed; the settings picker and the shell's --ui-font
/// variable both resolve availability and the effective choice through here.
/// </summary>
public static class FontCatalog
{
    private sealed record FontData(IReadOnlyList<string> Families, HashSet<string> Set);

    private static readonly Lazy<FontData> Data =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<UiFonts.Choice> SystemChoiceLazy =
        new(BuildSystemChoice, LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyList<string> Installed => Data.Value.Families;
    public static UiFonts.Choice SystemChoice => SystemChoiceLazy.Value;

    /// <summary>Whether the font can actually be rendered by the OS (system default always counts).</summary>
    public static bool IsInstalled(UiFonts.Choice choice)
    {
        if (choice.IsSystem) return true;
        var installed = Data.Value.Set;
        foreach (var family in choice.PrimaryFamilies)
        {
            if (installed.Contains(family)) return true;
        }
        return false;
    }

    /// <summary>The choice that is effectively rendered for the current settings.</summary>
    public static UiFonts.Choice EffectiveChoice(SettingsModel settings)
    {
        var key = UiFonts.NormalizeKey(settings.UiFont, settings.UiFontsAdded, settings.UiFontsRemoved);
        if (UiFonts.IsLocalKey(key))
        {
            var local = UiFonts.Local(UiFonts.LocalFamily(key));
            if (IsInstalled(local)) return local;
        }
        else
        {
            var choice = UiFonts.Resolve(key);
            if (choice.IsSystem) return SystemChoice;
            if (IsInstalled(choice)) return choice;
        }
        return SystemChoice;
    }

    public static string StackFor(SettingsModel settings) => EffectiveChoice(settings).Stack;

    private static FontData Load()
    {
        try
        {
            IReadOnlyList<string> families;
            if (OperatingSystem.IsMacOS())
                families = ReadMacFamilies();
            else if (OperatingSystem.IsWindows())
                families = ReadWindowsFamilies();
            else
                families = Array.Empty<string>();

            var clean = families
                .Select(f => f?.Trim() ?? "")
                .Where(f => f.Length > 0 && f[0] != '.')
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new FontData(clean, new HashSet<string>(clean, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[fonts] enumerate failed: {ex.Message}");
            return new FontData(Array.Empty<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static UiFonts.Choice BuildSystemChoice()
    {
        var candidates = OperatingSystem.IsMacOS()
            ? new[] { "PingFang SC", "Hiragino Sans GB", "Heiti SC", "Songti SC", "Helvetica Neue", "Helvetica", "Arial" }
            : OperatingSystem.IsWindows()
                ? new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "SimSun", "Arial" }
                : new[] { "Noto Sans CJK SC", "Noto Sans SC", "DejaVu Sans", "Liberation Sans", "Arial" };

        var set = Data.Value.Set;
        var primary = candidates.FirstOrDefault(set.Contains) ?? Data.Value.Families.FirstOrDefault() ?? "";
        var stack = primary.Length > 0
            ? UiFonts.QuoteFamily(primary) + ", " + UiFonts.SystemStack
            : UiFonts.SystemStack;
        return new UiFonts.Choice(UiFonts.SystemKey,
            primary.Length > 0 ? primary : "系统字体",
            "System Default",
            "系统默认界面字体 · 跟随系统设置",
            stack)
        { PrimaryFamilies = primary.Length > 0 ? new[] { primary } : Array.Empty<string>() };
    }

    // ---------- macOS: CoreText family list ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct CFRange
    {
        public nint Location;
        public nint Length;
    }

    [DllImport("/System/Library/Frameworks/CoreText.framework/CoreText")]
    private static extern IntPtr CTFontManagerCopyAvailableFontFamilyNames();

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern nint CFArrayGetCount(IntPtr array);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern nint CFStringGetLength(IntPtr str);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFStringGetCharacters(IntPtr str, CFRange range, [Out] ushort[] buffer);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr obj);

    private static IReadOnlyList<string> ReadMacFamilies()
    {
        var array = CTFontManagerCopyAvailableFontFamilyNames();
        if (array == IntPtr.Zero) return Array.Empty<string>();
        try
        {
            var count = (int)CFArrayGetCount(array);
            var list = new List<string>(Math.Max(0, count));
            for (var i = 0; i < count; i++)
            {
                var str = CFArrayGetValueAtIndex(array, i);
                if (str == IntPtr.Zero) continue;
                var length = (int)CFStringGetLength(str);
                if (length <= 0) continue;
                var buffer = new ushort[length];
                CFStringGetCharacters(str, new CFRange { Location = 0, Length = length }, buffer);
                var name = string.Create(length, buffer, static (span, chars) =>
                {
                    for (var j = 0; j < span.Length; j++) span[j] = (char)chars[j];
                });
                if (name.Length > 0) list.Add(name);
            }
            return list;
        }
        finally
        {
            CFRelease(array);
        }
    }

    // ---------- Windows: GDI family list ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOGFONTW
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ENUMLOGFONTEXW
    {
        public LOGFONTW elfLogFont;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string elfFullName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string elfStyle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string elfScript;
    }

    private delegate int EnumFontProc(ref ENUMLOGFONTEXW lpelfe, IntPtr lpntme, uint fontType, IntPtr lParam);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(IntPtr hdc, ref LOGFONTW lpLogFont,
        EnumFontProc callback, IntPtr lParam, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    private static IReadOnlyList<string> ReadWindowsFamilies()
    {
        var names = new List<string>();
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return names;
        try
        {
            var logFont = new LOGFONTW { lfCharSet = 1, lfFaceName = "" }; // DEFAULT_CHARSET
            EnumFontProc callback = (ref ENUMLOGFONTEXW entry, IntPtr _, uint _, IntPtr _) =>
            {
                var name = entry.elfLogFont.lfFaceName;
                if (!string.IsNullOrWhiteSpace(name) && name[0] != '@' && name[0] != '.')
                    names.Add(name);
                return 1;
            };
            EnumFontFamiliesExW(dc, ref logFont, callback, IntPtr.Zero, 0);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }
        return names;
    }
}
