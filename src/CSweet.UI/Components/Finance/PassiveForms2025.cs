using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    // Part IV and V keep current income, current loss and prior loss separate.
    // Parts VI and VII use overall losses. Part VIII goes back to gross losses.
    private sealed record PassiveActivity(string Row, decimal Current, decimal Prior, decimal Claimed)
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
            if (order.Prior[i] > 0 && order.Buildings.Length > 0 && order.Buildings[i] != "0" && !order.Buildings[i].StartsWith('h') &&
                order.Buildings[i].Split(':').Length is 2 or 4) throw Invalid();
            rows.Add(new("IV" + i, e[col + "21"], order.Prior[i], e.GetValueOrDefault(col + "22")));
        }
        for (int i = 0; i < order.Owners.Length; i++)
        {
            string prefix = "P" + "ABCD"[i];
            if (e[prefix + "k"] == 0)
            {
                decimal current = e[prefix + "h"] - (order.Basis[i]?.Admitted ?? 0);
                rows.Add(new("V" + (rows.Count - count), current, order.Prior[count + i], e[prefix + "g"]));
            }
        }
        if (order.WithLosses != rows.Any(x => x.Gross > 0)) throw Invalid();
        if (!order.WithLosses) return;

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
                f["6"] = wagesAndInterest + e.GetValueOrDefault("29ak");
                if (f["5"] > f["6"])
                {
                    f["7"] = f["5"] - f["6"];
                    f["8"] = Math.Min(Limits.PassiveMaximum, Round(f["7"] * Limits.PassiveRate, 0));
                }
                special = f["9"] = Math.Min(f["4"], f.GetValueOrDefault("8"));
            }
            f["10"] = f["1a"] + f["2a"];
            f["11"] = f["10"] + special;
        }

        decimal held = Math.Max(0, -net - special);
        var losses = rows.Where(x => x.Overall > 0).ToArray();
        if (losses.Length > 3) throw Invalid();
        var rentals = losses.Where(x => x.Rental).Select(x => x.Overall).ToArray();
        var allocations = Apportion(rentals, special);
        var residual = losses.Select((x, i) => x.Overall - allocations.ElementAtOrDefault(i)).ToArray();
        var suspended = Apportion(residual, held);
        foreach (var row in rows)
        {
            int index = Array.IndexOf(losses, row);
            decimal disallowed = index < 0 ? 0 : suspended[index];
            if (row.Gross - disallowed != row.Claimed) throw Invalid();
        }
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
            for (int i = start; i < losses.Length; i++)
            {
                string row = "VII" + (i - start);
                f[row + "a"] = residual[i];
                f[row + "b"] = ratios[i] / 1000000;
                f[row + "c"] = suspended[i];
                row = "VIII" + (i - start);
                f[row + "a"] = losses[i].Gross;
                f[row + "b"] = suspended[i];
                f[row + "c"] = losses[i].Claimed;
            }
            f["VIITa"] = residual.Sum();
            f["VIITc"] = f["VIIITb"] = held;
            f["VIIITa"] = losses.Skip(start).Sum(x => x.Gross);
            f["VIIITc"] = f["VIIITa"] - held;
        }
        result["8582"] = f;

        var state = new Dictionary<string, decimal>(f);
        for (int i = 0; i < count; i++)
        {
            state[$"before{i}d"] = state[$"before{i}f"] = rows[i].Current;
            state[$"before{i}e"] = 0;
            state[$"after{i}c"] = state[$"after{i}d"] = rows[i].Profit - rows[i].Claimed;
        }
        for (int i = 0; i < order.Owners.Length; i++)
        {
            string col = "P" + "ABCD"[i];
            state[$"after{count+i}c"] = state[$"after{count+i}d"] = e[col+"h"] + e[col+"k"] - e[col+"g"];
        }
        state["afterTc"] = state["afterTd"] = e.GetValueOrDefault("26") + e.GetValueOrDefault("32");
        state["afterTe"] = 0;
        result["CA3801"] = state;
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
