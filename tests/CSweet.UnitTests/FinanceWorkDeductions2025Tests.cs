using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("workpay25", 6000, 6000, 2000, 8000, 20500)]
    [InlineData("tips25", 0, 28000, 0, 25000, 34251)]
    [InlineData("overtime25", 0, 0, 15000, 12400, 123849)]
    public void Finance2025ReconcilesEmployeeDeductions(string sample, int box7, int tips, int premium, int total, int taxable)
    {
        const string title = "personal 2025";
        string reply = FormReply(sample, PayrollExample(sample));
        var lines = CheckPartnerKit(sample, title, reply).GetProperty("lines");
        var form = lines.GetProperty("1040");
        var work = lines.GetProperty("S1A");
        Assert.Equal(total, form.GetProperty("13b").GetDecimal());
        Assert.Equal(taxable, form.GetProperty("15").GetDecimal());
        Assert.Equal(total, work.GetProperty("44").GetDecimal());
        Assert.Equal(tips > 0, work.TryGetProperty("4a", out var one));
        if (tips > 0)
        {
            Assert.Equal(box7, one.GetDecimal());
            Assert.Equal(tips, work.GetProperty("4c").GetDecimal());
            Assert.False(work.TryGetProperty("13", out _));
        }
        Assert.Equal(premium > 0, work.TryGetProperty("14a", out var overtime));
        if (premium > 0) Assert.Equal(premium, overtime.GetDecimal());

        string row = reply.Split('\n').Single(x => x.StartsWith("CA-WORK/")).TrimEnd();
        foreach (string bad in new[] { "", row + "\n" + row, row.Replace("/1 ", "/2 "), row + " 0",
            "CA-WORK/1 single 3000 2000", "CA-WORK/1 multiple 6000 2000", "CA-WORK/1 overtime 0 015000",
            "CA-WORK/1 single 0 15000", "CA-WORK/1 external 6000 2000", "CA-WORK/1 overtime 0 -1" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(row, bad)));
        foreach (var (original, replacement) in new[] { ("S1A 1=", "S1A 36=0 1="), ("S1A 1=", "S1A 1=1"),
            (" 13b=", " 13b=1"), (" 44=", " 44=1") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(original, replacement)));

        if (sample != "workpay25") return;
        Assert.Equal(9275, form.GetProperty("34").GetDecimal());
        Assert.Equal(1800, lines.GetProperty("CA540").GetProperty("97").GetDecimal());
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")) ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR"))) return;
        var combined = CheckPartnerKit("ocr-workpay25", title, FormReply("ocr-workpay25", "")).GetProperty("lines");
        Assert.Equal(72500, combined.GetProperty("8995").GetProperty("11").GetDecimal());
        Assert.Equal(48000, combined.GetProperty("E").GetProperty("41").GetDecimal());
        Assert.Equal(2654, combined.GetProperty("1040").GetProperty("34").GetDecimal());
        Assert.Equal(190, combined.GetProperty("CA540").GetProperty("97").GetDecimal());
    }

    private static string PayrollExample(string sample)
    {
        // Minimal synthetic snapshots for running the client tests on their own.
        var rows = sample switch
        {
            "workpay25" => """
                CA-WORK/1 single 6000 2000
                CA-W2/1 2 60000.00,6000.00,60000.00,1800.00
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                S1A 1=60000 2e=0 3=60000 8=6000 9=6000 10=60000 11=300000 12=0 13=0 14=0 15=6000 20=2000 21=2000 22=60000 23=300000 24=0 25=0 26=0 27=2000 44=8000
                8812 1=60000 2d=0 3=60000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=2053 14=2053 16a=2347 count=2 16b=3400 17=2347 18a=60000 19=57500 20=8625 27=2347
                1040 status=2 1a=60000 1z=60000 2b=0 8=0 9=60000 10=0 11a=60000 11b=60000 12e=31500 13b=8000 14=39500 15=20500 16=2053 18=2053 19=2053 21=2053 22=0 23=0 24=0 25a=6000 25b=0 25c=0 25d=6000 26=0 28=2347 27a=928 32=3275 33=9275 34=9275
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=60000 sub=0 add=0 agi=60000 deduction=11412 basis=48588 regular=750 credits=1256 health=0 other=0 tax=0 paid=1800 over=1800 due=0 wages=60000 withheld=1800 dependents=2 taxpayers=2
                """,
            "tips25" => """
                CA-WORK/1 multiple 28000 0
                CA-W2/1 0 41000.36,500.29,41000.36,150.25 34000.36,500.29,34000.36,150.25
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                S1A 1=75001 2e=0 3=75001 8=28000 9=25000 10=75001 11=150000 12=0 13=0 14=0 15=25000 44=25000
                1040 status=1 1a=75001 1z=75001 2b=0 8=0 9=75001 10=0 11a=75001 11b=75001 12e=15750 13b=25000 14=40750 15=34251 16=3875 18=3875 19=0 21=0 22=3875 23=0 24=3875 25a=1000.58 25b=0 25c=0 25d=1000.58 26=0 28=0 27a=0 32=0 33=1000.58 37=2874.42
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=75001 sub=0 add=0 agi=75001 deduction=5706 basis=69295 regular=2928 credits=153 health=0 other=0 tax=2775 paid=300.5 over=0 due=2474.5 wages=75001 withheld=301 dependents=0 taxpayers=1
                """,
            "overtime25" => """
                CA-WORK/1 overtime 0 15000
                CA-W2/1 0 151999.00,16000.00,151999.00,1800.00
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                S1A 1=151999 2e=0 3=151999 20=15000 21=12500 22=151999 23=150000 24=1999 25=1 26=100 27=12400 44=12400
                1040 status=1 1a=151999 1z=151999 2b=0 8=0 9=151999 10=0 11a=151999 11b=151999 12e=15750 13b=12400 14=28150 15=123849 16=22570.76 18=22570.76 19=0 21=0 22=22570.76 23=0 24=22570.76 25a=16000 25b=0 25c=0 25d=16000 26=0 28=0 27a=0 32=0 33=16000 37=6570.76
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=151999 sub=0 add=0 agi=151999 deduction=5706 basis=146293 regular=10044 credits=153 health=0 other=0 tax=9891 paid=1800 over=0 due=8091 wages=151999 withheld=1800 dependents=0 taxpayers=1
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        };
        var rules = Reply2025("wages25").Split('\n').Single(x => x.StartsWith("Tax rules · "));
        return "# 2025 form drafts · personal 2025\n" + rules + "\n" + rows + "\nEnd of review · personal 2025 · 1 state worksheets";
    }
}
