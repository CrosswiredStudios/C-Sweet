using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("state-prior25", 2000, 5000)]
    [InlineData("federal-prior25", 5000, 2000)]
    [InlineData("only-ca25", 0, 5000)]
    [InlineData("only-us25", 5000, 0)]
    public void Finance2025CaliforniaPassiveAdjustmentKeepsCarryoversSeparate(string sample, int federal, int california)
    {
        var reply = FormReply(sample, sample switch
        {
            "state-prior25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch||0|pal|caLoss=birch:5000:0|prior=birch:2000:5000
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=10000 9=110000 10=0 11a=110000 11b=110000 12e=31500 13b=0 14=31500 15=78500 16=8946 18=8946 19=0 21=0 22=8946 23=0 24=8946 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3054
                S1 3=0 5=10000 10=10000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=5000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=12000 A21=12000 A22=2000 23a=24000 23c=5000 23d=4000 23e=12000 24=12000 25=2000 26=10000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=110000 sub=3000 add=0 agi=107000 deduction=11412 basis=95588 regular=2806 credits=306 health=0 other=0 tax=2500 paid=1800 over=0 due=700 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "federal-prior25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch||0|pal|caLoss=birch:2000:0|prior=birch:5000:2000
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=7000 9=107000 10=0 11a=107000 11b=107000 12e=31500 13b=0 14=31500 15=75500 16=8586 18=8586 19=0 21=0 22=8586 23=0 24=8586 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3414
                S1 3=0 5=7000 10=7000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=5000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=12000 A21=12000 A22=5000 23a=24000 23c=5000 23d=4000 23e=12000 24=12000 25=5000 26=7000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=107000 sub=0 add=3000 agi=110000 deduction=11412 basis=98588 regular=2986 credits=306 health=0 other=0 tax=2680 paid=1800 over=0 due=880 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "only-ca25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch||0|pal|caLoss=birch:5000:0|prior=birch:0:5000
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=12000 9=112000 10=0 11a=112000 11b=112000 12e=31500 13b=0 14=31500 15=80500 16=9186 18=9186 19=0 21=0 22=9186 23=0 24=9186 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2814
                S1 3=0 5=12000 10=12000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=5000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=12000 A21=12000 23a=24000 23c=5000 23d=4000 23e=12000 24=12000 25=0 26=12000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=112000 sub=5000 add=0 agi=107000 deduction=11412 basis=95588 regular=2806 credits=306 health=0 other=0 tax=2500 paid=1800 over=0 due=700 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "only-us25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch||0|pal|caLoss=birch:0:0|prior=birch:5000:0
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=7000 9=107000 10=0 11a=107000 11b=107000 12e=31500 13b=0 14=31500 15=75500 16=8586 18=8586 19=0 21=0 22=8586 23=0 24=8586 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3414
                S1 3=0 5=7000 10=7000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=5000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=12000 A21=12000 A22=5000 23a=24000 23c=5000 23d=4000 23e=12000 24=12000 25=5000 26=7000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=107000 sub=0 add=5000 agi=112000 deduction=11412 basis=100588 regular=3105 credits=306 health=0 other=0 tax=2799 paid=1800 over=0 due=999 wages=100000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        });
        const string title = "personal 2025";
        var kit = ServiceKit(title, sample, reply);
        var docs = kit.GetProperty("lines");
        decimal Read(string form, string key) => docs.GetProperty(form).GetProperty(key).GetDecimal();
        Assert.True(kit.GetProperty("differingPrior").GetBoolean());
        Assert.Equal(federal > 0, docs.TryGetProperty("8582", out _));
        if (federal > 0) Assert.Equal(federal, Read("8582", "IV0c"));
        if (california > 0) Assert.Equal(california, Read("CA3801", "IV0c"));
        Assert.Equal(12000 - california, Read("CA3801", "after0c"));
        Assert.Equal(12000 - federal, Read("CA3801", "after0d"));
        Assert.Equal(federal - california, Read("CA3801", "afterTe"));
        Assert.Equal(112000 - federal, Read("1040", "11b"));
        Assert.Equal(112000 - federal, Read("CA540", "13"));
        Assert.Equal(112000 - Math.Max(federal, california), Read("CA540", "15"));
        Assert.Equal(112000 - california, Read("CA540", "17"));
        int difference = Math.Abs(federal - california);
        bool less = california > federal;
        Assert.Equal(difference, Read("CA540", less ? "14" : "16"));
        Assert.False(docs.GetProperty("CA540").TryGetProperty(less ? "16" : "14", out _));
        foreach (var line in new[] { "I5", "I10", "I27" })
        {
            Assert.Equal(difference, Read("CAAdj", line + (less ? "B" : "C")));
            Assert.False(docs.GetProperty("CAAdj").TryGetProperty(line + (less ? "C" : "B"), out _));
        }
        string marker = $"|caLoss=birch:{california}:0";
        foreach (string bad in new[] { reply.Replace(marker, ""), reply.Replace(marker, marker + marker),
            reply.Replace(marker, $"|caLoss=birch:{california+1}:0"),
            reply.Replace($"prior=birch:{federal}:{california}", $"prior=birch:{federal}:{federal}") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, bad));
    }
}
