using Presence.Security;
using Xunit;

namespace Presence.Tests;

public sealed class PasswordHasherTests
{
    [Fact]
    public void Verify_WithTheHashedPassword_IsTrue() =>
        Assert.True(PasswordHasher.Verify(ApiHost.Password, ApiHost.PasswordHash));

    [Theory]
    [InlineData("correct-horse-batterY")]
    [InlineData("")]
    [InlineData("correct-horse-battery ")]
    public void Verify_WithAnotherPassword_IsFalse(string password) =>
        Assert.False(PasswordHasher.Verify(password, ApiHost.PasswordHash));

    [Fact]
    public void Hash_SaltsEachPasswordAndKeepsTheSchemeAndIterations()
    {
        string again = PasswordHasher.Hash(ApiHost.Password);

        Assert.NotEqual(ApiHost.PasswordHash, again);
        Assert.StartsWith($"pbkdf2-sha512${PasswordHasher.Iterations}$", again, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiHost.Password, again, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain-text-password")]
    [InlineData("pbkdf2-sha256$210000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha512$0$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha512$999999999$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha512$210000$not-base64$AAAA")]
    [InlineData("pbkdf2-sha512$210000$AAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public void Verify_WithAMalformedOrAbusiveHash_IsFalseWithoutWork(string stored)
    {
        Assert.False(PasswordHasher.IsWellFormed(stored));
        Assert.False(PasswordHasher.Verify(ApiHost.Password, stored));
    }

    [Fact]
    public void VerifyDecoy_IsAlwaysFalse() => Assert.False(PasswordHasher.VerifyDecoy(ApiHost.Password));
}
