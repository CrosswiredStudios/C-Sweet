using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    private sealed record Pairing(Guid User, string Identity, DateTimeOffset Until);
    private IDataProtector PairingKey => protection.CreateProtector("CSweet.Finance.Reviewer.v1");

    private async Task<ApplicationUser> VerifiedUser(Guid id, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user == null || !user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email) ||
            (user.LockoutEnabled && user.LockoutEnd > Now)) throw new UnauthorizedAccessException();
        return user;
    }

    private static string IdentityHash(ApplicationUser user) =>
        Digest(user.Email!.ToUpperInvariant() + "\n" + user.SecurityStamp);

    public async Task<ReviewPairing> CreatePairingAsync(Guid userId, CancellationToken ct)
    {
        var user = await VerifiedUser(userId, ct);
        var expires = Now.AddHours(24);
        var token = PairingKey.Protect(JsonSerializer.Serialize(new Pairing(user.Id, IdentityHash(user), expires)));
        return new(user.Email!, token, expires);
    }

    private async Task<string> GrantReviewAsync(FinanceBook row, BookData data, Guid actor, BookChange c, CancellationToken ct)
    {
        if (c.Reference is not { Length: > 0 and <= 2048 } || c.Account is not { Length: > 0 and <= 320 } ||
            string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 60 || c.Name.Any(char.IsControl) ||
            c.Date < Today || c.Date > Today.AddDays(30) || c.Amount is < 1901 or > 9900 || decimal.Truncate(c.Amount) != c.Amount)
            throw new ArgumentException("Check the reviewer code, email, client alias, year and expiration within 30 days.");
        Pairing? pairing;
        try { pairing = JsonSerializer.Deserialize<Pairing>(PairingKey.Unprotect(c.Reference.Trim())); }
        catch (CryptographicException) { pairing = null; }
        const string invalid = "Check the reviewer's verified email and request a fresh pairing code.";
        if (pairing == null || pairing.Until <= Now) throw new ArgumentException(invalid);
        ApplicationUser recipient;
        try { recipient = await VerifiedUser(pairing.User, ct); }
        catch (UnauthorizedAccessException) { throw new ArgumentException(invalid); }
        if (pairing.Identity != IdentityHash(recipient) ||
            !string.Equals(recipient.Email, c.Account.Trim(), StringComparison.OrdinalIgnoreCase) ||
            await Members(row.OrganizationId).AnyAsync(m => m.Id == actor && m.ApplicationUserId == recipient.Id, ct))
            throw new ArgumentException(invalid);
        var year = (int)c.Amount;
        var report = BookAnalysis.Report(data, new(year, 1, 1), new(year, 12, 31));
        data.ExternalReviews.RemoveAll(g => g.Summary.Through < Today ||
            (g.Recipient == recipient.Id && g.Summary.Year == year));
        if (data.ExternalReviews.Count >= 50) throw new ArgumentException("Revoke unused external reviews first.");
        var summary = new ExternalReview(c.Name.Trim(), year, row.Currency, c.Date, report.Income,
            report.Expense, report.Cash, report.Assets, report.Liabilities, report.Pending);
        data.ExternalReviews.Add(new(c.RequestId, actor, recipient.Id, recipient.Email!, summary));
        return $"External review · {c.RequestId} · {year} through {c.Date:yyyy-MM-dd}";
    }

    public async Task<ExternalReview[]> ExternalReviewsAsync(Guid userId, CancellationToken ct)
    {
        var user = await VerifiedUser(userId, ct);
        var today = Today;
        var deliveries = await db.Set<FinanceDelivery>().AsNoTracking()
            .Where(d => d.Recipient == userId && d.External && d.Ready && d.Due >= today)
            .OrderBy(d => d.Due).ThenBy(d => d.Source).Take(100).ToListAsync(ct);
        var results = new List<ExternalReview>();
        foreach (var group in deliveries.GroupBy(d => (d.OrganizationId,d.MemberKey,d.Currency)))
        {
            var (org, member, currency) = group.Key;
            var row = await db.Set<FinanceBook>().AsNoTracking().SingleOrDefaultAsync(b =>
                b.OrganizationId == org && b.MemberKey == member && b.Currency == currency, ct);
            if (row == null) continue;
            var selected = group.Select(d => d.Source).ToHashSet();
            foreach (var grant in Read(row).ExternalReviews.Where(g => selected.Contains(g.Id) &&
                g.Recipient == userId && g.Summary.Through >= today &&
                string.Equals(g.Email, user.Email, StringComparison.OrdinalIgnoreCase)))
            {
                if (!await Members(org).AnyAsync(m => m.Id == grant.Issuer, ct)) continue;
                if (member == Guid.Empty)
                {
                    try { await AuthorizeAsync(org, grant.Issuer, ct); }
                    catch (UnauthorizedAccessException) { continue; }
                }
                else if (member != grant.Issuer) continue;
                results.Add(grant.Summary);
            }
        }
        return results.ToArray();
    }

    // Compose the durable outbox and the book in the same SaveChanges operation.
    // The queue never contains email addresses, merchant names, amounts or free text.
    private async Task ScheduleDeliveriesAsync(FinanceBook row, BookData data, CancellationToken ct)
    {
        var existing = (await db.Set<FinanceDelivery>().Where(d => d.OrganizationId == row.OrganizationId &&
            d.MemberKey == row.MemberKey && d.Currency == row.Currency).ToListAsync(ct))
            .ToDictionary(d => (d.Recipient,d.Source,d.External));
        void Keep(Guid recipient, Guid source, bool external, DateOnly due)
        {
            if (existing.Remove((recipient, source, external), out var entry))
            {
                if (entry.Due != due) { entry.Due = due; entry.Ready = external; }
                return;
            }
            db.Add(new FinanceDelivery
            {
                OrganizationId = row.OrganizationId, MemberKey = row.MemberKey, Currency = row.Currency,
                Recipient = recipient, Source = source, Due = due, External = external, Ready = external
            });
        }
        foreach (var grant in data.ExternalReviews.Where(g => g.Summary.Through >= Today))
            Keep(grant.Recipient, grant.Id, true, grant.Summary.Through);
        if (data.ReminderRecipients.Count != 0)
        {
            var decisions = data.Decisions.ToDictionary(d => d.Key);
            foreach (var item in data.Items.Where(i => !i.Done && (BookAnalysis.Operations.Contains(i.Kind) ||
                i.Kind is "Document" or "Tax question" or "Filing review" or "Goal")))
            {
                var key = "item/" + item.Id.ToString("N");
                if (decisions.TryGetValue(key, out var decision) && decision.Status == "Dismissed") continue;
                var due = item.Date.AddDays(-7);
                if (decision?.Until is DateOnly snooze && snooze > due) due = snooze;
                foreach (var id in data.ReminderRecipients.Distinct()) Keep(id, item.Id, false, due);
            }
        }
        db.RemoveRange(existing.Values);
    }

    public async Task ActivateDueRemindersAsync(CancellationToken ct)
    {
        var today = Today;
        var rows = await db.Set<FinanceDelivery>()
            .Where(d => !d.Ready && !d.External && d.Due <= today)
            .OrderBy(d => d.Due).ThenBy(d => d.Source).Take(250).ToArrayAsync(ct);
        foreach (var row in rows) row.Ready = true;
        try { if (rows.Length > 0) await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { /* Next pulse discovers any remaining rows. */ }
        finally { foreach (var row in rows) db.Entry(row).State = EntityState.Detached; }
    }

    public async Task<FinanceAlert[]> FinanceAlertsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        if (!await Members(org).AnyAsync(m => m.Id == actor, ct)) throw new UnauthorizedAccessException();
        var company = true;
        try { await AuthorizeAsync(org,actor,ct); }
        catch (UnauthorizedAccessException) { company = false; }
        var today = Today;
        var rows = await db.Set<FinanceDelivery>().AsNoTracking()
            .Where(d => d.OrganizationId == org && d.Recipient == actor && !d.External &&
                (d.MemberKey == actor || (company && d.MemberKey == Guid.Empty)) && d.Ready && d.Due <= today)
            .OrderBy(d => d.Due).ThenBy(d => d.Source).Take(101).ToArrayAsync(ct);
        return rows.Select(d => new FinanceAlert(d.Source,d.MemberKey == actor,d.Currency,d.Due)).ToArray();
    }
}
