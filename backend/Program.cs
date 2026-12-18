using Presence.Accounts;
using Presence.Api;
using Presence.Backups;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using Presence.Steam.Activity;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Presence.Users;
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

            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ADMIN_KEY")))
            {
                Log.Warning("ADMIN_KEY is set but ignored: Presence signs in with user accounts now; remove the variable");
            }

            var options = PresenceOptions.FromEnvironment();

            string secretsKey = string.IsNullOrWhiteSpace(options.SecretsKey)
                ? SecretsKeyFile.LoadOrCreate(options.SecretsKeyPath, Log.ForContext<SecretCipher>())
                : options.SecretsKey;
            SecretCipher cipher = new(secretsKey, Log.ForContext<SecretCipher>());
            if (!string.IsNullOrWhiteSpace(options.SecretsKey) && SecretCipher.WeakKeyProblem(options.SecretsKey) is { } weakKey)
            {
                Log.Warning("{Problem}", weakKey);
            }

            builder.Services.AddPresenceServices(options, cipher);

            WebApplication app = builder.Build();

            app.MapPresenceApi();

            UserStore users = app.Services.GetRequiredService<UserStore>();
            AdminPasswordReset.Apply(
                users, options.ResetAdminPassword, options.ResetAdminUser, secretsKey, Log.ForContext(typeof(AdminPasswordReset)));
            app.Services.GetRequiredService<BootstrapCode>().IssueAndLogIfNeeded(users, Log.ForContext<BootstrapCode>());

            PresenceManager manager = app.Services.GetRequiredService<PresenceManager>();
            FreeGamesWatcher freeGames = app.Services.GetRequiredService<FreeGamesWatcher>();

            // Auto-claim: after every sweep, ask Steam for the free games on
            // every running account, and on each stopped one in a claim-only
            // session when the list gained a game it was not offered yet; and
            // on each account as soon as it starts. The watcher knows nothing
            // about accounts; this is the only bridge.
            Serilog.ILogger autoClaimLogger = Log.ForContext<FreeGamesWatcher>();
            IAccountRepository accounts = app.Services.GetRequiredService<IAccountRepository>();
            AutoClaimOffers offers = new();

            void LogAutoClaim(string username, FreeLicenseResult result) =>
                autoClaimLogger.Information(
                    "Auto-claim on {Username}: {Granted} granted, {StoreOnly} store-only ({Message})",
                    username,
                    result.Granted.Count,
                    result.StoreOnly?.Count ?? 0,
                    result.Message);

            freeGames.ClaimHandler = async (games, cancellationToken) =>
            {
                IEnumerable<string> usernames = accounts.GetAll().Select(account => account.Username);

                foreach (AccountClaimResult claim in await FreeGamesEndpoints
                    .AutoClaimAsync(manager, usernames, offers, games, cancellationToken).ConfigureAwait(false))
                {
                    LogAutoClaim(claim.Username, claim.Result);
                }
            };

            // The sweep runs over the first logged-on account's Steam connection, else over the web.
            freeGames.StoreSource = () => manager.RunningUsernames.Select(manager.FindStore).FirstOrDefault(store => store is not null);
            FreeDlcClaimer freeDlc = app.Services.GetRequiredService<FreeDlcClaimer>();

            InsightsWatcher insights = app.Services.GetRequiredService<InsightsWatcher>();

            manager.FirstLogonHandler = async username =>
            {
                await insights.OnLogonAsync(username).ConfigureAwait(false);

                if (await FreeGamesEndpoints.AutoClaimOnLogonAsync(freeGames, manager, username).ConfigureAwait(false) is { } result)
                {
                    LogAutoClaim(username, result);
                }
            };

            app.Lifetime.ApplicationStarted.Register(() =>
            {
                _ = manager.StartAndAnnounceAsync(app.Lifetime.ApplicationStopping);
                _ = manager.RunDailyRecapLoopAsync(app.Lifetime.ApplicationStopping);
                _ = app.Services.GetRequiredService<ScheduledBackups>().RunAsync(manager.FlushStats, app.Lifetime.ApplicationStopping);
                _ = app.Services.GetRequiredService<DiscordNotifier>().RunHeartbeatsAsync(app.Lifetime.ApplicationStopping);
                _ = freeGames.RunAsync(app.Lifetime.ApplicationStopping);
                _ = freeDlc.RunAsync(() => freeGames.AutoClaim, app.Lifetime.ApplicationStopping);
                _ = app.Services.GetRequiredService<PicsPromoWatcher>().RunAsync(app.Lifetime.ApplicationStopping);
                _ = insights.RunAsync(app.Lifetime.ApplicationStopping);
                app.Services.StartInsightsPlus(manager, accounts, app.Lifetime.ApplicationStopping);
                _ = app.Services.GetRequiredService<SteamBellWatcher>().RunAsync(app.Lifetime.ApplicationStopping);
                app.Services.GetRequiredService<ProgressWatcher>().RunAsync(app.Lifetime.ApplicationStopping)
                    .LogFailure(Log.ForContext<ProgressWatcher>(), "Steam progress checks stopped on an error");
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
