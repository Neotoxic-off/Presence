using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>The owned-games list is read once and again only after a license change or a failed read.</summary>
public sealed class AccountLibraryTests
{
    private readonly Queue<IReadOnlySet<uint>?> _reads = new();
    private readonly AccountLibrary _library;
    private int _readCount;

    public AccountLibraryTests() =>
        _library = new AccountLibrary(() =>
        {
            _readCount++;
            return Task.FromResult(_reads.Count > 0 ? _reads.Dequeue() : new HashSet<uint>());
        });

    [Fact]
    public async Task OwnedAmong_ReadsTheOwnedGamesOnceThenAgainAfterALicenseChange()
    {
        _reads.Enqueue(new HashSet<uint> { 10 });
        _reads.Enqueue(new HashSet<uint> { 10, 20 });

        IReadOnlyList<uint> first = await _library.OwnedAmongAsync([10, 20], null);
        IReadOnlyList<uint> cached = await _library.OwnedAmongAsync([10, 20], null);
        _library.SetOwnedPackages([]);
        IReadOnlyList<uint> refreshed = await _library.OwnedAmongAsync([10, 20], null);

        Assert.Equal([10u], first);
        Assert.Equal([10u], cached);
        Assert.Equal([10u, 20u], refreshed);
        Assert.Equal(2, _readCount);
    }

    [Fact]
    public async Task OwnedAmong_WhenTheReadFails_OwnsNothingAndAsksAgainNextTime()
    {
        _reads.Enqueue(null);
        _reads.Enqueue(new HashSet<uint> { 10 });

        IReadOnlyList<uint> failed = await _library.OwnedAmongAsync([10], null);
        IReadOnlyList<uint> retried = await _library.OwnedAmongAsync([10], null);

        Assert.Empty(failed);
        Assert.Equal([10u], retried);
    }

    [Fact]
    public async Task KnownOwnedAmong_WhenTheReadFails_IsUnknownNotNothing()
    {
        _reads.Enqueue(null);
        _library.SetOwnedPackages([500]);

        IReadOnlyList<uint>? owned = await _library.KnownOwnedAmongAsync([10], new Dictionary<uint, uint> { [10] = 500 });

        Assert.Null(owned);
    }

    [Fact]
    public async Task KnownOwnedAmong_AfterAGoodRead_ListsWhatIsOwned()
    {
        _reads.Enqueue(new HashSet<uint> { 10 });

        IReadOnlyList<uint>? owned = await _library.KnownOwnedAmongAsync([10, 20], null);

        Assert.Equal([10u], owned);
    }

    [Theory]
    [InlineData(500u, true)]
    [InlineData(501u, false)]
    public async Task OwnedAmong_CountsAnAppOwnedWhenItsPackageIsOnTheLicenseList(uint ownedPackage, bool expected)
    {
        _library.SetOwnedPackages([ownedPackage]);

        IReadOnlyList<uint> owned = await _library.OwnedAmongAsync([10], new Dictionary<uint, uint> { [10] = 500 });

        Assert.Equal(expected, owned.Contains(10u));
    }
}
