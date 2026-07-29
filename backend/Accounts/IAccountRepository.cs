namespace Presence.Accounts;

/// <summary>
/// Persists managed accounts between runs.
/// </summary>
public interface IAccountRepository
{
    IReadOnlyList<AccountRecord> GetAll();

    AccountRecord? Get(string username);

    void Upsert(AccountRecord account);

    bool Delete(string username);

    /// <summary>Re-reads the store from disk, after it was replaced under us (restore).</summary>
    void Reload();
}
