using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.Security;
using Serilog.Core;

namespace Presence.Tests;

/// <summary>
/// The whole API, composed as in production (<see cref="PresenceApi"/>), on a
/// real loopback port over a temp data folder. Outbound HTTP goes to
/// <see cref="Http"/> instead of the internet.
/// </summary>
internal sealed class ApiHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _directory;

    public const string AdminKey = "test-admin-key-0123456789";

    /// <summary>Twice the per-client budget, so two locked-out clients reach it.</summary>
    public const int MaxFailedLoginsOverall = 2 * AuthEndpoints.MaxFailedLoginsPerClient;

    private ApiHost(
        WebApplication app,
        string directory,
        StubHttp http,
        SessionStore sessions,
        PartitionedRateLimiter<string> failedLogins)
    {
        _app = app;
        _directory = directory;
        Http = http;
        Accounts = app.Services.GetRequiredService<IAccountRepository>();
        Sessions = sessions;
        FailedLogins = failedLogins;
        Client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        Client.DefaultRequestHeaders.Add(AuthEndpoints.SessionHeader, sessions.Create());
    }

    /// <summary>Sends a live session token on every request.</summary>
    public HttpClient Client { get; }

    public IAccountRepository Accounts { get; }

    public SessionStore Sessions { get; }

    /// <summary>What the app sends to Steam, Epic or Discord, and what they answer.</summary>
    public StubHttp Http { get; }

    /// <summary>A one-hour window, so it never replenishes during a test.</summary>
    public PartitionedRateLimiter<string> FailedLogins { get; }

    /// <summary>The data volume: the backup reads its files from here.</summary>
    public string DataDirectory => _directory;

    public IServiceProvider Services => _app.Services;

    public static async Task<ApiHost> StartAsync(
        StubHttp? http = null,
        Action<IServiceCollection>? replaceServices = null)
    {
        StubHttp outbound = http ?? new StubHttp();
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

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddPresenceServices(options, new SecretCipher("test-key", Logger.None));
        builder.Services.ConfigureHttpClientDefaults(
            client => client.ConfigurePrimaryHttpMessageHandler(outbound.CreateHandler));
        replaceServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        SessionStore sessions = new(options.SessionsPath, AdminKey, TimeProvider.System, Logger.None);
        PartitionedRateLimiter<string> failedLogins = AuthEndpoints.CreateFailedLoginLimiter(
            AuthEndpoints.MaxFailedLoginsPerClient, MaxFailedLoginsOverall, TimeSpan.FromHours(1));
        app.MapPresenceApi(AdminKey, failedLogins, sessions);
        await app.StartAsync();

        return new ApiHost(app, directory, outbound, sessions, failedLogins);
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
