using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    private readonly record struct AdditionalLines(decimal OtherTax, decimal Withheld, decimal OriginalWithheld);

    // ReadDraft reconciles the workpaper at cent precision. Rebuild each line of
    // the printed copy from its displayed inputs before settling the return.
    private static AdditionalLines AdditionalForms(WageEvidence evidence, List<Sheet> sheets,
        Dictionary<string, Dictionary<string, decimal>> forms, bool joint, int income, int deduction,
        decimal earnings, decimal se)
    {
        Sheet? Find(string kind) => sheets.SingleOrDefault(s => s.Kind == kind);
        var medicare = Find("8959");
        var investment = Find("8960");
        var schedule = Find("S2");
        decimal threshold = joint ? Limits.SeJointThreshold : Limits.SeThreshold;
        if (medicare == null && (evidence.Wages + earnings > threshold ||
            evidence.Jobs.Any(job => job[0] > Limits.SeThreshold)) || investment == null && income > threshold)
            throw Invalid();

        decimal payroll = 0, withheld = 0, niit = 0;
        if (medicare != null)
        {
            var m = MapFederal2025(medicare);
            if (m.Values.Count != 24 || m.Get("2") != 0 || m.Get("3") != 0 || m.Get("14") != 0 ||
                m.Get("23") != 0 || m.Get("1") > 99999999 || m.Get("19") > m.Get("1") ||
                m.Get("8") != earnings || m.Get("5") != threshold) throw Invalid();
            decimal wages = Round(m.Get("1"), 0), tax = Round(m.Get("19"), 0);
            decimal excess = Math.Max(0, wages - threshold), remaining = Math.Max(0, threshold - wages);
            decimal taxable = Math.Max(0, earnings - remaining);
            decimal wageTax = Round(excess * Limits.SeAdditional, 0);
            decimal selfTax = Round(taxable * Limits.SeAdditional, 0);
            decimal regular = Round(wages * Limits.SeRegularWithholding, 0);
            withheld = Math.Max(0, tax - regular);
            payroll = wageTax + selfTax;
            var lines = forms["8959"] = new()
            {
                ["1"] = wages, ["4"] = wages, ["5"] = threshold, ["6"] = excess, ["7"] = wageTax,
                ["18"] = payroll, ["19"] = tax, ["20"] = wages, ["21"] = regular, ["22"] = withheld, ["24"] = withheld
            };
            if (earnings > 0)
            {
                lines["8"] = earnings;
                lines["9"] = threshold;
                lines["10"] = wages;
                lines["11"] = remaining;
                lines["12"] = taxable;
                lines["13"] = selfTax;
            }
        }
        if (investment != null)
        {
            // Only passive rent, passive K-1 shares, bank interest and the
            // reviewed exclusion of all qualifying nonpassive shares.
            decimal excluded = forms.TryGetValue("E", out var activity)
                ? activity.GetValueOrDefault("29ak") - activity.GetValueOrDefault("29bi") : 0;
            decimal localTaxes = deduction > (joint ? Limits.JointStandard : Limits.SingleStandard)
                ? forms["A"]["5e"] : 0;
            if (investment.Values.Count != 22 || investment.Get("4b") != -excluded ||
                investment.Get("9b") > localTaxes || investment.Get("9b") != Round(investment.Get("9b"), 0) ||
                new[] { "2","3","5d","6","7","9a","9c","10" }.Any(k => investment.Get(k) != 0))
                throw Invalid();
            if (income > threshold)
            {
                var lines = forms["8960"] = new(investment.Values);
                niit = lines["17"] = Round(lines["16"] * Limits.SeInvestmentRate, 0);
            }
        }
        if (schedule == null)
        {
            if (se != 0 || medicare != null || investment != null) throw Invalid();
            return default;
        }
        if (se == 0 && medicare == null && investment == null) throw Invalid();
        decimal rawPayroll = (medicare?.Get("12") ?? 0) + (medicare?.Get("18") ?? 0);
        decimal rawInvestment = investment?.Get("17") ?? 0;
        Exact(schedule, new() { ["4"] = se, ["11"] = rawPayroll, ["12"] = rawInvestment,
            ["21"] = se + rawPayroll + rawInvestment });
        decimal other = se + payroll + niit;
        if (other > 0)
        {
            var lines = forms["S2"] = new() { ["21"] = other };
            if (se > 0) lines["4"] = se;
            if (payroll > 0) lines["11"] = payroll;
            if (niit > 0) lines["12"] = niit;
        }
        return new(other, withheld, medicare?.Get("24") ?? 0);
    }
}
