using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("expense-llc25", -19200, 0, 0, 0)]
    [InlineData("expense-family25", 105000, 1520, 0, 0)]
    [InlineData("expense-full25", 103480, 4520, 0, 480)]
    [InlineData("expense-excess25", 108000, 0, 280, 200)]
    [InlineData("expense-zero25", 108000, 0, 480, 0)]
    [InlineData("expense-turn25", 108180, 0, 0, 480)]
    [InlineData("expense-profit25", 108180, 0, 300, 180)]
    public void Finance2025AnnualLossChecksTaxReclassificationAndRejectsAlteredAmounts(
        string sample, int stateIncome, int loss, int excess, int adjustment)
    {
        var reply = FormReply(sample, sample switch
        {
            "expense-excess25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:0:0|basis=north:primary:5000:200:200:0:0:0:4520:0:480:280,0|annual=480,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=7800 9=107800 10=0 11a=107800 11b=107800 12e=31500 13b=0 14=31500 15=76300 16=8682 18=8682 19=0 21=0 22=8682 23=0 24=8682 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3318
                S1 3=0 5=7800 10=7800 15=0 26=0
                E PAg=200 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=7800 41=7800 29ah=8000 29ak=0 29bg=200 29bi=0 30=8000 31=200
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=107800 sub=0 add=200 agi=108000 deduction=11412 basis=96588 regular=2866 credits=306 health=0 other=0 tax=2560 paid=1800 over=0 due=760 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "expense-family25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|elm:spouse,north:primary|0|pal|caLoss=birch:28769:3231,elm:spouse:1231:289|basis=elm:spouse:12000:7000:2000:0:0:1520:10000:0:480:0,0|annual=480,0
                CA-E/1 2 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                8812 1=105000 2d=0 3=105000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=8346 14=4400 16a=0
                1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=4400 21=4400 22=3946 23=0 24=3946 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=8054
                S1 3=0 5=-15000 10=-15000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=25625 Bdays=310 Buse=0 B3=24000 B12=5000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=12000 B21=12000 PAg=4375 PAh=0 PAi=0 PAk=0 PBg=0 PBh=3000 PBi=0 PBk=0 23a=48000 23c=54000 23d=8000 23e=68000 24=12000 25=25625 26=-13625 32=-1375 41=-15000 29ah=3000 29ak=0 29bg=4375 29bi=0 30=3000 31=4375
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=1256 health=0 other=0 tax=1430 paid=1800 over=370 due=0 wages=120000 withheld=1800 dependents=2 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "expense-full25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:4520:0|basis=north:primary:5000:6000:6000:0:0:4520:0:1000:480:0,0|annual=480,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=3000 9=103000 10=0 11a=103000 11b=103000 12e=31500 13b=0 14=31500 15=71500 16=8106 18=8106 19=0 21=0 22=8106 23=0 24=8106 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3894
                S1 3=0 5=3000 10=3000 15=0 26=0
                E PAg=5000 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=3000 41=3000 29ah=8000 29ak=0 29bg=5000 29bi=0 30=8000 31=5000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=103000 sub=0 add=480 agi=103480 deduction=11412 basis=92068 regular=2596 credits=306 health=0 other=0 tax=2290 paid=1800 over=0 due=490 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "expense-llc25" => """
                # 2025 form drafts · business 2025 elm
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-LLC/1 alpha,beta|50,60,60,0,0,0,0,0,0|50,40,40,0,0,0,0,0,0|se=0:18000,-8000:12000|qbi=-12000:0:0,-8000:0:0|close=none:0:0:passive,none:0:0:active|books=25000:5000:-20000:0:0:0:0|annual=480,320
                ```text
                CSWEET-2025/1
                1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=50000 23=-20000 K1=-20000 K4c=0 9=0 11=0 12=0 13=49200 14=800 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
                K1 1=-12000 4c=0 4a=0 4b=0 L1=15000 L2=0 L3=-12000 L4=0 L5=0 L6=3000
                K1 1=-8000 4c=0 4a=0 4b=0 L1=10000 L2=0 L3=-8000 L4=0 L5=0 L6=2000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
                End of review · business 2025 elm · 1 state worksheets
                """,
            "expense-profit25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|basis=north:primary:300:0:0:0:0:0:0:0:480:300,0|annual=480,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=8000 9=108000 10=0 11a=108000 11b=108000 12e=31500 13b=0 14=31500 15=76500 16=8706 18=8706 19=0 21=0 22=8706 23=0 24=8706 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3294
                S1 3=0 5=8000 10=8000 15=0 26=0
                E PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=8000 41=8000 29ah=8000 29ak=0 29bg=0 29bi=0 30=8000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=108000 sub=0 add=180 agi=108180 deduction=11412 basis=96768 regular=2878 credits=306 health=0 other=0 tax=2572 paid=1800 over=0 due=772 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "expense-turn25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:0:0|basis=north:primary:300:500:500:0:0:0:0:200:480:0,0|annual=480,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=7700 9=107700 10=0 11a=107700 11b=107700 12e=31500 13b=0 14=31500 15=76200 16=8670 18=8670 19=0 21=0 22=8670 23=0 24=8670 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3330
                S1 3=0 5=7700 10=7700 15=0 26=0
                E PAg=300 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=7700 41=7700 29ah=8000 29ak=0 29bg=300 29bi=0 30=8000 31=300
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=107700 sub=0 add=480 agi=108180 deduction=11412 basis=96768 regular=2878 credits=306 health=0 other=0 tax=2572 paid=1800 over=0 due=772 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "expense-zero25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|basis=north:primary:5000:0:0:0:0:0:4520:0:480:480,0|annual=480,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=8000 9=108000 10=0 11a=108000 11b=108000 12e=31500 13b=0 14=31500 15=76500 16=8706 18=8706 19=0 21=0 22=8706 23=0 24=8706 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3294
                S1 3=0 5=8000 10=8000 15=0 26=0
                E PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=8000 41=8000 29ah=8000 29ak=0 29bg=0 29bi=0 30=8000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=108000 sub=0 add=0 agi=108000 deduction=11412 basis=96588 regular=2866 credits=306 health=0 other=0 tax=2560 paid=1800 over=0 due=760 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentException(nameof(sample))
        });
        bool business = sample == "expense-llc25";
        string title = business ? "business 2025 elm" : "personal 2025";
        var kit = CheckPartnerKit(sample, title, reply);
        var docs = kit.GetProperty("lines");
        int Number(string form, string key) => docs.GetProperty(form).GetProperty(key).GetInt32();
        void Reject(string before, string after)
        {
            Assert.Contains(before, reply);
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(before, after)));
        }
        if (business)
        {
            var cash = kit.GetProperty("assembly").GetProperty("cashLoss");
            Assert.Equal(3500, cash.GetProperty("limitBasisPoints").GetInt32());
            Assert.Equal("J2", cash.GetProperty("lossPercent")[0].GetString());
            Assert.Equal("J3", cash.GetProperty("lossPercent")[1].GetString());
            Assert.Equal(50, Number("K1-01", "J0"));
            Assert.Equal(60, Number("K1-01", "J2"));
            Assert.Equal(40, Number("K1-02", "J3"));
            Assert.False(kit.TryGetProperty("cashReview", out _));
            var center = kit.GetProperty("assembly").GetProperty("filingCenter");
            Assert.Equal("e-file", center.GetProperty("electronic").GetString());
            Assert.Equal("Ogden, UT", center.GetProperty("paper").GetString());
            Assert.EndsWith(".f1_8[0]", kit.GetProperty("maps").GetProperty("K1").GetProperty("center")[0].GetString());
            Assert.False(kit.TryGetProperty("centerChoice", out _));
            Assert.False(docs.GetProperty("K1-01").TryGetProperty("center", out _));
            Assert.Equal(-20000, Number("1065", "23"));
            Assert.Equal(-8000, Number("1065", "K14a"));
            Assert.Equal(0, Number("K1-01", "14a"));
            Assert.Equal(-8000, Number("K1-02", "14a"));
            Assert.Equal(-20000, Number("CA568", "M2_3"));
            foreach (string key in new[] { "B23", "K1d", "K21aCA", "M1_9" })
                Assert.Equal(stateIncome, Number("CA568", key));
            Assert.Equal(800, Number("CA568", "K18cd"));
            Assert.Equal(-11520, Number("CAK1-01", "1d"));
            Assert.Equal(-7680, Number("CAK1-02", "1d"));
            Assert.Equal(480, Number("CAK1-01", "18cd"));
            Assert.Equal(320, Number("CAK1-02", "18cd"));
            Reject("|annual=480,320", "|annual=400,400");
            return;
        }
        Assert.Equal(stateIncome, Number("CA540", "17"));
        Assert.Equal(adjustment > 0, docs.TryGetProperty("CAAdj", out _));
        if (adjustment > 0) Assert.Equal(adjustment, Number("CAAdj", "I5C"));
        var row = kit.GetProperty("lossRecords").EnumerateArray().Single(r =>
            r.GetProperty("Activity").GetString() == "Partnership" && r.GetProperty("Jurisdiction").GetString() == "CA");
        Assert.Equal(loss, row.GetProperty("CurrentLoss").GetInt32());
        Assert.Equal(480, row.GetProperty("AnnualTax").GetInt32());
        Assert.Equal(excess, row.GetProperty("ExpenseExcess").GetInt32());
        if (sample == "expense-family25")
        {
            Assert.Equal(4375, Number("E", "PAg"));
            Assert.Equal(1231, row.GetProperty("PassiveAllowed").GetInt32());
            Assert.Equal(289, row.GetProperty("PassiveSuspended").GetInt32());
            Assert.Equal(0, Number("CA3801", "afterTe"));
            Reject("elm:spouse:1231:289", "elm:spouse:1230:290");
        }
        Reject("|annual=480,0", "|annual=481,0");
        Reject("|annual=480,0", "");
        Reject($":480:{excess},0|annual", $":480:{excess+1},0|annual");
        Reject($":480:{excess},0|annual", ",0|annual");
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("loss-earned25", -12000, -8000)]
    [InlineData("loss-exempt25", 0, 0)]
    public void Finance2025SignedBox14RequiresACorrectNetShareAndGrossTotal(string sample, int first, int second)
    {
        const string title = "business 2025 cove";
        const string draft = """
            # 2025 form drafts · business 2025 cove
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|50,60,60,0,0,0,0,0,0|50,40,40,0,0,0,0,0,0|se=-12000:18000,-8000:12000|qbi=-12000:0:0,-8000:0:0|close=none:0:0:passive,none:0:0:active|books=25000:5000:-20000:0:0:0:0
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=50000 23=-20000 K1=-20000 K4c=0 9=0 11=0 12=0 13=50000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
            K1 1=-12000 4c=0 4a=0 4b=0 L1=15000 L2=0 L3=-12000 L4=0 L5=0 L6=3000
            K1 1=-8000 4c=0 4a=0 4b=0 L1=10000 L2=0 L3=-8000 L4=0 L5=0 L6=2000
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 cove · 1 state worksheets
            """;
        var expected = $"|se={first}:18000,{second}:12000";
        var reply = FormReply(sample, draft.Replace("|se=-12000:18000,-8000:12000", expected));
        var lines = CheckPartnerKit(sample, title, reply).GetProperty("lines");
        int Number(string doc, string name) => lines.GetProperty(doc).GetProperty(name).GetInt32();
        Assert.Equal(first + second, Number("1065","K14a"));
        Assert.Equal(30000, Number("1065","K14c"));
        Assert.Equal(first, Number("K1-01","14a"));
        Assert.Equal(second, Number("K1-02","14a"));
        Assert.Equal(18000, Number("K1-01","14c"));
        Assert.Equal(12000, Number("K1-02","14c"));
        foreach (var bad in new[] { "-12000:-18000,0:12000", "12000:18000,0:12000", "-11999:18000,0:12000",
                     "-12000:18000,-8000:10000", "0:30000" })
        {
            Assert.Contains(expected, reply);
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(expected, "|se=" + bad)));
        }
    }
}
