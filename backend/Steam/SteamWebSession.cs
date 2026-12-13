using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Presence.Authentication;
using SteamKit2;

namespace Presence.Steam;

/// <summary>Status and body of one store or community call.</summary>
internal sealed record SteamWebResponse(HttpStatusCode Status, string Body);

/// <summary>
/// The store/community web session of one logged-on account, opened the way
/// ArchiSteamFarm does it: an access token minted from the refresh token goes
/// in the <c>steamLoginSecure</c> cookie (<c>steamid64||token</c>), next to a
/// random <c>sessionid</c> that every form post repeats. Memory only: the
/// cookies are never logged, persisted, backed up or returned by the API.
/// </summary>
internal sealed class SteamWebSession(
    Func<CancellationToken, Task<string?>> mintLoginCookie,
    HttpClient? httpClient = null,
    TimeProvider? clock = null)
{
    // Cookies are set by hand per request, so nothing is kept in a shared jar;
    // redirects are not followed, so a bounce to the login page is visible.
    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    /// <summary>The cookies are a bearer credential: they only ever go to these hosts.</summary>
    private static readonly HashSet<string> AllowedHosts =
        new(["store.steampowered.com", "steamcommunity.com"], StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UnknownLifetime = TimeSpan.FromHours(1);
    private const int SessionIdBytes = 12;
    private const string TokenSeparator = "||";

    private readonly HttpClient _http = httpClient ?? SharedClient;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string _sessionId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SessionIdBytes));
    private volatile string? _loginCookie;
    private DateTimeOffset _renewAt;

    /// <summary>Drops the access token, so the next call mints a fresh one.</summary>
    public void Invalidate() => _loginCookie = null;

    public Task<SteamWebResponse?> GetAsync(Uri url, CancellationToken cancellationToken) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), cancellationToken);

    /// <summary>Posts a form with the session id added, as the store's own pages do.</summary>
    public Task<SteamWebResponse?> PostFormAsync(
        Uri url,
        IReadOnlyDictionary<string, string> form,
        CancellationToken cancellationToken) =>
        SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(
                    form.Append(new KeyValuePair<string, string>("sessionid", _sessionId))),
            },
            cancellationToken);

    /// <summary>
    /// Sends with the session cookies; a signed-out answer mints a new token
    /// and retries once. Null when no token could be minted.
    /// </summary>
    private async Task<SteamWebResponse?> SendAsync(
        Func<HttpRequestMessage> build,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpRequestMessage request = build();

            if (request.RequestUri is not { } uri || !AllowedHosts.Contains(uri.Host))
            {
                throw new ArgumentException(
                    $"Steam web session refused a call to {request.RequestUri?.Host}", nameof(build));
            }

            if (await LoginCookieAsync(cancellationToken).ConfigureAwait(false) is not { } login)
            {
                return null;
            }

            request.Headers.Add("Cookie", $"steamLoginSecure={login}; sessionid={_sessionId}");

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!IsSignedOut(response))
            {
                return new SteamWebResponse(
                    response.StatusCode,
                    await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }

            Invalidate();
        }

        return null;
    }

    /// <summary>A 401, or a redirect to the login page: the access token expired or was revoked.</summary>
    private static bool IsSignedOut(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Unauthorized
        || ((int)response.StatusCode is >= 300 and < 400
            && response.Headers.Location?.OriginalString.Contains("/login", StringComparison.OrdinalIgnoreCase) == true);

    private async Task<string?> LoginCookieAsync(CancellationToken cancellationToken)
    {
        if (_loginCookie is { } cookie && _clock.GetUtcNow() < _renewAt)
        {
            return cookie;
        }

        string? minted = await mintLoginCookie(cancellationToken).ConfigureAwait(false);

        if (minted is null)
        {
            return null;
        }

        int separator = minted.IndexOf(TokenSeparator, StringComparison.Ordinal);
        string accessToken = separator < 0 ? minted : minted[(separator + TokenSeparator.Length)..];

        _renewAt = (SteamTokens.GetExpiry(accessToken) ?? _clock.GetUtcNow() + UnknownLifetime) - RenewBefore;
        _loginCookie = minted;
        return minted;
    }
}

/// <summary>
/// The store's "Add to account" call for a free package — the only way Steam
/// hands out a free-to-keep promotion; the client session refuses those.
/// </summary>
internal static class StoreFreeLicense
{
    public static readonly IReadOnlyDictionary<string, string> Form =
        new Dictionary<string, string> { ["ajax"] = "true" };

    public const string RefusedReason = "the store refused it — not claimable by this account";

    private const int MaxErrorLength = 120;
    private const int MaxExcerptLength = 200;

    public static Uri UrlFor(uint packageId) =>
        new($"https://store.steampowered.com/freelicense/addfreelicense/{packageId}");

    /// <summary>
    /// Why a store claim did not show up in the license list. The store answers
    /// <c>[]</c>, <c>{"purchaseresultdetail": n}</c>, <c>{"error": "…"}</c> or
    /// nothing at all, so the license list is the proof and this only explains.
    /// </summary>
    public static string DescribeUnconfirmed(SteamWebResponse response) => response.Status switch
    {
        HttpStatusCode.Forbidden => RefusedReason,
        HttpStatusCode.TooManyRequests => "rate limited by the store, retry in a minute",
        HttpStatusCode.OK => DescribeBody(response.Body)
            ?? "the store accepted it but the license has not shown up yet — check the library in a minute",
        HttpStatusCode.InternalServerError => DescribeBody(response.Body)
            ?? "the store refused it (HTTP 500) — it may need a game the account does not own",
        HttpStatusCode.NotFound or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable =>
            "the store is unavailable right now, retry later",
        _ => $"the store answered HTTP {(int)response.Status}",
    };

    /// <summary>The start of a store answer on one line, short enough for a log.</summary>
    public static string Excerpt(string body)
    {
        string oneLine = string.Join(' ', body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length <= MaxExcerptLength ? oneLine : oneLine[..MaxExcerptLength];
    }

    private static string? DescribeBody(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("purchaseresultdetail", out JsonElement detail)
                && detail.ValueKind == JsonValueKind.Number
                && detail.TryGetInt32(out int code))
            {
                return DescribeDetail((EPurchaseResultDetail)code);
            }

            return root.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.String
                && error.GetString() is { Length: > 0 } text
                ? $"the store refused it: {text[..Math.Min(text.Length, MaxErrorLength)]}"
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string DescribeDetail(EPurchaseResultDetail detail) => detail switch
    {
        EPurchaseResultDetail.AlreadyPurchased => "already on the account",
        EPurchaseResultDetail.RateLimited => "rate limited by the store, retry in a minute",
        EPurchaseResultDetail.DoesNotOwnRequiredApp => "needs a base game the account does not own",
        EPurchaseResultDetail.InvalidPackage => "the store says this package cannot be claimed",
        _ => $"the store refused it ({detail})",
    };
}
