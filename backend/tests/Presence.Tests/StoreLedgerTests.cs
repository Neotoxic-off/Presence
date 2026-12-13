using Presence.Steam;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>The licenses Presence added and the store country, per account, kept across restarts.</summary>
public sealed class StoreLedgerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-ledger-").FullName;
    private readonly ManualClock _clock = new();

    private string Path => System.IO.Path.Combine(_directory, "store-ledger.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Get_ForAnUnknownAccount_IsEmpty() =>
        Assert.Equal(StoreAccount.Empty, Ledger().Get("nobody"));

    [Fact]
    public void RecordClaimed_ListsNewestFirstAndKeepsTheFirstClaimDate()
    {
        StoreLedger ledger = Ledger();
        ledger.RecordClaimed("alice", [10], _ => null);
        _clock.Advance(TimeSpan.FromHours(1));

        ledger.RecordClaimed("ALICE", [20, 10, 20], appId => $"G{appId}");

        Assert.Equal(
            [
                new ClaimedLicense(20, "G20", ManualClock.Start.AddHours(1).ToString("O")),
                new ClaimedLicense(10, "G10", ManualClock.Start.ToString("O")),
            ],
            ledger.Get("alice").Claimed);
    }

    [Fact]
    public void RecordClaimed_KeepsOnlyTheNewestClaims()
    {
        StoreLedger ledger = Ledger();
        ledger.RecordClaimed("alice", [.. Enumerable.Range(1, StoreLedger.MaxClaimedPerAccount).Select(id => (uint)id)], _ => null);

        ledger.RecordClaimed("alice", [9999], _ => null);

        Assert.Equal(StoreLedger.MaxClaimedPerAccount, ledger.Get("alice").Claimed.Count);
        Assert.Equal(9999u, ledger.Get("alice").Claimed[0].AppId);
    }

    [Fact]
    public void NotClaimed_NamesTheAppsPresenceDidNotAdd()
    {
        StoreLedger ledger = Ledger();
        ledger.RecordClaimed("alice", [10], _ => null);

        Assert.Equal([20u], ledger.NotClaimed("alice", [10, 20, 20]));
        Assert.Equal([10u], ledger.NotClaimed("bob", [10]));
    }

    [Fact]
    public void ARestart_KeepsTheClaimsTheCountryAndTheRemovedOnes()
    {
        StoreLedger ledger = Ledger();
        ledger.RecordClaimed("alice", [10, 20], _ => "G");
        ledger.SetCountry("alice", "FR");
        ledger.MarkRemoved("alice", [10]);

        StoreAccount reloaded = Ledger().Get("alice");

        Assert.Equal("FR", reloaded.Country);
        Assert.Equal([20u], reloaded.Claimed.Select(license => license.AppId));
        Assert.Equal([10u], reloaded.Removed);
    }

    [Fact]
    public void MarkRemoved_KeepsEachAppOnceNewestFirst()
    {
        StoreLedger ledger = Ledger();
        ledger.MarkRemoved("alice", [10]);

        ledger.MarkRemoved("alice", [20, 10, 20]);

        Assert.Equal([20u, 10u], ledger.Get("alice").Removed);
    }

    [Fact]
    public void AFileWrittenBeforeRemovalsWereKept_LoadsWithNoneRemoved()
    {
        File.WriteAllText(Path, """{"alice":{"country":"FR","claimed":[{"appId":10,"name":"G","claimedAt":"x"}]}}""");

        StoreAccount alice = Ledger().Get("alice");

        Assert.Equal([10u], alice.Claimed.Select(license => license.AppId));
        Assert.Empty(alice.Removed);
    }

    [Fact]
    public void AnUnreadableFile_StartsEmpty()
    {
        File.WriteAllText(Path, "{not json");

        Assert.Equal(StoreAccount.Empty, Ledger().Get("alice"));
    }

    private StoreLedger Ledger() => new(Path, _clock, Logger.None);
}
