using System.Text;
using Presence.Accounts;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>The "token expires soon" warning: read once a day, sent once per token, again after a renewal.</summary>
public sealed class TokenExpiryCheckTests
{
    private static readonly DateTimeOffset Now = ManualClock.Start;
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly TokenExpiryCheck _check = new();
    private int _reads;

    private static string Jwt(DateTimeOffset expiresAt)
    {
        static string Encode(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        return $"{Encode("""{"alg":"none"}""")}.{Encode($$"""{"exp":{{expiresAt.ToUnixTimeSeconds()}}}""")}.sig";
    }

    private TokenExpiryWarning? CheckAt(DateTimeOffset now, string? token)
    {
        return _check.Check(now, Load);

        string? Load()
        {
            _reads++;
            return token;
        }
    }

    [Fact]
    public void Check_TokenExpiringWithinAWeek_WarnsWithTheTimeLeft()
    {
        DateTimeOffset expiry = Now + TimeSpan.FromDays(3);

        TokenExpiryWarning? warning = CheckAt(Now, Jwt(expiry));

        Assert.Equal(new TokenExpiryWarning(expiry, TimeSpan.FromDays(3)), warning);
    }

    [Fact]
    public void Check_ExactlyAWeekLeft_Warns()
    {
        Assert.NotNull(CheckAt(Now, Jwt(Now + TimeSpan.FromDays(7))));
    }

    [Fact]
    public void Check_MoreThanAWeekLeft_StaysQuiet()
    {
        Assert.Null(CheckAt(Now, Jwt(Now + TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1))));
    }

    [Fact]
    public void Check_TheDayAfterAWarning_DoesNotWarnAgain()
    {
        string token = Jwt(Now + TimeSpan.FromDays(3));
        CheckAt(Now, token);

        Assert.Null(CheckAt(Now + Day, token));
    }

    [Fact]
    public void Check_WithinADayOfTheLastCheck_DoesNotReadTheToken()
    {
        CheckAt(Now, Jwt(Now + TimeSpan.FromDays(30)));

        TokenExpiryWarning? warning = CheckAt(Now + Day - TimeSpan.FromSeconds(1), Jwt(Now + TimeSpan.FromDays(1)));

        Assert.Null(warning);
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void Check_AfterTheTokenWasRenewed_WarnsAgainWhenTheNewOneRunsOut()
    {
        CheckAt(Now, Jwt(Now + TimeSpan.FromDays(3)));
        CheckAt(Now + Day, Jwt(Now + TimeSpan.FromDays(200)));

        Assert.NotNull(CheckAt(Now + (2 * Day), Jwt(Now + TimeSpan.FromDays(4))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public void Check_WithoutAReadableToken_StaysQuiet(string? token)
    {
        Assert.Null(CheckAt(Now, token));
    }

    [Theory]
    [InlineData("pw", "secret", "Password + shared secret are stored — re-auth will happen automatically.")]
    [InlineData("pw", null, "Set a password (and ideally a shared secret) so re-auth can happen without you.")]
    [InlineData(null, "secret", "Set a password (and ideally a shared secret) so re-auth can happen without you.")]
    [InlineData("", "", "Set a password (and ideally a shared secret) so re-auth can happen without you.")]
    public void ActionFor_SaysWhetherReAuthRunsAlone(string? password, string? sharedSecret, string expected)
    {
        AccountRecord account = new() { Username = "alice", Password = password, SharedSecret = sharedSecret };

        Assert.Equal(expected, TokenExpiryCheck.ActionFor(account));
    }
}
