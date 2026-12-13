namespace Presence.Steam.Activity;

/// <summary>One unread Steam notification: its id and type only, never its body.</summary>
internal sealed record SteamNotice(ulong Id, int Type);

/// <summary>
/// What the key redeemer, the pending-items read and the Steam bell need from
/// one logged-on account: two Steam calls, plus its activity log and notifications.
/// </summary>
internal interface IAccountActivity
{
    string Username { get; }

    /// <summary>Card farming with drops left: new items are card drops, which have their own batched ping.</summary>
    bool FarmingCards { get; }

    /// <summary>Activates one key; a Steam call that does not answer gives <see cref="SteamKit2.EResult.Timeout"/> and no body.</summary>
    Task<KeyReply> RegisterKeyAsync(string key);

    /// <summary>The counts read at most <paramref name="maxAge"/> ago, else read again; null when Steam never answered.</summary>
    Task<PendingCounts?> PendingAsync(TimeSpan maxAge);

    /// <summary>Reads the unread Steam notifications (and refreshes the counts) without marking them read; null when Steam does not answer.</summary>
    Task<IReadOnlyList<SteamNotice>?> ReadNoticesAsync();

    void AddEvent(string level, string message);

    void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null);
}

/// <summary>The accounts with a live worker and their activity side.</summary>
internal interface IAccountActivities
{
    IReadOnlyList<string> RunningUsernames { get; }

    /// <summary>The account's live activity, null when it is stopped or not logged on.</summary>
    IAccountActivity? FindActivity(string username);
}
