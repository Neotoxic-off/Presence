using Presence.Api;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Bulk import eats whatever the user pastes: CSV, maFiles, or both at once.
/// Everything that isn't an account has to be ignored rather than turned into
/// a bogus one.
/// </summary>
public class ImportParserTests
{
    [Fact]
    public void Reads_csv_lines()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            username,password,shared_secret
            farmer_one,hunter2,c2VjcmV0
            farmer_two,pass word
            """);

        Assert.Equal(2, entries.Count);
        Assert.Equal("farmer_one", entries[0].Username);
        Assert.Equal("hunter2", entries[0].Password);
        Assert.Equal("c2VjcmV0", entries[0].SharedSecret);
        Assert.Null(entries[1].SharedSecret);
    }

    [Fact]
    public void Accepts_semicolons_and_skips_comments()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            # exported from the old box
            farmer_one;hunter2;c2VjcmV0
            """);

        ImportEntry entry = Assert.Single(entries);
        Assert.Equal("hunter2", entry.Password);
    }

    [Fact]
    public void Reads_a_maFile()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            {
              "shared_secret": "c2VjcmV0",
              "serial_number": "1234",
              "account_name": "farmer_one"
            }
            """);

        ImportEntry entry = Assert.Single(entries);
        Assert.Equal("farmer_one", entry.Username);
        Assert.Equal("c2VjcmV0", entry.SharedSecret);
        Assert.Null(entry.Password);
    }

    [Fact]
    public void Reads_several_maFiles_pasted_back_to_back()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            {"account_name": "one", "shared_secret": "a"}
            {"account_name": "two", "shared_secret": "b"}
            """);

        Assert.Equal(["one", "two"], entries.Select(entry => entry.Username));
    }

    [Fact]
    public void Merges_a_maFile_with_the_csv_line_carrying_the_password()
    {
        // maFiles hold no password: the two halves have to end up on one account.
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            {"account_name": "farmer_one", "shared_secret": "c2VjcmV0"}
            farmer_one,hunter2
            """);

        ImportEntry entry = Assert.Single(entries);
        Assert.Equal("hunter2", entry.Password);
        Assert.Equal("c2VjcmV0", entry.SharedSecret);
    }

    [Fact]
    public void Json_punctuation_never_becomes_an_account()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """
            {
              "account_name": "farmer_one",
              "shared_secret": "c2VjcmV0"
            }
            """);

        Assert.Equal(["farmer_one"], entries.Select(entry => entry.Username));
    }

    [Fact]
    public void Ignores_junk()
    {
        Assert.Empty(ImportParser.Parse("hello world!\n\n???\n"));
    }

    [Theory]
    [InlineData("username,password,shared_secret\nbob,pw", "bob")]
    [InlineData("USERNAME;PASSWORD\nbob;pw", "bob")]
    [InlineData("username_bob,pw", "username_bob")]
    [InlineData("usernames,pw", "usernames")]
    public void Skips_only_a_header_row_not_a_login_starting_with_username(string text, string expected)
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(text);

        Assert.Equal([expected], entries.Select(entry => entry.Username));
    }

    [Theory]
    [InlineData("""{"account_name":"../evil","shared_secret":"c2VjcmV0"}""")]
    [InlineData("""{"account_name":"ab","shared_secret":"c2VjcmV0"}""")]
    [InlineData("""{"account_name":" ","shared_secret":"c2VjcmV0"}""")]
    [InlineData("""{"shared_secret":"c2VjcmV0"}""")]
    public void Drops_a_maFile_whose_account_name_is_not_a_steam_login(string text)
    {
        Assert.Empty(ImportParser.Parse(text));
    }

    [Theory]
    [InlineData("""{"account_name": "farmer_one", "shared_secret": }""")]
    [InlineData("""{"account_name": 42}""")]
    [InlineData("""[1, 2]""")]
    public void A_broken_json_block_yields_no_account(string text)
    {
        Assert.Empty(ImportParser.Parse(text));
    }

    [Fact]
    public void Braces_and_escaped_quotes_inside_strings_do_not_split_a_maFile()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """{"note":"a } \" { b","account_name":"farmer_one","shared_secret":" c2VjcmV0 "}""");

        ImportEntry entry = Assert.Single(entries);
        Assert.Equal(("farmer_one", "c2VjcmV0"), (entry.Username, entry.SharedSecret));
    }

    [Fact]
    public void A_maFile_without_shared_secret_imports_with_manual_guard()
    {
        ImportEntry entry = Assert.Single(ImportParser.Parse("""{"account_name":"farmer_one","shared_secret":" "}"""));

        Assert.Null(entry.SharedSecret);
    }

    [Fact]
    public void A_stray_closing_brace_does_not_hide_the_next_maFile()
    {
        IReadOnlyList<ImportEntry> entries = ImportParser.Parse(
            """} {"account_name":"farmer_one","shared_secret":"c2VjcmV0"}""");

        Assert.Equal(["farmer_one"], entries.Select(entry => entry.Username));
    }

    [Theory]
    [InlineData("bob, ,  ,,")]
    [InlineData("bob")]
    [InlineData("bob,")]
    public void Missing_or_blank_fields_read_as_null(string text)
    {
        ImportEntry entry = Assert.Single(ImportParser.Parse(text));

        Assert.Equal(("bob", (string?)null, (string?)null), (entry.Username, entry.Password, entry.SharedSecret));
    }

    [Fact]
    public void A_second_line_for_the_same_login_only_fills_the_gaps()
    {
        ImportEntry entry = Assert.Single(ImportParser.Parse("bob,first\nBOB,second,c2VjcmV0"));

        Assert.Equal(("bob", "first", "c2VjcmV0"), (entry.Username, entry.Password, entry.SharedSecret));
    }
}
