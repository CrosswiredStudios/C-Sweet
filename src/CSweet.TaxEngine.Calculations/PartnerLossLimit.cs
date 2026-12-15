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
