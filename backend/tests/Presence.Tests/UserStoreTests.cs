using System.Text.RegularExpressions;
using Presence.Security;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class UserStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-users-").FullName;

    private string StorePath => Path.Combine(_directory, "users.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("abc", true)]
    [InlineData("A.b_c-9", true)]
    [InlineData("12345678901234567890123456789012", true)]
    [InlineData("ab", false)]
    [InlineData("123456789012345678901234567890123", false)]
    [InlineData("has space", false)]
    [InlineData("émile", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidUsername_Allows3To32SafeCharacters(string? username, bool valid) =>
        Assert.Equal(valid, UserRules.IsValidUsername(username));

    [Theory]
    [InlineData(14, false)]
    [InlineData(15, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void IsValidPassword_Allows15To128Characters(int length, bool valid) =>
        Assert.Equal(valid, UserRules.IsValidPassword(new string('x', length)));

    [Theory]
    [InlineData("admin", "Admin")]
    [InlineData(" operator ", "Operator")]
    [InlineData("VISITOR", "Visitor")]
    [InlineData("2", null)]
    [InlineData("Admin,Visitor", null)]
    [InlineData(null, null)]
    public void ParseRole_AcceptsNamesOnly(string? name, string? expected) =>
        Assert.Equal(expected, UserRules.ParseRole(name)?.ToString());

    [Fact]
    public void Add_WithATakenUsernameInAnyCase_IsRefused()
    {
        UserStore store = Open();
        Add(store, "Alice", Role.Admin);

        Assert.Equal(UserChange.UsernameTaken, store.Add("ALICE", ApiHost.PasswordHash, Role.Visitor, [], false).Change);
    }

    [Fact]
    public void Add_KeepsLinkedAccountsForVisitorsOnly()
    {
        UserStore store = Open();

        UserRecord visitor = Add(store, "viewer", Role.Visitor, "alice");
        UserRecord operatorUser = Add(store, "runner", Role.Operator, "alice");

        Assert.Equal(["alice"], visitor.Accounts);
        Assert.Empty(operatorUser.Accounts);
    }

    [Fact]
    public void Reopen_ReadsBackEveryUser()
    {
        UserStore store = Open();
        Add(store, "boss", Role.Admin);
        UserRecord added = Add(store, "viewer", Role.Visitor, "alice");

        UserRecord? reread = Open().FindByUsername("VIEWER");

        Assert.Equal((added.Id, Role.Visitor, "alice"), (reread?.Id, reread?.Role, reread?.Accounts.Single()));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"users":[{"id":"1","username":"x","passwordHash":"plain","role":"Admin","accounts":[],"securityStamp":"s"}]}""")]
    [InlineData("""{"users":[null]}""")]
    public void Open_WithAnInvalidFile_RefusesToStart(string content)
    {
        File.WriteAllText(StorePath, content);

        Assert.Throws<InvalidOperationException>(Open);
    }

    [Fact]
    public void Delete_TheLastAdmin_IsRefused()
    {
        UserStore store = Open();
        UserRecord admin = Add(store, "boss", Role.Admin);

        Assert.Equal(UserChange.LastAdmin, store.Delete(admin.Id));
        Assert.NotNull(store.FindById(admin.Id));
    }

    [Fact]
    public void Update_DemotingTheLastAdmin_IsRefused()
    {
        UserStore store = Open();
        UserRecord admin = Add(store, "boss", Role.Admin);

        Assert.Equal(UserChange.LastAdmin, store.Update(admin.Id, Role.Operator, []));
    }

    [Fact]
    public void Delete_AnAdminWhileAnotherRemains_Works()
    {
        UserStore store = Open();
        UserRecord first = Add(store, "boss", Role.Admin);
        Add(store, "deputy", Role.Admin);

        Assert.Equal(UserChange.Done, store.Delete(first.Id));
    }

    [Fact]
    public void AddFirstAdmin_OnceAnyUserExists_IsClosed()
    {
        UserStore store = Open();
        Assert.Equal(UserChange.Done, store.AddFirstAdmin("first", ApiHost.PasswordHash).Change);

        Assert.Equal(UserChange.Closed, store.AddFirstAdmin("second", ApiHost.PasswordHash).Change);
    }

    [Fact]
    public void UnlinkAccount_RemovesItFromEveryVisitor()
    {
        UserStore store = Open();
        UserRecord visitor = Add(store, "viewer", Role.Visitor, "alice", "bob");

        store.UnlinkAccount("ALICE");

        Assert.Equal(["bob"], store.FindById(visitor.Id)?.Accounts);
    }

    [Theory]
    [InlineData("""{"users":[]}""", true, null)]
    [InlineData("""{"users":[]}""", false, "it holds no user")]
    [InlineData("[]", true, "not valid JSON")]
    public void Problem_JudgesAUserListForLoadAndRestore(string json, bool allowEmpty, string? expectedStart)
    {
        string? problem = UserStore.Problem(json, allowEmpty);

        Assert.Equal(expectedStart is null, problem is null);
        Assert.StartsWith(expectedStart ?? string.Empty, problem ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Problem_WithUsersButNoAdmin_RefusesTheList()
    {
        UserStore store = Open();
        Add(store, "viewer", Role.Visitor, "alice");

        Assert.Equal("it holds no admin", UserStore.Problem(File.ReadAllText(StorePath), allowEmpty: true));
    }

    [Fact]
    public void Reload_KeepsTheResetFingerprintOfThisInstance()
    {
        UserStore store = Open();
        UserRecord admin = Add(store, "boss", Role.Admin);
        string backup = File.ReadAllText(StorePath);
        store.SetPassword(admin.Id, ApiHost.PasswordHash, mustChangePassword: true, resetFingerprint: "applied");

        File.WriteAllText(StorePath, backup);
        store.Reload();

        Assert.Equal("applied", store.ResetFingerprint);
    }

    [Fact]
    public void ChangeOwnPassword_AfterAnAdminResetSinceTheCheck_FailsAndKeepsTheReset()
    {
        UserStore store = Open();
        UserRecord checkedUser = Add(store, "viewer", Role.Visitor);
        string temporaryHash = PasswordHasher.Hash("temporary-password-from-the-admin");
        store.SetPassword(checkedUser.Id, temporaryHash, mustChangePassword: true);

        (UserChange change, UserRecord? changed) = store.ChangeOwnPassword(checkedUser.Id, checkedUser.SecurityStamp, ApiHost.PasswordHash);

        UserRecord? stored = store.FindById(checkedUser.Id);
        Assert.Equal((UserChange.NotFound, (UserRecord?)null), (change, changed));
        Assert.Equal((temporaryHash, true), (stored?.PasswordHash, stored?.MustChangePassword));
    }

    [Fact]
    public void ChangeOwnPassword_WithTheCheckedStamp_ReturnsTheStoredRecordWithANewStamp()
    {
        UserStore store = Open();
        UserRecord checkedUser = Add(store, "viewer", Role.Visitor);
        string newHash = PasswordHasher.Hash("a-brand-new-password");

        (UserChange change, UserRecord? changed) = store.ChangeOwnPassword(checkedUser.Id, checkedUser.SecurityStamp, newHash);

        Assert.Equal(UserChange.Done, change);
        Assert.Equal(store.FindById(checkedUser.Id), changed);
        Assert.Equal((newHash, false), (changed?.PasswordHash, changed?.MustChangePassword));
        Assert.NotEqual(checkedUser.SecurityStamp, changed?.SecurityStamp);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void HasExpiredPassword_FromTheExactEndOfTheLifetime(long ticksFromExpiry, bool expired)
    {
        ManualClock clock = new();
        UserStore store = new(StorePath, clock, Logger.None);
        UserRecord user = store.Add(
            "newcomer", ApiHost.PasswordHash, Role.Operator, [], mustChangePassword: true, UserRules.TemporaryPasswordLifetime).User
            ?? throw new InvalidOperationException("newcomer not added");

        clock.Now += UserRules.TemporaryPasswordLifetime + TimeSpan.FromTicks(ticksFromExpiry);

        Assert.Equal(expired, store.HasExpiredPassword(user));
    }

    [Fact]
    public void SetPassword_WithoutALifetime_NeverExpires()
    {
        UserStore store = Open();
        UserRecord admin = Add(store, "boss", Role.Admin);

        store.SetPassword(admin.Id, ApiHost.PasswordHash, mustChangePassword: true, resetFingerprint: "applied");

        Assert.Null(store.FindById(admin.Id)?.TemporaryPasswordExpiresAt);
    }

    [Fact]
    public void ChangeOwnPassword_EndsTheTemporaryPasswordDeadline()
    {
        UserStore store = Open();
        UserRecord user = Add(store, "viewer", Role.Visitor);
        store.SetPassword(user.Id, ApiHost.PasswordHash, mustChangePassword: true, expiresAfter: UserRules.TemporaryPasswordLifetime);
        string stamp = store.FindById(user.Id)?.SecurityStamp ?? string.Empty;

        (_, UserRecord? changed) = store.ChangeOwnPassword(user.Id, stamp, PasswordHasher.Hash("a-brand-new-password"));

        Assert.Null(changed?.TemporaryPasswordExpiresAt);
    }

    [Fact]
    public void Open_AUserListWithoutTheDeadlineField_LoadsItUnchanged()
    {
        Add(Open(), "boss", Role.Admin);
        string legacy = Regex.Replace(File.ReadAllText(StorePath), ",\\s*\"temporaryPasswordExpiresAt\": null", string.Empty);
        File.WriteAllText(StorePath, legacy);

        UserRecord? loaded = Open().FindByUsername("boss");

        Assert.DoesNotContain("temporaryPasswordExpiresAt", legacy, StringComparison.Ordinal);
        Assert.True(loaded is { TemporaryPasswordExpiresAt: null, MustChangePassword: false });
    }

    private UserStore Open() => new(StorePath, new ManualClock(), Logger.None);

    private static UserRecord Add(UserStore store, string username, Role role, params string[] accounts) =>
        store.Add(username, ApiHost.PasswordHash, role, accounts, mustChangePassword: false).User
            ?? throw new InvalidOperationException($"{username} not added");
}
