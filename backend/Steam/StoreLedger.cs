using System.Text.Json;
using Serilog;

namespace Presence.Steam;

/// <summary>A license Presence claimed and saw land in the library.</summary>
/// <param name="Name">Null when the name was unknown at claim time.</param>
/// <param name="ClaimedAt">ISO date of the first claim.</param>
internal sealed record ClaimedLicense(uint AppId, string? Name, string ClaimedAt);

/// <summary>What Presence knows of one account's store side.</summary>
/// <param name="Country">Store country code (e.g. FR), null until read from Steam.</param>
/// <param name="Claimed">Licenses Presence added, newest first.</param>
internal sealed record StoreAccount(string? Country, IReadOnlyList<ClaimedLicense> Claimed)
{
    public static readonly StoreAccount Empty = new(null, []);

    /// <summary>Apps the owner removed after Presence added them, newest first: never claimed again.</summary>
    /// <remarks>Not a constructor parameter, so a file written before it existed still loads.</remarks>
    public IReadOnlyList<uint> Removed { get; init; } = [];
}

/// <summary>
/// Per account: its store country and the licenses Presence itself added, so
/// only those can be offered for removal. Persisted, so a restart keeps them;
/// bounded to the <see cref="MaxClaimedPerAccount"/> newest claims.
/// </summary>
internal sealed class StoreLedger
{
    public const int MaxClaimedPerAccount = 500;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, StoreAccount> _accounts;

    public StoreLedger(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        _accounts = new Dictionary<string, StoreAccount>(Load(), StringComparer.OrdinalIgnoreCase);
    }

    public StoreAccount Get(string username)
    {
        lock (_gate)
        {
            return _accounts.GetValueOrDefault(username) ?? StoreAccount.Empty;
        }
    }

    /// <summary>
    /// Adds the granted <paramref name="appIds"/>; one already listed keeps its
    /// first claim date and gains a name it lacked.
    /// </summary>
    public void RecordClaimed(string username, IReadOnlyList<uint> appIds, Func<uint, string?> nameOf)
    {
        if (appIds.Count == 0)
        {
            return;
        }

        string now = _clock.GetUtcNow().ToString("O");

        Update(username, account =>
        {
            var known = account.Claimed.ToDictionary(license => license.AppId);
            ClaimedLicense[] added =
            [
                .. appIds.Distinct().Where(appId => !known.ContainsKey(appId))
                    .Select(appId => new ClaimedLicense(appId, nameOf(appId), now)),
            ];
            IEnumerable<ClaimedLicense> kept = account.Claimed.Select(license =>
                license.Name is null && appIds.Contains(license.AppId) ? license with { Name = nameOf(license.AppId) } : license);

            return account with { Claimed = [.. added.Concat(kept).Take(MaxClaimedPerAccount)] };
        });
    }

    /// <summary>Which of <paramref name="appIds"/> Presence did not add to the account.</summary>
    public IReadOnlyList<uint> NotClaimed(string username, IEnumerable<uint> appIds)
    {
        HashSet<uint> claimed = [.. Get(username).Claimed.Select(license => license.AppId)];
        return [.. appIds.Where(appId => !claimed.Contains(appId)).Distinct()];
    }

    /// <summary>The owner removed <paramref name="appIds"/>: they leave the claimed list and are never claimed again.</summary>
    public void MarkRemoved(string username, IReadOnlyCollection<uint> appIds) =>
        Update(username, account => account with
        {
            Claimed = [.. account.Claimed.Where(license => !appIds.Contains(license.AppId))],
            Removed = [.. appIds.Concat(account.Removed).Distinct().Take(MaxClaimedPerAccount)],
        });

    public void SetCountry(string username, string country)
    {
        if (!string.Equals(Get(username).Country, country, StringComparison.Ordinal))
        {
            Update(username, account => account with { Country = country });
        }
    }

    private void Update(string username, Func<StoreAccount, StoreAccount> change)
    {
        lock (_gate)
        {
            _accounts[username] = change(_accounts.GetValueOrDefault(username) ?? StoreAccount.Empty);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
                AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_accounts, JsonOptions));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.Warning(exception, "Could not write the store ledger");
            }
        }
    }

    private Dictionary<string, StoreAccount> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, StoreAccount>>(File.ReadAllBytes(_path), JsonOptions) ?? []
                : [];
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            _logger.Warning(exception, "Could not read the store ledger; starting empty");
            return [];
        }
    }
}
