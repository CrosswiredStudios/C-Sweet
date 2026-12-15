using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("four-loss25", 4, 4, 36000, 36000)]
    [InlineData("five-loss25", 5, 4, 43000, 38000)]
    [InlineData("ca-five-loss25", 4, 5, 38000, 43000)]
    [InlineData("covered-loss25", 4, 4, 26000, 26000)]
    public void Finance2025PassiveCapacityKeepsEachActivityInItsOwnJurisdictionRow(
        string sample, int usRows, int caRows, int usHeld, int caHeld)
    {
        var reply = FormReply(sample, sample switch
        {
            "ca-five-loss25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|ash:primary,bay:spouse,cedar:primary|0|pal|caLoss=birch:12000:20000,loft:3000:5000,ash:primary:0:5000,bay:spouse:0:6000,cedar:primary:0:7000|basis=ash:primary:5000:0:5000:0:0:5000:0:0,bay:spouse:6000:6000:6000:0:0,cedar:primary:7000:7000:7000:0:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
                S1 3=0 5=-15000 10=-15000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=12000 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=3000 PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=0 PCg=0 PCh=0 PCi=0 PCk=0 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=15000 26=-15000 32=0 41=-15000 29ah=0 29ak=0 29bg=0 29bi=0 30=0 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "covered-loss25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|ash:primary,bay:spouse,cedar:primary,dune:spouse|0|pal|basis=ash:primary:5000:5000:5000:0:0,bay:spouse:6000:6000:6000:0:0,cedar:primary:7000:7000:7000:0:0,dune:spouse:8000:8000:8000:0:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-14000 9=106000 10=0 11a=106000 11b=106000 12e=31500 13b=0 14=31500 15=74500 16=8466 18=8466 19=0 21=0 22=8466 23=0 24=8466 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3534
                S1 3=0 5=-14000 10=-14000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=23000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=30000 A21=-6000 A22=6000 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=8000 PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=0 PCg=0 PCh=0 PCi=0 PCk=0 PDg=0 PDh=0 PDi=0 PDk=0 23a=48000 23c=48000 23d=8000 23e=62000 24=0 25=14000 26=-14000 32=0 41=-14000 29ah=0 29ak=0 29bg=0 29bi=0 30=0 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=106000 sub=0 add=0 agi=106000 deduction=11412 basis=94588 regular=2746 credits=306 health=0 other=0 tax=2440 paid=1800 over=0 due=640 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "five-loss25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|ash:primary,bay:spouse,cedar:primary|0|pal|caLoss=birch:12000:20000,loft:3000:5000,ash:primary:0:0,bay:spouse:0:6000,cedar:primary:0:7000|basis=ash:primary:5000:5000:0:0:0:0:5000:0,bay:spouse:6000:6000:6000:0:0,cedar:primary:7000:7000:7000:0:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
                S1 3=0 5=-15000 10=-15000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=12000 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=3000 PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=0 PCg=0 PCh=0 PCi=0 PCk=0 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=15000 26=-15000 32=0 41=-15000 29ah=0 29ak=0 29bg=0 29bi=0 30=0 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "four-loss25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|ash:primary,bay:spouse|0|pal|basis=ash:primary:5000:5000:5000:0:0,bay:spouse:6000:6000:6000:0:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
                S1 3=0 5=-15000 10=-15000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=12000 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=3000 PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=0 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=15000 26=-15000 32=0 41=-15000 29ah=0 29ak=0 29bg=0 29bi=0 30=0 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentException(nameof(sample))
        });
        const string title = "personal 2025";
        var kit = ServiceKit(title, sample, reply);
        // Agency activity names are supplied only in the private review.
        // The agent handoff contains aliases and a separate map for every row.
        Assert.False(kit.TryGetProperty("shortName", out _));
        Assert.Equal("birch", kit.GetProperty("properties")[0].GetString());
        Assert.Equal("ash:primary", kit.GetProperty("owners")[0].GetString());
        var records = kit.GetProperty("lossRecords").EnumerateArray().ToArray();
        Assert.Equal(2*(2+kit.GetProperty("owners").GetArrayLength()), records.Length);
        foreach (var (region, target) in new[] { ("US", usHeld), ("CA", caHeld) })
        {
            var entries = records.Where(row => row.GetProperty("Jurisdiction").GetString() == region).ToArray();
            Assert.Equal(target, entries.Sum(row => row.GetProperty("PassiveSuspended").GetInt32()));
            Assert.Equal(2, entries.Count(row => row.GetProperty("Activity").GetString() == "Rental" &&
                row.GetProperty("ClosingBasis").ValueKind == System.Text.Json.JsonValueKind.Null));
        }
        var docs = kit.GetProperty("lines");
        bool covered = sample == "covered-loss25";
        int allowed = covered ? 14000 : 15000;
        Assert.Equal(-allowed, docs.GetProperty("E").GetProperty("41").GetInt32());
        Assert.Equal(120000 - allowed, docs.GetProperty("CA540").GetProperty("17").GetInt32());
        Assert.False(docs.TryGetProperty("CAAdj", out _));
        foreach (var (form, rows, held) in new[] { ("8582", usRows, usHeld), ("CA3801", caRows, caHeld) })
        {
            var pal = docs.GetProperty(form);
            var map = kit.GetProperty("maps").GetProperty(form);
            foreach (string part in new[] { "VII", "VIII" })
            {
                var labels = Enumerable.Range(0, rows).Select(i => part + i + "n").ToArray();
                Assert.All(labels, label => Assert.False(pal.TryGetProperty(label, out _)));
                Assert.Equal(rows, labels.Select(label => map.GetProperty(label)[0].GetString()).Distinct().Count());
            }
            Assert.Equal(allowed, pal.GetProperty("VITc").GetInt32());
            Assert.Equal(held, pal.GetProperty("VIITc").GetInt32());
            Assert.Equal(held, pal.GetProperty("VIIITb").GetInt32());
            Assert.Equal(covered ? 0 : allowed, pal.GetProperty("VIIITc").GetInt32());
            Assert.Equal(covered ? 5000 : 20000, pal.GetProperty("VII0c").GetInt32());
            Assert.False(pal.TryGetProperty("VII" + rows + "c", out _));
            Assert.False(pal.TryGetProperty("VIII" + rows + "c", out _));
            var last = covered ? 8000 : sample == "four-loss25" ? 6000 : 7000;
            Assert.Equal(last, pal.GetProperty("VII" + (rows-1) + "c").GetInt32());
            Assert.Equal(last, pal.GetProperty("VIII" + (rows-1) + "b").GetInt32());
            Assert.Equal(0, pal.GetProperty("VIII" + (rows-1) + "c").GetInt32());
        }
        if (sample != "four-loss25") return;
        // Two more fully suspended partners change neither AGI. Both schedules
        // would overflow. Reject the transfer before writing an incomplete form.
        var overflow = reply.Replace("bay:spouse|0|pal", "bay:spouse,cedar:primary,dune:spouse|0|pal")
            .Replace("bay:spouse:6000:6000:6000:0:0", "bay:spouse:6000:6000:6000:0:0,cedar:primary:7000:7000:7000:0:0,dune:spouse:8000:8000:8000:0:0")
            .Replace("PBk=0 23a=", "PBk=0 PCg=0 PCh=0 PCi=0 PCk=0 PDg=0 PDh=0 PDi=0 PDk=0 23a=");
        Assert.NotEqual(overflow, reply);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, overflow));
    }
}
