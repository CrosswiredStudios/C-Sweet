using System.Globalization;
using CSweet.TaxEngine.Calculations;
using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    private static readonly InterestRules BankRules = new((int)Limits.BankScheduleBThreshold,
        (int)Limits.BankPayerRows, (int)Limits.BankEicInvestmentLimit, (int)Limits.BankMinimumWages);

    private sealed record BankEvidence(InterestPayer[] Payers, InterestResult Totals)
    {
        internal static BankEvidence? Read(string header, bool business)
        {
            var rows = header.Split('\n').Where(s => s.StartsWith("CA-INT/", StringComparison.Ordinal)).ToArray();
            if (rows.Length == 0) return null;
            const string prefix = "CA-INT/1 ";
            if (business || rows.Length != 1 || !rows[0].StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
            var parts = rows[0][prefix.Length..].Split(' ');
            if (parts.Length > BankRules.PayerRows) throw Invalid();
            static decimal Money(string s) =>
                s.Length <= 11 && decimal.TryParse(s, NumberStyles.AllowDecimalPoint, Invariant, out var n)
                && n.ToString("0.00", Invariant) == s ? n : throw Invalid();
            var list = parts.Select(pair => pair.Split(',') is [var gross, var tax]
                ? new InterestPayer(Money(gross), Money(tax)) : throw Invalid()).ToArray();
            return new(list, BankInterest.Calculate(BankRules, list));
        }

        internal void AddSchedule(Dictionary<string, Dictionary<string, decimal>> extra)
        {
            if (!Totals.NeedsScheduleB) return;
            var b = extra["B"] = new() { ["2"] = Totals.Line2b, ["3"] = 0, ["4"] = Totals.Line2b };
            for (int i = 0; i < Payers.Length; i++)
                b["amount" + i.ToString(Invariant)] = Round(Payers[i].Taxable, 0);
        }
    }
}
