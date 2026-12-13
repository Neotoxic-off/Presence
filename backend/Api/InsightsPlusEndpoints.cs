using System.Diagnostics.CodeAnalysis;
using Presence.Accounts;
using Presence.Security;
using Presence.Steam.Insights;
using Presence.Steam;
using Presence.Users;
using Serilog;

namespace Presence.Api;

/// <summary>
/// Wishlist sales, library playtime, patch notes and connection health. An
/// unknown account answers 404; a stopped one answers its last read, or 409
/// before any; a Steam call that does not answer 502.
/// </summary>
internal static class InsightsPlusEndpoints
{
    /// <summary>The activity log's whole capacity: the last claim may be anywhere in it.</summary>
    private const int EventsScanned = 200;

    public static IServiceCollection AddInsightsPlusServices(this IServiceCollection services, string dataDirectory)
    {
        services.AddSingleton(serviceProvider => new LibraryPlaytime(serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(serviceProvider => new WishlistWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<ILiveAccounts>(),
            serviceProvider.GetRequiredService<IAccountRepository>(),
            new JsonStateFile<Dictionary<string, Dictionary<uint, int>>>(
                Path.Combine(dataDirectory, "wishlist-discounts.json"), Log.ForContext<WishlistWatcher>()),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<WishlistWatcher>()));
        services.AddSingleton(serviceProvider => new NewsWatcher(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<ILiveAccounts>(),
            serviceProvider.GetRequiredService<IAccountRepository>(),
            serviceProvider.GetRequiredService<LibraryPlaytime>(),
            new JsonStateFile<Dictionary<uint, AppNews>>(Path.Combine(dataDirectory, "news-cache.json"), Log.ForContext<NewsWatcher>()),
            serviceProvider.GetRequiredService<TimeProvider>(),
            Log.ForContext<NewsWatcher>()));
        services.AddSingleton(serviceProvider => new HealthTimeline(
            new JsonStateFile<Dictionary<string, AccountTimeline>>(
                Path.Combine(dataDirectory, "health-timeline.json"), Log.ForContext<HealthTimeline>()),
            serviceProvider.GetRequiredService<TimeProvider>()));
        return services;
    }

    [ExcludeFromCodeCoverage(Justification = "Starts the timer loops; each loop's tick is tested on its own.")]
    public static void StartInsightsPlus(
        this IServiceProvider services,
        PresenceManager manager,
        IAccountRepository accounts,
        CancellationToken stopping)
    {
        _ = services.GetRequiredService<WishlistWatcher>().RunAsync(stopping);
        _ = services.GetRequiredService<NewsWatcher>().RunAsync(stopping);
        _ = services.GetRequiredService<HealthTimeline>().RunAsync(
            () => accounts.GetAll().Select(account => (
                account.Username,
                HealthTimeline.StateOf(manager.GetStatus(account.Username).Status, manager.IsRunning(account.Username)))),
            stopping);
    }

    public static void MapInsightsPlusEndpoints(this WebApplication app)
    {
        RouteGroupBuilder account = app.MapGroup("/api/accounts/{username}");

        // Role: Visitor-scoped — the account's wishlist and store prices, nothing sensitive.
        account.MapGet("/wishlist", (
            [AsParameters] LiveAccountRoute route,
            WishlistWatcher wishlist,
            CancellationToken cancellationToken) =>
            route.Repository.Find(route.Username) is { } record && wishlist.Report(record.Username) is { } report
                ? Task.FromResult(Results.Ok(report))
                : InsightsEndpoints.WithLiveAccountAsync(route, async live =>
                    !wishlist.SweptRecently(live.Username)
                    && await wishlist.SweepAsync(live, cancellationToken).ConfigureAwait(false) is { } fresh
                        ? Results.Ok(fresh)
                        : InsightsEndpoints.SteamDidNotAnswer("the wishlist")))
            .RequireRole(Role.Visitor);

        // Role: Visitor-scoped — games and hours.
        account.MapGet("/playtime", ([AsParameters] LiveAccountRoute route, LibraryPlaytime playtime) =>
            route.Repository.Find(route.Username) is { } record
                && route.Accounts.FindLive(record.Username) is null
                && playtime.Cached(record.Username) is { } cached
                ? Task.FromResult(Results.Ok(cached))
                : InsightsEndpoints.WithLiveAccountAsync(route, async live =>
                    await playtime.ReadAsync(live).ConfigureAwait(false) is { } report
                        ? Results.Ok(report)
                        : InsightsEndpoints.SteamDidNotAnswer("the library")))
            .RequireRole(Role.Visitor);

        // Role: Operator — shows the token expiry and the last error, which visitors must not see.
        account.MapGet("/health", (
            string username,
            IAccountRepository repository,
            PresenceManager manager,
            HealthTimeline timeline,
            WishlistWatcher wishlist,
            LibraryPlaytime playtime,
            TimeProvider clock) =>
            repository.Find(username) is { } record
                ? Results.Ok(AccountHealthReport.Of(
                    manager.GetSnapshot(record),
                    timeline.Segments(record.Username),
                    AccountHealthReport.LastClaimOf(manager.GetRecentEvents(EventsScanned), record.Username),
                    AccountHealthReport.Latest(wishlist.Report(record.Username)?.ReadAt, playtime.Cached(record.Username)?.ReadAt),
                    clock.GetUtcNow() - HealthTimeline.Window))
                : Results.NotFound())
            .RequireRole(Role.Operator);

        // Role: Visitor — patch notes are public game data, not tied to an account.
        app.MapGet("/api/news", (NewsWatcher news) => Results.Ok(news.Headlines())).RequireRole(Role.Visitor);

        // Role: Visitor — patch notes are public game data, not tied to an account.
        app.MapGet("/api/news/{appId}", (uint appId, NewsWatcher news) =>
            news.Find(appId) is { } appNews
                ? Results.Ok(appNews)
                : Results.NotFound(new { error = "no news read for this game yet" }))
            .RequireRole(Role.Visitor);
    }
}
