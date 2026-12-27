using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Presence.Users;

/// <summary>Ordered by power: a policy for one role admits every role above it.</summary>
internal enum Role
{
    Visitor,
    Operator,
    Admin,
}

/// <summary>
/// One person who signs in to Presence. <paramref name="Accounts"/> are the
/// Steam accounts a visitor may see (empty for the other roles).
/// <paramref name="SecurityStamp"/> changes with the password or role, which
/// signs out every session issued before. <paramref name="TemporaryPasswordExpiresAt"/>
/// is set while a temporary password an admin issued waits to be replaced:
/// past it, that password no longer signs in.
/// </summary>
internal sealed record UserRecord(
    string Id,
    string Username,
    string PasswordHash,
    Role Role,
    IReadOnlyList<string> Accounts,
    string SecurityStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool MustChangePassword,
    DateTimeOffset? TemporaryPasswordExpiresAt = null);

/// <summary>Input rules shared by the endpoints, the store and the reset variable.</summary>
internal static partial class UserRules
{
    public const int MinPasswordLength = 15;
    public const int MaxPasswordLength = 128;
    public const int MaxLinkedAccounts = 100;

    /// <summary>How long a temporary password from Settings → Users signs in before it must be reset again.</summary>
    public static readonly TimeSpan TemporaryPasswordLifetime = TimeSpan.FromHours(72);

    public const string UsernameError = "username must be 3 to 32 characters: letters, digits, _ . -";

    public static readonly string PasswordError =
        $"password must be {MinPasswordLength} to {MaxPasswordLength} characters";

    public static bool IsValidUsername([NotNullWhen(true)] string? username) => username is not null && UsernamePattern().IsMatch(username);

    public static bool IsValidPassword([NotNullWhen(true)] string? password) =>
        password is { Length: >= MinPasswordLength and <= MaxPasswordLength };

    /// <summary>By name only: Enum.TryParse would also take "2" or "Admin,Visitor".</summary>
    public static Role? ParseRole(string? role) =>
        Enum.GetValues<Role>()
            .Where(value => string.Equals(value.ToString(), role?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(value => (Role?)value)
            .FirstOrDefault();

    [GeneratedRegex("^[A-Za-z0-9_.-]{3,32}$")]
    private static partial Regex UsernamePattern();
}
