using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Presence.Notifications;
using Presence.Security;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The phone fan-out: each device gets what its user may see now and what its
/// preset asks for, as title and account only, and gone devices are dropped.
/// </summary>
public sealed class PushNotifierTests : IDisposable
{
    private const string AdminEndpoint = "https://fcm.googleapis.com/fcm/send/admin-device";
    private const string VisitorEndpoint = "https://web.push.apple.com/visitor-device";

    private static readonly NotificationDraft AliceLoggedOff = new("alice", "Logged off", "Steam ended the session.", NotificationFeed.Warning);
    private static readonly NotificationDraft BobLoggedOff = new("bob", "Logged off", "Steam ended the session.", NotificationFeed.Warning);
    private static readonly NotificationDraft AliceNewSignIn = new("alice", "New sign-in", "A new device signed in.", NotificationFeed.Warning);
    private static readonly NotificationDraft AliceUnlock = new("alice", "Achievement unlocked", "Secret code ABCD-1234", NotificationFeed.Info);

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-push-send-").FullName;
    private readonly ManualClock _clock = new();
    private readonly PushRecorder _recorder = new();
    private readonly Dictionary<string, (ECDiffieHellman Key, byte[] Auth)> _devices = [];
    private readonly UserStore _users;
    private readonly PushSubscriptionStore _subscriptions;
    private readonly VapidKeys _keys;
    private readonly HttpClient _http;
    private readonly PushNotifier _notifier;

    public PushNotifierTests()
    {
        SecretCipher cipher = new("test-key", Logger.None);
        _users = new UserStore(Path.Combine(_directory, "users.json"), _clock, Logger.None);
        _subscriptions = new PushSubscriptionStore(Path.Combine(_directory, "push-subscriptions.json"), cipher, _clock, Logger.None);
        _keys = new VapidKeys(Path.Combine(_directory, "vapid.json"), cipher, Logger.None);
        _http = new HttpClient(_recorder);
        _notifier = new PushNotifier(_subscriptions, _keys, _users, _http, _clock, Logger.None);
    }

    public void Dispose()
    {
        _http.Dispose();
        _recorder.Dispose();
        _keys.Dispose();
        foreach ((ECDiffieHellman key, _) in _devices.Values)
        {
            key.Dispose();
        }

        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(nameof(PushPreset.Important), NotificationFeed.Error, "Logon failed", true)]
    [InlineData(nameof(PushPreset.Important), NotificationFeed.Warning, "Login expires soon", true)]
    [InlineData(nameof(PushPreset.Important), NotificationFeed.Success, "Goal reached · Portal 2", true)]
    [InlineData(nameof(PushPreset.Important), NotificationFeed.Success, "Free game added", false)]
    [InlineData(nameof(PushPreset.Important), NotificationFeed.Info, "Achievement unlocked", false)]
    [InlineData(nameof(PushPreset.Everything), NotificationFeed.Info, "Achievement unlocked", true)]
    [InlineData(nameof(PushPreset.Off), NotificationFeed.Error, "Logon failed", false)]
    public void Wants_FollowsThePreset(string preset, string level, string title, bool expected)
    {
        Assert.Equal(expected, PushNotifier.Wants(Enum.Parse<PushPreset>(preset), new NotificationDraft("alice", title, string.Empty, level)));
    }

    [Fact]
    public async Task SendAsync_GivesAVisitorOnlyTheirAccountsAndNothingSensitive()
    {
        Subscribe(Role.Visitor, VisitorEndpoint, "alice");

        await _notifier.SendAsync([BobLoggedOff, AliceNewSignIn, AliceLoggedOff]);

        PushPayload payload = Assert.Single(PayloadsTo(VisitorEndpoint));
        Assert.Equal(new PushPayload("Logged off", "alice", "/accounts/alice?tab=health"), payload);
    }

