using Presence.Security;
using Presence.Steam.Insights;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class ApiTokenStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-api-tokens-").FullName;
    private readonly ManualClock _clock = new();
    private readonly UserStore _users;
    private readonly UserRecord _user;

    public ApiTokenStoreTests()
    {
        _users = new UserStore(Path.Combine(_directory, "users.json"), _clock, Logger.None);
        _user = _users.Add("someone", ApiHost.PasswordHash, Role.Admin, [], mustChangePassword: false).User
            ?? throw new InvalidOperationException("user not added");
    }

    private string StorePath => Path.Combine(_directory, "api-tokens.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Resolve_WithACreatedSecret_ReturnsItsUserAndToken()
    {
        ApiTokenStore store = Open();
        (string secret, ApiToken token) = store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(90));

        (UserRecord User, ApiToken Token)? match = store.Resolve(secret);

        Assert.Equal((_user.Id, token.Id, Role.Operator), (match?.User.Id, match?.Token.Id, match?.Token.Role));
    }

    [Fact]
    public void Resolve_AtTheExpiry_IsNullAndDropsTheToken()
    {
        ApiTokenStore store = Open();
        (string secret, _) = store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(1));
        _clock.Advance(TimeSpan.FromDays(1));

        Assert.Null(store.Resolve(secret));
        Assert.Empty(Open().List());
    }

    [Theory]
    [InlineData("")]
    [InlineData("prs_")]
    [InlineData("xyz_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Resolve_WithAMalformedSecret_IsNull(string secret)
    {
        ApiTokenStore store = Open();
        store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(90));

        Assert.Null(store.Resolve(secret));
    }

    [Fact]
    public void Resolve_SetsTheLastUse_AndARestartKeepsTheToken()
    {
        ApiTokenStore store = Open();
        (string secret, _) = store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(90));
        _clock.Advance(TimeSpan.FromMinutes(3));

        store.Resolve(secret);

        Assert.Equal(_clock.Now, Assert.Single(Open().List()).LastUsedAt);
        Assert.NotNull(Open().Resolve(secret));
    }

    [Fact]
    public void List_LeavesOutTheTokensOfAUserWhoseStampChanged()
    {
        ApiTokenStore store = Open();
        store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(90));

        _users.SetPassword(_user.Id, ApiHost.PasswordHash, mustChangePassword: false);

        Assert.Empty(store.List());
    }

    [Fact]
    public void RevokeAll_EndsEveryToken()
    {
        ApiTokenStore store = Open();
        (string secret, _) = store.Create(_user, "ci", Role.Operator, TimeSpan.FromDays(90));

        store.RevokeAll();

        Assert.Null(Open().Resolve(secret));
    }

    [Fact]
    public void Open_WithACorruptFile_StartsWithNoToken()
    {
        File.WriteAllText(StorePath, "{ not json");

        Assert.Empty(Open().List());
    }

    private ApiTokenStore Open() =>
        new(new JsonStateFile<List<ApiToken>>(StorePath, Logger.None), _users, _clock);
}
