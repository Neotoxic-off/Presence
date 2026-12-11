using System.Net;
using System.Net.Http.Json;
using Presence.Accounts;
using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>Bulk import over HTTP: what is created, what is skipped and why, and the per-call cap.</summary>
public sealed class ImportEndpointsTests : ApiTest
{
    private const string Path = "/api/accounts/import";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", Password = "old", AutoStart = false });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Import_WithoutText_Returns400(string? text)
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path, new { text });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("nothing to import", await ErrorOf(response));
    }

    [Fact]
    public async Task Import_WithoutAnyAccount_Returns400()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path, new { text = "hello world!\n???" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "no account found — expected 'username,password,shared_secret' lines or maFile JSON",
            await ErrorOf(response));
    }

    [Fact]
    public async Task Import_CreatesNewAccountsAndSkipsExistingOnes()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(
            Path, new { text = "alice,new\nbob,pw2,c2VjcmV0\ncarol,pw3" });

        ImportResponse result = await ResultOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equivalent(
            new ImportResponse(2, 1,
            [
                new ImportOutcome("alice", "skipped", "already exists"),
                new ImportOutcome("bob", "created", null),
                new ImportOutcome("carol", "created", "no shared secret — Steam Guard will be manual"),
            ]),
            result,
            strict: true);
        Assert.Equivalent(
            new { Password = "pw2", SharedSecret = "c2VjcmV0", AppId = 0u, AutoStart = false },
            Host.Accounts.Find("bob"));
        Assert.Equal("old", Host.Accounts.Find("alice")?.Password);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Import_AutoStartDefaultsToOff(bool? autoStart, bool expected)
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path, new { text = "bob,pw", autoStart });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Host.Accounts.Find("bob")?.AutoStart);
    }

    [Fact]
    public async Task Import_OfExactlyTheCap_CreatesEveryAccount()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path, new { text = Logins(200) });

        ImportResponse result = await ResultOf(response);
        Assert.Equal((200, 0, 200), (result.Created, result.Skipped, result.Results.Count));
    }

    [Fact]
    public async Task Import_OverTheCap_CreatesTheFirst200AndReportsTheRest()
    {
        using HttpResponseMessage response = await Host.Client.PostAsJsonAsync(Path, new { text = Logins(205) });

        ImportResponse result = await ResultOf(response);
        Assert.Equal((200, 1), (result.Created, result.Skipped));
        Assert.Equal(
            new ImportOutcome("+5 more", "skipped", "import is capped at 200 accounts per call"),
            result.Results[^1]);
    }

    private static async Task<ImportResponse> ResultOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<ImportResponse>()
            ?? throw new InvalidOperationException("import answered no body");

    private static string Logins(int count) =>
        string.Join('\n', Enumerable.Range(0, count).Select(index => $"user{index:D3},pw"));
}
