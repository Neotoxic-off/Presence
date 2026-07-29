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
}
