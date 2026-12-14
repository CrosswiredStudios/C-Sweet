namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    // Reconcile the original loss with outside basis before testing the
    // Schedule E deduction. A prior passive loss does not use basis twice.
    private sealed record PartnerBasis(int Loss, int Opening, int Added, int Withdrawn)
    {
        public int Admitted => Math.Min(Loss, Opening + Added - Withdrawn);
        public int Held => Loss - Admitted;
        public int Closing => Opening + Added - Withdrawn - Admitted;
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
            if (!row.StartsWith(start, StringComparison.Ordinal) ||
                row[start.Length..].Split(':') is not [var raw, var opening, var ca, var added, var withdrawn] ||
                opening != ca) throw Invalid();
            var basis = new PartnerBasis(Whole(raw), Whole(opening), Whole(added), Whole(withdrawn));
            if (basis.Loss == 0 || basis.Admitted < 0 || basis.Closing + basis.Admitted > 99999999) throw Invalid();
            result[i] = basis;
        }
        return result;
    }
}
