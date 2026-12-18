using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Presence.Accounts;
using Presence.Authentication;
using Presence.Notifications;
using Presence.Security;
using Presence.Setup;
using Presence.Steam;
using Presence.Steam.Insights;
using Presence.Users;
using Xunit;

namespace Presence.Tests;

/// <summary>
/// Backup and restore over HTTP: the zip carries exactly the state that cannot
/// be rebuilt, comes back intact, and a crafted archive writes nothing else.
/// </summary>
public sealed class BackupEndpointsTests : ApiTest
{
    private const int Megabyte = 1024 * 1024;

    private string TokenDirectory => Path.Combine(Host.DataDirectory, "tokens");

    [Fact]
    public async Task Backup_ZipsTheKnownFilesAndTheRefreshTokensOnly()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AutoStart = false });
        await WriteDataAsync("stats.json", """{"playtime":{},"counters":{}}""");
        await WriteDataAsync("events.json", "[]");
        await WriteDataAsync("gamenames.json", "{}");
        await WriteDataAsync("secrets.key", "key");
        await WriteDataAsync("tokens/alice.token", "refresh");
        await WriteDataAsync("tokens/notes.txt", "not a token");
        await WriteDataAsync("api-tokens.json", "[]");
        await WriteDataAsync("audit.json", "[]");

        using HttpResponseMessage response = await Host.Client.GetAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));

        using ZipArchive archive = new(await response.Content.ReadAsStreamAsync());
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Matches(@"^presence-backup-\d{8}-\d{4}\.zip$", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal(
            ["accounts.json", "events.json", "gamenames.json", "stats.json", "tokens/alice.token", "users.json", "webhooks.json"],
            archive.Entries.Select(entry => entry.FullName).Order());
    }

    [Fact]
    public async Task Backup_OfAFreshDataFolder_HoldsOnlyTheUsersAndTheEmptyWebhookList()
    {
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));

        using ZipArchive archive = new(new MemoryStream(zip));
        Assert.Equal(["users.json", "webhooks.json"], archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Restore_OfADownloadedBackup_BringsBackTheAccountsAndTokens()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", GameName = "CS2", AutoStart = false });
        await WriteDataAsync("tokens/alice.token", "refresh");
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));
        Host.Accounts.Delete("alice");
        File.Delete(Path.Combine(TokenDirectory, "alice.token"));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // accounts.json, webhooks.json and the token
        Assert.Equal(4, (await JsonOf(response)).GetProperty("restored").GetInt32());
        Assert.Equal("CS2", Host.Accounts.Find("alice")?.GameName);
        Assert.Equal("refresh", await File.ReadAllTextAsync(Path.Combine(TokenDirectory, "alice.token")));
    }

    [Fact]
    public async Task Restore_OfOlderUsers_EndsEverySessionButTheCallers()
    {
        HttpClient operatorClient = Host.ClientFor(Role.Operator);
        UserRecord operatorUser = Host.Users.FindByUsername("Operator-2") ?? throw new InvalidOperationException("no operator");
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));
        // Revoked by the role change; the backup still holds the old security stamp.
        Host.Users.Update(operatorUser.Id, Role.Visitor, []);

        using HttpResponseMessage restored = await RestoreAsync(zip);
        using HttpResponseMessage revived = await operatorClient.GetAsync(new Uri("/api/accounts", UriKind.Relative));
        using HttpResponseMessage caller = await Host.Client.GetAsync(new Uri("/api/accounts", UriKind.Relative));

        Assert.Equal(
            (HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.OK),
            (restored.StatusCode, revived.StatusCode, caller.StatusCode));
    }

    [Fact]
    public async Task Restore_RevokesEveryApiToken_KeepsTheAuditTrail_AndRecordsItself()
    {
        using HttpResponseMessage created = await Host.Client.PostAsJsonAsync(new Uri("/api/tokens", UriKind.Relative), new { name = "ci", role = "Admin" });
        string secret = (await JsonOf(created)).GetProperty("token").GetString() ?? string.Empty;
        HttpClient token = Host.Anonymous();
        token.DefaultRequestHeaders.Add(SessionAuthenticationHandler.ApiTokenHeader, secret);

        using HttpResponseMessage restored = await RestoreAsync(ZipWithContent(("api-tokens.json", "[]"), ("audit.json", "[]")));
        using HttpResponseMessage revoked = await token.GetAsync(new Uri("/api/accounts", UriKind.Relative));
        JsonElement audit = await Host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/audit", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), (restored.StatusCode, revoked.StatusCode));
        Assert.Equal(0, (await JsonOf(restored)).GetProperty("restored").GetInt32());
        Assert.Equal(
            ["/api/restore", "/api/tokens/"],
            audit.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("route").GetString()));
    }

    [Fact]
    public async Task Restore_WritesOnlyKnownFilesAndPlainTokenNames()
    {
        byte[] zip = Zip(
            "../evil.json",
            "other.json",
            "secrets.key",
            "sessions.json",
            "tokens/../escape.token",
            "tokens/sub/nested.token",
            "tokens/readme.txt",
            "tokens/bob.token");

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(1, (await JsonOf(response)).GetProperty("restored").GetInt32());
        Assert.Equal(["bob.token"], Directory.GetFiles(TokenDirectory).Select(Path.GetFileName));
        Assert.DoesNotContain(
            Directory.GetFiles(Host.DataDirectory).Select(Path.GetFileName),
            name => name is "other.json" or "secrets.key" or "escape.token" or "evil.json");
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Host.DataDirectory) ?? "/", "evil.json")));
    }

    [Fact]
    public async Task Restore_OfAnOldBackupWithPasswordLoginSecrets_KeepsTheAccountWithoutThem()
    {
        byte[] zip = ZipWithContent(
            ("accounts.json", """[{"Username":"bob","Password":"enc:v1:pw","GuardCode":"AB12C","SharedSecret":"enc:v1:s","AppId":440}]"""),
            ("tokens/bob.token", "refresh"));

        using HttpResponseMessage response = await RestoreAsync(zip);

        string stored = await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "accounts.json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(440u, Host.Accounts.Find("bob")?.AppId);
        Assert.DoesNotContain("Password", stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GuardCode", stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SharedSecret", stored, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("[{ not json", "accounts.json is not a valid account list: not valid JSON: ")]
    [InlineData("""[{"username":"../x"}]""", "accounts.json is not a valid account list: account #1 has an invalid username")]
    [InlineData("""[{"username":"bob"},null]""", "accounts.json is not a valid account list: account #2 is null")]
    [InlineData(
        """[{"username":"bob"},{"username":"BOB"}]""",
        "accounts.json is not a valid account list: account #2 repeats the username of an earlier account (usernames ignore case)")]
    public async Task Restore_WithAnUnusableAccountList_Returns400AndTouchesNothing(string accounts, string expectedError)
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AutoStart = false });
        string storedAccounts = await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "accounts.json"));
        string? storedStats = await ReadIfAnyAsync("stats.json");
        byte[] zip = ZipWithContent(
            ("accounts.json", accounts),
            ("stats.json", """{"Playtime":{},"Counters":{}}"""),
            ("tokens/bob.token", "refresh"));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith(expectedError, await ErrorOf(response), StringComparison.Ordinal);
        Assert.Equal(storedAccounts, await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "accounts.json")));
        Assert.Equal(storedStats, await ReadIfAnyAsync("stats.json"));
        Assert.False(File.Exists(Path.Combine(TokenDirectory, "bob.token")));
        Assert.Equal("alice", Assert.Single(Host.Accounts.GetAll()).Username);
    }

    [Fact]
    public async Task Restore_WhenAFileCannotBeWritten_Returns500AndTouchesNothing()
    {
        Host.Accounts.Upsert(new AccountRecord { Username = "alice", AutoStart = false });
        string storedAccounts = await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "accounts.json"));
        // A file where the token folder goes: the token fails after accounts.json was written.
        Directory.CreateDirectory(TokenDirectory);
        Directory.Delete(TokenDirectory, recursive: true);
        await File.WriteAllTextAsync(TokenDirectory, string.Empty);
        byte[] zip = ZipWithContent(("accounts.json", """[{"username":"bob"}]"""), ("tokens/bob.token", "refresh"));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(storedAccounts, await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "accounts.json")));
        Assert.Empty(Directory.GetFiles(Host.DataDirectory, "*.restore"));
        Assert.Equal("alice", Assert.Single(Host.Accounts.GetAll()).Username);
    }

    [Fact]
    public async Task Restore_OfAnAccountListWithAByteOrderMark_IsAccepted()
    {
        byte[] zip = ZipWithContent(("accounts.json", "\uFEFF[{\"username\":\"bob\"}]"));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("bob", Host.Accounts.Find("bob")?.Username);
    }

    [Fact]
    public async Task Restore_OfAnArchiveThatUnpacksPast64Mb_Returns400()
    {
        byte[] zip = ZipWithContent(("stats.json", new string(' ', (64 * Megabyte) + 1)));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("the archive unpacks to more than 64 MB", await ErrorOf(response));
    }

    [Fact]
    public async Task Restore_OfABodyThatIsNotAZip_Returns400()
    {
        using HttpResponseMessage response = await RestoreAsync(Encoding.UTF8.GetBytes("not a zip"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("not a readable zip: ", await ErrorOf(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_OfAnEmptyBody_Returns400()
    {
        using HttpResponseMessage response = await RestoreAsync([]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("expected a zip body of 1..32 MB", await ErrorOf(response));
    }

    [Theory]
    [InlineData("application/zip; charset=binary")]
    [InlineData("APPLICATION/ZIP")]
    public async Task Restore_AcceptsTheZipTypeInAnyCaseAndWithParameters(string contentType)
    {
        using ByteArrayContent body = new(Encoding.UTF8.GetBytes("not a zip"));
        body.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/restore", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("not a readable zip", await ErrorOf(response), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    [InlineData("application/zipper")]
    public async Task Restore_WithoutTheZipType_Returns415(string? contentType)
    {
        using ByteArrayContent body = new(Zip("tokens/bob.token"));
        body.Headers.ContentType = contentType is null ? null : MediaTypeHeaderValue.Parse(contentType);

        using HttpResponseMessage response = await Host.Client.PostAsync(new Uri("/api/restore", UriKind.RelativeOrAbsolute), body);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("expected Content-Type: application/zip", await ErrorOf(response));
    }

    [Fact]
    public async Task Restore_JustUnderThe32MbCap_ReachesTheZipCheck()
    {
        using HttpResponseMessage response = await RestoreAsync(new byte[(32 * Megabyte) - 1]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("not a readable zip", await ErrorOf(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_OverThe32MbCap_Returns413()
    {
        // Expect: 100-continue lets the server refuse before the body is sent. Without it,
        // Kestrel answers 413 mid-upload and Linux resets the socket under the client.
        using HttpResponseMessage response = await RestoreAsync(new byte[(32 * Megabyte) + 1], expectContinue: true);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Restore_ReplacesTheStatsActivityAndGameNamesHeldInMemory()
    {
        PresenceManager manager = Host.Services.GetRequiredService<PresenceManager>();
        byte[] zip = ZipWithContent(
            ("stats.json", """{"Playtime":{"alice":{"440":{"2026-12-01":120}}},"Counters":{}}"""),
            ("events.json", """[{"Timestamp":"2026-12-01T00:00:00Z","Username":"alice","Level":"info","Message":"restored"}]"""),
            ("gamenames.json", """{"440":"Team Fortress 2"}"""));
        AccountRecord alice = new() { Username = "alice", AppId = 440 };

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AccountSnapshot snapshot = manager.GetSnapshot(alice);
        Assert.Equal(2, snapshot.EmulatedMinutes);
        Assert.Equal("Team Fortress 2", snapshot.ResolvedGameName);
        Assert.Equal("restored", Assert.Single(manager.GetRecentEvents(10)).Message);
    }

    [Fact]
    public async Task Restore_OfABackupFromBeforeUsers_KeepsTheCurrentUsersSignedIn()
    {
        byte[] zip = ZipWithContent(("gamenames.json", """{"440":"Team Fortress 2"}"""));

        using HttpResponseMessage response = await RestoreAsync(zip);
        using HttpResponseMessage after = await Host.Client.GetAsync(new Uri("/api/users", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (response.StatusCode, after.StatusCode));
    }

    [Theory]
    [InlineData("""{"users":[]}""")]
    [InlineData("""{"users":[{"id":"1","username":"viewer","passwordHash":"plain","role":"Visitor","accounts":["alice"],"securityStamp":"s"}]}""")]
    public async Task Restore_WithAnEmptyOrBrokenUserList_IsRefusedBeforeAnyWrite(string users)
    {
        using HttpResponseMessage response = await RestoreAsync(ZipWithContent(("users.json", users)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("users.json is not a valid user list", await ErrorOf(response), StringComparison.Ordinal);
        Assert.NotNull(Host.Users.FindById(Host.Admin.Id));
    }

    [Fact]
    public async Task Restore_OfAnotherInstancesUsers_SignsOutTheRestoringSession()
    {
        string otherUsers = await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "users.json"));
        Host.Users.SetPassword(Host.Admin.Id, ApiHost.PasswordHash, mustChangePassword: false);
        HttpClient fresh = Host.SignedIn(Host.Sessions.Create(Host.Users.FindById(Host.Admin.Id) ?? Host.Admin));

        using ByteArrayContent backup = new(ZipWithContent(("users.json", otherUsers))) { Headers = { ContentType = new("application/zip") } };
        using HttpResponseMessage response = await fresh.PostAsync(new Uri("/api/restore", UriKind.Relative), backup);
        using HttpResponseMessage after = await fresh.GetAsync(new Uri("/api/users", UriKind.Relative));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), (response.StatusCode, after.StatusCode));
    }

    [Fact]
    public async Task Restore_OfABackupWithoutWebhookList_ImportsItsAccountWebhooks()
    {
        WebhookStore webhooks = Host.Services.GetRequiredService<WebhookStore>();
        _ = webhooks.AddDiscord("Kept", "https://discord.com/api/webhooks/1/kept");
        byte[] zip = ZipWithContent((
            "accounts.json",
            """
            [{"Username":"alice","DiscordWebhookUrl":"https://discord.com/api/webhooks/2/alice"},
             {"Username":"bob","DiscordWebhookUrl":"https://discord.com/api/webhooks/1/kept"}]
            """));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Kept", "alice"], webhooks.GetAll().Select(webhook => webhook.Name));
        Assert.DoesNotContain("Webhook", await ReadIfAnyAsync("accounts.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_ReplacesTheWebhooksAndNotificationsHeldInMemory()
    {
        WebhookStore webhooks = Host.Services.GetRequiredService<WebhookStore>();
        Webhook kept = webhooks.AddDiscord("Kept", "https://discord.com/api/webhooks/1/kept").Webhook ?? throw new InvalidOperationException("list full");
        Host.Services.GetRequiredService<NotificationFeed>().Add([new NotificationDraft("alice", "Backed up", "", NotificationFeed.Info)]);
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));
        webhooks.Remove(kept.Id);
        Host.Services.GetRequiredService<NotificationFeed>().Add([new NotificationDraft(null, "After", "", NotificationFeed.Info)]);

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(kept, Assert.Single(webhooks.GetAll()));
        Assert.Equal(
            ["Backed up"],
            Host.Services.GetRequiredService<NotificationFeed>().Page().Items.Select(item => item.Title));
    }

    [Fact]
    public async Task Restore_BringsBackTheSetupStateHeldInMemory()
    {
        SetupStore setup = Host.Services.GetRequiredService<SetupStore>();
        setup.AcceptDisclaimer(complete: true);
        SetupState backedUp = setup.Get();
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));
        File.Delete(Path.Combine(Host.DataDirectory, "setup.json"));
        setup.Reload();

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(backedUp, setup.Get());
    }

    [Fact]
    public async Task Restore_OfAWebhookListFromBeforeIntegrations_KeepsItsWebhooksAsDiscordIntegrations()
    {
        WebhookStore webhooks = Host.Services.GetRequiredService<WebhookStore>();
        byte[] zip = ZipWithContent((
            "webhooks.json",
            """[{"id":"a","name":"Old","hint":"discord.com/…/1","url":"https://discord.com/api/webhooks/1/old","createdAt":"2026-11-01T12:00:00Z"}]"""));

        using HttpResponseMessage response = await RestoreAsync(zip);

        Webhook restored = Assert.Single(webhooks.GetAll());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((WebhookKind.Discord, true), (restored.Kind, restored.Enabled));
        Assert.Equal("https://discord.com/api/webhooks/1/old", webhooks.Decrypt(restored)?.Settings.Url);
    }

    [Fact]
    public async Task Restore_BringsBackTheLinkHistoryHeldInMemory()
    {
        LinkHistory links = Host.Services.GetRequiredService<LinkHistory>();
        LinkEvent linked = new(LinkKind.Linked, 1_700_000_000, 1_800_000_000);
        await links.RecordAsync("alice", linked);
        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));
        await links.ForgetAsync("alice");

        using HttpResponseMessage response = await RestoreAsync(zip);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([linked], links.Get("alice"));
    }

    [Fact]
    public async Task Backup_LeavesTheCredentialTimesOut()
    {
        PerAccountStore<CredentialTimes> credentials = Host.Services.GetRequiredService<PerAccountStore<CredentialTimes>>();
        await credentials.UpdateAsync("alice", _ => new CredentialTimes(1_600_000_000, 0, 0));

        byte[] zip = await Host.Client.GetByteArrayAsync(new Uri("/api/backup", UriKind.RelativeOrAbsolute));

        using ZipArchive archive = new(new MemoryStream(zip), ZipArchiveMode.Read);
        Assert.Null(archive.GetEntry("credential-changes.json"));
    }

    [Fact]
    public async Task Restore_OfOlderCredentialTimes_KeepsTheCurrentOnes()
    {
        PerAccountStore<CredentialTimes> credentials = Host.Services.GetRequiredService<PerAccountStore<CredentialTimes>>();
        CredentialTimes current = new(1_800_000_000, 0, 0);
        await credentials.UpdateAsync("alice", _ => current);
        string older = """{"alice":{"passwordChangedAt":1600000000,"emailChangedAt":0,"passwordResetAt":0}}""";

        using HttpResponseMessage response = await RestoreAsync(ZipWithContent(("credential-changes.json", older)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(current, credentials.Get("alice"));
        Assert.DoesNotContain("1600000000", await File.ReadAllTextAsync(Path.Combine(Host.DataDirectory, "credential-changes.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_OfABackupWithoutLinkHistory_KeepsTheCurrentOne()
    {
        LinkHistory links = Host.Services.GetRequiredService<LinkHistory>();
        LinkEvent linked = new(LinkKind.Relinked, 1_700_000_000, null);
        await links.RecordAsync("alice", linked);

        using HttpResponseMessage response = await RestoreAsync(ZipWithContent(("events.json", "[]")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([linked], links.Get("alice"));
    }

    private async Task WriteDataAsync(string relativePath, string content)
    {
        string path = Path.Combine(Host.DataDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? Host.DataDirectory);
        await File.WriteAllTextAsync(path, content);
    }

    private async Task<string?> ReadIfAnyAsync(string relativePath)
    {
        string path = Path.Combine(Host.DataDirectory, relativePath);
        return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
    }

    private async Task<HttpResponseMessage> RestoreAsync(byte[] zip, bool expectContinue = false)
    {
        using ByteArrayContent body = new(zip);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/restore", UriKind.RelativeOrAbsolute))
        {
            Content = body,
        };
        request.Headers.ExpectContinue = expectContinue;
        return await Host.Client.SendAsync(request);
    }

    private static byte[] ZipWithContent(params (string Name, string Content)[] entries)
    {
        MemoryStream buffer = new();

        using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Array.ForEach(entries, entry =>
            {
                using StreamWriter writer = new(archive.CreateEntry(entry.Name).Open());
                writer.Write(entry.Content);
            });
        }

        return buffer.ToArray();
    }

    private static byte[] Zip(params string[] entryNames)
    {
        MemoryStream buffer = new();

        using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Array.ForEach(entryNames, name => archive.CreateEntry(name).Open().Dispose());
        }

        return buffer.ToArray();
    }
}
