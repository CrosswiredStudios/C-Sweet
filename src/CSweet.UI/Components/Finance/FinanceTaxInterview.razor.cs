using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.Finance;

public partial class FinanceTaxInterview
{
    [Parameter, EditorRequired] public string Field { get; set; } = "";
    [Parameter] public bool Personal { get; set; }
    [Parameter] public int Year { get; set; }
    [Parameter] public EventCallback<string> Stage { get; set; }

    [Parameter] public decimal? Withholding { get; set; }

    internal static decimal? ReadWithholding(string field, string answer)
    {
        var jurisdiction = field switch { "payments" => "federal", "state CA paid" => "ca", _ => null };
        if (jurisdiction == null || ReadField("personal 2025", answer) != field) return null;
        const string marker = "W-2 payments only · ";
        var lines = answer.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n');
        if (lines[^2] != "" || lines.Count(line => line.StartsWith(marker, StringComparison.Ordinal)) != 1)
            return null;
        var prefix = $"{marker}payments only 2025 {jurisdiction} ";
        if (!lines[^3].StartsWith(prefix, StringComparison.Ordinal)) return null;
        var value = lines[^3][prefix.Length..];
        return Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]{0,7})\.[0-9]{2}\z") &&
            decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount : null;
    }

    private string WithholdingAnswer(decimal total) =>
        FormattableString.Invariant($"payments only {Year} {(Field == "payments" ? "federal" : "ca")} {total:0.00}");

    [Parameter] public int AgreementRows { get; set; }
    private const string SplitAction = @"\Aallocation confirm [a-p]{16}\z";

    // Older agents support only individual member entry.
    internal static int ReadAgreementRows(string answer)
    {
        if (!answer.Contains("allocation preview fullse qualified ", StringComparison.Ordinal)) return 0;
        var count = Regex.Match(answer, @"(?m)^Members 0/([2-9]|[12][0-9]|3[0-2]) · ");
        return count.Success ? int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    [Parameter] public string[] RentalAliases { get; set; } = [];
    private readonly string[] _rentalDecisions = ["", "", ""];
    private const string WagePattern = @"\Aconfirm (?:distinct )?w2 [a-p]{16}\z";
    private bool EditedWage => Personal && Year is 2025 or 2026 && Regex.IsMatch(Field, WagePattern);
    private const string QbiConfirmation = @"\Aqbi confirm (gross|rentals) [0-9a-f]{12}\z";

    internal static string[] RentalOptions(string answer)
    {
        const string label = "Rental choices · ";
        var lines = answer.ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith(label, StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1) return [];
        var names = lines[0][label.Length..].Split(' ');
        return names.Length is >= 1 and <= 3 && names.All(n => Regex.IsMatch(n, @"\A[a-z][a-z-]{0,19}\z")) &&
            names.SequenceEqual(names.Distinct().Order(StringComparer.Ordinal)) ? names : [];
    }
    private const string MemberPrefix = @"\Ak1 (?<company>[a-z][a-z-]{0,19}) (?<owner>primary|spouse) ";
    private const string MemberAlias = @"(?<member>[a-z][a-z-]{0,19})";
    private const string ImportPattern = MemberPrefix + "import " + MemberAlias + @" [a-p]{16}\z";
    private const string PreviewPattern = MemberPrefix + "preview " + MemberAlias + @"\z";
    private bool ImportMember => Personal && Year == 2025 && Regex.IsMatch(Field, ImportPattern);
    private bool PreviewMember => Personal && Year == 2025 && Regex.IsMatch(Field, PreviewPattern);

    // Replies are untrusted. The final line selects a known local control.
    // Never turn prose or an unknown field into an executable command.
    internal static string? ReadField(string title, string answer)
    {
        const string marker = "Next field · ";
        var lines = answer.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n');
        if (lines.Length < 7 || lines[0] != "# Tax interview · " + title ||
            !lines[^1].StartsWith(marker, StringComparison.Ordinal) ||
            lines.Count(l => l.StartsWith(marker, StringComparison.Ordinal)) != 1) return null;
        var field = lines[^1][marker.Length..];
        if (field.Length > 80) return null;
        if (field.StartsWith("confirm w2 ", StringComparison.Ordinal) || field.StartsWith("confirm distinct w2 ", StringComparison.Ordinal))
        {
            if (title is not ("personal 2025" or "personal 2026") || !Regex.IsMatch(field, WagePattern)) return null;
            string year = title[^4..];
            return lines.Count(l => l.StartsWith("Proposal only. ", StringComparison.Ordinal)) == 1 &&
                lines.Any(l => l.Contains($"{year} W-2 · box 1 ", StringComparison.Ordinal)) &&
                lines.Count(l => l.Contains($"Use “{field}” to accept.", StringComparison.Ordinal)) == 1 ? field : null;
        }
        if (field.StartsWith("allocation ", StringComparison.Ordinal))
        {
            if (!Regex.IsMatch(title, @"\Abusiness 2025(?: [a-z][a-z-]{0,19})?\z")) return null;
            if (field == "allocation cancel") return field;
            if (!Regex.IsMatch(field, SplitAction) ||
                lines[^3] != $"After checking the agreement and books, use “{field}” or “allocation cancel”.") return null;
            var members = Regex.Match(lines[2], @"\AMembers 0/([2-9]|[12][0-9]|3[0-2]) · ");
            if (!members.Success) return null;
            var count = int.Parse(members.Groups[1].Value, CultureInfo.InvariantCulture);
            if (lines.Length != 9 + 2 * count ||
                !lines[4].StartsWith($"Fixed agreement preview · {count} members · Form 1065 line 23 ", StringComparison.Ordinal) ||
                !lines[5].StartsWith("Line 10 services ", StringComparison.Ordinal)) return null;
            var aliases = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                var row = Regex.Match(lines[6 + 2 * i], @"\A- ([a-z][a-z-]{0,19}) · [0-9.]+% · box 1 .+ · services 4a/4c .+ · 14A .+ · 14C .+\z");
                if (!row.Success || !aliases.Add(row.Groups[1].Value) ||
                    !lines[7 + 2 * i].StartsWith("  Capital ", StringComparison.Ordinal)) return null;
            }
            return field;
        }
        if (field == "w2 replace")
            return title is "personal 2025" or "personal 2026" && lines[2] == "### Confirmed wage statements" &&
                lines[3].StartsWith("W-2 1 · ", StringComparison.Ordinal) ? field : null;
        if (field.StartsWith("k1 ", StringComparison.Ordinal) && field.Split(' ').ElementAtOrDefault(3) is "preview" or "import")
        {
            if (title != "personal 2025") return null;
            if (Regex.IsMatch(field, PreviewPattern)) return field;
            var match = Regex.Match(field, ImportPattern);
            if (!match.Success) return null;
            var g = match.Groups;
            var header = $"Preview only · 2025 · LLC {g["company"].Value} · member {g["member"].Value} → {g["owner"].Value}";
            return lines[2] == header && lines.Contains($"Send “{field}” to import or “k1 cancel” to discard.") ? field : null;
        }
        if (field.EndsWith(" linked", StringComparison.Ordinal) && field.StartsWith("k1 ", StringComparison.Ordinal) &&
            (title != "personal 2025" || !Regex.IsMatch(field, MemberPrefix + @"confirm( services)? linked\z"))) return null;
        if (field.Length is < 1 or > 64 || !Regex.IsMatch(field, @"\A[a-zA-Z0-9]+(?: [a-zA-Z0-9-]+)*\z")) return null;
        bool personal = title.StartsWith("personal ", StringComparison.Ordinal);
        if (!personal && (field is "jobs" or "properties" or "k1s" or "confirm w2" or "distinct w2" or "upload" or
            "add rental" or "add k1" or "bankinterest" or "schedulea" or "qbi" or "qbi confirm" or "family" or "family confirm" or "eic" or "payments" or "niit" or "medicare" ||
            field.StartsWith("rental ") || field.StartsWith("k1 "))) return null;
        if ((personal || !title.StartsWith("business 2025", StringComparison.Ordinal)) && field is "partner terms" or "partner capital" or "partner se" or "partner statement" or "partner closing" or "balance") return null;
        if (field == "state CA annualtax" && !title.StartsWith("business 2025", StringComparison.Ordinal)) return null;
        if (personal && field is "add partner" or "partner" or "members" or "entity" or "deductions") return null;
        if (field.StartsWith("qbi confirm ", StringComparison.Ordinal) &&
            (title != "personal 2025" || !Regex.IsMatch(field, QbiConfirmation) ||
                !lines.Any(line => line.StartsWith("Form 8995 · ", StringComparison.Ordinal) &&
                    line.EndsWith($"before “{field}”.", StringComparison.Ordinal)))) return null;
        if (field.StartsWith("passive ", StringComparison.Ordinal) && (title != "personal 2025" ||
            !Regex.IsMatch(field, @"\Apassive (manual|confirm [0-9a-f]{12})\z"))) return null;
        if (field is "workpay" or "bankinterest" or "schedulea" or "qbi" or "qbi linked" or "qbi allocate" or "qbi confirm" or "prior review" && title != "personal 2025") return null;
        return field;
    }

    private readonly string[] _businesses = ["", "", "", "", ""];
    private string _loss = "";
    private string _value = "", _second = "", _third = "";
    private readonly HashSet<string> _topics = [];
    private static readonly string[] Filing = ["single", "joint", "separate", "head of household", "surviving spouse"];
    private static readonly string[] Treatment = ["passive", "nonpassive"];
    private string[] Topics => Personal
        ? ["children", "education", "retirement", "health", "charity", "senior", "tips", "overtime", "vehicle", "investments", "dependent", "blind", "none"]
        : ["vehicle", "office", "assets", "payroll", "owners", "none"];

    private void Toggle(string topic, object? selected)
    {
        if (selected is not true) { _topics.Remove(topic); return; }
        if (topic == "none") _topics.Clear();
        else _topics.Remove("none");
        _topics.Add(topic);
    }

    private bool K1(string suffix) => Regex.IsMatch(Field, @"\Ak1 [a-z][a-z-]{0,19} (primary|spouse) " + suffix + @"\z");
    private bool Rental(string suffix) => Regex.IsMatch(Field, @"\A(rental|trade) [a-z][a-z-]{0,19} " + suffix + @"\z");
    private string? Worksheet => Field switch
    {
        "add k1" => "k1",
        "partner" or "add partner" => "partner",
        "partner se" => "payroll",
        "partner statement" => "statement",
        "partner closing" => "closing",
        "balance" => "balance",
        "partner terms" => "terms",
        "partner capital" => "capital",
        "payments" or "medicare" or "niit" or "family" or "deductions" => Field,
        _ => null
    };

    private string[] Options => Field switch
    {
        "filing" => Filing,
        "entity" => ["sole proprietor", "partnership", "s corp", "c corp"],
        "state CA activity" when !Personal => ["llc", "partnership", "special"],
        "eic" => ["none", "eligible 0", "eligible 1", "eligible 2", "eligible 3"],
        _ when Regex.IsMatch(Field, @"\Astate [A-Z]{2}\z") => Personal
            ? ["resident", "nonresident", "part-year", "review", "exempt"] : ["nexus", "review", "exempt"],
        _ => []
    };

    private (string Label, int Lower, int Upper)? Count => Field switch
    {
        "jobs" => ("W-2 statements", 0, 16),
        "properties" => ("Direct rentals", 0, 8),
        "k1s" => ("K-1 forms received", 0, 24),
        "members" => ("Members receiving K-1s", 2, 32),
        "aged" or "blindcount" or "enhanced" => ("Taxpayers", 0, 2),
        _ when Rental("(rented|personal)") => ("Days", 0, 365),
        _ => null
    };

    private bool AmountField => AnnualTax || Field is "wages" or "interest" or "other" or "profit" or "sswages" or "spousewages" or
        "adjustments" or "itemized" or "extra" or "magiadds" or "tips" or "overtime" or "carinterest" or "cashgifts" or
        "credits" or "paid" or "family earned" or "family limit" or "receipts" or "returns" or "cogs" or "expenses" or
        "depreciation" or "guaranteed" or "additions" or "reductions" or "actual" or "miles1" or "miles2" ||
        Rental("(rent|interest|repairs|expenses|improvements|depreciation|allowed|receipts|returns|cogs|other)") ||
        Regex.IsMatch(Field, @"\Astate [A-Z]{2} (base|tax|paid|revenue|entire|prior|agi)\z");

    private bool AnnualTax => !Personal && Year == 2025 && Field == "state CA annualtax";
    private bool WholeAmount => Regex.IsMatch(_value, @"\A[0-9]{1,8}\z");
    private string? MemberAnnual => Personal && Year == 2025 && (K1("confirm") || K1("confirm services"))
        ? Field[..Field.IndexOf(" confirm", StringComparison.Ordinal)] + " caannual " + _value : null;

    private string? Confirmation => Field switch
    {
        "records" => "records checked",
        "distinct w2" => "confirm distinct w2",
        _ when EditedWage => Field,
        "confirm w2" or "family confirm" or "qbi confirm" => Field,
        _ when Personal && Year == 2025 && Regex.IsMatch(Field, QbiConfirmation) => Field,
        _ when Year == 2025 && Personal && Regex.IsMatch(Field, @"\Apassive (manual|confirm [0-9a-f]{12})\z") => Field,
        _ when Year == 2025 && Personal && K1("confirm( services)? linked") => Field[..^" linked".Length],
        _ when Year == 2025 && Personal && K1("confirm services") => Field,
        _ when K1("confirm") || Rental("confirm") => Field,
        _ => null
    };

    private static bool Money(string value) => Regex.IsMatch(value, @"\A[0-9]{1,8}(?:\.[0-9]{1,2})?\z");
    private string? Answer()
    {
        if (Field is "qbi" or "qbi linked" or "qbi allocate")
        {
            if (_value is "none" or "external") return "qbi " + _value;
            if (_value == "rentals" && Personal && Year == 2025 && RentalAliases.Length is >= 1 and <= 3)
            {
                var choices = _rentalDecisions.Take(RentalAliases.Length).ToArray();
                if (!Regex.IsMatch(_loss, @"\A[0-9]{1,8}\z") || !choices.Contains("162") ||
                    choices.Any(c => c is not ("162" or "no"))) return null;
                return $"qbi rentals {_loss} " + string.Join(' ', RentalAliases.Select((name, i) => name + ":" + choices[i]));
            }
            if (_value == "linked" && Field is "qbi linked" or "qbi allocate" && Personal && Year == 2025)
                return Regex.IsMatch(_loss, @"\A[0-9]{1,8}\z") ? Field + " " + _loss : null;
            if (_value != "simplified" || !Money(_loss)) return null;
            int entered = _businesses.TakeWhile(x => x.Length > 0).Count();
            if (entered == 0 || _businesses.Skip(entered).Any(x => x.Length != 0) ||
                _businesses.Take(entered).Any(x => !Money(x.StartsWith('-') ? x[1..] : x))) return null;
            return $"qbi simplified {_loss} " + string.Join(" ", _businesses.Take(entered));
        }
        if (Options.Contains(_value)) return $"{Field} {_value}";
        if (Count is { } count && int.TryParse(_value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n >= count.Lower && n <= count.Upper) return $"{Field} {n}";
        if (Field == "review" && _topics.Count > 0) return "review " + string.Join(" ", Topics.Where(_topics.Contains));
        if (Field == "states" && Regex.IsMatch(_value.Trim(), @"\A(none|[A-Za-z]{2}(?:[ ,]+[A-Za-z]{2})*)\z"))
            return "states " + _value.Trim().ToUpperInvariant();
        if (Field == "add rental" && Regex.IsMatch(_value, @"\A[a-zA-Z][a-zA-Z-]{0,19}\z"))
            return "rental " + _value.ToLowerInvariant();
        if (K1("treatment") && Treatment.Contains(_value) && Treatment.Contains(_second))
            return $"{Field} {_value} {_second}";
        if (K1("losses") && Money(_value) && Money(_second)) return $"{Field} {_value} {_second}";
        if (Field == "family payroll" && Money(_value) && Money(_second) && Money(_third))
            return $"family payroll {_value} {_second} {_third}";
        if (AmountField && (AnnualTax ? WholeAmount : Money(_value))) return $"{Field} {_value}";
        return null;
    }

    private Task Review() => Answer() is { } command ? Stage.InvokeAsync(command) : Task.CompletedTask;
}
