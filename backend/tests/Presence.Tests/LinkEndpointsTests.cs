using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Security;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// QR linking over HTTP with Steam replaced by <see cref="FakeQrLogin"/> and a
/// manual clock: the contract, the limits, expiry and the re-link rules.
/// </summary>
public sealed class LinkEndpointsTests : IAsyncLifetime
{
    private const string FirstChallenge = "https://s.team/q/1/first";
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly FakeQrLogin _steam = new();
    private readonly ManualClock _clock = new();
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync(replaceServices: services =>
        {
            services.AddSingleton<ISteamQrLogin>(_steam);
            services.AddSingleton<TimeProvider>(_clock);
        });
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AppId = 730, AutoStart = false });
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Start_ReturnsAnIdAQrPngAndTheExpiry()
    {
        using HttpResponseMessage response = await StartAsync(null);

        JsonElement body = await JsonOf(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("id").GetString()));
        Assert.Equal(PngSignature, Png(body.GetProperty("qrImage").GetString()).Take(8));
        Assert.Equal(ManualClock.Start.AddMinutes(3), body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Start_ForAnUnknownAccount_Returns404()
    {
        using HttpResponseMessage response = await StartAsync("nobody");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _steam.Logins);
    }

    [Fact]
    public async Task Start_WithFiveLinksPending_Returns429()
    {
        for (int index = 0; index < QrLinkSessions.MaxPending; index++)
        {
            (await StartAsync(null)).Dispose();
        }

        using HttpResponseMessage response = await StartAsync(null);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("5 QR links are already pending — finish or cancel one first", await ErrorOf(response));
    }

    [Fact]
    public async Task Start_AfterThePendingLinksExpired_IsAllowedAgain()
    {
        for (int index = 0; index < QrLinkSessions.MaxPending; index++)
        {
            (await StartAsync(null)).Dispose();
        }

        _clock.Advance(QrLinkSessions.Lifetime);
        using HttpResponseMessage response = await StartAsync(null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Start_WhenSteamFailsBeforeAQrCode_Returns502AndKeepsNothing()
    {
        _steam.FailBeforeQr = new IOException("no CM server");

        using HttpResponseMessage response = await StartAsync(null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("Steam QR login failed: no CM server", await ErrorOf(response));
    }

    [Fact]
    public async Task Get_OfAnUnknownId_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(LinkUri("nope"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_WhilePending_ReturnsTheCurrentQrCode()
    {
        string id = await StartedIdAsync(null);
        JsonElement before = await GetLinkAsync(id);

        _steam.Rotate("https://s.team/q/1/second");
        JsonElement after = await GetLinkAsync(id);

        Assert.Equal(("pending", JsonValueKind.Null), (after.GetProperty("status").GetString(), after.GetProperty("username").ValueKind));
        Assert.NotEqual(before.GetProperty("qrImage").GetString(), after.GetProperty("qrImage").GetString());
        Assert.Equal(PngSignature, Png(after.GetProperty("qrImage").GetString()).Take(8));
    }

    [Fact]
    public async Task Get_AfterThreeMinutes_IsExpiredAndTheLoginIsAbandoned()
    {
        string id = await StartedIdAsync(null);

        _clock.Advance(QrLinkSessions.Lifetime);
        JsonElement link = await GetLinkAsync(id);

        Assert.Equal("expired", link.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, link.GetProperty("qrImage").ValueKind);
        Assert.True(_steam.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Get_AfterTheRetention_ForgetsTheLink()
    {
        string id = await StartedIdAsync(null);

        _clock.Advance(QrLinkSessions.Lifetime + QrLinkSessions.Retention);
        using HttpResponseMessage response = await Host.Client.GetAsync(LinkUri(id));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_CancelsTheLoginAndForgetsTheLink()
    {
        string id = await StartedIdAsync(null);

        using HttpResponseMessage deleted = await Host.Client.DeleteAsync(LinkUri(id));
        using HttpResponseMessage read = await Host.Client.GetAsync(LinkUri(id));

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.True(_steam.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Delete_OfAnUnknownId_Returns404()
    {
        using HttpResponseMessage response = await Host.Client.DeleteAsync(LinkUri("nope"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Approval_OfANewAccount_CreatesItBareWithItsToken()
    {
        _steam.ApproveAs = "bob";

        JsonElement link = await GetLinkAsync(await StartedIdAsync(null));

        AccountRecord? bob = Host.Accounts.Find("bob");
        Assert.Equal(
            ("linked", "bob", JsonValueKind.Null, JsonValueKind.Null),
            (link.GetProperty("status").GetString(),
                link.GetProperty("username").GetString(),
                link.GetProperty("qrImage").ValueKind,
                link.GetProperty("error").ValueKind));
        Assert.Equal((0u, true, OnlineStatus.Auto), (bob?.AppId, bob?.AutoStart, bob?.OnlineStatus));
        Assert.Equal("refresh-bob", StoredToken("bob"));
    }

    [Fact]
    public async Task Approval_WhenTheTokenCannotBeSaved_FailsAndCreatesNoAccount()
    {
        _steam.ApproveAs = "bob";
        Directory.CreateDirectory(Path.Combine(Host.DataDirectory, "tokens", "bob.token"));

        JsonElement link = await GetLinkAsync(await StartedIdAsync(null));

        Assert.Equal(
            ("failed", "the refresh token of 'bob' could not be saved to disk", JsonValueKind.Null),
            (link.GetProperty("status").GetString(), link.GetProperty("error").GetString(), link.GetProperty("username").ValueKind));
        Assert.Null(Host.Accounts.Find("bob"));
    }

    [Theory]
    [InlineData(null, "ALICE")]
    [InlineData("alice", "alice")]
    [InlineData("ALICE", "Alice")]
    public async Task Approval_OfAStoredAccount_ReplacesItsTokenAndKeepsItsSettings(string? requested, string approvedAs)
    {
        _steam.ApproveAs = approvedAs;

        JsonElement link = await GetLinkAsync(await StartedIdAsync(requested));

        Assert.Equal(("linked", "alice"), (link.GetProperty("status").GetString(), link.GetProperty("username").GetString()));
        Assert.Equal(730u, Assert.Single(Host.Accounts.GetAll()).AppId);
        Assert.Equal($"refresh-{approvedAs}", StoredToken("alice"));
    }

    [Fact]
    public async Task Relink_ApprovedByAnotherSteamAccount_FailsAndStoresNothing()
    {
        _steam.ApproveAs = "mallory";

        JsonElement link = await GetLinkAsync(await StartedIdAsync("alice"));

        Assert.Equal(
            ("failed", "the QR code was approved by Steam account 'mallory', not 'alice'", JsonValueKind.Null),
            (link.GetProperty("status").GetString(), link.GetProperty("error").GetString(), link.GetProperty("qrImage").ValueKind));
        Assert.Null(Host.Accounts.Find("mallory"));
        Assert.Null(StoredToken("alice"));
        Assert.Null(StoredToken("mallory"));
    }

    [Fact]
    public async Task Relink_ApprovedByAnotherSteamId_FailsAndKeepsTheStoredToken()
    {
        string stored = SteamTokensTests.Jwt(1_900_000_000, subject: "76561198000000001");
        SaveToken("alice", stored);
        _steam.ApproveAs = "alice";
        _steam.RefreshToken = SteamTokensTests.Jwt(1_900_000_000, subject: "76561198000000002");

        JsonElement link = await GetLinkAsync(await StartedIdAsync("alice"));

        Assert.Equal(
            ("failed", "the QR code was approved by another Steam account (SteamID 76561198000000002) than the one linked to 'alice' (SteamID 76561198000000001); nothing was changed"),
            (link.GetProperty("status").GetString(), link.GetProperty("error").GetString()));
        Assert.Equal(stored, StoredToken("alice"));
        Assert.Empty(History.Get("alice"));
    }

    [Fact]
    public async Task Relink_BySameSteamId_ReplacesTheTokenAndRecordsTheRelinkWithItsExpiry()
    {
        SaveToken("alice", SteamTokensTests.Jwt(1_800_000_000, subject: "76561198000000001"));
        _steam.ApproveAs = "alice";
        _steam.RefreshToken = SteamTokensTests.Jwt(1_900_000_000, subject: "76561198000000001");

        JsonElement link = await GetLinkAsync(await StartedIdAsync("alice"));

        Assert.Equal("linked", link.GetProperty("status").GetString());
        Assert.Equal(_steam.RefreshToken, StoredToken("alice"));
        Assert.Equal(
            [new LinkEvent(LinkKind.Relinked, ManualClock.Start.ToUnixTimeSeconds(), 1_900_000_000)],
            History.Get("alice"));
    }

    [Fact]
    public async Task Approval_OfANewAccount_RecordsTheFirstLink()
    {
        _steam.ApproveAs = "bob";

        await GetLinkAsync(await StartedIdAsync(null));

        Assert.Equal([new LinkEvent(LinkKind.Linked, ManualClock.Start.ToUnixTimeSeconds(), null)], History.Get("bob"));
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("../evil")]
    public async Task Approval_WithAnAccountNameThatCannotBeStored_Fails(string accountName)
    {
        _steam.ApproveAs = accountName;

        JsonElement link = await GetLinkAsync(await StartedIdAsync(null));

        Assert.Equal("failed", link.GetProperty("status").GetString());
        Assert.Equal($"Steam account name '{accountName}' cannot be stored", link.GetProperty("error").GetString());
        Assert.Equal("alice", Assert.Single(Host.Accounts.GetAll()).Username);
    }

    [Fact]
    public async Task Approval_RefusedBySteamAfterTheQrCode_Fails()
    {
        _steam.FailAfterQr = new TimeoutException("poll timed out");

        JsonElement link = await GetLinkAsync(await StartedIdAsync(null));

        Assert.Equal(
            ("failed", "Steam QR login failed: poll timed out"),
            (link.GetProperty("status").GetString(), link.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Start_DoesNotCountFinishedLinksAsPending()
    {
        _steam.ApproveAs = "bob";

        for (int index = 0; index < QrLinkSessions.MaxPending; index++)
        {
            (await StartAsync(null)).Dispose();
        }

        using HttpResponseMessage response = await StartAsync(null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Uri LinkUri(string id) => new($"/api/links/{id}", UriKind.Relative);

    private static byte[] Png(string? dataUrl)
    {
        const string Prefix = "data:image/png;base64,";
        Assert.NotNull(dataUrl);
        Assert.StartsWith(Prefix, dataUrl, StringComparison.Ordinal);
        return Convert.FromBase64String(dataUrl[Prefix.Length..]);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await JsonOf(response)).GetProperty("error").GetString();

    private Task<HttpResponseMessage> StartAsync(string? username) =>
        Host.Client.PostAsJsonAsync("/api/links", new { username });

    private async Task<string> StartedIdAsync(string? username)
    {
        using HttpResponseMessage response = await StartAsync(username);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("id").GetString() ?? throw new InvalidOperationException("no id");
    }

    private async Task<JsonElement> GetLinkAsync(string id)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync(LinkUri(id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    private LinkHistory History => Host.Services.GetRequiredService<LinkHistory>();

    private void SaveToken(string username, string token) =>
        Assert.True(new FileTokenStore(
            Path.Combine(Host.DataDirectory, "tokens", $"{username}.token"),
            new SecretCipher("test-key", Logger.None),
            Logger.None).Save(token));

    private string? StoredToken(string username) =>
        new FileTokenStore(
            Path.Combine(Host.DataDirectory, "tokens", $"{username}.token"),
            new SecretCipher("test-key", Logger.None),
            Logger.None).Load();

    /// <summary>
    /// Steam's QR login: shows a first code, then waits forever unless told to
    /// approve or fail, which it does at once so the POST returns with the outcome.
    /// </summary>
    private sealed class FakeQrLogin : ISteamQrLogin
    {
        private Action<string>? _showChallenge;

        public Exception? FailBeforeQr { get; set; }

        public Exception? FailAfterQr { get; set; }

        public string? ApproveAs { get; set; }

        /// <summary>The refresh token Steam hands out on approval; null = a plain "refresh-name".</summary>
        public string? RefreshToken { get; set; }

        public int Logins { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public void Rotate(string challengeUrl) => _showChallenge?.Invoke(challengeUrl);

        public Task<SteamLogin> LoginAsync(Action<string> showChallenge, CancellationToken cancellationToken)
        {
            Logins++;
            LastToken = cancellationToken;

            if (FailBeforeQr is { } early)
            {
                return Task.FromException<SteamLogin>(early);
            }

            _showChallenge = showChallenge;
            showChallenge(FirstChallenge);

            if (FailAfterQr is { } late)
            {
                return Task.FromException<SteamLogin>(late);
            }

            return ApproveAs is { } accountName
                ? Task.FromResult(new SteamLogin(accountName, RefreshToken ?? $"refresh-{accountName}"))
                : new TaskCompletionSource<SteamLogin>().Task.WaitAsync(cancellationToken);
        }
    }
}
