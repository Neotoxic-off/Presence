using System.Text.RegularExpressions;

namespace Presence.Steam.Activity;

/// <summary>The keys of one redeem request, or why the request is refused.</summary>
internal sealed record KeyInput(IReadOnlyList<string> Keys, string? Error);

/// <summary>
/// Reads the Steam keys pasted in one request: split on white space (char.IsWhiteSpace),
/// commas or semicolons, trimmed, upper-cased, de-duplicated, then format-checked. A key is
/// never echoed whole: <see cref="Mask"/> keeps only its last characters.
/// </summary>
internal static partial class CdKeys
{
    public const int MaxKeys = 10;
    public const int MaxInputLength = 2000;
    private const int VisibleTail = 5;
    private const int ListedMalformed = 5;

    public static KeyInput Read(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return Refused("paste at least one key");
        }

        if (input.Length > MaxInputLength)
        {
            return Refused($"at most {MaxInputLength} characters at a time");
        }

        // No separator given: string.Split cuts on every char.IsWhiteSpace character (NBSP included).
        string[] entries = input.Replace(',', ' ').Replace(';', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string[] malformed = [.. entries.Where(entry => !KeyPattern().IsMatch(entry)).Select(Mask)];

        if (malformed.Length > 0)
        {
            return Refused($"not a Steam key: {string.Join(", ", malformed.Take(ListedMalformed))}");
        }

        string[] keys = [.. entries.Select(entry => entry.ToUpperInvariant()).Distinct(StringComparer.Ordinal)];

        return keys.Length > MaxKeys
            ? Refused($"at most {MaxKeys} keys at a time")
            : new KeyInput(keys, null);
    }

    /// <summary>Every character but the last five replaced by '*'; a short text is hidden whole.</summary>
    public static string Mask(string key) =>
        key.Length <= VisibleTail
            ? new string('*', key.Length)
            : string.Concat(new string('*', key.Length - VisibleTail), key[^VisibleTail..]);

    private static KeyInput Refused(string error) => new([], error);

    /// <summary>ArchiSteamFarm's key shape: three to five dash-separated groups of 4-7 letters or digits.</summary>
    [GeneratedRegex("^[0-9A-Z]{4,7}-[0-9A-Z]{4,7}-[0-9A-Z]{4,7}(?:(?:-[0-9A-Z]{4,7})?(?:-[0-9A-Z]{4,7}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
