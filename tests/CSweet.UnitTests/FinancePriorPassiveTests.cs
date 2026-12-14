using System.IO.Compression;
using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("prior")]
    [InlineData("released")]
    [InlineData("partner-prior")]
    public void Finance2025MatchesEachPriorLossToItsSourceAndScheduleE(string sample)
    {
        // The edition run uses the actual response. Standalone tests use the same
        // synthetic lines, without requiring the agent checkout or a live account.
        var reply = FormReply(sample + "-official25", sample switch
        {
            "prior" => """
                # 2025 form drafts · personal 2025
                Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
                Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch,loft|north:primary,south:spouse|0|pal|prior=birch:1000:1000,loft:13000:13000,north:primary:18000:18000,south:spouse:0:0
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=-3000 9=117000 10=0 11a=117000 11b=117000 12e=31500 13b=0 14=31500 15=85500 16=9786 18=9786 19=0 21=0 22=9786 23=0 24=9786 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=2214
                S1 3=0 5=-3000 10=-3000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=49000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=56000 A21=-32000 A22=8250 Bdays=310 Buse=0 B3=24000 B12=15000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=22000 B21=2000 B22=4750 PAg=12000 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=64000 23d=8000 23e=78000 24=2000 25=13000 26=-11000 32=8000 41=-3000 29ah=12000 29ak=8000 29bg=12000 29bi=0 30=20000 31=12000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=117000 sub=0 add=0 agi=117000 deduction=11412 basis=105588 regular=3405 credits=306 health=0 other=0 tax=3099 paid=1800 over=0 due=1299 wages=120000 withheld=1800 dependents=0 taxpayers=2
                2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

                ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
                Resident reconciliation · joint. Federal AGI 117,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 117,000.00 USD.
                Deduction 11,412.00 USD · taxable 105,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
                Form 540 · line 19 105,588.00 USD · line 31 3,405.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
                Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
                - base · 105,588.00 USD
                - credits · 306.00 USD
                - additional · 0.00 USD
                - tax · 3,099.00 USD
                - paid · 1,800.00 USD
                Using your reviewed state liability and payments
                Estimated balance due 1,299.00 USD
                End of review · personal 2025 · 1 state worksheets
                """,
            "released" => """
                # 2025 form drafts · personal 2025
                Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
                Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 birch||0|pal|prior=birch:5000:5000
                CA-E/1 0 100000.00,12000.00,100000.00,1800.00
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                1040 status=2 1a=100000 1z=100000 2b=0 8=7000 9=107000 10=0 11a=107000 11b=107000 12e=31500 13b=0 14=31500 15=75500 16=8586 18=8586 19=0 21=0 22=8586 23=0 24=8586 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=3414
                S1 3=0 5=7000 10=7000 15=0 26=0
                E Adays=310 Ause=0 A3=24000 A12=5000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=12000 A21=12000 A22=5000 23a=24000 23c=5000 23d=4000 23e=12000 24=12000 25=5000 26=7000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=107000 sub=0 add=0 agi=107000 deduction=11412 basis=95588 regular=2806 credits=306 health=0 other=0 tax=2500 paid=1800 over=0 due=700 wages=100000 withheld=1800 dependents=0 taxpayers=2
                2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

                ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
                Resident reconciliation · joint. Federal AGI 107,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 107,000.00 USD.
                Deduction 11,412.00 USD · taxable 95,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
                Form 540 · line 19 95,588.00 USD · line 31 2,806.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
                Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
                - base · 95,588.00 USD
                - credits · 306.00 USD
                - additional · 0.00 USD
                - tax · 2,500.00 USD
                - paid · 1,800.00 USD
                Using your reviewed state liability and payments
                Estimated balance due 700.00 USD
                End of review · personal 2025 · 1 state worksheets
                """,
            "partner-prior" => """
                # 2025 form drafts · personal 2025
                Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
                Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-ROWS/1 |north:spouse|0|pal|prior=north:spouse:18000:18000
                CA-E/1 0 120000.00,12000.00,120000.00,1800.00
                Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
                ```text
                CSWEET-2025/1
                1040 status=2 1a=120000 1z=120000 2b=0 8=0 9=120000 10=0 11a=120000 11b=120000 12e=31500 13b=0 14=31500 15=88500 16=10146 18=10146 19=0 21=0 22=10146 23=0 24=10146 25a=12000 25b=0 25c=0 25d=12000 26=0 28=0 27a=0 32=0 33=12000 34=1854
                S1 3=0 5=0 10=0 15=0 26=0
                E PAg=12000 PAh=12000 PAi=0 PAk=0 32=0 41=0 29ah=12000 29ak=0 29bg=12000 29bi=0 30=12000 31=12000
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=120000 sub=0 add=0 agi=120000 deduction=11412 basis=108588 regular=3585 credits=306 health=0 other=0 tax=3279 paid=1800 over=0 due=1479 wages=120000 withheld=1800 dependents=0 taxpayers=2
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
                - paid · 1,800.00 USD
                Using your reviewed state liability and payments
                Estimated balance due 1,479.00 USD
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentException(nameof(sample))
        });
        const string title = "personal 2025";
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        Assert.NotNull(archive.GetEntry("8582.pdf"));
        Assert.NotNull(archive.GetEntry("CA3801.pdf"));
        using var reader = new StreamReader(archive.GetEntry("Start.html")!.Open());
        var html = reader.ReadToEnd();
        const string marker = """<script type="application/json" id="source">""";
        using var data = System.Text.Json.JsonDocument.Parse(html.Split(marker)[1].Split("</script>")[0]);
        string page = data.RootElement.GetProperty("lines").GetRawText();
        if (sample == "prior")
        {
            foreach (var line in new[] { "\"1c\":14000", "\"2c\":18000", "\"IV1e\":11000", "\"V0e\":6000",
                "\"VIIITa\":64000", "\"VIIITb\":39000", "\"VIIITc\":25000", "\"VIII1c\":4750",
                "\"VIII2c\":12000", "\"after1c\":-2750", "\"after2c\":0", "\"afterTc\":-3000" })
                Assert.Contains(line, page);
            foreach (var wrong in new[]
            {
                reply.Replace("birch:1000:1000","birch:1000:999"),
                reply.Replace("loft:13000:13000","birch:13000:13000"),
                reply.Replace("north:primary:18000","north:spouse:18000"),
                reply.Replace("south:spouse:0:0","south:spouse:100:100"),
                reply.Replace("A22=8250","A22=8249").Replace("B22=4750","B22=4751"),
                reply.Replace("birch:1000:1000","birch:2000:2000").Replace("loft:13000:13000","loft:12000:12000")
            }) Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, wrong));
        }
        else if (sample == "released")
        {
            Assert.Contains("\"IV0d\":7000", page);
            Assert.Contains("\"after0c\":7000", page);
            Assert.DoesNotContain("\"VIITc\":", page);
        }
        else
        {
            Assert.Contains("\"V0c\":18000", page);
            Assert.Contains("\"VIIITb\":6000", page);
            Assert.Contains("\"after0c\":0", page);
        }
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace("|pal", "")));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}25.zip"), bytes);
            if (sample == "prior" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
            {
                var photo = ReturnForms2026.CreateOfficialTransfer(title, FormReply("ocr-prior-official25", ""));
                using var kit = new ZipArchive(new MemoryStream(photo));
                using var guide = new StreamReader(kit.GetEntry("Start.html")!.Open());
                var body = guide.ReadToEnd();
                Assert.Contains("\"35a\":3182", body);
                Assert.Contains("\"115\":730", body);
                Assert.Contains("\"V1c\":3000", body);
                Assert.Contains("\"after3d\":5000", body);
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-prior25.zip"), photo);
            }
        }
    }
}
