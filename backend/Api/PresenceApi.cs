using Microsoft.AspNetCore.HostFiltering;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Backups;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Setup;
using Presence.Steam;
using Presence.Steam.Activity;
using Presence.Steam.Insights;
using Presence.Users;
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
        // other Host values blocks DNS rebinding on top of the sign-in.
        services.Configure<HostFilteringOptions>(
            hostFiltering => hostFiltering.AllowedHosts = ["localhost", "127.0.0.1"]);
        services.AddHttpClient();
        // The default client logging writes each URL, and a webhook URL holds its token in the path.
        // No redirects: a post (and its auth header) must reach the host that was checked, or nowhere.
        services.AddHttpClient(DiscordNotifier.HttpClientName)
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                if (handler is SocketsHttpHandler sockets)
                {
                    sockets.AllowAutoRedirect = false;
                }
                else if (handler is HttpClientHandler client)
                {
                    client.AllowAutoRedirect = false;
                }
            });
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddSingleton(serviceProvider => new ScheduledBackups(
            options, serviceProvider.GetRequiredService<TimeProvider>(), Log.ForContext<ScheduledBackups>()));
        services.AddSingleton(cipher);

        UserStore users = new(options.UsersPath, TimeProvider.System, Log.ForContext<UserStore>());
        services.AddSingleton(users);
        services.AddSingleton(serviceProvider => new SessionStore(
            options.SessionsPath,
            users,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<SessionStore>()));
        services.AddSingleton<BootstrapCode>();
        services.AddSingleton(serviceProvider => new LoginThrottle(
            serviceProvider.GetRequiredService<TimeProvider>(), Log.ForContext<LoginThrottle>()));
        services.AddRoleAuthorization();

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
            Log.ForContext<DiscordNotifier>())
        {
            Push = serviceProvider.GetRequiredService<PushNotifier>(),
        });
        services.AddPushServices(options);
        services.AddSingleton(serviceProvider => new SetupStore(
            options.SetupPath,
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<SetupStore>()));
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
        services.AddSingleton(serviceProvider => new PresenceManager(
            options,
            serviceProvider.GetRequiredService<IAccountRepository>(),
            cipher,
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<DiscordNotifier>(),
            Log.ForContext<PresenceManager>())
        {
            Ledger = serviceProvider.GetRequiredService<StoreLedger>(),
            Budget = serviceProvider.GetRequiredService<LicenseBudget>(),
        });
        services.AddSingleton(serviceProvider => new LicenseBudget(serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(serviceProvider => new StoreLedger(
            Path.Combine(Path.GetDirectoryName(options.StatsPath) ?? "/data", "store-ledger.json"),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<StoreLedger>()));
        services.AddSingleton(serviceProvider => new PicsPromoWatcher(
            serviceProvider.GetRequiredService<FreeGamesWatcher>(),
            Path.Combine(Path.GetDirectoryName(options.StatsPath) ?? "/data", "pics-change-number.txt"),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<PicsPromoWatcher>()));
        services.AddSingleton<IStoreSessions>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton(serviceProvider => new FreeDlcClaimer(
            serviceProvider.GetRequiredService<IFreeLicenseClaimer>(),
            serviceProvider.GetRequiredService<IStoreSessions>(),
            serviceProvider.GetRequiredService<StoreLedger>(),
            serviceProvider.GetRequiredService<LicenseBudget>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<FreeDlcClaimer>()));
        services.AddSingleton<IFreeLicenseClaimer>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<IAvatarHashSource>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<ILiveAccounts>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton<IAccountActivities>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton(serviceProvider => new KeyRedeemer(serviceProvider.GetRequiredService<TimeProvider>()));
        string dataDirectory = Path.GetDirectoryName(options.StatsPath) ?? "/data";
        services.AddSingleton(serviceProvider => new InventoryValuation(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Path.Combine(dataDirectory, "market-prices.json"),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<InventoryValuation>()));
        services.AddSingleton(serviceProvider => new PointsShop(
            new AccountIdStore(Path.Combine(dataDirectory, "points-owned.json"), Log.ForContext<PointsShop>()),
            serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(new PerAccountStore<CredentialTimes>(
            options.CredentialChangesPath, Log.ForContext<InsightsWatcher>()));
        services.AddSingleton(new LinkHistory(new PerAccountStore<LinkEvent[]>(
            options.LinkHistoryPath, Log.ForContext<LinkHistory>())));
        services.AddSingleton<ProfileEdits>();
        services.AddSingleton(serviceProvider => new InsightsWatcher(
            serviceProvider.GetRequiredService<ILiveAccounts>(),
            new AccountIdStore(Path.Combine(dataDirectory, "known-sessions.json"), Log.ForContext<AccountIdStore>()),
            serviceProvider.GetRequiredService<PointsShop>(),
            serviceProvider.GetRequiredService<PerAccountStore<CredentialTimes>>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<InsightsWatcher>()));
        services.AddInsightsPlusServices(dataDirectory);
        services.AddProgressServices(dataDirectory);
        services.AddSingleton(serviceProvider => new SteamBellWatcher(
            serviceProvider.GetRequiredService<IAccountActivities>(),
            new AccountIdStore(Path.Combine(dataDirectory, "steam-notifications-seen.json"), Log.ForContext<AccountIdStore>()),
            Log.ForContext<SteamBellWatcher>()));
        services.AddSingleton<ISteamQrLogin, SteamQrLogin>();
        services.AddSingleton(serviceProvider => new QrLinkSessions(
            serviceProvider.GetRequiredService<ISteamQrLogin>(),
            serviceProvider.GetRequiredService<IAccountRepository>(),
            serviceProvider.GetRequiredService<PresenceManager>(),
            serviceProvider.GetRequiredService<LinkHistory>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<QrLinkSessions>()));
        services.AddApiTokenServices(options);
        services.AddAuditServices(options);
        return services;
    }

    public static void MapPresenceApi(this WebApplication app)
    {
        // A page in the local browser must not reach 127.0.0.1:1011 with a
        // simple cross-origin post (e.g. while running `npm run dev`).
        app.UseCrossOriginGuard();
        app.UseSingleCredential();
        app.UseAuthentication();
        app.UseAuditLog();
        app.UseAuthorization();

        app.MapAuthEndpoints();
        app.MapSessionEndpoints();
        app.MapUserEndpoints();
        app.MapAccountEndpoints();
        app.MapInsightsEndpoints();
        app.MapInsightsPlusEndpoints();
        app.MapProgressEndpoints();
        app.MapActivityEndpoints();
        app.MapAccountToolsEndpoints();
        app.MapAppSearchEndpoints();
        app.MapAppCatalogEndpoints();
        app.MapAppImageEndpoints();
        app.MapLinkEndpoints();
        app.MapBackupEndpoints();
        app.MapFreeGamesEndpoints();
        app.MapStoreEndpoints();
        app.MapWebhookEndpoints();
        app.MapNotificationEndpoints();
        app.MapSetupEndpoints();
        app.MapPushEndpoints();
        app.MapApiTokenEndpoints();
        app.MapAuditEndpoints();
        app.MapMetricsEndpoints();

        // Anonymous, for the container healthcheck: says only that the backend
        // answers, never the version, which would let a scanner match advisories.
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
    }
}
