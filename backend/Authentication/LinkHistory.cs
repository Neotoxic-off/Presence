using System.Text.Json.Serialization;
using Presence.Accounts;

namespace Presence.Authentication;

[JsonConverter(typeof(JsonStringEnumConverter<LinkKind>))]
internal enum LinkKind
{
    /// <summary>The QR link that added the account.</summary>
    [JsonStringEnumMemberName("linked")]
    Linked,

    /// <summary>A later QR link that renewed its refresh token.</summary>
    [JsonStringEnumMemberName("relinked")]
    Relinked,
}

/// <summary>One QR link of an account: when, and until when its new refresh token lasts (Unix seconds).</summary>
internal sealed record LinkEvent(LinkKind Kind, long At, long? TokenExpiresAt);

/// <summary>
/// The QR links of each account, newest first, at most <see cref="Capacity"/>
/// per account, persisted to the data volume.
/// </summary>
internal sealed class LinkHistory(PerAccountStore<LinkEvent[]> store)
{
    public const int Capacity = 20;

    public IReadOnlyList<LinkEvent> Get(string username) => store.Get(username) ?? [];

    public Task RecordAsync(string username, LinkEvent linked) =>
        store.UpdateAsync(username, events => [linked, .. (events ?? []).Take(Capacity - 1)]);

    public Task ForgetAsync(string username) => store.RemoveAsync(username);

    /// <summary>Reads the history again, after a restore replaced it.</summary>
    public void Reload() => store.Reload();
}
