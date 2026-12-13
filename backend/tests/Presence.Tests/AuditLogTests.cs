using System.Text.Json;
using Presence.Security;
using Presence.Steam.Insights;
using Serilog.Core;
using Xunit;

namespace Presence.Tests;

public sealed class AuditLogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-audit-").FullName;
    private readonly ManualClock _clock = new();

    private string StorePath => Path.Combine(_directory, "audit.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Add_DropsTheEntriesPastTheRetention()
    {
        AuditLog log = Open();
        log.Add(EntryAt(_clock.Now, "old"));
        _clock.Advance(AuditLog.Retention);

        log.Add(EntryAt(_clock.Now, "new"));

        Assert.Equal(["new"], Open().Query(null, null, 1).Entries.Select(entry => entry.UserId));
    }

    [Fact]
    public void Add_PastTheCap_DropsTheOldest()
    {
        File.WriteAllText(StorePath, JsonSerializer.Serialize(
            Enumerable.Range(0, AuditLog.MaxEntries).Select(index => EntryAt(_clock.Now, $"user-{index}")).ToList()));
        AuditLog log = Open();

        log.Add(EntryAt(_clock.Now, "last"));

        AuditPage page = log.Query(null, null, 1);
        Assert.Equal((AuditLog.MaxEntries, "last"), (page.Total, page.Entries[0].UserId));
        Assert.Empty(log.Query("user-0", null, 1).Entries);
    }

    [Fact]
    public void Query_AnswersNewestFirst_InPagesOf50()
    {
        AuditLog log = Open();
        for (int index = 0; index < AuditLog.PageSize + 1; index++)
        {
            log.Add(EntryAt(_clock.Now, $"user-{index}"));
        }

        AuditPage first = log.Query(null, null, 1);
        AuditPage second = log.Query(null, null, 2);

        Assert.Equal(
            (51, 50, "user-50", "user-0"),
            (first.Total, first.Entries.Count, first.Entries[0].UserId, Assert.Single(second.Entries).UserId));
    }

    [Fact]
    public void Query_FiltersByUserAndByAccount_IgnoringTheAccountsCase()
    {
        AuditLog log = Open();
        log.Add(EntryAt(_clock.Now, "u1", "alice"));
        log.Add(EntryAt(_clock.Now, "u2", "alice"));
        log.Add(EntryAt(_clock.Now, "u1", "bob"));

        Assert.Equal(
            (2, 2, 1),
            (log.Query("u1", null, 1).Total, log.Query(null, "ALICE", 1).Total, log.Query("u1", "alice", 1).Total));
    }

    [Fact]
    public void Open_AnEntryStoredWithoutATargetName_ReadsItWithNone()
    {
        File.WriteAllText(StorePath, """
            [{"Time":"2026-12-01T00:00:00+00:00","UserId":"u1","Username":"u1","Role":"Admin","Via":"session",
              "Method":"POST","Route":"/api/users","Account":null,"Target":null,"Status":201,"Client":"unknown"}]
            """);

        AuditEntry entry = Assert.Single(Open().Query(null, null, 1).Entries);

        Assert.Equal(("u1", null), (entry.UserId, entry.TargetName));
    }

    private static AuditEntry EntryAt(DateTimeOffset time, string userId, string? account = null) =>
        new(time, userId, userId, "Admin", "session", "POST", "/api/x", account, null, 200, "unknown");

    private AuditLog Open() => new(new JsonStateFile<List<AuditEntry>>(StorePath, Logger.None), _clock);
}
