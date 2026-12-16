using CSweet.TaxEngine.Calculations;
using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // Part IV and V keep current income, current loss and prior loss separate.
    // Parts VI and VII use overall losses. Part VIII goes back to gross losses.
    private sealed record PassiveActivity(string Row, decimal Current, decimal Prior, decimal Claimed, int ScheduleIndex, decimal Adjustment = 0)
    {
        internal bool Rental => Row.StartsWith("IV", StringComparison.Ordinal);
        internal decimal Profit => Math.Max(0, Current);
        internal decimal Expense => Math.Max(0, -Current);
        internal decimal Gross => Expense + Prior;
        internal decimal Overall => Math.Max(0, Prior - Current);
    }

    private static void PassiveForms(int wagesAndInterest, ActivityOrder order, Dictionary<string, decimal> e,
        Dictionary<string, Dictionary<string, decimal>> result)
    {
        var rows = new List<PassiveActivity>();
        int count = order.Properties.Length;
        for (int i = 0; i < count; i++)
        {
            char col = "ABC"[i];
            if ((order.Prior[i] > 0 || order.StatePrior[i] > 0) && order.Buildings.Length > 0 && order.Buildings[i] != "0" && !order.Buildings[i].StartsWith('h') &&
                order.Buildings[i].Split(':').Length is 2 or 4) throw Invalid();
            rows.Add(new("IV" + i, e[col + "21"], order.Prior[i], e.GetValueOrDefault(col + "22"), i));
        }
        for (int i = 0; i < order.Owners.Length; i++)
        {
            string prefix = "P" + "ABCD"[i];
            if (e[prefix + "k"] == 0 && e[prefix + "i"] == 0)
            {
                var basis = order.Basis[i];
                decimal current = e[prefix + "h"] - (basis?.Admitted ?? 0);
                decimal adjustment = basis == null ? order.Annual.ElementAtOrDefault(i)
                    : basis.Admitted + basis.Adjustment.Income - basis.California.Admitted;
                rows.Add(new("V" + (rows.Count - count), current, order.Prior[count + i], e[prefix + "g"], count + i, adjustment));
            }
        }
        bool federalLoss = rows.Any(x => x.Gross > 0);
        if (order.WithLosses != (federalLoss || order.StatePrior.Any(p => p > 0) || order.Basis.Any(b => b is { Nonpassive: false, California.Admitted: > 0 }))) throw Invalid();
        var adjusted = rows.Select(r => r with
        {
            Current = r.Current + r.Adjustment, Prior = order.StatePrior[r.ScheduleIndex]
        }).ToList();
        if (!order.WithLosses)
        {
            // The entire current loss can be suspended by basis in both
            // jurisdictions. Keep that record even without a passive worksheet.
            RecordLosses(order, rows, adjusted, null, null);
            return;
        }

        decimal modified = wagesAndInterest + e.GetValueOrDefault("29ak") - e.GetValueOrDefault("29bi");
        var rules = new RentalAllowance(Limits.PassiveCeiling, Limits.PassiveMaximum, Limits.PassiveRate);
        PassiveResult Calculate(List<PassiveActivity> activities) => PassiveLoss.Calculate(rules, modified,
            activities.Select(x => new PassiveAmount(x.Rental, x.Current, x.Prior)).ToArray());

        var us = Calculate(rows);
        if (rows.Where((r, i) => us.Allocations[i].Allowed != r.Claimed).Any()) throw Invalid();
        if (federalLoss) result["8582"] = LossSchedule(rows, count, modified, us);

        // FTB 3801 uses federal modified income. Step 1 excludes passive K-1s.
        // Apply each California basis limit to current losses before Part V.
        if (adjusted.Any(r => r.Gross > 99999999)) throw Invalid();
        var ca = Calculate(adjusted);
        if (order.StateAllocation.Length > 0)
        {
            var names = order.Properties.Concat(order.Owners).ToArray();
            var expected = rows.Index().Where(p => p.Item.Gross > 0 || adjusted[p.Index].Gross > 0)
                .Select(p => FormattableString.Invariant(
                    $"{names[p.Item.ScheduleIndex]}:{ca.Allocations[p.Index].Allowed:0}:{ca.Allocations[p.Index].Suspended:0}"));
            if (!expected.SequenceEqual(order.StateAllocation, StringComparer.Ordinal)) throw Invalid();
        }
        var state = result["CA3801"] = LossSchedule(adjusted, count, modified, ca);
        for (int i = 0; i < count; i++)
        {
            state[$"before{i}d"] = state[$"before{i}f"] = rows[i].Current;
            state[$"before{i}e"] = 0;
        }
        foreach (var (i, row) in rows.Index())
        {
            state[$"after{row.ScheduleIndex}d"] = row.Profit - row.Claimed;
            state[$"after{row.ScheduleIndex}c"] = adjusted[i].Profit - ca.Allocations[i].Allowed;
        }
        // Step 4 also includes nonpassive activities reported on Schedule E.
        for (int i = 0; i < order.Owners.Length; i++)
        {
            string column = "P" + "ABCD"[i];
            decimal active = e[column + "k"] - e[column + "i"];
            if (active == 0) continue;
            state[$"after{count+i}d"] = active;
            state[$"after{count+i}c"] = active + order.Annual.ElementAtOrDefault(i);
        }
        var indices = Enumerable.Range(0, count + order.Owners.Length);
        state["afterTc"] = indices.Sum(i => state[$"after{i}c"]);
        state["afterTd"] = indices.Sum(i => state[$"after{i}d"]);
        state["afterTe"] = state["afterTc"] - state["afterTd"];
        if (state["afterTd"] != e.GetValueOrDefault("26") + e.GetValueOrDefault("32") ||
            state["afterTe"] != order.AnnualIncomeChange - (ca.Allowed - us.Allowed)) throw Invalid();
        RecordLosses(order, rows, adjusted, us, ca);
    }

    private static Dictionary<string, decimal> LossSchedule(List<PassiveActivity> rows, int count, decimal modified,
        PassiveResult calculation)
    {
        var f = new Dictionary<string, decimal>();
        foreach (var row in rows)
        {
            if (row.Current < 0) f[row.Row + "b"] = row.Expense;
            else f[row.Row + "a"] = row.Profit;
            if (row.Prior > 0) f[row.Row + "c"] = row.Prior;
            if (row.Overall > 0) f[row.Row + "e"] = row.Overall;
            else f[row.Row + "d"] = row.Current - row.Prior;
        }
        void Totals(string line, string part, PassiveActivity[] activities)
        {
            f[line + "a"] = activities.Sum(x => x.Profit);
            f[line + "b"] = activities.Sum(x => x.Expense);
            f[line + "c"] = activities.Sum(x => x.Prior);
            f[line + "d"] = f[line + "a"] - f[line + "b"] - f[line + "c"];
            if (activities.Length > 0)
                foreach (var col in "abc") f[part + "T" + col] = f[line + col];
        }
        Totals("1", "IV", rows.Take(count).ToArray());
        Totals("2", "V", rows.Skip(count).ToArray());
        decimal net = f["3"] = f["1d"] + f["2d"];
        decimal special = 0;
        if (net < 0)
        {
            if (f["1d"] < 0)
            {
                f["4"] = Math.Min(-net, -f["1d"]);
                f["5"] = Limits.PassiveCeiling;
                f["6"] = modified;
                if (f["5"] > f["6"])
                {
                    f["7"] = f["5"] - f["6"];
                    f["8"] = calculation.Limit;
                }
                special = f["9"] = Math.Min(f["4"], f.GetValueOrDefault("8"));
            }
            f["10"] = f["1a"] + f["2a"];
            f["11"] = f["10"] + special;
        }

        decimal held = calculation.Suspended;
        if (special != calculation.Special || held != Math.Max(0, -net - special)) throw Invalid();
        var entries = rows.Select((row, i) => (row, allocation: calculation.Allocations[i]))
            .Where(x => x.row.Overall > 0).ToArray();
        var losses = entries.Select(x => x.row).ToArray();
        var rentals = losses.Where(x => x.Rental).Select(x => x.Overall).ToArray();
        var allocations = entries.Where(x => x.row.Rental).Select(x => x.allocation.Special).ToArray();
        var residual = entries.Select(x => x.row.Overall - x.allocation.Special).ToArray();
        var suspended = entries.Select(x => x.allocation.Suspended).ToArray();
        if (special > 0)
        {
            var ratios = Apportion(rentals, 1000000);
            f["VITa"] = rentals.Sum();
            f["VITc"] = special;
            if (special < f["VITa"]) f["VITd"] = f["VITa"] - special;
            for (int i = 0; i < rentals.Length; i++)
            {
                string row = "VI" + i;
                f[row + "a"] = rentals[i];
                f[row + "b"] = ratios[i] / 1000000;
                f[row + "c"] = allocations[i];
                if (special < f["VITa"]) f[row + "d"] = residual[i];
            }
        }
        if (held > 0)
        {
            var ratios = Apportion(residual, 1000000);
            // Omit Part IV activities when Part VI fully absorbed those losses.
            int start = special == rentals.Sum() ? rentals.Length : 0;
            if (losses.Length - start > Limits.PassiveAllocationRows) throw Invalid();
            for (int i = start; i < losses.Length; i++)
            {
                string row = "VII" + (i - start);
                f[row + "a"] = residual[i];
                f[row + "b"] = ratios[i] / 1000000;
                f[row + "c"] = suspended[i];
                row = "VIII" + (i - start);
                f[row + "a"] = losses[i].Gross;
                f[row + "b"] = suspended[i];
                f[row + "c"] = entries[i].allocation.Allowed;
            }
            f["VIITa"] = residual.Sum();
            f["VIITc"] = f["VIIITb"] = held;
            f["VIIITa"] = losses.Skip(start).Sum(x => x.Gross);
            f["VIIITc"] = f["VIIITa"] - held;
        }
        return f;
    }

    private static decimal[] Apportion(decimal[] weights, decimal amount)
    {
        var result = new decimal[weights.Length];
        if (amount == 0) return result;
        decimal sum = weights.Sum();
        if (sum <= 0) throw Invalid();
        var fractions = weights.Select(w => amount * w / sum).ToArray();
        for (var i = 0; i < weights.Length; i++) result[i] = decimal.Floor(fractions[i]);
        int extra = (int)(amount - result.Sum());
        foreach (int i in Enumerable.Range(0, weights.Length).OrderByDescending(i => fractions[i] - result[i]).Take(extra))
            result[i]++;
        return result;
    }
}
