using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Presence.Steam.Activity;

namespace Presence.Notifications;

/// <summary>
/// Turns the Discord markdown of a notification (<c>**bold**</c>,
/// <c>[text](url)</c>, <c>&lt;t:unix:style&gt;</c>) into each service's own
/// markup, and keeps texts within limits without cutting through markup.
/// </summary>
internal static partial class MessageText
{
    public const string Ellipsis = "…";

    private static readonly CompositeFormat MoreFormat = CompositeFormat.Parse("…and {0} more");

    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 1), Ellipsis);

    /// <summary>Markdown kept, Discord timestamps written out: for services that render markdown.</summary>
    public static string Markdown(string markdown) => Timestamp().Replace(markdown, match => DateOf(match.Groups[1].Value));

    /// <summary>
    /// Markdown for services that read no Discord escapes (Teams, the generic
    /// webhook): web links kept, escapes dropped, and every other bracket made a
    /// parenthesis, so text that was escaped cannot open a link of its own.
    /// </summary>
    public static string WithoutEscapes(string markdown)
    {
        string text = Markdown(markdown);
        StringBuilder result = new(text.Length);
        int start = 0;

        foreach (Match link in Link().Matches(text))
        {
            result.Append(BracketFree(Unescape(text[start..link.Index])))
                .Append('[').Append(BracketFree(Unescape(link.Groups[1].Value))).Append("](").Append(link.Groups[2].Value).Append(')');
            start = link.Index + link.Length;
        }

        return result.Append(BracketFree(Unescape(text[start..]))).ToString();
    }

    /// <summary>Plain text that cannot open a markdown link: its brackets become parentheses.</summary>
    public static string BracketFree(string text) => text.Replace('[', '(').Replace(']', ')');

    /// <summary>No markup at all: link texts kept, bold dropped, timestamps written out.</summary>
    public static string Plain(string markdown) =>
        Unescape(Link().Replace(Markdown(markdown), "$1").Replace("**", string.Empty, StringComparison.Ordinal));

    /// <summary>Telegram's and Pushover's HTML: everything escaped, then only well-formed markup rebuilt.</summary>
    public static string Html(string markdown)
    {
        string escaped = EscapeHtml(markdown);
        string dated = EscapedTimestamp().Replace(escaped, match => DateOf(match.Groups[1].Value));
        string linked = Link().Replace(dated, """<a href="$2">$1</a>""");

        return Unescape(Bold().Replace(linked, "<b>$1</b>"));
    }

    /// <summary>Slack's mrkdwn: &amp;, &lt; and &gt; escaped, then links, bold and native dates.</summary>
    public static string Slack(string markdown)
    {
        string escaped = markdown
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
        string dated = EscapedTimestamp().Replace(
            escaped,
            match => $"<!date^{match.Groups[1].Value}^{{date_short_pretty}} {{time}}|{DateOf(match.Groups[1].Value)}>");
        string linked = Link().Replace(dated, "<$2|$1>");

        return Unescape(Bold().Replace(linked, "*$1*"));
    }

    public static string EscapeHtml(string text) => text
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>"#57F287".</summary>
    public static string Hex(uint color) => $"#{color & 0xFFFFFF:X6}";

    /// <summary>The in-app level of an embed colour: error, warning, success or info.</summary>
    public static string Level(uint color) => color switch
    {
        DiscordNotifier.Red => NotificationFeed.Error,
        DiscordNotifier.Orange => NotificationFeed.Warning,
        DiscordNotifier.Green => NotificationFeed.Success,
        _ => NotificationFeed.Info,
    };

    public static string FormatDate(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>
    /// One embed as a markdown block, for services that show a batch as a
    /// single message: bold (linked) title, description, then a line per field.
    /// Long parts are shortened first, so the converted block stays bounded.
    /// </summary>
    public static string Section(DiscordNotifier.Embed embed, bool withTitle)
    {
        List<string> lines = [];

        if (withTitle && !string.IsNullOrWhiteSpace(embed.Title))
        {
            // Discord shows a title as plain text: escaped, it cannot turn into a link of its own here.
            string title = DiscordText.Escape(Truncate(embed.Title.Trim(), 200));
            lines.Add(IsWebUrl(embed.Url) ? $"**[{title}]({embed.Url})**" : $"**{title}**");
        }

        if (!string.IsNullOrWhiteSpace(embed.Description))
        {
            lines.Add(Truncate(embed.Description.Trim(), 1000));
        }

        lines.AddRange((embed.Fields ?? []).Take(25).Select(field => $"**{DiscordText.Escape(Truncate(field.Name, 100))}**: {Truncate(field.Value, 300)}"));

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Whole HTML sections joined while they fit in <paramref name="limit"/>,
    /// then a count of those left out: markup is never cut. A first section
    /// too long on its own is sent as escaped plain text, shortened.
    /// </summary>
    public static string JoinHtmlWithin(IReadOnlyList<string> markdownSections, int limit)
    {
        string[] sections = [.. markdownSections.Where(section => section.Length > 0)];
        StringBuilder text = new();
        int kept = 0;

        foreach (string section in sections.Select(Html))
        {
            string separator = kept == 0 ? string.Empty : "\n\n";
            int reserve = kept + 1 < sections.Length ? 20 : 0;

            if (text.Length + separator.Length + section.Length + reserve > limit)
            {
                break;
            }

            text.Append(separator).Append(section);
            kept++;
        }

        if (kept == 0 && sections.Length > 0)
        {
            // Escaping grows a character to 6 at most (&quot;).
            text.Append(EscapeHtml(Truncate(Plain(sections[0]), (limit - 20) / 6)));
            kept = 1;
        }

        if (kept < sections.Length)
        {
            text.Append("\n\n").Append(string.Format(CultureInfo.InvariantCulture, MoreFormat, sections.Length - kept));
        }

        return text.ToString();
    }

    /// <summary>True for an absolute http(s) URL: the only links handed to a service.</summary>
    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
        && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp);

    /// <summary>A JSON object of the properties that have a value.</summary>
    public static JsonObject Object(params ReadOnlySpan<(string Name, JsonNode? Value)> properties)
    {
        JsonObject result = [];

        foreach ((string name, JsonNode? value) in properties)
        {
            if (value is not null)
            {
                result[name] = value;
            }
        }

        return result;
    }

    /// <summary>Null for a blank or non-web URL, so <see cref="Object"/> leaves it out.</summary>
    public static JsonNode? UrlOrNull(string? url) => IsWebUrl(url) ? JsonValue.Create(url) : null;

    public static JsonNode? TextOrNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(text);

    public static string Serialize(JsonNode node) => node.ToJsonString(JsonSerializerOptions.Web);

    private static string DateOf(string unixSeconds) =>
        long.TryParse(unixSeconds, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
            ? FormatDate(DateTimeOffset.FromUnixTimeSeconds(seconds))
            : unixSeconds;

    /// <summary>At most 11 digits, so the date always fits DateTimeOffset.</summary>
    [GeneratedRegex(@"<t:(\d{1,11})(?::[A-Za-z])?>")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"&lt;t:(\d{1,11})(?::[A-Za-z])?&gt;")]
    private static partial Regex EscapedTimestamp();

    /// <summary>[text](url) with a web URL only: never a javascript: link. An escaped "\]" stays inside the text.</summary>
    [GeneratedRegex(@"\[((?:\\.|[^\\\]\n])*)\]\((https?://[^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    /// <summary>A character escaped for Discord ("my\_acct"), its backslash dropped last, once the markup is converted.</summary>
    private static string Unescape(string text) => DiscordEscape().Replace(text, "$1");

    // &gt; is Discord's escaped > after the HTML and Slack escaping.
    [GeneratedRegex(@"\\(&gt;|[\\*_~`|>\[\]()#-])")]
    private static partial Regex DiscordEscape();
}
