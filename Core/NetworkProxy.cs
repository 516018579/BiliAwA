using System;
using System.Net;
using System.Net.Http;

namespace BiliAwA.Core;

/// <summary>
/// Application-wide proxy selection. A single selector instance is shared by every
/// HttpClient/ClientWebSocket so changing the settings takes effect immediately without
/// rebuilding the clients. When no explicit proxy is active the OS proxy is used as before.
/// </summary>
public static class NetworkProxy
{
    public const string ModeOff = "off";
    public const string ModeBahamut = "bahamut";
    public const string ModeAll = "all";

    private sealed record Snapshot(string Mode, Uri? ProxyUri, NetworkCredential? Credentials)
    {
        public bool Active => ProxyUri is not null && Mode is ModeBahamut or ModeAll;
    }

    private sealed class Selector : IWebProxy
    {
        public Uri? GetProxy(Uri destination)
        {
            if (destination is null) return null;
            var s = _current;
            if (!s.Active) return SystemProxy.GetProxy(destination);
            if (IsDirect(destination)) return destination;
            if (s.Mode == ModeAll) return s.ProxyUri;
            return IsBahamutHost(destination.Host) ? s.ProxyUri : destination;
        }

        public bool IsBypassed(Uri host)
        {
            if (host is null) return true;
            var s = _current;
            if (!s.Active) return SystemProxy.IsBypassed(host);
            if (IsDirect(host)) return true;
            if (s.Mode == ModeAll) return false;
            return !IsBahamutHost(host.Host);
        }

        public ICredentials? Credentials
        {
            get
            {
                var s = _current;
                return s.Active ? s.Credentials : SystemProxy.Credentials;
            }
            set { }
        }
    }

    private static readonly IWebProxy SystemProxy = HttpClient.DefaultProxy;
    private static readonly Selector SelectorInstance = new();
    private static volatile Snapshot _current = new(ModeBahamut, null, null);

    /// <summary>The shared selector passed to HttpClientHandler.Proxy and ClientWebSocket.Options.Proxy.</summary>
    public static IWebProxy Shared => SelectorInstance;

    /// <summary>Applies the persisted network settings atomically.</summary>
    public static void Configure(NetworkSettings? settings)
    {
        var mode = settings?.ProxyMode;
        if (mode is not (ModeOff or ModeBahamut or ModeAll)) mode = ModeBahamut;
        var raw = (settings?.ProxyUrl ?? "").Trim();
        Uri? proxy = null;
        NetworkCredential? credentials = null;
        if (mode != ModeOff && raw.Length > 0
            && TryNormalizeProxyUrl(raw, out var normalized, out _)
            && Uri.TryCreate(normalized, UriKind.Absolute, out var parsed))
        {
            if (!string.IsNullOrEmpty(parsed.UserInfo))
            {
                var parts = parsed.UserInfo.Split(':', 2);
                credentials = new NetworkCredential(
                    Uri.UnescapeDataString(parts[0]),
                    parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            }
            var builder = new UriBuilder(parsed) { UserName = "", Password = "" };
            proxy = builder.Uri;
        }
        _current = new Snapshot(mode!, proxy, credentials);
    }

    /// <summary>True for the Bahamut / animation hosts the default proxy scope targets.</summary>
    public static bool IsBahamutHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        return host.Equals("gamer.com.tw", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".gamer.com.tw", StringComparison.OrdinalIgnoreCase)
            || host.Equals("bahamut.com.tw", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".bahamut.com.tw", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDirect(Uri destination)
        => destination.IsLoopback
           || destination.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || destination.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Validates and canonicalizes a user-entered proxy address. Empty input is valid (no
    /// explicit proxy). Accepts http/https/socks5 (socks5h is mapped to socks5).
    /// </summary>
    public static bool TryNormalizeProxyUrl(string? raw, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return true;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            error = "代理地址格式不正确，示例：http://127.0.0.1:7890";
            return false;
        }
        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme == "socks5h") scheme = "socks5";
        if (scheme is not ("http" or "https" or "socks5"))
        {
            error = "仅支持 http、https、socks5 代理地址";
            return false;
        }
        if (uri.AbsolutePath is not ("" or "/") || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            error = "代理地址只填写主机和端口即可，例如 http://127.0.0.1:7890";
            return false;
        }
        if (uri.Port <= 0)
        {
            error = "请填写代理端口，例如 http://127.0.0.1:7890";
            return false;
        }
        var authority = uri.GetLeftPart(UriPartial.Authority);
        var sep = authority.IndexOf("://", StringComparison.Ordinal);
        normalized = sep >= 0 ? scheme + authority[sep..] : authority;
        return true;
    }
}
