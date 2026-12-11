using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HostFiltering;
using Presence.Accounts;
using Presence.Configuration;
using Presence.FreeGames;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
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
        // Giveaway artwork: a redirect could point anywhere, so none is followed.
        services.AddHttpClient(GiveawayImageCache.HttpClientName, client => client.Timeout = GiveawayImageCache.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton(serviceProvider => new GiveawayImageCache(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Path.Combine(options.ImagesDirectory, "giveaways")));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddSingleton(cipher);
        services.AddSingleton<IAccountRepository>(
            new JsonFileAccountRepository(
                options.AccountsPath, cipher, Log.ForContext<JsonFileAccountRepository>()));
        services.AddSingleton(serviceProvider => new SteamAppCatalog(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.CatalogPath,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<SteamAppCatalog>()));
        services.AddSingleton(serviceProvider => new FreeGamesWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.FreeGamesPath,
            new DiscordNotifier(options.DiscordWebhookUrl, Log.ForContext<FreeGamesWatcher>()),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<FreeGamesWatcher>(),
            options.AutoClaimFreeGames));
        services.AddSingleton(serviceProvider => new OtherStoresFreeGamesWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            options.OtherStoresFreeGamesPath,
            new DiscordNotifier(options.DiscordWebhookUrl, Log.ForContext<OtherStoresFreeGamesWatcher>()),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<OtherStoresFreeGamesWatcher>()));
        services.AddSingleton(serviceProvider => new PresenceManager(
            options,
            serviceProvider.GetRequiredService<IAccountRepository>(),
            cipher,
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<PresenceManager>()));
        services.AddSingleton<IFreeLicenseClaimer>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<IAvatarHashSource>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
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
        app.MapAppSearchEndpoints();
        app.MapAppCatalogEndpoints();
        app.MapAppImageEndpoints();
        app.MapImportEndpoints();
        app.MapBackupEndpoints();
        app.MapFreeGamesEndpoints();
        app.MapOtherStoresFreeGamesEndpoints();
    }
}
