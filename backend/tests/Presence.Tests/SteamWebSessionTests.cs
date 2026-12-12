using System.Net;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The web session carries a bearer credential: it must reach only Steam's
/// store and community, repeat its session id in forms, and renew itself when
/// Steam answers signed out.
/// </summary>
public sealed class SteamWebSessionTests
{
    private static readonly Uri BadgesUrl = new(BadgePage.UrlFor(7656, 1));

    private sealed class FakeSteam(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);

        public List<(string? Cookie, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Headers.TryGetValues("Cookie", out IEnumerable<string>? cookie)
                ? string.Join(";", cookie)
                : null, body));
            return _responses.Dequeue();
        }
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body) };

    private static (SteamWebSession Session, FakeSteam Steam, Func<int> Mints) Create(params HttpResponseMessage[] responses)
    {
        FakeSteam steam = new(responses);
        int mints = 0;
        SteamWebSession session = new(
            _ =>
            {
                mints++;
                return Task.FromResult<string?>($"7656||token{mints}");
            },
            new HttpClient(steam));
        return (session, steam, () => mints);
    }

    [Fact]
    public async Task Sends_the_login_cookie_and_repeats_the_session_id_in_forms()
    {
        (SteamWebSession session, FakeSteam steam, _) = Create(Answer(HttpStatusCode.OK, "[]"));

        SteamWebResponse? response = await session.PostFormAsync(
            StoreFreeLicense.UrlFor(42), StoreFreeLicense.Form, CancellationToken.None);

        Assert.Equal(new SteamWebResponse(HttpStatusCode.OK, "[]"), response);
        (string? cookie, string? body) = Assert.Single(steam.Requests);
        Assert.NotNull(cookie);
        Assert.NotNull(body);
        Assert.StartsWith("steamLoginSecure=7656||token1; sessionid=", cookie, StringComparison.Ordinal);
        string sessionId = cookie[(cookie.IndexOf("sessionid=", StringComparison.Ordinal) + "sessionid=".Length)..];
        Assert.Matches("^[0-9a-f]{24}$", sessionId);
        Assert.Equal($"ajax=true&sessionid={sessionId}", body);
    }

    [Fact]
    public async Task A_401_mints_a_new_token_and_retries_once()
    {
        (SteamWebSession session, FakeSteam steam, Func<int> mints) = Create(
            Answer(HttpStatusCode.Unauthorized),
            Answer(HttpStatusCode.OK, "page"));

        SteamWebResponse? response = await session.GetAsync(BadgesUrl, CancellationToken.None);

        Assert.Equal("page", response?.Body);
        Assert.Equal(2, mints());
        Assert.Contains("token2", steam.Requests[1].Cookie, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_redirect_to_the_login_page_twice_gives_up()
    {
        HttpResponseMessage Login()
        {
            HttpResponseMessage redirect = Answer(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://steamcommunity.com/login/home/?goto=badges");
            return redirect;
        }

        (SteamWebSession session, _, Func<int> mints) = Create(Login(), Login());

        Assert.Null(await session.GetAsync(BadgesUrl, CancellationToken.None));
        Assert.Equal(2, mints());
    }

    [Fact]
    public async Task The_token_is_reused_until_invalidated()
    {
        (SteamWebSession session, _, Func<int> mints) = Create(
            Answer(HttpStatusCode.OK), Answer(HttpStatusCode.OK), Answer(HttpStatusCode.OK));

        await session.GetAsync(BadgesUrl, CancellationToken.None);
        await session.GetAsync(BadgesUrl, CancellationToken.None);
        session.Invalidate();
        await session.GetAsync(BadgesUrl, CancellationToken.None);

        Assert.Equal(2, mints());
    }

    [Fact]
    public async Task No_token_means_no_request()
    {
        FakeSteam steam = new();
        SteamWebSession session = new(_ => Task.FromResult<string?>(null), new HttpClient(steam));

        Assert.Null(await session.GetAsync(BadgesUrl, CancellationToken.None));
        Assert.Empty(steam.Requests);
    }

    [Fact]
    public async Task Cookies_never_leave_for_another_host()
    {
        (SteamWebSession session, FakeSteam steam, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(
            () => session.GetAsync(new Uri("https://example.com/steal"), CancellationToken.None));
        Assert.Empty(steam.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[]", "the store accepted it but the license has not shown up yet — check the library in a minute")]
    [InlineData(HttpStatusCode.OK, """{"purchaseresultdetail":9}""", "already on the account")]
    [InlineData(HttpStatusCode.OK, """{"purchaseresultdetail":53}""", "rate limited by the store, retry in a minute")]
    [InlineData(HttpStatusCode.OK, """{"error":"Invalid package"}""", "the store refused it: Invalid package")]
    [InlineData(HttpStatusCode.OK, """{"purchaseresultdetail":"9","error":1}""", "the store accepted it but the license has not shown up yet — check the library in a minute")]
    [InlineData(HttpStatusCode.Forbidden, "", "the store refused it — not claimable by this account")]
    [InlineData(HttpStatusCode.InternalServerError, "oops", "the store refused it (HTTP 500) — it may need a game the account does not own")]
    [InlineData(HttpStatusCode.InternalServerError, """{"purchaseresultdetail":24}""", "needs a base game the account does not own")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", "the store is unavailable right now, retry later")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "rate limited by the store, retry in a minute")]
    [InlineData(HttpStatusCode.Conflict, "", "the store answered HTTP 409")]
    public void An_unconfirmed_store_claim_explains_itself(HttpStatusCode status, string body, string expected)
    {
        Assert.Equal(expected, StoreFreeLicense.DescribeUnconfirmed(new SteamWebResponse(status, body)));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("  <html>\r\n\t<body>Error</body>\n</html> ", "<html> <body>Error</body> </html>")]
    public void Excerpt_PutsTheStoreAnswerOnOneLine(string body, string expected)
    {
        Assert.Equal(expected, StoreFreeLicense.Excerpt(body));
    }

    [Fact]
    public void Excerpt_KeepsOnlyTheFirst200Characters()
    {
        Assert.Equal(new string('x', 200), StoreFreeLicense.Excerpt(new string('x', 500)));
    }
}
