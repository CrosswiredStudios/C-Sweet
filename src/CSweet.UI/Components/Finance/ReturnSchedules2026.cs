using System.IO.Compression;
using System.Text;

namespace CSweet.UI.Components.Finance;

internal sealed record ReturnScheduleLimits(
    decimal Threshold, decimal JointThreshold, decimal Additional, decimal InvestmentRate, decimal RegularWithholding,
    decimal Tips, decimal Overtime, decimal Vehicle, decimal Senior, decimal WorkThreshold, decimal VehicleThreshold,
    decimal SeniorThreshold, decimal Step, decimal WorkReduction, decimal VehicleReduction, decimal SeniorRate,
    decimal AnnualTax, decimal HealthThreshold, decimal HealthRate, Func<decimal, decimal> LlcFee);

public static partial class ReturnForms2026
{
    private static ReturnScheduleLimits ScheduleFor(int year) => year switch
    {
        2025 => TaxLimits2025.Schedule,
        2026 => TaxLimits2026.Schedule,
        _ => throw Invalid()
    };

    private static decimal Round(decimal value, int digits = 2) =>
        decimal.Round(value, digits, MidpointRounding.AwayFromZero);

    private static void ReconcileAdditional(Sheet main, Sheet? income, Sheet? s2, Sheet? schedule,
        Sheet? medicare, Sheet? niit, Sheet[] jobs, int year)
    {
        var limits = ScheduleFor(year);
        decimal agi = main.Get("11b");
        decimal status = main.Get("status");
        if (schedule != null)
        {
            if (schedule.Get("1") != agi || schedule.Get("3") != agi + schedule.Cost("2e") ||
                schedule.OrZero("15") + schedule.OrZero("27") + schedule.OrZero("36") + schedule.OrZero("43") != schedule.Cost("44") ||
                schedule.Get("44") != main.Get(year == 2025 ? "13b" : "13a")) throw Invalid();
            foreach (var (start, end) in new[] { ("9","15"), ("21","27"), ("30","36") })
            {
                if (!schedule.HasAny(start, end)) continue;
                int row = int.Parse(start, Invariant);
                decimal At(int delta) => schedule.Get((row + delta).ToString(Invariant));
                decimal threshold = (row == 30 ? limits.VehicleThreshold : limits.WorkThreshold) * (status == 2 ? 2 : 1);
                decimal cap = row switch { 9 => limits.Tips, 21 => (status == 2 ? 2 : 1) * limits.Overtime, _ => limits.Vehicle };
                if (At(0) != Math.Min(At(-1), cap) || At(1) != schedule.Get("3") || At(2) != threshold ||
                    At(3) != Math.Max(0, At(1) - threshold) ||
                    At(4) != (row == 30 ? decimal.Ceiling(At(3) / limits.Step) : decimal.Floor(At(3) / limits.Step)) ||
                    At(5) != At(4) * (row == 30 ? limits.VehicleReduction : limits.WorkReduction) || At(6) != Math.Max(0, At(0) - At(5))) throw Invalid();
            }
            if (schedule.HasAny("37", "43") && (schedule.Get("37") != schedule.Get("3") ||
                schedule.Get("38") != (status == 2 ? 2 : 1) * limits.SeniorThreshold ||
                schedule.Get("39") != Math.Max(0, schedule.Get("37") - schedule.Get("38")) ||
                schedule.Get("40") != Round(schedule.Get("39") * limits.SeniorRate) ||
                schedule.Get("41") != Math.Max(0, limits.Senior - schedule.Get("40")) ||
                schedule.Cost("43") != 0 && schedule.Get("43") != schedule.Get("41") &&
                    (status != 2 || schedule.Get("43") != 2 * schedule.Get("41")))) throw Invalid();
        }
        if (medicare != null)
        {
            decimal M(string key) => medicare.Cost(key);
            decimal limit = status == 2 ? limits.JointThreshold : limits.Threshold;
            if (M("4") != M("1") + M("2") + M("3") || M("5") != limit || M("9") != limit || M("14") != limit ||
                M("6") != Math.Max(0, M("4") - limit) || M("7") != Round(M("6") * limits.Additional) ||
                M("10") != Math.Max(0, M("8") - limit) || M("11") != Round(M("10") * limits.Additional) ||
                M("12") != M("7") + M("11") || M("13") != jobs.Sum(j => j.Get("6")) ||
                M("15") != M("4") || M("16") != Math.Max(0, limit - M("15")) || M("17") != Math.Max(0, M("13") - M("16")) ||
                M("18") != Round(M("17") * limits.Additional) || M("20") != M("1") || M("21") != Round(M("20") * limits.RegularWithholding) ||
                M("22") != Math.Max(0, M("19") - M("21")) || M("24") != M("22") + M("23") ||
                M("24") > main.OrZero("25c")) throw Invalid();
        }
        if (niit != null)
        {
            decimal N(string key) => niit.Get(key);
            if (N("1") != main.Get("2b") || N("4a") != (income?.Get("10") ?? 0) || N("4c") != N("4a") + N("4b") ||
                N("8") != N("1") + N("2") + N("3") + N("4c") + N("5d") + N("6") + N("7") ||
                N("9d") != niit.Cost("9a") + niit.Cost("9b") + niit.Cost("9c") || N("11") != N("9d") + N("10") ||
                N("12") != Math.Max(0, N("8") - N("11")) || N("13") != agi || N("14") != (status is 2 or 5 ? limits.JointThreshold : limits.Threshold) ||
                N("15") != Math.Max(0, agi - N("14")) || N("16") != Math.Min(N("12"), N("15")) ||
                N("17") != Round(N("16") * limits.InvestmentRate)) throw Invalid();
        }
        if (s2 == null)
        {
            if (medicare != null || niit != null) throw Invalid();
            return;
        }
        if (year == 2025)
        {
            if (s2.OrZero("12") != (niit?.Get("17") ?? 0) ||
                s2.OrZero("11") != (medicare?.Get("12") ?? 0) + (medicare?.Get("18") ?? 0) ||
                s2.Get("21") != s2.Get("4") + s2.OrZero("11") + s2.OrZero("12")) throw Invalid();
            return;
        }
        if (s2.OrZero("6") != (niit?.Get("17") ?? 0) || s2.OrZero("11") != (medicare?.Get("18") ?? 0) ||
            s2.Get("15") != s2.Get("4") + s2.OrZero("6") + s2.OrZero("11") ||
            s2.OrZero("17b") != (medicare?.Get("12") ?? 0) || s2.OrZero("17b") != s2.OrZero("17d") ||
            s2.OrZero("20") != s2.OrZero("17d") || s2.Get("21") != s2.Get("15") + s2.OrZero("20")) throw Invalid();
    }

