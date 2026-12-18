using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Presence.Accounts;
using Presence.Api;
using Presence.Configuration;
using Presence.Security;
using Presence.Users;
using Serilog.Core;

namespace Presence.Tests;

/// <summary>
/// The whole API, composed as in production (<see cref="PresenceApi"/>), on a
/// real loopback port over a temp data folder. Outbound HTTP goes to
/// <see cref="Http"/> instead of the internet.
/// </summary>
internal sealed class ApiHost : IAsyncDisposable
{
    public const string Password = "correct-horse-battery";

    /// <summary>Hashed once per test run: 210k PBKDF2 rounds per user would slow every test down.</summary>
    public static readonly string PasswordHash = PasswordHasher.Hash(Password);

    private readonly WebApplication _app;
    private readonly string _directory;
    private readonly List<HttpClient> _clients = [];

    private readonly UserRecord? _admin;

    private ApiHost(WebApplication app, string directory, StubHttp http, bool withAdmin)
    {
        _app = app;
        _directory = directory;
        Http = http;
        Accounts = app.Services.GetRequiredService<IAccountRepository>();
        Users = app.Services.GetRequiredService<UserStore>();
        Sessions = app.Services.GetRequiredService<SessionStore>();
        Bootstrap = app.Services.GetRequiredService<BootstrapCode>();
        Client = withAdmin ? ClientFor(Role.Admin) : Anonymous();
        _admin = Users.FindByUsername("Admin-1");
    }

    /// <summary>Signed in as the admin <see cref="Admin"/> (anonymous on a host started without one).</summary>
    public HttpClient Client { get; }

    public UserRecord Admin => _admin ?? throw new InvalidOperationException("this host was started without an admin");

    public IAccountRepository Accounts { get; }

    public UserStore Users { get; }

    public SessionStore Sessions { get; }

    public BootstrapCode Bootstrap { get; }

    /// <summary>What the app sends to Steam or Discord, and what they answer.</summary>
    public StubHttp Http { get; }

    /// <summary>The data volume: the backup reads its files from here.</summary>
    public string DataDirectory => _directory;

    public IServiceProvider Services => _app.Services;

    /// <summary>A client with no session at all.</summary>
    public HttpClient Anonymous() => Track(new HttpClient { BaseAddress = new Uri(_app.Urls.First()) });

    /// <summary>A new user of <paramref name="role"/> (password <see cref="Password"/>), signed in.</summary>
    public HttpClient ClientFor(Role role, params string[] accounts)
    {
        (UserChange change, UserRecord? user) = Users.Add(
            $"{role}-{Users.GetAll().Count + 1}", PasswordHash, role, accounts, mustChangePassword: false);

        return change == UserChange.Done && user is not null
            ? SignedIn(Sessions.Create(user))
            : throw new InvalidOperationException($"could not add a {role}: {change}");
    }

    /// <summary>A client that sends <paramref name="token"/> as its session.</summary>
    public HttpClient SignedIn(string token)
    {
        HttpClient client = Track(new HttpClient { BaseAddress = new Uri(_app.Urls.First()) });
        client.DefaultRequestHeaders.Add(SessionAuthenticationHandler.SessionHeader, token);
        return client;
    }

    public static async Task<ApiHost> StartAsync(
        StubHttp? http = null,
        Action<IServiceCollection>? replaceServices = null,
        bool withAdmin = true)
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
            SecretsKeyPath = Path.Combine(directory, "secrets.key"),
            SessionsPath = Path.Combine(directory, "sessions.json"),
            BackupDirectory = Path.Combine(directory, "backups"),
        };

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddPresenceServices(options, new SecretCipher("test-key", Logger.None));
        builder.Services.ConfigureHttpClientDefaults(
            client => client.ConfigurePrimaryHttpMessageHandler(outbound.CreateHandler));
        replaceServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.MapPresenceApi();
        await app.StartAsync();

        return new ApiHost(app, directory, outbound, withAdmin);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(client => client.Dispose());
        await _app.StopAsync();
        await _app.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    private HttpClient Track(HttpClient client)
    {
        _clients.Add(client);
        return client;
    }
}
