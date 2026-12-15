using System.IO.Compression;

namespace CSweet.TaxEngine.Forms;

// Annual adapters share the strict parser, schedule reconciliation and AcroForm
// writer. Keep the exported client API compatible with prior releases.
public static partial class ReturnForms2026
{
    private const string Pin2025 = "D367416F424923B335C11CB3D56C546264283AB879EAFF972A8FAA10907C2965";

    private static void CheckQbi2025(Sheet main, Sheet? schedule, bool whole)
    {
        if (schedule == null)
        {
            if (main.HasAny("13a")) throw Invalid();
            return;
        }
        decimal total = 0;
        int rows = 0;
        for (int i = 1; i <= 5; i++)
        {
            if (!schedule.HasAny($"B{i}")) continue;
            if (++rows != i) throw Invalid();
            total += schedule.Get($"B{i}");
        }
        var net = total - schedule.Cost("3");
        decimal before = main.Get("11a") - main.Cost("12e") - main.Cost("13b");
        decimal ceiling = main.Get("status") == 2 ? TaxLimits2025.QbiJointThreshold : TaxLimits2025.QbiThreshold;
        decimal component = Round(Math.Max(0, net) * TaxLimits2025.QbiRate, whole ? 0 : 2);
        decimal limit = Round(before * TaxLimits2025.QbiRate, whole ? 0 : 2);
        decimal deduction = Math.Min(component, limit);
        if (rows == 0 || before < 0 || before > ceiling || schedule.Get("2") != total ||
            schedule.Get("4") != Math.Max(0, net) || schedule.Get("5") != component ||
            schedule.Get("6") != 0 || schedule.Get("7") != 0 || schedule.Get("8") != 0 ||
            schedule.Get("9") != 0 || schedule.Get("10") != component || schedule.Get("11") != before ||
            schedule.Get("12") != 0 || schedule.Get("13") != before || schedule.Get("14") != limit ||
            schedule.Get("15") != deduction || schedule.Get("16") != Math.Max(0, -net) || schedule.Get("17") != 0 ||
            main.Cost("13a") != deduction || main.Cost("14") != main.Cost("12e") + main.Cost("13b") + deduction)
            throw Invalid();
    }

    private static (decimal Threshold, decimal Excess, decimal Reduction) FamilyPhaseout2025(bool joint, decimal income)
    {
        decimal threshold = joint ? TaxLimits2025.FamilyJointThreshold : TaxLimits2025.FamilyThreshold;
        decimal steps = decimal.Ceiling(Math.Max(0, income - threshold) / TaxLimits2025.FamilyStep);
        return (threshold, steps * TaxLimits2025.FamilyStep, steps * TaxLimits2025.Reduction);
    }

    private static void CheckSettlement2025(Sheet main, Sheet? family, Sheet? income, Sheet? schedule, Sheet? payments)
    {
        decimal extension = main.Cost("31", true);
        if (payments == null ? main.HasAny("31") :
            extension <= 0 || payments.Values.Count != 2 || payments.Cost("10") != extension || payments.Cost("15") != extension)
            throw Invalid();
        if (main.Cost("32") != main.Cost("28") + main.Cost("27a") + extension || main.Cost("13b") != (schedule?.Cost("44") ?? 0) ||
            main.Cost("14") < main.Cost("12e") + main.Cost("13b") ||
            main.Cost("34", true) != Math.Max(0, main.Cost("33") - main.Cost("24")) ||
            main.Cost("37", true) != Math.Max(0, main.Cost("24") - main.Cost("33")) ||
            main.Cost("25a", true) + main.Cost("25b", true) + main.Cost("25c", true) != main.Cost("25d", true) ||
            main.Cost("25d", true) + main.Cost("26", true) + main.Cost("32") != main.Get("33")) throw Invalid();
        if (main.HasAny("8") && main.Get("8") != (income?.Get("3") ?? 0) + (income?.Get("5") ?? 0))
            throw Invalid();
        if (family == null) return;
        decimal children = family.Cost("4"), others = family.Cost("6");
        var phaseout = FamilyPhaseout2025(main.Get("status") == 2, family.Get("3"));
        if (children + others is < 1 or > 30 || decimal.Truncate(children) != children || decimal.Truncate(others) != others ||
            family.Cost("5") != children * TaxLimits2025.Child || family.Cost("7") != others * TaxLimits2025.Other ||
            family.Get("8") != family.Get("5") + family.Get("7") || family.Get("1") + family.Get("2d") != family.Get("3") ||
            family.Get("9") != phaseout.Threshold || family.Get("10") != phaseout.Excess ||
            family.Get("11") != phaseout.Reduction ||
            family.Get("12") != Math.Max(0, family.Get("8") - family.Get("11")) ||
            family.Cost("14") != Math.Min(family.Get("12"), family.Cost("13")) ||
            family.Cost("16a") != family.Get("12") - family.Get("14")) throw Invalid();
        decimal remaining = Math.Min(family.Get("16a"), children * TaxLimits2025.Refundable);
        if (remaining == 0)
        {
            if (family.OrZero("27") != 0) throw Invalid();
            return;
        }
        var earned = Math.Max(0, family.Cost("18a") - TaxLimits2025.EarnedFloor);
        var test = Round(earned * TaxLimits2025.EarnedRate);
        if (children >= 3 && remaining > test)
        {
            if (family.Cost("23") != family.Cost("21") + family.Cost("22") ||
                family.Cost("25") != Math.Max(0, family.Cost("23") - family.Cost("24")) ||
                family.Cost("26") != Math.Max(test, family.Cost("25"))) throw Invalid();
            test = family.Get("26");
        }
        if (family.Get("count") != children || family.Get("16b") != children * TaxLimits2025.Refundable ||
            family.Cost("17") != remaining || family.OrZero("19") != earned ||
            family.Cost("20") != Round(earned * TaxLimits2025.EarnedRate) ||
            family.Cost("27") != Math.Min(test, remaining)) throw Invalid();
    }

