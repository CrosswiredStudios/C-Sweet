// Canonical source in CSweet.TaxEngine. See scripts/sync-calculations.py.
namespace CSweet.TaxEngine.Calculations;

public sealed record RentalAllowance(decimal Ceiling, decimal Maximum, decimal Rate);

/// <summary>One continuing passive activity, after basis and at-risk limits. Prior is a positive magnitude.</summary>
public sealed record PassiveAmount(bool ActiveRental, decimal Current, decimal Prior)
{
    public decimal Income => Math.Max(0, Current);
    public decimal GrossLoss => Math.Max(0, -Current) + Prior;
    public decimal OverallLoss => Math.Max(0, Prior - Current);
}

public sealed record PassiveAllocation(decimal Special, decimal Suspended, decimal Allowed);

public sealed record PassiveResult(decimal Gains, decimal Limit, decimal Special,
    IReadOnlyList<PassiveAllocation> Allocations)
{
    public decimal Allowed => Allocations.Sum(a => a.Allowed);
    public decimal Suspended => Allocations.Sum(a => a.Suspended);
}

/// <summary>
/// Form 8582 Parts I–VIII for whole-dollar Schedule E activities with one loss type per activity.
/// Supply each jurisdiction's amounts in stable property and member order. California Form 3801
/// uses federal modified income for the supported resident cases.
/// </summary>
public static class PassiveLoss
{
    public static PassiveResult Calculate(RentalAllowance rules, decimal modifiedIncome, IReadOnlyList<PassiveAmount> rows)
    {
        static bool Whole(decimal amount) => amount >= 0 && amount == decimal.Truncate(amount);
        if (!Whole(modifiedIncome) || !Whole(rules.Ceiling) || !Whole(rules.Maximum) ||
            rules.Rate is <= 0 or > 1 || rows.Any(r => !Whole(r.Prior) || r.Current != decimal.Truncate(r.Current)))
            throw new ArgumentException("Check passive amounts and annual allowance parameters.");

        var gains = rows.Sum(r => r.Income);
        var excess = Math.Max(0, rows.Sum(r => r.GrossLoss) - gains);
        var rentalNet = rows.Where(r => r.ActiveRental).Sum(r => r.Current - r.Prior);
        var limit = Math.Min(rules.Maximum, decimal.Round(Math.Max(0, rules.Ceiling - modifiedIncome) *
            rules.Rate, 0, MidpointRounding.AwayFromZero));
        var special = Math.Min(limit, Math.Min(excess, Math.Max(0, -rentalNet)));
        var allowances = Split(special, rows.Select(r => r.ActiveRental ? r.OverallLoss : 0).ToArray());
        var suspended = Split(excess - special, rows.Select((r, i) => r.OverallLoss - allowances[i]).ToArray());
        var amounts = rows.Select((r, i) => new PassiveAllocation(allowances[i], suspended[i],
            r.GrossLoss - suspended[i])).ToArray();
        return new(gains, limit, special, Array.AsReadOnly(amounts));
    }

    // Divide whole dollars before rendering any rounded form ratios. Ties keep input order.
    private static decimal[] Split(decimal total, decimal[] weights)
    {
        if (total == 0) return new decimal[weights.Length];
        var sum = weights.Sum();
        if (total < 0 || total > sum) throw new InvalidDataException("Passive losses do not reconcile.");
        var parts = weights.Select(w => decimal.Floor(w * total / sum)).ToArray();
        foreach (int i in Enumerable.Range(0, weights.Length).OrderByDescending(i => weights[i] * total % sum)
                     .Take((int)(total - parts.Sum())))
            parts[i]++;
        return parts;
    }
}
