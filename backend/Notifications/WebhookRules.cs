using System.Net;

namespace Presence.Notifications;

/// <summary>Input checks shared by the integration kinds.</summary>
internal static class WebhookRules
{
    /// <summary>Real webhook URLs are about 120-250 characters.</summary>
    public const int MaxUrlLength = 512;

    /// <summary>
    /// An absolute URL the app may post to: https, or http when
    /// <paramref name="allowHttp"/> (self-hosted on a LAN), with a host that is
    /// not this machine, and no user info or fragment.
    /// </summary>
    public static Uri? WebUrl(string? url, bool allowHttp)
    {
        if (url is null
            || url.Length > MaxUrlLength
            || !Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed))
        {
            return null;
        }

        bool schemeAllowed = parsed.Scheme == Uri.UriSchemeHttps || (allowHttp && parsed.Scheme == Uri.UriSchemeHttp);

        return schemeAllowed && parsed.Host.Length > 0 && !IsLocal(parsed) && parsed.UserInfo.Length == 0 && parsed.Fragment.Length == 0
            ? parsed
            : null;
    }

    /// <summary>Loopback or link-local (cloud metadata lives at 169.254.169.254), from the literal host only.</summary>
    private static bool IsLocal(Uri url)
    {
        // shortcut: a DNS name that resolves to such an address passes, resolve and pin it before sending if that matters.
        if (url.HostNameType == UriHostNameType.Dns)
        {
            return string.Equals(url.Host.TrimEnd('.'), "localhost", StringComparison.OrdinalIgnoreCase);
        }

        if (!IPAddress.TryParse(url.DnsSafeHost, out IPAddress? address))
        {
            return false;
        }

        IPAddress ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        byte[] bytes = ip.GetAddressBytes();

        // 0.0.0.0/8 and :: reach this machine on Linux.
        return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.Equals(IPAddress.IPv6Any) || bytes is [169, 254, _, _] or [0, _, _, _];
    }

    /// <summary>A server base URL (ntfy, Gotify): a web URL without a query either.</summary>
    public static Uri? ServerUrl(string? url) =>
        WebUrl(url, allowHttp: true) is { Query.Length: 0 } server ? server : null;

    /// <summary>"…" and the last <paramref name="count"/> characters of a value.</summary>
    public static string Tail(string value, int count) => $"…{value[Math.Max(0, value.Length - count)..]}";

    /// <summary>The server URL with <paramref name="path"/> appended, keeping a sub-path such as /gotify.</summary>
    public static Uri Under(Uri server, string path) => new($"{server.GetLeftPart(UriPartial.Path).TrimEnd('/')}/{path}");
}
