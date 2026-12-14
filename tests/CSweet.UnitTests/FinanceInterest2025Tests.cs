using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category","AgentHarness")]
    [InlineData("bank25",2000,507,200,7921)]
    [InlineData("bank-threshold25",1500,612,0,7886)]
    [InlineData("bank-loss25",2000,0,0,3294)]
    public void Finance2025RecomputesBankInterestAndRejectsInvalidPayerEvidence(
        string sample, int interest, int eic, int tax, int refund)
    {
        const string title = "personal 2025";
        var reply = FormReply(sample, InterestExample(sample));
        var kit = CheckPartnerKit(sample,title,reply);
        var forms = kit.GetProperty("lines");
        var federal = forms.GetProperty("1040");
        Assert.Equal(interest,federal.GetProperty("2b").GetDecimal());
        Assert.Equal(interest > 1500,forms.TryGetProperty("B",out var b));
        if (interest > 1500) Assert.Equal(interest,b.GetProperty("4").GetDecimal());
        Assert.Equal(eic,federal.GetProperty("27a").GetDecimal());
        Assert.Equal(refund,federal.GetProperty("34").GetDecimal());
        Assert.Equal(tax,federal.TryGetProperty("25b",out var backup) ? backup.GetDecimal() : 0);
        if (sample == "bank-loss25")
        {
            Assert.Equal(122000,forms.GetProperty("8582").GetProperty("6").GetDecimal());
            Assert.Equal(14000,forms.GetProperty("8582").GetProperty("11").GetDecimal());
        }
        string marker = reply.Split('\n').Single(l => l.StartsWith("CA-INT/")).TrimEnd();
        foreach (string replacement in new[] { "", marker + "\n" + marker, marker.Replace("/1 ", "/2 "),
            "CA-INT/1 1500.001,0.00", "CA-INT/1 2000.00,2000.01", "CA-INT/1 1.00,0.00",
            "CA-INT/1 2000.00,1.00", "CA-INT/1 2000.00,0.00 bogus", "CA-INT/1 0001.00,0.00" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,reply.Replace(marker,replacement)));
        if (sample == "bank25" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")) &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR")))
        {
            var actual = CheckPartnerKit("ocr-bank25",title,FormReply("ocr-bank25","")).GetProperty("lines");
            Assert.Equal(48000,actual.GetProperty("CAAdj").GetProperty("I5").GetDecimal());
            Assert.Equal(2000,actual.GetProperty("CAAdj").GetProperty("I2b").GetDecimal());
            Assert.Equal(110000,actual.GetProperty("CAAdj").GetProperty("I27").GetDecimal());
            Assert.Equal(43750,actual.GetProperty("A").GetProperty("17").GetDecimal());
            Assert.Equal(3404,actual.GetProperty("1040").GetProperty("34").GetDecimal());
        }
    }

    [Theory]
    [Trait("Category","AgentHarness")]
    [InlineData("high-131499-25",99999,11823,4375)]
    [InlineData("high-131500-25",100000,11828,4375)]
    [InlineData("high-180000-25",148500,22498,8556)]
    public void Finance2025RechecksBothTaxWorksheets(string sample, int taxable, int tax, int stateTax)
    {
        const string title = "personal 2025";
        var reply = FormReply(sample,InterestExample(sample));
        var forms = CheckPartnerKit(sample,title,reply).GetProperty("lines");
        Assert.Equal(taxable,forms.GetProperty("1040").GetProperty("15").GetDecimal());
        Assert.Equal(tax,forms.GetProperty("1040").GetProperty("16").GetDecimal());
        Assert.Equal(stateTax,forms.GetProperty("CA540").GetProperty("31").GetDecimal());
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            reply.Replace($"regular={stateTax}", $"regular={stateTax+1}")));
    }

    [Theory]
    [Trait("Category","AgentHarness")]
    [InlineData("high-cents25",0,20000,8172,2268)]
    [InlineData("bank-cents25",2001,20121,12253,1478)]
    public void Finance2025AddsCentsBeforeRoundingEachReturnLine(string sample, int interest, int withheld, int refund, int due)
    {
        const string title = "personal 2025";
        var reply = FormReply(sample,InterestExample(sample));
        var forms = CheckPartnerKit(sample,title,reply).GetProperty("lines");
        var federal = forms.GetProperty("1040");
        Assert.Equal(131500,federal.GetProperty("1a").GetDecimal());
        Assert.Equal(interest,federal.TryGetProperty("2b",out var amount) ? amount.GetDecimal() : 0);
        Assert.Equal(20000,federal.GetProperty("25a").GetDecimal());
        Assert.Equal(withheld,federal.GetProperty("25d").GetDecimal());
        Assert.Equal(refund,federal.GetProperty("34").GetDecimal());
        Assert.Equal(due,forms.GetProperty("CA540").GetProperty("114").GetDecimal());
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title,
            reply.Replace("51499.25","51499.24")));
    }

    private static string InterestExample(string sample)
    {
        // Minimal synthetic snapshots when a separate agent run is unavailable.
        var rows = sample switch
        {
            "bank25" => """
                CA-INT/1 1200.25,120.10 799.75,79.90
                CA-W2/1 2 60000.00,6000.00,60000.00,1800.00
                ```text
                CSWEET-2025/1
                8812 1=62000 2d=0 3=62000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=3186 14=3186 16a=1214 count=2 16b=3400 17=1214 18a=60000 19=57500 20=8625 27=1214
                1040 status=2 1a=60000 1z=60000 2b=2000 8=0 9=62000 10=0 11a=62000 11b=62000 12e=31500 13b=0 14=31500 15=30500 16=3186 18=3186 19=3186 21=3186 22=0 23=0 24=0 25a=6000 25b=200 25c=0 25d=6200 26=0 28=1214 27a=507 32=1721 33=7921 34=7921
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=62000 sub=0 add=0 agi=62000 deduction=11412 basis=50588 regular=790 credits=1256 health=0 other=0 tax=0 paid=1800 over=1800 due=0 wages=60000 withheld=1800 dependents=2 taxpayers=2
                """,
            "bank-threshold25" => """
                CA-INT/1 1500.00,0.00
                CA-W2/1 2 60000.00,6000.00,60000.00,1800.00
                ```text
                CSWEET-2025/1
                8812 1=61500 2d=0 3=61500 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=3126 14=3126 16a=1274 count=2 16b=3400 17=1274 18a=60000 19=57500 20=8625 27=1274
                1040 status=2 1a=60000 1z=60000 2b=1500 8=0 9=61500 10=0 11a=61500 11b=61500 12e=31500 13b=0 14=31500 15=30000 16=3126 18=3126 19=3126 21=3126 22=0 23=0 24=0 25a=6000 25b=0 25c=0 25d=6000 26=0 28=1274 27a=612 32=1886 33=7886 34=7886
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=61500 sub=0 add=0 agi=61500 deduction=11412 basis=50088 regular=780 credits=1256 health=0 other=0 tax=0 paid=1800 over=1800 due=0 wages=60000 withheld=1800 dependents=2 taxpayers=2
                """,
            "bank-loss25" => """
                CA-INT/1 2000.00,0.00
                CA-ROWS/1 birch||0|pal
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=2000 8=-14000 9=108000 10=0 11a=108000 11b=108000 12e=31500 13b=0 14=31500 15=76500 16=8706 18=8706 19=0 21=0 22=8706 23=0 24=8706 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3294
                S1 3=0 5=-14000 10=-14000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=14000 23a=24000 23c=49000 23d=4000 23e=56000 24=0 25=14000 26=-14000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=108000 sub=0 add=0 agi=108000 deduction=11412 basis=96588 regular=2866 credits=306 health=0 other=0 tax=2560 paid=1800 over=0 due=760 wages=120000 withheld=1800 dependents=0 taxpayers=2
                """,
            "high-131499-25" => """
                CA-W2/1 0 131499.00,20000.00,131499.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=131499 1z=131499 2b=0 8=0 9=131499 10=0 11a=131499 11b=131499 12e=31500 13b=0 14=31500 15=99999 16=11823 18=11823 19=0 21=0 22=11823 23=0 24=11823 25a=20000 25b=0 25c=0 25d=20000 26=0 28=0 27a=0 32=0 33=20000 34=8177
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=131499 sub=0 add=0 agi=131499 deduction=11412 basis=120087 regular=4375 credits=306 health=0 other=0 tax=4069 paid=1800 over=0 due=2269 wages=131499 withheld=1800 dependents=0 taxpayers=2
                """,
            "high-131500-25" => """
                CA-W2/1 0 131500.00,20000.00,131500.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=131500 1z=131500 2b=0 8=0 9=131500 10=0 11a=131500 11b=131500 12e=31500 13b=0 14=31500 15=100000 16=11828 18=11828 19=0 21=0 22=11828 23=0 24=11828 25a=20000 25b=0 25c=0 25d=20000 26=0 28=0 27a=0 32=0 33=20000 34=8172
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=131500 sub=0 add=0 agi=131500 deduction=11412 basis=120088 regular=4375 credits=306 health=0 other=0 tax=4069 paid=1800 over=0 due=2269 wages=131500 withheld=1800 dependents=0 taxpayers=2
                """,
            "high-180000-25" => """
                CA-W2/1 0 180000.00,20000.00,180000.00,1800.00
                ```text
                CSWEET-2025/1
                1040 status=2 1a=180000 1z=180000 2b=0 8=0 9=180000 10=0 11a=180000 11b=180000 12e=31500 13b=0 14=31500 15=148500 16=22498 18=22498 19=0 21=0 22=22498 23=0 24=22498 25a=20000 25b=0 25c=0 25d=20000 26=0 28=0 27a=0 32=0 33=20000 37=2498
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=180000 sub=0 add=0 agi=180000 deduction=11412 basis=168588 regular=8556 credits=306 health=0 other=0 tax=8250 paid=1800 over=0 due=6450 wages=180000 withheld=1800 dependents=0 taxpayers=2
                """,
            "high-cents25" => """
                CA-W2/1 0 80000.25,12000.25,80000.25,900.25 51499.25,7999.25,51499.25,900.25
                ```text
                CSWEET-2025/1
                1040 status=2 1a=131500 1z=131500 2b=0 8=0 9=131500 10=0 11a=131500 11b=131500 12e=31500 13b=0 14=31500 15=100000 16=11828 18=11828 19=0 21=0 22=11828 23=0 24=11828 25a=19999.5 25b=0 25c=0 25d=19999.5 26=0 28=0 27a=0 32=0 33=19999.5 34=8171.5
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=131500 sub=0 add=0 agi=131500 deduction=11412 basis=120088 regular=4375 credits=306 health=0 other=0 tax=4069 paid=1800.5 over=0 due=2268.5 wages=131500 withheld=1801 dependents=0 taxpayers=2
                """,
            "bank-cents25" => """
                CA-INT/1 1500.25,0.00 500.25,120.50
                CA-W2/1 2 80000.25,12000.25,80000.25,900.25 51499.25,7999.25,51499.25,900.25
                ```text
                CSWEET-2025/1
                8812 1=133501 2d=0 3=133501 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=12268.22 14=4400 16a=0
                1040 status=2 1a=131500 1z=131500 2b=2001 8=0 9=133501 10=0 11a=133501 11b=133501 12e=31500 13b=0 14=31500 15=102001 16=12268.22 18=12268.22 19=4400 21=4400 22=7868.22 23=0 24=7868.22 25a=19999.5 25b=120.5 25c=0 25d=20120 26=0 28=0 27a=0 32=0 33=20120 34=12251.78
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=133501 sub=0 add=0 agi=133501 deduction=11412 basis=122089 regular=4535 credits=1256 health=0 other=0 tax=3279 paid=1800.5 over=0 due=1478.5 wages=131500 withheld=1801 dependents=2 taxpayers=2
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        };
        var rules = Reply2025("wages25").Split('\n').Single(x => x.StartsWith("Tax rules · "));
        return "# 2025 form drafts · personal 2025\n" + rules + "\n" + rows + "\nEnd of review · personal 2025 · 1 state worksheets";
    }
}
