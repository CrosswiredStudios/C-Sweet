using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace CSweet.UI.Components.Finance;

// Browser-only review copies. Only canonical numbers can reach a pinned
// AcroForm slot. Filenames, resource names and offsets are owned by code.
public static class ReturnForms2026
{
    private const string Pin = "1B10A7B62F22EBA24019B51C7BED47814F463EC6F5C999C5B97217EE5C435AB4";
    private const string State = "\n## State worksheet · ";
    private const string Start = "\n```text\nCSWEET-2026/1\n";
    private const string End = "\nEND\n```";
    private const int Width = 13;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static InvalidDataException Invalid() => new("Incomplete or incompatible draft. Request new form drafts for the selected 2026 case.");

    public static bool Matches(string title, string answer) =>
        answer.Length <= 256_000 && answer.Split('\n', 2)[0].TrimEnd('\r') == "# 2026 form drafts · " + title;

    private sealed record Sheet(string Kind, Dictionary<string, decimal> Values)
    {
        public decimal Get(string line) => Values.TryGetValue(line, out var value) ? value : throw Invalid();
        public decimal OrZero(string line) => Values.GetValueOrDefault(line);
        public bool HasAny(params string[] lines) => lines.Any(Values.ContainsKey);
        public decimal Cost(string line)
        {
            decimal value = Get(line);
            return value >= 0 ? value : throw Invalid();
        }
    }

