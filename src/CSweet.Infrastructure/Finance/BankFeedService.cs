using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using static CSweet.Infrastructure.Llm.InferenceBudgetService;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService(CSweetDbContext db, IDataProtectionProvider protection, SimpleFinBridge bridge, TimeProvider clock)
{
    private sealed record Feed(BankActivity Snapshot, Guid? Officer, BankSelection[] Selections, string[] Low, bool Unhealthy,
        DateTimeOffset? Attempted = null, Guid? Reviewer = null, Guid? ReviewerInstallation = null);
    private static readonly BankActivity Empty = new("Disconnected", default, default, default, [], [], null);
    private DateTimeOffset Now => clock.GetUtcNow();
    private IDataProtector Protector(Guid org, string purpose) =>
        protection.CreateProtector("CSweet.Bank.v1", org.ToString("N"), purpose);

    private Feed Decode(BankConnection row) => JsonSerializer.Deserialize<Feed>(
        Protector(row.OrganizationId, "feed").Unprotect(row.ProtectedFeed))!;

    private async Task SaveAsync(BankConnection row, Feed feed, CancellationToken ct)
    {
        row.ProtectedFeed = Protector(row.OrganizationId, "feed").Protect(JsonSerializer.Serialize(feed));
        row.Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
    }

    private async Task AuthorizeAsync(Guid org, Guid actor, CancellationToken ct)
    {
        if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, Now)
            .AnyAsync(x => x.Id == actor && x.EmployeeType == EmployeeType.Human, ct))
            throw new UnauthorizedAccessException();
    }

    private IQueryable<OrganizationUser> FinancialOfficers(Guid org) =>
        Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, Now)
            .Where(x => x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null);

    private IQueryable<OrganizationUser> Reviewers(Guid org) => db.CoreOrganizationUsers.AsNoTracking().Where(x =>
        x.OrganizationId == org && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null);

    private async Task<bool> IsCurrentReviewer(Guid org, Feed feed, Guid actor, CancellationToken ct) =>
        feed.Reviewer == actor && feed.ReviewerInstallation.HasValue && feed.Selections.Length > 0 &&
        await Reviewers(org).AnyAsync(x => x.Id == actor && x.AgentInstallationId == feed.ReviewerInstallation, ct) &&
        await FinancialOfficers(org).AnyAsync(x => x.Id == feed.Officer, ct);

    public async Task<FinanceContacts> ContactsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        if (!await Reviewers(org).AnyAsync(x => x.Id == actor, ct)) throw new UnauthorizedAccessException();
        var executives = await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, Now)
            .Where(x => x.EmployeeType == EmployeeType.Human).Select(x => x.Id).ToArrayAsync(ct);
        var officer = await FinancialOfficers(org).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        var row = await db.Set<BankConnection>().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        var feed = row == null ? null : Decode(row);
        var reviewer = feed?.Reviewer is Guid id && (actor == id || actor == officer) &&
            await IsCurrentReviewer(org, feed, id, ct) ? id : (Guid?)null;
        return new(executives, officer, reviewer);
    }

    private async Task<BankConnection> CurrentAsync(Guid org, Guid revision, CancellationToken ct) =>
        await db.Set<BankConnection>().SingleOrDefaultAsync(x => x.OrganizationId == org && x.Revision == revision, ct)
        ?? throw new InvalidOperationException("Bank settings changed. Reload before continuing.");

    public async Task<BankSettings> SettingsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        var officer = await FinancialOfficers(org).Select(x => new { x.Id, x.DisplayName }).SingleOrDefaultAsync(ct);
        var row = await db.Set<BankConnection>().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        if (row == null) return new(Guid.Empty, Empty.Status, null, null, officer?.Id, officer?.DisplayName, []);
        var feed = Decode(row);
        var snapshot = feed.Snapshot;
        var choices = snapshot.Accounts.Select(a =>
        {
            var grant = officer != null && officer.Id == feed.Officer ? feed.Selections.FirstOrDefault(x => x.Key == a.Key) : null;
            return new BankChoice(a.Key, a.Name, a.Currency, grant != null, grant?.AlertBelow);
        }).ToArray();
        var reviewers = await Reviewers(org).Where(x => x.Id != (officer == null ? Guid.Empty : officer.Id))
            .OrderBy(x => x.DisplayName).Select(x => new BankReviewer(x.Id, x.DisplayName)).ToArrayAsync(ct);
        return new(row.Revision, snapshot.Status, snapshot.SyncedAt == default ? null : snapshot.SyncedAt,
            row.NextAttempt, officer?.Id, officer?.DisplayName, choices, reviewers,
            feed.Reviewer is Guid id && await IsCurrentReviewer(org, feed, id, ct) ? id : null);
    }

    public async Task<BankSettings> ConnectAsync(Guid org, Guid actor, ConnectBank setup, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        if (await db.Set<BankConnection>().AnyAsync(x => x.OrganizationId == org, ct))
            throw new InvalidOperationException("Disconnect the existing bank feed before connecting a new one.");
        var access = await bridge.ClaimAsync(setup.Token, ct);
        var row = new BankConnection { OrganizationId = org, ProtectedAccess = Protector(org, "access").Protect(access), NextAttempt = Now };
        db.Add(row);
        // Persist the single-use exchange before attempting discovery.
        await SaveAsync(row, new(Empty with { Status = "Awaiting sync" }, null, [], [], false), ct);
        await SyncAsync(org, row.Revision, ct);
        return await SettingsAsync(org, actor, ct);
    }

    public async Task<BankSettings> SelectAsync(Guid org, Guid actor, BankConsent consent, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        var row = await CurrentAsync(org, consent.Revision, ct);
        var feed = Decode(row);
        if (consent.Selected == null || consent.Selected.Any(x => x == null || x.AlertBelow is < 0 or > 1000000000000m ||
            !feed.Snapshot.Accounts.Any(a => a.Key == x.Key)) ||
            consent.Selected.DistinctBy(x => x.Key).Count() != consent.Selected.Length)
            throw new ArgumentException("Select discovered accounts and valid nonnegative thresholds.");
        if (consent.Selected.Length > 0 && !await FinancialOfficers(org).AnyAsync(x => x.Id == consent.OfficerId, ct))
            throw new InvalidOperationException("Check the appointed CFO before granting access.");
        var officer = consent.Selected.Length == 0 ? null : consent.OfficerId;
        Guid? reviewer = officer == null ? null : consent.ReviewerId;
        Guid? installation = reviewer == null ? null : await Reviewers(org).Where(x => x.Id == reviewer && x.Id != officer)
            .Select(x => x.AgentInstallationId).SingleOrDefaultAsync(ct) ?? throw new ArgumentException("Select a separate active agent reviewer.");
        await CommitAsync(row, feed with { Officer = officer, Selections = consent.Selected, Reviewer = reviewer, ReviewerInstallation = installation,
            Low = officer == feed.Officer ? feed.Low : [] }, ct);
        return await SettingsAsync(org, actor, ct);
    }

    public async Task<BankSettings> DisconnectAsync(Guid org, Guid actor, Guid revision, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        db.Remove(await CurrentAsync(org, revision, ct));
        await db.SaveChangesAsync(ct);
        return await SettingsAsync(org, actor, ct);
    }

    public async Task<BankSettings> RefreshAsync(Guid org, Guid actor, Guid revision, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        await SyncAsync(org, revision, ct, manual: true);
        return await SettingsAsync(org, actor, ct);
    }

    internal async Task SyncAsync(Guid org, Guid revision, CancellationToken ct, bool manual = false)
    {
        var row = await CurrentAsync(org, revision, ct);
        if (row.NextAttempt == null || (!manual && row.NextAttempt > Now)) return;
        var feed = Decode(row);
        if (manual && (feed.Attempted > Now.AddHours(-1) ||
            feed.Snapshot.Status.StartsWith("Stale") && row.NextAttempt > Now))
            throw new InvalidOperationException("Wait at least one hour between refreshes or until the scheduled retry.");
        // Reserve the next attempt with an optimistic revision before contacting the provider.
        row.NextAttempt = Now.AddHours(1);
        feed = feed with { Attempted = Now };
        await SaveAsync(row, feed, ct);
        BankActivity snapshot;
        try
        {
            snapshot = await bridge.FetchAsync(Protector(org, "access").Unprotect(row.ProtectedAccess), Now, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or
            OperationCanceledException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException
            or ArgumentException or OverflowException)
        {
            snapshot = feed.Snapshot with { Status = "Stale. Update failed. Check SimpleFIN and retry later." };
        }
        if (snapshot.Status == "Revoked")
        {
            row.ProtectedAccess = "";
            row.NextAttempt = null;
            feed = feed with { Selections = [], Reviewer = null, ReviewerInstallation = null };
        }
        else row.NextAttempt = Now.AddHours(snapshot.Status.StartsWith("Stale") ? 3 : 24);
        await CommitAsync(row, feed with { Snapshot = snapshot }, ct);
    }

    private async Task CommitAsync(BankConnection row, Feed feed, CancellationToken ct)
    {
        var snapshot = feed.Snapshot;
        var active = await FinancialOfficers(row.OrganizationId).AnyAsync(x => x.Id == feed.Officer, ct);
        var low = new List<string>();
        bool unhealthy = snapshot.Status != "Connected";
        foreach (var grant in feed.Selections)
        {
            var a = snapshot.Accounts.FirstOrDefault(x => x.Key == grant.Key);
            if (a == null || a.AsOf < Now.AddDays(-2)) unhealthy = true;
            if (a != null && (a.Available ?? a.Balance) < grant.AlertBelow) low.Add(a.Key);
        }
        if (active && (low.Except(feed.Low).Any() || unhealthy && !feed.Unhealthy))
            await NotifyAsync(db, row.OrganizationId, feed.Officer!.Value, $"bank:{row.Revision:N}",
                unhealthy ? "Bank feed needs attention" : "Bank balance below threshold",
                "Review the latest bank balances and connection in Approvals → Bank accounts.", Now, ct);
        await SaveAsync(row, feed with { Low = low.ToArray(), Unhealthy = active && unhealthy }, ct);
    }

    private static BankActivity Selected(BankConnection row, Feed feed)
    {
        var keys = feed.Selections.Select(x => x.Key).ToHashSet();
        var accounts = feed.Snapshot.Accounts.Where(x => keys.Contains(x.Key)).ToArray();
        var status = accounts.Length != keys.Count ? "Partial. A selected account is missing. Review SimpleFIN." : feed.Snapshot.Status;
        return feed.Snapshot with { Revision = row.Revision, Status = status, Accounts = accounts,
            Entries = feed.Snapshot.Entries.Where(x => keys.Contains(x.Account)).ToArray() };
    }

    public async Task<BankActivity> ReadAsync(Guid org, Guid actor, int offset, Guid? revision, CancellationToken ct)
    {
        var officer = await FinancialOfficers(org).AnyAsync(x => x.Id == actor, ct);
        var row = await db.Set<BankConnection>().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        if (row == null && !officer) throw new UnauthorizedAccessException("A bank grant is required.");
        if (row == null) return Empty;
        var feed = Decode(row);
        if (!officer && !await IsCurrentReviewer(org, feed, actor, ct))
            throw new UnauthorizedAccessException("A current bank review grant is required.");
        if ((officer && feed.Officer != actor) || feed.Selections.Length == 0)
            return Empty with { Status = feed.Snapshot.Status == "Revoked" ? "Revoked" : "No accounts shared." };
        var data = Selected(row, feed);
        if (offset < 0 || offset > data.Entries.Length || (offset != 0 || revision != null) && revision != row.Revision)
            throw new InvalidOperationException("The bank snapshot changed. Request a new report.");
        const int size = 100;
        return data with { Entries = data.Entries.Skip(offset).Take(size).ToArray(),
            NextOffset = data.Entries.Length - offset > size ? offset + size : null };
    }

    public async Task<string> ExportAsync(Guid org, Guid actor, Guid revision, CancellationToken ct)
    {
        await AuthorizeAsync(org, actor, ct);
        var row = await CurrentAsync(org, revision, ct);
        var data = Selected(row, Decode(row));
        static string Quote(string s) => "\"" + (s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' ? "'" : "") + s.Replace("\"", "\"\"") + "\"";
        var accounts = data.Accounts.ToDictionary(a => a.Key);
        var csv = new System.Text.StringBuilder("Posted UTC,Account,Currency,Amount,Description,Reference,Category,Receipt,Feed status,Sync UTC\r\n");
        foreach (var e in data.Entries.OrderBy(x => x.Posted))
        {
            var a = accounts[e.Account];
            csv.Append(CultureInfo.InvariantCulture, $"{e.Posted:u},{Quote(a.Name)},{a.Currency},{e.Amount},{Quote(e.Description)},{e.Reference},Unreviewed,,{Quote(data.Status)},{data.SyncedAt:u}\r\n");
        }
        return csv.ToString();
    }
}