    private static Sheet MapFederal2025(Sheet sheet)
    {
        if (sheet.Kind != "8959") return sheet;
        // In 2025 SE precedes railroad compensation and line 18 combines all taxes.
        var result = new Dictionary<string, decimal>(sheet.Values);
        for (int n = 0; n < 6; n++) result[(8+n).ToString(Invariant)] = sheet.Get((13+n).ToString(Invariant));
        for (int n = 0; n < 4; n++) result[(14+n).ToString(Invariant)] = sheet.Get((8+n).ToString(Invariant));
        result["18"] = sheet.Get("12") + sheet.Get("18");
        return new Sheet("8959", result);
    }

    private static void CaliforniaForms2025(ZipArchive templates, Sheet data, string mode,
        List<Sheet> sheets, Action<string, byte[]> write)
    {
        decimal N(string key) => data.Cost(key);
        decimal Total(string key) => Round(N(key), 0);
        if (mode == "llc")
        {
            var entity = sheets.SingleOrDefault(s => s.Kind == "1065") ?? throw Invalid();
            if (N("annual") != TaxLimits2025.AnnualTax || N("fee") != TaxLimits2025.LlcFee(N("revenue")))
                throw Invalid();
            static void Guaranteed(Dictionary<string, decimal> values, Sheet source, string prefix)
            {
                foreach (var key in new[] { "4a", "4b", "4c" })
                    if (source.HasAny(prefix + key)) values[key + "b"] = Round(source.Cost(prefix + key), 0);
            }
            var company = new Dictionary<string, decimal>
            {
                ["1"] = N("revenue"), ["2"] = N("fee"), ["3"] = N("annual"),
                ["7"] = N("tax"), ["12"] = Total("paid"), ["16"] = Total("due"), ["17"] = Total("over"),
                ["K1b"] = Round(entity.Get("K1"), 0), ["IW17"] = N("revenue")
            };
            Guaranteed(company, entity, "K");
            write("State/CA-568.pdf", Fill(templates, new("CA568", company)));
            int index = 0;
            foreach (var member in sheets.Where(s => s.Kind == "K1"))
            {
                var share = new Dictionary<string, decimal> { ["1b"] = Round(member.Get("1"), 0) };
                Guaranteed(share, member, "");
                write($"State/CA-K-1-568-{++index:00}.pdf", Fill(templates, new("CAK1", share)));
            }
            return;
        }
        var main = sheets.SingleOrDefault(s => s.Kind == "1040") ?? throw Invalid();
        var amounts = new Dictionary<string, decimal>
        {
            ["13"] = N("federal"), ["14"] = N("sub"), ["15"] = N("federal") - N("sub"),
            ["16"] = N("add"), ["17"] = N("agi"), ["18"] = N("deduction"), ["19"] = N("basis"),
            ["31"] = N("regular"), ["62"] = N("health"), ["64"] = N("tax"), ["78"] = Total("paid")
        };
        if (data.HasAny("estimates", "applied", "extension"))
        {
            decimal extra = N("estimates") + N("applied") + N("extension");
            if (extra == 0 || N("paid") < extra || N("withheld") != Round(N("paid") - extra, 0)) throw Invalid();
            amounts["72"] = Round(extra, 0);
            amounts["78"] = N("withheld") + amounts["72"];
            data.Values.Remove("estimates");
            data.Values.Remove("applied");
            data.Values.Remove("extension");
        }
        if (data.HasAny("taxpayers", "dependents"))
        {
            var people = N("taxpayers");
            var dependents = N("dependents");
            if (people != (main.Get("status") is 2 or 5 ? 2 : 1) || dependents > 30 ||
                decimal.Truncate(dependents) != dependents || N("sub") + N("add") + N("other") != 0 ||
                N("deduction") != (main.Get("status") == 1 ? TaxLimits2025.CaSingle : TaxLimits2025.CaHousehold) ||
                N("credits") != people * TaxLimits2025.CaPersonal + dependents * TaxLimits2025.CaDependent)
                throw Invalid();
            amounts["taxpayers"] = people;
            amounts["personal"] = people * TaxLimits2025.CaPersonal;
            amounts["dependents"] = dependents;
            amounts["dependentCredit"] = dependents * TaxLimits2025.CaDependent;
            amounts["11"] = amounts["32"] = N("credits");
            amounts["33"] = amounts["35"] = amounts["48"] = Math.Max(0, N("regular") - N("credits"));
            // Subtract the reported whole-dollar lines, including at half-dollar ties.
            amounts["97"] = Math.Max(0, amounts["78"] - N("tax"));
            amounts["100"] = Math.Max(0, N("tax") - amounts["78"]);
            data.Values.Remove("taxpayers");
            data.Values.Remove("dependents");
        }
        if (data.HasAny("wages")) { amounts["12"] = N("wages"); data.Values.Remove("wages"); }
        if (data.HasAny("withheld"))
        {
            if (N("withheld") > Total("paid")) throw Invalid();
            amounts["71"] = N("withheld");
            data.Values.Remove("withheld");
        }
        write("State/CA-540.pdf", Fill(templates, new("CA540", amounts)));
    }
}
