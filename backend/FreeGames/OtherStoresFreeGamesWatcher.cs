using System.Text.Json;
using Presence.Notifications;

namespace Presence.FreeGames;

/// <summary>
/// Watches other launchers for free-to-keep giveaways and announces each new
/// one on Discord. Alerts only: nothing is claimed and no store account is used.
///
/// Only the Epic Games Store is covered: GOG publishes its giveaway as a
/// homepage banner with no public feed, and scraping that page is not worth
/// its fragility. The list is cached on disk, so a restart does not announce
/// the running giveaways again.
/// </summary>
internal sealed class OtherStoresFreeGamesWatcher(
    IHttpClientFactory httpClientFactory,
    string cachePath,
    DiscordNotifier notifier,
    TimeProvider clock,
    ILogger logger)
{
    private const string EpicFeedUrl =
        "https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=en-US";

    /// <summary>The feed is about 50 KB; anything far bigger is not the feed.</summary>
    public const long MaxResponseBytes = 1024 * 1024;

    /// <summary>The feed is a static CDN file, and Epic rotates giveaways weekly.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Lock _gate = new();
    private List<StoreGiveaway> _giveaways = [];

    public IReadOnlyList<StoreGiveaway> Current
    {
        get
        {
            lock (_gate)
            {
                return _giveaways.ToList();
            }
        }
    }

    /// <summary>Loads the cache, then checks the feeds every hour until the app stops.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LoadFromDisk();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(RefreshInterval, clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>Fetches the feed, swaps in the new list and returns the giveaways it announced.</summary>
    public async Task<IReadOnlyList<StoreGiveaway>> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpClient client = httpClientFactory.CreateClient();
            client.MaxResponseContentBufferSize = MaxResponseBytes;

            string body = await client.GetStringAsync(new Uri(EpicFeedUrl), cancellationToken).ConfigureAwait(false);

            return Publish(EpicFreeGamesParser.Parse(body, clock.GetUtcNow()));
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.Warning(exception, "Epic free-games check failed; keeping the previous list");
            return [];
        }
    }

    /// <summary>
    /// Running giveaways that were not running in <paramref name="previous"/>.
    /// An upcoming one is announced when it starts, not when it is first listed.
    /// </summary>
    public static IReadOnlyList<StoreGiveaway> FindNew(
        IReadOnlyList<StoreGiveaway> previous,
        IReadOnlyList<StoreGiveaway> found)
    {
        var seen = previous.Where(giveaway => !giveaway.Upcoming).Select(giveaway => giveaway.Key).ToHashSet();

        return found.Where(giveaway => !giveaway.Upcoming && !seen.Contains(giveaway.Key)).ToList();
    }

    private IReadOnlyList<StoreGiveaway> Publish(IReadOnlyList<StoreGiveaway> found)
    {
        IReadOnlyList<StoreGiveaway> fresh;

        lock (_gate)
        {
            fresh = FindNew(_giveaways, found);
            _giveaways = found.ToList();
        }

        SaveToDisk(found);

        if (fresh.Count > 0)
        {
            logger.Information("{Count} new giveaway(s) on other stores", fresh.Count);
            notifier.NotifyBatch(fresh.Select(ToEmbed).ToList());
        }

        return fresh;
    }

    private static DiscordNotifier.Embed ToEmbed(StoreGiveaway giveaway)
    {
        long endsAt = giveaway.EndDate.ToUnixTimeSeconds();

        return new DiscordNotifier.Embed(
            $"🎁 {giveaway.Title}",
            $"Free to keep on **[{giveaway.Store}]({giveaway.Url})**. Claim it from the store page.",
            DiscordNotifier.Pink,
            ImageUrl: giveaway.ImageUrl,
            Fields: [("Ends", $"<t:{endsAt}:f> (<t:{endsAt}:R>)")],
            AuthorName: giveaway.Store,
            AuthorUrl: EpicFreeGamesParser.FreeGamesPage,
            Url: giveaway.Url,
            FooterText: $"Presence · {giveaway.Store}");
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(cachePath))
            {
                return;
            }

            List<StoreGiveaway>? cached =
                JsonSerializer.Deserialize<List<StoreGiveaway>>(File.ReadAllText(cachePath), JsonOptions);

            if (cached is not null)
            {
                lock (_gate)
                {
                    _giveaways = cached;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            logger.Warning(exception, "Could not read the other-stores free-games cache {Path}", cachePath);
        }
    }

    private void SaveToDisk(IReadOnlyList<StoreGiveaway> giveaways)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath)) ?? ".");
            File.WriteAllText(cachePath, JsonSerializer.Serialize(giveaways, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Warning(exception, "Could not write the other-stores free-games cache {Path}", cachePath);
        }
    }
}
