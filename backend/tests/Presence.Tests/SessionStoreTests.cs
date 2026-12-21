using System.Text.Json.Nodes;
using Presence.Security;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-sessions-").FullName;
    private readonly ManualClock _clock = new();
    private readonly UserStore _users;
    private readonly UserRecord _user;

    public SessionStoreTests()
    {
        _users = new UserStore(Path.Combine(_directory, "users.json"), _clock, Logger.None);
        _user = _users.Add("someone", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: false).User
            ?? throw new InvalidOperationException("user not added");
    }

    private string StorePath => Path.Combine(_directory, "sessions.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Resolve_WithACreatedToken_ReturnsItsUser()
    {
        SessionStore store = Open();

        string token = store.Create(_user);

        Assert.Equal(_user.Id, store.Resolve(token)?.Id);
    }

    [Fact]
    public void Resolve_WithAnUnknownToken_IsNull()
    {
        SessionStore store = Open();
        store.Create(_user);

        Assert.Null(store.Resolve("not-a-session-token"));
    }

    [Fact]
    public void ListFor_ShowsTheUsersLiveSessionsNewestFirstWithTheCurrentOneMarked()
    {
        SessionStore store = Open();
        string older = store.Create(_user, "Firefox");
        _clock.Advance(TimeSpan.FromHours(1));
        string current = store.Create(_user, new string('x', SessionStore.MaxDeviceLength + 5));
        UserRecord other = _users.Add("other", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: false).User
            ?? throw new InvalidOperationException("user not added");
        store.Create(other, "Chrome");

        IReadOnlyList<SessionView> sessions = store.ListFor(_user.Id, current);

        Assert.Equal(
            [(new string('x', SessionStore.MaxDeviceLength), true, ManualClock.Start.AddHours(1)), ("Firefox", false, ManualClock.Start)],
            sessions.Select(session => (session.Device, session.Current, session.CreatedAt)));
        Assert.NotNull(store.Resolve(older));
    }

    [Fact]
    public void RevokeById_EndsThatSessionOfTheUserOnly()
    {
        SessionStore store = Open();
        string kept = store.Create(_user);
        string ended = store.Create(_user);
        string id = store.ListFor(_user.Id, ended).Single(session => session.Current).Id;

        bool foreign = store.RevokeById("someone-else", id);
        bool revoked = store.RevokeById(_user.Id, id);

        Assert.Equal((false, true), (foreign, revoked));
        Assert.Equal((true, false), (store.Resolve(kept) is not null, store.Resolve(ended) is not null));
    }

    [Fact]
    public void RevokeOthersOf_KeepsThisSessionAndOtherUsers()
    {
        SessionStore store = Open();
        string current = store.Create(_user);
        string other = store.Create(_user);
        UserRecord someoneElse = _users.Add("other", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: false).User
            ?? throw new InvalidOperationException("user not added");
        string theirs = store.Create(someoneElse);

        store.RevokeOthersOf(_user.Id, current);

        Assert.Equal(
            (true, false, true),
            (store.Resolve(current) is not null, store.Resolve(other) is not null, store.Resolve(theirs) is not null));
    }

    [Fact]
    public void Revoke_EndsTheSession()
    {
        SessionStore store = Open();
        string token = store.Create(_user);

        store.Revoke(token);

        Assert.Null(store.Resolve(token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RevokeAllExcept_KeepsOnlyThatSessionAcrossAReopen(bool keepFirst)
    {
        SessionStore store = Open();
        string first = store.Create(_user);
        string second = store.Create(_user);

        store.RevokeAllExcept(keepFirst ? first : "not-a-session");

        SessionStore reopened = Open();
        Assert.Equal((keepFirst, false), (reopened.Resolve(first) is not null, reopened.Resolve(second) is not null));
    }

    [Fact]
    public void Resolve_AfterAPasswordChange_IsNull()
    {
        SessionStore store = Open();
        string token = store.Create(_user);

        _users.SetPassword(_user.Id, ApiHost.PasswordHash, mustChangePassword: false);

        Assert.Null(store.Resolve(token));
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Operator", false)]
    public void Resolve_AfterARoleChange_IsNullOnlyWhenTheRoleChanged(string newRole, bool revoked)
    {
        SessionStore store = Open();
        string token = store.Create(_user);

        _users.Update(_user.Id, Enum.Parse<Role>(newRole), []);

        Assert.Equal(revoked, store.Resolve(token) is null);
    }

    [Fact]
    public void Resolve_AfterTheUserIsDeleted_IsNull()
    {
        _users.Add("keeper", ApiHost.PasswordHash, Role.Admin, [], mustChangePassword: false);
        SessionStore store = Open();
        string token = store.Create(_user);

        _users.Delete(_user.Id);

        Assert.Null(store.Resolve(token));
    }

    [Fact]
    public void Rebind_KeepsThisSessionAcrossTheUsersOwnPasswordChange()
    {
        SessionStore store = Open();
        string mine = store.Create(_user);
        string other = store.Create(_user);

        (UserChange change, _) = store.Rebind(mine, () => _users.ChangeOwnPassword(_user.Id, _user.SecurityStamp, ApiHost.PasswordHash));

        Assert.Equal((UserChange.Done, true, false), (change, store.Resolve(mine) is not null, store.Resolve(other) is not null));
    }

    [Fact]
    public void Rebind_WithARequestOfThisSessionRightAfterTheCommit_KeepsTheSession()
    {
        SessionStore store = Open();
        string mine = store.Create(_user);
        UserRecord? seenMeanwhile = null;
        bool finishedBeforeTheRebind = true;
        Thread request = new(() => seenMeanwhile = store.Resolve(mine));

        store.Rebind(mine, () =>
        {
            (UserChange, UserRecord?) changed = _users.ChangeOwnPassword(_user.Id, _user.SecurityStamp, ApiHost.PasswordHash);
            // The SSE stream rechecks the session every second: here it lands after the commit, before the
            // rebind. It must wait for the rebind, so this wait is expected to time out.
            request.Start();
            finishedBeforeTheRebind = request.Join(TimeSpan.FromMilliseconds(200));
            return changed;
        });
        request.Join();

        Assert.Equal((false, true, true), (finishedBeforeTheRebind, seenMeanwhile is not null, store.Resolve(mine) is not null));
    }

    [Theory]
    [InlineData("NotFound")]
    [InlineData("NotSaved")]
    public void Rebind_WhenTheChangeFails_LeavesTheSessionOnItsStamp(string outcome)
    {
        UserChange failure = Enum.Parse<UserChange>(outcome);
        SessionStore store = Open();
        string mine = store.Create(_user);
        UserRecord renewed = _user with { SecurityStamp = "a-stamp-never-stored" };

        (UserChange change, _) = store.Rebind(mine, () => (failure, renewed));

        Assert.Equal((failure, true), (change, store.Resolve(mine) is not null));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public void Resolve_EndsAfterTheIdleTimeout(int secondsFromTimeout, bool live)
    {
        SessionStore store = Open();
        string token = store.Create(_user);

        _clock.Advance(SessionStore.IdleTimeout + TimeSpan.FromSeconds(secondsFromTimeout));

        Assert.Equal(live, store.Resolve(token) is not null);
    }

    [Fact]
    public void Resolve_EndsAtTheAbsoluteLifetimeEvenWhenActive()
    {
        SessionStore store = Open();
        string token = store.Create(_user);

        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < SessionStore.AbsoluteLifetime; elapsed += TimeSpan.FromDays(1))
        {
            store.Resolve(token);
            _clock.Advance(TimeSpan.FromDays(1));
        }

        Assert.Null(store.Resolve(token));
    }

    [Fact]
    public void Reopen_KeepsLiveSessions()
    {
        string token = Open().Create(_user);

        Assert.Equal(_user.Id, Open().Resolve(token)?.Id);
    }

    [Fact]
    public void Open_WithAnAdminKeySessionFile_DropsThoseSessions()
    {
        File.WriteAllText(StorePath, """{"adminKeyHash":"AAAA","sessions":[{"tokenHash":"AAAA","expiresAt":"2099-01-01T00:00:00Z"}]}""");

        SessionStore store = Open();
        string token = store.Create(_user);

        Assert.DoesNotContain("expiresAt", File.ReadAllText(StorePath), StringComparison.Ordinal);
        Assert.NotNull(store.Resolve(token));
    }

    [Fact]
    public void Create_StoresOnlyAHashOfTheToken()
    {
        string token = Open().Create(_user);

        Assert.DoesNotContain(token, File.ReadAllText(StorePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_WithACorruptFile_StartsWithNoSessions()
    {
        File.WriteAllText(StorePath, "{ not json");

        Assert.Null(Open().Resolve("anything"));
    }

    [Fact]
    public void ActiveCount_LeavesOutARevokedSession()
    {
        SessionStore store = Open();
        string revoked = store.Create(_user);
        store.Create(_user);
        store.Create(_user);

        store.Revoke(revoked);

        Assert.Equal(2, store.ActiveCount());
    }

    [Fact]
    public void ActiveCount_AfterTheIdleTimeout_IsZero()
    {
        SessionStore store = Open();
        store.Create(_user);

        _clock.Advance(SessionStore.IdleTimeout);

        Assert.Equal(0, store.ActiveCount());
    }

    [Fact]
    public void LastSignInOf_IsKeptAfterTheSessionEndsAndAcrossAReopen()
    {
        SessionStore store = Open();
        store.Revoke(store.Create(_user));

        _clock.Advance(SessionStore.AbsoluteLifetime);

        Assert.Equal(ManualClock.Start, Open().LastSignInOf(_user.Id));
    }

    [Fact]
    public void LastSignInOf_AUserWhoNeverSignedIn_IsNull()
    {
        Assert.Null(Open().LastSignInOf(_user.Id));
    }

    [Fact]
    public void Open_WithAFileFromBeforeSignInTimes_DatesThemFromItsSessions()
    {
        Open().Create(_user);
        JsonObject file = JsonNode.Parse(File.ReadAllText(StorePath))?.AsObject() ?? throw new InvalidOperationException("no session file");
        file.Remove("lastSignIns");
        File.WriteAllText(StorePath, file.ToJsonString());

        Assert.Equal(ManualClock.Start, Open().LastSignInOf(_user.Id));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1, 1)]
    public void Open_WithASavedTimeAndASession_KeepsTheLaterOne(int savedDaysFromSession, int expectedDaysFromSession)
    {
        Open().Create(_user);
        JsonObject file = JsonNode.Parse(File.ReadAllText(StorePath))?.AsObject() ?? throw new InvalidOperationException("no session file");
        file["lastSignIns"] = new JsonObject { [_user.Id] = ManualClock.Start.AddDays(savedDaysFromSession) };
        File.WriteAllText(StorePath, file.ToJsonString());

        Assert.Equal(ManualClock.Start.AddDays(expectedDaysFromSession), Open().LastSignInOf(_user.Id));
    }

    [Fact]
    public void Open_AfterTheUserIsDeleted_ForgetsTheirSignIn()
    {
        _users.Add("keeper", ApiHost.PasswordHash, Role.Admin, [], mustChangePassword: false);
        Open().Create(_user);

        _users.Delete(_user.Id);

        Assert.Null(Open().LastSignInOf(_user.Id));
    }

    private SessionStore Open() => new(StorePath, _users, _clock, Logger.None);
}
