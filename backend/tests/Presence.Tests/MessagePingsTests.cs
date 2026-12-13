using Presence.Steam.Activity;
using SteamKit2;
using Xunit;

namespace Presence.Tests;

public sealed class MessagePingsTests
{
    private const ulong Friend = 76561198000000002;

    private readonly ManualClock _clock = new();
    private readonly MessagePings _pings;

    public MessagePingsTests() => _pings = new MessagePings(_clock);

    private static IncomingChat Message(string text = "hi", ulong friend = Friend) =>
        new(friend, EChatEntryType.ChatMsg, LocalEcho: false, text);

    [Theory]
    [InlineData(EChatEntryType.Typing)]
    [InlineData(EChatEntryType.InviteGame)]
    [InlineData(EChatEntryType.LeftConversation)]
    public void Accept_NotAMessage_IsIgnored(EChatEntryType type) =>
        Assert.Null(_pings.Accept(Message() with { Type = type }, includeText: true));

    [Fact]
    public void Accept_EchoOfTheAccountsOwnMessage_IsIgnored() =>
        Assert.Null(_pings.Accept(Message() with { LocalEcho = true }, includeText: true));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Accept_BlankMessage_IsIgnored(string text) =>
        Assert.Null(_pings.Accept(Message(text), includeText: true));

    [Fact]
    public void Accept_IgnoredTyping_DoesNotUseTheConversationsPing()
    {
        _pings.Accept(Message() with { Type = EChatEntryType.Typing }, includeText: false);

        Assert.NotNull(_pings.Accept(Message(), includeText: false));
    }

    [Fact]
    public void Accept_SecondMessageWithinTheWindow_IsIgnored()
    {
        _pings.Accept(Message(), includeText: false);
        _clock.Advance(MessagePings.PerConversation - TimeSpan.FromSeconds(1));

        Assert.Null(_pings.Accept(Message(), includeText: false));
    }

    [Fact]
    public void Accept_MessageAfterTheWindow_PingsAgain()
    {
        _pings.Accept(Message(), includeText: false);
        _clock.Advance(MessagePings.PerConversation);

        Assert.NotNull(_pings.Accept(Message(), includeText: false));
    }

    [Fact]
    public void Accept_AnotherConversation_PingsAtOnce()
    {
        _pings.Accept(Message(), includeText: false);

        Assert.Equal(Friend + 1, _pings.Accept(Message(friend: Friend + 1), includeText: false)?.FriendId);
    }

    [Fact]
    public void Accept_WithoutOptIn_LeavesTheTextOut()
    {
        MessagePing? ping = _pings.Accept(Message("secret plans"), includeText: false);

        Assert.Equal(new MessagePing(Friend, null), ping);
        Assert.Null(ping?.Fields);
    }

    [Fact]
    public void Accept_WithOptIn_QuotesTheTextEscaped()
    {
        MessagePing? ping = _pings.Accept(Message(" look at **this** [link](https://x) "), includeText: true);

        Assert.Equal([("Message", @"look at \*\*this\*\* \[link\]\(https://x\)")], ping?.Fields);
    }

    [Fact]
    public void Accept_LongText_IsShortened()
    {
        MessagePing? ping = _pings.Accept(Message(new string('a', MessagePings.MaxTextLength + 50)), includeText: true);

        Assert.Equal(new string('a', MessagePings.MaxTextLength - 1) + "…", ping?.Text);
    }

    [Fact]
    public void Description_EscapesTheNames() =>
        Assert.Equal(
            @"New message on **main\_account** from **\*Bob\***.",
            MessagePing.Description("main_account", "*Bob*"));
}
