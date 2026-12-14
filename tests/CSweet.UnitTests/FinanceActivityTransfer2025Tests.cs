using System.IO.Compression;
using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025RecomputesLossAllocationsAcrossFederalAndCaliforniaForms()
    {
        const string title = "personal 2025";
        var reply = FormReply("loss-official25", """
            # 2025 form drafts · personal 2025
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 4 · 1210A570C1D2EA70576DFF1BD2427122C2706ADEA736EEDDAF752AE252492D3E
            CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal
            CA-E/1 0 120000.00,12000.00,120000.00,1800.00
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            1040 status=2 1a=120000 1z=120000 2b=0 8=-3000 9=117000 10=0 11a=117000 11b=117000 12e=31500 13b=0 14=31500 15=85500 16=9786 18=9786 19=0 21=0 22=9786 23=0 24=9786 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2214
            S1 3=0 5=-3000 10=-3000 15=0 26=0
            E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=18400 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=4600 PAg=0 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=23000 26=-23000 32=20000 41=-3000 29ah=12000 29ak=8000 29bg=0 29bi=0 30=20000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=117000 sub=0 add=0 agi=117000 deduction=11412 basis=105588 regular=3405 credits=306 health=0 other=0 tax=3099 paid=1800 over=0 due=1299 wages=120000 withheld=1800 dependents=0 taxpayers=2
            2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
            Resident reconciliation · joint. Federal AGI 117,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 117,000.00 USD.
            Deduction 11,412.00 USD · taxable 105,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
            Form 540 · line 19 105,588.00 USD · line 31 3,405.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
            Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
            - base · 105,588.00 USD
            - credits · 306.00 USD
            - additional · 0.00 USD
            - tax · 3,099.00 USD
            - paid · 1,800.00 USD
            Using your reviewed state liability and payments
            Estimated balance due 1,299.00 USD
            End of review · personal 2025 · 1 state worksheets
            """);
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        foreach (var form in new[] { "1040", "CA540", "E", "S1", "8582", "CA3801" })
            Assert.NotNull(archive.GetEntry(form + ".pdf"));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        var page = reader.ReadToEnd();
        Assert.Contains("\"VIIITb\":17000", page);
        Assert.Contains("\"VIIITc\":23000", page);
        Assert.Contains("\"afterTc\":-3000", page);
        Assert.Contains("\"35a\":2214", page);
        Assert.Contains("\"114\":1299", page);
        // A shifted allocation still adds up. Validate the property rows independently.
        foreach (var wrong in new[] { reply.Replace("|pal", ""),
            reply.Replace("A22=18400", "A22=18401").Replace("B22=4600", "B22=4599"),
            reply.Replace("A12=49000", "A12=48000") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-loss25.zip"), bytes);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025MatchesLiabilitiesAndTaxCapitalToBothMemberCopies()
    {
        const string title = "business 2025 north";
        var reply = FormReply("members-official25", OfficialReply("north")
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320")
            .Replace("K1 1=12000 4c=0 4a=0 4b=0", "K1 1=12000 4c=0 4a=0 4b=0 L1=6000 L2=0 L3=12000 L4=0 L5=0 L6=18000")
            .Replace("K1 1=8000 4c=0 4a=0 4b=0", "K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=0 L3=8000 L4=0 L5=0 L6=12000"));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string page = reader.ReadToEnd();
        foreach (string amount in new[] { "\"D5\":480", "\"D5\":320", "\"L6\":18000", "\"L6\":12000" })
            Assert.Equal(3, page.Split(amount).Length);
        foreach (var wrong in new[] { reply.Replace("|60,60,", "|60,59,"),
            reply.Replace("|40,40,40,0,0,0,0,400,320", ""), reply.Replace("600,480", "600,-480"),
            reply.Replace("L3=12000", "L3=11000").Replace("L6=18000", "L6=17000") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-members25.zip"), bytes);
    }

    private static string OfficialReply(string sample)
    {
        string marker = sample is "north" or "south" ? "CA-LLC/1 alpha,beta" :
            "CA-ROWS/1 birch,loft|north:primary,south:spouse|" + (sample == "qbi" ? 2 : 0) +
            "\nCA-E/1 2 120000.00,16500.00,120000.00,1800.00";
        return FormReply(sample + "-official25",
            Reply2025(sample + "25").Replace("Tax rules ·", marker + "\nTax rules ·"));
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("household", "personal 2025", 5)]
    [InlineData("qbi", "personal 2025", 6)]
    [InlineData("north", "business 2025 north", 6)]
    [InlineData("south", "business 2025 south", 6)]
    public void Finance2025TransfersScheduleEAndMatchedEntityCopies(string sample, string title, int forms)
    {
        var reply = OfficialReply(sample);
        Assert.True(ReturnForms2026.HasOfficialTransfer(title, reply));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(forms + 1, archive.Entries.Count);
        using var html = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string page = html.ReadToEnd();
        if (title.StartsWith("personal"))
        {
            Assert.NotNull(archive.GetEntry("E.pdf"));
            Assert.NotNull(archive.GetEntry("S1.pdf"));
            Assert.Equal(sample == "qbi", archive.GetEntry("8995.pdf") != null);
            Assert.Contains("\"41\":48000", page);
            Assert.Contains("\"114\":4384", page);
            Assert.Contains(sample == "qbi" ? "\"35a\":1922" : "\"35a\":1042", page);
        }
        else
        {
            foreach (string form in new[] { "1065", "K1-01", "K1-02", "CA568", "CAK1-01", "CAK1-02" })
                Assert.NotNull(archive.GetEntry(form + ".pdf"));
            Assert.Contains("\"B21\":10000", page);
            Assert.Contains("\"B23\":20000", page);
            Assert.Contains("\"IW7\":30000", page);
            Assert.Contains("\"members\":[\"alpha\",\"beta\"]", page);
            Assert.False(ReturnForms2026.HasOfficialTransfer("personal 2025", reply));
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}25.zip"), bytes);
            if (sample == "qbi" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
            {
                string scan = File.ReadAllText(Path.Combine(folder, "forms-ocr-activity25.txt"));
                var fromPhoto = ReturnForms2026.CreateOfficialTransfer(title, scan);
                using var packet = new ZipArchive(new MemoryStream(fromPhoto));
                using var reader = new StreamReader(packet.GetEntry("Start.html")!.Open());
                string guide = reader.ReadToEnd();
                Assert.Contains("\"35a\":2174", guide);
                Assert.Contains("\"115\":190", guide);
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-activity25.zip"), fromPhoto);
            }
        }
    }

    [Theory]
    [InlineData("qbi","A9=600","A9=601")]
    [InlineData("qbi","Adays=310","Adays=366")]
    [InlineData("qbi","Ause=0","Ause=1")]
    [InlineData("qbi","A20=10000","A20=8000")]
    [InlineData("qbi","birch,loft","loft,loft")]
    [InlineData("qbi","north:primary","<script>")]
    [InlineData("qbi","south:spouse|2","south:spouse|0")]
    [InlineData("qbi","CA-E/1 ","CA-W2/1 ")]
    [InlineData("qbi","23e=20000","23e=18000")]
    [InlineData("qbi","regular=7440","regular=7350")]
    [InlineData("qbi","16=18978","16=18979")]
    [InlineData("north","alpha,beta","alpha")]
    [InlineData("north","annual=800","annual=700")]
    [InlineData("north","revenue=30000","revenue=34000")]
    [InlineData("north","paid=800","paid=850")]
    [InlineData("north","CA nexus llc","CA nexus partnership")]
    [InlineData("north","1=12000 4c","1=11000 4c")]
    public void Finance2025RejectsAlteredActivityPackets(string sample, string before, string after)
    {
        string reply = OfficialReply(sample);
        Assert.Contains(before, reply);
        string title = sample == "north" ? "business 2025 north" : "personal 2025";
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(before, after)));
    }
}
