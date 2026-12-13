using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>At most 40 license requests per account in any hour, on an injected clock.</summary>
public sealed class LicenseBudgetTests
{
    private readonly ManualClock _clock = new();

    [Theory]
    [InlineData(0, 0, 40)]
    [InlineData(10, 10, 30)]
    [InlineData(40, 40, 0)]
    [InlineData(55, 40, 0)]
    [InlineData(-3, 0, 40)]
    public void Take_GrantsUpToTheHourlyBudget(int wanted, int granted, int remaining)
    {
        LicenseBudget budget = new(_clock);

        Assert.Equal(granted, budget.Take("alice", wanted));
        Assert.Equal(remaining, budget.Remaining("alice"));
    }

    [Theory]
    [InlineData(0, 40, 30)]
    [InlineData(25, 10, 5)]
    [InlineData(30, 10, 0)]
    [InlineData(35, 10, 0)]
    public void Take_WithAReserve_NeverSpendsTheLastRequests(int spent, int wanted, int granted)
    {
        LicenseBudget budget = new(_clock);
        budget.Take("alice", spent);

        Assert.Equal(granted, budget.Take("alice", wanted, reserve: 10));
    }

    [Fact]
    public void Take_IsCountedPerAccount()
    {
        LicenseBudget budget = new(_clock);
        budget.Take("alice", 40);

        Assert.Equal(40, budget.Take("BOB", 40));
        Assert.Equal(0, budget.Take("ALICE", 1));
    }

    [Fact]
    public void Remaining_FreesEachRequestAnHourAfterItWentOut()
    {
        LicenseBudget budget = new(_clock);
        budget.Take("alice", 30);
        _clock.Advance(TimeSpan.FromMinutes(30));
        budget.Take("alice", 10);

        _clock.Advance(TimeSpan.FromMinutes(30));

        Assert.Equal(30, budget.Remaining("alice"));
    }

    [Fact]
    public void ResumesAt_IsAnHourAfterTheOldestRequestOnceTheBudgetIsUsed()
    {
        LicenseBudget budget = new(_clock);
        budget.Take("alice", 39);
        Assert.Null(budget.ResumesAt("alice"));
        _clock.Advance(TimeSpan.FromMinutes(10));

        budget.Take("alice", 1);

        Assert.Equal(ManualClock.Start.AddHours(1), budget.ResumesAt("alice"));
    }
}
