using System.Net;
using System.Text;
using Presence.Accounts;
using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// PUT is a partial update: a field the client leaves out keeps its stored
/// value, so a form that never shows the title or the farming toggle cannot
/// wipe them.
/// </summary>
public sealed class AccountUpdateTests : IAsyncLifetime
{
    private ApiHost? _host;

    private ApiHost Host => _host ?? throw new InvalidOperationException("host not started");

    public async Task InitializeAsync()
    {
        _host = await ApiHost.StartAsync();
        Host.Accounts.Upsert(new AccountRecord
        {
            Username = "alice",
            AppId = 730,
            AutoStart = false,
            CustomGameTitle = "Idling",
            FarmCards = true,
        });
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("{}", "Idling", true)]
    [InlineData("""{"customGameTitle":null}""", "Idling", true)]
    [InlineData("""{"customGameTitle":""}""", null, true)]
    [InlineData("""{"customGameTitle":"   "}""", null, true)]
    [InlineData("""{"customGameTitle":"  Farming cards  "}""", "Farming cards", true)]
    [InlineData("""{"farmCards":false}""", "Idling", false)]
    [InlineData("""{"farmCards":true,"customGameTitle":""}""", null, true)]
    public async Task Put_keeps_absent_fields_and_applies_sent_ones(
        string json, string? expectedTitle, bool expectedFarmCards)
    {
        using HttpResponseMessage response = await PutAsync(json);

        AccountRecord? stored = Host.Accounts.Find("alice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedTitle, stored?.CustomGameTitle);
        Assert.Equal(expectedFarmCards, stored?.FarmCards);
    }

    public static TheoryData<string> InvalidTitles => new()
    {
        new string('x', CustomGameTitle.MaxLength + 1),
        "line\nbreak",
        "esc\u001b[31m",
    };

    [Theory]
    [MemberData(nameof(InvalidTitles))]
    public async Task Put_refuses_a_long_or_control_title_and_keeps_the_stored_one(string title)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new { customGameTitle = title, farmCards = false });

        using HttpResponseMessage response = await PutAsync(json);

        AccountRecord? stored = Host.Accounts.Find("alice");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("customGameTitle", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("Idling", stored?.CustomGameTitle);
        Assert.True(stored?.FarmCards);
    }

    private async Task<HttpResponseMessage> PutAsync(string json)
    {
        using StringContent body = new(json, Encoding.UTF8, "application/json");
        return await Host.Client.PutAsync(new Uri("/api/accounts/alice", UriKind.RelativeOrAbsolute), body);
    }
}
