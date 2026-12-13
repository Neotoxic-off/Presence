using System.Diagnostics.CodeAnalysis;
using Presence.Notifications;
using Presence.Steam.Insights;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;
using GetNotificationsRequest = SteamKit2.WebUI.Internal.CSteamNotification_GetSteamNotifications_Request;
using GetNotificationsResponse = SteamKit2.WebUI.Internal.CSteamNotification_GetSteamNotifications_Response;
using SteamNotification = SteamKit2.WebUI.Internal.SteamNotification;

namespace Presence.Steam.Activity;

/// <summary>What the activity side needs from the worker that owns the session.</summary>
internal interface IActivityHost
{
    ILiveAccount Account { get; }

    /// <summary>The account opted in to see the text of a private message in its ping.</summary>
    bool IncludeMessageText { get; }

    IReadOnlyList<CardDropGame>? CardDrops { get; }

    /// <summary>Re-reads the badges at once while farming; the games whose drops went down.</summary>
    Task<IReadOnlyList<uint>> RefreshCardDropsAsync();
}

/// <summary>
/// Listens to one account's Steam session for what happens to it: new items
/// (card drops while farming), pending gifts and invites, and private
/// messages; and activates keys. Never acknowledges a message.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "SteamKit2 callbacks and unified messages of a live Steam CM session, which tests cannot open; "
    + "its decisions live in KeyRedeemer, KeyOutcomes, PendingCounts, CardDropAlerts, MessagePings and SteamBellWatcher, which are tested.")]
internal sealed class AccountActivity : IAccountActivity
{
    private readonly IActivityHost _host;
    private readonly ILogger _logger;
    private readonly Store _store;
    private readonly SteamNotification _notifications;
    private readonly TimeProvider _clock;
    private readonly MessagePings _pings;
    private readonly CardDropAlerts _drops;
    private volatile PendingSnapshot? _pending;
    private uint _newItems;
    private int _refreshingDrops;

    public AccountActivity(SteamClient client, CallbackManager callbacks, IActivityHost host, TimeProvider clock, ILogger logger)
    {
        SteamUnifiedMessages unified = client.GetHandler<SteamUnifiedMessages>()
            ?? throw new InvalidOperationException("SteamKit2 client has no unified-messages handler");
        _host = host;
        _clock = clock;
        _pings = new MessagePings(clock);
        _logger = logger;
        _store = unified.CreateService<Store>();
        _notifications = unified.CreateService<SteamNotification>();
        _drops = new CardDropAlerts(wait => Task.Delay(wait), NotifyDrops);

        client.AddHandler(new ItemAnnouncementHandler());
        callbacks.Subscribe<SteamUser.LoggedOnCallback>(_ => OnLoggedOn());
        callbacks.Subscribe<ItemAnnouncementHandler.NewItemsCallback>(OnNewItems);
        callbacks.SubscribeServiceNotification<SteamNotificationClient, CSteamNotification_NotificationsReceived_Notification>(
            notification => _pending = _pending is { } pending ? pending with { Counts = pending.Counts.With(notification.Body) } : null);
        callbacks.SubscribeServiceNotification<FriendMessagesClient, CFriendMessages_IncomingMessage_Notification>(
            notification => Ping(new IncomingChat(
                notification.Body.steamid_friend,
                (EChatEntryType)notification.Body.chat_entry_type,
                notification.Body.local_echo,
                notification.Body.message_no_bbcode is { Length: > 0 } plain ? plain : notification.Body.message)));
        // Without the new-chat logon mode Steam still delivers the legacy message; the per-conversation limit drops a duplicate.
        callbacks.Subscribe<SteamFriends.FriendMsgCallback>(
            callback => Ping(new IncomingChat(callback.Sender.ConvertToUInt64(), callback.EntryType, LocalEcho: false, callback.Message ?? string.Empty)));
    }

    public string Username => _host.Account.Username;

    public bool FarmingCards => _host.CardDrops is { Count: > 0 };

