using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static void SavePaymentDraft(string sample, string reply)
    {
        var zip = ReturnForms2026.CreateZip("personal 2025", reply);
        Assert.NotEmpty(zip);
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"forms-{sample}.zip"), zip);
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025RequiresExtensionEvidenceAndMatchingSchedule3()
    {
        const string title = "personal 2025";
        var reply = FormReply("extension25", Reply2025("wages25")
            .Replace("CA-W2/1 0 ", "CA-W2/2 0 0.00,0.00,0.00,0.00,405.00 ")
            .Replace("32=0 33=6000 34=3054", "31=405 32=405 33=6405 34=3459\nS3 10=405 15=405"));
        SavePaymentDraft("extension25", reply);
        var lines = CheckPartnerKit("extension25", title, reply).GetProperty("lines");
        Assert.Equal(405, lines.GetProperty("S3").GetProperty("10").GetInt32());
        Assert.Equal(405, lines.GetProperty("1040").GetProperty("31").GetInt32());
        Assert.False(lines.GetProperty("1040").TryGetProperty("26", out _));
        foreach (var invalid in new[] { reply.Replace("405.00 ", "404.99 "),
            reply.Replace("S3 10=405", "S3 10=400"), reply.Replace("15=405", "15=404"),
            reply.Replace("31=405 ", ""), reply.Replace("S3 10=405 15=405", "S3 10=405 15=405 11=5"),
            reply.ReplaceLineEndings("\n").Replace("\nS3 10=405 15=405", "") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, invalid));
    }

    private static string PaymentExample2025() => FormReply("estimates25", Reply2025("wages25")
        .Replace("CA-W2/1 0 ", "CA-W2/2 0 500.50,300.25,200.00,299.25,0.00 ")
        .Replace("25d=6000 26=0", "25d=6000 26=500.5")
        .Replace("33=6000 34=3054", "33=6500.5 34=3554.5")
        .Replace("paid=1800 over=1356", "paid=2599.5 over=2155.5")
        .Replace("withheld=1800 dependents", "withheld=1800 estimates=300.25 applied=200 extension=299.25 dependents"));

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ReconcilesPrepaymentsSeparatelyFromW2s()
    {
        const string title = "personal 2025";
        var reply = PaymentExample2025();
        Assert.True(ReturnForms2026.HasOfficialTransfer(title, reply));
        SavePaymentDraft("estimates25", reply);
        var kit = CheckPartnerKit("estimates25", title, reply);
        var lines = kit.GetProperty("lines");
        var main = lines.GetProperty("1040");
        Assert.Equal(6000, main.GetProperty("25d").GetDecimal());
        Assert.Equal(501, main.GetProperty("26").GetDecimal());
        Assert.Equal(6501, main.GetProperty("33").GetDecimal());
        Assert.Equal(3555, main.GetProperty("35a").GetDecimal());
        var ca = lines.GetProperty("CA540");
        Assert.Equal(1800, ca.GetProperty("71").GetDecimal());
        Assert.Equal(800, ca.GetProperty("72").GetDecimal());
        Assert.Equal(2600, ca.GetProperty("78").GetDecimal());
        Assert.Equal(2156, ca.GetProperty("115").GetDecimal());
        Assert.Equal(299.25m, kit.GetProperty("prepayments").GetProperty("Extension").GetDecimal());

        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
        {
            var fromPhoto = CheckPartnerKit("ocr-estimates25", title, FormReply("ocr-estimates25", "")).GetProperty("lines");
            Assert.Equal(32000, fromPhoto.GetProperty("E").GetProperty("41").GetInt32());
            Assert.Equal(250, fromPhoto.GetProperty("S3").GetProperty("15").GetInt32());
            Assert.Equal(5354, fromPhoto.GetProperty("1040").GetProperty("35a").GetInt32());
            Assert.Equal(1679, fromPhoto.GetProperty("CA540").GetProperty("115").GetInt32());
        }
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025AddsRoundedPaymentLinesInsteadOfRoundingTheFinalBalance()
    {
        var reply = PaymentExample2025()
            .Replace("60000.00,6000.00,60000.00,1800.00", "60000.00,6000.50,60000.00,1800.50")
            .Replace("25a=6000 ", "25a=6000.5 ").Replace("25d=6000 ", "25d=6000.5 ")
            .Replace("33=6500.5 34=3554.5", "33=6501 34=3555")
            .Replace("paid=2599.5 over=2155.5", "paid=2600 over=2156")
            .Replace("withheld=1800 ", "withheld=1801 ");
        var lines = CheckPartnerKit("rounded-payments25", "personal 2025", reply).GetProperty("lines");
        Assert.Equal(6502, lines.GetProperty("1040").GetProperty("33").GetDecimal());
        Assert.Equal(3556, lines.GetProperty("1040").GetProperty("35a").GetDecimal());
        Assert.Equal(2601, lines.GetProperty("CA540").GetProperty("78").GetDecimal());
        Assert.Equal(2157, lines.GetProperty("CA540").GetProperty("115").GetDecimal());
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("CA-W2/2 0 500.50,300.25,200.00,299.25,0.00 ", "CA-W2/1 0 ")]
    [InlineData("CA-W2/2 ", "CA-W2/1 ")]
    [InlineData("500.50,300.25", "500.51,300.25")]
    [InlineData("500.50,300.25", "-500.50,300.25")]
    [InlineData("500.50,300.25", "500.50,300.250")]
    [InlineData("300.25,200.00", "200.00,300.25")]
    [InlineData("26=500.5", "26=500.49")]
    [InlineData("33=6500.5", "33=6500.51")]
    [InlineData("34=3554.5", "34=3554.51")]
    [InlineData("paid=2599.5", "paid=2600")]
    [InlineData("applied=200", "applied=300")]
    [InlineData("extension=299.25 ", "")]
    public void Finance2025RefusesUnverifiedPaymentComponents(string before, string after)
    {
        var reply = PaymentExample2025();
        Assert.Contains(before, reply);
        Assert.Throws<InvalidDataException>(() =>
            ReturnForms2026.CreateOfficialTransfer("personal 2025", reply.Replace(before, after)));
    }
}
