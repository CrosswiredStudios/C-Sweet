using System.IO.Compression;
using System.Text.Json;
using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static JsonElement CheckPartnerKit(string name, string title, string reply)
    {
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        var page = reader.ReadToEnd();
        const string start = "<script type=\"application/json\" id=\"source\">";
        using var data = JsonDocument.Parse(page.Split(start)[1].Split("</script>")[0]);
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{name}.zip"), bytes);
        return data.RootElement.Clone();
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesLlcLossUsingLossPercentages()
    {
        const string title = "business 2025 south";
        var reply = FormReply("negative-llc25", """
            # 2025 form drafts · business 2025 south
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
            - Form 1065 line 13 · 50,000.00 USD
            Form 1065 line 21 · Other deductions · 0.00 USD
            Verify deductibility, statements, limits and classification. Each cost belongs on one line only.
            - alpha · 4a services 0.00 USD · 4b capital 0.00 USD
            - alpha · Fixed profit 50%, loss 60%, capital 60% · nonrecourse 0.00 USD to 0.00 USD · qualified 0.00 USD to 0.00 USD · recourse 0.00 USD to 0.00 USD.
            - alpha · Item L · beginning 15,000.00 USD · contributed 0.00 USD · current net -12,000.00 USD · other 0.00 USD · withdrawals 0.00 USD · ending 3,000.00 USD. Check tax capital against Schedule M-2. Review outside basis separately.
            - beta · 4a services 0.00 USD · 4b capital 0.00 USD
            - beta · Fixed profit 50%, loss 40%, capital 40% · nonrecourse 0.00 USD to 0.00 USD · qualified 0.00 USD to 0.00 USD · recourse 0.00 USD to 0.00 USD.
            - beta · Item L · beginning 10,000.00 USD · contributed 0.00 USD · current net -8,000.00 USD · other 0.00 USD · withdrawals 0.00 USD · ending 2,000.00 USD. Check tax capital against Schedule M-2. Review outside basis separately.
            Schedule L · cash 25,000.00 USD to 5,000.00 USD · recourse notes 0.00 USD to 0.00 USD.
            M-1 · book and return income -20,000.00 USD. M-2 · opening capital 25,000.00 USD · cash contributions 0.00 USD · cash distributions 0.00 USD · closing capital 5,000.00 USD.
            Schedule K line 19a 0.00 USD includes code D 0.00 USD. Check outside basis and any gain separately. Code D is excluded from the cash withdrawal on M-2.
            - alpha · passive · cash NONE 0.00 USD · D 0.00 USD.
            - beta · active · cash NONE 0.00 USD · D 0.00 USD.
            Verify line 7 and depreciation. Complete Schedule B, other K-1 items, capital, liabilities, ownership, book reconciliation, any required K-2/K-3 and state schedules.
            K-1 copy 1 · alpha
            K-1 copy 2 · beta
            California generally requires software-prepared LLC returns to be e-filed. Check the mandate and any applicable waiver before choosing a filing channel. Complete Schedule B, owner statements and all remaining entries separately.
            Review Form 1065 Schedule B questions 16a and 16b for this partnership in the private guide. Verify any Forms 1099 separately.
            CA-LLC/1 alpha,beta|50,60,60,0,0,0,0,0,0|50,40,40,0,0,0,0,0,0|qbi=-12000:0:0,-8000:0:0|close=none:0:0:passive,none:0:0:active|books=25000:5000:-20000:0:0:0:0
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=50000 23=-20000 K1=-20000 K4c=0 9=0 11=0 12=0 13=50000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
            K1 1=-12000 4c=0 4a=0 4b=0 L1=15000 L2=0 L3=-12000 L4=0 L5=0 L6=3000
            K1 1=-8000 4c=0 4a=0 4b=0 L1=10000 L2=0 L3=-8000 L4=0 L5=0 L6=2000
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            2025 · 1065 · partnership · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · nexus
            Form 568 · regular LLC fee 0.00 USD plus annual tax 800.00 USD. Verify Schedule IW, member withholding, elective taxes and exceptions.
            Check entity and owner filings, apportionment, franchise, gross receipts, payroll and sales/use obligations.
            - revenue · 30,000.00 USD
            - tax · 800.00 USD
            - paid · 800.00 USD
            Using your reviewed state liability and payments
            Payments match estimated tax.
            End of review · business 2025 south · 1 state worksheets
            """);
        var data = CheckPartnerKit("negative-llc25", title, reply);
        Assert.Equal(-12000, data.GetProperty("statements")[0].GetProperty("Ordinary").GetInt32());
        var results = data.GetProperty("lines");
        Assert.Equal(-20000, results.GetProperty("1065").GetProperty("23").GetInt32());
        Assert.Equal(-20000, results.GetProperty("CA568").GetProperty("M2_3").GetInt32());
        Assert.Equal(-12000, results.GetProperty("CAK1-01").GetProperty("1d").GetInt32());
        Assert.False(results.GetProperty("CAK1-01").TryGetProperty("1e", out _));
        Assert.Equal(-8000, results.GetProperty("K1-02").GetProperty("1").GetInt32());
        foreach (var bad in new[] {
            reply.Replace("50,60,60", "50,50,60").Replace("50,40,40", "50,50,40"),
            reply.Replace("5000:-20000", "5000:20000"),
            reply.Replace("qbi=-12000", "qbi=12000"),
            reply.Replace("qbi=-12000:0", "qbi=-12000:-1"),
            reply.Replace("books=25000:", "books=-25000:"),
            reply.Replace("K1 1=-8000", "K1 1=8000")
        }) Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, bad));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025RechecksPartnerBasisBeforeAllocatingRentalAndPartnershipLosses()
    {
        const string title = "personal 2025";
        var reply = FormReply("basis25", """
            # 2025 form drafts · personal 2025
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
            Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
            Reconcile 12,000.00 USD of payments before the additional child credit.
            Federal payments · 25a 12,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 12,000.00 USD · 26 0.00 USD.
            Verify Schedule E line 28 details, column k guaranteed payments and any required separate activity statements. Totals appear on the first copy.
            Review basis, passive losses, section 179, QBI and state differences separately.
            ### Schedule E Part II · verify each recipient and passive or nonpassive column
            - north primary · 1065 box 1 3,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
              Reviewed net 3,000.00 USD · loss excluded 0.00 USD.
            - south spouse · 1065 box 1 -12,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
              Box 1 loss 12,000.00 USD · available outside basis 7,000.00 USD · current loss entering passive review 7,000.00 USD · basis suspended 5,000.00 USD · closing outside basis 0.00 USD.
              Prior passive loss · federal 1,000.00 USD · California 1,000.00 USD · total passive loss allowed 4,800.00 USD.
              Reviewed net -4,800.00 USD · loss excluded 8,200.00 USD.
            Check all other boxes, state K-1 adjustments and qualified business income on Form 8995 or 8995-A. Keep distributions and basis separate from income.
            Schedule E copy 1 · A · rental birch
            Schedule E copy 1 · B · rental loft
            Schedule E copy 1 · line 28 row A · north primary
            Schedule E copy 1 · line 28 row B · south spouse
            Totals appear once on the first Schedule E. Verify property details, improvements, depreciation, loss limitations, carryovers and Forms 4562 and 8582.
            Open the 2025 official forms kit in Finance to review elections, personal details and required attachments offline. Never send names, tax IDs or bank numbers here.
            Keep the suspended losses with next year's records. Check Form 8582 and California 3801 attachment exceptions separately.
            rental birch · prior 0.00 USD · allowed 25,200.00 USD · suspended 6,800.00 USD
            k1 south spouse · prior 1,000.00 USD · allowed 4,800.00 USD · suspended 3,200.00 USD
            K-1 south spouse · Box 1 loss 12,000.00 USD · available outside basis 7,000.00 USD · current loss entering passive review 7,000.00 USD · basis suspended 5,000.00 USD · closing outside basis 0.00 USD. Keep basis and passive suspensions separate for next year.
            Answer Schedule E questions A and B in the private guide. Check rental payments and required information returns separately. The guide cannot file Forms 1099.
            CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal|prior=birch:0:0,loft:0:0,north:primary:0:0,south:spouse:1000:1000|basis=0,south:spouse:12000:7000:7000:0:0
            CA-E/1 0 120000.00,12000.00,120000.00,1800.00
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
            S1 3=0 5=-15000 10=-15000 15=0 26=0
            E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=25200 Bdays=310 Buse=0 B3=24000 B12=5000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=12000 B21=12000 PAg=0 PAh=3000 PAi=0 PAk=0 PBg=4800 PBh=0 PBi=0 PBk=0 23a=48000 23c=54000 23d=8000 23e=68000 24=12000 25=25200 26=-13200 32=-1800 41=-15000 29ah=3000 29ak=0 29bg=4800 29bi=0 30=3000 31=4800
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
            2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
            Resident reconciliation · joint. Federal AGI 105,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 105,000.00 USD.
            Deduction 11,412.00 USD · taxable 93,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
            Form 540 · line 19 93,588.00 USD · line 31 2,686.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
            Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
            - base · 93,588.00 USD
            - credits · 306.00 USD
            - additional · 0.00 USD
            - tax · 2,380.00 USD
            - paid · 1,800.00 USD
            Using your reviewed state liability and payments
            Estimated balance due 580.00 USD
            End of review · personal 2025 · 1 state worksheets
            """);
        var kit = CheckPartnerKit("basis25", title, reply);
        var basis = kit.GetProperty("basis")[1];
        Assert.Equal(5000, basis.GetProperty("Held").GetInt32());
        Assert.Equal(7000, basis.GetProperty("Admitted").GetInt32());
        var lines = kit.GetProperty("lines");
        foreach (string key in new[] { "8582", "CA3801" })
        {
            var form = lines.GetProperty(key);
            Assert.Equal(7000, form.GetProperty("V1b").GetInt32());
            Assert.Equal(1000, form.GetProperty("V1c").GetInt32());
            Assert.Equal(3200, form.GetProperty("VII1c").GetInt32());
            Assert.Equal(4800, form.GetProperty("VIII1c").GetInt32());
        }
        Assert.Equal(-4800, lines.GetProperty("CA3801").GetProperty("after3d").GetInt32());
        Assert.Equal(-15000, lines.GetProperty("E").GetProperty("41").GetInt32());
        const string marker = "|basis=0,south:spouse:12000:7000:7000:0:0";
        foreach (string replacement in new[] { "", marker + marker, marker.Replace("south:spouse","north:primary"),
            marker.Replace("7000:7000","7000:6000"), marker.Replace("12000","3000"), marker.Replace("0:0", "0:8000"),
            marker.Replace("7000:7000","7100:7100"), marker.Replace("0,south","north:primary:1:1:1:0:0,south") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(marker, replacement)));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
        {
            var image = CheckPartnerKit("ocr-basis25", title, FormReply("ocr-basis25", "")).GetProperty("lines");
            Assert.Equal(92000, image.GetProperty("1040").GetProperty("11a").GetInt32());
            Assert.Equal(-7000, image.GetProperty("8995").GetProperty("B3").GetInt32());
            Assert.Equal(2000, image.GetProperty("8995").GetProperty("15").GetInt32());
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 })
            foreach (int allowed in new[] { 0, 3000, 5000 })
            {
                string sample = $"basis-{allowed}-25";
                var basisKit = CheckPartnerKit(sample, title, FormReply(sample, ""));
                var data = basisKit.GetProperty("lines");
                var register = basisKit.GetProperty("lossRecords").EnumerateArray().ToArray();
                Assert.Equal(2, register.Length);
                Assert.All(register, row => Assert.Equal(5000-allowed, row.GetProperty("BasisSuspended").GetInt32()));
                Assert.Equal(allowed > 0, data.TryGetProperty("8582", out _));
                Assert.Equal(8000 - allowed, data.GetProperty("E").GetProperty("41").GetInt32());
            }
    }
}
