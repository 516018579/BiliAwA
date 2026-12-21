using AwAUI.Platform;
using AwAUI.UI;

namespace BiliAwA.UI;

/// <summary>Opens validated web links through AwAUI's platform launcher.</summary>
public static class SystemLauncher
{
    public static void OpenUrl(string url, UIRoot? root)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        var launcher = root?.Platform.Launcher;
        if (launcher is null || !launcher.CanLaunchUri(uri)) return;
        _ = LaunchAsync(launcher, uri);
    }

    private static async Task LaunchAsync(Launcher launcher, Uri uri)
    {
        try
        {
            await launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[launcher] open url: " + ex.Message);
        }
    }
}
