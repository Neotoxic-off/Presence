using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization;
using Presence.Notifications;

namespace Presence.Steam.Activity;

[JsonConverter(typeof(JsonStringEnumConverter<KeyRedeemStatus>))]
internal enum KeyRedeemStatus
{
    [JsonStringEnumMemberName("done")]
    Done,

    /// <summary>Another request is activating keys on this account.</summary>
    [JsonStringEnumMemberName("busy")]
    Busy,

    /// <summary>Too many failed keys lately: nothing was sent.</summary>
    [JsonStringEnumMemberName("cooling-down")]
    CoolingDown,
}

/// <summary>One redeem request: a result per key, and the end of the cooldown it tripped, if any.</summary>
internal sealed record KeyRedeemReport(KeyRedeemStatus Status, IReadOnlyList<KeyResult> Results, DateTimeOffset? CooldownUntil);

/// <summary>
/// Activates keys one at a time on an account and guards it the way Steam
/// would not: Steam locks an account out of activations after too many bad
/// keys, so <see cref="MaxConsecutiveFailures"/> failed keys in a row (or one
/// rate-limit answer) stop the request and pause the account for
/// <see cref="Cooldown"/>. Keys are never logged or kept, only their masked form.
/// </summary>
internal sealed class KeyRedeemer(TimeProvider clock)
{
    public const int MaxConsecutiveFailures = 3;
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(1);
    private const int MaxListedItems = 15;

    // shortcut: kept in memory, so a restart forgets the failure count and the cooldown; persist it if restarts become frequent.
    private readonly ConcurrentDictionary<string, KeyGuard> _guards = new(StringComparer.OrdinalIgnoreCase);

    public async Task<KeyRedeemReport> RedeemAsync(IAccountActivity account, IReadOnlyList<string> keys)
    {
        KeyGuard guard = _guards.GetOrAdd(account.Username, static _ => new KeyGuard());

        lock (guard.Gate)
        {
            if (guard.Busy)
            {
                return new KeyRedeemReport(KeyRedeemStatus.Busy, [], null);
            }

            if (clock.GetUtcNow() < guard.CooldownUntil)
            {
                return new KeyRedeemReport(KeyRedeemStatus.CoolingDown, [], guard.CooldownUntil);
            }

            guard.Busy = true;
        }

        List<KeyResult> results;

        try
        {
            results = await RedeemEachAsync(account, keys, guard).ConfigureAwait(false);
        }
        finally
        {
            lock (guard.Gate)
            {
                guard.Busy = false;
            }
        }

        DateTimeOffset? cooldownUntil = CooldownOf(guard);
        Report(account, results, cooldownUntil);
        return new KeyRedeemReport(KeyRedeemStatus.Done, results, cooldownUntil);
    }

    private async Task<List<KeyResult>> RedeemEachAsync(IAccountActivity account, IReadOnlyList<string> keys, KeyGuard guard)
    {
        List<KeyResult> results = [];
        bool stopped = false;

        foreach (string key in keys)
        {
            if (stopped)
            {
                results.Add(new KeyResult(CdKeys.Mask(key), KeyOutcome.Skipped, [], null));
                continue;
            }

            KeyReply reply = await account.RegisterKeyAsync(key).ConfigureAwait(false);
            KeyResult result = KeyOutcomes.ResultOf(CdKeys.Mask(key), reply);
            results.Add(result);
            stopped = Record(guard, result.Outcome);
        }

        return results;
    }

    /// <summary>Counts the outcome; true when it trips the cap and the rest must not be sent.</summary>
    private bool Record(KeyGuard guard, KeyOutcome outcome)
    {
        lock (guard.Gate)
        {
            if (outcome == KeyOutcome.Activated)
            {
                guard.Failures = 0;
                return false;
            }

            guard.Failures++;

            if (outcome != KeyOutcome.RateLimited && guard.Failures < MaxConsecutiveFailures)
            {
                return false;
            }

            guard.Failures = 0;
            guard.CooldownUntil = clock.GetUtcNow() + Cooldown;
            return true;
        }
    }

    private DateTimeOffset? CooldownOf(KeyGuard guard)
    {
        lock (guard.Gate)
        {
            return clock.GetUtcNow() < guard.CooldownUntil ? guard.CooldownUntil : null;
        }
    }

    private static void Report(IAccountActivity account, List<KeyResult> results, DateTimeOffset? cooldownUntil)
    {
        foreach (KeyResult result in results.Where(result => result.Outcome != KeyOutcome.Skipped))
        {
            string level = result.Outcome == KeyOutcome.Activated ? NotificationFeed.Success : NotificationFeed.Warning;
            account.AddEvent(level, $"Key {result.Key}: {KeyOutcomes.Describe(result.Outcome)}");
        }

        if (cooldownUntil is { } until)
        {
            account.AddEvent(
                NotificationFeed.Warning,
                $"Key activation paused until {until.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC after too many failed keys");
        }

        List<KeyResult> activated = [.. results.Where(result => result.Outcome == KeyOutcome.Activated)];

        if (activated.Count == 0)
        {
            return;
        }

        string[] items = [.. activated.SelectMany(result => result.Items).Distinct(StringComparer.Ordinal)];
        string listed = string.Join("\n", items.Take(MaxListedItems))
            + (items.Length > MaxListedItems ? $"\n+{items.Length - MaxListedItems} more" : string.Empty);

        account.Notify(
            activated.Count == 1 ? "Key activated" : "Keys activated",
            activated.Count == 1 ? "1 key activated on Steam." : $"{activated.Count} keys activated on Steam.",
            DiscordNotifier.Green,
            items.Length > 0 ? [("Games", listed)] : null);
    }

    private sealed class KeyGuard
    {
        public Lock Gate { get; } = new();

        public bool Busy { get; set; }

        public int Failures { get; set; }

        public DateTimeOffset CooldownUntil { get; set; } = DateTimeOffset.MinValue;
    }
}
