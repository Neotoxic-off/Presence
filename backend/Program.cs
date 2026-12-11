using Microsoft.AspNetCore.HostFiltering;
using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.FreeGames;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using System.Threading.RateLimiting;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;

namespace Presence;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .Enrich.WithProperty("Account", "core")
            .WriteTo.Console(
                outputTemplate:
                    "[{Timestamp:HH:mm:ss} {Level:u3}] [{Account}] {Message:lj}{NewLine}{Exception}",
                theme: AnsiConsoleTheme.Code)
            .CreateLogger();

        try
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.Host.UseSerilog();

            string? adminKey = Environment.GetEnvironmentVariable("ADMIN_KEY");
            if (!AuthEndpoints.IsUsableKey(adminKey))
            {
                Log.Fatal(
                    "ADMIN_KEY is unset, shorter than {MinimumLength} characters or still the .env.example placeholder; refusing to start. Generate one with: openssl rand -base64 32",
                    AuthEndpoints.MinimumKeyLength);
                return 1;
            }

            PresenceOptions options = PresenceOptions.FromEnvironment();

            string secretsKey = string.IsNullOrWhiteSpace(options.SecretsKey)
                ? SecretsKeyFile.LoadOrCreate(options.SecretsKeyPath, Log.ForContext<SecretCipher>())
                : options.SecretsKey;
            SecretCipher cipher = new(secretsKey, Log.ForContext<SecretCipher>());
            SessionStore sessions = new(options.SessionsPath, adminKey, TimeProvider.System, Log.ForContext<SessionStore>());

            // The backend listens on loopback behind the frontend proxy: rejecting
            // other Host values blocks DNS rebinding on top of the admin key.
            builder.Services.Configure<HostFilteringOptions>(
                hostFiltering => hostFiltering.AllowedHosts = ["localhost", "127.0.0.1"]);
            builder.Services.AddHttpClient();
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(cipher);
            builder.Services.AddSingleton<IAccountRepository>(
                new JsonFileAccountRepository(
                    options.AccountsPath, cipher, Log.ForContext<JsonFileAccountRepository>()));
            builder.Services.AddSingleton(serviceProvider => new SteamAppCatalog(
                serviceProvider.GetRequiredService<IHttpClientFactory>(),
                options.CatalogPath,
                Log.ForContext<SteamAppCatalog>()));
            builder.Services.AddSingleton(serviceProvider => new FreeGamesWatcher(
                serviceProvider.GetRequiredService<IHttpClientFactory>(),
                options.FreeGamesPath,
                new DiscordNotifier(options.DiscordWebhookUrl, Log.ForContext<FreeGamesWatcher>()),
                Log.ForContext<FreeGamesWatcher>(),
                options.AutoClaimFreeGames));
            builder.Services.AddSingleton(serviceProvider => new OtherStoresFreeGamesWatcher(
                serviceProvider.GetRequiredService<IHttpClientFactory>(),
                options.OtherStoresFreeGamesPath,
                new DiscordNotifier(options.DiscordWebhookUrl, Log.ForContext<OtherStoresFreeGamesWatcher>()),
                TimeProvider.System,
                Log.ForContext<OtherStoresFreeGamesWatcher>()));
            builder.Services.AddSingleton(serviceProvider => new PresenceManager(
                options,
                serviceProvider.GetRequiredService<IAccountRepository>(),
                cipher,
                serviceProvider.GetRequiredService<IHttpClientFactory>(),
                Log.ForContext<PresenceManager>()));

            WebApplication app = builder.Build();

            // A page in the local browser must not reach 127.0.0.1:1011 with a
            // simple cross-origin post (e.g. while running `npm run dev`).
            app.UseCrossOriginGuard();
            app.UseSessionAuth(sessions);
            using PartitionedRateLimiter<string> failedLogins = AuthEndpoints.CreateFailedLoginLimiter(
                AuthEndpoints.MaxFailedLoginsPerClient, AuthEndpoints.MaxFailedLoginsOverall, TimeSpan.FromMinutes(1));

            app.MapAuthEndpoints(adminKey, failedLogins, sessions);
            app.MapAccountEndpoints();
            app.MapAppSearchEndpoints();
            app.MapAppCatalogEndpoints();
            app.MapAppImageEndpoints();
            app.MapImportEndpoints();
            app.MapBackupEndpoints();
            app.MapFreeGamesEndpoints();
            app.MapOtherStoresFreeGamesEndpoints();

            PresenceManager manager = app.Services.GetRequiredService<PresenceManager>();
            FreeGamesWatcher freeGames = app.Services.GetRequiredService<FreeGamesWatcher>();

            // Auto-claim: when the sweep spots a game that wasn't free before,
            // ask Steam for it on every account that is currently logged on.
            // The watcher knows nothing about accounts; this is the only bridge.
            freeGames.ClaimHandler = async (fresh, cancellationToken) =>
            {
                Serilog.ILogger logger = Log.ForContext<FreeGamesWatcher>();

                foreach (string username in manager.RunningUsernames)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FreeLicenseResult result =
                        await FreeGamesEndpoints.ClaimAsync(manager, username, fresh);

                    logger.Information(
                        "Auto-claim on {Username}: {Granted} granted, {StoreOnly} store-only ({Message})",
                        username,
                        result.Granted.Count,
                        result.StoreOnly?.Count ?? 0,
                        result.Message);
                }
            };

            app.Lifetime.ApplicationStarted.Register(() =>
            {
                _ = manager.StartAndAnnounceAsync(app.Lifetime.ApplicationStopping);
                _ = manager.RunDailyRecapLoopAsync(app.Lifetime.ApplicationStopping);
                _ = freeGames.RunAsync(app.Lifetime.ApplicationStopping);
                _ = app.Services.GetRequiredService<OtherStoresFreeGamesWatcher>()
                    .RunAsync(app.Lifetime.ApplicationStopping);
            });

            app.Lifetime.ApplicationStopping.Register(() =>
            {
                manager.NotifyAppStopping();
                manager.StopAllAsync().GetAwaiter().GetResult();
                manager.FlushStats();
            });

            await app.RunAsync();
            return 0;
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "Fatal error");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }
}
