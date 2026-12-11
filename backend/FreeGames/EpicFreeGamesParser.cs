using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Presence.FreeGames;

/// <summary>
/// A game another launcher gives away. <paramref name="Key"/> identifies one
/// promotion (store, offer and start), so a game given away twice is announced twice.
/// </summary>
public sealed record StoreGiveaway(
    string Key,
    string Store,
    string Title,
    string Url,
    string? ImageUrl,
    DateTimeOffset StartDate,
    DateTimeOffset EndDate,
    bool Upcoming);

/// <summary>
/// Reads the Epic Games Store's public <c>freeGamesPromotions</c> feed. A
/// giveaway is a promotional offer with <c>discountPercentage</c> 0 (Epic
/// counts the share of the price left to pay); the feed also lists the next
/// week's games under <c>upcomingPromotionalOffers</c>.
/// </summary>
public static partial class EpicFreeGamesParser
{
    public const string StoreName = "Epic Games Store";

    public const string FreeGamesPage = "https://store.epicgames.com/en-US/free-games";

    private const string ProductPage = "https://store.epicgames.com/en-US/p/";

    private readonly record struct PromotionWindow(DateTimeOffset Start, DateTimeOffset End);

    /// <summary>
    /// Running and upcoming giveaways at <paramref name="now"/>. A feed of an
    /// unexpected shape yields nothing; invalid JSON throws <see cref="JsonException"/>.
    /// </summary>
    public static IReadOnlyList<StoreGiveaway> Parse(string json, DateTimeOffset now)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        return Items(Find(document.RootElement, "data", "Catalog", "searchStore", "elements"))
            .Select(element => ToGiveaway(element, now))
            .OfType<StoreGiveaway>()
            .ToList();
    }

    private static StoreGiveaway? ToGiveaway(JsonElement element, DateTimeOffset now)
    {
        if (Text(element, "id") is not { } id || Text(element, "title") is not { } title)
        {
            return null;
        }

        PromotionWindow? found =
            FreeWindow(element, "promotionalOffers") ?? FreeWindow(element, "upcomingPromotionalOffers");

        if (found is not { } window || window.End <= now)
        {
            return null;
        }

        return new StoreGiveaway(
            $"epic:{id}:{window.Start.ToUnixTimeSeconds()}",
            StoreName,
            title,
            StoreUrl(element),
            ImageUrl(element),
            window.Start,
            window.End,
            Upcoming: window.Start > now);
    }

    private static PromotionWindow? FreeWindow(JsonElement element, string listName) =>
        Items(Find(element, "promotions", listName))
            .SelectMany(group => Items(Find(group, "promotionalOffers")))
            .Where(IsFree)
            .Select(Window)
            .FirstOrDefault(window => window is not null);

    private static bool IsFree(JsonElement offer) =>
        Find(offer, "discountSetting", "discountPercentage") is { ValueKind: JsonValueKind.Number } percentage
        && percentage.TryGetInt32(out int value)
        && value == 0;

    private static PromotionWindow? Window(JsonElement offer) =>
        TryParseDate(Text(offer, "startDate"), out DateTimeOffset start)
        && TryParseDate(Text(offer, "endDate"), out DateTimeOffset end)
            ? new PromotionWindow(start, end)
            : null;

    private static bool TryParseDate(string? text, out DateTimeOffset date) =>
        DateTimeOffset.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date);

    /// <summary>
    /// Page slug from the mappings first (<c>productSlug</c> can carry a
    /// <c>/home</c> suffix, or <c>[]</c> for a mystery game), else the
    /// free-games page. Slugs come from the feed, so only plain ones make a URL.
    /// </summary>
    private static string StoreUrl(JsonElement element)
    {
        string? slug = new[]
            {
                PageSlug(Find(element, "offerMappings")),
                PageSlug(Find(element, "catalogNs", "mappings")),
                Text(element, "productSlug"),
            }
            .FirstOrDefault(candidate => candidate is not null && SlugPattern().IsMatch(candidate));

        return slug is null ? FreeGamesPage : ProductPage + slug;
    }

    private static string? PageSlug(JsonElement? mappings) =>
        Items(mappings).Select(mapping => Text(mapping, "pageSlug")).FirstOrDefault(slug => slug is not null);

    private static string? ImageUrl(JsonElement element)
    {
        List<JsonElement> images = Items(Find(element, "keyImages")).ToList();

        string? url = images
            .Where(image => Text(image, "type") == "OfferImageWide")
            .Concat(images.Where(image => Text(image, "type") == "Thumbnail"))
            .Select(image => Text(image, "url"))
            .FirstOrDefault(candidate => candidate is not null);

        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            ? url
            : null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement? array) =>
        array is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : [];

    private static string? Text(JsonElement element, string name) =>
        Find(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        foreach (string name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
            {
                return null;
            }
        }

        return element;
    }

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex SlugPattern();
}
