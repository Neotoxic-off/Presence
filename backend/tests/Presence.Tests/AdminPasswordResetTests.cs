using Presence.Security;
using Presence.Users;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>RESET_ADMIN_PASSWORD: applied once per value, to the oldest admin unless RESET_ADMIN_USER names one.</summary>
public sealed class AdminPasswordResetTests : IDisposable
{
    private const string Key = "secrets-key";
    private const string NewPassword = "reset-password-123";

    private readonly string _directory = Directory.CreateTempSubdirectory("presence-reset-").FullName;
    private readonly ManualClock _clock = new();
    private readonly UserStore _users;
    private readonly UserRecord _oldest;
    private readonly UserRecord _younger;

    public AdminPasswordResetTests()
    {
        _users = new UserStore(Path.Combine(_directory, "users.json"), _clock, Logger.None);
        _oldest = Add("first-admin", Role.Admin);
        _clock.Advance(TimeSpan.FromDays(1));
        _younger = Add("second-admin", Role.Admin);
        Add("a-visitor", Role.Visitor);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Apply_WithoutTheVariable_DoesNothing() =>
        Assert.Equal(ResetOutcome.NotRequested, Apply(null, null));

    [Fact]
    public void Apply_ResetsTheOldestAdminAndForcesAChange()
    {
        Assert.Equal(ResetOutcome.Applied, Apply(NewPassword, null));

        UserRecord? reset = _users.FindById(_oldest.Id);
        Assert.True(reset is { MustChangePassword: true } && PasswordHasher.Verify(NewPassword, reset.PasswordHash));
        Assert.NotEqual(_oldest.SecurityStamp, reset.SecurityStamp);
        Assert.Equal(_younger.PasswordHash, _users.FindById(_younger.Id)?.PasswordHash);
    }

    [Fact]
    public void Apply_SetsATemporaryPasswordThatExpires()
    {
        Apply(NewPassword, null);

        Assert.Equal(_clock.GetUtcNow() + UserRules.TemporaryPasswordLifetime, _users.FindById(_oldest.Id)?.TemporaryPasswordExpiresAt);
    }

    [Fact]
    public void Apply_WithANamedAdmin_ResetsThatOne()
    {
        Apply(NewPassword, "SECOND-ADMIN");

        Assert.True(_users.FindById(_younger.Id)?.MustChangePassword);
    }

    [Theory]
    [InlineData("a-visitor")]
    [InlineData("nobody")]
    public void Apply_NamingANonAdmin_ChangesNothing(string username)
    {
        Assert.Equal(ResetOutcome.NoSuchAdmin, Apply(NewPassword, username));
        Assert.Null(_users.ResetFingerprint);
    }

    [Fact]
    public void Apply_WithATooShortPassword_ChangesNothing() =>
        Assert.Equal(ResetOutcome.InvalidPassword, Apply("short", null));

    [Fact]
    public void Apply_TheSameValueAgain_DoesNotResetAgain()
    {
        Apply(NewPassword, null);
        _users.SetPassword(_oldest.Id, ApiHost.PasswordHash, mustChangePassword: false);

        ResetOutcome again = Apply(NewPassword, null);

        Assert.Equal(ResetOutcome.AlreadyApplied, again);
        Assert.False(_users.FindById(_oldest.Id)?.MustChangePassword);
    }

    [Fact]
    public void Apply_ANewValue_ResetsAgain()
    {
        Apply(NewPassword, null);

        Assert.Equal(ResetOutcome.Applied, Apply("another-password-456", null));
    }

    [Fact]
    public void Apply_StoresAKeyedFingerprintNotThePassword()
    {
        Apply(NewPassword, null);

        string file = File.ReadAllText(Path.Combine(_directory, "users.json"));
        Assert.DoesNotContain(NewPassword, file, StringComparison.Ordinal);
        Assert.NotNull(_users.ResetFingerprint);
    }

    private ResetOutcome Apply(string? password, string? username) =>
        AdminPasswordReset.Apply(_users, password, username, Key, Logger.None);

    private UserRecord Add(string username, Role role) =>
        _users.Add(username, ApiHost.PasswordHash, role, role == Role.Visitor ? ["alice"] : [], mustChangePassword: false).User
            ?? throw new InvalidOperationException($"{username} not added");
}
