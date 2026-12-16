using CSweet.TaxEngine.Calculations;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // Reconcile the original loss with outside basis before testing the
    // Schedule E deduction. A prior passive loss does not use basis twice.
    private sealed record PartnerBasis(int Loss, int Opening, int Added, int Withdrawn, int StateOpening,
        PartnerLossLimit Federal, PartnerLossAdjustment Adjustment, bool Nonpassive)
    {
        public PartnerLossLimit California => Adjustment.Limit;
        public decimal Annual => Adjustment.ExpenseApplied + Adjustment.ExpenseExcess;
        public decimal Admitted => Federal.Admitted;
        public decimal Held => Federal.Held;
        public decimal Closing => Federal.Closing;
        public bool Separate => Opening != StateOpening || Annual != 0;
    }

    private static PartnerBasis?[] ReadBasis(string[] rows, string[] owners, int[] annual)
    {
        var result = new PartnerBasis?[owners.Length];
        if (rows.Length == 0) return result;
        if (rows.Length != owners.Length) throw Invalid();
        foreach (var (i, row) in rows.Index())
        {
            if (row == "0") continue;
            string start = owners[i] + ":";
            if (!row.StartsWith(start, StringComparison.Ordinal)) throw Invalid();
            bool active = row.EndsWith(":active", StringComparison.Ordinal);
            var fields = row[start.Length..(active ? ^7 : ^0)].Split(':').Select(Whole).ToArray();
            if (fields is not [var loss, var opening, var ca, var added, var withdrawn, ..]) throw Invalid();
            PartnerLossLimit Limit(int amount) =>
                PartnerLossLimit.Calculate(loss, amount, added, withdrawn) is { Available: <= 99999999 } limit
                    ? limit : throw Invalid();
            int expense = annual.ElementAtOrDefault(i);
            if (ca + (long)added - withdrawn > 99999999 ||
                PartnerLossAdjustment.Calculate(loss, ca, added, withdrawn, expense) is not { } adjustment)
                throw Invalid();
            var basis = new PartnerBasis(loss, opening, added, withdrawn, ca, Limit(opening), adjustment, active);
            if (active && (basis.Held != 0 || ca + (long)added - withdrawn < loss)) throw Invalid();
            // Reject legacy rows with unequal openings. Each state result must
            // reconcile with both the cash ledger and the reviewed loss pool.
            if (basis.Separate ? fields.Length != (expense > 0 ? 10 : 8) || fields[5] != basis.California.Admitted ||
                fields[6] != basis.California.Held || fields[7] != basis.California.Closing :
                fields.Length != 5) throw Invalid();
            if (expense > 0 && (fields[8] != expense || fields[9] != adjustment.ExpenseExcess)) throw Invalid();
            result[i] = basis;
        }
        return result;
    }
}
