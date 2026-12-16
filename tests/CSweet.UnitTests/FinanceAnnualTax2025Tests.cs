using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static void CheckFilledSet(System.Text.Json.JsonElement kit, string federal, int federalPage, string state, int statePage)
    {
        var policy = kit.GetProperty("assembly").GetProperty("prepared");
        Assert.Equal("filled-agency-v1", policy.GetProperty("method").GetString());
        foreach (var (region, form, page) in new[] { ("federal", federal, federalPage), ("california", state, statePage) })
        {
            var entry = policy.GetProperty(region);
            Assert.Equal(form, entry.GetProperty("form").GetString());
            Assert.Equal(page, entry.GetProperty("signaturePage").GetInt32());
            Assert.True(kit.GetProperty("originals").TryGetProperty(form, out _));
        }
    }

    // The opt-in live and OCR journeys must independently match the control.
    // Build from the actual captured replies, preferring live when both ran.
    private static string LiveWageReply(string sample, string control)
    {
        if (Environment.GetEnvironmentVariable("CSWEET_TAX_LIVE_HANDOFF_2025") != "1")
            return control;
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR")));
        var live = FormReply("live-" + sample, "");
        Assert.NotEmpty(live);
        Assert.Equal(control.ReplaceLineEndings(), live.ReplaceLineEndings());
        return live;
    }

    private static string AnnualHouseholdReply(string sample, string fallback)
    {
        var reply = FormReply(sample, fallback);
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TAX_LINKED_OCR_2025")))
        {
            Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR")));
            var scanned = FormReply("ocr-" + sample, "");
            Assert.NotEmpty(scanned);
            Assert.Equal(reply, scanned);
            reply = scanned;
        }
        return LiveWageReply(sample, reply);
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("north", 3000)]
    [InlineData("south", 2000)]
    public void Finance2025AnnualTaxRebuildsScheduleKAndMemberAmounts(string alias, int service)
    {
        var title = $"business 2025 {alias}";
        var sample = $"annual-{alias}25";
        var reply = AnnualHouseholdReply(sample, alias == "north" ? """
            # 2025 form drafts · business 2025 north
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|se=15000:18000,8000:12000|qbi=12000:0:0,8000:0:0|close=f:3600:120:active,a:2400:80:passive|books=11000:26800:20000:400:300:600:500|annual=480,320
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=3000 16c=0 22=10000 23=20000 K1=20000 K4c=3000 9=0 11=0 12=0 13=6000 14=1000 15=0 17=0 18=0 19=0 20=0 21=0 K4a=3000 K4b=0
            K1 1=12000 4c=3000 4a=3000 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600
            K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 north · 1 state worksheets
            """ : """
            # 2025 form drafts · business 2025 south
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|se=14000:18000,8000:12000|qbi=12000:0:0,8000:0:0|close=f:3600:120:active,a:2400:80:passive|books=11000:26800:20000:400:300:600:500|annual=480,320
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=2000 16c=0 22=10000 23=20000 K1=20000 K4c=2000 9=0 11=0 12=0 13=7000 14=1000 15=0 17=0 18=0 19=0 20=0 21=0 K4a=2000 K4b=0
            K1 1=12000 4c=2000 4a=2000 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600
            K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 south · 1 state worksheets
            """);
        var kit = ServiceKit(title, sample, reply);
        CheckFilledSet(kit, "1065", 1, "CA568", 3);
        var route = kit.GetProperty("assembly").GetProperty("partnershipFiling");
        Assert.Equal(10, route.GetProperty("requiredReturns").GetInt32());
        Assert.Equal("10-point Helvetica Light Standard", route.GetProperty("k1Print").GetString());
        Assert.Equal(100, route.GetProperty("maxPaperPartners").GetInt32());
        var countRule = route.GetProperty("count");
        Assert.Equal("federal-required-calendar-v1", countRule.GetProperty("method").GetString());
        Assert.EndsWith("/CFR-2025-title26-vol20-sec301-6011-3.pdf", countRule.GetProperty("regulation").GetString());
        Assert.False(kit.TryGetProperty("paperBasis", out _));
        var delivery = kit.GetProperty("assembly").GetProperty("memberDelivery");
        Assert.Equal("individual-k1-delivery-v1", delivery.GetProperty("method").GetString());
        Assert.Equal(30, delivery.GetProperty("notifyDays").GetInt32());
        Assert.EndsWith("/i1065s23--2025.pdf#page=2", delivery.GetProperty("exception").GetString());
        Assert.False(kit.TryGetProperty("notice", out _));
        var sheets = kit.GetProperty("assembly").GetProperty("supportingSheets");
        Assert.Equal("identified-llc-statements-v1", sheets.GetProperty("method").GetString());
        Assert.Equal(new[] { "1065", "CA568" },
            sheets.GetProperty("returns").EnumerateArray().Select(value => value.GetString()));
        Assert.EndsWith("i1065--2025.pdf#page=10", sheets.GetProperty("federal").GetString());
        Assert.EndsWith("2025-568-booklet.html", sheets.GetProperty("california").GetString());
        Assert.False(kit.TryGetProperty("authorized", out _));
        var comparison = kit.GetProperty("assembly").GetProperty("nonfarmAllocation");
        Assert.Equal("review-gross-shares-v1", comparison.GetProperty("method").GetString());
        Assert.EndsWith("i1065--2025.pdf#page=44", comparison.GetProperty("source").GetString());
        var earnings = kit.GetProperty("assembly").GetProperty("nonfarmEarnings");
        Assert.Equal(30000m, kit.GetProperty("lines").GetProperty("1065")
            .GetProperty(earnings.GetProperty("totalGross").GetString()!).GetDecimal());
        Assert.Equal(18000m, kit.GetProperty("lines").GetProperty("K1-01")
            .GetProperty(earnings.GetProperty("gross").GetString()!).GetDecimal());
        Assert.False(kit.TryGetProperty("reviewedGross", out _));
        var policy = kit.GetProperty("assembly").GetProperty("businessActivity");
        Assert.Equal("single-ordinary-trade-v1", policy.GetProperty("method").GetString());
        Assert.Equal("AJ*", policy.GetProperty("marker").GetString());
        Assert.Equal("STMT", policy.GetProperty("reference").GetString());
        Assert.Contains("2025", policy.GetProperty("source").GetString());
        var k1 = kit.GetProperty("maps").GetProperty("K1");
        Assert.EndsWith("f1_93[0]", k1.GetProperty("codeAJ")[0].GetString());
        Assert.EndsWith("f1_94[0]", k1.GetProperty("statementAJ")[0].GetString());
        Assert.False(kit.TryGetProperty("activityShares", out _));
        Assert.False(kit.TryGetProperty("obligations", out _));
        Assert.False(kit.TryGetProperty("signer", out _));
        var obligations = kit.GetProperty("assembly").GetProperty("obligations");
        Assert.Equal("recognized-payments-v1", obligations.GetProperty("method").GetString());
        Assert.Equal("X*", obligations.GetProperty("marker").GetString());
        Assert.EndsWith("c1_10[0]", k1.GetProperty("obligation")[0].GetString());
        Assert.EndsWith("f1_95[0]", k1.GetProperty("codeX")[0].GetString());
        Assert.EndsWith("f1_96[0]", k1.GetProperty("statementX")[0].GetString());
        var contact = kit.GetProperty("maps").GetProperty("CA568");
        Assert.Equal("Form 568 - 3033", contact.GetProperty("phone")[0].GetString());
        Assert.Equal("Form 568 - 3032", contact.GetProperty("email")[0].GetString());
        Assert.False(kit.TryGetProperty("zero704", out _));
        var stateK1 = kit.GetProperty("maps").GetProperty("CAK1");
        Assert.EndsWith("f1_32[0]", k1.GetProperty("net704Begin")[0].GetString());
        Assert.EndsWith("f1_33[0]", k1.GetProperty("net704End")[0].GetString());
        Assert.EndsWith("1045B CB", stateK1.GetProperty("memberObligation")[0].GetString());
        Assert.EndsWith("2006A", stateK1.GetProperty("net704Begin")[0].GetString());
        Assert.EndsWith("2006B", stateK1.GetProperty("net704End")[0].GetString());
        var filing = kit.GetProperty("assembly").GetProperty("partnershipFiling");
        Assert.Equal(10, filing.GetProperty("requiredReturns").GetInt32());
        Assert.Equal(100, filing.GetProperty("maxPaperPartners").GetInt32());
        Assert.Equal("Ogden, UT 84201-0011", filing.GetProperty("federal")[2].GetString());
        Assert.Equal("Sacramento, CA 94257-0501", filing.GetProperty("withPayment")[2].GetString());
        Assert.Equal("Sacramento, CA 94257-0500", filing.GetProperty("withoutPayment")[2].GetString());
        var activities = kit.GetProperty("assembly").GetProperty("activityCodes").GetProperty("labels");
        Assert.Equal("Janitorial Services", activities.GetProperty("common").GetProperty("561720").GetString());
        Assert.False(activities.GetProperty("common").TryGetProperty("541611", out _));
        Assert.Equal("Optical Goods Retailers", activities.GetProperty("california").GetProperty("445130").GetString());
        Assert.Equal("Optical Goods Retailers", activities.GetProperty("federal").GetProperty("456130").GetString());
        var guides = kit.GetProperty("assembly").GetProperty("memberInstructions");
        var originals = kit.GetProperty("assembly").GetProperty("originals");
        Assert.Equal("paired-xfdf-v1", originals.GetProperty("method").GetString());
        Assert.EndsWith("/i1065--2025.pdf", originals.GetProperty("US").GetString());
        Assert.EndsWith("/2025-568-booklet.html", originals.GetProperty("CA").GetString());
        Assert.Contains(guides.GetProperty("federal").GetProperty("sections").EnumerateArray(),
            row => row[0].GetString() == "activity" && row[2].GetString()!.Contains("Form 461"));
        Assert.Equal("member-instructions-v1", guides.GetProperty("method").GetString());
        Assert.Contains("2025", guides.GetProperty("federal").GetProperty("source").GetString());
        Assert.Contains("2025", guides.GetProperty("california").GetProperty("source").GetString());
        var lines = kit.GetProperty("lines");
        void Amount(string form, string line, decimal expected) =>
            Assert.Equal(expected, lines.GetProperty(form).GetProperty(line).GetDecimal());
        if (alias == "south")
        {
            var reassigned = FormReply("allocate-south25",
                reply.Replace("|se=14000:18000,8000:12000", "|se=14000:21000,8000:9000"));
            var corrected = ServiceKit(title, "allocate-south25", reassigned).GetProperty("lines");
            Assert.Equal(21000, corrected.GetProperty("K1-01").GetProperty("14c").GetInt32());
            Assert.Equal(9000, corrected.GetProperty("K1-02").GetProperty("14c").GetInt32());
        }
        Amount("1065", policy.GetProperty("income").GetString()!, 30000);
        Amount("1065", policy.GetProperty("deductions").GetString()!, 10000);
        Amount("1065", "14", 1000);
        Amount("1065", "23", 20000);
        Amount("1065", "M1_9", 20000 + service);
        Amount("CA568", "B21", 9200 - service);
        Amount("CA568", "B22", 9200);
        Amount("CA568", "B23", 20800);
        Amount("CA568", "K1b", 20000);
        Amount("CA568", "K1c", 800);
        Amount("CA568", "K1d", 20800);
        Amount("CA568", "K18cd", 800);
        Amount("CA568", "K21aFed", 20000 + service);
        Amount("CA568", "K21aCA", 20800 + service);
        Amount("CA568", "K21active", 12480 + service);
        Amount("CA568", "K21passive", 8320);
        Amount("CA568", "M1_4c", 800);
        Amount("CA568", "M1_9", 20800 + service);
        Amount("CA568", "M2_3", 20000);
        Amount("CA568", "M2_9", 26000);
        Amount("CAK1-01", "1b", 12000);
        Amount("CAK1-01", "1c", 480);
        Amount("CAK1-01", "1d", 12480);
        Amount("CAK1-01", "18cd", 480);
        Amount("CAK1-02", "1c", 320);
        Amount("CAK1-02", "1d", 8320);
        Assert.False(lines.GetProperty("CAK1-01").TryGetProperty("1e", out _));
        foreach (var bad in new[] { "", "|annual=480", "|annual=320,480", "|annual=481,319",
            "|annual=480,321", "|annual=0480,320", "|annual=480,320|annual=480,320" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
                reply.Replace("|annual=480,320", bad)));
    }

    private const string AnnualHome = """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|2|build=7:330000,7:330000|earn=15000,14000|services=12000:3000,12000:2000|annual=480,480
            CA-E/1 2 120000.00,16500.00,120000.00,1800.00
            ```text
            CSWEET-2025/1
            SE-primary 2=15000 3=15000 4a=13853 4c=13853 6=13853 8d=120000 9=56100 10=1718 11=402 12=2120 13=1060
            SE-spouse 2=14000 3=14000 4a=12929 4c=12929 6=12929 8d=0 9=176100 10=1603 11=375 12=1978 13=989
            8995 B1=10940 B2=11011 2=21951 3=0 4=21951 5=4390 6=0 7=0 8=0 9=0 10=4390 11=140451 12=0 13=140451 14=28090 15=4390 16=0 17=0
            8812 1=171951 2d=0 3=171951 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=19761.42 14=4400 16a=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=54000 9=174000 10=2049 11a=171951 11b=171951 12e=31500 13a=4390 13b=0 14=35890 15=136061 16=19761.42 18=19761.42 19=4400 21=4400 22=15361.42 23=4098 24=19459.42 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 37=2959.42
            S1 3=0 5=54000 10=54000 15=2049 26=2049
            S2 4=4098 11=0 12=0 21=4098
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=180 Buse=0 B3=24000 B12=3000 B14=1000 B18=5500 B16=1200 B17=200 B9=600 B13=0 B20=11500 B21=12500 PAg=0 PAh=0 PAi=0 PAk=15000 PBg=0 PBh=0 PBi=0 PBk=14000 23a=48000 23c=6000 23d=11000 23e=23000 24=25000 25=0 26=25000 32=29000 41=54000 29ah=0 29ak=29000 29bg=0 29bi=0 30=29000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=171951 sub=0 add=960 agi=172911 deduction=11412 basis=161499 regular=7897 credits=1256 health=0 other=0 tax=6641 paid=1800 over=0 due=4841 wages=120000 withheld=1800 dependents=2 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """;

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData(false, "rental-qbi25", 9390, 1859)]
    [InlineData(true, "rental-allocate25", 6890, 2409)]
    public void Finance2025RebuildsEachRentalAndMemberQbiRow(bool allocated, string sample, int deduction, int due)
    {
        var source = allocated ? AllocatedHome() : AnnualHome;
        var choices = allocated ? "birch:no,loft:162" : "birch:162,loft:162";
        var tail = "|qbiRent=" + choices;
        string fallback = source.ReplaceLineEndings("\n").Replace("|2|build=", (allocated ? "|3" : "|4") + "|build=")
            .Replace("\nCA-E/1", tail + "\nCA-E/1")
            .Replace(" 2=21951", (allocated ? " B3=12500" : " B3=12500 B4=12500") + " 2=21951")
            .Replace("21951", allocated ? "34451" : "46951").Replace("4390", allocated ? "6890" : "9390")
            .Replace("35890", allocated ? "38390" : "40890").Replace("136061", allocated ? "133561" : "131061")
            .Replace("19761.42", allocated ? "19211.42" : "18661.42").Replace("15361.42", allocated ? "14811.42" : "14261.42")
            .Replace("19459.42", allocated ? "18909.42" : "18359.42").Replace("2959.42", allocated ? "2409.42" : "1859.42");
        Assert.Contains(tail + "\nCA-E/1", fallback);
        var reply = FormReply(sample, fallback);
        var kit = ServiceKit("personal 2025", sample, reply);
        CheckFilledSet(kit, "1040", 2, "CA540", 6);
        Assert.Equal(new[] { 15000, 14000 }, kit.GetProperty("memberEarnings").EnumerateArray().Select(v => v.GetInt32()));
        Assert.Equal(new[] { "K1", "CAK1" }, kit.GetProperty("memberTemplates").GetProperty("originals").EnumerateObject().Select(v => v.Name));
        Assert.False(kit.GetProperty("originals").TryGetProperty("K1", out _));
        var filing = kit.GetProperty("assembly").GetProperty("memberFiling");
        Assert.Equal("consistent-llc-k1-v1", filing.GetProperty("method").GetString());
        Assert.Equal("CA540-568", filing.GetProperty("statement").GetString());
        Assert.Contains("i1065sk1--2025", filing.GetProperty("federal").GetString());
        Assert.Contains("/2025/2025-568-k-1-instructions", filing.GetProperty("california").GetString());
        Assert.False(kit.TryGetProperty("entityFilings", out _));
        var match = kit.GetProperty("assembly").GetProperty("memberMatch");
        Assert.Equal("positive-ordinary-statements-v5", match.GetProperty("method").GetString());
        var distributions = match.GetProperty("distributions");
        Assert.Equal("year-end-cash-v1", distributions.GetProperty("method").GetString());
        Assert.Equal("D", distributions.GetProperty("debtCode").GetString());
        Assert.Equal("StatementA", match.GetProperty("statement").GetString());
        Assert.Equal("CAReceipts", match.GetProperty("receipts").GetString());
        var templates = kit.GetProperty("memberTemplates");
        Assert.Equal(10, templates.GetProperty("qbiRows").GetArrayLength());
        Assert.Equal("ActivityAJ", templates.GetProperty("businessActivity").GetProperty("member").GetString());
        Assert.Equal("ObligationX", templates.GetProperty("obligations").GetProperty("member").GetString());
        Assert.Equal(new[] { !allocated, true }, kit.GetProperty("rentalQbi").EnumerateArray().Select(x => x.GetBoolean()));
        var lines = kit.GetProperty("lines");
        Assert.Equal(12500, lines.GetProperty("8995").GetProperty("B3").GetInt32());
        Assert.Equal(deduction, lines.GetProperty("1040").GetProperty("13a").GetInt32());
        Assert.Equal(due, lines.GetProperty("1040").GetProperty("37").GetInt32());
        Assert.Equal(4841, lines.GetProperty("CA540").GetProperty("114").GetInt32());
        foreach (string changed in new[] { tail + tail, "|qbiRent=birch:162", "|qbiRent=birch:no,loft:no",
            "|qbiRent=loft:162,birch:no", "|qbiRent=birch:162,loft:auto" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", reply.Replace(tail, changed)));
        // Keep line 2 and all downstream tax amounts unchanged.
        string member = allocated ? "11054" : "10940";
        var swapped = reply.Replace("B1=" + member, "B1=12500").Replace("B3=12500", "B3=" + member);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", swapped));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025KeepsSuspendedRentalLossOutOfForm8995()
    {
        const string sample = "rental-qbi-loss25";
        var reply = FormReply(sample, """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch||1|pal|qbiRent=birch:162
            CA-E/1 0 120000.00,12000.00,120000.00,1800.00
            ```text
            CSWEET-2025/1
            8995 B1=-15000 2=-15000 3=0 4=0 5=0 6=0 7=0 8=0 9=0 10=0 11=73500 12=0 13=73500 14=14700 15=0 16=15000 17=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13a=0 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
            S1 3=0 5=-15000 10=-15000 15=0 26=0
            E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=15000 23a=24000 23c=49000 23d=4000 23e=56000 24=0 25=15000 26=-15000
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """);
        var lines = ServiceKit("personal 2025", sample, reply).GetProperty("lines");
        Assert.Equal(-32000, lines.GetProperty("E").GetProperty("A21").GetInt32());
        Assert.Equal(15000, lines.GetProperty("E").GetProperty("A22").GetInt32());
        Assert.Equal(-15000, lines.GetProperty("8995").GetProperty("B1").GetInt32());
        Assert.Equal(15000, lines.GetProperty("8995").GetProperty("16").GetInt32());
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025",
            reply.Replace("-15000 2=-15000", "-32000 2=-32000").Replace("16=15000", "16=32000")));
    }

    private static string AllocatedHome()
    {
        const string gross = "|qbiGross=north:primary:18000,south:primary:21000";
        int start = AnnualHome.IndexOf("SE-primary ", StringComparison.Ordinal);
        int end = AnnualHome.IndexOf("8995 B1=", StringComparison.Ordinal);
        return (AnnualHome[..start] +
            "SE-primary 2=29000 3=29000 4a=26782 4c=26782 6=26782 8d=120000 9=56100 10=3321 11=777 12=4098 13=2049\n" + AnnualHome[end..])
            .Replace("annual=480,480", "annual=480,480" + gross)
            .Replace("south:spouse", "south:primary").Replace("B1=10940 B2=11011", "B1=11054 B2=10897");
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025OneScheduleSeReconcilesEveryForm8995RowAndRecipient()
    {
        const string sample = "allocate25";
        const string gross = "|qbiGross=north:primary:18000,south:primary:21000";
        var fallback = AllocatedHome();
        var reply = FormReply(sample, fallback);
        var kit = ServiceKit("personal 2025", sample, reply);
        Assert.Equal(new[] { 18000, 21000 }, kit.GetProperty("memberGross").EnumerateArray().Select(n => n.GetInt32()));
        var lines = kit.GetProperty("lines");
        Assert.False(lines.TryGetProperty("SE-spouse", out _));
        Assert.Equal(2049, lines.GetProperty("SE-primary").GetProperty("13").GetInt32());
        Assert.Equal(11054, lines.GetProperty("8995").GetProperty("B1").GetInt32());
        Assert.Equal(10897, lines.GetProperty("8995").GetProperty("B2").GetInt32());
        Assert.Equal(4390, lines.GetProperty("1040").GetProperty("13a").GetInt32());
        Assert.Equal(172911, lines.GetProperty("CA540").GetProperty("17").GetInt32());
        foreach (var broken in new[] {
            reply.Replace("B1=11054 B2=10897", "B1=10897 B2=11054"),
            reply.Replace("B1=11054 B2=10897", "B1=11055 B2=10896"),
            reply.Replace(gross, gross.Replace("primary:21000", "primary:20000")),
            reply.Replace(gross, gross.Replace("north:primary", "north:spouse")),
            reply.Replace(gross, gross.Replace("north:primary:18000,", "")),
            reply.Replace(gross, gross.Replace("21000", "0")),
            reply.Replace(gross, gross + gross)
        })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", broken));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025AnnualTaxAddsOnlyTheConfirmedCaliforniaK1Shares()
    {
        const string sample = "annual-household25";
        const string linked = "|qbiMembers=north:primary,south:spouse";
        var reply = AnnualHouseholdReply(sample, AnnualHome.Replace("|annual=480,480", "|annual=480,480" + linked));
        Assert.Contains(linked, reply);
        // Reversing the two qualified amounts changes neither the deduction
        // nor the tax. Each must match its own member and deductible SE tax.
        foreach (var broken in new[] {
            reply.Replace("B1=10940 B2=11011", "B1=11011 B2=10940"),
            reply.Replace("B1=10940 B2=11011", "B1=10939 B2=11012"),
            reply.Replace(linked, "|qbiMembers=south:spouse,north:primary"),
            reply.Replace(linked, "|qbiMembers=north:primary"),
            reply.Replace(linked, "|qbiMembers=north:primary,south:primary"),
            reply.Replace(linked, linked + linked),
            reply.Replace(linked, "|qbiGross=north:primary:18000,south:spouse:18000" + linked)
        })
        {
            Assert.NotEqual(reply, broken);
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", broken));
        }
        // The extra dollar leaves both SE tax computations unchanged. A single
        // W-2 still cannot supply wages to both spouses.
        var duplicate = reply.Replace("8d=0 9=176100", "8d=1 9=176099");
        Assert.NotEqual(reply, duplicate);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", duplicate));
        var kit = ServiceKit("personal 2025", sample, reply);
        Assert.True(kit.GetProperty("linkedQbi").GetBoolean());
        var lines = kit.GetProperty("lines");
        void Amount(string form, string line, decimal expected) =>
            Assert.Equal(expected, lines.GetProperty(form).GetProperty(line).GetDecimal());
        Assert.False(lines.TryGetProperty("A", out _));
        Amount("1040", "11b", 171951);
        Amount("1040", "37", 2959);
        // California business exclusion starts from the two actual Schedule E
        // activities and the household deduction, never the QBI total.
        var policy = kit.GetProperty("assembly").GetProperty("minimumTax").GetProperty("california");
        Assert.Equal("positive-schedule-e-v1", policy.GetProperty("businessExclusion").GetProperty("method").GetString());
        Amount("E", "A3", 24000);
        Amount("E", "B3", 24000);
        Amount("E", "A21", 12500);
        Amount("E", "B21", 12500);
        Amount("E", "32", 29000);
        Amount("S1", "15", 2049);
        Amount("CAAdj", "I5", 54000);
        Amount("CAAdj", "I5C", 960);
        Amount("CAAdj", "I10C", 960);
        Amount("CAAdj", "I27C", 960);
        Amount("CA540", "13", 171951);
        Amount("CA540", "16", 960);
        Amount("CA540", "17", 172911);
        Amount("CA540", "114", 4841);
        foreach (var broken in new[] {
            reply.Replace("|annual=480,480", ""), reply.Replace("annual=480,480", "annual=159,801"),
            reply.Replace("south:spouse", "north:spouse"), reply.Replace("add=960", "add=480"),
            reply.Replace("agi=172911", "agi=171951"), reply.Replace("annual=480,480", "annual=960")
        })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", broken));
    }
}
