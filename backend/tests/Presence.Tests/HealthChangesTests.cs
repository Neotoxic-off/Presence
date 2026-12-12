using Presence.Notifications;
using Presence.Steam;
using SteamKit2.Internal;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Health alerts must fire once on a real change and never on a restart's
/// first reading, or every reconnect would page the owner.
/// </summary>
public sealed class HealthChangesTests
{
    private static readonly AccountHealth Unknown = new();
    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Fact]
    public void First_reading_is_a_baseline_even_with_bans_and_limits()
    {
        HealthAlerts alerts = HealthChanges.Detect(Unknown, new AccountHealth(VacBannedApps: [730], IsLimited: true));

        Assert.Empty(alerts.NewVacBans);
        Assert.False(alerts.BecameLimited);
    }

    [Fact]
    public void A_ban_on_a_new_app_alerts_with_that_app_only()
    {
        HealthAlerts alerts = HealthChanges.Detect(
            new AccountHealth(VacBannedApps: [730]),
            new AccountHealth(VacBannedApps: [440, 730]));

        Assert.Equal(new uint[] { 440 }, alerts.NewVacBans);
    }

    [Fact]
    public void A_clean_account_getting_its_first_ban_alerts()
    {
        HealthAlerts alerts = HealthChanges.Detect(
            new AccountHealth(VacBannedApps: []),
            new AccountHealth(VacBannedApps: [730]));

        Assert.Equal(new uint[] { 730 }, alerts.NewVacBans);
    }

    [Fact]
    public void The_same_bans_reported_again_do_not_alert()
    {
        HealthAlerts alerts = HealthChanges.Detect(
            new AccountHealth(VacBannedApps: [730]),
            new AccountHealth(VacBannedApps: [730]));

        Assert.Empty(alerts.NewVacBans);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(null, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void Only_a_known_unlimited_account_turning_limited_alerts(bool? before, bool after, bool alerts)
    {
        HealthAlerts result = HealthChanges.Detect(
            new AccountHealth(IsLimited: before),
            new AccountHealth(IsLimited: after));

        Assert.Equal(alerts, result.BecameLimited);
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(null, false, false)]
    [InlineData(null, null, false)]
    public void Family_view_alerts_once_when_first_seen_on(bool? before, bool? after, bool alerts)
    {
        HealthAlerts result = HealthChanges.Detect(
            new AccountHealth(FamilyView: before),
            new AccountHealth(FamilyView: after));

        Assert.Equal(alerts, result.FamilyViewOn);
    }

    [Fact]
    public void Family_view_is_unknown_when_steam_does_not_answer() =>
        Assert.Null(HealthChanges.FamilyViewOf(null));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Family_view_follows_the_parental_settings(bool enabled, bool expected) =>
        Assert.Equal(expected, HealthChanges.FamilyViewOf(new CParental_GetParentalSettings_Response
        {
            settings = new ParentalSettings { is_enabled = enabled },
        }));

    [Fact]
    public void Family_view_without_settings_is_off() =>
        Assert.False(HealthChanges.FamilyViewOf(new CParental_GetParentalSettings_Response()));

    [Fact]
    public void Family_view_reaches_the_dashboard_as_camel_case()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new AccountHealth(FamilyView: true), WebJson);

        Assert.Contains("\"familyView\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wallet_change_never_alerts()
    {
        HealthAlerts alerts = HealthChanges.Detect(
            new AccountHealth(WalletCents: 500, WalletCurrency: "EUR", VacBannedApps: [], IsLimited: false),
            new AccountHealth(WalletCents: 0, WalletCurrency: "EUR", VacBannedApps: [], IsLimited: false));

        Assert.Empty(alerts.NewVacBans);
        Assert.False(alerts.BecameLimited);
    }

    [Theory]
    [InlineData(1234L, "EUR", null, "12.34 EUR")]
    [InlineData(1234L, "EUR", 1234L, "12.34 EUR")]
    [InlineData(1734L, "EUR", 1234L, "17.34 EUR (+5.00)")]
    [InlineData(734L, "USD", 1234L, "7.34 USD (−5.00)")]
    [InlineData(0L, null, null, "0.00")]
    public void Wallet_summary_shows_the_balance_and_the_change_since_the_last_recap(
        long cents, string? currency, long? previous, string expected)
    {
        string? summary = HealthChanges.WalletSummary(new AccountHealth(cents, currency), previous);

        Assert.Equal(expected, summary);
    }

    [Fact]
    public void Wallet_summary_is_null_while_the_balance_is_unknown()
    {
        Assert.Null(HealthChanges.WalletSummary(Unknown, 1234));
    }

    // AccountHealth and TokenHealth are internal: a public theory cannot take them, so it takes the case index.
    private static readonly (AccountHealth? Health, TokenHealth Token, string Expected, uint Color)[] RecapHealthCases =
    [
        (null, new TokenHealth(TokenHealth.Ok, null), "OK", DiscordNotifier.Green),
        (new AccountHealth(VacBannedApps: [], IsLimited: false), new TokenHealth(TokenHealth.Ok, 1_800_000_000), "OK", DiscordNotifier.Green),
        (new AccountHealth(VacBannedApps: [730, 440]), new TokenHealth(TokenHealth.Ok, null), "VAC ×2", DiscordNotifier.Red),
        (new AccountHealth(IsLimited: true), new TokenHealth(TokenHealth.Missing, null), "Limited · Login missing", DiscordNotifier.Orange),
        (null, new TokenHealth(TokenHealth.Expired, null), "Login expired", DiscordNotifier.Orange),
        (
            new AccountHealth(VacBannedApps: [730], IsLimited: true),
            new TokenHealth(TokenHealth.Expiring, 1_800_000_000),
            "VAC ×1 · Limited · Login expiring <t:1800000000:R>",
            DiscordNotifier.Red
        ),
    ];

    public static TheoryData<int> RecapHealth => new(Enumerable.Range(0, RecapHealthCases.Length));

    [Theory]
    [MemberData(nameof(RecapHealth))]
    public void Recap_health_line_lists_what_needs_a_look_or_says_ok(int index)
    {
        (AccountHealth? health, TokenHealth token, string expected, _) = RecapHealthCases[index];

        Assert.Equal(expected, HealthChanges.HealthLine(health, token));
    }

    [Theory]
    [MemberData(nameof(RecapHealth))]
    public void HealthColor_IsRedOnABanOrangeOnAnyOtherIssueElseGreen(int index)
    {
        (AccountHealth? health, TokenHealth token, _, uint color) = RecapHealthCases[index];

        Assert.Equal(color, HealthChanges.HealthColor(health, token));
    }

    [Fact]
    public void Detect_WhenTheBanListBecomesUnknown_RaisesNoBan()
    {
        HealthAlerts alerts = HealthChanges.Detect(new AccountHealth(VacBannedApps: [730]), Unknown);

        Assert.Empty(alerts.NewVacBans);
    }
}
