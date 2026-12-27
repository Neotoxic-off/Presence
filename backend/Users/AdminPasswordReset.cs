using System.Security.Cryptography;
using System.Text;
using Presence.Security;
using Serilog;

namespace Presence.Users;

internal enum ResetOutcome
{
    NotRequested,
    AlreadyApplied,
    Applied,
    InvalidPassword,
    NoSuchAdmin,
    NotSaved,
}

/// <summary>
/// RESET_ADMIN_PASSWORD, the way back in for a locked-out owner: at start-up
/// it sets that admin's password as a temporary one (it expires like any other),
/// forces a change at next sign-in and signs
/// out their sessions. A keyed fingerprint of the applied value is kept, so a
/// restart with the variable still set does not reset again.
/// </summary>
internal static class AdminPasswordReset
{
    public static ResetOutcome Apply(UserStore users, string? password, string? username, string fingerprintKey, ILogger logger)
    {
        if (string.IsNullOrEmpty(password))
        {
            return ResetOutcome.NotRequested;
        }

        string? target = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
        string fingerprint = Fingerprint(fingerprintKey, target, password);

        if (users.ResetFingerprint is { } applied
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(applied), Encoding.UTF8.GetBytes(fingerprint)))
        {
            logger.Warning("RESET_ADMIN_PASSWORD was already applied: remove it from the environment");
            return ResetOutcome.AlreadyApplied;
        }

        if (!UserRules.IsValidPassword(password))
        {
            logger.Error("RESET_ADMIN_PASSWORD ignored: the {Rule}", UserRules.PasswordError);
            return ResetOutcome.InvalidPassword;
        }

        UserRecord? admin = target is null
            ? users.GetAll().Where(user => user.Role == Role.Admin).MinBy(user => user.CreatedAt)
            : users.FindByUsername(target) is { Role: Role.Admin } named ? named : null;

        if (admin is null)
        {
            logger.Error(
                "RESET_ADMIN_PASSWORD ignored: no admin named {Username} (RESET_ADMIN_USER; unset means the oldest admin)",
                target ?? "(oldest)");
            return ResetOutcome.NoSuchAdmin;
        }

        UserChange change = users.SetPassword(
            admin.Id, PasswordHasher.Hash(password), mustChangePassword: true, fingerprint, UserRules.TemporaryPasswordLifetime);
        if (change != UserChange.Done)
        {
            return ResetOutcome.NotSaved;
        }

        logger.Warning(
            "RESET_ADMIN_PASSWORD applied to {Username}: their sessions are signed out and a new password is required at sign-in. Remove the variable from the environment now",
            admin.Username);
        return ResetOutcome.Applied;
    }

    private static string Fingerprint(string key, string? username, string password) =>
        Convert.ToBase64String(HMACSHA256.HashData(
            SHA256.HashData(Encoding.UTF8.GetBytes($"presence-admin-reset:{key}")),
            Encoding.UTF8.GetBytes($"{username?.ToUpperInvariant()}\n{password}")));
}