    public void AddEvent(string level, string message) => _host.Account.AddEvent(level, message);

    public void Notify(
        string title,
        string description,
        uint color,
        IReadOnlyList<(string Name, string Value)>? fields = null,
        string? titleUrl = null) =>
        _host.Account.Notify(title, description, color, fields, titleUrl);

    public async Task<KeyReply> RegisterKeyAsync(string key)
    {
        try
        {
            SteamUnifiedMessages.ServiceMethodResponse<CStore_RegisterCDKey_Response> response =
                await _store.RegisterCDKey(new CStore_RegisterCDKey_Request { activation_code = key, is_request_from_client = true });
            return new KeyReply(response.Result, response.Body);
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            // Never log the key itself.
            _logger.Debug("Steam did not answer a key activation: {Error}", exception.GetType().Name);
            return new KeyReply(EResult.Timeout, null);
        }
    }

    public async Task<PendingCounts?> PendingAsync(TimeSpan maxAge)
    {
        if (_pending is not { } cached || _clock.GetUtcNow() - cached.ReadAt >= maxAge)
        {
            await ReadNoticesAsync().ConfigureAwait(false);
        }

        return _pending?.Counts;
    }

    public async Task<IReadOnlyList<SteamNotice>?> ReadNoticesAsync()
    {
        try
        {
            // A read only: Steam marks notifications read through another call, never made here.
            SteamUnifiedMessages.ServiceMethodResponse<GetNotificationsResponse> response =
                await _notifications.GetSteamNotifications(new GetNotificationsRequest { include_confirmation_count = true });

            if (response.Result != EResult.OK)
            {
                return null;
            }

            _pending = new PendingSnapshot(PendingCounts.From(response.Body), _clock.GetUtcNow());
            return [.. response.Body.notifications.Select(notification => new SteamNotice(notification.notification_id, notification.notification_type))];
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            _logger.Debug(exception, "Steam did not answer the notification list");
            return null;
        }
    }

    private void OnLoggedOn()
    {
        _pending = null;
        _newItems = 0;
    }

    /// <summary>The unseen-items count went up: while farming, re-read the badges now instead of at the next check.</summary>
    private void OnNewItems(ItemAnnouncementHandler.NewItemsCallback callback)
    {
        uint previous = _newItems;
        _newItems = callback.Count;

        if (callback.Count <= previous || _host.CardDrops is null || Interlocked.Exchange(ref _refreshingDrops, 1) == 1)
        {
            return;
        }

        // Off the callback thread: the badges read may await Steam jobs this thread completes.
        Task.Run(RefreshDropsAsync).LogFailure(_logger, "Card drop check failed");
    }

    private async Task RefreshDropsAsync()
    {
        try
        {
            IReadOnlyList<uint> dropped = await _host.RefreshCardDropsAsync().ConfigureAwait(false);
            _drops.Add(dropped).LogFailure(_logger, "Card drop notification failed");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshingDrops, 0);
        }
    }

    private void NotifyDrops(IReadOnlyList<uint> apps)
    {
        (string title, string description, IReadOnlyList<(string Name, string Value)> fields) = CardDropAlerts.Describe(
            [.. apps.Select(_host.Account.NameOf)],
            _host.CardDrops?.Sum(game => game.DropsRemaining) ?? 0);
        _host.Account.Notify(title, description, DiscordNotifier.Green, fields);
    }

    private void Ping(IncomingChat chat)
    {
        if (_pings.Accept(chat, _host.IncludeMessageText) is not { } ping)
        {
            return;
        }

        string friend = _host.Account.PersonaNameOf(ping.FriendId) ?? "a friend";
        _host.Account.Notify(MessagePing.Title, MessagePing.Description(_host.Account.Username, friend), DiscordNotifier.Pink, ping.Fields);
    }

    private sealed record PendingSnapshot(PendingCounts Counts, DateTimeOffset ReadAt);
}
