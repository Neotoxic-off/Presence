using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Presence.Steam.Insights;

/// <summary>One announcement of a game, as plain text: no HTML or BBCode survives.</summary>
internal sealed record NewsItem(string Gid, string Title, string? Url, DateTimeOffset Date, string Summary);

/// <summary>The latest announcements of one app and when they were read.</summary>
internal sealed record AppNews(uint AppId, DateTimeOffset FetchedAt, IReadOnlyList<NewsItem> Items);

/// <summary>Parses ISteamNews/GetNewsForApp answers into plain-text items.</summary>
internal static partial class SteamNews
{
    public const int ItemsPerApp = 3;

    /// <summary>Steam cuts the contents at this length; the summary keeps less.</summary>
    public const int SteamMaxLength = 600;

    public const int MaxSummaryLength = 300;

    public const int MaxTitleLength = 160;

    /// <summary>Bounds the text the regexes see, whatever Steam sends.</summary>
    private const int MaxRawLength = 8_000;

    private const string Ellipsis = "…";

    public static Uri UrlOf(uint appId) => new(
        "https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid="
        + appId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + $"&count={ItemsPerApp}&maxlength={SteamMaxLength}&feeds=steam_community_announcements");

    /// <summary>The items of an answer, newest first; items without a gid are dropped, any other shape reads as none.</summary>
    public static IReadOnlyList<NewsItem> Parse(string body)
    {
        using var document = JsonDocument.Parse(body);

        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("appnews", out JsonElement appNews)
            || appNews.ValueKind != JsonValueKind.Object
            || !appNews.TryGetProperty("newsitems", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. items.EnumerateArray()
            .Select(ItemOf)
            .OfType<NewsItem>()
            .OrderByDescending(item => item.Date)
            .Take(ItemsPerApp)];
    }

    /// <summary>
    /// Plain text of an HTML or BBCode fragment, entities decoded and spaces
    /// collapsed, cut to <paramref name="maxLength"/>. A tag Steam cut in half at
    /// the end is dropped too. The result is text only: the frontend never renders it as HTML.
    /// </summary>
    public static string ToPlainText(string? raw, int maxLength)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string text = raw.Length > MaxRawLength ? raw[..MaxRawLength] : raw;
        text = HtmlTag().Replace(text, " ");
        text = BbCodeTag().Replace(text, " ");
        text = ClanImage().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = Whitespace().Replace(text, " ").Trim();

        return text.Length <= maxLength ? text : text[..(maxLength - Ellipsis.Length)].TrimEnd() + Ellipsis;
    }

    private static NewsItem? ItemOf(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || StringOf(item, "gid") is not { Length: > 0 } id)
        {
            return null;
        }

        long date = item.TryGetProperty("date", out JsonElement seconds)
            && seconds.ValueKind == JsonValueKind.Number
            && seconds.TryGetInt64(out long value) ? value : 0;

        return new NewsItem(
            id,
            ToPlainText(StringOf(item, "title"), MaxTitleLength),
            HttpsUrlOf(StringOf(item, "url")),
            DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(date, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds())),
            ToPlainText(StringOf(item, "contents"), MaxSummaryLength));
    }

    private static string? StringOf(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Only an absolute https link reaches the frontend's href.</summary>
    private static string? HttpsUrlOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;

    // A whole tag, or one Steam's length cut left open at the end.
    [GeneratedRegex("<[^>]*(>|$)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\[/?[a-zA-Z0-9*]+(=[^\]]*)?(\]|$)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BbCodeTag();

    [GeneratedRegex(@"\{STEAM_CLAN_IMAGE\}\S*", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ClanImage();

    [GeneratedRegex(@"\s+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Whitespace();
}
