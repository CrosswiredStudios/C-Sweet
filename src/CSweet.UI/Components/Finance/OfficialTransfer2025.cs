using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Limits = CSweet.UI.Components.Finance.TaxLimits2025;

namespace CSweet.UI.Components.Finance;

public static partial class ReturnForms2026
{
    private const string OfficialPin = "60D2921DCC76575D643FE72D6EA4C03836634B2B56D54F721A66012D2DF4BB47";
    private const string Witness = "CA-W2/1 ";

    public static bool HasOfficialTransfer(string title, string answer) =>
        title == "personal 2025" && Matches(title, answer) && answer.Contains("\n" + Witness, StringComparison.Ordinal);

    private sealed record WageEvidence(int Children, decimal[][] Jobs, decimal Wages, decimal Withholding, decimal StatePaid)
    {
        internal static WageEvidence Read(string header)
        {
            var markers = header.Split('\n').Where(l => l.StartsWith(Witness, StringComparison.Ordinal)).ToList();
            if (markers.Count != 1) throw Invalid();
            var parts = markers[0][Witness.Length..].Split(' ');
            if (parts.Length is < 2 or > 21 || parts[0] is not ("0" or "1" or "2")) throw Invalid();
            decimal Money(string value) =>
                value.Length <= 12 && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, Invariant, out decimal n) &&
                n.ToString("0.00", Invariant) == value ? n : throw Invalid();
            var jobs = parts.Skip(1).Select(x => x.Split(',').Select(Money).ToArray()).ToArray();
            if (jobs.Any(j => j.Length != 4 || j[0] == 0 || j[2] != j[0] || j[1] + j[3] > j[0])) throw Invalid();
            var wages = jobs.Sum(j => j[0]);
            if (Round(wages, 0) is < 40000 or >= 100000) throw Invalid();
            return new(parts[0][0] - '0', jobs, wages, jobs.Sum(j => j[1]), jobs.Sum(j => j[3]));
        }
    }

    private static Stream TransferResource(string suffix) =>
        typeof(ReturnForms2026).Assembly.GetManifestResourceStream("Finance.OfficialTransfer2025." + suffix) ?? throw Invalid();

    private static string ReadSource(ZipArchive source, string name)
    {
        using var stream = (source.GetEntry(name) ?? throw Invalid()).Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class PublishedTables(ZipArchive source)
    {
        private int[] Row(string name, int amount, bool inclusive)
        {
            foreach (string row in ReadSource(source, name + ".csv").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int upper = int.Parse(row.AsSpan(0, row.IndexOf(',')), Invariant);
                if (inclusive ? amount <= upper : amount < upper)
                    return row.Split(',').Select(x => int.Parse(x, Invariant)).ToArray();
            }
            throw Invalid();
        }

        internal int Federal(int amount, bool joint) => Row("FederalTable", amount, false)[joint ? 2 : 1];
        internal int California(int amount, bool joint) => Row("CaliforniaTable", amount, true)[joint ? 2 : 1];
        internal int Earned(int wage, bool joint, int children)
        {
            var cutoffs = JsonSerializer.Deserialize<int[][]>(ReadSource(source, "cutoffs.json")) ?? throw Invalid();
            if (wage >= cutoffs[joint ? 1 : 0][children]) return 0;
            return int.Parse(ReadSource(source, "EarnedCredit.csv").Split('\n')[wage / 50]
                .Split(',')[(joint ? 4 : 0) + children], Invariant);
        }
    }

    // Author all transfer values from the verified W-2 rows and published tables.
    // Neither chat text nor arbitrary fields from the agent become HTML or PDF input.
    private static Dictionary<string, Dictionary<string, decimal>> TransferLines(
        WageEvidence evidence, List<Sheet> sheets, Sheet ca, PublishedTables tables)
    {
        var main = sheets.Single(x => x.Kind == "1040");
        int kids = evidence.Children;
        if (main.Get("status") is not (1 or 2) || sheets.Count != (kids == 0 ? 1 : 2) ||
            sheets.Any(s => s.Kind is not ("1040" or "8812")) || ca.Kind != "STATE") throw Invalid();
        bool joint = main.Get("status") == 2;
        int wage = (int)Round(evidence.Wages, 0);
        int deduction = joint ? Limits.JointStandard : Limits.SingleStandard;
        int taxable = wage - deduction;
        int tax = tables.Federal(taxable, joint);
        decimal used = Math.Min(tax, kids * Limits.Child);
        decimal remaining = Math.Min(kids * Limits.Child - used, kids * Limits.Refundable);
        decimal earned = Round((wage - Limits.EarnedFloor) * Limits.EarnedRate, 0);
        decimal additional = Math.Min(remaining, earned);
        decimal eic = tables.Earned(wage, joint, kids);
        decimal withheld = Round(evidence.Withholding, 0);
        decimal paid = withheld + additional + eic;
        decimal net = tax - used;

        Dictionary<string, decimal> federal = new()
        {
            ["1a"] = wage, ["1z"] = wage, ["9"] = wage, ["10"] = 0, ["11a"] = wage, ["11b"] = wage,
            ["12e"] = deduction, ["14"] = deduction, ["15"] = taxable, ["16"] = tax, ["18"] = tax,
            ["19"] = used, ["21"] = used, ["22"] = net, ["24"] = net, ["25a"] = withheld, ["25d"] = withheld,
            ["27a"] = eic, ["28"] = additional, ["32"] = eic + additional, ["33"] = paid
        };
        if (paid > net) federal["34"] = paid - net;
        if (paid < net) federal["37"] = net - paid;
        if (main.Get("1a") != evidence.Wages || main.Get("25a") != evidence.Withholding ||
            main.Get("33") != evidence.Withholding + additional + eic ||
            federal.Any(p => Round(main.Get(p.Key), 0) != p.Value) ||
            main.Values.Any(p => p.Key != "status" && !federal.ContainsKey(p.Key) && p.Value != 0))
            throw Invalid();
        if (paid > net) federal["35a"] = paid - net;

        decimal caPaid = Round(evidence.StatePaid, 0);
        decimal standard = joint ? Limits.CaHousehold : Limits.CaSingle;
        int basis = wage - (int)standard;
        int regular = tables.California(basis, joint);
        int adults = joint ? 2 : 1;
        decimal credit = adults * Limits.CaPersonal + kids * Limits.CaDependent;
        decimal liability = Math.Max(0, regular - credit);
        Dictionary<string, decimal> checks = new()
        {
            ["wages"] = wage, ["federal"] = wage, ["agi"] = wage, ["sub"] = 0, ["add"] = 0,
            ["basis"] = basis, ["deduction"] = standard, ["taxpayers"] = adults, ["dependents"] = kids,
            ["credits"] = credit, ["regular"] = regular, ["tax"] = liability, ["health"] = 0, ["other"] = 0,
            ["withheld"] = caPaid, ["paid"] = ca.Get("paid"), ["over"] = Math.Max(0, ca.Get("paid") - liability),
            ["due"] = Math.Max(0, liability - ca.Get("paid"))
        };
        if (Round(ca.Get("paid"), 0) != caPaid || checks.Count != ca.Values.Count ||
            checks.Any(p => ca.Get(p.Key) != p.Value)) throw Invalid();

        Dictionary<string, decimal> state = new()
        {
            ["taxpayers"] = adults, ["personal"] = adults * Limits.CaPersonal,
            ["dependents"] = kids, ["dependentCredit"] = kids * Limits.CaDependent,
            ["11"] = credit, ["12"] = wage, ["13"] = wage, ["15"] = wage, ["17"] = wage, ["18"] = standard,
            ["19"] = basis, ["31"] = regular, ["32"] = credit, ["33"] = liability, ["35"] = liability,
            ["47"] = 0, ["48"] = liability, ["64"] = liability, ["71"] = caPaid, ["78"] = caPaid,
            ["91"] = 0, ["92"] = 0, ["93"] = caPaid, ["95"] = caPaid
        };
        if (caPaid >= liability) state["97"] = state["99"] = state["115"] = caPaid - liability;
        else state["100"] = state["111"] = state["114"] = liability - caPaid;

        Dictionary<string, Dictionary<string, decimal>> result = new() { ["1040"] = federal, ["CA540"] = state };
        if (kids == 0) return result;
        var family = sheets.Single(x => x.Kind == "8812");
        Dictionary<string, decimal> child = new()
        {
            ["1"] = wage, ["2d"] = 0, ["3"] = wage, ["4"] = kids, ["5"] = kids * Limits.Child, ["6"] = 0,
            ["7"] = 0, ["8"] = kids * Limits.Child, ["9"] = joint ? Limits.FamilyJointThreshold : Limits.FamilyThreshold,
            ["10"] = 0, ["11"] = 0, ["12"] = kids * Limits.Child, ["13"] = tax, ["14"] = used
        };
        if (remaining > 0)
        {
            child["16a"] = kids * Limits.Child - used;
            child["count"] = kids;
            child["16b"] = kids * Limits.Refundable;
            child["17"] = remaining;
            child["18a"] = wage;
            child["19"] = wage - Limits.EarnedFloor;
            child["20"] = earned;
            child["27"] = additional;
        }
        if (child.Any(p => Round(family.Get(p.Key), 0) != p.Value) ||
            family.Values.Any(p => !child.ContainsKey(p.Key) && p.Value != 0)) throw Invalid();
        result.Add("8812", child);
        if (eic > 0) result.Add("EIC", []);
        return result;
    }

    public static byte[] CreateOfficialTransfer(string title, string answer)
    {
        if (!HasOfficialTransfer(title, answer)) throw Invalid();
        var (_, header, _, states, sheets) = ReadDraft(title, answer);
        const string prefix = "CA\nCSWEET-STATE/1 CA resident california ";
        if (states.Length != 1 || !states[0].StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
        var ca = Parse(states[0][prefix.Length..].Split('\n', 2)[0]);
        var evidence = WageEvidence.Read(header);
        using var resource = TransferResource("bin");
        if (Convert.ToHexString(SHA256.HashData(resource)) != OfficialPin) throw Invalid();
        resource.Position = 0;
        using var source = new ZipArchive(resource, ZipArchiveMode.Read);
        var lines = TransferLines(evidence, sheets, ca, new PublishedTables(source));
        var data = JsonSerializer.Serialize(new
        {
            joint = sheets.Single(x => x.Kind == "1040").Get("status") == 2,
            kids = evidence.Children, jobs = evidence.Jobs, lines,
            maps = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?[]>>>(ReadSource(source, "fields.json"))
        });
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string form in lines.Keys)
            {
                using var document = (source.GetEntry(form + ".pdf") ?? throw Invalid()).Open();
                using var copy = archive.CreateEntry(form + ".pdf").Open();
                document.CopyTo(copy);
            }
            using var template = new StreamReader(TransferResource("html"));
            using var start = new StreamWriter(archive.CreateEntry("Start.html").Open(), new UTF8Encoding(false));
            var html = template.ReadToEnd().ReplaceLineEndings("\n");
            var script = html.Split("<script>", StringSplitOptions.None)[1].Split("</script>", StringSplitOptions.None)[0];
            string hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
            start.Write(html.Replace("__SCRIPT_HASH__", hash, StringComparison.Ordinal)
                .Replace("__TRANSFER__", data, StringComparison.Ordinal));
        }
        return output.ToArray();
    }
}
