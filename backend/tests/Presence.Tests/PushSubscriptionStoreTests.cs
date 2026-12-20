using System.Buffers.Text;
using System.Security.Cryptography;
using Presence.Notifications;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The phone subscriptions: checked, capped per user, own-only, encrypted at rest.</summary>
public sealed class PushSubscriptionStoreTests : IDisposable
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/device-token";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-push-").FullName;
    private readonly SecretCipher _cipher = new("test-key", Logger.None);
    private readonly ManualClock _clock = new();

    private string PathOfFile => Path.Combine(_directory, "push-subscriptions.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=abc", true)]
    [InlineData("https://web.push.apple.com/abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]
    [InlineData("https://user:pass@fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://push.apple.com/abc", false)]
    [InlineData("https://evil.example/web.push.apple.com", false)]
    [InlineData("https://web.push.apple.com.evil.example/abc", false)]
    [InlineData("https://127.0.0.1/abc", false)]
    [InlineData("not a url", false)]
    public void EndpointOf_AllowsOnlyHttpsOnAKnownPushService(string endpoint, bool allowed)
    {
        Assert.Equal(allowed, PushSubscriptionRules.EndpointOf(endpoint) is not null);
    }

    [Fact]
    public void EndpointOf_AnOverlongEndpoint_IsRefused()
    {
        Assert.Null(PushSubscriptionRules.EndpointOf($"https://fcm.googleapis.com/{new string('a', PushSubscriptionRules.MaxEndpointLength)}"));
    }

    [Fact]
    public void Problem_WithKeysThatAreNotASubscriptionsKeys_IsTheKeysError()
    {
        (string p256dh, string auth) = NewKeys();

        Assert.Null(PushSubscriptionRules.Problem(Endpoint, p256dh, auth));
        Assert.Equal(PushSubscriptionRules.KeysError, PushSubscriptionRules.Problem(Endpoint, auth, auth));
        Assert.Equal(PushSubscriptionRules.KeysError, PushSubscriptionRules.Problem(Endpoint, p256dh, p256dh));
        Assert.Equal(PushSubscriptionRules.EndpointError, PushSubscriptionRules.Problem("https://example.com/x", p256dh, auth));
    }

    [Fact]
    public void Add_StoresWithTheImportantPresetAndEncryptsTheDeviceCredentials()
    {
        (string p256dh, string auth) = NewKeys();
        PushSubscriptionStore store = NewStore();

        (PushChange change, PushSubscription? added) = store.Add("user-1", Endpoint, p256dh, auth);

        string onDisk = File.ReadAllText(PathOfFile);
        Assert.Equal(PushChange.Done, change);
        Assert.Equal(PushPreset.Important, added?.Preset);
        Assert.Equal(_clock.GetUtcNow(), added?.CreatedAt);
        Assert.DoesNotContain("device-token", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain(p256dh, onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain(auth, onDisk, StringComparison.Ordinal);
        Assert.Equal(added, Assert.Single(NewStore().GetAll()));
    }

    [Fact]
    public void Add_TheSameEndpointAgain_UpdatesTheKeysAndKeepsTheIdAndPreset()
    {
        PushSubscriptionStore store = NewStore();
        (string p256dh, string auth) = NewKeys();
        PushSubscription first = Added(store, "user-1", Endpoint);
        store.SetPreset("user-1", first.Id, PushPreset.Everything);

        (_, PushSubscription? again) = store.Add("user-1", Endpoint, p256dh, auth);

        Assert.Equal(first with { P256dh = p256dh, Auth = auth, Preset = PushPreset.Everything }, again);
        Assert.Single(store.GetAll());
    }

    [Fact]
    public void Add_AnEndpointAnotherUserHad_MovesItToTheNewUser()
    {
        PushSubscriptionStore store = NewStore();
        Added(store, "user-1", Endpoint);

        PushSubscription moved = Added(store, "user-2", Endpoint);

        Assert.Empty(store.Of("user-1"));
        Assert.Equal([moved], store.Of("user-2"));
    }

    [Fact]
    public void Add_PastTheCapPerUser_IsTooMany()
    {
        PushSubscriptionStore store = NewStore();
        for (int index = 0; index < PushSubscriptionStore.MaxPerUser; index++)
        {
            Added(store, "user-1", $"{Endpoint}-{index}");
        }

        (string p256dh, string auth) = NewKeys();

        Assert.Equal(PushChange.TooMany, store.Add("user-1", $"{Endpoint}-new", p256dh, auth).Change);
        Assert.Equal(PushChange.Done, store.Add("user-2", $"{Endpoint}-new", p256dh, auth).Change);
    }

    [Fact]
    public void SetPresetAndRemove_OfAnotherUsersSubscription_AreNotFound()
    {
        PushSubscriptionStore store = NewStore();
        PushSubscription theirs = Added(store, "user-1", Endpoint);

        Assert.Equal(PushChange.NotFound, store.SetPreset("user-2", theirs.Id, PushPreset.Off).Change);
        Assert.Equal(PushChange.NotFound, store.Remove("user-2", theirs.Id));
        Assert.Equal([theirs], store.GetAll());
    }

    [Fact]
    public void Remove_OwnSubscription_DeletesItOnDisk()
    {
        PushSubscriptionStore store = NewStore();
        PushSubscription own = Added(store, "user-1", Endpoint);

        Assert.Equal(PushChange.Done, store.Remove("user-1", own.Id));
        Assert.Empty(NewStore().GetAll());
    }

    [Fact]
    public void RemoveUser_DeletesOnlyThatUsersSubscriptions()
    {
        PushSubscriptionStore store = NewStore();
        Added(store, "user-1", $"{Endpoint}-1");
        Added(store, "user-1", $"{Endpoint}-2");
        PushSubscription kept = Added(store, "user-2", $"{Endpoint}-3");

        store.RemoveUser("user-1");

        Assert.Equal([kept], NewStore().GetAll());
    }

    [Fact]
    public void Load_WithAnotherSecretsKey_DropsWhatItCannotRead()
    {
        Added(NewStore(), "user-1", Endpoint);

        PushSubscriptionStore reopened = new(PathOfFile, new SecretCipher("another-key", Logger.None), _clock, Logger.None);

        Assert.Empty(reopened.GetAll());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[null, {\"id\": null}]")]
    public void Load_AnUnreadableFile_StartsEmpty(string content)
    {
        File.WriteAllText(PathOfFile, content);

        Assert.Empty(NewStore().GetAll());
    }

    [Fact]
    public void Add_WhenTheFileCannotBeWritten_IsNotSavedAndKeepsTheList()
    {
        Directory.CreateDirectory(PathOfFile);
        (string p256dh, string auth) = NewKeys();

        Assert.Equal(PushChange.NotSaved, NewStore().Add("user-1", Endpoint, p256dh, auth).Change);
    }

    internal static (string P256dh, string Auth) NewKeys()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return (Base64Url.EncodeToString(WebPush.PublicKeyOf(key)), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)));
    }

    [Fact]
    public void KeepOnlySession_DropsTheUsersOtherAndUnknownSessionsOnly()
    {
        PushSubscriptionStore store = NewStore();
        PushSubscription kept = Added(store, "user-1", $"{Endpoint}-this", "session-a");
        Added(store, "user-1", $"{Endpoint}-other", "session-b");
        Added(store, "user-1", $"{Endpoint}-legacy", sessionId: null);
        PushSubscription otherUser = Added(store, "user-2", $"{Endpoint}-2", "session-b");

        store.KeepOnlySession("user-1", "session-a");

        Assert.Equal([kept, otherUser], NewStore().GetAll());
    }

    [Fact]
    public void KeepOnlySession_WithoutASession_DropsEveryDeviceOfTheUser()
    {
        PushSubscriptionStore store = NewStore();
        Added(store, "user-1", Endpoint, sessionId: null);

        store.KeepOnlySession("user-1", sessionId: null);

        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Add_TheSameEndpointFromANewSession_MovesItToThatSession()
    {
        PushSubscriptionStore store = NewStore();
        Added(store, "user-1", Endpoint, "session-a");

        PushSubscription again = Added(store, "user-1", Endpoint, "session-b");

        Assert.Equal("session-b", Assert.Single(store.GetAll()).SessionId);
        Assert.Equal("session-b", again.SessionId);
    }

    [Fact]
    public void Rebind_MovesTheDeviceToTheNewSessionAndKeepsItsPreset()
    {
        PushSubscriptionStore store = NewStore();
        PushSubscription added = Added(store, "user-1", Endpoint, "session-a");
        store.SetPreset("user-1", added.Id, PushPreset.Everything);

        PushChange change = store.Rebind("user-1", Endpoint, "session-b");

        Assert.Equal(PushChange.Done, change);
        Assert.Equal([added with { Preset = PushPreset.Everything, SessionId = "session-b" }], NewStore().GetAll());
    }

    [Theory]
    [InlineData("user-1", "https://fcm.googleapis.com/fcm/send/unknown")]
    [InlineData("user-2", Endpoint)]
    public void Rebind_AnEndpointTheUserHasNot_IsNotFoundAndAddsNothing(string userId, string endpoint)
    {
        PushSubscriptionStore store = NewStore();
        PushSubscription added = Added(store, "user-1", Endpoint, "session-a");

        PushChange change = store.Rebind(userId, endpoint, "session-b");

        Assert.Equal(PushChange.NotFound, change);
        Assert.Equal([added], store.GetAll());
    }

    [Fact]
    public void RemoveSession_DropsOnlyThatSessionOfThatUser()
    {
        PushSubscriptionStore store = NewStore();
        Added(store, "user-1", $"{Endpoint}-gone", "session-a");
        PushSubscription otherSession = Added(store, "user-1", $"{Endpoint}-kept", "session-b");
        PushSubscription otherUser = Added(store, "user-2", $"{Endpoint}-2", "session-a");

        store.RemoveSession("user-1", "session-a");

        Assert.Equal([otherSession, otherUser], NewStore().GetAll());
    }

    private static PushSubscription Added(PushSubscriptionStore store, string userId, string endpoint, string? sessionId = null)
    {
        (string p256dh, string auth) = NewKeys();
        return store.Add(userId, endpoint, p256dh, auth, sessionId).Subscription
            ?? throw new InvalidOperationException("the subscription was not added");
    }

    private PushSubscriptionStore NewStore() => new(PathOfFile, _cipher, _clock, Logger.None);
}
