using CSweet.TaxEngine.Calculations;
using System.Text.RegularExpressions;
using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    private static string[] Aliases(string value, int maximum, bool recipient = false)
    {
        if (value == "") return [];
        var rows = value.Split(',');
        string pattern = recipient ? @"\A[a-z][a-z-]{0,19}:(primary|spouse)\z" : @"\A[a-z][a-z-]{0,19}\z";
        if (rows.Length > maximum || rows.Any(x => !Regex.IsMatch(x, pattern)) ||
            rows.Distinct().Count() != rows.Length || !rows.SequenceEqual(rows.Order(StringComparer.Ordinal)))
            throw Invalid();
        return rows;
    }

    private sealed record ActivityOrder(string[] Properties, string[] Owners, int Qualified, bool WithLosses,
        string[] Buildings, string[] Earnings, ServiceShare?[] Services, int[] Annual, int[] Prior, int[] StatePrior, string[] StateAllocation, PartnerBasis?[] Basis, string[] QbiGross, bool[] RentalQbi, bool LinkedQbi)
    {
        internal List<RentalAsset> Assets { get; } = [];
        internal List<LossRecord> LossRecords { get; } = [];
        internal int AnnualIncomeChange => Annual.Index().Sum(p => Basis[p.Index] is { Nonpassive: false } b
            ? (int)b.Adjustment.Income : p.Item);

        internal static ActivityOrder Read(string line)
        {
            var direct = ScheduleRows(ref line, "qbiMembers");
            var decisions = ScheduleRows(ref line, "qbiRent");
            var gross = ScheduleRows(ref line, "qbiGross");
            var annual = ScheduleRows(ref line, "annual");
            var basis = ScheduleRows(ref line, "basis");
            var balances = ScheduleRows(ref line, "prior");
            var allocation = ScheduleRows(ref line, "caLoss");
            var services = ScheduleRows(ref line, "services");
            // A reviewed exempt member can have a nonpassive loss and zero SE earnings.
            var earnings = ScheduleRows(ref line, "earn",
                zeroCount: basis.Any(b => b.EndsWith(":active", StringComparison.Ordinal)) ? basis.Length : 0);
            var buildings = ScheduleRows(ref line, "build");
            bool losses = line.EndsWith("|pal", StringComparison.Ordinal);
            if (losses) line = line[..^4];
            if (line.Split('|') is not [var rentals, var shares, var count] || count.Length != 1 ||
                count[0] is < '0' or > '5' || (rentals.Length == 0 && shares.Length == 0)) throw Invalid();
            var properties = Aliases(rentals, 3);
            var owners = Aliases(shares, 4, true);
            bool[] qualifiedRentals = [];
            if (decisions.Length != 0)
            {
                if (decisions.Length != properties.Length || balances.Length != 0 || basis.Length != 0) throw Invalid();
                qualifiedRentals = decisions.Select((row, i) => row == properties[i] + ":162" ? true :
                    row == properties[i] + ":no" ? false : throw Invalid()).ToArray();
                if (!qualifiedRentals.Contains(true)) throw Invalid();
            }
            // The direct marker is emitted only for a confirmed Statement A
            // review. Do not infer a link from the number or sum of rows.
            if (direct.Length != 0 && (!direct.SequenceEqual(owners) || decisions.Length != 0 ||
                gross.Length != 0 || basis.Length != 0 || balances.Length != 0)) throw Invalid();
            bool linkedQbi = gross.Length != 0 || decisions.Length != 0 || direct.Length != 0;
            if (gross.Length != 0 && gross.Length != owners.Length ||
                linkedQbi &&
                (owners.Length + qualifiedRentals.Count(v => v) != count[0] - '0' ||
                 owners.Select(x => x.Split(':')[0]).Distinct().Count() != owners.Length)) throw Invalid();
            var names = properties.Concat(owners).ToArray();
            var prior = new int[names.Length];
            var statePrior = new int[names.Length];
            if (balances.Length != 0)
            {
                if (!losses || balances.Length != names.Length) throw Invalid();
                foreach (var (i, row) in balances.Index())
                {
                    string prefix = names[i] + ":";
                    if (!row.StartsWith(prefix, StringComparison.Ordinal) ||
                        row[prefix.Length..].Split(':') is not [var federal, var california]) throw Invalid();
                    prior[i] = Whole(federal);
                    statePrior[i] = Whole(california);
                }
                if (prior.All(n => n == 0) && statePrior.All(n => n == 0)) throw Invalid();
            }
            var sharesByMember = AnnualMemberShares(annual, owners);
            var limits = ReadBasis(basis, owners, sharesByMember);
            bool separate = !prior.SequenceEqual(statePrior) || limits.Any(b => b is { Separate: true });
            if ((separate && losses) != (allocation.Length > 0)) throw Invalid();
            return new(properties, owners, count[0] - '0', losses, buildings, earnings, ServiceShare.Read(services, owners),
                sharesByMember, prior, statePrior, allocation, limits, gross, qualifiedRentals, linkedQbi);
        }
    }

    // Never pass through an unchecked row, even if it names a real PDF field.
    private static void Exact(Sheet sheet, Dictionary<string, decimal> expected)
    {
        if (expected.Count != sheet.Values.Count || expected.Any(p => sheet.Get(p.Key) != p.Value))
            throw Invalid();
    }

    private static (int Schedule, int Qualified) ActivityLines(ActivityOrder order, List<Sheet> sheets,
        Dictionary<string, Dictionary<string, decimal>> result, bool joint, PublishedTables tables)
    {
        if (sheets.Any(s => s.Kind is not ("1040" or "8812" or "E" or "S1" or "S1A" or "8995" or "SE-primary" or "SE-spouse" or "S2" or "S3" or "8959" or "8960")) ||
            sheets.Count(s => s.Kind == "E") != 1 || sheets.Count(s => s.Kind == "S1") != 1 ||
            sheets.Count(s => s.Kind == "8995") != (order.Qualified > 0 ? 1 : 0) ||
            !joint && order.Owners.Any(x => x.EndsWith(":spouse", StringComparison.Ordinal))) throw Invalid();
        var e = sheets.Single(s => s.Kind == "E");
        Dictionary<string, decimal> values = [];
        decimal Take(string key)
        {
            decimal amount = e.Cost(key);
            if (amount > 99999999 || amount != decimal.Truncate(amount)) throw Invalid();
            return values[key] = amount;
        }
        decimal rents = 0, interest = 0, depreciation = 0, expenses = 0;
        foreach (char col in "ABC".Take(order.Properties.Length))
        {
            if (Take(col + "days") is < 1 or > 365 || Take(col + "use") != 0) throw Invalid();
            decimal gross = Take(col + "3");
            decimal mortgage = Take(col + "12"), wear = Take(col + "18");
            decimal cost = mortgage + wear + Take(col + "14") + Take(col + "13");
            foreach (string line in new[] { "5", "6", "7", "8", "9", "10", "11", "15", "16", "17", "19" })
                if (e.HasAny(col + line)) cost += Take(col + line);
            values[col + "20"] = cost;
            values[col + "21"] = gross - cost;
            decimal loss = Math.Max(0, cost - gross) + order.Prior[col - 'A'];
            if (loss > 99999999 || loss > 0 && Take(col + "22") > loss) throw Invalid();
            rents += gross;
            interest += mortgage;
            depreciation += wear;
            expenses += cost;
        }
        if (order.Properties.Length > 0)
        {
            values["23a"] = rents;
            values["23c"] = interest;
            values["23d"] = depreciation;
            values["23e"] = expenses;
            values["24"] = "ABC".Sum(c => Math.Max(0, values.GetValueOrDefault(c + "21")));
            values["25"] = "ABC".Sum(c => values.GetValueOrDefault(c + "22"));
            values["26"] = values["24"] - values["25"];
        }
        decimal passive = 0, active = 0, released = 0, activeLoss = 0;
        foreach (char col in "ABCD".Take(order.Owners.Length))
        {
            string row = "P" + col;
            decimal h = Take(row + "h"), k = Take(row + "k");
            var basis = order.Basis[col - 'A'];
            if (basis != null ? h != 0 || k != 0 : (h == 0) == (k == 0)) throw Invalid();
            int prior = order.Prior[order.Properties.Length + col - 'A'];
            bool nonpassive = basis?.Nonpassive == true;
            decimal direct = Take(row + "i");
            if (direct != (nonpassive ? basis!.Loss : 0) ||
                nonpassive && (prior != 0 || order.StatePrior[order.Properties.Length + col - 'A'] != 0)) throw Invalid();
            decimal grossLoss = prior + (nonpassive ? 0 : basis?.Admitted ?? 0);
            decimal allowed = Take(row + "g");
            if (grossLoss > 99999999 || allowed > grossLoss || (prior > 0 || order.StatePrior[order.Properties.Length + col - 'A'] > 0) && k > 0) throw Invalid();
            released += allowed;
            activeLoss += direct;
            passive += h;
            active += k;
        }
        decimal income = values.GetValueOrDefault("26") + passive + active - released - activeLoss;
        if (order.Owners.Length > 0)
        {
            values["29ah"] = passive;
            values["29ak"] = active;
            values["29bg"] = released;
            values["29bi"] = activeLoss;
            values["31"] = released + activeLoss;
            values["30"] = passive + active;
            values["32"] = passive + active - released - activeLoss;
            values["41"] = income;
        }
        Exact(e, values);
        result["E"] = values;
        BuildingForms(order, values, result, tables);
        decimal half = MemberForms(order, sheets, values, result);
        var s1 = sheets.Single(s => s.Kind == "S1");
        Exact(s1, new() { ["3"] = 0, ["5"] = income, ["10"] = income, ["15"] = half, ["26"] = half });
        result["S1"] = new() { ["5"] = income, ["10"] = income, ["26"] = half };
        if (half > 0) result["S1"]["15"] = half;
        decimal deduction = 0;
        if (order.Qualified != 0)
        {
            // ReadDraft has already recomputed lines 2–17 and reconciled 1040 line 13a.
            var q = sheets.Single(s => s.Kind == "8995");
            if (q.Values.Count != order.Qualified + 16 || !q.HasAny("B" + order.Qualified) ||
                q.Values.Keys.Any(k => !Regex.IsMatch(k, @"\A(B[1-5]|[2-9]|1[0-7])\z")) ||
                q.Values.Any(p => p.Value != decimal.Truncate(p.Value))) throw Invalid();
            if (order.QbiGross.Length != 0) VerifyQbiAllocation(order, q, result);
            if (order.LinkedQbi) VerifyLinkedQbi(order, q, values, result);
            deduction = q.Cost("15");
            result["8995"] = q.Values;
        }
        if (income > 1000000 || deduction > 1000000) throw Invalid();
        return ((int)income, (int)deduction);
    }

    // Imported trades precede the chosen properties in Form 8995 line 1 order.
    // With no prior suspensions the only current rental loss that may enter QBI
    // is the amount Schedule E actually allows this year.
    private static void VerifyLinkedQbi(ActivityOrder order, Sheet q, Dictionary<string, decimal> e,
        Dictionary<string, Dictionary<string, decimal>> forms)
    {
        var filers = new HashSet<string>();
        foreach (var (i, owner) in order.Owners.Index())
        {
            string col = "P" + "ABCD"[i];
            if (e[col + "k"] <= 0 || e[col + "h"] != 0) throw Invalid();
            if (order.QbiGross.Length > 0) continue; // Checked by VerifyQbiAllocation.
            string filer = owner.Split(':')[1];
            if (!filers.Add(filer)) throw Invalid();
            var ordinary = e[col + "k"] - (order.Services.ElementAtOrDefault(i)?.Payment ?? 0);
            decimal adjustment = forms.TryGetValue("SE-" + filer, out var schedule) ? schedule["13"] : 0;
            if (q.Get("B" + (i + 1)) != ordinary - adjustment) throw Invalid();
        }
        int row = order.Owners.Length;
        foreach (var (i, include) in order.RentalQbi.Index())
        {
            if (!include) continue;
            char col = "ABC"[i];
            decimal amount = Math.Max(0, e[col + "21"]) - e.GetValueOrDefault(col + "22");
            if (q.Get("B" + ++row) != amount) throw Invalid();
        }
    }

    // The signed-off allocation is one-to-one with the Schedule E businesses.
    // Rebuild every line 1 amount even if a swap would leave the household total unchanged.
    private static void VerifyQbiAllocation(ActivityOrder order, Sheet q,
        Dictionary<string, Dictionary<string, decimal>> forms)
    {
        if (order.Earnings.Length != order.Owners.Length) throw Invalid();
        var groups = order.Owners.Index().GroupBy(x => x.Item.Split(':')[1]).ToArray();
        if (groups.Length >= order.Owners.Length) throw Invalid();
        foreach (var group in groups)
        {
            var members = group.ToArray();
            var weights = new int[members.Length];
            for (int j = 0; j < members.Length; j++)
            {
                var (i, owner) = members[j];
                var prefix = owner + ":";
                var row = order.QbiGross[i];
                if (!row.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
                weights[j] = Whole(row[prefix.Length..]);
                int net = Whole(order.Earnings[i]);
                if (net <= 0 || net > weights[j]) throw Invalid();
            }
            if (!forms.TryGetValue("SE-" + group.Key, out var schedule) ||
                !schedule.TryGetValue("13", out var deduction)) throw Invalid();
            var shares = MemberDeduction.Allocate((int)deduction, weights) ?? throw Invalid();
            for (int j = 0; j < members.Length; j++)
            {
                int i = members[j].Index;
                int ordinary = order.Services.ElementAtOrDefault(i)?.Ordinary ?? Whole(order.Earnings[i]);
                if (q.Get("B" + (i + 1)) != ordinary - shares[j]) throw Invalid();
            }
        }
    }

    private static decimal[][] MemberTerms(string[] raw, int count)
    {
        if (raw.Length == 0) return [];
        if (raw.Length != count) throw Invalid();
        decimal[][] terms = new decimal[count][];
        foreach (var (i, row) in raw.Index())
        {
            string[] values = row.Split(',');
            if (values.Length != 9) throw Invalid();
            terms[i] = new decimal[9];
            foreach (var (j, value) in values.Index())
            {
                if (value.Length > 8 || !decimal.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint, Invariant, out var n)
                    || value != n.ToString(j < 3 ? "0.##" : "0", Invariant) || j < 3 && n > 100) throw Invalid();
                terms[i][j] = n;
            }
        }
        for (int j = 0; j < 3; j++)
            if (terms.Sum(t => t[j]) != 100) throw Invalid();
        return terms;
    }

    private static void AddMemberDetails(Dictionary<string, decimal> member, Dictionary<string, decimal> california,
        decimal[] terms, decimal profit)
    {
        for (int j = 0; j < 6; j++)
        {
            string capital = $"L{j+1}";
            if (!member.TryGetValue(capital, out decimal value) || value != decimal.Truncate(value)) throw Invalid();
            california[capital] = value;
            decimal percent = member[$"J{j}"] = terms[j / 2];
            california[$"J{j}"] = decimal.Floor(percent);
            california[$"J{j}fraction"] = (percent % 1) * 10000;
            california[$"D{j}"] = member[$"D{j}"] = terms[j + 3];
        }
        if (Math.Abs(member["1"] - (profit < 0 ? terms[1] : terms[0]) * profit / 100) > 0.5m || member["L3"] != member["1"] ||
            member["L4"] != 0 || (member["L1"] <= 0 || member["L6"] <= 0) && terms[2] != 0)
            throw Invalid();
    }

    private static Dictionary<string, Dictionary<string, decimal>> PartnershipLines(
        string[] aliases, List<Sheet> sheets, Sheet ca, decimal[][] terms, System.Text.Json.JsonElement review)
    {
        var ownershipThreshold = review.GetProperty("limits").GetProperty("reportOwnershipAtPercent").GetInt32();
        var entity = sheets.Single(s => s.Kind == "1065");
        var members = sheets.Where(s => s.Kind == "K1").ToArray();
        if (members.Length != aliases.Length || ca.Kind != "STATE") throw Invalid();
        decimal N(string line) => entity.Cost(line);
        decimal gross = N("1c"), profit = entity.Get("23"), service = N("10");
        if (service > 0 && profit <= 0 || entity.OrZero("K4a") != service || entity.OrZero("K4b") != 0)
            throw Invalid();
        if (gross <= 0 || profit == 0 || N("2") + N("7") + N("16c") != 0 ||
            entity.Values.Any(p => p.Value < 0 && p.Key is not ("23" or "K1") || p.Value != decimal.Truncate(p.Value) || Math.Abs(p.Value) > 99999999) ||
            entity.OrZero("20") != 0) throw Invalid();
        string[] baseKeys = ["1a","1b","1c","2","3","7","8","10","16c","22","23","K1","K4a","K4b","K4c"];
        string[] costs = ["9","11","12","13","14","15","17","18","19","20","21"];
        if (entity.Values.Keys.Except(baseKeys.Concat(costs)).Any() ||
            entity.HasAny(costs) && !costs.All(entity.Values.ContainsKey) ||
            costs.Sum(entity.OrZero) + service != N("22")) throw Invalid();
        var federal = new Dictionary<string, decimal>(entity.Values)
        {
            ["analysis1"] = profit + service, ["members"] = members.Length
        };
        decimal annual = Limits.AnnualTax, fee = Limits.LlcFee(gross), tax = annual + fee, paid = ca.Cost("paid");
        if (paid != decimal.Truncate(paid) || paid > 99999999) throw Invalid();
        Exact(ca, new()
        {
            ["revenue"] = gross, ["annual"] = annual, ["fee"] = fee, ["tax"] = tax, ["paid"] = paid,
            ["due"] = Math.Max(0, tax - paid), ["over"] = Math.Max(0, paid - tax)
        });
        var state = new Dictionary<string, decimal>
        {
            ["members"] = aliases.Length, ["1"] = gross, ["2"] = fee, ["3"] = annual, ["7"] = tax,
            ["8"] = paid, ["12"] = paid, ["14"] = paid, ["16"] = ca.Get("due"), ["17"] = ca.Get("over"),
            ["B1a"] = N("1a"), ["B1b"] = N("1b"), ["B1c"] = gross, ["B3"] = gross, ["B12"] = gross,
            ["B13"] = entity.OrZero("9"), ["B14"] = service, ["B15"] = entity.OrZero("12"),
            ["B16"] = entity.OrZero("15"), ["B18"] = entity.OrZero("17"), ["B19"] = entity.OrZero("18"), ["B20"] = entity.OrZero("19"),
            ["B21"] = entity.OrZero("21") + review.GetProperty("attachmentRows").GetProperty("caOther")
                .EnumerateArray().Sum(row => entity.OrZero(row[0].GetString()!)),
            ["B22"] = N("22"), ["B23"] = profit, ["K1b"] = profit, ["K1d"] = profit,
            ["IW1a"] = gross, ["IW7"] = gross, ["IW17"] = gross
        };
        if (service > 0)
            state["4ab"] = state["4ad"] = state["4cb"] = state["4cd"] = service;
        var result = new Dictionary<string, Dictionary<string, decimal>> { ["1065"] = federal, ["CA568"] = state };
        foreach (var (i, m) in members.Index())
        {
            decimal share = m.Get("1"), paidForServices = m.Cost("4c");
            if (Math.Sign(share) != Math.Sign(profit) || share != decimal.Truncate(share) ||
                paidForServices != decimal.Truncate(paidForServices) || m.OrZero("4a") != paidForServices || m.OrZero("4b") != 0 ||
                m.Values.Keys.Except(["1","4a","4b","4c","L1","L2","L3","L4","L5","L6"]).Any()) throw Invalid();
            var member = result[$"K1-{i+1:00}"] = new(m.Values);
            var california = result[$"CAK1-{i+1:00}"] = new() { ["1b"] = share, ["1d"] = share };
            if (paidForServices > 0)
                california["4ab"] = california["4ad"] =
                    california["4cb"] = california["4cd"] = paidForServices;
            if (terms.Length > 0)
                AddMemberDetails(member, california, terms[i], profit);
        }
        // Fixed direct interests only. The offline guide requires an explicit
        // attribution review before using this roster for Schedule B question 2b.
        var owners = terms.Select(row => Math.Max(row[0], Math.Max(row[1], row[2])))
            .Where(share => share >= ownershipThreshold).ToArray();
        if (owners.Length > 7) throw Invalid();
        if (owners.Length > 0)
            result["B1"] = owners.Index().ToDictionary(p => $"percent{p.Index}", p => p.Item);
        return result;
    }
}
