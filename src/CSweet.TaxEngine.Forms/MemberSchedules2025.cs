using System.Globalization;
using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // Optional tails are in roster order. Consume once, in reverse order, so
    // reordered, empty, duplicated or unknown sections cannot be ignored.
    private static string[] ScheduleRows(ref string marker, string key, int zeroCount = 0)
    {
        int split = marker.IndexOf("|" + key + "=", StringComparison.Ordinal);
        if (split < 0) return [];
        string[] rows = marker[(split + key.Length + 2)..].Split(',');
        marker = marker[..split];
        if (rows.Length != zeroCount && rows.All(v => v == "0")) throw Invalid();
        return rows;
    }

    private static int Whole(string value) =>
        value.Length <= 8 && int.TryParse(value, NumberStyles.None, Invariant, out int n) &&
        n.ToString(Invariant) == value ? n : throw Invalid();

    // Only supported category keys cross the boundary. Descriptions and order
    // come from the reviewed edition, never from user-entered or model text.
    private static Dictionary<string, int> ReconcileOperatingCosts(string[] rows,
        System.Text.Json.JsonElement review, decimal amount)
    {
        var allowed = review.GetProperty("attachmentRows").GetProperty("fedOther").EnumerateArray()
            .Select(pair => pair[0].GetString()!).ToHashSet(StringComparer.Ordinal);
        if (rows.Length > allowed.Count) throw Invalid();
        Dictionary<string, int> result = new(StringComparer.Ordinal);
        string previous = "";
        foreach (string row in rows)
        {
            if (row.Split(':') is not [var category, var value] ||
                !allowed.Contains(category) || string.CompareOrdinal(previous, category) >= 0)
                throw Invalid();
            int dollars = Whole(value);
            if (dollars <= 0) throw Invalid();
            result.Add(category, dollars);
            previous = category;
        }
        if (result.Values.Sum() != amount) throw Invalid();
        return result;
    }

    private static int SignedWhole(string value) =>
        value.StartsWith('-') && value != "-0" ? -Whole(value[1..]) : Whole(value);

    private static void BuildingForms(ActivityOrder order, Dictionary<string, decimal> e,
        Dictionary<string, Dictionary<string, decimal>> result, PublishedTables tables)
    {
        if (order.Buildings.Length == 0) return;
        if (order.Buildings.Length != order.Properties.Length) throw Invalid();
        foreach (var (i, row) in order.Buildings.Index())
        {
            if (row == "0") continue;
            char col = "ABC"[i];
            Dictionary<string, decimal> form = new() { ["23a"] = 0, ["23b"] = 0 };
            decimal total = 0;
            int[] parts;
            bool prior;
            if (row.StartsWith('h'))
            {
                var groups = row.Split('+');
                if (groups.Length > 3 || groups.Skip(1).Any(x => x.Split(':').Length != 2)) throw Invalid();
                total = form["17"] = CheckResidentialHistory(order, i, groups[0], tables);
                parts = groups.Skip(1).SelectMany(x => x.Split(':').Select(Whole)).ToArray();
                prior = true;
            }
            else
            {
                // Retain readability of earlier transfers with a single prior
                // building and new improvements. They contain no opening balance.
                parts = row.Split(':').Select(Whole).ToArray();
                prior = parts.Length is 5 or 7;
                if (prior)
                {
                    int year = parts[0], month = parts[1], basis = parts[2];
                    if (year is < 1987 or >= 2025 || month is < 1 or > 12 || basis == 0 ||
                        (2025 - year) * 12 - month >= Limits.ResidentialRecoveryMonths - 12) throw Invalid();
                    total = form["17"] = Round(basis * 12m / Limits.ResidentialRecoveryMonths, 0);
                    parts = parts[3..];
                }
                else if (parts.Length is not (2 or 4)) throw Invalid();
            }
            for (int index = 0; index < parts.Length; index += 2)
            {
                int service = parts[index], cost = parts[index + 1];
                if (service is < 1 or > 12 || cost == 0 || !prior && (service < parts[0] ||
                    e[col + "days"] > 366 - new DateTime(2025, parts[0], 1).DayOfYear)) throw Invalid();
                string line = index == 0 ? "19i" : "19iSecond";
                form[line + "Date"] = service;
                form[line + "Basis"] = cost;
                total += form[line] = Round(cost * (12.5m - service) / Limits.ResidentialRecoveryMonths, 0);
                if (!prior || row.StartsWith('h'))
                    order.Assets.Add(new(order.Properties[i], !prior && index == 0 ? "Building" : $"New improvement {index / 2 + (prior ? 1 : 0)}",
                        2025, service, cost, "sl", 0, form[line]));
            }
            if (total != e[col + "18"]) throw Invalid();
            if (parts.Length == 0) continue; // Ongoing assets only. No current service row.
            form["22"] = total;
            result["4562-" + col] = form;
        }
    }

    private static int[]? ReconcileLlcPayments(string[] rows, Dictionary<string, decimal> ca)
    {
        int[]? inputs = null;
        if (rows.Length > 0)
        {
            if (rows.Length != 1 || rows[0].Split(':') is not [var annual, var fee, var extension, var prior])
                throw Invalid();
            inputs = [Whole(annual), Whole(fee), Whole(extension), Whole(prior)];
            if (inputs.Sum() != ca["12"]) throw Invalid();
            ca["8"] = inputs[0] + inputs[1] + inputs[2];
            ca["10"] = inputs[3];
        }
        // This path excludes use tax, elective tax, withholding and penalties.
        if (ca["8"] + ca.GetValueOrDefault("10") != ca["14"] ||
            ca["7"] - ca["14"] != ca["16"] - ca["17"]) throw Invalid();
        if (ca["16"] > 0) ca["21"] = ca["16"];
        if (ca["17"] > 0) ca["19"] = ca["17"];
        return inputs;
    }

    private sealed record PartnerStatement(decimal Ordinary, decimal Wages, decimal Ubia);

    private static PartnerStatement[] PartnershipStatements(string[] rows, int count,
        Dictionary<string, Dictionary<string, decimal>> lines)
    {
        if (rows.Length == 0) return [];
        if (rows.Length != count) throw Invalid();
        return rows.Select((row, i) =>
        {
            if (row.Split(':') is not [var income, var wages, var ubia]) throw Invalid();
            int ordinary = SignedWhole(income);
            if (ordinary != lines[$"K1-{i+1:00}"]["1"]) throw Invalid();
            return new PartnerStatement(ordinary, Whole(wages), Whole(ubia));
        }).ToArray();
    }

    private sealed record ServiceShare(int Ordinary, int Payment)
    {
        internal static ServiceShare?[] Read(string[] rows, string[] owners)
        {
            if (rows.Length == 0) return [];
            if (rows.Length != owners.Length) throw Invalid();
            return rows.Select(row =>
            {
                if (row == "0") return null;
                if (row.Split(':') is not [var first, var second]) throw Invalid();
                var share = new ServiceShare(Whole(first), Whole(second));
                return share.Ordinary > 0 && share.Payment > 0 ? share : throw Invalid();
            }).ToArray();
        }
    }

    // With the regular nonfarm method, a negative line 3 goes to line 4a
    // unchanged. For the Schedule 8812 worksheet, preserve through line 4c.
    private static decimal AdjustedEarnings(decimal profit) =>
        profit > 0 ? Round(profit * Limits.SeEarningsFactor, 0) : profit;

    private static Dictionary<string, decimal> ShortSchedule(decimal profit)
    {
        decimal adjusted = AdjustedEarnings(profit);
        if (adjusted >= Limits.SeMinimum) throw Invalid();
        return new() { ["2"] = profit, ["3"] = profit, ["4a"] = adjusted, ["4c"] = adjusted };
    }

    private static decimal MemberForms(ActivityOrder order, List<Sheet> sheets, Dictionary<string, decimal> e,
        Dictionary<string, Dictionary<string, decimal>> result)
    {
        if ((order.Earnings.Length != 0 || order.Services.Length != 0 || order.Basis.Any(b => b?.Nonpassive == true)) &&
            order.Earnings.Length != order.Owners.Length) throw Invalid();
        decimal deduction = 0;
        foreach (string owner in new[] { "primary", "spouse" })
        {
            decimal profit = 0;
            bool signedLoss = false;
            foreach (var (i, row) in order.Earnings.Index())
            {
                if (!order.Owners[i].EndsWith(":" + owner, StringComparison.Ordinal)) continue;
                int net = SignedWhole(row);
                if (order.Services.ElementAtOrDefault(i) is { } split && net != split.Ordinary + split.Payment)
                    throw Invalid();
                var column = "P" + "ABCD"[i];
                if (net != 0 && net != e[column + "k"] - e[column + "i"]) throw Invalid();
                signedLoss |= net < 0;
                profit += net;
            }
            string key = "SE-" + owner;
            var matches = sheets.Where(s => s.Kind == key).ToArray();
            bool needed = profit != 0 || signedLoss;
            if (matches.Length != (needed ? 1 : 0)) throw Invalid();
            if (!needed) continue;
            decimal adjusted = AdjustedEarnings(profit);
            if (signedLoss && adjusted < Limits.SeMinimum)
            {
                var initial = ShortSchedule(profit);
                Exact(matches[0], initial);
                result[key] = initial;
                continue;
            }
            decimal wages = matches[0].Cost("8d");
            if (wages != decimal.Truncate(wages) || wages > 99999999 || adjusted < Limits.SeMinimum) throw Invalid();
            decimal room = Math.Max(0, Limits.SeWageCap - wages);
            decimal social = Round(Math.Min(adjusted, room) * Limits.SeSocial, 0);
            decimal medicare = Round(adjusted * Limits.SeMedicare, 0);
            decimal tax = social + medicare, half = Round(tax / 2, 0);
            var lines = new Dictionary<string, decimal>
            {
                ["2"] = profit, ["3"] = profit, ["4a"] = adjusted, ["4c"] = adjusted, ["6"] = adjusted,
                ["8d"] = wages, ["9"] = room, ["10"] = social, ["11"] = medicare, ["12"] = tax, ["13"] = half
            };
            Exact(matches[0], lines);
            lines["8a"] = wages;
            if (room == 0)
            {
                lines.Remove("8d");
                lines.Remove("9");
                lines.Remove("10");
            }
            result[key] = lines;
            deduction += half;
        }
        return deduction;
    }

    private static void PartnershipEarnings(string[] amounts, int count,
        Dictionary<string, Dictionary<string, decimal>> result)
    {
        if (amounts.Length == 0)
        {
            if (result["1065"]["10"] != 0) throw Invalid();
            return;
        }
        if (amounts.Length != count) throw Invalid();
        decimal a = 0, c = 0;
        foreach (var (i, row) in amounts.Index())
        {
            if (row.Split(':') is not [var net, var gross]) throw Invalid();
            var member = result[$"K1-{i+1:00}"];
            decimal earned = SignedWhole(net), receipts = Whole(gross);
            if (earned > receipts || (earned != 0 || member["4c"] != 0) && earned != member["1"] + member["4c"])
                throw Invalid();
            a += member["14a"] = earned;
            c += member["14c"] = receipts;
        }
        if (c != result["1065"]["1c"]) throw Invalid();
        result["1065"]["K14a"] = a;
        result["1065"]["K14c"] = c;
    }
}
