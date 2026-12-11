using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Presence.Steam;
using Serilog.Core;

namespace Presence.Tests;

/// <summary>The account and backup endpoints behind the cross-origin guard and the session check, on a real loopback port, over a temp data folder.</summary>
public sealed class ApiHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _directory;

    public const string AdminKey = "test-admin-key-0123456789";

    /// <summary>Twice the per-client budget, so two locked-out clients reach it.</summary>
    public const int MaxFailedLoginsOverall = 2 * AuthEndpoints.MaxFailedLoginsPerClient;

    private ApiHost(
        WebApplication app,
        string directory,
        IAccountRepository accounts,
        SessionStore sessions,
        PartitionedRateLimiter<string> failedLogins)
    {
        _app = app;
        _directory = directory;
        Accounts = accounts;
        Sessions = sessions;
        FailedLogins = failedLogins;
        Client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        Client.DefaultRequestHeaders.Add(AuthEndpoints.SessionHeader, sessions.Create());
    }

    /// <summary>Sends a live session token on every request.</summary>
    public HttpClient Client { get; }

    public IAccountRepository Accounts { get; }

    public SessionStore Sessions { get; }

    /// <summary>A one-hour window, so it never replenishes during a test.</summary>
    public PartitionedRateLimiter<string> FailedLogins { get; }

    /// <summary>The data volume: the backup reads its files from here.</summary>
    public string DataDirectory => _directory;

    public static async Task<ApiHost> StartAsync()
    {
        string directory = Directory.CreateTempSubdirectory("presence-api-").FullName;
        PresenceOptions options = new()
        {
            TokenDirectory = Path.Combine(directory, "tokens"),
            AccountsPath = Path.Combine(directory, "accounts.json"),
            ImagesDirectory = Path.Combine(directory, "images"),
            StatsPath = Path.Combine(directory, "stats.json"),
            CatalogPath = Path.Combine(directory, "app-catalog.json"),
            FreeGamesPath = Path.Combine(directory, "free-games.json"),
            OtherStoresFreeGamesPath = Path.Combine(directory, "free-games-other-stores.json"),
            SecretsKeyPath = Path.Combine(directory, "secrets.key"),
            SessionsPath = Path.Combine(directory, "sessions.json"),
        };
        SecretCipher cipher = new("test-key", Logger.None);
        JsonFileAccountRepository accounts = new(options.AccountsPath, cipher, Logger.None);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IAccountRepository>(accounts);
        builder.Services.AddSingleton(services => new FreeGamesWatcher(
            services.GetRequiredService<IHttpClientFactory>(),
            options.FreeGamesPath,
            new DiscordNotifier(null, Logger.None),
            Logger.None));
        builder.Services.AddSingleton(services => new PresenceManager(
            options, accounts, cipher, services.GetRequiredService<IHttpClientFactory>(), Logger.None));

        WebApplication app = builder.Build();
        SessionStore sessions = new(options.SessionsPath, AdminKey, TimeProvider.System, Logger.None);
        PartitionedRateLimiter<string> failedLogins = AuthEndpoints.CreateFailedLoginLimiter(
            AuthEndpoints.MaxFailedLoginsPerClient, MaxFailedLoginsOverall, TimeSpan.FromHours(1));
        app.UseCrossOriginGuard();
        app.UseSessionAuth(sessions);
        app.MapAuthEndpoints(AdminKey, failedLogins, sessions);
        app.MapAccountEndpoints();
        app.MapBackupEndpoints();
        await app.StartAsync();

        return new ApiHost(app, directory, accounts, sessions, failedLogins);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        FailedLogins.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }
}
