using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HostFiltering;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Configuration;
using Presence.FreeGames;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using Presence.Steam.Insights;
using Serilog;

namespace Presence.Api;

/// <summary>
/// The app's services and routes, shared by <c>Program</c> and the integration
/// tests so both run the same composition.
/// </summary>
internal static class PresenceApi
{
    public static IServiceCollection AddPresenceServices(
        this IServiceCollection services,
        PresenceOptions options,
        SecretCipher cipher)
    {
        // The backend listens on loopback behind the frontend proxy: rejecting
        // other Host values blocks DNS rebinding on top of the admin key.
        services.Configure<HostFilteringOptions>(
            hostFiltering => hostFiltering.AllowedHosts = ["localhost", "127.0.0.1"]);
        services.AddHttpClient();
        // The default client logging writes each URL, and a webhook URL holds its token in the path.
        services.AddHttpClient(DiscordNotifier.HttpClientName).RemoveAllLoggers();
        // Giveaway artwork: a redirect could point anywhere, so none is followed.
        services.AddHttpClient(GiveawayImageCache.HttpClientName, client => client.Timeout = GiveawayImageCache.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton(serviceProvider => new GiveawayImageCache(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Path.Combine(options.ImagesDirectory, "giveaways")));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddSingleton(cipher);

        // Before the account store loads: it drops the per-account webhooks imported here.
        WebhookStore webhooks = new(options.WebhooksPath, cipher, TimeProvider.System, Log.ForContext<WebhookStore>());
        webhooks.ImportOnce(LegacyWebhooks.Read(
            options.DiscordWebhookUrl, options.AccountsPath, cipher, Log.ForContext<WebhookStore>()));
        services.AddSingleton(webhooks);
        services.AddSingleton(serviceProvider => new NotificationFeed(
            options.NotificationsPath,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<NotificationFeed>()));
        services.AddSingleton(serviceProvider => new DiscordNotifier(
            webhooks,
            serviceProvider.GetRequiredService<NotificationFeed>(),
            serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(DiscordNotifier.HttpClientName),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<DiscordNotifier>()));
        services.AddSingleton<IAccountRepository>(
            new JsonFileAccountRepository(options.AccountsPath, Log.ForContext<JsonFileAccountRepository>()));
        services.AddSingleton(serviceProvider => new SteamAppCatalog(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.CatalogPath,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<SteamAppCatalog>()));
        services.AddSingleton(serviceProvider => new FreeGamesWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.FreeGamesPath,
            serviceProvider.GetRequiredService<DiscordNotifier>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<FreeGamesWatcher>(),
            options.AutoClaimFreeGames));
        services.AddSingleton(serviceProvider => new OtherStoresFreeGamesWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.OtherStoresFreeGamesPath,
            serviceProvider.GetRequiredService<DiscordNotifier>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<OtherStoresFreeGamesWatcher>()));
        services.AddSingleton(serviceProvider => new PresenceManager(
            options,
            serviceProvider.GetRequiredService<IAccountRepository>(),
            cipher,
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<DiscordNotifier>(),
            Log.ForContext<PresenceManager>()));
        services.AddSingleton<IFreeLicenseClaimer>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<IAvatarHashSource>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<ILiveAccounts>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        string dataDirectory = Path.GetDirectoryName(options.StatsPath) ?? "/data";
        services.AddSingleton(serviceProvider => new InventoryValuation(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Path.Combine(dataDirectory, "market-prices.json"),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<InventoryValuation>()));
        services.AddSingleton(serviceProvider => new InsightsWatcher(
            serviceProvider.GetRequiredService<ILiveAccounts>(),
            new KnownSignInStore(Path.Combine(dataDirectory, "known-sessions.json"), Log.ForContext<KnownSignInStore>()),
            () => serviceProvider.GetRequiredService<FreeGamesWatcher>().AutoClaim,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<InsightsWatcher>()));
        services.AddSingleton<ISteamQrLogin, SteamQrLogin>();
        services.AddSingleton(serviceProvider => new QrLinkSessions(
            serviceProvider.GetRequiredService<ISteamQrLogin>(),
            serviceProvider.GetRequiredService<IAccountRepository>(),
            serviceProvider.GetRequiredService<PresenceManager>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<QrLinkSessions>()));
        return services;
    }

    public static void MapPresenceApi(
        this WebApplication app,
        string adminKey,
        PartitionedRateLimiter<string> failedLogins,
        SessionStore sessions)
    {
        // A page in the local browser must not reach 127.0.0.1:1011 with a
        // simple cross-origin post (e.g. while running `npm run dev`).
        app.UseCrossOriginGuard();
        app.UseSessionAuth(sessions);

        app.MapAuthEndpoints(adminKey, failedLogins, sessions);
        app.MapAccountEndpoints();
        app.MapInsightsEndpoints();
        app.MapAppSearchEndpoints();
        app.MapAppCatalogEndpoints();
        app.MapAppImageEndpoints();
        app.MapLinkEndpoints();
        app.MapBackupEndpoints();
        app.MapFreeGamesEndpoints();
        app.MapOtherStoresFreeGamesEndpoints();
        app.MapWebhookEndpoints();
        app.MapNotificationEndpoints();
    }
}
