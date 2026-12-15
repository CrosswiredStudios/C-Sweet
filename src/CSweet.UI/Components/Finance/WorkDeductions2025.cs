using System.Globalization;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    // ReadDraft / ReconcileAdditional has already validated each phaseout, cap,
    // MAGI, and the 1040 total against the annual rules. Require the exact
    // employee-only subsets, then supply the missing source lines on the form.
    private sealed record WorkEvidence(string Source, int Tips, int Overtime)
    {
        internal static WorkEvidence? Read(string header, bool business)
        {
            var rows = header.Split('\n').Where(s => s.StartsWith("CA-WORK/", StringComparison.Ordinal)).ToArray();
            if (rows.Length == 0) return null;
            if (business || rows.Length != 1 ||
                rows[0].Split(' ') is not ["CA-WORK/1", var source, var tips, var premium]) throw Invalid();
            static int Whole(string value) =>
                value.Length <= 8 && int.TryParse(value, NumberStyles.None, Invariant, out int n) &&
                n.ToString(Invariant) == value ? n : throw Invalid();
            return new(source, Whole(tips), Whole(premium));
        }

        internal static int Reconcile(WorkEvidence? payroll, WageEvidence wages, Sheet? schedule,
            int income, Dictionary<string, Dictionary<string, decimal>> extra)
        {
            if (payroll == null) return schedule == null ? 0 : throw Invalid();
            var (source, tips, overtime) = payroll;
            if (schedule == null || tips + overtime > Round(wages.Wages, 0) ||
                source switch
                {
                    "overtime" => tips != 0 || overtime == 0,
                    "single" => tips == 0 || tips > Round(wages.Jobs.Max(j => j[0]), 0),
                    "multiple" => tips == 0 || wages.Jobs.Length < 2,
                    _ => true
                }) throw Invalid();

            // Keys follow the shared draft protocol. The reviewed annual
            // layout maps them to printed lines 6–13, 14c–21 and 38 for 2025.
            var keys = new HashSet<string> { "1", "2e", "3", "44" };
            if (tips > 0) keys.UnionWith(["8","9","10","11","12","13","14","15"]);
            if (overtime > 0) keys.UnionWith(["20","21","22","23","24","25","26","27"]);
            if (!keys.SetEquals(schedule.Values.Keys) || schedule.Get("1") != income || schedule.Get("2e") != 0 ||
                schedule.OrZero("8") != tips || schedule.OrZero("20") != overtime ||
                schedule.Values.Values.Any(v => v != decimal.Truncate(v))) throw Invalid();

            var values = extra["S1A"] = new(schedule.Values);
            if (tips > 0)
            {
                values["4a"] = source == "single" ? tips : 0;
                values["4b"] = values["5"] = 0;
                values["4c"] = tips;
                // The calculation floors excess at zero. Print the subtraction
                // and omit the two skipped rows when there is no excess.
                values["12"] = income - values["11"];
                if (values["12"] <= 0) { values.Remove("13"); values.Remove("14"); }
            }
            if (overtime > 0)
            {
                values["14a"] = overtime;
                values["14b"] = 0;
                values["24"] = income - values["23"];
                if (values["24"] <= 0) { values.Remove("25"); values.Remove("26"); }
            }
            return checked((int)values["44"]);
        }
    }
}
