using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("split-state25", 0, 2000)]
    [InlineData("split-us25", 3000, 0)]
    [InlineData("split-higher25", 2000, 6000)]
    [InlineData("split-closing25", 8000, 7000)]
    [InlineData("split-mixed25", 7000, 2000)]
    public void Finance2025CaliforniaBasisReconcilesTheCashLedgerBeforePassiveLosses(string sample, int federal, int california)
    {
        var reply = FormReply(sample, sample switch
        {
            "split-closing25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:5000:0|basis=north:primary:5000:8000:7000:1000:1000:5000:0:2000,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=3000 9=103000 10=0 11a=103000 11b=103000 12e=31500 13b=0 14=31500 15=71500 16=8106 18=8106 19=0 21=0 22=8106 23=0 24=8106 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3894
                S1 3=0 5=3000 10=3000 15=0 26=0
                E PAg=5000 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=3000 41=3000 29ah=8000 29ak=0 29bg=5000 29bi=0 30=8000 31=5000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=103000 sub=0 add=0 agi=103000 deduction=11412 basis=91588 regular=2566 credits=306 health=0 other=0 tax=2260 paid=1800 over=0 due=460 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "split-higher25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:5000:0|basis=north:primary:5000:2000:6000:1000:1000:5000:0:1000,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=6000 9=106000 10=0 11a=106000 11b=106000 12e=31500 13b=0 14=31500 15=74500 16=8466 18=8466 19=0 21=0 22=8466 23=0 24=8466 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3534
                S1 3=0 5=6000 10=6000 15=0 26=0
                E PAg=2000 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=6000 41=6000 29ah=8000 29ak=0 29bg=2000 29bi=0 30=8000 31=2000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=106000 sub=3000 add=0 agi=103000 deduction=11412 basis=91588 regular=2566 credits=306 health=0 other=0 tax=2260 paid=1800 over=0 due=460 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "split-mixed25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal|caLoss=birch:27750:4250,south:spouse:2250:750|prior=birch:0:0,loft:0:0,north:primary:0:0,south:spouse:1000:1000|basis=0,south:spouse:12000:7000:2000:0:0:2000:10000:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-15000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
                S1 3=0 5=-15000 10=-15000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=25200 Bdays=310 Buse=0 B3=24000 B12=5000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=12000 B21=12000 PAg=0 PAh=3000 PAi=0 PAk=0 PBg=4800 PBh=0 PBi=0 PBk=0 23a=48000 23c=54000 23d=8000 23e=68000 24=12000 25=25200 26=-13200 32=-1800 41=-15000 29ah=3000 29ak=0 29bg=4800 29bi=0 30=3000 31=4800
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=0 agi=105000 deduction=11412 basis=93588 regular=2686 credits=306 health=0 other=0 tax=2380 paid=1800 over=0 due=580 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "split-state25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:2000:0|basis=north:primary:5000:0:2000:1000:1000:2000:3000:0,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=8000 9=108000 10=0 11a=108000 11b=108000 12e=31500 13b=0 14=31500 15=76500 16=8706 18=8706 19=0 21=0 22=8706 23=0 24=8706 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3294
                S1 3=0 5=8000 10=8000 15=0 26=0
                E PAg=0 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=8000 41=8000 29ah=8000 29ak=0 29bg=0 29bi=0 30=8000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=108000 sub=2000 add=0 agi=106000 deduction=11412 basis=94588 regular=2746 credits=306 health=0 other=0 tax=2440 paid=1800 over=0 due=640 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "split-us25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:primary,south:spouse|0|pal|caLoss=north:primary:0:0|basis=north:primary:5000:3000:0:1000:1000:0:5000:0,0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=5000 9=105000 10=0 11a=105000 11b=105000 12e=31500 13b=0 14=31500 15=73500 16=8346 18=8346 19=0 21=0 22=8346 23=0 24=8346 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3654
                S1 3=0 5=5000 10=5000 15=0 26=0
                E PAg=3000 PAh=0 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 32=5000 41=5000 29ah=8000 29ak=0 29bg=3000 29bi=0 30=8000 31=3000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=105000 sub=0 add=3000 agi=108000 deduction=11412 basis=96588 regular=2866 credits=306 health=0 other=0 tax=2560 paid=1800 over=0 due=760 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentException(nameof(sample))
        });
        const string title = "personal 2025";
        var kit = ServiceKit(title, sample, reply);
        var docs = kit.GetProperty("lines");
        decimal Read(string form, string key) => docs.GetProperty(form).GetProperty(key).GetDecimal();
        Assert.True(kit.GetProperty("differingBasis").GetBoolean());
        Assert.False(kit.GetProperty("differingPrior").GetBoolean());
        bool mixed = sample == "split-mixed25";
        int loss = mixed ? 12000 : 5000;
        int us = Math.Min(federal, loss), ca = Math.Min(california, loss);
        var basis = kit.GetProperty("basis")[mixed ? 1 : 0];
        Assert.Equal(loss-us, basis.GetProperty("Held").GetInt32());
        Assert.Equal(federal-us, basis.GetProperty("Closing").GetInt32());
        var records = kit.GetProperty("lossRecords").EnumerateArray().ToArray();
        Assert.Equal(mixed ? 4 : 2, records.Length);
        foreach (var (region, admitted, opening) in new[] { ("US", us, federal), ("CA", ca, california) })
        {
            var result = records.Single(r => r.GetProperty("Activity").GetString() == "Partnership" &&
                r.GetProperty("Jurisdiction").GetString() == region);
            Assert.Equal(mixed ? "south" : "north", result.GetProperty("Alias").GetString());
            Assert.Equal(mixed ? "spouse" : "primary", result.GetProperty("Recipient").GetString());
            Assert.Equal(admitted, result.GetProperty("CurrentLoss").GetInt32());
            Assert.Equal(opening-admitted, result.GetProperty("ClosingBasis").GetInt32());
            Assert.Equal(loss-admitted, result.GetProperty("BasisSuspended").GetInt32());
            Assert.Equal(mixed ? 1000 : 0, result.GetProperty("OpeningPassive").GetInt32());
            int held = mixed ? (region == "CA" ? 750 : 3200) : 0;
            Assert.Equal(held, result.GetProperty("PassiveSuspended").GetInt32());
            Assert.Equal(admitted + (mixed ? 1000 : 0) - held, result.GetProperty("PassiveAllowed").GetInt32());
        }
        var state = basis.GetProperty("California");
        Assert.Equal(loss-ca, state.GetProperty("Held").GetInt32());
        Assert.Equal(california-ca, state.GetProperty("Closing").GetInt32());
        Assert.Equal(us > 0, docs.TryGetProperty("8582", out _));
        if (us > 0) Assert.Equal(us, Read("8582", mixed ? "V1b" : "V0b"));
        if (ca > 0) Assert.Equal(ca, Read("CA3801", mixed ? "V1b" : "V0b"));
        else Assert.False(docs.GetProperty("CA3801").TryGetProperty("V0b", out _));
        int delta = mixed ? 0 : us - ca;
        Assert.Equal(delta, Read("CA3801", "afterTe"));
        Assert.Equal(delta != 0, docs.TryGetProperty("CAAdj", out _));
        if (delta != 0) Assert.Equal(Math.Abs(delta), Read("CAAdj", delta < 0 ? "I5B" : "I5C"));
        Assert.Equal(mixed ? 105000 : 108000-us, Read("1040", "11b"));
        Assert.Equal(mixed ? 105000 : 108000-ca, Read("CA540", "17"));
        if (mixed)
        {
            Assert.Equal(3200, Read("8582", "VII1c"));
            Assert.Equal(750, Read("CA3801", "VII1c"));
            Assert.Equal(-2250, Read("CA3801", "after3c"));
            Assert.Equal(-4800, Read("CA3801", "after3d"));
            Assert.Equal(-27750, Read("CA3801", "after0c"));
            Assert.Equal(-25200, Read("CA3801", "after0d"));
        }
        string end = $":{ca}:{loss-ca}:{california-ca}";
        string marker = $":{loss}:{federal}:{california}" + (mixed ? ":0:0" : ":1000:1000") + end;
        Assert.Contains(marker, reply);
        foreach (string bad in new[] { reply.Replace(marker, marker[..^end.Length]),
            reply.Replace(marker, marker + end), reply.Replace(marker, marker[..^end.Length]+$":{ca}:{loss-ca}:{california-ca+1}"),
            reply.Replace(marker, marker.Replace($":{loss}:{federal}:{california}:", $":{loss}:{federal}:{california+1}:")),
            reply.Replace("|caLoss=", "|caLoss=bad,"), reply.Replace("|pal|", "|") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, bad));
    }
}
