using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Users;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The checklist, link history and profile routes on a real host, with the
/// live Steam session replaced by <see cref="FakeLiveAccount"/>.
/// </summary>
public sealed class AccountToolsEndpointsTests : IAsyncLifetime
{
    private readonly FakeLiveAccounts _accounts = new();
    private readonly FakeLiveAccount _alice = new();
    private ApiHost? _host;

    /// <summary>Late in the UTC day, already Sunday in Paris, so a preview on the wrong day shows.</summary>
    private static readonly DateTimeOffset LateSaturday = new(2026, 12, 12, 23, 30, 0, TimeSpan.Zero);

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(replaceServices: services => services
            .AddSingleton<ILiveAccounts>(_accounts)
            .AddSingleton<TimeProvider>(new ManualClock(LateSaturday)));
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730, AutoStart = false });
        Host.Accounts.Upsert(new AccountRecord { Username = "bob", AppId = 730, AutoStart = false });
        _accounts.Live["alice"] = _alice;
        _alice.Personas[FakeLiveAccount.Self] = "Alice";
    }

    public Task DisposeAsync() => _host?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    [Theory]
    [InlineData("GET", "checklist")]
    [InlineData("GET", "links")]
    [InlineData("GET", "schedule-preview")]
    [InlineData("GET", "profile")]
    [InlineData("PUT", "profile/name")]
    public async Task Route_UnknownAccount_Returns404(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"nobody/{path}", new { name = "Alice" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Checklist_OfAStoppedAccount_IsUnknownWithTheRecordedCredentialChanges()
    {
        await Host.Services.GetRequiredService<PerAccountStore<CredentialTimes>>()
            .UpdateAsync("bob", _ => new CredentialTimes(1_700_000_000, 0, 0));

        JsonElement checklist = await GetJsonAsync("bob/checklist");

        Assert.All(checklist.GetProperty("items").EnumerateArray(), item => Assert.Equal("unknown", item.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Null, checklist.GetProperty("steamLevel").ValueKind);
        JsonElement change = Assert.Single(checklist.GetProperty("credentialChanges").EnumerateArray());
        Assert.Equal(("password", 1_700_000_000L), (change.GetProperty("kind").GetString(), change.GetProperty("at").GetInt64()));
    }

    [Theory]
    [InlineData("", 12)]
    [InlineData("?timeZone=Not/AZone", 12)]
    [InlineData("?timeZone=Europe/ParisEurope/ParisEurope/ParisEurope/ParisEurope/ParisEurope/Paris", 12)]
    [InlineData("?timeZone=Europe/Paris", 13)]
    public async Task SchedulePreview_GivesSevenDaysFromTodayInTheViewersZoneElseUtc(string query, int firstDay)
    {
        JsonElement preview = await GetJsonAsync($"alice/schedule-preview{query}");

        Assert.Equal(
            Enumerable.Range(firstDay, 7).Select(day => $"2026-12-{day}"),
            preview.EnumerateArray().Select(day => day.GetProperty("date").GetString()));
    }

    [Fact]
    public async Task SchedulePreview_GivesEveryProfilesHoursOverTheLocalDay()
    {
        JsonElement preview = await GetJsonAsync("alice/schedule-preview?timeZone=Europe/Paris");

        JsonElement sunday = preview[0].GetProperty("hours");
        Assert.Equal(["Custom", "Human", "Nerd", "Shared"], sunday.EnumerateObject().Select(hours => hours.Name));
        Assert.Equal(24, sunday.GetProperty("Custom").GetDouble());
        Assert.Equal(
            Math.Round(BehaviorSchedule.InGameHours(
                new AccountRecord { Username = "alice" },
                BehaviorProfile.Nerd,
                new DateTime(2026, 12, 13),
                TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris")), 1),
            sunday.GetProperty("Nerd").GetDouble());
    }

    [Fact]
    public async Task AccountList_CarriesNoCheckToFixWhileNothingIsKnown()
    {
        JsonElement accounts = await GetJsonAsync(string.Empty);

        Assert.All(accounts.EnumerateArray(), account => Assert.Empty(account.GetProperty("checklistToFix").EnumerateArray()));
    }

    [Fact]
    public async Task Links_ListTheRecordedHistoryNewestFirst()
    {
        LinkHistory history = Host.Services.GetRequiredService<LinkHistory>();
        await history.RecordAsync("alice", new LinkEvent(LinkKind.Linked, 100, 200));
        await history.RecordAsync("alice", new LinkEvent(LinkKind.Relinked, 300, null));

        JsonElement links = await GetJsonAsync("alice/links");

        Assert.Equal(
            [("relinked", 300L, JsonValueKind.Null), ("linked", 100L, JsonValueKind.Number)],
            links.EnumerateArray().Select(link => (
                link.GetProperty("kind").GetString(),
                link.GetProperty("at").GetInt64(),
                link.GetProperty("tokenExpiresAt").ValueKind)));
    }

    [Fact]
    public async Task Delete_ForgetsTheLinkHistory()
    {
        LinkHistory history = Host.Services.GetRequiredService<LinkHistory>();
        await history.RecordAsync("bob", new LinkEvent(LinkKind.Linked, 100, null));

        using HttpResponseMessage response = await Host.Client.DeleteAsync(new Uri("/api/accounts/bob", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(history.Get("bob"));
    }

    [Fact]
    public async Task Checklist_ForAVisitor_LeavesOutTheEmailSteamGuardPhoneAndCredentialChanges()
    {
        await Host.Services.GetRequiredService<PerAccountStore<CredentialTimes>>()
            .UpdateAsync("alice", _ => new CredentialTimes(1_700_000_000, 1_700_000_000, 0));

        JsonElement checklist = await Host.ClientFor(Role.Visitor, "alice")
            .GetFromJsonAsync<JsonElement>(new Uri("/api/accounts/alice/checklist", UriKind.Relative));

        string?[] ids = [.. checklist.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString())];
        Assert.DoesNotContain("email", ids);
        Assert.DoesNotContain("steam-guard", ids);
        Assert.DoesNotContain("phone", ids);
        Assert.Contains("vac", ids);
        Assert.Equal(0, checklist.GetProperty("credentialChanges").GetArrayLength());
    }

    [Fact]
    public async Task Profile_ForAVisitor_HoldsTheNameWithoutPrivacy()
    {
        _alice.Privacy = new CPlayer_GetPrivacySettings_Response
        {
            privacy_settings = new CPrivacySettings { privacy_state = 3, privacy_state_inventory = 1 },
        };

        JsonElement profile = await Host.ClientFor(Role.Visitor, "alice")
            .GetFromJsonAsync<JsonElement>(new Uri("/api/accounts/alice/profile", UriKind.Relative));

        Assert.Equal(
            ("Alice", JsonValueKind.Null),
            (profile.GetProperty("personaName").GetString(), profile.GetProperty("privacy").ValueKind));
    }

    [Theory]
    [InlineData("alice/links")]
    [InlineData("alice/privacy")]
    [InlineData("alice/health")]
    [InlineData("alice/store")]
    public async Task SensitiveRead_ForAVisitor_Returns403(string path)
    {
        using HttpResponseMessage response = await Host.ClientFor(Role.Visitor, "alice")
            .GetAsync(new Uri($"/api/accounts/{path}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Profile_ReturnsTheNameAndPrivacy()
    {
        _alice.Privacy = new CPlayer_GetPrivacySettings_Response
        {
            privacy_settings = new CPrivacySettings { privacy_state = 3, privacy_state_inventory = 1 },
        };

        JsonElement profile = await GetJsonAsync("alice/profile");

        Assert.Equal("Alice", profile.GetProperty("personaName").GetString());
        Assert.Equal(
            ("public", "private"),
            (profile.GetProperty("privacy").GetProperty("profile").GetString(),
                profile.GetProperty("privacy").GetProperty("inventory").GetString()));
    }

    [Fact]
    public async Task Profile_SteamSilentOnPrivacy_ReturnsTheNameAlone()
    {
        JsonElement profile = await GetJsonAsync("alice/profile");

        Assert.Equal(JsonValueKind.Null, profile.GetProperty("privacy").ValueKind);
    }

    [Theory]
    [InlineData("GET", "profile")]
    [InlineData("PUT", "profile/name")]
    public async Task Profile_OfAStoppedAccount_Returns409(string method, string path)
    {
        using HttpResponseMessage response = await SendAsync(method, $"bob/{path}", new { name = "Bob" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bob is not running", await ErrorOf(response));
    }

    [Fact]
    public async Task Rename_SendsTheTrimmedNameAndLogsIt()
    {
        using HttpResponseMessage response = await RenameAsync("  Alice in Steamland ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("Alice in Steamland", (await JsonOf(response)).GetProperty("personaName").GetString());
        Assert.Equal(["Alice in Steamland"], _alice.Renames);
        Assert.Equal([("info", "Profile name change to “Alice in Steamland” sent to Steam")], _alice.Events);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("123456789012345678901234567890123")]
    [InlineData("tab\there")]
    public async Task Rename_InvalidName_Returns400AndSendsNothing(string? name)
    {
        using HttpResponseMessage response = await RenameAsync(name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AccountProfile.NameError, await ErrorOf(response));
        Assert.Empty(_alice.Renames);
    }

    [Fact]
    public async Task Rename_PastThreeEditsInTenMinutes_Returns429()
    {
        for (int index = 0; index < ProfileEdits.PermitsPerWindow; index++)
        {
            (await RenameAsync($"Alice {index}")).Dispose();
        }

        using HttpResponseMessage response = await RenameAsync("Alice again");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("at most 3 profile edits every 10 minutes — try again later", await ErrorOf(response));
        Assert.Equal(ProfileEdits.PermitsPerWindow, _alice.Renames.Count);
    }

    private Task<HttpResponseMessage> RenameAsync(string? name) =>
        SendAsync("PUT", "alice/profile/name", new { name });

    private Task<HttpResponseMessage> SendAsync(string method, string path, object body)
    {
        Uri uri = new($"/api/accounts/{path}", UriKind.Relative);
        return method == "GET" ? Host.Client.GetAsync(uri) : Host.Client.PutAsJsonAsync(uri, body);
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri($"/api/accounts/{path}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await JsonOf(response)).GetProperty("error").GetString();
}
