namespace CSweet.Contracts.Core;

public sealed record ProviderPeriod(string Provider, int Year, int Month, Guid Revision);
public sealed record ProviderMovement(string Key, string Kind, DateOnly Date, decimal Amount, string Hint);
public sealed record ProviderReport(string Provider, bool Live, int Year, int Month, ProviderMovement[] Rows, int Excluded);
public sealed record ProviderMatchRequest(ProviderPeriod Period, Guid RequestId, ProviderMovement Movement, Guid Journal);
public sealed record ProviderMatch(Guid Id, string Provider, ProviderMovement Movement, Guid Journal);

public static class ProviderReconciliation
{
    // Provider reconciliation is independent of the link between a bill and its journal.
    // Both may describe the same transaction, but two provider movements cannot consume it.
    public static IEnumerable<PostedPayment> BankEntries(BookData book)
    {
        var used = book.ProviderMatches.Select(m => m.Journal).ToHashSet();
        var postings = book.Postings.ToDictionary(p => p.Reference);
        var cash = book.Accounts.Where(a => a.Cash).Select(a => a.Name).ToHashSet();
        foreach (var j in BookAnalysis.Active(book))
        {
            if (used.Contains(j.Id) || j.References is not [var reference] ||
                !postings.TryGetValue(reference, out var p) || p.Date != j.Date ||
                !cash.Contains(p.CashAccount) || j.Lines.Any(l => cash.Contains(l.Account) && l.Account != p.CashAccount) ||
                j.Lines.Where(l => l.Account == p.CashAccount).Sum(l => l.Debit - l.Credit) != p.Amount)
                continue;
            var offsets = j.Lines.Where(l => l.Account != p.CashAccount).Select(l => l.Account).Distinct();
            yield return new(j.Id, p.Date, p.CashAccount, string.Join(", ", offsets), p.Description, p.Amount, null);
        }
    }

    public static bool Matches(ProviderMovement row, PostedPayment payment) =>
        row.Amount == payment.Amount && Math.Abs(row.Date.DayNumber - payment.Date.DayNumber) <= 7;
}
