using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    private static int[] AnnualMemberShares(string[] amounts, string[] owners)
    {
        if (amounts.Length == 0) return [];
        if (amounts.Length != owners.Length) throw Invalid();
        var shares = amounts.Select(Whole).ToArray();
        if (shares.Any(v => v > Limits.AnnualTax) ||
            owners.Index().GroupBy(p => p.Item.Split(':')[0]).Any(group => group.Sum(p => shares[p.Index]) > Limits.AnnualTax))
            throw Invalid();
        return shares;
    }

    private static int ScheduleCaAdjustment(ActivityOrder? order, int wages, int interest, int schedule, int half,
        Dictionary<string, Dictionary<string, decimal>> forms)
    {
        if (order == null || order.Annual.Length == 0 && order.StateAllocation.Length == 0) return 0;
        var e = forms["E"];
        foreach (var (i, amount) in order.Annual.Index())
        {
            if (amount == 0) continue;
            var key = "P" + "ABCD"[i];
            if (order.Basis[i] != null) continue; // Reconciled by ReadBasis.
            if (e[key+"i"] != 0 || e[key+"k"] + e[key+"h"] <= 0) throw Invalid();
        }
        int addition = order.AnnualIncomeChange;
        if (order.WithLosses)
        {
            if (!forms.TryGetValue("CA3801", out var pal) || pal["afterTd"] != schedule ||
                Math.Abs(pal["afterTe"]) > 99999999) throw Invalid();
            addition = (int)pal["afterTe"];
        }
        if (addition == 0) return 0;

        if (!forms.TryGetValue("CAAdj", out var ca))
        {
            ca = forms["CAAdj"] = new()
            {
                ["I1a"] = wages, ["I1z"] = wages, ["I5"] = schedule,
                ["I10"] = wages + interest + schedule, ["I26"] = half,
                ["I27"] = wages + interest + schedule - half
            };
            if (interest > 0) ca["I2b"] = interest;
            if (half > 0) ca["I15"] = half;
        }
        var column = addition > 0 ? "C" : "B";
        ca["I5" + column] = ca["I10" + column] = ca["I27" + column] = Math.Abs(addition);
        return addition;
    }

    // California RTC 17220(d). A tax payment by itself proves neither a
    // federal deduction nor its year. Rebuild the allocation from fixed terms.
    private static void ApplyAnnualTax(string[] rows, decimal[][] terms, string[] closing,
        Dictionary<string, Dictionary<string, decimal>> forms)
    {
        var federal = forms["1065"];
        decimal taxes = federal.GetValueOrDefault("14");
        if (rows.Length == 0)
        {
            if (taxes > 0) throw Invalid();
            return;
        }
        if (rows is ["0"]) return;
        var ca = forms["CA568"];
        decimal amount = Limits.AnnualTax;
        if (taxes < amount || federal["23"] == 0 || terms.Length != rows.Length || closing.Length != rows.Length ||
            !ca.ContainsKey("M1_9") || ca["B21"] < amount) throw Invalid();

        bool loss = federal["23"] < 0;
        if (loss && federal["23"] + amount > 0 && terms.Any(t => t[0] != t[1])) throw Invalid();
        var exact = terms.Select(t => t[loss ? 1 : 0] * amount / 100m).ToArray();
        var shares = exact.Select(decimal.Floor).ToArray();
        var remainder = (int)(amount - shares.Sum());
        foreach (int i in Enumerable.Range(0, shares.Length).OrderByDescending(i => exact[i] - shares[i])
            .ThenBy(i => i).Take(remainder)) shares[i]++;
        if (shares.Sum() != amount) throw Invalid();
        foreach (var (i, share) in shares.Index())
        {
            if (Whole(rows[i]) != share) throw Invalid();
            var member = forms[$"CAK1-{i+1:00}"];
            member["1c"] = member["18cc"] = member["18cd"] = share;
            member["1d"] += share;
            ca[closing[i].EndsWith(":active", StringComparison.Ordinal) ? "K21active" : "K21passive"] += share;
        }
        ca["B21"] -= amount;
        ca["B22"] -= amount;
        ca["B23"] += amount;
        ca["K1c"] = ca["K18cc"] = ca["K18cd"] = ca["K21aDiff"] = amount;
        ca["K1d"] += amount;
        ca["K21aCA"] += amount;
        ca["M1_4c"] = ca["M1_4e"] = amount;
        ca["M1_5"] += amount;
        ca["M1_9"] += amount;
        // Income plus the matching nondeductible expense leaves net book
        // income, Schedule M-2 and the sum of member tax capital unchanged.
    }
}
