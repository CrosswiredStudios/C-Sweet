using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Limits = CSweet.TaxEngine.Forms.TaxLimits2025;

namespace CSweet.TaxEngine.Forms;

public static partial class ReturnForms2026
{
    private const string OfficialPin = "CFBEF3CDAEBC25792FFC9338D5C53FA24735AEB28430479B0C27FDBF3B7733E9";
    private const string Witness = "CA-W2/1 ", WagePayments = "CA-W2/2 ", SchedulePayments = "CA-E/2 ";

    private const string ScheduleWitness = "CA-E/1 ", Roster = "CA-ROWS/1 ", EntityWitness = "CA-LLC/1 ";
    private static bool WageRow(string row, bool activity) =>
        row.StartsWith(activity ? ScheduleWitness : Witness, StringComparison.Ordinal) ||
        row.StartsWith(activity ? SchedulePayments : WagePayments, StringComparison.Ordinal);

    public static bool HasOfficialTransfer(string title, string answer) =>
        CaseYear(title) == 2025 && Matches(title, answer) && (title == "personal 2025"
            ? answer.Split('\n').Any(row => WageRow(row, false) || WageRow(row, true))
            : answer.Contains("\n" + EntityWitness, StringComparison.Ordinal));

    // The second version carries verified payments separately from the W-2 rows.
    // A legacy aggregate is never interpreted as an estimated payment.
    private sealed record Prepayments(decimal Federal, decimal Estimates, decimal Applied, decimal Extension, decimal FederalExtension)
    {
        internal decimal California => Estimates + Applied + Extension;
    }

