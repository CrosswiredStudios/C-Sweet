namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // Validate the books against the original K-1 lines independently of the
    // preparer. Do not turn a member debt change into a cash movement on M-2.
    private static void ReconcileBooks(string[] books, string[] closing, int count, decimal[][] terms,
        PartnerStatement[] statements, Dictionary<string, Dictionary<string, decimal>> forms)
    {
        if (books.Length == 0 && closing.Length == 0)
        {
            // Older replies with unresolved distributions must be reviewed again.
            if (terms.Any(t => t[3] > t[4] || t[5] > t[6] || t[7] > t[8]) ||
                forms.Any(f => f.Key.StartsWith("K1-", StringComparison.Ordinal) && f.Value.GetValueOrDefault("L5") != 0))
                throw Invalid();
            return;
        }
        // Qualified property held at year end conflicts with cash as the only asset.
        if (statements.Any(s => s.Ubia != 0)) throw Invalid();
        if (books.Length != 1 || terms.Length != count || closing.Length != count ||
            books[0].Split(':').Select((value, index) =>
                index == 2 ? SignedWhole(value) : Whole(value)).ToArray() is not
                [var open, var end, var income, var shortOpen, var shortEnd, var longOpen, var longEnd]) throw Invalid();

        var federal = forms["1065"];
        var state = forms["CA568"];
        decimal services = federal["10"];
        if (income != federal["23"] || income != federal["K1"] ||
            terms.Sum(t => t[7]) != shortOpen + longOpen ||
            terms.Sum(t => t[8]) != shortEnd + longEnd) throw Invalid();

        decimal opening = 0, contributions = 0, withdrawals = 0, ending = 0, deemed = 0, active = 0, passive = 0;
        foreach (var (i, row) in closing.Index())
        {
            var member = forms[$"K1-{i+1:00}"];
            var california = forms[$"CAK1-{i+1:00}"];
            var t = terms[i];
            if (row.Split(':') is not ["a" or "f" or "none", var actual, var debt, "active" or "passive"] parts ||
                t[3] + t[4] + t[5] + t[6] != 0 || member["L1"] < 0 || member["L6"] < 0)
                throw Invalid();
            decimal cash = Whole(actual), reduction = Whole(debt);
            if (cash != member["L5"] || (cash == 0) != (parts[0] == "none") ||
                reduction != Math.Max(0, t[7] - t[8])) throw Invalid();
            opening += member["L1"];
            contributions += member["L2"];
            withdrawals += cash;
            ending += member["L6"];
            deemed += reduction;
            if (parts[0] == "a" && member["4c"] > 0) throw Invalid();
            if (parts[3] == "active") active += member["1"] + member["4c"];
            else passive += member["1"] + member["4c"];

            // Store only the amounts. The offline guide maps these constrained
            // codes to the first and second available box 19 rows.
            if (cash > 0) member[parts[0] == "a" ? "19A" : "19F"] = cash;
            if (reduction > 0) member["19D"] = reduction;
            if (cash + reduction > 0)
                california["19bFed"] = california["19dCA"] = cash + reduction;
        }
        if (active + passive != income + services || opening + shortOpen + longOpen != open ||
            ending + shortEnd + longEnd != end || opening + contributions + income - withdrawals != ending)
            throw Invalid();

        federal["analysisActive"] = state["K21active"] = active;
        federal["analysisPassive"] = state["K21passive"] = passive;
        state["K21aFed"] = state["K21aCA"] = income + services;
        if (withdrawals + deemed > 0)
            federal["K19a"] = state["K19aFed"] = state["K19aCA"] = withdrawals + deemed;

        foreach (var form in new[] { federal, state })
        {
            form["assets"] = end;
            form["L1b"] = form["L14b"] = form["L22b"] = open;
            form["L1d"] = form["L14d"] = form["L22d"] = end;
            form["L16b"] = shortOpen;
            form["L16d"] = shortEnd;
            form["L19bb"] = longOpen;
            form["L19bd"] = longEnd;
            form["L21b"] = form["M2_1"] = opening;
            form["L21d"] = form["M2_9"] = ending;
            form["M1_1"] = form["M2_3"] = income;
            if (services > 0) form["M1_3"] = services;
            form["M1_5"] = form["M1_9"] = income + services;
            form["M1_8"] = 0;
            form["M2_2a"] = contributions;
            form["M2_5"] = opening + contributions + income;
            form["M2_6a"] = form["M2_8"] = withdrawals;
        }
        // Federal M-2 starts at the analysis total. California M-2 uses
        // net income per books. Neither adds service pay to tax capital.
        if (services > 0)
        {
            federal["M2_3"] = federal["analysis1"];
            federal["M2_5"] += services;
            federal["M2_7"] = services;
            federal["M2_8"] += services;
        }
    }
}
