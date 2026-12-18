using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Serilog;

namespace Presence.Accounts;

/// <summary>
/// Stores accounts as JSON inside the data volume. Runtime state, not user-edited config.
/// No account field is a secret: refresh tokens live in the token store and
/// Discord webhooks in the webhook list.
/// </summary>
internal sealed class JsonFileAccountRepository : IAccountRepository
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private Dictionary<string, AccountRecord> _accounts;

    /// <summary>Set while an unusable store could not be moved aside: saving would destroy it.</summary>
    private bool _keepStoreOnDisk;

    public JsonFileAccountRepository(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        Load();
    }

    public IReadOnlyList<AccountRecord> GetAll()
    {
        lock (_gate)
        {
            return _accounts.Values.OrderBy(account => account.Username).ToArray();
        }
    }

    public AccountRecord? Find(string username)
    {
        lock (_gate)
        {
            return _accounts.GetValueOrDefault(username);
        }
    }

    public void Upsert(AccountRecord account)
    {
        lock (_gate)
        {
            _accounts[account.Username] = account;
            SaveToDisk();
        }
    }

    public void Reload()
    {
        lock (_gate)
        {
            Load();
        }
    }

    public bool Delete(string username)
    {
        lock (_gate)
        {
            bool removed = _accounts.Remove(username);

            if (removed)
            {
                SaveToDisk();
            }

            return removed;
        }
    }

    /// <summary>
    /// Reads the store and rewrites it once when it needs a migration: the
    /// retired secrets (password login, per-account webhook), dropped while
    /// reading, leave the disk.
    /// </summary>
    [MemberNotNull(nameof(_accounts))]
    private void Load()
    {
        DeleteStoreKeptAside();
        _accounts = LoadFromDisk(out int accountsWithRetiredSecrets);

        if (accountsWithRetiredSecrets > 0)
        {
            _logger.Information(
                "Removing the retired secrets (password login, own Discord webhook) of {Count} account(s); they keep running on their refresh tokens",
                accountsWithRetiredSecrets);
            SaveToDisk();
        }
    }

    private Dictionary<string, AccountRecord> LoadFromDisk(out int accountsWithRetiredSecrets)
    {
        accountsWithRetiredSecrets = 0;
        _keepStoreOnDisk = false;
        string json;

        try
        {
            if (!File.Exists(_path))
            {
                return Empty();
            }

            json = File.ReadAllText(_path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not load account store {Path}, starting empty", _path);
            return Empty();
        }

        AccountListParse parsed = AccountStoreFile.Parse(json);

        if (parsed.Error is { } error)
        {
            MoveAside(error);
            return Empty();
        }

        IReadOnlyList<AccountRecord> accounts = parsed.Accounts;
        accountsWithRetiredSecrets = parsed.AccountsWithRetiredSecrets;

        _logger.Information("Loaded {Count} account(s) from store", accounts.Count);

        return accounts.ToDictionary(account => account.Username, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, AccountRecord> Empty() => new(StringComparer.OrdinalIgnoreCase);

    private string AsidePath => _path + ".corrupt";

    /// <summary>
    /// A store kept aside by an earlier load may hold the retired password login
    /// secrets, which the owner wants off the disk: delete it.
    /// </summary>
    private void DeleteStoreKeptAside()
    {
        string aside = AsidePath;

        if (!File.Exists(aside))
        {
            return;
        }

        try
        {
            File.Delete(aside);
            _logger.Warning(
                "Deleted {Aside}, an unusable account store kept aside that could hold retired password login secrets",
                aside);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(
                exception, "Could not delete {Aside}, which could hold retired password login secrets", aside);
        }
    }

    /// <summary>The next save would overwrite every account still in the unusable file: keep it aside.</summary>
    private void MoveAside(string problem)
    {
        string aside = AsidePath;

        try
        {
            File.Move(_path, aside, overwrite: true);
            _logger.Error(
                "Account store {Path} is unusable ({Problem}), moved to {Aside}; starting empty", _path, problem, aside);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _keepStoreOnDisk = true;
            _logger.Error(
                exception,
                "Account store {Path} is unusable ({Problem}) and could not be moved to {Aside}; starting empty without saving over it",
                _path,
                problem,
                aside);
        }
    }

    private void SaveToDisk()
    {
        if (_keepStoreOnDisk)
        {
            _logger.Error("Account store {Path} is unusable and still in place; not overwriting it", _path);
            return;
        }

        try
        {
            string? directory = Path.GetDirectoryName(_path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                _accounts.Values.OrderBy(account => account.Username), AccountStoreFile.JsonOptions);
            AtomicFile.Write(_path, json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not persist account store {Path}", _path);
        }
    }
}