    [Fact]
    public async Task SendAsync_SendsOneMessagePerBatchWithTitleAndAccountOnly()
    {
        Subscribe(Role.Admin, AdminEndpoint, preset: PushPreset.Everything);

        await _notifier.SendAsync([AliceUnlock, BobLoggedOff, AliceNewSignIn]);

        RecordedPush push = Assert.Single(_recorder.Sent);
        string json = Decrypt(push);
        Assert.Equal(new PushPayload("Achievement unlocked", "alice · +2 more", "/accounts/alice?tab=achievements"), Parse(json));
        Assert.DoesNotContain("ABCD", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_ANotificationAboutNoAccount_OpensTheDashboard()
    {
        Subscribe(Role.Admin, AdminEndpoint, preset: PushPreset.Everything);

        await _notifier.SendAsync([new NotificationDraft(null, "Free game found", "Portal is free.", NotificationFeed.Info)]);

        Assert.Equal(new PushPayload("Free game found", "Presence", "/"), Assert.Single(PayloadsTo(AdminEndpoint)));
    }

    [Theory]
    [InlineData(nameof(PushPreset.Off))]
    [InlineData(nameof(PushPreset.Important))]
    public async Task SendAsync_WhatThePresetLeavesOut_SendsNothing(string preset)
    {
        Subscribe(Role.Admin, AdminEndpoint, preset: Enum.Parse<PushPreset>(preset));

        await _notifier.SendAsync([AliceUnlock]);

        Assert.Empty(_recorder.Sent);
    }

    [Fact]
    public async Task SendAsync_PostsAnEncryptedVapidSignedMessage()
    {
        Subscribe(Role.Admin, AdminEndpoint);

        await _notifier.SendAsync([AliceLoggedOff]);

        RecordedPush push = Assert.Single(_recorder.Sent);
        Assert.Equal(new Uri(AdminEndpoint), push.Uri);
        Assert.Equal("86400", push.Headers["TTL"]);
        Assert.Equal("aes128gcm", push.Headers["Content-Encoding"]);
        Assert.Equal("application/octet-stream", push.Headers["Content-Type"]);
        Assert.StartsWith("vapid t=", push.Headers["Authorization"], StringComparison.Ordinal);
        Assert.EndsWith($", k={_keys.PublicKey}", push.Headers["Authorization"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 0)]
    [InlineData(HttpStatusCode.Gone, 0)]
    [InlineData(HttpStatusCode.InternalServerError, 1)]
    [InlineData(HttpStatusCode.TooManyRequests, 1)]
    public async Task SendAsync_DropsOnlyADeviceThePushServiceNoLongerKnows(HttpStatusCode status, int left)
    {
        Subscribe(Role.Admin, AdminEndpoint);
        _recorder.Status = status;

        await _notifier.SendAsync([AliceLoggedOff]);

        Assert.Equal(left, _subscriptions.GetAll().Count);
    }

    [Fact]
    public async Task SendTestAsync_WhenTheServiceIsUnreachable_IsFailedAndKeepsTheDevice()
    {
        PushSubscription device = Subscribe(Role.Admin, AdminEndpoint);
        _recorder.Unreachable = true;

        PushDelivery delivery = await _notifier.SendTestAsync(device);

        Assert.Equal(PushDelivery.Failed, delivery);
        Assert.Single(_subscriptions.GetAll());
    }

    [Fact]
    public async Task SendAsync_ForADeletedUser_DropsTheDeviceWithoutPosting()
    {
        PushSubscription device = Subscribe(Role.Operator, AdminEndpoint);
        _users.Delete(device.UserId);

        await _notifier.SendAsync([AliceLoggedOff]);

        Assert.Empty(_recorder.Sent);
        Assert.Empty(_subscriptions.GetAll());
    }

    [Fact]
    public async Task DiscordNotifierSendAsync_AlsoPushesToThePhones()
    {
        Subscribe(Role.Admin, AdminEndpoint);
        DiscordNotifier discord = NotifierWithPush();

        await discord.SendAsync([new DiscordNotifier.Embed("Logged off", "Steam ended the session.", DiscordNotifier.Orange, Username: "alice")]);

        Assert.Equal(new PushPayload("Logged off", "alice", "/accounts/alice?tab=health"), Assert.Single(PayloadsTo(AdminEndpoint)));
    }

    [Fact]
    public async Task DiscordNotifierNotifyBatch_PushesTheFeedSummaryOnly()
    {
        Subscribe(Role.Admin, AdminEndpoint, preset: PushPreset.Everything);
        DiscordNotifier discord = NotifierWithPush();

        Task delivery = discord.NotifyInBackground(
            [new DiscordNotifier.Embed("Roster alice", "", DiscordNotifier.Gray), new DiscordNotifier.Embed("Roster bob", "", DiscordNotifier.Gray)],
            new DiscordNotifier.Embed("Daily recap", "", DiscordNotifier.Gray));
        await delivery.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Daily recap", Assert.Single(PayloadsTo(AdminEndpoint)).Title);
    }

    private DiscordNotifier NotifierWithPush() =>
        new(
            new WebhookStore(Path.Combine(_directory, "webhooks.json"), new SecretCipher("test-key", Logger.None), _clock, Logger.None),
            new NotificationFeed(Path.Combine(_directory, "notifications.json"), _clock, Logger.None),
            _http,
            _clock,
            Logger.None)
        {
            Push = _notifier,
        };

    private PushSubscription Subscribe(Role role, string endpoint, string? account = null, PushPreset preset = PushPreset.Important)
    {
        (_, UserRecord? user) = _users.Add(
            $"{role}-{_users.GetAll().Count + 1}", ApiHost.PasswordHash, role, account is null ? [] : [account], mustChangePassword: false);
        var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] auth = RandomNumberGenerator.GetBytes(WebPush.AuthSecretLength);
        _devices[endpoint] = (key, auth);

        PushSubscription added = _subscriptions.Add(
            user?.Id ?? throw new InvalidOperationException("no user"),
            endpoint,
            Base64Url.EncodeToString(WebPush.PublicKeyOf(key)),
            Base64Url.EncodeToString(auth)).Subscription ?? throw new InvalidOperationException("no subscription");
        _subscriptions.SetPreset(added.UserId, added.Id, preset);
        return added with { Preset = preset };
    }

    private IEnumerable<PushPayload> PayloadsTo(string endpoint) =>
        _recorder.Sent.Where(push => push.Uri == new Uri(endpoint)).Select(push => Parse(Decrypt(push)));

    private string Decrypt(RecordedPush push)
    {
        (ECDiffieHellman key, byte[] auth) = _devices[push.Uri.AbsoluteUri];
        return Encoding.UTF8.GetString(PushReceiver.Decrypt(push.Body, key, auth));
    }

    private static PushPayload Parse(string json) =>
        JsonSerializer.Deserialize<PushPayload>(json, JsonSerializerOptions.Web) ?? throw new InvalidOperationException("empty payload");
}

internal sealed record RecordedPush(Uri Uri, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>A push service: records each message with its bytes, answers <see cref="Status"/>.</summary>
internal sealed class PushRecorder : HttpMessageHandler
{
    private readonly TaskCompletionSource _firstSend = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public HttpStatusCode Status { get; set; } = HttpStatusCode.Created;

    public bool Unreachable { get; set; }

    public ConcurrentQueue<RecordedPush> Sent { get; } = new();

    public Task FirstSend => _firstSend.Task;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable)
        {
            throw new HttpRequestException("unreachable");
        }

        byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, IEnumerable<string> values) in request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>()))
        {
            headers[name] = string.Join(',', values);
        }

        Sent.Enqueue(new RecordedPush(request.RequestUri ?? throw new InvalidOperationException("no URI"), headers, body));
        _firstSend.TrySetResult();
        return new HttpResponseMessage(Status);
    }
}
