using CSweet.TaxEngine.Forms;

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
    public void Finance2025PreservesRefundAndInstallmentEvidenceFromWagePhoto()
    {
        var reply = FormReply("installments25", """
            # 2025 form drafts · personal 2025
            Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
            Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
            Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
            Reconcile 12,000.00 USD of payments before the additional child credit.
            Federal payments · 25a 1,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 1,000.00 USD · 26 10,000.00 USD. Schedule 3 line 10 and Form 1040 line 31 · extension 1,000.00 USD.
            Attach Schedule 3. Check the federal extension payment against IRS records. Exclude fees and payments already claimed on line 26. Review any allocation with a former spouse separately.
            Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
            Check Form 1040 and California Form 540 against the original W-2 records (1 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
            Check the California home at filing section privately, including whether you filed a 2024 resident return. If you paid rent for your own principal home, review the California renter’s credit in Start.html before allocating a refund. This estimate excludes that credit. Keep landlord and address details out of chat.
            Check estimated tax in Start.html even if a refund appears. Have both prior returns and dated payment confirmations ready. Use the private installment review for Form 2210 and FTB 5805. Verify any waivers, special deadlines and required attachments separately. Keep prior-year figures offline.
            Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
            Check 2025 payments against both accounts. Form 1040 line 26 including any 2024 amount applied 10,000.00 USD. Schedule 3 line 10 federal extension 1,000.00 USD. Form 540 line 72 estimates 2,200.00 USD, 2024 amount applied 100.00 USD, 3519 extension 300.00 USD. Keep LLC payments separate. Review late or uneven payments and any required penalty forms separately.
            CA-W2/2 0 10000.00,2200.00,100.00,300.00,1000.00 120000.00,1000.00,120000.00,1800.00
            Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
            ```text
            CSWEET-2025/1
            1040 status=2 1a=120000 1z=120000 2b=0 8=0 9=120000 10=0 11a=120000 11b=120000 12e=31500 13b=0 14=31500 15=88500 16=10146 18=10146 19=0 21=0 22=10146 23=0 24=10146 25a=1000 25b=0 25c=0 25d=1000 26=10000 28=0 27a=0 31=1000 32=1000 33=12000 34=1854
            S3 10=1000 15=1000
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=120000 sub=0 add=0 agi=120000 deduction=11412 basis=108588 regular=3585 credits=306 health=0 other=0 tax=3279 paid=4400 over=1121 due=0 wages=120000 withheld=1800 estimates=2200 applied=100 extension=300 dependents=0 taxpayers=2
            2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

            ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
            Resident reconciliation · joint. Federal AGI 120,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 120,000.00 USD.
            Deduction 11,412.00 USD · taxable 108,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
            Form 540 · line 19 108,588.00 USD · line 31 3,585.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
            Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
            - base · 108,588.00 USD
            - credits · 306.00 USD
            - additional · 0.00 USD
            - tax · 3,279.00 USD
            - paid · 4,400.00 USD
            Using your reviewed state liability and payments
            Potential overpayment 1,121.00 USD before offsets and elections
            End of review · personal 2025 · 1 state worksheets
            """);
        Assert.Contains("Form 2210 and FTB 5805", reply);
        var kit = CheckPartnerKit("installments25", "personal 2025", reply);
        var lines = kit.GetProperty("lines");
        Assert.Equal(1854, lines.GetProperty("1040").GetProperty("35a").GetInt32());
        Assert.Equal(1121, lines.GetProperty("CA540").GetProperty("115").GetInt32());
        var payments = kit.GetProperty("prepayments");
        Assert.Equal(10000, payments.GetProperty("Federal").GetDecimal());
        Assert.Equal(1000, payments.GetProperty("FederalExtension").GetDecimal());
        Assert.Equal(2200, payments.GetProperty("Estimates").GetDecimal());
        Assert.Equal(100, payments.GetProperty("Applied").GetDecimal());
        Assert.Equal(300, payments.GetProperty("Extension").GetDecimal());
        Assert.False(lines.GetProperty("1040").TryGetProperty("38", out _));
        Assert.False(lines.GetProperty("CA540").TryGetProperty("113", out _));
    }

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
        var review = kit.GetProperty("assembly").GetProperty("installments");
        Assert.Equal("regular-calendar-v1", review.GetProperty("method").GetString());
        Assert.Equal("2025-06-16", review.GetProperty("due")[1].GetString());
        Assert.Equal(25, review.GetProperty("federal").GetProperty("shares")[2].GetInt32());
        Assert.Equal(0, review.GetProperty("california").GetProperty("shares")[2].GetInt32());
        Assert.False(main.TryGetProperty("38", out _));
        Assert.False(ca.TryGetProperty("113", out _));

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
