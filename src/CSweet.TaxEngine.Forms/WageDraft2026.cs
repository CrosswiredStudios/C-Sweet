using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Layout = CSweet.TaxEngine.Forms.WageLayout2026;

namespace CSweet.TaxEngine.Forms;

// This code runs in the browser. Neither the draft nor any personal inputs are
// sent to a PDF service. Resources are rebuilt by scripts/build-wage-draft.py.
public sealed class WageDraft2026
{
    public sealed record Statement(decimal Wages, decimal Withheld);
    public const int Year = Layout.Year;
    public const int MaximumStatements = Layout.MaximumStatements;
    public const int MinimumWages = Layout.MinimumWages;
    public const int TaxableLimit = Layout.TableLimit;
    private static readonly Lazy<byte[]> Table = new(() => Read("TaxTable2026.bin", Layout.TableHash));
    public readonly record struct Allocation(int Refund, int Applied);
    public string Filing { get; }
    public int Wages { get; }
    public int Withholding { get; }
    public int Standard { get; }
    public int Taxable => Wages - Standard;
    public int Tax { get; }
    public int Estimates { get; }
    public int TotalPayments => Withholding + Estimates;
    public int Difference => TotalPayments - Tax;
    public int Overpayment => Math.Max(0, Difference);
    public int Due => Math.Max(0, -Difference);

    private WageDraft2026(string filing, int wages, int withholding, int estimates)
    {
        Filing = filing;
        Wages = wages;
        Withholding = withholding;
        Estimates = estimates;
        Standard = filing == "single" ? TaxLimits2026.SingleStandard : TaxLimits2026.JointStandard;
        if (wages < MinimumWages || Taxable < Layout.TableFirst || Taxable >= TaxableLimit)
            throw new ArgumentException(FormattableString.Invariant($"This draft covers rounded wages of at least ${MinimumWages:N0} and taxable income below ${TaxableLimit:N0}. Use the full review for other cases."));
        // Publication 1040 (2026), pp. 3–13. The two unsigned 16-bit columns
        // in each $50 interval are single and married filing jointly.
        int offset = (Taxable - Layout.TableFirst) / Layout.TableWidth * 4 + (filing == "single" ? 0 : 2);
        Tax = BinaryPrimitives.ReadUInt16LittleEndian(Table.Value.AsSpan(offset, 2));
    }

    // Preserve the original W-2-only contract. Personal estimates and prior
    // applications are explicit local inputs, never decoded from the chat block.
    public static WageDraft2026 Calculate(string filing, IReadOnlyList<Statement> forms) =>
        Calculate(filing, forms, 0, 0);

    public static WageDraft2026 Calculate(string filing, IReadOnlyList<Statement> forms,
        decimal estimatedPayments, decimal appliedFromPriorYear)
    {
        static bool ValidPayment(decimal n) => n is >= 0 and < 1000000 && decimal.Round(n, 2) == n;
        if (!ValidPayment(estimatedPayments) || !ValidPayment(appliedFromPriorYear))
            throw new ArgumentException("Verify federal payments. Enter each amount below $1 million with at most two decimal places.");
        if (filing is not ("single" or "joint"))
            throw new ArgumentException("Select single or married filing jointly.");
        if (forms.Count is < 1 or > MaximumStatements)
            throw new ArgumentException($"Provide 1 to {MaximumStatements} separate W-2s.");
        foreach (var form in forms)
        {
            if (form.Wages <= 0 || form.Wages >= TaxableLimit + Math.Max(TaxLimits2026.SingleStandard, TaxLimits2026.JointStandard) || form.Withheld < 0 || form.Withheld > form.Wages ||
                decimal.Round(form.Wages, 2) != form.Wages || decimal.Round(form.Withheld, 2) != form.Withheld)
                throw new ArgumentException("Check each W-2. Use positive wages and nonnegative withholding up to wages, with at most two decimal places.");
        }
        static int Whole(decimal amount) => (int)decimal.Round(amount, 0, MidpointRounding.AwayFromZero);
        return new(filing, Whole(forms.Sum(x => x.Wages)), Whole(forms.Sum(x => x.Withheld)),
            Whole(estimatedPayments + appliedFromPriorYear));
    }

    // Accept an amount pair only. No free text or user-controlled PDF strings.
    public static Statement Parse(string wages, string withheld) =>
        new(Amount(wages, "W-2 box"), Amount(withheld, "W-2 box"));

    public static decimal ParsePayment(string input) => string.IsNullOrWhiteSpace(input) ? 0 : Amount(input, "payment");

