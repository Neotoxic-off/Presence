using Presence.Accounts;
using Presence.Authentication;
using Presence.Steam;
using Presence.Steam.Insights;
using Serilog.Core;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The account checklist mapping, credential-change detection, profile name
/// rules and the bounded link history.
/// </summary>
public sealed class AccountToolsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-tools-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly AccountHealth Healthy = new(
        VacBannedApps: [],
        IsLimited: false,
        FamilyView: false,
        EmailVerified: true,
        SteamGuard: AccountSecurity.Mobile,
        PhoneVerified: true,
        SteamLevel: 12);

    [Fact]
    public void ItemsOf_NothingReadYet_IsAllUnknown()
    {
        IReadOnlyList<ChecklistItem> items = AccountChecklist.ItemsOf(null);

        Assert.Equal(["email", "steam-guard", "phone", "limited", "vac", "family-view"], items.Select(item => item.Id));
        Assert.All(items, item => Assert.Equal((AccountChecklist.Unknown, "Unknown until the account logs on"), (item.Status, item.Detail)));
        Assert.All(items, item => Assert.StartsWith("https://", item.HelpUrl, StringComparison.Ordinal));
    }

    [Fact]
    public void ItemsOf_HealthyAccount_IsAllOk()
    {
        Assert.All(AccountChecklist.ItemsOf(Healthy), item => Assert.Equal(AccountChecklist.Ok, item.Status));
        Assert.Empty(AccountChecklist.ToFix(Healthy));
    }

    private static readonly Dictionary<string, AccountHealth> Problems = new()
    {
        ["unverified email"] = Healthy with { EmailVerified = false },
        ["email codes"] = Healthy with { SteamGuard = AccountSecurity.Email },
        ["no guard"] = Healthy with { SteamGuard = AccountSecurity.None },
        ["no phone"] = Healthy with { PhoneVerified = false },
        ["limited"] = Healthy with { IsLimited = true },
        ["one ban"] = Healthy with { VacBannedApps = [730] },
        ["two bans"] = Healthy with { VacBannedApps = [730, 440] },
        ["family view"] = Healthy with { FamilyView = true },
    };

    [Theory]
    [InlineData("unverified email", "email", "Not verified")]
    [InlineData("email codes", "steam-guard", "Codes by email only")]
    [InlineData("no guard", "steam-guard", "Off")]
    [InlineData("no phone", "phone", "None attached")]
    [InlineData("limited", "limited", "Limited: 5 USD not spent yet")]
    [InlineData("one ban", "vac", "Banned on 1 game")]
    [InlineData("two bans", "vac", "Banned on 2 games")]
    [InlineData("family view", "family-view", "On: some games are hidden")]
    public void ItemsOf_OneProblem_MarksOnlyThatCheckToFix(string problem, string id, string detail)
    {
        AccountHealth health = Problems[problem];

        ChecklistItem item = Assert.Single(AccountChecklist.ItemsOf(health), item => item.Status != AccountChecklist.Ok);

        Assert.Equal((id, AccountChecklist.Fix, detail), (item.Id, item.Status, item.Detail));
        Assert.Equal([$"{item.Label}: {detail}"], AccountChecklist.ToFix(health));
    }

    [Fact]
    public void ItemsOf_SteamGuardStateUnknown_IsUnknown() =>
        Assert.Equal(
            AccountChecklist.Unknown,
            AccountChecklist.ItemsOf(Healthy with { SteamGuard = AccountSecurity.Unknown })[1].Status);

    [Fact]
    public void Build_ListsTheLevelAndEveryCredentialChangeNewestFirst()
    {
        ChecklistReport report = AccountChecklist.Build(Healthy, new CredentialTimes(1_700_000_000, 0, 1_750_000_000));

        Assert.Equal(12u, report.SteamLevel);
        Assert.Equal(
            [("reset", 1_750_000_000L, "Password reset"), ("password", 1_700_000_000L, "Password changed")],
            report.CredentialChanges.Select(change => (change.Kind, change.At, change.Label)));
    }

    [Fact]
    public void Build_WithoutCredentialTimes_ListsNoChange() =>
        Assert.Empty(AccountChecklist.Build(null, null).CredentialChanges);

    [Fact]
    public void Detect_FirstReading_IsOnlyTheBaseline() =>
        Assert.Empty(CredentialChanges.Detect(null, new CredentialTimes(1, 2, 3)));

    [Fact]
    public void Detect_OnlyTheTimesThatMovedForward()
    {
        IReadOnlyList<CredentialChange> changes = CredentialChanges.Detect(
            new CredentialTimes(100, 200, 300),
            new CredentialTimes(100, 250, 300));

        Assert.Equal([new CredentialChange(CredentialChanges.Email, 250)], changes);
        Assert.Equal("Email changed", CredentialChanges.Title(changes));
    }

    [Theory]
    [InlineData("  Alice  ", "Alice")]
    [InlineData("a", "a")]
    [InlineData("12345678901234567890123456789012", "12345678901234567890123456789012")]
    [InlineData("🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮", "🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮🎮")]
    public void ValidName_TrimsAndAcceptsUpTo32Characters(string name, string expected) =>
        Assert.Equal(expected, AccountProfile.ValidName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123456789012345678901234567890123")]
    [InlineData("bad\u0007bell")]
    [InlineData("two\nlines")]
    [InlineData("nul\0")]
    public void ValidName_RefusesEmptyTooLongOrControlCharacters(string? name) =>
        Assert.Null(AccountProfile.ValidName(name));

    [Theory]
    [InlineData(1, "private")]
    [InlineData(2, "friends")]
    [InlineData(3, "public")]
    [InlineData(0, "unknown")]
    [InlineData(9, "unknown")]
    public void LevelOf_MapsSteamPrivacyStates(int state, string expected) =>
        Assert.Equal(expected, AccountProfile.LevelOf(state));

    [Fact]
    public void PrivacyOf_MapsEveryPart() =>
        Assert.Equal(
            new ProfilePrivacy("public", "friends", "private", "public", "private", "unknown"),
            AccountProfile.PrivacyOf(new CPrivacySettings
            {
                privacy_state = 3,
                privacy_state_inventory = 2,
                privacy_state_gifts = 1,
                privacy_state_ownedgames = 3,
                privacy_state_playtime = 1,
            }));

    [Fact]
    public void ProfileEdits_AllowThreeEditsPerAccountThenRefuse()
    {
        using ProfileEdits edits = new();

        bool[] alice = [.. Enumerable.Range(0, ProfileEdits.PermitsPerWindow + 1).Select(_ => edits.TryAcquire("alice"))];

        Assert.Equal([true, true, true, false], alice);
        Assert.False(edits.TryAcquire("ALICE"));
        Assert.True(edits.TryAcquire("bob"));
    }

    [Fact]
    public async Task LinkHistory_KeepsTheNewestTwentyAcrossRestarts()
    {
        string path = Path.Combine(_directory, "link-history.json");
        LinkHistory history = new(new PerAccountStore<LinkEvent[]>(path, Logger.None));

        for (int index = 0; index < LinkHistory.Capacity + 5; index++)
        {
            await history.RecordAsync("alice", new LinkEvent(index == 0 ? LinkKind.Linked : LinkKind.Relinked, index, null));
        }

        IReadOnlyList<LinkEvent> reloaded = new LinkHistory(new PerAccountStore<LinkEvent[]>(path, Logger.None)).Get("ALICE");
        Assert.Equal(LinkHistory.Capacity, reloaded.Count);
        Assert.Equal((24L, 5L), (reloaded[0].At, reloaded[^1].At));
    }

    [Fact]
    public async Task LinkHistory_Forget_DropsOnlyThatAccount()
    {
        LinkHistory history = new(new PerAccountStore<LinkEvent[]>(Path.Combine(_directory, "h.json"), Logger.None));
        await history.RecordAsync("alice", new LinkEvent(LinkKind.Linked, 1, 2));
        await history.RecordAsync("bob", new LinkEvent(LinkKind.Linked, 1, null));

        await history.ForgetAsync("alice");

        Assert.Empty(history.Get("alice"));
        Assert.Single(history.Get("bob"));
    }

    [Fact]
    public void PerAccountStore_UnreadableFile_StartsEmpty()
    {
        string path = Path.Combine(_directory, "broken.json");
        File.WriteAllText(path, "{not json");

        Assert.Null(new PerAccountStore<CredentialTimes>(path, Logger.None).Get("alice"));
    }

    [Fact]
    public void PerAccountStore_KeysDifferingOnlyInCase_LoadsTheLastOne()
    {
        string path = Path.Combine(_directory, "duplicates.json");
        File.WriteAllText(path, """{"alice":{"passwordChangedAt":1},"Alice":{"passwordChangedAt":2}}""");

        PerAccountStore<CredentialTimes> store = new(path, Logger.None);

        Assert.Equal(2, store.Get("ALICE")?.PasswordChangedAt);
    }

    [Fact]
    public async Task PerAccountStore_UnwritableFile_KeepsTheValueInMemory()
    {
        string path = Path.Combine(_directory, "dir.json");
        Directory.CreateDirectory(path);
        PerAccountStore<CredentialTimes> store = new(path, Logger.None);

        await store.UpdateAsync("alice", _ => new CredentialTimes(1, 2, 3));

        Assert.Equal(new CredentialTimes(1, 2, 3), store.Get("alice"));
    }
}
