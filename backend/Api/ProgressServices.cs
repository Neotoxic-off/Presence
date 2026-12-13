using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Steam.Progress;
using Serilog;

namespace Presence.Api;

internal static class ProgressServices
{
    /// <summary>Level and badges, family watch, discovery queue, privacy and player counts.</summary>
    public static IServiceCollection AddProgressServices(this IServiceCollection services, string dataDirectory)
    {
        AccountIdStore StoreAt(string fileName) =>
            new(Path.Combine(dataDirectory, fileName), Log.ForContext<ProgressWatcher>());

        services.AddSingleton<IProgressAccounts>(
            serviceProvider => serviceProvider.GetRequiredService<PresenceManager>());
        services.AddSingleton(serviceProvider => new ProgressReader(serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(serviceProvider => new PlayerCounts(
            serviceProvider.GetRequiredService<IProgressAccounts>(),
            serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(serviceProvider => new DiscoveryQueue(
            StoreAt("discovery-queue.json"),
            serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(serviceProvider => new ProgressWatcher(
            serviceProvider.GetRequiredService<IProgressAccounts>(),
            new ProgressChecks(
                new FamilyHolds(serviceProvider.GetRequiredService<TimeProvider>()),
                new FamilyChangeLog(StoreAt("family-changelog.json")),
                new LevelUps(StoreAt("steam-levels.json")),
                serviceProvider.GetRequiredService<DiscoveryQueue>()),
            serviceProvider.GetRequiredService<TimeProvider>()));
        return services;
    }
}
