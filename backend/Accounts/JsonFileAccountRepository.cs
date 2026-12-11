using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Accounts;

/// <summary>
/// Stores accounts as JSON inside the data volume. Runtime state, not user-edited config.
/// Passwords and shared secrets are encrypted at rest when a secrets key is configured;
/// in-memory records always hold plaintext.
/// </summary>
public sealed class JsonFileAccountRepository : IAccountRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private Dictionary<string, AccountRecord> _accounts;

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

    public AccountRecord? Get(string username)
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

        try
        {
            if (!File.Exists(_path))
            {
                return new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
            }

            string json = File.ReadAllText(_path);
            List<AccountRecord> accounts = JsonSerializer.Deserialize<List<AccountRecord>>(json, JsonOptions) ?? new();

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
        catch (Exception exception)
        {
            _logger.Error(exception, "Could not load account store {Path}, starting empty", _path);
            return new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveToDisk()
    {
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

            string json = JsonSerializer.Serialize(protectedAccounts, JsonOptions);
            File.WriteAllText(_path, json);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Could not persist account store {Path}", _path);
        }
    }
}
