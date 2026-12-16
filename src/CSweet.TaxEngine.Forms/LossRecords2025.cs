using CSweet.TaxEngine.Calculations;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    // These records belong to the filer. Keep original activity and recipient
    // keys, never private names, addresses, IDs or bank instructions.
    private sealed record LossRecord(string Activity, string Alias, string Recipient, string Jurisdiction,
        decimal? OriginalBox1Loss, decimal? OpeningBasis, decimal? Contributed, decimal? Distributed,
        decimal? ClosingBasis, decimal? BasisSuspended, decimal CurrentIncome, decimal CurrentLoss,
        decimal OpeningPassive, decimal PassiveAllowed, decimal PassiveSuspended, decimal? AnnualTax, decimal? ExpenseExcess, decimal? NonpassiveAllowed = null);

    private static void RecordLosses(ActivityOrder order, List<PassiveActivity> federal,
        List<PassiveActivity> california, PassiveResult? us, PassiveResult? ca)
    {
        foreach (var (index, basis) in order.Basis.Index())
        {
            if (basis is not { Nonpassive: true }) continue;
            var owner = order.Owners[index].Split(':');
            AddDirect("US", basis.Opening, basis.Federal, 0, null);
            AddDirect("CA", basis.StateOpening, basis.California, basis.Adjustment.Income,
                basis.Annual > 0 ? basis.Annual : null);

            void AddDirect(string jurisdiction, int opening, PartnerLossLimit limit, decimal income, decimal? expense)
            {
                if (limit.Held != 0 || income - limit.Admitted != (expense ?? 0) - basis.Loss) throw Invalid();
                order.LossRecords.Add(new("Partnership", owner[0], owner[1], jurisdiction, basis.Loss,
                    opening, basis.Added, basis.Withdrawn, limit.Closing, 0, income, limit.Admitted,
                    0, 0, 0, expense, expense == null ? null : basis.Adjustment.ExpenseExcess, limit.Admitted));
            }
        }
        foreach (var (i, row) in federal.Index())
        {
            var state = california[i];
            int index = row.ScheduleIndex;
            var basis = row.Rental ? null : order.Basis[index - order.Properties.Length];
            if (basis == null && row.Gross == 0 && state.Gross == 0) continue;
            string[] source = row.Rental ? [order.Properties[index], ""] :
                order.Owners[index - order.Properties.Length].Split(':');
            Add("US", row, us, basis?.Federal, basis?.Opening);
            Add("CA", state, ca, basis?.California, basis?.StateOpening);

            void Add(string jurisdiction, PassiveActivity activity, PassiveResult? review,
                PartnerLossLimit? limit, int? opening)
            {
                var outcome = review?.Allocations[i];
                var allowed = outcome?.Allowed ?? 0;
                var held = outcome?.Suspended ?? 0;
                if (activity.Gross != allowed + held || limit != null && limit.Value.Admitted != activity.Expense)
                    throw Invalid();
                order.LossRecords.Add(new(row.Rental ? "Rental" : "Partnership", source[0], source[1], jurisdiction,
                    basis?.Loss, opening, basis?.Added, basis?.Withdrawn, limit?.Closing, limit?.Held,
                    activity.Profit, activity.Expense, activity.Prior, allowed, held,
                    jurisdiction == "CA" && basis?.Annual > 0 ? basis.Annual : null,
                    jurisdiction == "CA" && basis?.Annual > 0 ? basis.Adjustment.ExpenseExcess : null));
            }
        }
    }
}
