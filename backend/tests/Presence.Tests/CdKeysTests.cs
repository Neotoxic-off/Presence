using Presence.Steam.Activity;
using Xunit;

namespace Presence.Tests;

public sealed class CdKeysTests
{
    [Fact]
    public void Read_PastedKeys_SplitsTrimsUppercasesAndDropsDuplicates()
    {
        KeyInput input = CdKeys.Read(" aaaaa-bbbbb-ccccc,\r\nAAAAA-BBBBB-CCCCC ;\tDDDDD-EEEEE-FFFFF-GGGGG-HHHHH \n");

        Assert.Null(input.Error);
        Assert.Equal(["AAAAA-BBBBB-CCCCC", "DDDDD-EEEEE-FFFFF-GGGGG-HHHHH"], input.Keys);
    }

    [Fact]
    public void Read_UnicodeWhiteSpace_SeparatesKeys()
    {
        KeyInput input = CdKeys.Read("AAAAA-BBBBB-CCCCC\u00a0DDDDD-EEEEE-FFFFF\u0085GGGGG-HHHHH-IIIII");

        Assert.Null(input.Error);
        Assert.Equal(["AAAAA-BBBBB-CCCCC", "DDDDD-EEEEE-FFFFF", "GGGGG-HHHHH-IIIII"], input.Keys);
    }

    [Fact]
    public void Read_TenKeys_IsAccepted()
    {
        KeyInput input = CdKeys.Read(string.Join("\n", Enumerable.Range(0, CdKeys.MaxKeys).Select(KeyNumber)));

        Assert.Null(input.Error);
        Assert.Equal(CdKeys.MaxKeys, input.Keys.Count);
    }

    [Theory]
    [InlineData(null, "paste at least one key")]
    [InlineData("", "paste at least one key")]
    [InlineData(" \n\t ", "paste at least one key")]
    [InlineData("AAAAA-BBBBB-CCCCC\nhello-world", "not a Steam key: ******world")]
    [InlineData("AAAAA-BBBBB", "not a Steam key: ******BBBBB")]
    [InlineData("AAAAA-BBBBB-CCC!C", "not a Steam key: ************CCC!C")]
    public void Read_InvalidPaste_IsRefusedWithTheReason(string? pasted, string error)
    {
        KeyInput input = CdKeys.Read(pasted);

        Assert.Equal(error, input.Error);
        Assert.Empty(input.Keys);
    }

    [Fact]
    public void Read_ElevenKeys_IsRefused()
    {
        KeyInput input = CdKeys.Read(string.Join(" ", Enumerable.Range(0, CdKeys.MaxKeys + 1).Select(KeyNumber)));

        Assert.Equal("at most 10 keys at a time", input.Error);
    }

    [Fact]
    public void Read_TextOverTheLengthLimit_IsRefusedBeforeParsing()
    {
        KeyInput input = CdKeys.Read(new string(' ', CdKeys.MaxInputLength) + "AAAAA-BBBBB-CCCCC");

        Assert.Equal("at most 2000 characters at a time", input.Error);
    }

    [Fact]
    public void Read_ManyMalformedEntries_ListsOnlyTheFirstFive()
    {
        KeyInput input = CdKeys.Read("aaaaaa1 aaaaaa2 aaaaaa3 aaaaaa4 aaaaaa5 aaaaaa6");

        Assert.Equal("not a Steam key: **aaaa1, **aaaa2, **aaaa3, **aaaa4, **aaaa5", input.Error);
    }

    [Theory]
    [InlineData("AAAAA-BBBBB-CCCCC", "************CCCCC")]
    [InlineData("ABCDEF", "*BCDEF")]
    [InlineData("ABCDE", "*****")]
    [InlineData("AB", "**")]
    [InlineData("", "")]
    public void Mask_KeepsOnlyTheLastFiveCharacters(string key, string masked) =>
        Assert.Equal(masked, CdKeys.Mask(key));

    private static string KeyNumber(int number) => $"AAAAA-BBBBB-{number:D5}";
}
