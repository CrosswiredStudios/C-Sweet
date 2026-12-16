using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("direct-loss25", 111320, 0, -8000)]
    [InlineData("direct-same25", 123717, 565, null)]
    [InlineData("direct-split25", 123152, 1695, -8000)]
    [InlineData("direct-cancel25", 120000, 0, null)]
    [InlineData("direct-small25", 120300, 0, null)]
    [InlineData("direct-zero25", 123152, 1695, null)]
    [InlineData("direct-exempt25", 112000, 0, null)]
    public void Finance2025NonpassiveChecksEachEarnerAndBlocksAlteredLosses(
        string sample, int stateIncome, int seTax, int? spouse)
    {
        const string title = "personal 2025";
        var reply = FormReply(sample, sample switch
        {
            "direct-cancel25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:primary,west:primary|0|earn=-8000,8000|basis=cove:primary:8000:8400:8600:100:500:8000:0:200:active,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=0 3=0 4a=0 4c=0
                1040 status=2 1a=120000 1z=120000 2b=0 8=0 9=120000 10=0 11a=120000 11b=120000 12e=31500 13b=0 14=31500 15=88500 16=10146 18=10146 19=0 21=0 22=10146 23=0 24=10146 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=1854
                S1 3=0 5=0 10=0 15=0 26=0
                E PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8000 32=0 41=0 29ah=0 29ak=8000 29bg=0 29bi=8000 30=8000 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=120000 sub=0 add=0 agi=120000 deduction=11412 basis=108588 regular=3585 credits=306 health=0 other=0 tax=3279 paid=1800 over=0 due=1479 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-exempt25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:primary|0|earn=0|basis=cove:primary:8000:8100:8100:0:100:active
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-8000 9=112000 10=0 11a=112000 11b=112000 12e=31500 13b=0 14=31500 15=80500 16=9186 18=9186 19=0 21=0 22=9186 23=0 24=9186 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2814
                S1 3=0 5=-8000 10=-8000 15=0 26=0
                E PAg=0 PAh=0 PAi=8000 PAk=0 32=-8000 41=-8000 29ah=0 29ak=0 29bg=0 29bi=8000 30=0 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=112000 sub=0 add=0 agi=112000 deduction=11412 basis=100588 regular=3105 credits=306 health=0 other=0 tax=2799 paid=1800 over=0 due=999 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-loss25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|cove:spouse,west:primary|2|pal|earn=-8000,0|caLoss=birch:10400:21600,loft:2600:5400|basis=cove:spouse:8000:10000:10000:0:0:7680:0:2000:320:0:active,0|annual=320,0
                CA-E/1 2 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-spouse 2=-8000 3=-8000 4a=-8000 4c=-8000
                8995 B1=-8000 B2=12000 2=4000 3=0 4=4000 5=800 6=0 7=0 8=0 9=0 10=800 11=79500 12=0 13=79500 14=15900 15=800 16=0 17=0
                8812 1=111000 2d=0 3=111000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=8970 14=4400 16a=0
                1040 status=2 1a=120000 1z=120000 2b=0 8=-9000 9=111000 10=0 11a=111000 11b=111000 12e=31500 13a=800 13b=0 14=32300 15=78700 16=8970 18=8970 19=4400 21=4400 22=4570 23=0 24=4570 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=7430
                S1 3=0 5=-9000 10=-9000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=10400 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=2600 PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=12000 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=13000 26=-13000 32=4000 41=-9000 29ah=0 29ak=12000 29bg=0 29bi=8000 30=12000 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=111000 sub=0 add=320 agi=111320 deduction=11412 basis=99908 regular=3064 credits=1256 health=0 other=0 tax=1808 paid=1800 over=0 due=8 wages=120000 withheld=1800 dependents=2 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-same25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:primary,west:primary|0|earn=-8000,12000|basis=cove:primary:8000:8400:8600:100:500:8000:0:200:active,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=4000 3=4000 4a=3694 4c=3694 6=3694 8d=120000 9=56100 10=458 11=107 12=565 13=283
                1040 status=2 1a=120000 1z=120000 2b=0 8=4000 9=124000 10=283 11a=123717 11b=123717 12e=31500 13b=0 14=31500 15=92217 16=10590 18=10590 19=0 21=0 22=10590 23=565 24=11155 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=845
                S1 3=0 5=4000 10=4000 15=283 26=283
                S2 4=565 11=0 12=0 21=565
                E PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=12000 32=4000 41=4000 29ah=0 29ak=12000 29bg=0 29bi=8000 30=12000 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=123717 sub=0 add=0 agi=123717 deduction=11412 basis=112305 regular=3808 credits=306 health=0 other=0 tax=3502 paid=1800 over=0 due=1702 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-small25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:primary,west:primary|0|earn=-8000,8300|basis=cove:primary:8000:8400:8600:100:500:8000:0:200:active,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=300 3=300 4a=277 4c=277
                1040 status=2 1a=120000 1z=120000 2b=0 8=300 9=120300 10=0 11a=120300 11b=120300 12e=31500 13b=0 14=31500 15=88800 16=10182 18=10182 19=0 21=0 22=10182 23=0 24=10182 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=1818
                S1 3=0 5=300 10=300 15=0 26=0
                E PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8300 32=300 41=300 29ah=0 29ak=8300 29bg=0 29bi=8000 30=8300 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=120300 sub=0 add=0 agi=120300 deduction=11412 basis=108888 regular=3603 credits=306 health=0 other=0 tax=3297 paid=1800 over=0 due=1497 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-split25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:spouse,west:primary|0|earn=-8000,12000|basis=cove:spouse:8000:8400:8600:100:500:8000:0:200:active,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=120000 9=56100 10=1374 11=321 12=1695 13=848
                SE-spouse 2=-8000 3=-8000 4a=-8000 4c=-8000
                1040 status=2 1a=120000 1z=120000 2b=0 8=4000 9=124000 10=848 11a=123152 11b=123152 12e=31500 13b=0 14=31500 15=91652 16=10524 18=10524 19=0 21=0 22=10524 23=1695 24=12219 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 37=219
                S1 3=0 5=4000 10=4000 15=848 26=848
                S2 4=1695 11=0 12=0 21=1695
                E PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=12000 32=4000 41=4000 29ah=0 29ak=12000 29bg=0 29bi=8000 30=12000 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=123152 sub=0 add=0 agi=123152 deduction=11412 basis=111740 regular=3774 credits=306 health=0 other=0 tax=3468 paid=1800 over=0 due=1668 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "direct-zero25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |cove:spouse,west:primary|0|earn=0,12000|basis=cove:spouse:8000:8400:8600:100:500:8000:0:200:active,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=120000 9=56100 10=1374 11=321 12=1695 13=848
                1040 status=2 1a=120000 1z=120000 2b=0 8=4000 9=124000 10=848 11a=123152 11b=123152 12e=31500 13b=0 14=31500 15=91652 16=10524 18=10524 19=0 21=0 22=10524 23=1695 24=12219 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 37=219
                S1 3=0 5=4000 10=4000 15=848 26=848
                S2 4=1695 11=0 12=0 21=1695
                E PAg=0 PAh=0 PAi=8000 PAk=0 PBg=0 PBh=0 PBi=0 PBk=12000 32=4000 41=4000 29ah=0 29ak=12000 29bg=0 29bi=8000 30=12000 31=8000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=123152 sub=0 add=0 agi=123152 deduction=11412 basis=111740 regular=3774 credits=306 health=0 other=0 tax=3468 paid=1800 over=0 due=1668 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        });
        var kit = CheckPartnerKit(sample, title, reply);
        var docs = kit.GetProperty("lines");
        int Number(string form, string key) => docs.GetProperty(form).GetProperty(key).GetInt32();
        void Reject(string from, string to)
        {
            Assert.Contains(from, reply);
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(from, to)));
        }
        Assert.Equal(stateIncome, Number("CA540", "17"));
        Assert.Equal(8000, Number("E", "PAi"));
        Assert.Equal(0, Number("E", "PAg"));
        Assert.Equal(8000, Number("E", "31"));
        Assert.Equal(seTax, docs.TryGetProperty("S2", out _) ? Number("S2", "4") : 0);
        Assert.Equal(spouse != null, docs.TryGetProperty("SE-spouse", out _));
        if (spouse != null)
        {
            Assert.Equal(spouse.Value, Number("SE-spouse", "4c"));
            Assert.False(docs.GetProperty("SE-spouse").TryGetProperty("6", out _));
            Reject("4c=-8000", "4c=-7388");
            Reject("SE-spouse", "SE-primary");
        }
        var rows = kit.GetProperty("lossRecords").EnumerateArray()
            .Where(x => x.GetProperty("Alias").GetString() == "cove").ToArray();
        Assert.Equal(2, rows.Length);
        foreach (var row in rows)
        {
            bool state = row.GetProperty("Jurisdiction").GetString() == "CA";
            Assert.Equal(state && sample == "direct-loss25" ? 7680 : 8000, row.GetProperty("NonpassiveAllowed").GetInt32());
            Assert.Equal(0, row.GetProperty("PassiveAllowed").GetInt32());
            Assert.Equal(0, row.GetProperty("PassiveSuspended").GetInt32());
        }
        if (sample == "direct-loss25")
        {
            Assert.Equal(13000, Number("E", "25"));
            Assert.Equal(-9000, Number("E", "41"));
            Assert.Equal(-8000, Number("CA3801", "after2d"));
            Assert.Equal(-7680, Number("CA3801", "after2c"));
            Assert.Equal(320, Number("CAAdj", "I5C"));
            Assert.Equal(800, Number("8995", "15"));
        }
        else Assert.False(docs.TryGetProperty("8582", out _));
        if (sample is "direct-small25" or "direct-cancel25")
        {
            Assert.Equal(sample == "direct-small25" ? 277 : 0, Number("SE-primary", "4c"));
            Assert.False(docs.GetProperty("SE-primary").TryGetProperty("12", out _));
        }
        Reject(":active", "");
        Reject("PAi=8000", "PAi=7999");
        Reject("|earn=", "|earn=0,");
        if (reply.Contains("|earn=-8000")) Reject("|earn=-8000", "|earn=-7999");
    }
}
