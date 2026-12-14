// Canonical source in CSweet.TaxEngine. See scripts/sync-calculations.py.
namespace CSweet.TaxEngine.Calculations;

public sealed record InterestRules(int ScheduleBThreshold, int PayerRows, int EicInvestmentLimit, int MinimumWages)
{
    public bool Valid => ScheduleBThreshold is > 0 and <= 99999999 && PayerRows is >= 1 and <= 14 &&
        EicInvestmentLimit is > 0 and <= 99999999 && MinimumWages is > 0 and < 100000;
}

// Reviewed domestic taxable bank interest only. Payer names and account numbers
// never enter the calculation. The caller keeps the original payer order.
public sealed record InterestPayer(decimal Taxable, decimal Withheld);
public sealed record InterestResult(decimal Taxable, decimal Withheld, int Line2b, int Line25b, bool NeedsScheduleB);

public static class BankInterest
{
    public static InterestResult Calculate(InterestRules rules, IReadOnlyList<InterestPayer> payers)
    {
        static bool Amount(decimal n) => n is >= 0 and <= 99999999.99m && n == decimal.Truncate(n * 100) / 100;
        static int Dollars(decimal n) => (int)decimal.Round(n, 0, MidpointRounding.AwayFromZero);
        if (!rules.Valid || payers == null || payers.Count < 1 || payers.Count > rules.PayerRows ||
            payers.Any(x => x == null || !Amount(x.Taxable) || x.Taxable == 0 ||
                !Amount(x.Withheld) || x.Withheld > x.Taxable))
            throw new InvalidDataException("Check the number of payers and each interest and withholding amount.");
        var total = payers.Sum(p => p.Taxable);
        var withheld = payers.Sum(p => p.Withheld);
        if (total > 99999999m || Dollars(total) == 0)
            throw new InvalidDataException("Check the combined interest amount before preparing forms.");
        // Sum original cents before rounding each return line, including backup withholding.
        return new(total, withheld, Dollars(total), Dollars(withheld), total > rules.ScheduleBThreshold);
    }

    // For the supported wage range, check both the earned-income and AGI table
    // lookups on Worksheet A. This path excludes self-employment and other investments.
    public static int Credit(InterestRules rules, int earned, InterestResult interest, Func<int, int> table)
    {
        if (!rules.Valid || earned < rules.MinimumWages)
            throw new InvalidDataException("Review the earned income credit worksheet separately.");
        return interest.Taxable > rules.EicInvestmentLimit ? 0 :
            Math.Min(table(earned), table(checked(earned + interest.Line2b)));
    }
}
