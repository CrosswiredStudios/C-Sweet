using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("ca-only25","0,0,6300,100,8000,1000",31500,2946,15400,670)]
    [InlineData("both-itemized25","8000,16200,22000,1000,4000,2000",49500,1053,32500,328)]
    [InlineData("federal-only25","0,30000,0,0,0,0",31800,2910,11412,750)]
    [InlineData("fees25","0,0,0,0,11000,0,2000",31500,2946,11800,742)]
    [InlineData("neither25","0,0,0,0,0,0",31500,2946,11412,750)]
    public void Finance2025ChoosesDeductionsIndependentlyAndChecksTheSourceAmounts(
        string sample, string amounts, int federal, int tax, int ca, int regular)
    {
        const string title = "personal 2025";
        if (sample != "fees25") amounts += ",0";
        string marker = "CA-A/1 " + amounts;
        var fallback = Reply2025("wages25").Replace("CA-W2/1 ", marker + "\nCA-W2/1 ")
            .Replace("12e=31500 13b=0 14=31500 15=28500 16=2946 18=2946",
                $"12e={federal} 13b=0 14={federal} 15={60000-federal} 16={tax} 18={tax}")
            .Replace("22=2946 23=0 24=2946", $"22={tax} 23=0 24={tax}").Replace("34=3054", $"34={6000-tax}")
            .Replace("deduction=11412 basis=48588 regular=750", $"deduction={ca} basis={60000-ca} regular={regular}")
            .Replace("tax=444 paid=1800 over=1356", $"tax={regular-306} paid=1800 over={2106-regular}");
        var reply = FormReply(sample, fallback);
        var kit = CheckPartnerKit(sample, title, reply);
        var forms = kit.GetProperty("lines");
        Assert.Equal(federal, forms.GetProperty("1040").GetProperty("12e").GetInt32());
        Assert.Equal(ca, forms.GetProperty("CA540").GetProperty("18").GetInt32());
        Assert.Equal(sample is "ca-only25" or "fees25", kit.GetProperty("stateOnlyScheduleA").GetBoolean());
        Assert.Equal(sample != "neither25", forms.TryGetProperty("A", out var a));
        Assert.Equal(ca > 11412, forms.TryGetProperty("CAAdj", out var state));
        if (sample == "fees25")
        {
            Assert.Equal(11000, state.GetProperty("18").GetInt32());
            Assert.Equal(1200, state.GetProperty("24").GetInt32());
            Assert.Equal(800, state.GetProperty("25").GetInt32());
        }
        if (sample == "both-itemized25")
        {
            Assert.Equal(40000, a.GetProperty("5e").GetInt32());
            Assert.Equal(18000, state.GetProperty("5aB").GetInt32());
            Assert.Equal(1000, state.GetProperty("5eC").GetInt32());
            Assert.Equal(3500, state.GetProperty("4").GetInt32());
        }
        foreach (var replacement in new[] { marker + "\n" + marker, "CA-A/2 " + amounts, "CA-A/1 0,0,0,0,0,-1",
            "CA-A/1 0,0,0,0,0,30001,0", "CA-A/1 0,0,0,0,0,0", "CA-A/1 0,0,0,0,16000,0,0",
            "CA-A/1 0,0,0,0,0,0,-1" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(marker, replacement)));
        if (sample != "neither25")
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(marker, "")));
        if (sample == "ca-only25" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")) &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR")))
        {
            var actual = CheckPartnerKit("ocr-itemized25", title, FormReply("ocr-itemized25","")).GetProperty("lines");
            Assert.Equal(48000, actual.GetProperty("CAAdj").GetProperty("I5").GetInt32());
            Assert.Equal(43900, actual.GetProperty("A").GetProperty("17").GetInt32());
            Assert.Equal(4000, actual.GetProperty("1040").GetProperty("13a").GetInt32());
            Assert.Equal(30100, actual.GetProperty("CAAdj").GetProperty("30").GetInt32());
        }
    }
}
