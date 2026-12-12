using System.Net;
using Presence.Steam;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The store's answer to a free-license post is erratic; only the package
/// showing up in Steam's license list proves the claim.
/// </summary>
public sealed class StoreLicenseClaimerTests
{
    private const uint Package = 5001;
    private const int ConfirmPolls = 20;

    private readonly List<TimeSpan> _waits = [];
    private int _posts;

    private StoreLicenseClaimer NewClaimer(Func<Task<SteamWebResponse?>> post, Action<int>? onWait = null) =>
        new(
            _ =>
            {
                _posts++;
                return post();
            },
            wait =>
            {
                _waits.Add(wait);
                onWait?.Invoke(_waits.Count);
                return Task.CompletedTask;
            },
            Logger.None);

    private static Task<SteamWebResponse?> Answer(HttpStatusCode status, string body = "[]") =>
        Task.FromResult<SteamWebResponse?>(new SteamWebResponse(status, body));

    [Fact]
    public async Task Claim_is_confirmed_once_the_license_list_holds_the_package()
    {
        StoreLicenseClaimer? claimer = null;
        claimer = NewClaimer(
            () => Answer(HttpStatusCode.OK),
            waits => { if (waits == 3) claimer?.SetOwnedPackages([Package]); });

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Null(failure);
        Assert.Equal(3, _waits.Count);
    }

    [Fact]
    public async Task Ok_never_confirmed_by_the_license_list_is_not_counted()
    {
        StoreLicenseClaimer claimer = NewClaimer(() => Answer(HttpStatusCode.OK));

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal(StoreFreeLicense.DescribeUnconfirmed(new SteamWebResponse(HttpStatusCode.OK, "[]")), failure);
        Assert.Equal(ConfirmPolls, _waits.Count);
    }

    [Fact]
    public async Task A_package_already_held_is_not_posted()
    {
        StoreLicenseClaimer claimer = NewClaimer(() => Answer(HttpStatusCode.OK));
        claimer.SetOwnedPackages([Package]);

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal("already on the account", failure);
        Assert.Equal(0, _posts);
    }

    [Fact]
    public async Task A_refused_post_is_explained_without_polling()
    {
        StoreLicenseClaimer claimer = NewClaimer(() => Answer(HttpStatusCode.Forbidden));

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal("the store refused it — not claimable by this account", failure);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task ClaimAsync_StoreError_LogsTheStatusAndTheStartOfTheAnswerOnOneLine()
    {
        LogCapture log = new();
        StoreLicenseClaimer claimer = new(
            _ => Answer(HttpStatusCode.InternalServerError, "<html>\n  <body>Server error</body>\n</html>"),
            _ => Task.CompletedTask,
            log.Logger);

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal("the store refused it (HTTP 500) — it may need a game the account does not own", failure);
        Assert.Equal(
            ["Store claim of package 5001 answered HTTP 500: \"<html> <body>Server error</body> </html>\""],
            log.Messages(LogEventLevel.Warning));
    }

    [Fact]
    public async Task ClaimAsync_ConfirmedClaim_LogsNoWarning()
    {
        LogCapture log = new();
        StoreLicenseClaimer? claimer = null;
        claimer = new(
            _ =>
            {
                claimer?.SetOwnedPackages([Package]);
                return Answer(HttpStatusCode.OK);
            },
            _ => Task.CompletedTask,
            log.Logger);

        await claimer.ClaimAsync(Package);

        Assert.Empty(log.Messages(LogEventLevel.Warning));
    }

    [Fact]
    public async Task No_web_session_is_reported()
    {
        StoreLicenseClaimer claimer = NewClaimer(() => Task.FromResult<SteamWebResponse?>(null));

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal("could not open a store session for this account", failure);
    }

    public static TheoryData<Exception> NetworkFailures => new()
    {
        new HttpRequestException("down"),
        new TaskCanceledException("HttpClient.Timeout"),
    };

    [Theory]
    [MemberData(nameof(NetworkFailures))]
    public async Task An_unreachable_store_asks_for_a_retry(Exception exception)
    {
        StoreLicenseClaimer claimer = NewClaimer(() => Task.FromException<SteamWebResponse?>(exception));

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Equal("the store could not be reached, retry later", failure);
    }

    [Fact]
    public async Task ClaimAsync_LicenseArrivingWhileTheStoreErrors_CountsAsClaimed()
    {
        StoreLicenseClaimer? claimer = null;
        claimer = NewClaimer(() =>
        {
            claimer?.SetOwnedPackages([Package]);
            return Answer(HttpStatusCode.InternalServerError, "");
        });

        string? failure = await claimer.ClaimAsync(Package);

        Assert.Null(failure);
        Assert.Empty(_waits);
    }
}
