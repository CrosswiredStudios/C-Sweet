using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("combined25", 960)]
    [InlineData("mixed25", 320)]
    [InlineData("offset25", 0)]
    public void Finance2025CaliforniaPassiveAdjustmentUsesBothLossSchedules(string sample, int net)
    {
        var reply = FormReply(sample, sample switch
        {
            "combined25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|north:primary,south:spouse|2|pal|build=7:330000,7:330000|earn=15000,14000|services=12000:3000,12000:2000|annual=480,480
                CA-E/1 2 120000.00,16500.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                SE-primary 2=15000 3=15000 4a=13853 4c=13853 6=13853 8d=120000 9=56100 10=1718 11=402 12=2120 13=1060
                SE-spouse 2=14000 3=14000 4a=12929 4c=12929 6=12929 8d=0 9=176100 10=1603 11=375 12=1978 13=989
                8995 B1=10940 B2=11011 2=21951 3=0 4=21951 5=4390 6=0 7=0 8=0 9=0 10=4390 11=114951 12=0 13=114951 14=22990 15=4390 16=0 17=0
                8812 1=146451 2d=0 3=146451 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=14151.42 14=4400 16a=0
                1040 status=2 1a=120000 1z=120000 2b=0 8=28500 9=148500 10=2049 11a=146451 11b=146451 12e=31500 13a=4390 13b=0 14=35890 15=110561 16=14151.42 18=14151.42 19=4400 21=4400 22=9751.42 23=4098 24=13849.42 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 34=2650.58
                S1 3=0 5=28500 10=28500 15=2049 26=2049
                S2 4=4098 11=0 12=0 21=4098
                E Adays=180 Ause=0 A3=24000 A12=35000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=43500 A21=-19500 A22=13000 Bdays=180 Buse=0 B3=24000 B12=3000 B14=1000 B18=5500 B16=1200 B17=200 B9=600 B13=0 B20=11500 B21=12500 PAg=0 PAh=0 PAi=0 PAk=15000 PBg=0 PBh=0 PBi=0 PBk=14000 23a=48000 23c=38000 23d=11000 23e=55000 24=12500 25=13000 26=-500 32=29000 41=28500 29ah=0 29ak=29000 29bg=0 29bi=0 30=29000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=146451 sub=0 add=960 agi=147411 deduction=11412 basis=135999 regular=5648 credits=1256 health=0 other=0 tax=4392 paid=1800 over=0 due=2592 wages=120000 withheld=1800 dependents=2 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "mixed25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal|annual=480,320
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-3000 9=117000 10=0 11a=117000 11b=117000 12e=31500 13b=0 14=31500 15=85500 16=9786 18=9786 19=0 21=0 22=9786 23=0 24=9786 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2214
                S1 3=0 5=-3000 10=-3000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=18400 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=4600 PAg=0 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=23000 26=-23000 32=20000 41=-3000 29ah=12000 29ak=8000 29bg=0 29bi=0 30=20000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=117000 sub=0 add=320 agi=117320 deduction=11412 basis=105908 regular=3424 credits=306 health=0 other=0 tax=3118 paid=1800 over=0 due=1318 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "offset25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal|annual=480,0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-3000 9=117000 10=0 11a=117000 11b=117000 12e=31500 13b=0 14=31500 15=85500 16=9786 18=9786 19=0 21=0 22=9786 23=0 24=9786 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2214
                S1 3=0 5=-3000 10=-3000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=18400 Bdays=310 Buse=0 B3=24000 B12=25000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=32000 B21=-8000 B22=4600 PAg=0 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=74000 23d=8000 23e=88000 24=0 25=23000 26=-23000 32=20000 41=-3000 29ah=12000 29ak=8000 29bg=0 29bi=0 30=20000 31=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=117000 sub=0 add=0 agi=117000 deduction=11412 basis=105588 regular=3405 credits=306 health=0 other=0 tax=3099 paid=1800 over=0 due=1299 wages=120000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        });
        const string title = "personal 2025";
        var kit = ServiceKit(title, sample, reply);
        var docs = kit.GetProperty("lines");
        decimal Read(string form, string key) => docs.GetProperty(form).GetProperty(key).GetDecimal();
        var combined = sample == "combined25";
        int income = combined ? 146451 : 117000;
        Assert.Equal(income, Read("1040", "11b"));
        Assert.Equal(income, Read("CA540", "13"));
        Assert.Equal(income + net, Read("CA540", "17"));
        Assert.Equal(net, Read("CA3801", "afterTe"));
        Assert.Equal(Read("S1", "5"), Read("CA3801", "afterTd"));
        Assert.Equal(Read("S1", "5") + net, Read("CA3801", "afterTc"));
        Assert.Equal(combined ? 149000 : 128000, Read("8582", "6"));
        Assert.Equal(Read("8582", "6"), Read("CA3801", "6"));
        Assert.Equal(combined ? 6500 : 17000, Read("8582", "VIIITb"));
        Assert.Equal(combined ? 6500 : 16520, Read("CA3801", "VIIITb"));
        Assert.Equal(combined ? -13000 : -18784, Read("CA3801", "after0c"));
        Assert.Equal(combined ? -13000 : -18400, Read("CA3801", "after0d"));
        Assert.Equal(combined ? 15480 : 12480, Read("CA3801", "after2c"));
        Assert.Equal(combined ? 15000 : 12000, Read("CA3801", "after2d"));
        Assert.Equal(combined ? 14480 : 8000 + net, Read("CA3801", "after3c"));
        if (!combined)
        {
            Assert.Equal(12000, Read("8582", "V0a"));
            Assert.Equal(12480, Read("CA3801", "V0a"));
            Assert.Equal(13216, Read("CA3801", "VII0c"));
            Assert.Equal(3304, Read("CA3801", "VII1c"));
            Assert.Equal(-4696, Read("CA3801", "after1c"));
        }
        if (net > 0)
        {
            Assert.Equal(net, Read("CA540", "16"));
            Assert.Equal(net, Read("CAAdj", "I5C"));
            Assert.Equal(net, Read("CAAdj", "I27C"));
        }
        else
        {
            Assert.False(docs.TryGetProperty("CAAdj", out _));
            Assert.False(docs.GetProperty("CA540").TryGetProperty("16", out _));
        }
        string wrong = combined ? "480,320" : "320,480";
        foreach (var bad in new[] { reply.Replace("|pal", ""), reply.Replace($"add={net}", $"add={net+480}"),
            reply.Replace("|annual=480," + (combined ? 480 : net), "|annual=" + wrong) })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, bad));
    }
}
