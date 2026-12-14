using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    private sealed record RentalAsset(string Property, string Asset, int Year, int Month, int Basis,
        string Method, int Prior, decimal Current)
    {
        public decimal Accumulated => Prior + Current;
        public decimal Remaining => Basis - Accumulated;
    }

    // The transfer supplies dates, bases, method and checked prior balances.
    // Independently reconstruct every annual deduction from the pinned edition.
    private static decimal CheckResidentialHistory(ActivityOrder order, int index, string history,
        PublishedTables tables)
    {
        string[] assets = history[1..].Split('~');
        if (assets.Length > 8) throw Invalid();
        int first = 0;
        decimal total = 0;
        foreach (var (i, item) in assets.Index())
        {
            if (item.Split(':') is not [var y, var m, var b, var method, var prior] ||
                method is not ("sl" or "table")) throw Invalid();
            int year = Whole(y), month = Whole(m), basis = Whole(b), opening = Whole(prior);
            if (year is < 1987 or >= 2025 || month is < 1 or > 12 || basis == 0) throw Invalid();
            int date = year * 12 + month;
            if (i == 0) first = date;
            if (date < first) throw Invalid();

            decimal balance = basis;
            for (int calendar = year; calendar <= 2025; calendar++)
            {
                int age = calendar - year;
                decimal months = Limits.ResidentialRecoveryMonths - Math.Max(0, age * 12 - month + .5m);
                decimal expense = 0;
                if (months > 0)
                {
                    decimal span = age == 0 ? 12.5m - month : Math.Min(12, months);
                    expense = method == "table" ?
                        Math.Min(balance, Round(basis * tables.Residential(age + 1, month), 0)) :
                        Round(balance * span / months, 0);
                }
                if (calendar == 2025)
                {
                    if (basis - balance != opening || months <= 12 && expense != balance) throw Invalid();
                    total += expense;
                    order.Assets.Add(new(order.Properties[index], i == 0 ? "Building" : $"Improvement {i}",
                        year, month, basis, method, opening, expense));
                }
                balance -= expense;
            }
        }
        return total;
    }
}