    private static decimal Amount(string input, string label)
    {
        var parts = input.Trim().Split('.');
        if (parts.Length is < 1 or > 2 || parts[0].Length is < 1 or > 6 ||
            (parts.Length == 2 && parts[1].Length is not (1 or 2)) ||
            parts.Any(part => !part.All(char.IsAsciiDigit)))
            throw new ArgumentException($"Check each {label} amount. Enter dollars such as 1234.56. Use 0 for verified zero withholding.");
        return decimal.Parse(input.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    // null leaves both choices blank. Explicit zero requests the entire overpayment.
    public Allocation? Allocate(string applied)
    {
        if (string.IsNullOrWhiteSpace(applied)) return null;
        if (!int.TryParse(applied.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
            throw new ArgumentException("Enter whole dollars to apply, or leave the choice blank.");
        return Allocate(amount);
    }

    private Allocation Allocate(int amount)
    {
        if (Overpayment == 0 || amount < 0 || amount > Overpayment)
            throw new ArgumentException("Choose an amount from zero through the available overpayment.");
        return new(Overpayment - amount, amount);
    }

    public static (string Filing, Statement[] Rows) Import(string text)
    {
        const string error = "Copy only the complete 2026 worksheet block. Check the year, status and number of W-2s.";
        if (text.Length > 640) throw new ArgumentException(error);
        var lines = text.Trim().ReplaceLineEndings("\n").Split('\n');
        if (lines.Length is < 2 or > MaximumStatements + 1 ||
            lines[0].Split('|') is not ["W2-2026", var filing, var count] ||
            count != (lines.Length - 1).ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException(error);
        var forms = lines.Skip(1).Select(line => line.Split('|') is [var box1, var box2]
            ? Parse(box1, box2) : throw new ArgumentException(error)).ToArray();
        _ = Calculate(filing, forms);
        return (filing, forms);
    }

    private static byte[] Read(string name, string hash)
    {
        using var stream = typeof(WageDraft2026).Assembly.GetManifestResourceStream("Finance." + name)
            ?? throw new InvalidDataException("Missing draft resource.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash) throw new InvalidDataException("Unexpected draft resource.");
        return bytes;
    }

    public byte[] CreatePdf() => CreatePdf(null);

    public byte[] CreatePdf(int? applied)
    {
        Allocation? allocation = applied.HasValue ? Allocate(applied.Value) : null;
        var pdf = Read("WageForm2026.bin", Layout.FormHash);
        // The pinned review template has equal-width slots. Pad outside /V to
        // store the exact value and inside the monospaced appearance to align
        // it. No stream length or cross-reference offset may change.
        void Replace(string search, string replacement)
        {
            var pattern = Encoding.ASCII.GetBytes(search);
            int offset = pdf.AsSpan().IndexOf(pattern);
            if (offset < 0 || pdf.AsSpan(offset + pattern.Length).IndexOf(pattern) >= 0 ||
                replacement.Length != pattern.Length)
                throw new InvalidDataException("Unexpected draft field.");
            Encoding.ASCII.GetBytes(replacement.AsSpan(), pdf.AsSpan(offset, pattern.Length));
        }

        void Fill(int? value, IReadOnlyList<string> fields)
        {
            string number = value?.ToString(CultureInfo.InvariantCulture) ?? "";
            foreach (string line in fields)
            {
                string key = "CS26" + line.PadLeft(4, '0');
                Replace($"/V ({key})", $"/V ({number})".PadRight(13));
                Replace($"({key}) Tj", $"({number.PadLeft(8)}) Tj");
            }
        }

        foreach (string attribute in new[] { "/V /", "/AS /" })
        {
            Replace(attribute + "DraftSingle", attribute + (Filing == "single" ? "1" : "Off").PadRight(11));
            Replace(attribute + "DraftJoint", attribute + (Filing == "joint" ? "2" : "Off").PadRight(10));
        }
        Fill(Wages, Layout.Wages);
        Fill(Standard, Layout.Deduction);
        Fill(Taxable, Layout.Taxable);
        Fill(Tax, Layout.Tax);
        Fill(Withholding, Layout.Withholding);
        Fill(Estimates > 0 ? Estimates : null, Layout.Estimates);
        Fill(TotalPayments, Layout.Payments);
        Fill(Overpayment > 0 ? Overpayment : null, Layout.Overpayment);
        Fill(allocation?.Refund, Layout.Refund);
        Fill(allocation is { Applied: > 0 } choice ? choice.Applied : null, Layout.Applied);
        Fill(Due > 0 ? Due : null, Layout.Due);
        return pdf;
    }
}
