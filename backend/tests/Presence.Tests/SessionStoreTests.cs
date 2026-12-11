using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private const string AdminKey = "test-admin-key-0123456789";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-sessions-").FullName;
    private readonly ManualClock _clock = new();

    private string StorePath => Path.Combine(_directory, "sessions.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void IsValid_WithACreatedToken_IsTrue()
    {
        SessionStore store = Open(AdminKey);

        string token = store.Create();

        Assert.True(store.IsValid(token));
    }

    [Fact]
    public void IsValid_WithAnUnknownToken_IsFalse()
    {
        SessionStore store = Open(AdminKey);
        store.Create();

        Assert.False(store.IsValid("not-a-session-token"));
    }

    [Fact]
    public void Revoke_MakesTheTokenInvalid()
    {
        SessionStore store = Open(AdminKey);
        string token = store.Create();

        store.Revoke(token);

        Assert.False(store.IsValid(token));
    }

    [Theory]
    [InlineData(29, true)]
    [InlineData(30, false)]
    public void IsValid_ExpiresAfterThirtyDays(int daysLater, bool expected)
    {
        SessionStore store = Open(AdminKey);
        string token = store.Create();

        _clock.Now += TimeSpan.FromDays(daysLater);

        Assert.Equal(expected, store.IsValid(token));
    }

    [Theory]
    [InlineData(AdminKey, true)]
    [InlineData("another-admin-key-0123456789", false)]
    public void Reopen_KeepsSessionsOnlyWhileTheAdminKeyIsUnchanged(string reopenedWith, bool expected)
    {
        string token = Open(AdminKey).Create();

        SessionStore reopened = Open(reopenedWith);

        Assert.Equal(expected, reopened.IsValid(token));
    }

    [Fact]
    public void Create_StoresOnlyAHashOfTheToken()
    {
        string token = Open(AdminKey).Create();

        Assert.DoesNotContain(token, File.ReadAllText(StorePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_WithACorruptFile_StartsWithNoSessions()
    {
        File.WriteAllText(StorePath, "{ not json");

        SessionStore store = Open(AdminKey);

        Assert.False(store.IsValid("anything"));
    }

    [Fact]
    public void Create_WhenTheStoreFileCannotBeWritten_StillIssuesAValidToken()
    {
        SessionStore store = new(_directory, AdminKey, _clock, Logger.None);

        string token = store.Create();

        Assert.True(store.IsValid(token));
    }

    private SessionStore Open(string adminKey) => new(StorePath, adminKey, _clock, Logger.None);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
