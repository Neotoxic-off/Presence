using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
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

            PresenceOptions options = PresenceOptions.FromEnvironment();

            SecretCipher cipher = new(options.SecretsKey, Log.ForContext<SecretCipher>());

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
                Log.ForContext<FreeGamesWatcher>()));
            builder.Services.AddSingleton(serviceProvider => new PresenceManager(
                options,
                serviceProvider.GetRequiredService<IAccountRepository>(),
                cipher,
                serviceProvider.GetRequiredService<IHttpClientFactory>(),
                Log.ForContext<PresenceManager>()));

            WebApplication app = builder.Build();

            app.UseAdminKeyAuth();
            app.MapAccountEndpoints();
            app.MapAppSearchEndpoints();
            app.MapAppCatalogEndpoints();
            app.MapAppImageEndpoints();
            app.MapAuthEndpoints();
            app.MapImportEndpoints();
            app.MapBackupEndpoints();
            app.MapFreeGamesEndpoints();

            PresenceManager manager = app.Services.GetRequiredService<PresenceManager>();
            FreeGamesWatcher freeGames = app.Services.GetRequiredService<FreeGamesWatcher>();

            app.Lifetime.ApplicationStarted.Register(() =>
            {
                _ = manager.StartAndAnnounceAsync(app.Lifetime.ApplicationStopping);
                _ = manager.RunDailyRecapLoopAsync(app.Lifetime.ApplicationStopping);
                _ = freeGames.RunAsync(app.Lifetime.ApplicationStopping);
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
