using System.Globalization;
using CSweet.TaxEngine.Calculations;
using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    private static ItemizedExpenses? ReadItemization(string header, bool business)
    {
        var rows = header.Split('\n').Where(line => line.StartsWith("CA-A/", StringComparison.Ordinal)).ToArray();
        if (rows.Length == 0) return null;
        if (business || rows.Length != 1 || !rows[0].StartsWith("CA-A/1 ", StringComparison.Ordinal)) throw Invalid();
        var numbers = rows[0][7..].Split(',');
        if (numbers.Length != 7) throw Invalid();
        static int Read(string value) =>
            value.Length <= 8 && int.TryParse(value, NumberStyles.None, Invariant, out var n) &&
            value == n.ToString(Invariant) ? n : throw Invalid();
        return new(Read(numbers[0]), Read(numbers[1]), Read(numbers[2]), Read(numbers[3]), Read(numbers[4]), Read(numbers[5]), Read(numbers[6]));
    }

    private static (int Federal, int California) DeductionLines(ItemizedExpenses? costs, bool joint,
        int wage, int interest, decimal withheld, int schedule, int half, Dictionary<string, Dictionary<string, decimal>> forms)
    {
        int federal = joint ? Limits.JointStandard : Limits.SingleStandard;
        int state = (int)(joint ? Limits.CaHousehold : Limits.CaSingle);
        if (costs == null) return (federal, state);
        var agi = wage + interest + schedule - half;
        var rules = new ItemizationRules(Limits.ItemizedMedicalFloor, Limits.ItemizedSaltLimit,
            Limits.ItemizedSaltPhaseoutStarts, Limits.ItemizedCashGiftLimit, Limits.ItemizedCaliforniaCashGiftLimit,
            Limits.ItemizedCaliforniaMiscFloor);
        var result = Itemization.Calculate(rules, costs, agi, Round(withheld, 0),
            joint ? Limits.CaJointLimit : Limits.CaSingleLimit);
        if (result.FederalTotal <= federal && result.CaliforniaTotal <= state) return (federal, state);

        // California may require a completed copy of Schedule A even when the
        // taxpayer takes the federal standard deduction.
        var a = forms["A"] = new()
        {
            ["1"] = costs.Medical, ["2"] = agi, ["3"] = result.MedicalThreshold, ["4"] = result.AllowedMedical,
            ["5a"] = result.StateIncomeTax, ["5b"] = costs.RealEstateTax, ["5c"] = costs.PersonalPropertyTax,
            ["5d"] = result.TotalLocalTaxes, ["5e"] = result.FederalLocalTaxes, ["7"] = result.FederalLocalTaxes,
            ["8a"] = costs.MortgageInterest, ["8e"] = costs.MortgageInterest, ["10"] = costs.MortgageInterest,
            ["11"] = costs.CashGifts, ["14"] = costs.CashGifts, ["17"] = result.FederalTotal
        };
        if (result.CaliforniaTotal > state)
        {
            var ca = forms["CAAdj"] = new(a)
            {
                ["I1a"] = wage, ["I1z"] = wage, ["I10"] = wage + interest + schedule, ["I26"] = half, ["I27"] = agi,
                ["5aB"] = result.CaliforniaSubtraction, ["5eB"] = result.CaliforniaSubtraction,
                ["7B"] = result.CaliforniaSubtraction, ["17B"] = result.CaliforniaSubtraction,
                ["5eC"] = result.CaliforniaAddition, ["7C"] = result.CaliforniaAddition, ["17C"] = result.CaliforniaAddition,
                ["18"] = result.CaliforniaBeforeMisc, ["20"] = costs.TaxPreparationFees,
                ["22"] = costs.TaxPreparationFees, ["23"] = agi, ["24"] = result.CaliforniaMiscThreshold,
                ["25"] = result.CaliforniaMiscAllowed, ["26"] = result.CaliforniaTotal,
                ["28"] = result.CaliforniaTotal, ["29"] = result.CaliforniaTotal, ["30"] = result.CaliforniaTotal
            };
            if (interest != 0) ca["I2b"] = interest;
            if (forms.ContainsKey("E")) ca["I5"] = schedule;
            if (half != 0) ca["I15"] = half;
        }
        return (Math.Max(federal, (int)result.FederalTotal), Math.Max(state, (int)result.CaliforniaTotal));
    }
}
