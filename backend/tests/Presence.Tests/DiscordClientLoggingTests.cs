using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Presence.Api;
using Presence.Configuration;
using Presence.Notifications;
using Presence.Security;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// A webhook URL carries its token in the path, which the default HTTP client
/// logging writes out in full: the integrations client must log no URL at all.
/// </summary>
public sealed class DiscordClientLoggingTests : IDisposable
{
    private const string Token = "TOKEN-must-not-be-logged";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-discord-logs-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private const string BotToken = "123456789:AAH-bot-token-must-not-be-logged-x";

    private static readonly (WebhookKind Kind, WebhookSettings Settings, string Secret)[] Integrations =
    [
        (WebhookKind.Discord, new(Url: $"https://discord.com/api/webhooks/1/{Token}"), Token),
        (WebhookKind.Slack, new(Url: $"https://hooks.slack.com/services/T/B/{Token}"), Token),
        (WebhookKind.Teams, new(Url: $"https://prod-1.westus.logic.azure.com/workflows/x?sig={Token}"), Token),
        (WebhookKind.Telegram, new(Token: BotToken, ChatId: "1"), BotToken),
        (WebhookKind.Generic, new(Url: $"https://hooks.test/{Token}"), Token),
    ];

    public static TheoryData<int> IntegrationIndexes => new(Enumerable.Range(0, Integrations.Length));

    [Theory]
    [MemberData(nameof(IntegrationIndexes))]
    public async Task Posting_ToAnIntegration_LogsNoPartOfItsUrl(int index)
    {
        (WebhookKind kind, WebhookSettings settings, string secret) = Integrations[index];
        using CapturingLoggerProvider logs = new();
        StubHttp discord = new(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        ServiceCollection services = new();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddPresenceServices(Options(), new SecretCipher("test-key", Serilog.Core.Logger.None));
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(discord.CreateHandler));
        await using ServiceProvider provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<WebhookStore>().Add(kind, "Main", settings);

        await provider.GetRequiredService<DiscordNotifier>().SendAsync([new DiscordNotifier.Embed("T", "D", DiscordNotifier.Gray)]);

        Assert.Single(discord.Requests);
        Assert.DoesNotContain(logs.Messages, message => message.Contains(secret, StringComparison.Ordinal));
    }

    private PresenceOptions Options() => new()
    {
        TokenDirectory = Path.Combine(_directory, "tokens"),
        AccountsPath = Path.Combine(_directory, "accounts.json"),
        ImagesDirectory = Path.Combine(_directory, "images"),
        StatsPath = Path.Combine(_directory, "stats.json"),
        CatalogPath = Path.Combine(_directory, "app-catalog.json"),
        FreeGamesPath = Path.Combine(_directory, "free-games.json"),
    };

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            messages.Enqueue(formatter(state, exception));
    }
}
