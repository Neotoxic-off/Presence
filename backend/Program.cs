using Presence.Api;
using Presence.Configuration;
using Presence.FreeGames;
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

            var options = PresenceOptions.FromEnvironment();

            string secretsKey = string.IsNullOrWhiteSpace(options.SecretsKey)
                ? SecretsKeyFile.LoadOrCreate(options.SecretsKeyPath, Log.ForContext<SecretCipher>())
                : options.SecretsKey;
            SecretCipher cipher = new(secretsKey, Log.ForContext<SecretCipher>());
            SessionStore sessions = new(options.SessionsPath, adminKey, TimeProvider.System, Log.ForContext<SessionStore>());

            builder.Services.AddPresenceServices(options, cipher);

            WebApplication app = builder.Build();

            using PartitionedRateLimiter<string> failedLogins = AuthEndpoints.CreateFailedLoginLimiter(
                AuthEndpoints.MaxFailedLoginsPerClient, AuthEndpoints.MaxFailedLoginsOverall, TimeSpan.FromMinutes(1));

            app.MapPresenceApi(adminKey, failedLogins, sessions);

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
                        await FreeGamesEndpoints.ClaimAsync(manager, username, fresh).ConfigureAwait(false);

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

            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "Fatal error");
            throw;
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
    }
}
