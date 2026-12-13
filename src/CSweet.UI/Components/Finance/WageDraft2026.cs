using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CSweet.UI.Components.Finance;

// This code runs in the browser. Neither the draft nor any personal inputs are
// sent to a PDF service. Resources are rebuilt by scripts/build-wage-draft.py.
public sealed class WageDraft2026
{
    public sealed record Statement(decimal Wages, decimal Withheld);
    private const int Limit = 20;
    private static readonly Lazy<byte[]> Table = new(() => Read("TaxTable2026.bin",
        "DAE37EB285B91A59775FC67A3A7CF63123D6A08FD49D537D7325751AAE4299A5"));
    public string Filing { get; }
    public int Wages { get; }
    public int Withholding { get; }
    public int Standard { get; }
    public int Taxable => Wages - Standard;
    public int Tax { get; }
    public int Difference => Withholding - Tax;

    private WageDraft2026(string filing, int wages, int withholding)
    {
        Filing = filing;
        Wages = wages;
        Withholding = withholding;
        Standard = filing == "single" ? TaxLimits2026.SingleStandard : TaxLimits2026.JointStandard;
        if (wages < 40000 || Taxable >= 100000)
            throw new ArgumentException("This draft covers rounded wages of at least $40,000 and taxable income below $100,000. Use the full review for other cases.");
        // Publication 1040 (2026), pp. 3–13. The two unsigned 16-bit columns
        // in each $50 interval are single and married filing jointly.
        int offset = (Taxable - 3000) / 50 * 4 + (filing == "single" ? 0 : 2);
        Tax = BinaryPrimitives.ReadUInt16LittleEndian(Table.Value.AsSpan(offset, 2));
    }

    public static WageDraft2026 Calculate(string filing, IReadOnlyList<Statement> forms)
    {
        if (filing is not ("single" or "joint"))
            throw new ArgumentException("Select single or married filing jointly.");
        if (forms.Count is < 1 or > Limit)
            throw new ArgumentException("Provide 1 to 20 separate W-2s.");
        foreach (var form in forms)
        {
            if (form.Wages is <= 0 or > 132200 || form.Withheld < 0 || form.Withheld > form.Wages ||
                decimal.Round(form.Wages, 2) != form.Wages || decimal.Round(form.Withheld, 2) != form.Withheld)
                throw new ArgumentException("Check each W-2. Use positive wages and nonnegative withholding up to wages, with at most two decimal places.");
        }
        static int Whole(decimal amount) => (int)decimal.Round(amount, 0, MidpointRounding.AwayFromZero);
        return new(filing, Whole(forms.Sum(x => x.Wages)), Whole(forms.Sum(x => x.Withheld)));
    }

    // Accept an amount pair only. No free text or user-controlled PDF strings.
    public static Statement Parse(string wages, string withheld)
    {
        static decimal Value(string input)
        {
            var parts = input.Trim().Split('.');
            if (parts.Length is < 1 or > 2 || parts[0].Length is < 1 or > 6 ||
                (parts.Length == 2 && parts[1].Length is not (1 or 2)) ||
                parts.Any(part => !part.All(char.IsAsciiDigit)))
                throw new ArgumentException("Enter both boxes in dollars, such as 1234.56. Use 0 for verified zero withholding.");
            return decimal.Parse(input.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
        return new(Value(wages), Value(withheld));
    }

    public static (string Filing, Statement[] Rows) Import(string text)
    {
        const string error = "Copy only the complete 2026 worksheet block. Check the year, status and number of W-2s.";
        if (text.Length > 640) throw new ArgumentException(error);
        var lines = text.Trim().ReplaceLineEndings("\n").Split('\n');
        if (lines.Length is < 2 or > Limit + 1 ||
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

    public byte[] CreatePdf()
    {
        var pdf = Read("WageForm2026.bin", "980AE289FA7AD1BB449CAC7ADB30D1FDF5D26DDEE6AB7D7DC7AC22FEDB26A2E3");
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

        void Fill(int? value, params string[] fields)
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
        Fill(Wages, "1a", "1z", "9", "11a", "11b");
        Fill(Standard, "12e", "14");
        Fill(Taxable, "15");
        Fill(Tax, "16", "18", "22", "24a", "24c");
        Fill(Withholding, "25a", "25d", "33");
        Fill(Difference > 0 ? Difference : null, "34");
        Fill(Difference < 0 ? -Difference : null, "37");
        return pdf;
    }
}
