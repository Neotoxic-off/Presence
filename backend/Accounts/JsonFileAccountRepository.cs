using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Accounts;

/// <summary>
/// Stores accounts as JSON inside the data volume. Runtime state, not user-edited config.
/// Passwords and shared secrets are encrypted at rest when a secrets key is configured;
/// in-memory records always hold plaintext.
/// </summary>
internal sealed class JsonFileAccountRepository : IAccountRepository
{
    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private Dictionary<string, AccountRecord> _accounts;

    /// <summary>Set while an unusable store could not be moved aside: saving would destroy it.</summary>
    private bool _keepStoreOnDisk;

    public JsonFileAccountRepository(string path, SecretCipher cipher, ILogger logger)
    {
        _path = path;
        _cipher = cipher;
        _logger = logger;
        _accounts = LoadFromDisk(out bool hadPlaintextSecrets);

        // Transparent migration: a store written before encryption was enabled
        // is rewritten encrypted on first load with a key.
        if (hadPlaintextSecrets && _cipher.CanEncrypt)
        {
            _logger.Information("Encrypting previously plaintext account secrets");
            SaveToDisk();
        }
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
            _accounts = LoadFromDisk(out _);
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

    private Dictionary<string, AccountRecord> LoadFromDisk(out bool hadPlaintextSecrets)
    {
        hadPlaintextSecrets = false;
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

        hadPlaintextSecrets = accounts.Any(account =>
            (account.Password is not null && !SecretCipher.IsProtected(account.Password))
            || (account.SharedSecret is not null && !SecretCipher.IsProtected(account.SharedSecret))
            || (account.DiscordWebhookUrl is not null && !SecretCipher.IsProtected(account.DiscordWebhookUrl)));

        _logger.Information("Loaded {Count} account(s) from store", accounts.Count);

        return accounts.ToDictionary(
            account => account.Username,
            account => account with
            {
                Password = _cipher.Unprotect(account.Password),
                SharedSecret = _cipher.Unprotect(account.SharedSecret),
                DiscordWebhookUrl = _cipher.Unprotect(account.DiscordWebhookUrl),
            },
            StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, AccountRecord> Empty() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The next save would overwrite every account still in the unusable file: keep it aside.</summary>
    private void MoveAside(string problem)
    {
        string aside = _path + ".corrupt";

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

            IEnumerable<AccountRecord> protectedAccounts = _accounts.Values
                .OrderBy(account => account.Username)
                .Select(account => account with
                {
                    Password = _cipher.Protect(account.Password),
                    SharedSecret = _cipher.Protect(account.SharedSecret),
                    DiscordWebhookUrl = _cipher.Protect(account.DiscordWebhookUrl),
                });

            string json = JsonSerializer.Serialize(protectedAccounts, AccountStoreFile.JsonOptions);
            File.WriteAllText(_path, json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(exception, "Could not persist account store {Path}", _path);
        }
    }
}
