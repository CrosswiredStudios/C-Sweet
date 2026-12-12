using System.Globalization;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    private sealed record Source(Guid Org, Guid? Owner, BankActivity Data, int? Year, bool Imported,
        Guid? Officer, Guid? Reviewer, HashSet<string> Shared, HashSet<string> Low)
    {
        public string Key(string subject) => Digest($"{Org:N}/{Owner:N}/{(Imported ? "csv" : "bank")}/{subject}");
        public string PostingKey(BankEntry entry, string currency) => Key(JsonSerializer.Serialize(new
        {
            entry.Account,
            entry.Reference,
            entry.Posted,
            entry.Amount,
            entry.Description,
            currency
        }));
    }

    private sealed record Annotation(FinanceReview? Review, string? ReceiptType, decimal? Limit, Guid Actor, DateTimeOffset Changed);
    private IDataProtector RecordKey(Source source, string key, string purpose) =>
        protection.CreateProtector("CSweet.FinanceWorkspace.v1", source.Org.ToString("N"),
            source.Owner?.ToString("N") ?? "business", key, purpose);

    // Human reads use their own authority. Selecting a connection here never
    // impersonates an agent or extends any platform capability.
    private async Task<Source> SourceAsync(Guid org, Guid actor, bool personal, CancellationToken ct)
    {
        if (personal)
        {
            var row = await PersonalAsync(org, actor, ct);
            if (row == null) return new(org, actor, Empty, null, false, null, null, [], []);
            var data = PersonalData(row);
            bool active = data.Reviewer != null && data.Installation != null &&
                await Reviewers(org).AnyAsync(x => x.Id == data.Reviewer && x.AgentInstallationId == data.Installation, ct);
            return new(org, actor, data.Data with { Revision = row.Revision }, data.Year,
                data.Data.Status.StartsWith("Imported"), null, active ? data.Reviewer : null,
                active ? data.Selected.ToHashSet() : [], []);
        }
        await AuthorizeAsync(org, actor, ct);
        var officer = await FinancialOfficers(org).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        var business = await db.Set<BankConnection>().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        if (business == null) return new(org, null, Empty, null, false, officer, null, [], []);
        var feed = Decode(business);
        var reviewer = feed.Reviewer is Guid agent && await IsCurrentReviewer(org, feed, agent, ct) ? agent : (Guid?)null;
        var shared = officer != null && officer == feed.Officer;
        return new(org, null, feed.Snapshot with { Revision = business.Revision }, null, false, officer, reviewer,
            shared ? feed.Selections.Select(x => x.Key).ToHashSet() : [], shared ? feed.Low.ToHashSet() : []);
    }

    private Annotation DecodeReview(Source source, string id, string value) =>
        JsonSerializer.Deserialize<Annotation>(RecordKey(source, id, "review").Unprotect(value))!;

    private IQueryable<FinanceRecord> Records(Source source) => db.Set<FinanceRecord>().Where(x =>
        x.OrganizationId == source.Org && x.OwnerId == source.Owner);

    public async Task<FinanceDirectory> DirectoryAsync(Guid org, Guid actor, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.Id == actor && x.OrganizationId == org &&
            x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null, ct)) throw new UnauthorizedAccessException();
        bool business = true;
        try { await AuthorizeAsync(org, actor, ct); } catch (UnauthorizedAccessException) { business = false; }
        var agents = await Reviewers(org).OrderBy(a => a.DisplayName)
            .Select(a => new FinanceColleague(a.Id, a.DisplayName, a.Role == null ? null : a.Role.Name, a.AgentInstallationId!.Value)).ToArrayAsync(ct);
        return new(actor, business, agents);
    }

    public async Task<FinanceWorkspace> WorkspaceAsync(Guid org, Guid actor, bool personal, FinanceQuery query, CancellationToken ct, bool export = false)
    {
        var source = await SourceAsync(org, actor, personal, ct);
        if (query.Revision.HasValue && source.Data.Revision != query.Revision) throw RefreshWorkspace();
        var reviews = new Dictionary<string, Annotation>();
        if (source.Data.Accounts.Length > 0)
        {
            // Receipt bytes are only decrypted on an explicit download.
            var items = await Records(source).AsNoTracking().Select(x => new { x.Id, x.ProtectedReview }).ToListAsync(ct);
            foreach (var item in items) reviews[item.Id] = DecodeReview(source, item.Id, item.ProtectedReview);
        }
        return BuildWorkspace(source, query, reviews, Now, export);
    }

    public async Task<string> WorkspaceCsvAsync(Guid org, Guid actor, bool personal, FinanceQuery query, CancellationToken ct)
    {
        if (query.Revision is null) throw RefreshWorkspace();
        var view = await WorkspaceAsync(org, actor, personal, query, ct, true);
        static string Q(string s) => "\"" + (s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' ? "'" : "") + s.Replace("\"", "\"\"") + "\"";
        var csv = new System.Text.StringBuilder("Posted UTC,Account,Currency,Amount,Description,Category,Tax review,Receipt,Note,Reference,Source status\r\n");
        foreach (var e in view.Postings)
        {
            var receipt = e.ReceiptType ?? (e.Review?.DocumentId == null ? "" : "Linked document");
            csv.Append(CultureInfo.InvariantCulture, $"{e.Posted:u},{Q(e.Name)},{view.Currency},{e.Amount},{Q(e.Description)},{Q(e.Review?.Category ?? FinanceCategories.Pending)},{(e.Review?.TaxReview == true ? "Yes" : "No")},{Q(receipt)},{Q(e.Review?.Note ?? "")},{Q(e.Reference)},{Q(view.Status)}\r\n");
        }
        return csv.ToString();
    }

    private static InvalidOperationException RefreshWorkspace() => new("Financial records changed. Refresh and review the latest values.");

    private static string FindPosting(Source source, string reference)
    {
        var posting = source.Data.Entries.FirstOrDefault(x => x.Reference == reference);
        if (posting == null || string.IsNullOrWhiteSpace(reference)) throw RefreshWorkspace();
        return source.PostingKey(posting, source.Data.Accounts.Single(x => x.Key == posting.Account).Currency);
    }

    private static string ReceiptFormat(byte[] bytes)
    {
        if (bytes.Length is < 8 or > FinanceCategories.MaxReceiptBytes) throw new ArgumentException("Choose a receipt up to 4 MB.");
        if (bytes.AsSpan().StartsWith("%PDF-"u8)) return "application/pdf";
        if (bytes is [255, 216, 255, ..]) return "image/jpeg";
        if (bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..]) return "image/png";
        throw new ArgumentException("Choose a PNG, JPEG or PDF receipt.");
    }

    public async Task<(byte[] Content, string Type)> ReceiptAsync(Guid org, Guid actor, bool personal, string reference,
        Guid revision, CancellationToken ct)
    {
        var source = await SourceAsync(org, actor, personal, ct);
        if (source.Data.Revision != revision) throw RefreshWorkspace();
        string id = FindPosting(source, reference);
        var record = await Records(source).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (record?.ProtectedReceipt == null) throw new KeyNotFoundException();
        var file = RecordKey(source, id, "file").Unprotect(record.ProtectedReceipt);
        return (file, ReceiptFormat(file));
    }

    public async Task UpdatePostingAsync(Guid org, Guid actor, bool personal, FinanceChange change, CancellationToken ct)
    {
        var source = await SourceAsync(org, actor, personal, ct);
        if (change.Revision == Guid.Empty || change.Revision != source.Data.Revision) throw RefreshWorkspace();
        var key = FindPosting(source, change.Reference);
        var record = await Records(source).SingleOrDefaultAsync(x => x.Id == key, ct);
        if (change.Review is not { } review)
        {
            if (change.Receipt != null) throw new ArgumentException("Provide receipt details.");
            if (record == null) return;
            db.Remove(record);
        }
        else
        {
            if (!(personal ? FinanceCategories.Personal : FinanceCategories.Company).Contains(review.Category) ||
                review.Note == null || review.Note.Length > 500 || review.Note.Any(char.IsControl) ||
                review.DocumentId.HasValue != review.DocumentRevisionId.HasValue ||
                personal && review.DocumentId != null ||
                review.TaxReview && review.Category is FinanceCategories.Transfer or FinanceCategories.Excluded)
                throw new ArgumentException("Check category, tax flag and evidence.");
            if (change.RemoveReceipt && change.Receipt != null) throw new ArgumentException("Choose one receipt action.");
            var type = change.Receipt != null ? ReceiptFormat(change.Receipt) :
                record == null ? null : DecodeReview(source, key, record.ProtectedReview).ReceiptType;
            record ??= NewRecord(source, key);
            if (change.Receipt != null)
            {
                record.ProtectedReceipt = RecordKey(source, key, "file").Protect(change.Receipt);
            }
            if (change.RemoveReceipt) { record.ProtectedReceipt = null; type = null; }
            record.ProtectedReview = RecordKey(source, key, "review").Protect(
                JsonSerializer.Serialize(new Annotation(review, type, null, actor, Now)));
        }
        await CommitWorkspace(source, ct);
    }

    public async Task UpdateBudgetAsync(Guid org, Guid actor, bool personal, FinanceBudget input, CancellationToken ct)
    {
        var source = await SourceAsync(org, actor, personal, ct);
        if (input.Revision == Guid.Empty || input.Revision != source.Data.Revision) throw RefreshWorkspace();
        if (!source.Data.Accounts.Any(x => x.Currency == input.Currency) ||
            input.MonthlyLimit is decimal n && (n <= 0 || n > 1000000000000m || Math.Round(n, 2) != n))
            throw new ArgumentException("Use a positive monthly amount with at most two decimal places.");
        var key = source.Key("budget/" + input.Currency);
        var record = await Records(source).SingleOrDefaultAsync(x => x.Id == key, ct);
        if (input.MonthlyLimit == null)
        {
            if (record == null) return;
            db.Remove(record);
        }
        else
        {
            record ??= NewRecord(source, key);
            record.ProtectedReview = RecordKey(source, key, "review").Protect(
                JsonSerializer.Serialize(new Annotation(null, null, input.MonthlyLimit, actor, Now)));
        }
        await CommitWorkspace(source, ct);
    }

    private FinanceRecord NewRecord(Source source, string key)
    {
        var item = new FinanceRecord
        {
            Id = key,
            OrganizationId = source.Org,
            OwnerId = source.Owner,
            BusinessId = source.Owner == null ? source.Org : null
        };
        db.Add(item);
        return item;
    }

    private async Task CommitWorkspace(Source source, CancellationToken ct)
    {
        // The original connection revision is also the EF concurrency token.
        // A concurrent refresh, disconnect or edit aborts the entire write.
        if (source.Owner is Guid owner)
            db.Set<PersonalBankConnection>().Local.Single(x => x.OrganizationId == source.Org && x.OwnerId == owner).Revision = Guid.NewGuid();
        else db.Set<BankConnection>().Local.Single(x => x.OrganizationId == source.Org).Revision = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
    }
}
