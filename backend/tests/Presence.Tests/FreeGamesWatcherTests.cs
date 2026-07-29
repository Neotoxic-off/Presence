using System.Text.Json;
using Presence.Steam;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// The store search answers with rendered rows wrapped in JSON; the app ids we
/// pull out of it are what later gets price-checked and claimed, so a parsing
/// slip would silently mean "nothing is free today".
/// </summary>
public class FreeGamesWatcherTests
{
    [Fact]
    public void Reads_app_ids_out_of_the_search_envelope()
    {
        string response = Envelope(
            """
            <a href="https://store.steampowered.com/app/440/" data-ds-appid="440">
              <span class="title">Team Fortress 2</span>
            </a>
            <a href="https://store.steampowered.com/app/570/" data-ds-appid="570">
              <span class="title">Dota 2</span>
            </a>
            """);

        Assert.Equal([440u, 570u], FreeGamesWatcher.ParseCandidates(response));
    }

    [Fact]
    public void Deduplicates_rows_pointing_at_the_same_game()
    {
        string response = Envelope(
            """<a data-ds-appid="440"></a><a data-ds-appid="440"></a>""");

        Assert.Equal([440u], FreeGamesWatcher.ParseCandidates(response));
    }

    [Fact]
    public void Ignores_bundle_rows_that_carry_no_app_id()
    {
        string response = Envelope(
            """<a data-ds-bundleid="1234"></a><a data-ds-appid="730"></a>""");

        Assert.Equal([730u], FreeGamesWatcher.ParseCandidates(response));
    }

    [Fact]
    public void Falls_back_to_scanning_raw_html()
    {
        // The endpoint occasionally answers with the page itself, not the envelope.
        Assert.Equal(
            [220u],
            FreeGamesWatcher.ParseCandidates("""<div data-ds-appid="220">Half-Life 2</div>"""));
    }

    [Fact]
    public void An_empty_result_list_yields_nothing()
    {
        Assert.Empty(FreeGamesWatcher.ParseCandidates(Envelope("<div>No results</div>")));
    }

    private static string Envelope(string html) =>
        JsonSerializer.Serialize(new { success = 1, results_html = html, total_count = 2 });
}
