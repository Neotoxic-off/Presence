using Presence.Security;
using Serilog.Events;
using Xunit;

namespace Presence.Tests;

/// <summary>Failed sign-ins slow the name and the client down, with a delay that grows, and never block for good.</summary>
public sealed class LoginThrottleTests
{
    private const string Client = "203.0.113.10";
    private const string OtherClient = "203.0.113.20";

    private readonly ManualClock _clock = new();
    private readonly LogCapture _log = new();

    private LoginThrottle Throttle { get; }

    public LoginThrottleTests() => Throttle = new LoginThrottle(_clock, _log.Logger);

    [Fact]
    public void WaitFor_WithinTheFreeFailures_IsZero()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName - 1);

        Assert.Equal(TimeSpan.Zero, Throttle.WaitFor("alice", Client));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    public void WaitFor_PastTheFreeFailures_DoublesWithEachFailure(int extraFailures, int expectedSeconds)
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName + extraFailures);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), Throttle.WaitFor("alice", Client));
    }

    [Fact]
    public void WaitFor_ForAName_StopsGrowingAtItsCap()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName + 30);

        Assert.Equal(LoginThrottle.MaxDelay, Throttle.WaitFor("alice", Client));
    }

    [Fact]
    public void WaitFor_OnceTheDelayHasPassed_IsZeroAgain()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName + 2);

        _clock.Now += TimeSpan.FromSeconds(4);

        Assert.Equal(TimeSpan.Zero, Throttle.WaitFor("alice", Client));
    }

    [Fact]
    public void WaitFor_ANameFailedFromOneClient_AppliesFromEveryClient()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName);

        Assert.Equal(TimeSpan.FromSeconds(1), Throttle.WaitFor("ALICE", OtherClient));
    }

    [Fact]
    public void WaitFor_AClientFailingOnManyNames_SlowsThatClientOnly()
    {
        for (int name = 0; name < LoginThrottle.FreeFailuresPerClient; name++)
        {
            Throttle.RecordFailure($"guess-{name}", Client, "sign-in");
        }

        Assert.Equal(
            (TimeSpan.FromSeconds(1), TimeSpan.Zero),
            (Throttle.WaitFor("alice", Client), Throttle.WaitFor("alice", OtherClient)));
    }

    [Fact]
    public void RecordSuccess_ClearsTheNamesFailures()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName + 3);
        _clock.Now += TimeSpan.FromSeconds(8);

        Throttle.RecordSuccess("alice");
        Throttle.RecordFailure("alice", OtherClient, "sign-in");

        Assert.Equal(TimeSpan.Zero, Throttle.WaitFor("alice", OtherClient));
    }

    [Fact]
    public void WaitFor_AfterAnHourWithoutFailure_ForgetsThem()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName + 5);

        _clock.Now += LoginThrottle.ForgetAfter;
        Throttle.RecordFailure("alice", Client, "sign-in");

        Assert.Equal(TimeSpan.Zero, Throttle.WaitFor("alice", Client));
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff:ffff:ffff:ffff", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("::ffff:203.0.113.10", "203.0.113.10", true)]
    [InlineData("203.0.113.10", "203.0.113.11", false)]
    [InlineData(null, "not an address", true)]
    public void ClientOf_GroupsIpv6BySlash64AndKeepsIpv4Whole(string? first, string second, bool same)
    {
        Assert.Equal(same, LoginThrottle.ClientOf(first) == LoginThrottle.ClientOf(second));
    }

    [Fact]
    public void RecordFailure_LogsTheNameAndClient()
    {
        Throttle.RecordFailure("alice", Client, "sign-in");

        Assert.Equal(["Failed sign-in for \"alice\" from \"203.0.113.10\""], _log.Messages(LogEventLevel.Warning));
    }

    [Fact]
    public void RecordFailure_WithAnInvalidName_LogsAPlaceholderInstead()
    {
        Throttle.RecordFailure("' OR 1=1 --", Client, "sign-in");

        string logged = Assert.Single(_log.Messages(LogEventLevel.Warning));
        Assert.Contains("(invalid name)", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("OR 1=1", logged, StringComparison.Ordinal);
    }

    [Fact]
    public void WaitFor_WhileSlowed_LogsAWarning()
    {
        Fail("alice", Client, LoginThrottle.FreeFailuresPerName);

        Throttle.WaitFor("alice", Client);

        Assert.StartsWith("Sign-in slowed down for \"alice\"", _log.Messages(LogEventLevel.Warning)[^1], StringComparison.Ordinal);
    }

    private void Fail(string name, string client, int count)
    {
        for (int attempt = 0; attempt < count; attempt++)
        {
            Throttle.RecordFailure(name, client, "sign-in");
        }
    }
}
