using CSweet.Contracts.Core;
using System.Globalization;
using static CSweet.Contracts.Core.FinanceCategories;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    private static string MonthKey(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static FinanceWorkspace BuildWorkspace(Source s, FinanceQuery q, Dictionary<string, Annotation> reviews,
        DateTimeOffset now, bool export = false)
    {
        var data = s.Data;
        var accounts = data.Accounts.Select(a => new FinanceAccount(a.Key, a.Name, a.Currency,
            s.Imported ? null : a.Balance, s.Imported ? null : a.AsOf, s.Shared.Contains(a.Key), s.Low.Contains(a.Key))).ToArray();
        if (accounts.Length == 0 || data.SyncedAt <= data.Since)
            return new(data.Revision, data.Status, null, null, s.Imported, s.Year, s.Officer, s.Reviewer, accounts,
                "", "", [], true, [], null, 0, []);
        if (q.Offset < 0 || q.Offset > 0 && !q.Revision.HasValue || q.Search?.Length > 100)
            throw new ArgumentException("Check the requested page.");
        var currency = string.IsNullOrEmpty(q.Currency) ? accounts[0].Currency : q.Currency;
        var chosen = accounts.Where(a => a.Currency == currency && (string.IsNullOrEmpty(q.Account) || a.Key == q.Account))
            .ToDictionary(a => a.Key);
        if (chosen.Count == 0) throw RefreshWorkspace();
        var monthStart = new DateTimeOffset(data.Since.Year, data.Since.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var months = new List<string>();
        for (var m = monthStart; m < data.SyncedAt && months.Count < 13; m = m.AddMonths(1)) months.Add(MonthKey(m));
        months.Reverse();
        var entries = data.Entries.Where(e => chosen.ContainsKey(e.Account)).OrderByDescending(e => e.Posted)
            .ThenBy(e => e.Reference, StringComparer.Ordinal).ToArray();
        var month = string.IsNullOrEmpty(q.Month) ? MonthKey(entries.FirstOrDefault()?.Posted ?? data.SyncedAt.AddTicks(-1)) : q.Month;
        if (month != "all" && !months.Contains(month)) throw RefreshWorkspace();
        bool risky = data.Status.StartsWith("Stale") || data.Status.StartsWith("Partial") || data.Status.StartsWith("Revoked");
        bool Partial(string key)
        {
            var from = DateTimeOffset.ParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            return risky || data.Since > from || data.SyncedAt < from.AddMonths(1);
        }
        var periods = months.Select(k =>
        {
            var batch = entries.Where(e => MonthKey(e.Posted) == k).ToArray();
            return new FinancePeriod(k, batch.Where(e => e.Amount > 0).Sum(e => e.Amount),
                -batch.Where(e => e.Amount < 0).Sum(e => e.Amount), Partial(k));
        }).ToArray();
        bool partial = month == "all" ? risky || periods.Any(p => p.Partial) : Partial(month);
        var prior = month == "all" ? null : periods.ElementAtOrDefault(months.IndexOf(month) + 1);
        // Repetition and outliers are prompts to inspect a posting, never ledger decisions.
        var recurring = entries.Where(e => e.Amount < 0 && !string.IsNullOrWhiteSpace(e.Description) &&
            e.Description != "Unspecified").GroupBy(e => (e.Account, e.Description, e.Amount))
            .Where(g => g.Select(e => MonthKey(e.Posted)).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet();
        var debits = entries.Where(e => e.Amount < 0).Select(e => -e.Amount).Order().ToArray();
        decimal? typical = debits.Length >= 5 ? (debits[(debits.Length - 1) / 2] + debits[debits.Length / 2]) / 2 : null;
        var items = entries.Where(e => month == "all" || MonthKey(e.Posted) == month).Select(e =>
        {
            var info = reviews.GetValueOrDefault(s.PostingKey(e, currency));
            return new FinancePosting(e.Reference, e.Account, chosen[e.Account].Name, e.Posted, e.Amount, e.Description,
                recurring.Contains((e.Account, e.Description, e.Amount)), typical is decimal med && -e.Amount > med * 3,
                info?.Review, info?.ReceiptType, info?.Changed);
        }).ToArray();
        static decimal In(IEnumerable<FinancePosting> rows) => rows.Where(x => x.Amount > 0).Sum(x => x.Amount);
        static decimal Out(IEnumerable<FinancePosting> rows) => -rows.Where(x => x.Amount < 0).Sum(x => x.Amount);
        var transfers = items.Where(x => x.Review?.Category == Transfer);
        var classified = items.Where(x => x.Review != null && x.Review.Category is not (Transfer or Excluded));
        var categories = items.GroupBy(x => x.Review?.Category ?? Pending).Select(g => new FinanceCategory(g.Key, g.Count(), In(g), Out(g)))
            .OrderByDescending(g => g.Out).ThenByDescending(g => g.In).ToArray();
        decimal? balance = s.Imported ? null : chosen.Values.Sum(a => a.Balance!.Value);
        decimal? budget = string.IsNullOrEmpty(q.Account) && month != "all" ?
            reviews.GetValueOrDefault(s.Key("budget/" + currency))?.Limit : null;
        decimal? forecast = null, runway = null;
        var days = (decimal)(data.SyncedAt - data.Since).TotalDays;
        if (!risky && balance is decimal total && days >= 7 && entries.Length != 0 && data.SyncedAt > now.AddDays(-2)
            && chosen.Values.All(a => a.AsOf >= now.AddDays(-2) && a.AsOf <= now.AddHours(1)))
        {
            var daily = entries.Sum(e => e.Amount) / days;
            forecast = total + daily * 91;
            if (daily < 0 && total > 0) runway = Math.Min(1000000, total / (-daily));
        }
        var summary = new FinanceCashReport(items.Length, In(items), Out(items), In(transfers), Out(transfers),
            In(classified), Out(classified), items.Count(x => x.Review == null), items.Count(x => x.Review?.TaxReview == true),
            items.Count(x => x.Unusual), items.Count(x => x.Recurring), balance, budget, forecast, runway,
            !partial && prior is { Partial: false } ? prior.Out : null, categories, periods);
        IEnumerable<FinancePosting> filtered = q.Filter switch
        {
            null or "" or "all" => items,
            "in" => items.Where(x => x.Amount > 0),
            "out" => items.Where(x => x.Amount < 0),
            "review" => items.Where(x => x.Review == null),
            "tax" => items.Where(x => x.Review?.TaxReview == true),
            "unusual" => items.Where(x => x.Unusual),
            "recurring" => items.Where(x => x.Recurring),
            "receipt" => items.Where(x => x.ReceiptType != null || x.Review?.DocumentId != null),
            "transfer" => transfers,
            "classified" => classified,
            _ => throw new ArgumentException("Unknown activity filter.")
        };
        if (!string.IsNullOrEmpty(q.Category)) filtered = filtered.Where(x => (x.Review?.Category ?? Pending) == q.Category);
        if (!string.IsNullOrWhiteSpace(q.Search)) filtered = filtered.Where(x => x.Description.Contains(q.Search, StringComparison.OrdinalIgnoreCase)
            || x.Review?.Note.Contains(q.Search, StringComparison.OrdinalIgnoreCase) == true);
        var hits = filtered.ToArray();
        int[] missing = s.Year.HasValue ? Enumerable.Range(1, 12).Where(m => !entries.Any(e => e.Posted.UtcDateTime.Month == m)).ToArray() : [];
        return new(data.Revision, data.Status, data.Since, data.SyncedAt, s.Imported, s.Year, s.Officer, s.Reviewer, accounts,
            currency, month, months.ToArray(), partial, missing, summary, hits.Length,
            export ? hits : hits.Skip(q.Offset).Take(PageSize).ToArray());
    }
}
