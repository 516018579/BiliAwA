using System.Diagnostics;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace BiliAwA.UI;

/// <summary>Loads the embedded BiliAwA logo once for native window and application icons.</summary>
public static class AppIcon
{
    private static readonly Lazy<Bitmap?> Cached = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>1024px RGBA logo shared by the macOS Dock and Windows window/taskbar icon.</summary>
    public static Bitmap? Shared => Cached.Value;

    private static Bitmap? Load()
    {
        try
        {
            var assembly = typeof(AppIcon).Assembly;
            var resource = Array.Find(assembly.GetManifestResourceNames(),
                name => name.EndsWith(".icon.png", StringComparison.OrdinalIgnoreCase));
            if (resource is null) return null;
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return ImageDecoder.Decode(buffer.ToArray());
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[app-icon] load: " + ex.Message);
            return null;
        }
    }
}