    private static byte[] StatePdf(ZipArchive templates, string code, string row, List<Sheet> sheets, int year, Action<string, byte[]> write)
    {
        var limits = ScheduleFor(year);
        if (row.Split(' ', 5) is not ["CSWEET-STATE/1", var area, var scope, var mode, var payload] || area != code)
            throw Invalid();
        var main = sheets.SingleOrDefault(x => x.Kind == "1040");
        if (main == null ? scope != "nexus" : scope is not ("resident" or "nonresident" or "part-year")) throw Invalid();
        var data = Parse(payload);
        if (year == 2025 && code == "CA" && mode is "california" or "llc")
            CaliforniaForms2025(templates, data, mode, sheets, write);
        decimal N(string key) => data.Cost(key);
        if (data.Kind != "STATE" || N("over") != Math.Max(0, N("paid") - N("tax")) ||
            N("due") != Math.Max(0, N("tax") - N("paid"))) throw Invalid();
        string label;
        if (mode == "llc" && main == null && code == "CA")
        {
            if (data.Values.Count != 7 || N("annual") != limits.AnnualTax || N("tax") != N("annual") + N("fee") ||
                N("fee") != limits.LlcFee(N("revenue")))
                throw Invalid();
            label = "Form 568   /   Regular LLC charges";
        }
        else if (mode is "resident" or "california" && main != null && scope == "resident")
        {
            bool ca = mode == "california";
            if (ca != (code == "CA") || data.Values.Count != (ca ? 14 : 12) ||
                data.Get("federal") != (ca ? Round(main.Get("11b"), 0) : main.Get("11b")) ||
                N("agi") != data.Get("federal") - N("sub") + N("add") || N("basis") != Math.Max(0, N("agi") - N("deduction")) ||
                data.Get("credits") < 0 || data.Get("other") < 0) throw Invalid();
            if (ca && (N("health") != Round(Math.Max(0, N("basis") - limits.HealthThreshold) * limits.HealthRate, 0) ||
                N("tax") != Math.Max(0, N("regular") - N("credits")) + N("health") + N("other"))) throw Invalid();
            label = ca ? "Form 540   /   Resident calculation" : "Resident   /   Reviewed liability";
        }
        else if (mode == "reviewed" && data.Values.Keys.All(x => x is "basis" or "tax" or "paid" or "over" or "due"))
            label = scope + "   /   Reviewed amounts";
        else throw Invalid();
        var bytes = Fill(templates, data);
        void Replace(string token, string value)
        {
            int index = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(token));
            if (index < 0 || value.Length > token.Length) throw Invalid();
            Encoding.ASCII.GetBytes(value.PadRight(token.Length), bytes.AsSpan(index, token.Length));
        }
        Replace("STATE WORKSHEET    /    ZZ", "STATE WORKSHEET    /    " + code);
        Replace("CALCULATION-METHOD-AND-SCOPE-MARKER-2026", label);
        return bytes;
    }
}
