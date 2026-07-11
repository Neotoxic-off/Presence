using System.Text.Json;
using Serilog;

namespace Presence.Accounts;

/// <summary>
/// Stores accounts as JSON inside the data volume. Runtime state, not user-edited config.
/// </summary>
public sealed class JsonFileAccountRepository : IAccountRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, AccountRecord> _accounts;

    public JsonFileAccountRepository(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
        _accounts = LoadFromDisk();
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

    private Dictionary<string, AccountRecord> LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
            }

            string json = File.ReadAllText(_path);
            List<AccountRecord> accounts = JsonSerializer.Deserialize<List<AccountRecord>>(json, JsonOptions) ?? new();

            _logger.Information("Loaded {Count} account(s) from store", accounts.Count);

            return accounts.ToDictionary(
                account => account.Username,
                account => account,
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

            string json = JsonSerializer.Serialize(_accounts.Values.OrderBy(account => account.Username), JsonOptions);
            File.WriteAllText(_path, json);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Could not persist account store {Path}", _path);
        }
    }
}
