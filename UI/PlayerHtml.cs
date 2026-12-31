using System;
using System.IO;
using System.Reflection;

namespace BiliAwA.UI;

/// <summary>
/// Builds the single-file HTML document fed to the WKWebView player. The page ships as
/// embedded resources (html/css/js + enhance.js + the dash.js, flv.js and hls.js bundles); the native host
/// inlines them so the page works from a loadHTMLString source without file access.
/// </summary>
public static class PlayerHtml
{
    private static readonly Lazy<string> Cached = new(Build, isThreadSafe: true);

    public static string Content => Cached.Value;

    private static string Read(string suffix)
    {
        var asm = typeof(PlayerHtml).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                using var stream = asm.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
        throw new InvalidOperationException($"embedded resource {suffix} not found");
    }

    private static string Build()
    {
        var css = Read("player.css");
        var js = Read("player.js");
        var enhance = Read("enhance.js");
        var anime4k = Read("anime4k-webgpu.js");
        var dash = Read("dash.all.min.js");
        var flv = Read("flv.min.js");
        var hls = Read("hls.min.js");
        var html = Read("player.html");

        html = html.Replace(
            "<link rel=\"stylesheet\" href=\"player.css\">",
            "<style>\n" + css + "\n</style>", StringComparison.Ordinal);

        var scripts =
            "<script>\n" + dash + "\n</script>\n" +
            "<script>\n" + flv + "\n</script>\n" +
            "<script>\n" + hls + "\n</script>\n" +
            "<script>\n" + anime4k + "\n</script>\n" +
            "<script>\n" + enhance + "\n</script>\n" +
            "<script>\n" + js + "\n</script>";

        html = html.Replace("<script src=\"player.js\"></script>", scripts, StringComparison.Ordinal);
        return html;
    }
}
