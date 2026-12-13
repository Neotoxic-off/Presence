using Presence.Steam.Activity;
using SteamKit2;
using SteamKit2.Internal;

namespace Presence.Tests;

/// <summary>One logged-on account's activity side, answering keys from <see cref="Replies"/>.</summary>
internal sealed class FakeAccountActivity(string username = "alice") : IAccountActivity
{
    public string Username { get; } = username;

    public bool FarmingCards { get; set; }

    public Queue<KeyReply> Replies { get; } = new();

    public List<string> SentKeys { get; } = [];

    /// <summary>Awaited before each key is answered, so a test can hold a request open.</summary>
    public Func<Task>? Gate { get; set; }

    public PendingCounts? Pending { get; set; }

    public List<TimeSpan> PendingReads { get; } = [];

    public List<(string Level, string Message)> Events { get; } = [];

    public List<(string Title, string Description, uint Color, IReadOnlyList<(string Name, string Value)>? Fields)> Notifications { get; } = [];

    public List<string?> NotificationUrls { get; } = [];

    /// <summary>What <see cref="ReadNoticesAsync"/> answers; null = Steam did not answer.</summary>
    public IReadOnlyList<SteamNotice>? Notices { get; set; } = [];

    public static KeyReply Activated(params string[] games)
    {
        CStore_RegisterCDKey_Response body = new() { purchase_receipt_info = new CStore_PurchaseReceiptInfo() };
        body.purchase_receipt_info.line_items.AddRange(games.Select(game => new CStore_PurchaseReceiptInfo.LineItem { line_item_description = game }));
        return new KeyReply(EResult.OK, body);
    }

    public static KeyReply Failed(EPurchaseResultDetail detail) =>
        new(EResult.Fail, new CStore_RegisterCDKey_Response { purchase_result_details = (int)detail });

    public async Task<KeyReply> RegisterKeyAsync(string key)
    {
        SentKeys.Add(key);

        if (Gate is { } gate)
        {
            await gate();
        }

        return Replies.Count > 0 ? Replies.Dequeue() : Activated();
    }

    public Task<PendingCounts?> PendingAsync(TimeSpan maxAge)
    {
        PendingReads.Add(maxAge);
        return Task.FromResult(Pending);
    }

    public void AddEvent(string level, string message) => Events.Add((level, message));

    public Task<IReadOnlyList<SteamNotice>?> ReadNoticesAsync() => Task.FromResult(Notices);

    public void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null)
    {
        Notifications.Add((title, description, color, fields));
        NotificationUrls.Add(titleUrl);
    }
}

internal sealed class FakeAccountActivities : IAccountActivities
{
    public Dictionary<string, IAccountActivity> Live { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> RunningUsernames => [.. Live.Keys];

    public IAccountActivity? FindActivity(string username) => Live.GetValueOrDefault(username);
}
