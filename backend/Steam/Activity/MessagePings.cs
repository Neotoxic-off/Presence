using System.Text;
using SteamKit2;

namespace Presence.Steam.Activity;

/// <summary>One chat event from a friend, whichever Steam message carried it.</summary>
internal sealed record IncomingChat(ulong FriendId, EChatEntryType Type, bool LocalEcho, string Text);

/// <summary>A "new message" notification to send; <paramref name="Text"/> only when the account opted in.</summary>
internal sealed record MessagePing(ulong FriendId, string? Text)
{
    public const string Title = "New message";

    public static string Description(string account, string friend) =>
        $"New message on **{DiscordText.Escape(account)}** from **{DiscordText.Escape(friend)}**.";

    public IReadOnlyList<(string Name, string Value)>? Fields => Text is null ? null : [("Message", DiscordText.Escape(Text))];
}

/// <summary>
/// Decides which private messages ping: real messages only (no typing, no
/// echo of the account's own messages), at most one per conversation per
/// <see cref="PerConversation"/>. Reading a message here never marks it read on Steam.
/// </summary>
internal sealed class MessagePings(TimeProvider clock)
{
    public static readonly TimeSpan PerConversation = TimeSpan.FromMinutes(10);
    public const int MaxTextLength = 200;

    private readonly Lock _gate = new();
    private readonly Dictionary<ulong, DateTimeOffset> _lastPing = [];

    public MessagePing? Accept(IncomingChat chat, bool includeText)
    {
        if (chat.Type != EChatEntryType.ChatMsg || chat.LocalEcho || string.IsNullOrWhiteSpace(chat.Text))
        {
            return null;
        }

        DateTimeOffset now = clock.GetUtcNow();

        lock (_gate)
        {
            if (_lastPing.TryGetValue(chat.FriendId, out DateTimeOffset last) && now - last < PerConversation)
            {
                return null;
            }

            _lastPing[chat.FriendId] = now;
        }

        return new MessagePing(chat.FriendId, includeText ? Shorten(chat.Text.Trim()) : null);
    }

    private static string Shorten(string text) =>
        text.Length <= MaxTextLength ? text : string.Concat(text.AsSpan(0, MaxTextLength - 1), "…");
}

/// <summary>Third-party text inside a Discord embed: markdown characters escaped, so it shows as typed.</summary>
internal static class DiscordText
{
    private const string Markdown = "\\*_~`|>[]()#-";

    public static string Escape(string text)
    {
        StringBuilder escaped = new(text.Length);

        foreach (char character in text)
        {
            if (Markdown.Contains(character, StringComparison.Ordinal))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }
}
