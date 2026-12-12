using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    // Only one selected annual snapshot per member. Replacing its year or
    // importing a statement drops every grant before new accounts can be shared.
    private sealed record PersonalFeed(int Year, BankActivity Data, string[] Selected,
        Guid? Reviewer = null, Guid? Installation = null);
    private IDataProtector PersonalProtector(PersonalBankConnection row, string purpose) =>
        protection.CreateProtector("CSweet.PersonalBank.v1", row.OrganizationId.ToString("N"), row.OwnerId.ToString("N"), purpose);
    private PersonalFeed PersonalData(PersonalBankConnection row) =>
        JsonSerializer.Deserialize<PersonalFeed>(PersonalProtector(row, "data").Unprotect(row.ProtectedFeed))!;

    private async Task<PersonalBankConnection?> PersonalAsync(Guid org, Guid owner, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.Id == owner && x.OrganizationId == org &&
            x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null, ct)) throw new UnauthorizedAccessException();
        return await db.Set<PersonalBankConnection>().SingleOrDefaultAsync(x => x.OrganizationId == org && x.OwnerId == owner, ct);
    }

    private static PersonalBankConnection RequireRevision(PersonalBankConnection? row, Guid revision) =>
        row != null && row.Revision == revision ? row : throw new InvalidOperationException("Reload your personal account settings.");

    private async Task SavePersonal(PersonalBankConnection row, PersonalFeed feed, CancellationToken ct)
    {
        row.ProtectedFeed = PersonalProtector(row, "data").Protect(JsonSerializer.Serialize(feed));
        row.Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
    }

    private (DateTimeOffset From, DateTimeOffset To) Period(int year)
    {
        if (year < 2000 || year > Now.Year) throw new ArgumentException("Choose a current or earlier year.");
        var start = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var end = year == Now.Year ? DateTimeOffset.FromUnixTimeSeconds(Now.ToUnixTimeSeconds()) : start.AddYears(1);
        if (end <= start) throw new ArgumentException("No elapsed activity for that year.");
        return (start, end);
    }

    public async Task<PersonalBankSettings> PersonalSettingsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        var row = await PersonalAsync(org, actor, ct);
        if (row == null) return new(Guid.Empty, "Disconnected", null, null, [], [], null, 0, false);
        var f = PersonalData(row);
        var options = await Reviewers(org).OrderBy(x => x.DisplayName).Select(x => new BankReviewer(x.Id, x.DisplayName)).ToArrayAsync(ct);
        bool granted = f.Reviewer != null && f.Installation != null && await Reviewers(org)
            .AnyAsync(x => x.Id == f.Reviewer && x.AgentInstallationId == f.Installation, ct);
        return new(row.Revision, f.Data.Status, row.NextRefresh, f.Year,
            f.Data.Accounts.Select(a => new BankChoice(a.Key, a.Name, a.Currency, granted && f.Selected.Contains(a.Key), null)).ToArray(),
            options, granted ? f.Reviewer : null, f.Data.Entries.Length, row.ProtectedAccess.Length > 0);
    }

    public async Task<PersonalBankSettings> ConnectPersonalAsync(Guid org, Guid actor, int year, ConnectBank input, CancellationToken ct)
    {
        Period(year);
        if (await PersonalAsync(org, actor, ct) != null) throw new InvalidOperationException("Disconnect the existing personal source first.");
        var row = new PersonalBankConnection { OrganizationId = org, OwnerId = actor };
        var access = await bridge.ClaimAsync(input.Token, ct);
        row.ProtectedAccess = PersonalProtector(row, "access").Protect(access);
        db.Add(row);
        await SavePersonal(row, new(year, Empty with { Status = "Awaiting refresh" }, []), ct);
        return await RefreshPersonalAsync(org, actor, year, row.Revision, ct);
    }

    public async Task<PersonalBankSettings> RefreshPersonalAsync(Guid org, Guid actor, int year, Guid revision, CancellationToken ct)
    {
        var (start, end) = Period(year);
        var row = RequireRevision(await PersonalAsync(org, actor, ct), revision);
        if (row.ProtectedAccess.Length == 0 || row.NextRefresh > Now)
            throw new InvalidOperationException("Check your connection and the next refresh time.");
        var old = PersonalData(row);
        // Up to five requests per annual scan. Persist the limit before network I/O.
        row.NextRefresh = Now.AddHours(6);
        await SavePersonal(row, old, ct);
        var access = PersonalProtector(row, "access").Unprotect(row.ProtectedAccess);
        var entries = new Dictionary<string, BankEntry>();
        var warnings = new HashSet<string>();
        BankBalance[]? accounts = null;
        try
        {
            for (var until = end; until > start;)
            {
                var since = until.AddDays(-89) > start ? until.AddDays(-89) : start;
                var part = await bridge.FetchRangeAsync(access, since, until, ct);
                if (part.Status == "Revoked")
                {
                    row.ProtectedAccess = "";
                    row.NextRefresh = null;
                    await SavePersonal(row, new(year, Empty with { Status = "Revoked" }, []), ct);
                    return await PersonalSettingsAsync(org, actor, ct);
                }
                accounts ??= part.Accounts;
                if (!accounts.Select(a => (a.Key, a.Currency)).ToHashSet().SetEquals(part.Accounts.Select(a => (a.Key, a.Currency))))
                    throw new FormatException();
                if (part.Status != "Connected") warnings.Add(part.Status);
                foreach (var item in part.Entries)
                    if ((!entries.TryAdd(item.Reference, item) && entries[item.Reference] != item) || entries.Count > 50000)
                        throw new FormatException();
                until = since;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException
            or FormatException or JsonException or InvalidOperationException or KeyNotFoundException or OverflowException or ArgumentException)
        {
            await SavePersonal(row, old with { Data = old.Data with { Status = "Stale. Scan incomplete. Refresh again or import statements." }, Selected = [], Reviewer = null, Installation = null }, ct);
            return await PersonalSettingsAsync(org, actor, ct);
        }
        // An empty provider interval cannot prove the account was inactive.
        if (old.Year == year && !old.Data.Status.StartsWith("Imported") && old.Data.Entries.Any(x => !entries.ContainsKey(x.Reference)))
        {
            warnings.Add("Prior activity is absent from the refresh. Compare statements.");
            foreach (var e in old.Data.Entries)
                if (accounts!.Any(a => a.Key == e.Account && old.Data.Accounts.Any(b => b.Key == a.Key && b.Currency == a.Currency)))
                    entries.TryAdd(e.Reference, e);
        }
        if (entries.Count > 50000) throw new InvalidOperationException("Select a smaller source.");
        var status = warnings.Count == 0 ? "Connected. Verify statement coverage." : "Partial. " + string.Join(" ", warnings);
        var data = new BankActivity(status, default, end, start, accounts ?? [], entries.Values.OrderBy(x => x.Posted).ThenBy(x => x.Reference).ToArray(), null);
        bool keep = old.Year == year && old.Selected.All(k => data.Accounts.Any(a => a.Key == k &&
            old.Data.Accounts.Any(prior => prior.Key == a.Key && prior.Currency == a.Currency)));
        await SavePersonal(row, keep ? old with { Data = data } : new(year, data, []), ct);
        return await PersonalSettingsAsync(org, actor, ct);
    }

    public async Task<PersonalBankSettings> SharePersonalAsync(Guid org, Guid actor, PersonalBankGrant input, CancellationToken ct)
    {
        var row = RequireRevision(await PersonalAsync(org, actor, ct), input.Revision);
        var f = PersonalData(row);
        if (input.Keys == null || input.Keys.Length != input.Keys.Distinct().Count() ||
            input.Keys.Any(k => !f.Data.Accounts.Any(a => a.Key == k))) throw new ArgumentException("Choose your own accounts.");
        Guid? reviewer = input.Keys.Length == 0 ? null : input.ReviewerId;
        Guid? installation = null;
        if (input.Keys.Length > 0)
        {
            if (f.Data.Status.StartsWith("Stale")) throw new InvalidOperationException("Refresh or replace stale evidence first.");
            installation = await Reviewers(org).Where(x => x.Id == reviewer).Select(x => x.AgentInstallationId)
                .SingleOrDefaultAsync(ct) ?? throw new ArgumentException("Choose an active reviewer.");
        }
        await SavePersonal(row, f with { Reviewer = reviewer, Installation = installation, Selected = input.Keys }, ct);
        return await PersonalSettingsAsync(org, actor, ct);
    }

    public async Task<PersonalBankSettings> DisconnectPersonalAsync(Guid org, Guid actor, Guid revision, CancellationToken ct)
    {
        db.Remove(RequireRevision(await PersonalAsync(org, actor, ct), revision));
        await db.SaveChangesAsync(ct);
        return await PersonalSettingsAsync(org, actor, ct);
    }

    public async Task<BankActivity> ReadPersonalAsync(Guid org, Guid agent, PersonalBankRead input, CancellationToken ct)
    {
        // Owner identity is derived from the running direct turn. Caller-supplied
        // user IDs and business leadership roles grant no access here.
        var turn = await db.ChatTurns.AsNoTracking().Where(t => t.Id == input.PersonalTurnId && t.OrganizationId == org &&
            t.TargetAgentOrganizationUserId == agent && (t.Status == ChatTurnStatus.Running || t.Status == ChatTurnStatus.Dispatching) &&
            t.UserMessage!.ConversationId == t.ConversationId && t.UserMessage.Role == ConversationRole.User &&
            t.Conversation!.OrganizationId == org && t.Conversation.ArchivedAt == null &&
            t.Conversation.Kind == ConversationKind.DirectHumanAgent && t.Conversation.IsPrivate &&
            t.Conversation.Participants.Count(p => p.LeftAt == null) == 2 &&
            t.Conversation.Participants.Any(p => p.OrganizationUserId == agent && p.LeftAt == null) &&
            t.Conversation.Participants.Any(p => p.OrganizationUserId == t.UserMessage.SenderOrganizationUserId && p.LeftAt == null))
            .Select(t => new { Owner = t.UserMessage!.SenderOrganizationUserId }).SingleOrDefaultAsync(ct);
        if (turn?.Owner is not Guid owner) throw new UnauthorizedAccessException();
        var row = await db.Set<PersonalBankConnection>().AsNoTracking().SingleOrDefaultAsync(r => r.OrganizationId == org && r.OwnerId == owner &&
            db.CoreOrganizationUsers.Any(x => x.Id == owner && x.OrganizationId == org && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Human), ct);
        if (row == null) return Empty;
        var feed = PersonalData(row);
        if (feed.Reviewer != agent || feed.Installation == null || feed.Selected.Length == 0 || feed.Year != input.Year ||
            !await Reviewers(org).AnyAsync(x => x.Id == agent && x.AgentInstallationId == feed.Installation, ct))
            return Empty;
        if (input.Offset < 0 || input.Offset != 0 && input.Revision == null || input.Revision != null && input.Revision != row.Revision)
            throw new InvalidOperationException("Request a fresh snapshot.");
        var keys = feed.Selected.ToHashSet();
        var entries = feed.Data.Entries.Where(e => keys.Contains(e.Account)).ToArray();
        if (input.Offset > entries.Length) throw new ArgumentException("Invalid page.");
        return feed.Data with
        {
            Revision = row.Revision,
            Accounts = feed.Data.Accounts.Where(a => keys.Contains(a.Key)).ToArray(),
            Entries = entries.Skip(input.Offset).Take(100).ToArray(),
            NextOffset = input.Offset + 100 < entries.Length ? input.Offset + 100 : null
        };
    }

    public async Task<PersonalBankSettings> ImportPersonalAsync(Guid org, Guid actor, PersonalStatement input, CancellationToken ct)
    {
        var (start, end) = Period(input.Year);
        var existing = await PersonalAsync(org, actor, ct);
        if (existing?.ProtectedAccess.Length > 0) throw new InvalidOperationException("Disconnect the live source before switching to statements.");
        if (existing?.Revision != input.Revision && (existing != null || input.Revision != Guid.Empty))
            throw new InvalidOperationException("Reload your personal accounts.");
        if (string.IsNullOrWhiteSpace(input.Csv) || input.Csv.Length > 3000000) throw new ArgumentException("Upload up to 3 MB of CSV.");
        var accounts = new Dictionary<string, BankBalance>();
        var rows = new Dictionary<string, BankEntry>();
        try
        {
            using var reader = new TextFieldParser(new StringReader(input.Csv.TrimStart('\uFEFF')));
            reader.SetDelimiters(",");
            if (reader.ReadFields() is not ["Date", "Account", "Currency", "Amount", "Description", "Reference"]) throw new FormatException();
            while (!reader.EndOfData)
            {
                if (reader.ReadFields() is not [var date, var account, var currency, var amount, var detail, var id] ||
                    !DateTimeOffset.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var posted) ||
                    posted < start || posted >= end || !Regex.IsMatch(account, @"\A[a-zA-Z][a-zA-Z0-9 _-]{0,39}\z") ||
                    !Regex.IsMatch(currency, @"\A[A-Z]{3}\z") || !Regex.IsMatch(amount, @"\A-?[0-9]{1,12}(\.[0-9]{1,2})?\z") ||
                    !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var dollars) ||
                    id.Length is 0 or > 128 || detail.Length is 0 or > 160 || detail.Any(char.IsControl)) throw new FormatException();
                string key = Digest(account.ToUpperInvariant() + "|" + currency);
                accounts.TryAdd(key, new(key, account, currency, 0, null, end));
                string reference = Digest(key + "|" + id);
                var entry = new BankEntry(key, posted, dollars, detail, reference);
                if (!rows.TryAdd(reference, entry) && rows[reference] != entry || accounts.Count > 250 || rows.Count > 50000) throw new FormatException();
            }
            if (rows.Count == 0) throw new FormatException();
        }
        catch (Exception ex) when (ex is FormatException or MalformedLineException)
        {
            throw new ArgumentException("Check CSV header, year, signed amounts, account aliases and unique transaction references.");
        }
        var row = existing ?? new PersonalBankConnection { OrganizationId = org, OwnerId = actor };
        if (existing == null) db.Add(row);
        // A statement set replaces the snapshot. Never add it to a bank feed
        // with incomparable transaction identifiers.
        var data = new BankActivity("Imported statements. Verify coverage.", default, end, start, accounts.Values.ToArray(),
            rows.Values.OrderBy(e => e.Posted).ThenBy(e => e.Reference).ToArray(), null);
        await SavePersonal(row, new(input.Year, data, []), ct);
        return await PersonalSettingsAsync(org, actor, ct);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
