using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    // Independently derive the loss schedules from the verified E rows, never from chat prose.
    // This path has no carry-ins, state differences or other MAGI adjustments.
    private static void PassiveForms(int wages, ActivityOrder order, Dictionary<string, decimal> e,
        Dictionary<string, Dictionary<string, decimal>> result)
    {
        decimal[] rents = "ABC".Take(order.Properties.Length).Select(c => e[c + "21"]).ToArray();
        int[] losses = Enumerable.Range(0, rents.Length).Where(i => rents[i] < 0).ToArray();
        if (order.WithLosses != (losses.Length != 0)) throw Invalid();
        if (!order.WithLosses) return;

        decimal[] shares = "ABCD".Take(order.Owners.Length).Select(c => e["P" + c + "h"]).ToArray();
        decimal profit = rents.Sum(x => Math.Max(0, x)), passive = shares.Sum();
        var gross = losses.Select(i => -rents[i]).ToArray();
        decimal total = gross.Sum(), net = profit + passive - total;
        decimal modified = wages + e.GetValueOrDefault("29ak");
        decimal room = Math.Max(0, Limits.PassiveCeiling - modified);
        decimal cap = Math.Min(Limits.PassiveMaximum, Round(room * Limits.PassiveRate, 0));
        decimal special = Math.Min(Math.Max(0, -net), cap);
        decimal held = Math.Max(0, -net - special);
        var f = new Dictionary<string, decimal>
        {
            ["1a"] = profit, ["1b"] = total, ["1c"] = 0, ["1d"] = profit - total,
            ["2a"] = passive, ["2b"] = 0, ["2c"] = 0, ["2d"] = passive, ["3"] = net,
            ["IVTa"] = profit, ["IVTb"] = total, ["IVTc"] = 0
        };
        if (net < 0)
        {
            f["4"] = -net;
            f["5"] = Limits.PassiveCeiling;
            f["6"] = modified;
            if (room > 0)
            {
                f["7"] = room;
                f["8"] = cap;
            }
            f["9"] = special;
            f["10"] = profit + passive;
            f["11"] = f["10"] + special;
        }
        for (int i = 0; i < rents.Length; i++)
        {
            string row = "IV" + i;
            if (rents[i] < 0) f[row + "b"] = f[row + "e"] = -rents[i];
            else f[row + "a"] = f[row + "d"] = rents[i];
        }
        int other = 0;
        foreach (decimal amount in shares.Where(x => x > 0))
        {
            string row = "V" + other++;
            f[row + "a"] = f[row + "d"] = amount;
        }
        if (other > 0) f["VTa"] = passive;

        var allocated = Apportion(gross, special);
        var residual = gross.Select((x, i) => x - allocated[i]).ToArray();
        var suspended = Apportion(residual, held);
        var ratios = Apportion(gross, 1000000);
        var residualRatios = Apportion(residual, residual.Sum() > 0 ? 1000000 : 0);
        for (int i = 0; i < losses.Length; i++)
        {
            if (gross[i] - suspended[i] != e["ABC"[losses[i]] + "22"]) throw Invalid();
            if (special > 0)
            {
                string row = "VI" + i;
                f[row + "a"] = gross[i];
                f[row + "b"] = ratios[i] / 1000000;
                f[row + "c"] = allocated[i];
                if (special < total) f[row + "d"] = residual[i];
            }
            if (net < 0 && special < total)
            {
                string row = "VII" + i;
                f[row + "a"] = residual[i];
                f[row + "b"] = residualRatios[i] / 1000000;
                f[row + "c"] = suspended[i];
                row = "VIII" + i;
                f[row + "a"] = gross[i];
                f[row + "b"] = suspended[i];
                f[row + "c"] = gross[i] - suspended[i];
            }
        }
        if (special > 0)
        {
            f["VITa"] = total;
            f["VITc"] = special;
            if (special < total) f["VITd"] = total - special;
        }
        if (net < 0 && special < total)
        {
            f["VIITa"] = total - special;
            f["VIITc"] = f["VIIITb"] = held;
            f["VIIITa"] = total;
            f["VIIITc"] = total - held;
        }
        result["8582"] = f;

        // California side 2 uses only the rentals before limits, then all Schedule E
        // rows (even nonpassive shares) after limits. Passive K-1s go straight to Part V.
        var state = new Dictionary<string, decimal>(f);
        for (int i = 0; i < rents.Length; i++)
        {
            state[$"before{i}d"] = state[$"before{i}f"] = rents[i];
            state[$"before{i}e"] = 0;
            state[$"after{i}c"] = state[$"after{i}d"] =
                rents[i] < 0 ? -e["ABC"[i] + "22"] : rents[i];
        }
        for (int i = 0; i < shares.Length; i++)
        {
            int row = rents.Length + i;
            state[$"after{row}c"] = state[$"after{row}d"] = shares[i] + e["P" + "ABCD"[i] + "k"];
        }
        state["afterTc"] = state["afterTd"] = e["26"] + e.GetValueOrDefault("32");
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