    private sealed record WageEvidence(int Children, decimal[][] Jobs, decimal Wages, decimal Withholding,
        decimal StateWithholding, Prepayments Payments)
    {
        internal static WageEvidence Read(string row, bool activity)
        {
            bool detailed = row.StartsWith(activity ? SchedulePayments : WagePayments, StringComparison.Ordinal);
            var parts = row[(row.IndexOf(' ') + 1)..].Split(' ');
            int firstJob = detailed ? 2 : 1;
            if (parts.Length - firstJob is < 1 or > 16 || parts[0] is not ("0" or "1" or "2")) throw Invalid();
            decimal Money(string value) =>
                value.Length <= 12 && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, Invariant, out decimal n) &&
                n.ToString("0.00", Invariant) == value ? n : throw Invalid();
            var payments = new Prepayments(0, 0, 0, 0, 0);
            if (detailed)
            {
                if (parts[1].Split(',') is not [var fed, var ca, var prior, var extension, var federalExtension]) throw Invalid();
                payments = new(Money(fed), Money(ca), Money(prior), Money(extension), Money(federalExtension));
                if (payments.Federal + payments.California + payments.FederalExtension == 0) throw Invalid();
            }
            var jobs = parts.Skip(firstJob).Select(x => x.Split(',').Select(Money).ToArray()).ToArray();
            if (jobs.Any(j => j.Length != 4 || j[0] == 0 || j[2] != j[0] || j[1] + j[3] > j[0])) throw Invalid();
            var wages = jobs.Sum(j => j[0]);
            if (wages > 99_999_999 || !activity && Round(wages, 0) < BankRules.MinimumWages) throw Invalid();
            decimal withheld = jobs.Sum(j => j[1]), stateWithheld = jobs.Sum(j => j[3]);
            if (withheld + payments.Federal + payments.FederalExtension > 99_999_999.99m ||
                stateWithheld + payments.California > 99_999_999.99m) throw Invalid();
            return new(parts[0][0] - '0', jobs, wages, withheld, stateWithheld, payments);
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

        private int[][]? _residential;
        internal decimal Residential(int year, int month)
        {
            _residential ??= ReadSource(source, "ResidentialTable.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(row => row.Split(',').Select(n => int.Parse(n, Invariant)).ToArray()).ToArray();
            return _residential[year - 1][month] / 100000m;
        }

        private sealed record Bands(decimal[] FederalEdges, decimal[] FederalRates,
            decimal[] StateEdges, decimal[] StateRates, decimal[] StateFixed);
        private Bands Rates(bool joint) =>
            (JsonSerializer.Deserialize<Bands[]>(ReadSource(source, "bands.json")) ?? throw Invalid())[joint ? 1 : 0];

        internal decimal Federal(int amount, bool joint)
        {
            if (amount < 100000) return Row("FederalTable", amount, false)[joint ? 2 : 1];
            var bands = Rates(joint);
            decimal tax = 0, floor = 0;
            for (int i = 0; i < bands.FederalRates.Length && amount > floor; i++)
            {
                decimal top = i == bands.FederalEdges.Length ? amount : Math.Min(amount, bands.FederalEdges[i]);
                tax += (top - floor) * bands.FederalRates[i] / 100;
                floor = top;
            }
            return Round(tax, 0);
        }

        internal int California(int amount, bool joint)
        {
            if (amount <= 100000) return Row("CaliforniaTable", amount, true)[joint ? 2 : 1];
            var bands = Rates(joint);
            int band = bands.StateEdges.Count(edge => amount > edge);
            decimal floor = band == 0 ? 0 : bands.StateEdges[band - 1];
            decimal excess = Round((amount - floor) * bands.StateRates[band] / 100, 2);
            return (int)Round(bands.StateFixed[band] + excess, 0);
        }
        private int[][] Cutoffs => JsonSerializer.Deserialize<int[][]>(ReadSource(source, "cutoffs.json")) ?? throw Invalid();
        internal int HighestEarnedCutoff => Cutoffs.SelectMany(x => x).Max();
        internal int Earned(int wage, bool joint, int children)
        {
            if (wage >= Cutoffs[joint ? 1 : 0][children]) return 0;
            return int.Parse(ReadSource(source, "EarnedCredit.csv").Split('\n')[wage / 50]
                .Split(',')[(joint ? 4 : 0) + children], Invariant);
        }
    }

    // Author all transfer values from the verified W-2 rows and published tables.
    // Neither chat text nor arbitrary fields from the agent become HTML or PDF input.
    private static Dictionary<string, Dictionary<string, decimal>> TransferLines(
        WageEvidence evidence, List<Sheet> sheets, Sheet ca, PublishedTables tables, ActivityOrder? order, CSweet.TaxEngine.Calculations.ItemizedExpenses? costs, BankEvidence? bank, WorkEvidence? payroll)
    {
        var main = sheets.Single(x => x.Kind == "1040");
        int kids = evidence.Children;
        if (main.Get("status") is not (1 or 2) || ca.Kind != "STATE" ||
            sheets.Count(s => s.Kind == "8812") != (kids == 0 ? 0 : 1)) throw Invalid();
        bool joint = main.Get("status") == 2;
        int wage = (int)Round(evidence.Wages, 0);
        var extra = new Dictionary<string, Dictionary<string, decimal>>();
        if (order == null && sheets.Any(s => s.Kind is not ("1040" or "8812" or "S3" or "S1A" or "S2" or "8959" or "8960"))) throw Invalid();
        var (schedule, qbi) = order == null ? (0, 0) : ActivityLines(order, sheets, extra, joint, tables);
        int interest = bank?.Totals.Line2b ?? 0;
        decimal backup = bank?.Totals.Withheld ?? 0;
        bank?.AddSchedule(extra);
        if (order != null) PassiveForms(wage + interest, order, extra["E"], extra);
        var jobs = extra.Where(p => p.Key is "SE-primary" or "SE-spouse").Select(p => p.Value).ToArray();
        // The supported SE transfer has no railroad compensation or wages from
        // Forms 4137/8919. Each W-2 belongs to one filer and has its own ceiling.
        decimal minStatements = jobs.Sum(j => decimal.Ceiling(j.GetValueOrDefault("8a") / Limits.SeWageCap));
        if (minStatements > evidence.Jobs.Length) throw Invalid();
        decimal se = jobs.Sum(j => j.GetValueOrDefault("12"));
        int half = (int)jobs.Sum(j => j.GetValueOrDefault("13"));
        decimal earnedIncome = wage + jobs.Sum(j => j["2"]) - half;
        int total = checked(wage + interest + schedule);
        int income = total - half;
        if (order != null && income < tables.HighestEarnedCutoff || income > (joint ? Limits.CaJointLimit : Limits.CaSingleLimit))
            throw Invalid();
        var (deduction, standard) = DeductionLines(costs, joint, wage, interest, evidence.StateWithholding, schedule, half, extra);
        var surtaxes = AdditionalForms(evidence, sheets, extra, joint, income, deduction, jobs.Sum(j => j.GetValueOrDefault("6")), se);
        int work = WorkEvidence.Reconcile(payroll, evidence, sheets.SingleOrDefault(s => s.Kind == "S1A"), income, extra);
        int taxable = Math.Max(0, income - deduction - qbi - work);
        decimal tax = tables.Federal(taxable, joint);
        var phaseout = FamilyPhaseout2025(joint, income);
        decimal eligible = Math.Max(0, kids * Limits.Child - phaseout.Reduction);
        decimal used = Math.Min(tax, eligible);
        decimal remaining = Math.Min(eligible - used, kids * Limits.Refundable);
        decimal earned = Round(Math.Max(0, earnedIncome - Limits.EarnedFloor) * Limits.EarnedRate, 0);
        decimal additional = Math.Min(remaining, earned);
        int Lookup(int n) => tables.Earned(n, joint, kids);
        decimal eic = order != null ? 0 : bank == null ? Lookup(wage) :
            CSweet.TaxEngine.Calculations.BankInterest.Credit(BankRules, wage, bank.Totals, Lookup);
        decimal withheld = Round(evidence.Withholding, 0);
        var payments = evidence.Payments;
        decimal estimated = Round(payments.Federal, 0);
        decimal extension = Round(payments.FederalExtension, 0);
        decimal paid = withheld + surtaxes.Withheld + (bank?.Totals.Line25b ?? 0) + estimated + extension + additional + eic;
        decimal net = tax - used + surtaxes.OtherTax;

        Dictionary<string, decimal> federal = new()
        {
            ["1a"] = wage, ["1z"] = wage, ["9"] = total, ["10"] = half, ["11a"] = income, ["11b"] = income,
            ["12e"] = deduction, ["14"] = deduction + qbi + work, ["15"] = taxable, ["16"] = tax, ["18"] = tax,
            ["19"] = used, ["21"] = used, ["22"] = tax - used, ["24"] = net, ["25a"] = withheld, ["25d"] = withheld + surtaxes.Withheld,
            ["27a"] = eic, ["28"] = additional, ["32"] = eic + additional + extension, ["33"] = paid
        };
        if (bank != null)
        {
            federal["2b"] = interest;
            if (backup > 0) federal["25b"] = bank.Totals.Line25b;
            federal["25d"] += bank.Totals.Line25b;
        }
        if (payments.Federal > 0) federal["26"] = estimated;
        if (payments.FederalExtension > 0)
        {
            federal["31"] = extension;
            extra["S3"] = new() { ["10"] = extension, ["15"] = extension };
        }
        if (surtaxes.OtherTax > 0) federal["23"] = surtaxes.OtherTax;
        if (surtaxes.Withheld > 0) federal["25c"] = surtaxes.Withheld;
        if (order != null) federal["8"] = schedule;
        if (payroll != null) federal["13b"] = work;
        if (order?.Qualified > 0) federal["13a"] = qbi;
        if (paid > net) federal["34"] = paid - net;
        if (paid < net) federal["37"] = net - paid;
        if (main.Get("1a") != wage || main.Get("25a") != evidence.Withholding ||
            main.Get("2b") != interest || main.Cost("25b", true) != backup ||
            main.Cost("25c", true) != surtaxes.OriginalWithheld ||
            main.Get("25d") != evidence.Withholding + backup + surtaxes.OriginalWithheld || main.Cost("26", true) != payments.Federal ||
            main.Cost("31", true) != payments.FederalExtension ||
            main.Get("33") != evidence.Withholding + backup + surtaxes.OriginalWithheld + payments.Federal + payments.FederalExtension + additional + eic ||
            main.Cost("34", true) != Math.Max(0, main.Get("33") - main.Get("24")) ||
            main.Cost("37", true) != Math.Max(0, main.Get("24") - main.Get("33")) ||
            // The raw settlement uses cents. The official copy adds the rounded lines.
            federal.Any(p => p.Key is not ("23" or "24" or "25c" or "25d" or "33" or "34" or "37") && Round(main.Get(p.Key), 0) != p.Value) ||
            main.Values.Any(p => p.Key is not ("status" or "23" or "25c" or "34" or "37") && !federal.ContainsKey(p.Key) && p.Value != 0))
            throw Invalid();
        if (paid > net) federal["35a"] = paid - net;

        decimal caWithheld = Round(evidence.StateWithholding, 0);
        decimal caEstimated = Round(payments.California, 0);
        decimal caPaid = caWithheld + caEstimated;
        int adjustment = ScheduleCaAdjustment(order, wage, interest, schedule, half, extra);
        int addition = Math.Max(0, adjustment), subtraction = Math.Max(0, -adjustment);
        if (subtraction > income) throw Invalid();
        int basis = Math.Max(0, income + adjustment - (int)standard);
        int regular = tables.California(basis, joint);
        int adults = joint ? 2 : 1;
        decimal credit = adults * Limits.CaPersonal + kids * Limits.CaDependent;
        decimal liability = Math.Max(0, regular - credit);
        Dictionary<string, decimal> checks = new()
        {
            ["wages"] = wage, ["federal"] = income, ["agi"] = income + adjustment, ["sub"] = subtraction, ["add"] = addition,
            ["basis"] = basis, ["deduction"] = standard, ["taxpayers"] = adults, ["dependents"] = kids,
            ["credits"] = credit, ["regular"] = regular, ["tax"] = liability, ["health"] = 0, ["other"] = 0,
            ["withheld"] = caWithheld, ["paid"] = ca.Get("paid"), ["over"] = Math.Max(0, ca.Get("paid") - liability),
            ["due"] = Math.Max(0, liability - ca.Get("paid"))
        };
        if (payments.California > 0)
        {
            checks["estimates"] = payments.Estimates;
            checks["applied"] = payments.Applied;
            checks["extension"] = payments.Extension;
        }
        if (ca.Get("paid") != evidence.StateWithholding + payments.California || checks.Count != ca.Values.Count ||
            checks.Any(p => ca.Get(p.Key) != p.Value)) throw Invalid();

        Dictionary<string, decimal> state = new()
        {
            ["taxpayers"] = adults, ["personal"] = adults * Limits.CaPersonal,
            ["dependents"] = kids, ["dependentCredit"] = kids * Limits.CaDependent,
            ["11"] = credit, ["12"] = wage, ["13"] = income, ["15"] = income - subtraction, ["17"] = income + adjustment, ["18"] = standard,
            ["19"] = basis, ["31"] = regular, ["32"] = credit, ["33"] = liability, ["35"] = liability,
            ["47"] = 0, ["48"] = liability, ["64"] = liability, ["71"] = caWithheld, ["78"] = caPaid,
            ["91"] = 0, ["92"] = 0, ["93"] = caPaid, ["95"] = caPaid
        };
        if (subtraction > 0) state["14"] = subtraction;
        if (addition > 0) state["16"] = addition;
        if (payments.California > 0) state["72"] = caEstimated;
        if (caPaid >= liability) state["97"] = state["99"] = state["115"] = caPaid - liability;
        else state["100"] = state["111"] = state["114"] = liability - caPaid;

        Dictionary<string, Dictionary<string, decimal>> result = new() { ["1040"] = federal, ["CA540"] = state };
        foreach (var pair in extra) result.Add(pair.Key, pair.Value);
        if (kids == 0) return result;
        var family = sheets.Single(x => x.Kind == "8812");
        Dictionary<string, decimal> child = new()
        {
            ["1"] = income, ["2d"] = 0, ["3"] = income, ["4"] = kids, ["5"] = kids * Limits.Child, ["6"] = 0,
            ["7"] = 0, ["8"] = kids * Limits.Child, ["9"] = phaseout.Threshold,
            ["10"] = phaseout.Excess, ["11"] = phaseout.Reduction, ["12"] = eligible, ["13"] = tax, ["14"] = used
        };
        if (remaining > 0)
        {
            child["16a"] = eligible - used;
            child["count"] = kids;
            child["16b"] = kids * Limits.Refundable;
            child["17"] = remaining;
            child["18a"] = earnedIncome;
            child["19"] = earnedIncome - Limits.EarnedFloor;
            child["20"] = earned;
            child["27"] = additional;
        }
        if (child.Any(p => Round(family.Get(p.Key), 0) != p.Value) ||
            family.Values.Any(p => !child.ContainsKey(p.Key) && p.Value != 0)) throw Invalid();
        // The workpaper carries zeros and the limit even after the credit
        // reaches zero. The paper schedule stops at the line 12 decision.
        if (eligible == 0)
        {
            child.Remove("12");
            child.Remove("13");
            child.Remove("14");
        }
        result.Add("8812", child);
        if (eic > 0) result.Add("EIC", []);
        return result;
    }

    private sealed record OriginalForm(byte[] bytes, long length, byte[] plan);

    public static byte[] CreateOfficialTransfer(string title, string answer)
    {
        if (!HasOfficialTransfer(title, answer)) throw Invalid();
        var (_, header, _, states, sheets) = ReadDraft(title, answer);
        bool business = title.StartsWith("business ", StringComparison.Ordinal);
        string prefix = business ? "CA\nCSWEET-STATE/1 CA nexus llc " : "CA\nCSWEET-STATE/1 CA resident california ";
        if (states.Length != 1 || !states[0].StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
        var ca = Parse(states[0][prefix.Length..].Split('\n', 2)[0]);
        var costs = ReadItemization(header, business);
        var bank = BankEvidence.Read(header, business);
        var payroll = WorkEvidence.Read(header, business);
        var markers = header.Split('\n').Where(l => new[] { Witness, WagePayments, ScheduleWitness, SchedulePayments, Roster, EntityWitness }
            .Any(k => l.StartsWith(k, StringComparison.Ordinal))).ToArray();
        if (markers.Length == 0) throw Invalid();
        ActivityOrder? order = null;
        string[] members = [], memberAmounts = [], statementRows = [], closing = [], books = [], paymentRows = [], operatingRows = [], annualRows = [];
        int[]? llcPayments = null;
        decimal[][] terms = [];
        WageEvidence? evidence = null;
        if (business)
        {
            if (markers.Length != 1 || !markers[0].StartsWith(EntityWitness, StringComparison.Ordinal)) throw Invalid();
            string row = markers[0][EntityWitness.Length..];
            annualRows = ScheduleRows(ref row, "annual", zeroCount: 1);
            operatingRows = ScheduleRows(ref row, "other");
            paymentRows = ScheduleRows(ref row, "ftb");
            books = ScheduleRows(ref row, "books");
            closing = ScheduleRows(ref row, "close");
            statementRows = ScheduleRows(ref row, "qbi");
            memberAmounts = ScheduleRows(ref row, "se");
            var roster = row.Split('|');
            members = Aliases(roster[0], 32);
            if (members.Length < 2) throw Invalid();
            terms = MemberTerms(roster[1..], members.Length);
        }
        else
        {
            bool activity = markers.Length == 2 && markers[0].StartsWith(Roster, StringComparison.Ordinal) &&
                WageRow(markers[1], true);
            if (activity) order = ActivityOrder.Read(markers[0][Roster.Length..]);
            else if (markers.Length != 1 || !WageRow(markers[0], false)) throw Invalid();
            evidence = WageEvidence.Read(markers[^1], activity);
        }
        using var resource = TransferResource("bin");
        if (Convert.ToHexString(SHA256.HashData(resource)) != OfficialPin) throw Invalid();
        resource.Position = 0;
        using var source = new ZipArchive(resource, ZipArchiveMode.Read);
        JsonElement? partnershipReview = business
            ? JsonSerializer.Deserialize<JsonElement>(ReadSource(source, "partnership.json")) : null;
        var lines = business ? PartnershipLines(members, sheets, ca, terms,
                partnershipReview!.Value)
            : TransferLines(evidence!, sheets, ca, new PublishedTables(source), order, costs, bank, payroll);
        var operatingCosts = business ? ReconcileOperatingCosts(operatingRows,
            partnershipReview!.Value, lines["1065"].GetValueOrDefault("21")) : null;
        var statements = PartnershipStatements(statementRows, members.Length, lines);
        if (business)
        {
            PartnershipEarnings(memberAmounts, members.Length, lines);
            ReconcileBooks(books, closing, members.Length, terms, statements, lines);
            ApplyAnnualTax(annualRows, terms, closing, lines);
            llcPayments = ReconcileLlcPayments(paymentRows, lines["CA568"]);
        }
        // Embed each verified template once. The offline page can then fill
        // every member's copy without file permissions or a network request.
        // The blank Schedule B-2 is available privately. Only an explicit
        // authorized election in the guide produces a completed attachment.
        var templates = business ? lines.Keys.Append("B2") : lines.Keys.AsEnumerable();
        // Related domestic individuals can become reportable even when
        // every direct interest is below the Schedule B-1 threshold.
        if (terms.Length > 0 && !lines.ContainsKey("B1")) templates = templates.Append("B1");
        OriginalForm Original(string kind)
        {
            using var input = (source.GetEntry(kind + ".pdf") ?? throw Invalid()).Open();
            using var copy = new MemoryStream();
            input.CopyTo(copy);
            return new(copy.ToArray(), copy.Length, Encoding.UTF8.GetBytes(ReadSource(source, kind + ".plan.json")));
        }
        var originals = templates.Select(form => form.Split('-')[0]).Distinct().ToDictionary(kind => kind, Original);
        // These optional forms are activated only by the private tax and credit reviews.
        var childLimits = evidence?.Children > 0 ? new
        {
            refundable = Limits.Refundable, floor = Limits.EarnedFloor, rateBps = Limits.EarnedRate * 10000
        } : null;
        bool multipleJobs = evidence?.Jobs.Length > 1;
        var supplemental = business ? null : new[] { "6251", "CAP", "S2" }
            .Concat(childLimits == null ? [] : new[] { "2441", "CA3506" })
            .Concat(childLimits != null || multipleJobs ? new[] { "S3" } : [])
            .Where(kind => !originals.ContainsKey(kind)).ToDictionary(kind => kind, Original);
        var assemblies = JsonSerializer.Deserialize<JsonElement>(ReadSource(source, "assembly.json"));
        var assembly = assemblies.GetProperty(business ? "business" : "personal");
        // The household can check a private member set against the same pinned
        // originals. These blank forms never enter the household print order.
        var memberEarnings = order?.Earnings.Select(SignedWhole).ToArray() ?? [];
        var memberTemplates = memberEarnings.Any(net => net > 0)
            ? new
            {
                originals = new[] { "federal", "california" }.Select(scope =>
                    assembly.GetProperty("memberMatch").GetProperty(scope).GetString() ?? throw Invalid())
                    .ToDictionary(kind => kind, Original),
                memberReceipts = assemblies.GetProperty("business").GetProperty("memberReceipts"),
                businessActivity = assemblies.GetProperty("business").GetProperty("businessActivity"),
                obligations = assemblies.GetProperty("business").GetProperty("obligations"),
                qbiRows = JsonSerializer.Deserialize<JsonElement>(ReadSource(source, "partnership.json"))
                    .GetProperty("attachmentRows").GetProperty("qbi")
            } : null;
        // Embed the blank split form separately from the ordinary originals.
        // Deposit instructions are entered only in the user's offline guide.
        OriginalForm? splitOriginal = null;
        if (!business)
        {
            var deposit = assembly.GetProperty("deposit");
            var us = deposit.GetProperty("federal");
            // A care credit or excess withholding can turn an original balance into a refund.
            if (multipleJobs || childLimits != null || lines["1040"].GetValueOrDefault("35a") >= 2 * deposit.GetProperty("minimum").GetInt32())
                splitOriginal = Original(us.GetProperty("split").GetString() ?? throw Invalid());
        }
        // Vouchers are never part of a return or a member copy. The private review can
        // change the final balance, so supply the applicable templates independently.
        var payments = JsonSerializer.Deserialize<JsonElement>(ReadSource(source, "payments.json"))
            .GetProperty(business ? "business" : "personal");
        var vouchers = new Dictionary<string, OriginalForm>();
        foreach (var route in payments.EnumerateArray())
        {
            string kind = route.GetProperty("voucher").GetString() ?? throw Invalid();
            vouchers.Add(kind, Original(kind));
            if (route.TryGetProperty("annual", out var annual))
            {
                string tax = annual.GetProperty("voucher").GetString() ?? throw Invalid();
                vouchers.Add(tax, Original(tax));
            }
        }
        var data = JsonSerializer.Serialize(new
        {
            payments, vouchers, partnershipReview, assembly, splitOriginal, supplemental, childLimits,
            socialWageCap = Limits.SeWageCap,
            rentalAllowanceStart = Limits.PassiveCeiling - Limits.PassiveMaximum / Limits.PassiveRate,
            stateOnlyScheduleA = lines.TryGetValue("A", out var scheduleA) &&
                scheduleA["17"] <= (sheets.First(x => x.Kind == "1040").Get("status") == 2 ? Limits.JointStandard : Limits.SingleStandard),
            prepayments = evidence?.Payments, llcPayments, originals, statements, operatingCosts, basis = order?.Basis ?? [], assets = order?.Assets ?? [],
            lossRecords = order?.LossRecords ?? [],
            caseTitle = title, business, members, properties = order?.Properties ?? [], owners = order?.Owners ?? [],
            serviceShares = order?.Services ?? [], annualShares = order?.Annual ?? [],
            differingPrior = order != null && !order.Prior.SequenceEqual(order.StatePrior),
            differingBasis = order != null && order.Basis.Any(b => b != null && b.Opening != b.StateOpening),
            linkedQbi = order?.LinkedQbi == true,
            rentalQbi = order?.RentalQbi ?? [],
            memberTemplates, memberEarnings,
            memberGross = order?.QbiGross.Select(row => Whole(row.Split(':')[2])).ToArray() ?? [],
            qualified = order?.Qualified ?? 0, joint = !business && sheets.Single(x => x.Kind == "1040").Get("status") == 2,
            interestPayers = bank?.Payers ?? [],
            kids = evidence?.Children ?? 0, jobs = evidence?.Jobs ?? [], lines,
            maps = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?[]>>>(ReadSource(source, "fields.json"))
        });
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string form in templates)
            {
                string templateName = form.Split('-')[0];
                using var copy = archive.CreateEntry(form + ".pdf").Open();
                copy.Write(originals[templateName].bytes);
            }
            using var template = new StreamReader(TransferResource("html"));
            using var start = new StreamWriter(archive.CreateEntry("Start.html").Open(), new UTF8Encoding(false));
            using var writer = new StreamReader(TransferResource("js"));
            using var settlement = new StreamReader(TransferResource("settlement.js"));
            using var care = new StreamReader(TransferResource("care.js"));
            using var minimum = new StreamReader(TransferResource("minimum.js"));
            using var refund = new StreamReader(TransferResource("refund.js"));
            using var dependents = new StreamReader(TransferResource("dependents.js"));
            using var residence = new StreamReader(TransferResource("residence.js"));
            using var partnerNotice = new StreamReader(TransferResource("partner-notice.js"));
            using var cashMethod = new StreamReader(TransferResource("cash.js"));
            using var activity = new StreamReader(TransferResource("activity.js"));
            using var receipts = new StreamReader(TransferResource("receipts.js"));
            using var social = new StreamReader(TransferResource("social.js"));
            using var installments = new StreamReader(TransferResource("installments.js"));
            using var renter = new StreamReader(TransferResource("renter.js"));
            using var businessFiling = new StreamReader(TransferResource("partnership-filing.js"));
            using var paperGuide = new StreamReader(TransferResource("paper.js"));
            using var paymentGuide = new StreamReader(TransferResource("payments.js"));
            using var obligations = new StreamReader(TransferResource("obligations.js"));
            using var memberBasis = new StreamReader(TransferResource("member-basis.js"));
            using var memberMatch = new StreamReader(TransferResource("member-match.js"));
            using var originalsGuide = new StreamReader(TransferResource("originals.js"));
            var html = template.ReadToEnd().Replace("__OFFLINE_PDF__", writer.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_OBLIGATIONS__", obligations.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__MEMBER_BASIS__", memberBasis.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__MEMBER_MATCH__", memberMatch.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_ORIGINALS__", originalsGuide.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_SETTLEMENT__", settlement.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_CARE__", care.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_MINIMUM_TAX__", minimum.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_DEPENDENTS__", dependents.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_RESIDENCE__", residence.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_PARTNER_NOTICE__", partnerNotice.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_CASH__", cashMethod.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_BUSINESS_ACTIVITY__", activity.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_MEMBER_RECEIPTS__", receipts.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_SOCIAL_SECURITY__", social.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_INSTALLMENTS__", installments.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_RENTER__", renter.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_PARTNERSHIP_FILING__", businessFiling.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_PAPER__", paperGuide.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_PAYMENTS__", paymentGuide.ReadToEnd(), StringComparison.Ordinal)
                .Replace("__OFFLINE_REFUND__", refund.ReadToEnd(), StringComparison.Ordinal)
                .ReplaceLineEndings("\n");
            var script = html.Split("<script>", StringSplitOptions.None)[1].Split("</script>", StringSplitOptions.None)[0];
            string hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
            start.Write(html.Replace("__SCRIPT_HASH__", hash, StringComparison.Ordinal)
                .Replace("__TRANSFER__", data, StringComparison.Ordinal));
        }
        return output.ToArray();
    }
}
