using CSweet.TaxEngine.Calculations;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // Reconcile the original loss with outside basis before testing the
    // Schedule E deduction. A prior passive loss does not use basis twice.
    private sealed record PartnerBasis(int Loss, int Opening, int Added, int Withdrawn, int StateOpening,
        PartnerLossLimit Federal, PartnerLossLimit California)
    {
        public decimal Admitted => Federal.Admitted;
        public decimal Held => Federal.Held;
        public decimal Closing => Federal.Closing;
        public bool Separate => Opening != StateOpening;
    }

    private static PartnerBasis?[] ReadBasis(string[] rows, string[] owners)
    {
        var result = new PartnerBasis?[owners.Length];
        if (rows.Length == 0) return result;
        if (rows.Length != owners.Length) throw Invalid();
        foreach (var (i, row) in rows.Index())
        {
            if (row == "0") continue;
            string start = owners[i] + ":";
            if (!row.StartsWith(start, StringComparison.Ordinal)) throw Invalid();
            var fields = row[start.Length..].Split(':').Select(Whole).ToArray();
            if (fields is not [var loss, var opening, var ca, var added, var withdrawn, ..]) throw Invalid();
            PartnerLossLimit Limit(int amount) =>
                PartnerLossLimit.Calculate(loss, amount, added, withdrawn) is { Available: <= 99999999 } limit
                    ? limit : throw Invalid();
            var basis = new PartnerBasis(loss, opening, added, withdrawn, ca, Limit(opening), Limit(ca));
            // Reject legacy rows with unequal openings. Each state result must
            // reconcile with both the cash ledger and the reviewed loss pool.
            if (basis.Separate ? fields.Length != 8 || fields[5] != basis.California.Admitted ||
                fields[6] != basis.California.Held || fields[7] != basis.California.Closing :
                fields.Length != 5) throw Invalid();
            result[i] = basis;
        }
        return result;
    }
}
