namespace CSweet.TaxEngine.Calculations;

/// <summary>Distribute one filer's whole-dollar deductible tax over that filer's
/// participating businesses in stable return order. The caller verifies that
/// the gross amounts belong to this deduction under 26 CFR 1.199A-3(b)(1)(vi).</summary>
public static class MemberDeduction
{
    public static int[]? Allocate(int deduction, IReadOnlyList<int> gross)
    {
        if (deduction < 0 || gross.Count == 0 || gross.Any(n => n < 0)) return null;
        long total = gross.Sum(n => (long)n);
        if (total == 0) return null;

        var amounts = new int[gross.Count];
        var remainders = new long[gross.Count];
        for (int i = 0; i < amounts.Length; i++)
        {
            long numerator = (long)gross[i] * deduction;
            amounts[i] = (int)(numerator / total);
            remainders[i] = numerator % total;
        }
        // Keep the deduction exact on the whole-dollar return. Resolve tied
        // remainders by input order, independent of dictionary enumeration.
        foreach (var i in Enumerable.Range(0, amounts.Length)
            .OrderByDescending(i => remainders[i]).ThenBy(i => i).Take(deduction - amounts.Sum()))
            amounts[i]++;
        return amounts;
    }
}