    private static Sheet Parse(string line)
    {
        var fields = line.Split(' ');
        if (fields.Length is < 2 or > 90) throw Invalid();
        var sheet = new Sheet(fields[0], []);
        foreach (string token in fields.Skip(1))
        {
            if (token.Split('=') is not [var key, var text] || text.Length > Width ||
                !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant, out var value) ||
                text != Number(value) || !sheet.Values.TryAdd(key, value)) throw Invalid();
        }
        return sheet;
    }

    private static string Number(decimal n) => n.ToString("0.##", Invariant);

    private static void Reconcile(List<Sheet> sheets, bool business)
    {
        Sheet? Find(string kind) => sheets.FirstOrDefault(x => x.Kind == kind);
        if (sheets.GroupBy(x => x.Kind).Any(g => g.Count() > (g.Key switch { "K1" => 32, "E" => 12, _ => 1 })))
            throw Invalid();
        if (business)
        {
            var entity = Find("1065") ?? throw Invalid();
            var members = sheets.Where(x => x.Kind == "K1").ToArray();
            if (members.Length < 2 || sheets.Count != members.Length + 1 ||
                entity.Get("1a") - entity.Get("1b") != entity.Get("1c") ||
                entity.Get("1c") - entity.Get("2") != entity.Get("3") ||
                entity.Get("3") + entity.Get("7") != entity.Get("8") ||
                entity.Get("8") - entity.Get("22") != entity.Get("23") ||
                entity.Get("23") != entity.Get("K1") || entity.Get("10") != entity.Get("K4c") ||
                members.Sum(m => m.Get("1")) != entity.Get("23") || members.Sum(m => m.Get("4c")) != entity.Get("10"))
                throw Invalid();
            string[] costs = ["9", "11", "12", "13", "14", "15", "17", "18", "19", "20", "21"];
            if (entity.HasAny(costs) && costs.Sum(entity.Cost) + entity.Cost("10") + entity.Cost("16c") != entity.Get("22"))
                throw Invalid();
            foreach (var member in members)
            {
                if (member.HasAny("4a", "4b") && member.Cost("4a") + member.Cost("4b") != member.Get("4c"))
                    throw Invalid();
                if (member.HasAny("L1", "L2", "L3", "L4", "L5", "L6") &&
                    member.Get("L1") + member.Cost("L2") + member.Get("L3") + member.Get("L4") - member.Cost("L5") != member.Get("L6"))
                    throw Invalid();
            }
            if (entity.HasAny("K4a", "K4b") &&
                (entity.Cost("K4a") + entity.Cost("K4b") != entity.Get("K4c") ||
                 members.Sum(m => m.OrZero("4a")) != entity.Get("K4a") ||
                 members.Sum(m => m.OrZero("4b")) != entity.Get("K4b"))) throw Invalid();
            return;
        }

        var main = Find("1040") ?? throw Invalid();
        var family = Find("8812");
        var income = Find("S1");
        var rentals = sheets.Where(x => x.Kind == "E").ToArray();
        var jobs = sheets.Where(x => x.Kind is "SE-primary" or "SE-spouse").ToArray();
        if (sheets.Any(x => x.Kind is not ("1040" or "8812" or "S1" or "S2" or "E" or "SE-primary" or "SE-spouse")) ||
            main.Get("status") is not (1 or 2 or 4 or 5) || main.Get("status") != 2 && Find("SE-spouse") != null ||
            main.Get("1a") != main.Get("1z") || main.Get("9") - main.Get("10") != main.Get("11a") ||
            main.Get("11a") != main.Get("11b") || Math.Max(0, main.Get("11b") - main.Get("14")) != main.Get("15") ||
            main.Get("16") != main.Get("18") || Math.Max(0, main.Get("18") - main.Get("21")) != main.Get("22") ||
            main.Get("22") + main.Get("23") != main.Get("24a") || main.Get("24c") != main.Get("24a") ||
            main.Get("19") != (family?.Get("14") ?? 0) || main.Get("28") != (family?.OrZero("27") ?? 0) ||
            family != null && family.Get("1") != main.Get("11b") ||
            main.Get("10") != (income?.Get("26") ?? 0) ||
            jobs.Sum(x => x.Get("13")) != (income?.Get("15") ?? 0) ||
            jobs.Sum(x => x.Get("12")) != main.Get("23") ||
            (Find("S2")?.Get("21") ?? 0) != main.Get("23") ||
            (Find("S2")?.Get("4") ?? 0) != main.Get("23")) throw Invalid();
        if (main.HasAny("25b", "25c", "25d", "26"))
        {
            decimal payments = main.Cost("25d") + main.Cost("26");
            if (main.Cost("25a") + main.Cost("25b") + main.Cost("25c") != main.Get("25d") ||
                main.Get("28") == 0 && payments != main.Get("33")) throw Invalid();
        }
        if (main.Get("28") > 0)
        {
            if (main.Values.Keys.Any(k => k is "33" or "34" or "37")) throw Invalid();
        }
        else if (main.Get("33") - main.Get("24c") != main.OrZero("34") - main.OrZero("37")) throw Invalid();

        var first = rentals.FirstOrDefault();
        decimal net = rentals.Sum(x => "ABC".Sum(c => Math.Max(0, x.OrZero(c + "21")) - x.OrZero(c + "22")));
        if (net != (first?.OrZero("26") ?? 0) ||
            rentals.Skip(1).Any(s => s.Values.Keys.Any(k => k.Length == 0 || k[0] is not ('A' or 'B' or 'C'))) ||
            net + (first?.OrZero("32") ?? 0) != (income?.Get("5") ?? 0) ||
            first?.Values.ContainsKey("32") == true && first.Get("41") != income?.Get("5")) throw Invalid();
        if (main.Values.TryGetValue("8", out var more) &&
            (more != (income?.Get("10") ?? 0) || main.Get("1z") + main.Get("2b") + more != main.Get("9"))) throw Invalid();
    }

    public static byte[] CreateZip(string title, string answer)
    {
        if (!Matches(title, answer) || title != "personal 2026" && title != "business 2026" &&
            !title.StartsWith("business 2026 ", StringComparison.Ordinal)) throw Invalid();
        var text = answer.TrimEnd().ReplaceLineEndings("\n");
        var sections = text.Split("\nEnd of review · ", StringSplitOptions.None);
        if (sections.Length != 2) throw Invalid();
        var pieces = sections[0].Split(State, StringSplitOptions.None);
        if (sections[1] != $"{title} · {(pieces.Length - 1).ToString(Invariant)} state worksheets") throw Invalid();
        var header = pieces[0].Split(Start, StringSplitOptions.None);
        if (header.Length != 2 || pieces.Length > 52) throw Invalid();
        var block = header[1].Split(End, StringSplitOptions.None);
        if (block.Length != 2) throw Invalid();
        var rows = block[0].Split('\n');
        if (rows.Length is < 1 or > 33) throw Invalid();
        var sheets = rows.Select(Parse).ToList();
        Reconcile(sheets, title != "personal 2026");

        using var resource = typeof(ReturnForms2026).Assembly.GetManifestResourceStream("Finance.ReturnForms2026.bin") ?? throw Invalid();
        if (Convert.ToHexString(SHA256.HashData(resource)) != Pin) throw Invalid();
        resource.Position = 0;
        using var templates = new ZipArchive(resource, ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Write(string path, byte[] bytes)
            {
                using var destination = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
                destination.Write(bytes);
            }
            Write("Read-me-DO-NOT-FILE.txt", Encoding.UTF8.GetBytes(header[0] + "\n" + block[1]));
            var codes = new HashSet<string>();
            foreach (string piece in pieces.Skip(1))
            {
                if (piece.Split('\n', 2) is not [var code, var body] || code.Length != 2 ||
                    !code.All(char.IsAsciiLetterUpper) || !codes.Add(code) || body.Length == 0) throw Invalid();
                Write($"Worksheets/{code}.txt", Encoding.UTF8.GetBytes($"{code} · DO NOT FILE\n" + body));
            }
            int e = 0, k = 0;
            foreach (var sheet in sheets)
            {
                var name = sheet.Kind switch
                {
                    "K1" => $"Schedule-K-1-{++k:00}", "E" => $"Schedule-E-{++e:00}",
                    "S1" => "Schedule-1", "S2" => "Schedule-2", "8812" => "Schedule-8812",
                    "SE-primary" or "SE-spouse" => "Schedule-" + sheet.Kind,
                    "1040" or "1065" => "Form-" + sheet.Kind, _ => throw Invalid()
                };
                Write($"Federal/{name}.pdf", Fill(templates, sheet));
            }
        }
        return output.ToArray();
    }

    private static byte[] Fill(ZipArchive templates, Sheet sheet)
    {
        string kind = sheet.Kind is "SE-primary" or "SE-spouse" ? "SE" : sheet.Kind;
        var entry = templates.GetEntry(kind + ".pdf") ?? throw Invalid();
        byte[] pdf = new byte[entry.Length];
        using (var stream = entry.Open()) stream.ReadExactly(pdf);
        using var map = new StreamReader((templates.GetEntry(kind + ".map") ?? throw Invalid()).Open());
        var remaining = new HashSet<string>(sheet.Values.Keys);
        // Fixed-length slots retain all xref offsets and appearance stream lengths.
        // Right-align the appearance and put padding outside the field value.
        while (map.ReadLine() is { } line)
        {
            if (line.Split(' ') is not [var key, var field, var appearance]) throw Invalid();
            var value = remaining.Remove(key) ? Number(sheet.Get(key)) : "";
            Encoding.ASCII.GetBytes((value + ")").PadRight(Width + 1), pdf.AsSpan(int.Parse(field, Invariant), Width + 1));
            Encoding.ASCII.GetBytes(value.PadLeft(Width), pdf.AsSpan(int.Parse(appearance, Invariant), Width));
        }
        if (kind == "1040")
        {
            remaining.Remove("status");
            for (int choice = 1; choice <= 5; choice++)
            {
                foreach (var attr in new[] { "/AS /", "/V /" })
                {
                    var key = Encoding.ASCII.GetBytes(attr + "Choice" + choice);
                    int position = pdf.AsSpan().IndexOf(key);
                    if (position < 0) throw Invalid();
                    string value = sheet.Get("status") == choice ? Number(choice) : "Off";
                    Encoding.ASCII.GetBytes(attr + value.PadRight(7), pdf.AsSpan(position, key.Length));
                }
            }
        }
        if (remaining.Count != 0) throw Invalid();
        return pdf;
    }
}
