using System.Text;
using System.Text.Json;
using Presence.Authentication;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The token expiry drives the "this account is about to die" warnings, and it
/// is read out of a JWT written by Steam — so unreadable input must degrade to
/// "unknown", never to a wrong date.
/// </summary>
public class SteamTokensTests
{
    [Fact]
    public void Reads_the_expiry_out_of_a_refresh_token()
    {
        DateTimeOffset expiry = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(expiry, SteamTokens.GetExpiry(Jwt(expiry.ToUnixTimeSeconds())));
    }

    [Fact]
    public void Handles_base64url_payloads_without_padding()
    {
        // Steam sends unpadded base64url; a naive decode throws on these.
        string token = Jwt(1_800_000_000, subject: "76561198000000000??>>");

        Assert.Equal(
            DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), SteamTokens.GetExpiry(token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-token")]
    [InlineData("only.two")]
    [InlineData("a.b.c")]
    public void Unreadable_input_yields_null(string? token) =>
        Assert.Null(SteamTokens.GetExpiry(token));

    [Fact]
    public void A_payload_without_exp_yields_null()
    {
        string payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new { sub = "123" }));

        Assert.Null(SteamTokens.GetExpiry($"header.{payload}.signature"));
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("{\"exp\":\"soon\"}")]
    [InlineData("{\"exp\":1.5}")]
    [InlineData("{\"exp\":99999999999999}")]
    [InlineData("{\"exp\":-99999999999999}")]
    [InlineData("{not json")]
    public void A_payload_with_no_usable_exp_yields_null(string payload) =>
        Assert.Null(SteamTokens.GetExpiry($"header.{Encode(Encoding.UTF8.GetBytes(payload))}.signature"));

    [Fact]
    public void A_payload_that_is_not_base64_yields_null() =>
        Assert.Null(SteamTokens.GetExpiry("header.!!!.signature"));

    [Fact]
    public void Reads_the_steam_id_out_of_a_refresh_token() =>
        Assert.Equal(76561198000000042ul, SteamTokens.GetSteamId(Jwt(1_800_000_000, subject: "76561198000000042")));

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    [InlineData("{\"sub\":76561198000000042}")]
    [InlineData("{\"sub\":\"-1\"}")]
    [InlineData("{\"sub\":\"steam\"}")]
    [InlineData("{\"exp\":1}")]
    public void A_token_without_a_numeric_subject_has_no_steam_id(string? payload) =>
        Assert.Null(SteamTokens.GetSteamId(
            payload is null or "not-a-token" ? payload : $"header.{Encode(Encoding.UTF8.GetBytes(payload))}.signature"));

    /// <summary>A Steam-shaped refresh token; other tests sign accounts in with it.</summary>
    internal static string Jwt(long expiry, string subject = "76561198000000000")
    {
        string payload = Encode(
            JsonSerializer.SerializeToUtf8Bytes(new { sub = subject, exp = expiry }));

        return $"{Encode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\"}"))}.{payload}.signature";
    }

    internal static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
