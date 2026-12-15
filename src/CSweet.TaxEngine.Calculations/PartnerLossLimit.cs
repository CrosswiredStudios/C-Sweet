namespace CSweet.TaxEngine.Calculations;

/// <summary>One continuing partnership interest in one jurisdiction. All cash contributions
/// precede distributions. No liabilities, prior basis losses, or other adjustments.
/// Inputs exclude prior passive losses, which already consumed basis.</summary>
public readonly record struct PartnerLossLimit(decimal Available, decimal Admitted, decimal Held, decimal Closing)
{
    public static PartnerLossLimit? Calculate(decimal loss, decimal opening, decimal contributed, decimal distributed)
    {
        if (loss <= 0 || opening < 0 || contributed < 0 || distributed < 0 ||
            opening > decimal.MaxValue - contributed) return null;
        decimal available = opening + contributed - distributed;
        // An excess cash distribution needs a separate gain computation.
        if (available < 0) return null;
        decimal admitted = Math.Min(loss, available);
        return new(available, admitted, loss - admitted, available - admitted);
    }
}

/// <summary>Reclassify one expense included in a box 1 loss as nondeductible.
/// Positive income increases outside basis. After cash movements, consume
/// basis for the nondeductible expense before admitting any ordinary loss.
/// Track the line 12 excess separately from loss and passive carryovers.</summary>
public readonly record struct PartnerLossAdjustment(decimal Income, decimal ExpenseApplied,
    decimal ExpenseExcess, PartnerLossLimit Limit)
{
    public static PartnerLossAdjustment? Calculate(decimal loss, decimal opening, decimal contributed,
        decimal distributed, decimal addback)
    {
        if (addback < 0 || PartnerLossLimit.Calculate(loss, opening, contributed, distributed) is not { } basis)
            return null;
        if (addback == 0) return new(0, 0, 0, basis);

        decimal income = Math.Max(0, addback - loss);
        if (income > decimal.MaxValue - basis.Available) return null;
        decimal beforeExpense = basis.Available + income;
        decimal applied = Math.Min(beforeExpense, addback);
        decimal available = beforeExpense - applied;
        decimal adjustedLoss = Math.Max(0, loss - addback);
        decimal admitted = Math.Min(available, adjustedLoss);
        return new(income, applied, addback - applied,
            new(available, admitted, adjustedLoss - admitted, available - admitted));
    }
}
