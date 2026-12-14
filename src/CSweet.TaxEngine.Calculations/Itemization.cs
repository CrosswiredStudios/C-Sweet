// Canonical source in CSweet.TaxEngine. See scripts/sync-calculations.py.
namespace CSweet.TaxEngine.Calculations;

public sealed record ItemizationRules(decimal MedicalFloor, decimal SaltLimit, decimal SaltPhaseoutStarts,
    decimal CashGiftLimit, decimal CaliforniaCashGiftLimit, decimal CaliforniaMiscFloor)
{
    public bool Valid => MedicalFloor is > 0 and < 1 && SaltLimit is > 0 and <= 99999999 &&
        SaltLimit == decimal.Truncate(SaltLimit) && SaltPhaseoutStarts >= SaltLimit &&
        CashGiftLimit is > 0 and <= 1 && CaliforniaCashGiftLimit is > 0 and <= 1 &&
        CaliforniaMiscFloor is > 0 and < 1;
}

// Personal amounts only. State withholding from the W-2s is a separate, derived input.
// Mortgage interest means only fully deductible acquisition interest from Form 1098.
public sealed record ItemizedExpenses(decimal Medical, decimal OtherStateIncomeTax, decimal RealEstateTax,
    decimal PersonalPropertyTax, decimal MortgageInterest, decimal CashGifts, decimal TaxPreparationFees = 0)
{
    public decimal[] ToAmounts() =>
        [Medical, OtherStateIncomeTax, RealEstateTax, PersonalPropertyTax, MortgageInterest, CashGifts, TaxPreparationFees];
}

public sealed record ItemizationResult(decimal MedicalThreshold, decimal AllowedMedical, decimal StateIncomeTax,
    decimal TotalLocalTaxes, decimal FederalLocalTaxes, decimal FederalTotal, decimal CaliforniaBeforeMisc,
    decimal CaliforniaMiscThreshold, decimal CaliforniaMiscAllowed)
{
    public decimal CaliforniaTotal => CaliforniaBeforeMisc + CaliforniaMiscAllowed;
    public decimal CaliforniaAddition => TotalLocalTaxes - FederalLocalTaxes;
    public decimal CaliforniaSubtraction => StateIncomeTax;
}

public static class Itemization
{
    public static ItemizationResult Calculate(ItemizationRules rules, ItemizedExpenses costs, decimal agi,
        decimal stateWithheld, decimal californiaLimit)
    {
        static bool Whole(decimal n) => n is >= 0 and <= 99999999 && decimal.Truncate(n) == n;
        if (!rules.Valid || !Whole(agi) || agi <= 0 || !Whole(stateWithheld) ||
            !costs.ToAmounts().All(Whole)) throw new InvalidDataException("Check the reviewed whole-dollar inputs.");
        if (agi > rules.SaltPhaseoutStarts || agi > californiaLimit)
            throw new InvalidDataException("Review federal SALT and California deduction limitations separately.");
        if (costs.CashGifts > agi * Math.Min(rules.CashGiftLimit, rules.CaliforniaCashGiftLimit))
            throw new InvalidDataException("Review contribution limits and carryovers separately.");
        var floor = decimal.Round(agi * rules.MedicalFloor, 0, MidpointRounding.AwayFromZero);
        var medical = Math.Max(0, costs.Medical - floor);
        var incomeTax = stateWithheld + costs.OtherStateIncomeTax;
        var taxes = incomeTax + costs.RealEstateTax + costs.PersonalPropertyTax;
        var capped = Math.Min(taxes, rules.SaltLimit);
        var federal = medical + capped + costs.MortgageInterest + costs.CashGifts;
        var california = federal - incomeTax + (taxes - capped);
        var miscThreshold = decimal.Round(agi * rules.CaliforniaMiscFloor, 0, MidpointRounding.AwayFromZero);
        var allowedFees = Math.Max(0, costs.TaxPreparationFees - miscThreshold);
        if (!Whole(taxes) || !Whole(federal) || !Whole(california + allowedFees) ||
            Math.Max(federal, california + allowedFees) > agi)
            throw new InvalidDataException("Check deductions exceeding income and any carryovers separately.");
        return new(floor, medical, incomeTax, taxes, capped, federal, california, miscThreshold, allowedFees);
    }
}
