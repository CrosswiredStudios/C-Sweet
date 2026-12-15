using System.IO.Compression;
using CSweet.TaxEngine.Forms;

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
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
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
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|close=none:0:120:passive,none:0:80:passive|books=11000:30800:20000:1000:800:0:0")
            .Replace("K1 1=12000 4c=0 4a=0 4b=0", "K1 1=12000 4c=0 4a=0 4b=0 L1=6000 L2=0 L3=12000 L4=0 L5=0 L6=18000")
            .Replace("K1 1=8000 4c=0 4a=0 4b=0", "K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=0 L3=8000 L4=0 L5=0 L6=12000"));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string page = reader.ReadToEnd();
        Assert.NotNull(archive.GetEntry("B1.pdf"));
        Assert.Contains("\"B1\":{\"percent0\":60}", page);
        // Test the inclusive cutoff using a different ownership dimension than profit.
        var equalCapital = reply.Replace("|60,60,60,", "|60,60,50,").Replace("|40,40,40,", "|40,40,50,");
        Assert.NotEqual(reply, equalCapital);
        using var second = new ZipArchive(new MemoryStream(ReturnForms2026.CreateOfficialTransfer(title, equalCapital)));
        using var guide = new StreamReader(second.GetEntry("Start.html")!.Open());
        Assert.Contains("\"B1\":{\"percent0\":60,\"percent1\":50}", guide.ReadToEnd());
        // A related pair can cross the threshold even when all direct
        // percentages are below it. Keep a blank original for that private step.
        const string half = "K1 1=6000 4c=0 4a=0 4b=0 L1=3000 L2=0 L3=6000 L4=0 L5=0 L6=9000";
        var split = reply.Replace("alpha,beta|60,60,60,0,0,0,0,600,480",
                "alpha,amber,beta|30,30,30,0,0,0,0,300,240|30,30,30,0,0,0,0,300,240")
            .Replace("none:0:120:passive", "none:0:60:passive,none:0:60:passive")
            .Replace("K1 1=12000 4c=0 4a=0 4b=0 L1=6000 L2=0 L3=12000 L4=0 L5=0 L6=18000",
                half + "\n" + half);
        using var third = new ZipArchive(new MemoryStream(ReturnForms2026.CreateOfficialTransfer(title, split)));
        Assert.NotNull(third.GetEntry("B1.pdf"));
        using var privateGuide = new StreamReader(third.GetEntry("Start.html")!.Open());
        var contents = privateGuide.ReadToEnd();
        Assert.DoesNotContain("\"B1\":{\"percent0\":", contents);
        Assert.Contains("\"members\":[\"alpha\",\"amber\",\"beta\"]", contents);
        Assert.Contains("\"caAAYes\"", contents);
        Assert.Contains("\"caAANo\"", contents);
        foreach (string amount in new[] { "\"D5\":480", "\"D5\":320", "\"L6\":18000", "\"L6\":12000" })
            Assert.Equal(3, page.Split(amount).Length);
        foreach (var wrong in new[] { reply.Replace("|60,60,", "|60,59,"),
            reply.Replace("|40,40,40,0,0,0,0,400,320", ""), reply.Replace("600,480", "600,-480"),
            reply.Replace("L3=12000", "L3=11000").Replace("L6=18000", "L6=17000") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-members25.zip"), bytes);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesRentalBuildingsAndSelfEmploymentPerSpouse()
    {
        const string title = "personal 2025";
        var reply = FormReply("earnings-official25", """
            # 2025 form drafts · personal 2025
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|2|build=7:330000,10:132000|earn=12000,8000
            CA-E/1 2 120000.00,16500.00,120000.00,1800.00
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=120000 9=56100 10=1374 11=321 12=1695 13=848
            SE-spouse 2=8000 3=8000 4a=7388 4c=7388 6=7388 8d=0 9=176100 10=916 11=214 12=1130 13=565
            8995 B1=11152 B2=7435 2=18587 3=0 4=18587 5=3717 6=0 7=0 8=0 9=0 10=3717 11=136587 12=0 13=136587 14=27317 15=3717 16=0 17=0
            8812 1=168087 2d=0 3=168087 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=19059.4 14=4400 16a=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=49500 9=169500 10=1413 11a=168087 11b=168087 12e=31500 13a=3717 13b=0 14=35217 15=132870 16=19059.4 18=19059.4 19=4400 21=4400 22=14659.4 23=2825 24=17484.4 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 37=984.4
            S1 3=0 5=49500 10=49500 15=1413 26=1413
            S2 4=2825 11=0 12=0 21=2825
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=80 Buse=0 B3=24000 B12=3000 B14=1000 B18=1000 B16=1200 B17=200 B9=600 B13=0 B20=7000 B21=17000 PAg=0 PAh=0 PAi=0 PAk=12000 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=6000 23d=6500 23e=18500 24=29500 25=0 26=29500 32=20000 41=49500 29ah=0 29ak=20000 29bg=0 29bi=0 30=20000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=168087 sub=0 add=0 agi=168087 deduction=11412 basis=156675 regular=7448 credits=1256 health=0 other=0 tax=6192 paid=1800 over=0 due=4392 wages=120000 withheld=1800 dependents=2 taxpayers=2
            2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
            Resident reconciliation · joint. Federal AGI 168,087.00 USD less 0.00 USD plus 0.00 USD gives state AGI 168,087.00 USD.
            Deduction 11,412.00 USD · taxable 156,675.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
            Form 540 · line 19 156,675.00 USD · line 31 7,448.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
            Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
            - base · 156,675.00 USD
            - credits · 1,256.00 USD
            - additional · 0.00 USD
            - tax · 6,192.00 USD
            - paid · 1,800.00 USD
            Using your reviewed state liability and payments
            Estimated balance due 4,392.00 USD
            End of review · personal 2025 · 1 state worksheets
            """);
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        foreach (var form in new[] { "1040","CA540","E","S1","S2","8995","8812","SE-primary","SE-spouse","4562-A","4562-B" })
            Assert.NotNull(archive.GetEntry(form + ".pdf"));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string guide = reader.ReadToEnd();
        Assert.Contains("\"19i\":5500", guide);
        Assert.Contains("\"8a\":120000", guide);
        Assert.Contains("\"37\":984", guide);
        Assert.Contains("\"114\":4392", guide);
        foreach (var wrong in new[] { reply.Replace("7:330000", "8:330000"), reply.Replace("Adays=180", "Adays=185"),
            reply.Replace("7:330000", "7:330100"), reply.Replace("10:132000", "10:132000,0"),
            reply.Replace("12000,8000", "8000,12000"), reply.Replace("|earn=12000,8000", ""),
            reply.Replace("8d=120000", "8d=119999"), reply.Replace("10=1374 11=321", "10=1375 11=320"),
            reply.Replace("SE-spouse", "SE-primary"), reply.Replace("13=848", "13=847").Replace("13=565", "13=566") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, "official-earnings25.zip"), bytes);
            File.WriteAllBytes(Path.Combine(folder, "official-cap25.zip"),
                ReturnForms2026.CreateOfficialTransfer(title, FormReply("cap-official25", "")));
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-earnings25.zip"),
                    ReturnForms2026.CreateOfficialTransfer(title, FormReply("ocr-earnings25", "")));
        }
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesBox14WithScheduleKAndEveryMember()
    {
        const string title = "business 2025 north";
        var reply = FormReply("se-north-official25", OfficialReply("north")
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|se=12000:18000,8000:12000"));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string guide = reader.ReadToEnd();
        Assert.Null(archive.GetEntry("B1.pdf"));
        Assert.Contains("\"K14a\":20000", guide);
        Assert.Contains("\"K14c\":30000", guide);
        Assert.Contains("\"14c\":18000", guide);
        foreach (string wrong in new[] { "12000:18001,8000:12000", "8000:18000,12000:12000", "12000:30000",
            "12000:10000,8000:20000", "012000:18000,8000:12000", "12000:18000,8000:12000|se=" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
                reply.Replace("12000:18000,8000:12000", wrong)));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-payroll25.zip"), bytes);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025CarriesTheWholePartnershipRosterIntoTheOfflineKit()
    {
        var names = Enumerable.Range(0, 32).Select(i => $"owner{(char)('a'+i/26)}{(char)('a'+i%26)}").ToArray();
        const string title = "business 2025 studio";
        const string line = "K1 1=1000 4c=0 4a=0 4b=0";
        var fallback = OfficialReply("north").ReplaceLineEndings("\n")
            .Replace("business 2025 north", title)
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 " + string.Join(',', names) + "|ftb=600:0:0:200")
            .Replace("=30000", "=42000").Replace("=20000", "=32000")
            .Replace("K1 1=12000 4c=0 4a=0 4b=0\nK1 1=8000 4c=0 4a=0 4b=0",
                string.Join('\n', Enumerable.Repeat(line, names.Length)));
        var reply = FormReply("roster-official25", fallback);
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(32, archive.Entries.Count(x => x.Name.StartsWith("K1-")));
        Assert.Equal(32, archive.Entries.Count(x => x.Name.StartsWith("CAK1-")));
        Assert.NotNull(archive.GetEntry("B2.pdf"));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        const string source = "<script type=\"application/json\" id=\"source\">";
        var page = reader.ReadToEnd();
        using var payload = System.Text.Json.JsonDocument.Parse(page.Split(source)[1].Split("</script>")[0]);
        Assert.Equal(new[] { "CA3588", "CA3522" }, payload.RootElement.GetProperty("vouchers").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(archive.Entries, entry => entry.Name is "CA3588.pdf" or "CA3522.pdf");
        var review = payload.RootElement.GetProperty("partnershipReview");
        Assert.Equal(2025, review.GetProperty("year").GetInt32());
        Assert.Equal(5, review.GetProperty("revision").GetInt32());
        var notices = review.GetProperty("partnerNotice");
        Assert.Equal("domestic-small-v1", notices.GetProperty("method").GetString());
        Assert.Equal("2026-08-17", notices.GetProperty("extendedLast").GetString());
        Assert.Contains("2025 Schedule K-3", notices.GetProperty("notice")[0].GetString());
        Assert.Contains("PartnerNotice.page(data,person,i)", page);
        var statements = review.GetProperty("attachmentRows");
        Assert.Equal(10, statements.GetProperty("qbi").GetArrayLength());
        Assert.Equal("11", statements.GetProperty("caOther")[0][0].GetString());
        Assert.Contains("memberBundle(data,docs,p,i)", page);
        Assert.Equal(50, review.GetProperty("limits").GetProperty("reportOwnershipAtPercent").GetInt32());
        Assert.Equal(250000, review.GetProperty("limits").GetProperty("receiptsBelow").GetInt32());
        Assert.Equal(34, review.GetProperty("scheduleB").GetArrayLength());
        Assert.Equal(32, review.GetProperty("form568").GetArrayLength());
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            reply.Replace("ownerbf|", "ownerbf,ownerbg|")));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-roster25.zip"), bytes);
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("annual-due25", 0, 800)]
    [InlineData("fee-due25", 1000, 700)]
    public void Finance2025KeepsUnpaidLlcTaxAndFeeSeparate(string sample, int paid, int due)
    {
        const string title = "business 2025 north";
        // Vary the activity and the payment worksheet of the harness's two-member LLC.
        // Keep net profit and both K-1s unchanged.
        string original = OfficialReply("north");
        string packet = paid == 0
            ? original.Replace("paid=800 over=0 due=0", "paid=0 over=0 due=800")
            : original.Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|ftb=800:200:0:0")
                      .Replace("=30000 ", "=300000 ").Replace("=10000 ", "=280000 ")
                      .Replace("fee=0 tax=800 paid=800 over=0 due=0", "fee=900 tax=1700 paid=1000 over=0 due=700");
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, packet);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        const string source = "<script type=\"application/json\" id=\"source\">";
        using var payload = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd().Split(source)[1].Split("</script>")[0]);
        var ca = payload.RootElement.GetProperty("lines").GetProperty("CA568");
        Assert.Equal(due, ca.GetProperty("21").GetInt32());
        Assert.Equal(paid, ca.GetProperty("14").GetInt32());
        Assert.Equal(800, ca.GetProperty("3").GetInt32());
        Assert.Equal(paid == 0 ? 0 : 900, ca.GetProperty("2").GetInt32());
        Assert.Throws<InvalidDataException>(() =>
            ReturnForms2026.CreateOfficialTransfer(title, packet.Replace($"due={due}", "due=1")));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), bytes);
    }

    private static string OfficialReply(string sample)
    {
        string marker = sample is "north" or "south" ? "CA-LLC/1 alpha,beta" :
            "CA-ROWS/1 birch,loft|north:primary,south:spouse|" + (sample == "qbi" ? 2 : 0) +
            "|build=h2024:5:110000:sl:2500,h2024:5:110000:sl:2500\nCA-E/1 2 120000.00,16500.00,120000.00,1800.00";
        return FormReply(sample + "-official25",
            Reply2025(sample + "25").Replace("Tax rules ·", marker + "\nTax rules ·"));
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("household", "personal 2025", 5)]
    [InlineData("qbi", "personal 2025", 6)]
    [InlineData("north", "business 2025 north", 7)]
    [InlineData("south", "business 2025 south", 7)]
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
            Assert.Null(archive.GetEntry("B2.pdf"));
            Assert.Equal(sample == "qbi", archive.GetEntry("8995.pdf") != null);
            Assert.Contains("\"41\":48000", page);
            Assert.Contains("\"Remaining\":103500", page);
            Assert.Null(archive.GetEntry("4562-A.pdf"));
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
                reply.Replace("110000:sl:2500", "110000:sl:2499")));
            Assert.Contains("\"114\":4384", page);
            Assert.Contains(sample == "qbi" ? "\"35a\":1922" : "\"35a\":1042", page);
        }
        else
        {
            foreach (string form in new[] { "1065", "K1-01", "K1-02", "CA568", "CAK1-01", "CAK1-02", "B2" })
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

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025SeparatesPriorBuildingAndStructuralAdditionsOnForm4562()
    {
        const string title = "personal 2025";
        var reply = FormReply("improvements25", """
            # 2025 form drafts · personal 2025
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|2|build=7:330000:12:66000,h2021:10:99000:sl:11550~2022:7:33000:table:2950+7:33000+10:13200|earn=12000,8000
            CA-E/1 2 120000.00,16500.00,120000.00,1800.00
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=120000 9=56100 10=1374 11=321 12=1695 13=848
            SE-spouse 2=8000 3=8000 4a=7388 4c=7388 6=7388 8d=0 9=176100 10=916 11=214 12=1130 13=565
            8995 B1=11152 B2=7435 2=18587 3=0 4=18587 5=3717 6=0 7=0 8=0 9=0 10=3717 11=132037 12=0 13=132037 14=26407 15=3717 16=0 17=0
            8812 1=163537 2d=0 3=163537 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=18058.4 14=4400 16a=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=44950 9=164950 10=1413 11a=163537 11b=163537 12e=31500 13a=3717 13b=0 14=35217 15=128320 16=18058.4 18=18058.4 19=4400 21=4400 22=13658.4 23=2825 24=16483.4 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 34=16.6
            S1 3=0 5=44950 10=44950 15=1413 26=1413
            S2 4=2825 11=0 12=0 21=2825
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5600 A16=1200 A19=200 A9=600 A13=0 A20=11600 A21=12400 Bdays=80 Buse=0 B3=24000 B12=3000 B14=1000 B18=5450 B16=1200 B17=200 B9=600 B13=0 B20=11450 B21=12550 PAg=0 PAh=0 PAi=0 PAk=12000 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=6000 23d=11050 23e=23050 24=24950 25=0 26=24950 32=20000 41=44950 29ah=0 29ak=20000 29bg=0 29bi=0 30=20000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=163537 sub=0 add=0 agi=163537 deduction=11412 basis=152125 regular=7025 credits=1256 health=0 other=0 tax=5769 paid=1800 over=0 due=3969 wages=120000 withheld=1800 dependents=2 taxpayers=2
            2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
            Resident reconciliation · joint. Federal AGI 163,537.00 USD less 0.00 USD plus 0.00 USD gives state AGI 163,537.00 USD.
            Deduction 11,412.00 USD · taxable 152,125.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
            Form 540 · line 19 152,125.00 USD · line 31 7,025.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
            Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
            - base · 152,125.00 USD
            - credits · 1,256.00 USD
            - additional · 0.00 USD
            - tax · 5,769.00 USD
            - paid · 1,800.00 USD
            Using your reviewed state liability and payments
            Estimated balance due 3,969.00 USD
            End of review · personal 2025 · 1 state worksheets
            """);
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string guide = reader.ReadToEnd();
        Assert.Contains("\"19iSecond\":100", guide);
        Assert.Contains("\"A19\":200", guide);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            reply.Replace("A19=200", "A19=201")));
        Assert.Contains("\"17\":4800", guide);
        Assert.Contains("\"22\":5450", guide);
        Assert.Contains("\"Remaining\":83850", guide);
        Assert.Contains("\"Accumulated\":4150", guide);
        foreach (string invalid in new[] { "33000:table:2951", "33000:ads:2950", "33000:table:0",
            "33000:table:2950+2:10", "33000:table:2950~", "33000:table:2950+" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
                reply.Replace("33000:table:2950", invalid)));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            reply.Replace("2022:7:33000:table:2950", "2021:7:33000:sl:4150")));
        // A saved 0.24 transfer can still be reopened without inferring historical basis.
        Assert.NotEmpty(ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(
            "h2021:10:99000:sl:11550~2022:7:33000:table:2950+7:33000+10:13200", "2021:10:132000:7:33000:10:13200")));
        foreach (string change in new[] { "7:330000:12:66001,2021:10:132000:7:33000:10:13200:2:90",
            "7:330000:12:66000,2025:10:132000:7:33000:10:13200", "7:330000:6:66000,0",
            "7:330000:13:66000,0", "7:330000:12:66000,1996:10:132000:7:33000:10:13200",
            "7:330000:12:66000,2021:10:132000:7:33000:10:1320", "7:330000:12:66000",
            "7:330000:12:66000,2021:10:130000:7:33000:10:13200", "7:330000:12:66000,2021:10:132000:7:33000:10:013200" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
                reply.Replace("7:330000:12:66000,h2021:10:99000:sl:11550~2022:7:33000:table:2950+7:33000+10:13200", change)));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, "official-improvements25.zip"), bytes);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-improvements25.zip"),
                    ReturnForms2026.CreateOfficialTransfer(title, FormReply("ocr-improvements25", "")));
        }
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025BindsStatementAToEachReviewedK1()
    {
        const string title = "business 2025 north", amounts = "12000:0:9000,8000:0:6000";
        var reply = FormReply("statement-official25", OfficialReply("north")
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|se=12000:18000,8000:12000|qbi=" + amounts));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        Assert.Contains("\"statements\":[{\"Ordinary\":12000,\"Wages\":0,\"Ubia\":9000},{\"Ordinary\":8000,\"Wages\":0,\"Ubia\":6000}]", reader.ReadToEnd());
        foreach (var change in new[] { "12000:0:9000", "8000:0:6000,12000:0:9000", "12000:0:9000,8000:0:-1",
            "12000:0:9000,8000:0:1.1", "12000:0:9000,8000:0:6000|qbi=" + amounts, "12000:0:9000,8000:0:6000:2" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(amounts, change)));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-statement25.zip"), bytes);
    }

    private const string OperatingEvidence = "|other=advertising:100,bank:200,insurance:300,legal:400,office:500,professional:600,software:700,travel:800,utilities:900";
    private static string OperatingReply() => FormReply("operating-official25", OfficialReply("north")
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta" + OperatingEvidence + "|annual=0")
            .Replace("11=0 12=0 13=10000 14=0", "11=1000 12=0 13=2000 14=2500")
            .Replace("20=0 21=0", "20=0 21=4500"));

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesOperatingExpensesOnBothEntityReturns()
    {
        const string title = "business 2025 north";
        const string marker = OperatingEvidence;
        var reply = OperatingReply();
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        var text = reader.ReadToEnd();
        using var payload = System.Text.Json.JsonDocument.Parse(text.Split("id=\"source\">")[1].Split("</script>")[0]);
        var lines = payload.RootElement.GetProperty("lines");
        var expenses = payload.RootElement.GetProperty("operatingCosts");
        Assert.Equal(9, expenses.EnumerateObject().Count());
        Assert.Equal(200, expenses.GetProperty("bank").GetInt32());
        Assert.Equal(4500, lines.GetProperty("1065").GetProperty("21").GetInt32());
        Assert.Equal(10000, lines.GetProperty("CA568").GetProperty("B21").GetInt32());
        Assert.Equal(20000, lines.GetProperty("CA568").GetProperty("B23").GetInt32());
        foreach (var invalid in new[] { "", marker + marker, marker.Replace("bank", "banking"),
            marker.Replace("bank:200", "bank:201"), marker.Replace("bank:200", "bank:0200"),
            marker.Replace("bank:200", "bank:100,bank:100"), marker.Replace("bank:200", "bank:200.00"),
            marker.Replace("bank:200", "bank:200,legal:0"), marker.Replace("bank:200", "bank:-200"),
            marker.Replace("advertising:100,bank:200", "bank:200,advertising:100") })
            Assert.Throws<InvalidDataException>(() =>
                ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(marker, invalid)));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            OfficialReply("north").Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta" + marker)));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-operating25.zip"), bytes);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesBooksAndSeparatesCashFromDebtRelief()
    {
        const string title = "business 2025 north";
        const string close = "|close=f:3600:120:active,a:2400:80:passive";
        const string books = "|books=11000:26800:20000:400:300:600:500";
        var reply = FormReply("books-official25", OfficialReply("north")
            .Replace("CA-LLC/1 alpha,beta", "CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320" +
                "|se=12000:18000,8000:12000|qbi=12000:0:0,8000:0:0" + close + books)
            .Replace("K1 1=12000 4c=0 4a=0 4b=0", "K1 1=12000 4c=0 4a=0 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600")
            .Replace("K1 1=8000 4c=0 4a=0 4b=0", "K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400"));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        var text = reader.ReadToEnd();
        const string marker = "<script type=\"application/json\" id=\"source\">";
        using var data = System.Text.Json.JsonDocument.Parse(text.Split(marker)[1].Split("</script>")[0]);
        var assembly = data.RootElement.GetProperty("assembly");
        Assert.Equal(2025, assembly.GetProperty("year").GetInt32());
        Assert.Equal(new[] { "1065", "K1", "B1", "B2" }, assembly.GetProperty("federal").EnumerateArray()
            .Select(row => row.GetProperty("kind").GetString()));
        Assert.Equal("StatementA", assembly.GetProperty("federal")[1].GetProperty("memberStatement").GetString());
        Assert.Equal(7, assembly.GetProperty("state")[0].GetProperty("pages").GetInt32());
        Assert.True(assembly.GetProperty("state")[1].GetProperty("perMember").GetBoolean());
        Assert.Equal("CA568-B21", assembly.GetProperty("stateStatements")[0].GetString());
        Assert.Equal("CAReceipts", assembly.GetProperty("state")[1].GetProperty("memberStatement").GetString());
        var receiptRule = assembly.GetProperty("memberReceipts");
        Assert.Equal("year-end-interest-v1", receiptRule.GetProperty("method").GetString());
        Assert.Equal("See attached", receiptRule.GetProperty("marker").GetString());
        var memberMap = data.RootElement.GetProperty("maps").GetProperty("CAK1");
        Assert.Equal(new[] { "Sch K-1 (568) Form - 3089", "Sch K-1 (568) Form - 3090" },
            receiptRule.GetProperty("columns").EnumerateArray().Select(k => memberMap.GetProperty(k.GetString()!)[0].GetString()));
        Assert.False(data.RootElement.TryGetProperty("memberReceipts", out _));
        Assert.Contains("MemberReceipts.mount", text);
        Assert.DoesNotContain("__OFFLINE_MEMBER_RECEIPTS__", text);
        Assert.False(assembly.TryGetProperty("federalCopyExceptions", out _));
        Assert.Contains("TaxPdf.printSets(data,docs,retained,attachments)", text);
        foreach (var key in new[] { "\"M2_1\":10000", "\"M2_2a\":2000", "\"M2_6a\":6000", "\"M2_9\":26000",
            "\"M1_9\":20000", "\"L14d\":26800", "\"L22d\":26800", "\"L21d\":26000", "\"assets\":26800" })
            Assert.Equal(3, text.Split(key).Length);
        Assert.Contains("Form 1065 · Schedule B", text);
        Assert.Contains("\"scheduleB4Yes\"", text);
        var form = data.RootElement.GetProperty("maps").GetProperty("1065");
        Assert.EndsWith(".c5_2[0]", form.GetProperty("K16b")[0].GetString());
        Assert.False(data.RootElement.GetProperty("lines").GetProperty("1065").TryGetProperty("K16b", out _));
        Assert.Contains("PartnerNotice.apply(data,docs,notice,add)", text);
        Assert.Contains("\"scheduleB33No\"", text);
        Assert.Contains("\"scheduleB33Count\"", text);
        Assert.Contains("\"caI1No\"", text);
        Assert.Contains("\"caGG1Yes\"", text);
        Assert.NotNull(archive.GetEntry("B2.pdf"));
        Assert.DoesNotContain("Test LLC", text);
        Assert.Contains("\"pr_phone\"", text);
        Assert.DoesNotContain("5595550100", text);
        Assert.Contains("\"K19a\":6200", text);
        Assert.Contains("\"K19aCA\":6200", text);
        Assert.Contains("\"19F\":3600", text);
        Assert.Contains("\"19D\":120", text);
        Assert.Contains("\"19A\":2400", text);
        Assert.Contains("\"19D\":80", text);
        foreach (var wrong in new[] { reply.Replace(books, ""), reply.Replace(close, ""), reply.Replace(close + books, ""),
            reply.Replace(close, close+close), reply.Replace(books, books+books), reply.Replace(close+books, books+close),
            reply.Replace("26800:", "26801:"), reply.Replace("11000:", "11001:"), reply.Replace(":400:300:", ":401:300:"),
            reply.Replace("3600:120", "3600:80").Replace("2400:80", "2400:120"), reply.Replace("a:2400", "none:2400"),
            reply.Replace("f:3600", "g:3600"), reply.Replace("f:3600", "f:3599"), reply.Replace(":active,", ":other,"),
            reply.Replace("|qbi=12000:0:0", "|qbi=12000:0:9000"),
            reply.Replace("26800:20000", "26800:19999"), reply.Replace(":600:500", ":600:500:0") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, "official-books25.zip"), bytes);

        const string payment = "|ftb=500:100:50:400";
        var election = FormReply("election-official25", reply.Replace(books, books + payment)
            .Replace("paid=800 over=0 due=0", "paid=1050 over=250 due=0"));
        var withCredit = ReturnForms2026.CreateOfficialTransfer(title, election);
        using var kit = new ZipArchive(new MemoryStream(withCredit));
        using var read = new StreamReader(kit.GetEntry("Start.html")!.Open());
        var page = read.ReadToEnd();
        Assert.Contains("\"llcPayments\":[500,100,50,400]", page);
        Assert.Contains("\"19\":250", page);
        foreach (var invalid in new[] { payment + payment, "|ftb=500:100:50:401", "|ftb=500:100:450",
            "|ftb=500:100:450:0:0", "|ftb=-50:600:100:400", "|ftb=0500:100:50:400" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, election.Replace(payment, invalid)));
        var due = election.Replace(payment, "|ftb=200:0:0:0").Replace("paid=1050 over=250", "paid=200 over=0").Replace("paid=200 over=0 due=0", "paid=200 over=0 due=600");
        using var balance = new ZipArchive(new MemoryStream(ReturnForms2026.CreateOfficialTransfer(title, due)));
        using var dueGuide = new StreamReader(balance.GetEntry("Start.html")!.Open());
        Assert.Contains("\"21\":600", dueGuide.ReadToEnd());
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } destination)
            File.WriteAllBytes(Path.Combine(destination, "official-election25.zip"), withCredit);
    }
}
