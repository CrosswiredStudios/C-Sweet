using System.IO.Compression;
using System.Text;
using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("wages25", "personal 2025", 1, 2)]
    [InlineData("family25", "personal 2025", 2, 2)]
    [InlineData("household25", "personal 2025", 4, 2)]
    [InlineData("qbi25", "personal 2025", 5, 2)]
    [InlineData("north25", "business 2025 north", 3, 4)]
    [InlineData("south25", "business 2025 south", 3, 4)]
    public void Finance2025ConsumesAgentDraftsAndRejectsYearOrCaseSubstitution(string name, string title, int federal, int state)
    {
        var reply = Reply2025(name);
        var bytes = ReturnForms2026.CreateZip(title, reply);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(federal, zip.Entries.Count(e => e.FullName.StartsWith("Federal/")));
        Assert.Equal(state, zip.Entries.Count(e => e.FullName.StartsWith("State/")));
        Assert.NotNull(zip.GetEntry(title.StartsWith("personal") ? "State/CA-540.pdf" : "State/CA-568.pdf"));
        foreach (var file in zip.Entries.Where(e => e.Name.EndsWith(".pdf")))
        {
            using var reader = new StreamReader(file.Open(), Encoding.Latin1);
            var pdf = reader.ReadToEnd();
            Assert.StartsWith("%PDF-", pdf);
            foreach (var marker in new[] { "CS26000", "/Choice1", "/JavaScript", "/XFA", "/Launch", "/OpenAction" })
                Assert.DoesNotContain(marker, pdf);
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"forms-{name}.zip"), bytes);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip(title.Replace("2025","2026"), reply));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip(title, reply.Replace("2025/1", "2026/1")));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip(title, System.Text.RegularExpressions.Regex.Replace(reply, @"2025 revision \d+", "2025 revision 0")));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip(title.StartsWith("business") ? "business 2025 new" : "business 2025", reply));
    }

    [Theory]
    [InlineData("family25","27a=928","27a=500")]
    [InlineData("family25","28=1454","28=3000")]
    [InlineData("family25","dependents=2","dependents=1")]
    [InlineData("family25","33=8382","33=8383")]
    [InlineData("qbi25","B1=12000","B1=10000")]
    [InlineData("qbi25","13a=4000","13a=4100")]
    [InlineData("qbi25","13=136500","13=130000")]
    [InlineData("qbi25","B2=8000","B3=8000")]
    [InlineData("household25","B21=14000","B21=12000")]
    [InlineData("household25","PAh=12000","PAh=18000")]
    public void Finance2025RejectsInconsistentDrafts(string name, string original, string revised)
    {
        string data = Reply2025(name);
        Assert.Contains(original, data);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("personal 2025", data.Replace(original, revised)));
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("family25", true)]
    [InlineData("household", false)]
    public void Finance2025QualifyingChildrenOpenPrivateDependentReview(string sample, bool withEarnedCredit)
    {
        var packet = sample == "household" ? OfficialReply(sample) : Reply2025(sample);
        var output = ReturnForms2026.CreateOfficialTransfer("personal 2025", packet);
        using var zip = new ZipArchive(new MemoryStream(output));
        using var reader = new StreamReader(zip.GetEntry("Start.html")!.Open());
        var page = reader.ReadToEnd();
        using var data = System.Text.Json.JsonDocument.Parse(page.Split("<script type=\"application/json\" id=\"source\">")[1].Split("</script>")[0]);
        var root = data.RootElement;
        Assert.Equal(2, root.GetProperty("kids").GetInt32());
        Assert.Equal(withEarnedCredit, root.GetProperty("lines").TryGetProperty("EIC", out _));
        var rules = root.GetProperty("assembly").GetProperty("dependents");
        Assert.Equal("qualifying-child-v1", rules.GetProperty("method").GetString());
        Assert.Equal(17, rules.GetProperty("creditUnder").GetInt32());
        Assert.Equal(7, rules.GetProperty("residenceFloor").GetInt32());
        Assert.False(root.TryGetProperty("childReview", out _));
        Assert.Contains("DependentReview.mount(", page);
        Assert.DoesNotContain("I will check student and disability boxes separately", page);
        var fields = root.GetProperty("maps").GetProperty("1040");
        Assert.EndsWith(".c1_20[0]", fields.GetProperty("student0")[0].GetString());
        Assert.EndsWith(".c1_23[0]", fields.GetProperty("disabled1")[0].GetString());
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("care25", 90000)]
    [InlineData("care-low25", 60000)]
    public void Finance2025TwoWagePhotosOpenPrivateCareReview(string sample, int wages)
    {
        string packet = Reply2025(sample);
        var folder = Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR");
        var output = ReturnForms2026.CreateOfficialTransfer("personal 2025", packet);
        using var zip = new ZipArchive(new MemoryStream(output));
        using var reader = new StreamReader(zip.GetEntry("Start.html")!.Open());
        string html = reader.ReadToEnd();
        using var data = System.Text.Json.JsonDocument.Parse(html.Split("<script type=\"application/json\" id=\"source\">")[1].Split("</script>")[0]);
        var root = data.RootElement;
        Assert.Equal(wages, root.GetProperty("lines").GetProperty("1040").GetProperty("1z").GetInt32());
        Assert.Equal(2, root.GetProperty("kids").GetInt32());
        Assert.Equal("work-related-care-v1", root.GetProperty("assembly").GetProperty("dependentCare").GetProperty("method").GetString());
        Assert.Equal(1700, root.GetProperty("childLimits").GetProperty("refundable").GetDecimal());
        foreach (var key in new[] { "2441", "CA3506", "S3" })
            Assert.False(root.GetProperty("lines").TryGetProperty(key, out _));
        Assert.Equal(2, root.GetProperty("jobs").GetArrayLength());
        Assert.Contains("Form 2441 and California FTB 3506", packet);
        if (folder is { Length: > 0 }) File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), output);
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("single25", 3)]
    [InlineData("wages25", 3)]
    [InlineData("family25", 5)]
    public void Finance2025OfficialKitUsesOriginalFormsAndOfflineInputs(string sample, int count)
    {
        var reply = Reply2025(sample);
        var bytes = ReturnForms2026.CreateOfficialTransfer("personal 2025", reply);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(count, zip.Entries.Count);
        foreach (var name in new[] { "1040.pdf", "CA540.pdf", "Start.html" }) Assert.NotNull(zip.GetEntry(name));
        Assert.Equal(count == 5, zip.GetEntry("EIC.pdf") != null);
        Assert.Equal(count == 5, zip.GetEntry("8812.pdf") != null);
        using var reader = new StreamReader(zip.GetEntry("Start.html")!.Open());
        string page = reader.ReadToEnd();
        Assert.Contains("connect-src 'none'", page);
        Assert.DoesNotContain("__TRANSFER__", page);
        Assert.DoesNotContain("__SCRIPT_HASH__", page);
        Assert.DoesNotContain("__OFFLINE_PDF__", page);
        Assert.DoesNotContain("__OFFLINE_REFUND__", page);
        Assert.DoesNotContain("__OFFLINE_MINIMUM_TAX__", page);
        Assert.DoesNotContain("__OFFLINE_CARE__", page);
        Assert.DoesNotContain("__OFFLINE_SETTLEMENT__", page);
        Assert.Contains("DependentCare.mount(", page);
        Assert.Contains("MinimumTax.mount(", page);
        Assert.Contains("TaxRefund.mount(", page);
        Assert.Contains("TaxPayments.mount(", page);
        Assert.Contains("TaxResidence.mount(", page);
        Assert.Contains("RenterCredit.mount(", page);
        Assert.Contains("Installments.mount(", page);
        Assert.DoesNotContain("__OFFLINE_INSTALLMENTS__", page);
        Assert.DoesNotContain("__OFFLINE_RESIDENCE__", page);
        Assert.DoesNotContain("__OFFLINE_RENTER__", page);
        Assert.DoesNotContain("__OFFLINE_PAYMENTS__", page);
        Assert.Contains("TaxPdf.bundle(data,docs,attachments)", page);
        const string json = "<script type=\"application/json\" id=\"source\">";
        using var data = System.Text.Json.JsonDocument.Parse(page.Split(json)[1].Split("</script>")[0]);
        Assert.Equal(new[] { "1040V", "CA3582" }, data.RootElement.GetProperty("vouchers").EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "37", "114" }, data.RootElement.GetProperty("payments").EnumerateArray().Select(p => p.GetProperty("due").GetString()));
        Assert.DoesNotContain(zip.Entries, entry => entry.Name is "1040V.pdf" or "CA3582.pdf");
        var generator = typeof(ReturnForms2026).Assembly;
        Assert.Equal("CSweet.TaxEngine.Forms", generator.GetName().Name);
        Assert.Same(generator, typeof(WageDraft2026).Assembly);
        Assert.DoesNotContain(generator.GetReferencedAssemblies(),
            reference => reference.Name is "CSweet.UI" or "CSweet.Contracts" or "CSweet.Agent.SDK");
        Assert.Equal(14, ReturnForms2026.InterestPayerLimit(2025));
        Assert.Equal(0, ReturnForms2026.InterestPayerLimit(2026));
        Assert.Contains("TaxPdf.printCopy(data,group)", page);
        var assembly = data.RootElement.GetProperty("assembly");
        Assert.Equal(2025, assembly.GetProperty("year").GetInt32());
        var residence = assembly.GetProperty("residence");
        Assert.Equal(2024, residence.GetProperty("priorYear").GetInt32());
        var rent = residence.GetProperty("renter");
        Assert.Equal(53994, rent.GetProperty("single").GetProperty("maximumAgi").GetInt32());
        Assert.Equal(120, rent.GetProperty("joint").GetProperty("credit").GetInt32());
        var state = data.RootElement.GetProperty("lines").GetProperty("CA540");
        foreach (var key in new[] { "same", "county", "physicalStreet", "priorLast", "phone", "email", "46" })
            Assert.False(state.TryGetProperty(key, out _), key + " must be resolved privately.");
        var filingFields = data.RootElement.GetProperty("maps").GetProperty("CA540");
        Assert.Equal("540_form_1030", filingFields.GetProperty("physicalStreet")[0].GetString());
        Assert.Equal("540_form_3004", filingFields.GetProperty("46")[0].GetString());
        Assert.Equal(new[] { "A", "B" }, assembly.GetProperty("federalCopyExceptions").EnumerateArray()
            .Select(e => e.GetString()));
        var us = assembly.GetProperty("federal").EnumerateArray().ToArray();
        Assert.Equal("1040", us.First().GetProperty("kind").GetString());
        Assert.Equal(new[] { "01","1A","02","03","07","08","13","17","21","32","43","47","55","56","179","858" },
            us.Skip(1).Select(row => row.GetProperty("sequence").GetString()));
        Assert.Equal(6, assembly.GetProperty("state")[0].GetProperty("pages").GetInt32());
        var minimum = assembly.GetProperty("minimumTax");
        Assert.Equal("ordinary-income-v1", minimum.GetProperty("method").GetString());
        var extra = data.RootElement.GetProperty("supplemental");
        Assert.Equal(count == 5 ? new[] { "6251", "CAP", "S2", "2441", "CA3506", "S3" }
            : new[] { "6251", "CAP", "S2" }, extra.EnumerateObject().Select(p => p.Name));
        foreach (var (key, pages) in new[] { ("6251", 2), ("CAP", 4), ("S2", 2) })
        {
            var form = extra.GetProperty(key);
            Assert.Equal(form.GetProperty("length").GetInt32(), form.GetProperty("bytes").GetBytesFromBase64().Length);
            using var plan = System.Text.Json.JsonDocument.Parse(form.GetProperty("plan").GetBytesFromBase64());
            Assert.Equal(pages, plan.RootElement.GetProperty("print").GetProperty("pages").GetArrayLength());
        }
        var deposit = assembly.GetProperty("deposit");
        Assert.Equal(3, deposit.GetProperty("federal").GetProperty("count").GetInt32());
        Assert.Equal(2, deposit.GetProperty("california").GetProperty("count").GetInt32());
        var split = data.RootElement.GetProperty("splitPlan");
        if (sample == "single25") Assert.Equal(System.Text.Json.JsonValueKind.Null, split.ValueKind);
        else
        {
            using var form = System.Text.Json.JsonDocument.Parse(split.GetBytesFromBase64());
            var pages8888 = form.RootElement.GetProperty("print").GetProperty("pages");
            Assert.Equal(3, pages8888.GetArrayLength());
            Assert.Equal(System.Text.Json.JsonValueKind.Array, pages8888[0].ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, pages8888[1].ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, pages8888[2].ValueKind);
        }
        var originals = data.RootElement.GetProperty("originals");
        Assert.Equal(count - 1, originals.EnumerateObject().Count());
        foreach (var form in originals.EnumerateObject())
        {
            using var file = zip.GetEntry(form.Name + ".pdf")!.Open();
            using var copy = new MemoryStream();
            file.CopyTo(copy);
            Assert.Equal(copy.ToArray(), form.Value.GetProperty("bytes").GetBytesFromBase64());
            using var plan = System.Text.Json.JsonDocument.Parse(form.Value.GetProperty("plan").GetBytesFromBase64());
            var print = plan.RootElement.GetProperty("print");
            Assert.NotEmpty(print.GetProperty("objects").EnumerateArray());
            var pages = print.GetProperty("pages");
            Assert.Equal(form.Name == "CA540" ? 6 : 2, pages.GetArrayLength());
            if (form.Name == "EIC") Assert.Equal(System.Text.Json.JsonValueKind.Null, pages[1].ValueKind);
            var fields = plan.RootElement.GetProperty("fields").EnumerateObject();
            Assert.NotEmpty(fields);
            foreach (var field in fields)
                foreach (var widget in field.Value.GetProperty("widgets").EnumerateArray())
                    Assert.InRange(widget.GetProperty("position")[0].GetInt32(), 1, pages.GetArrayLength());
        }
        Assert.DoesNotContain("localStorage", page);
        Assert.DoesNotContain("fetch(", page);
        if (sample == "single25")
        {
            Assert.Contains("\"37\":6954", page);
            Assert.Contains("\"114\":2474", page);
            Assert.Contains("\"25a\":1001", page);
            Assert.Contains("\"71\":301", page);
            using var review = new ZipArchive(new MemoryStream(ReturnForms2026.CreateZip("personal 2025", reply)));
            using var california = new StreamReader(review.GetEntry("State/CA-540.pdf")!.Open(), Encoding.Latin1);
            Assert.Contains("2474", california.ReadToEnd());
        }
        else
        {
            Assert.Contains(count == 5 ? "\"35a\":8382" : "\"35a\":3054", page);
            Assert.Contains(count == 5 ? "\"115\":1800" : "\"115\":1356", page);
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), bytes);
            if (sample == "family25" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
            {
                string ocr = File.ReadAllText(Path.Combine(folder, "forms-ocr-family25.txt"));
                Assert.Equal(reply.ReplaceLineEndings(), ocr.ReplaceLineEndings());
                var fromPixels = ReturnForms2026.CreateOfficialTransfer("personal 2025", ocr);
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-family25.zip"), fromPixels);
            }
        }
    }

    [Theory]
    [InlineData("CA-W2/1 ", "CA-W2/0 ")]
    [InlineData("CA-W2/1 2 ", "CA-W2/1 1 ")]
    [InlineData(",6000.00,", ",7500.00,")]
    [InlineData("regular=750", "regular=751")]
    [InlineData("wages=60000", "wages=59999")]
    [InlineData("60000.00,6000.00", "<script>,6000.00")]
    [InlineData("CA resident california", "CA nonresident california")]
    public void Finance2025OfficialKitRejectsInvalidEvidence(string old, string changed)
    {
        var reply = Reply2025("family25");
        Assert.Contains(old, reply);
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", reply.Replace(old, changed)));
    }

    [Fact]
    public void Finance2025OfficialKitRejectsCrossCaseAndActivityIncome()
    {
        var reply = Reply2025("wages25");
        foreach (var title in new[] { "business 2025", "personal 2026" })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply));
        var injected = Reply2025("household25").Replace("Tax rules ·", "CA-W2/1 2 60000.00,6000.00,60000.00,1800.00\nTax rules ·");
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", injected));
    }

    // The edition job always reads fresh agent replies. These redacted synthetic
    // fixtures keep the same cases executable in a standalone client checkout.
    private static string Reply2025(string name) => FormReply(name, name switch
    {
        "care25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 6,000.00 USD of payments before the additional child credit.
        Federal payments · 25a 6,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 6,000.00 USD · 26 0.00 USD.
        Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
        Check Form 1040 and California Form 540 against the original W-2 records (2 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
        Check each W-2 box 10 and work-related care receipts. Use the private child care review in the current Start.html for Form 2441 and California FTB 3506. Keep provider names, addresses and tax IDs offline. This estimate precedes care credits and minimum tax. If the review is missing, stop and check the agency instructions.
        Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
        CA-W2/1 2 50000.00,3000.00,50000.00,900.00 40000.00,3000.00,40000.00,900.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        8812 1=90000 2d=0 3=90000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=6546 14=4400 16a=0
        1040 status=2 1a=90000 1z=90000 2b=0 8=0 9=90000 10=0 11a=90000 11b=90000 12e=31500 13b=0 14=31500 15=58500 16=6546 18=6546 19=4400 21=4400 22=2146 23=0 24=2146 25a=6000 25b=0 25c=0 25d=6000 26=0 28=0 27a=0 32=0 33=6000 34=3854
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=90000 sub=0 add=0 agi=90000 deduction=11412 basis=78588 regular=1872 credits=1256 health=0 other=0 tax=616 paid=1800 over=1184 due=0 wages=90000 withheld=1800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 90,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 90,000.00 USD.
        Deduction 11,412.00 USD · taxable 78,588.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 78,588.00 USD · line 31 1,872.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 78,588.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 616.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Potential overpayment 1,184.00 USD before offsets and elections
        End of review · personal 2025 · 1 state worksheets
        """,
        "care-low25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Complete Schedule EIC for the verified qualifying children before filing. Check any Form 8862 requirement.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 6,000.00 USD of payments before the additional child credit.
        Federal payments · 25a 6,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 6,000.00 USD · 26 0.00 USD.
        Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
        Check Form 1040 and California Form 540 against the original W-2 records (2 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
        Check each W-2 box 10 and work-related care receipts. Use the private child care review in the current Start.html for Form 2441 and California FTB 3506. Keep provider names, addresses and tax IDs offline. This estimate precedes care credits and minimum tax. If the review is missing, stop and check the agency instructions.
        Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
        CA-W2/1 2 35000.00,3000.00,35000.00,900.00 25000.00,3000.00,25000.00,900.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        8812 1=60000 2d=0 3=60000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=2946 14=2946 16a=1454 count=2 16b=3400 17=1454 18a=60000 19=57500 20=8625 27=1454
        1040 status=2 1a=60000 1z=60000 2b=0 8=0 9=60000 10=0 11a=60000 11b=60000 12e=31500 13b=0 14=31500 15=28500 16=2946 18=2946 19=2946 21=2946 22=0 23=0 24=0 25a=6000 25b=0 25c=0 25d=6000 26=0 28=1454 27a=928 32=2382 33=8382 34=8382
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=60000 sub=0 add=0 agi=60000 deduction=11412 basis=48588 regular=750 credits=1256 health=0 other=0 tax=0 paid=1800 over=1800 due=0 wages=60000 withheld=1800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 60,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 60,000.00 USD.
        Deduction 11,412.00 USD · taxable 48,588.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 48,588.00 USD · line 31 750.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 48,588.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 0.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Potential overpayment 1,800.00 USD before offsets and elections
        End of review · personal 2025 · 1 state worksheets
        """,
        "single25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · single. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 1,000.58 USD of payments before the additional child credit.
        Federal payments · 25a 1,000.58 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 1,000.58 USD · 26 0.00 USD.
        Open the 2025 official forms kit in Finance to review elections, personal details and required attachments offline. Never send names, tax IDs or bank numbers here.
        CA-W2/1 0 41000.36,500.29,41000.36,150.25 34000.36,500.29,34000.36,150.25
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1040 status=1 1a=75001 1z=75001 2b=0 8=0 9=75001 10=0 11a=75001 11b=75001 12e=15750 13b=0 14=15750 15=59251 16=7955 18=7955 19=0 21=0 22=7955 23=0 24=7955 25a=1000.58 25b=0 25c=0 25d=1000.58 26=0 28=0 27a=0 32=0 33=1000.58 37=6954.42
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=75001 sub=0 add=0 agi=75001 deduction=5706 basis=69295 regular=2928 credits=153 health=0 other=0 tax=2775 paid=300.5 over=0 due=2474.5 wages=75001 withheld=301 dependents=0 taxpayers=1
        2025 · 1040 · single · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · single. Federal AGI 75,001.00 USD less 0.00 USD plus 0.00 USD gives state AGI 75,001.00 USD.
        Deduction 5,706.00 USD · taxable 69,295.00 USD · credits 153.00 USD · other tax 0.00 USD.
        Form 540 · line 19 69,295.00 USD · line 31 2,928.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 69,295.00 USD
        - credits · 153.00 USD
        - additional · 0.00 USD
        - tax · 2,775.00 USD
        - paid · 300.50 USD
        Using your reviewed state liability and payments
        Estimated balance due 2,474.50 USD
        End of review · personal 2025 · 1 state worksheets
        """,
        "wages25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 6,000.00 USD of payments before the additional child credit.
        Federal payments · 25a 6,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 6,000.00 USD · 26 0.00 USD.
        Open the 2025 official forms kit in Finance to review elections, personal details and required attachments offline. Never send names, tax IDs or bank numbers here.
        CA-W2/1 0 60000.00,6000.00,60000.00,1800.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1040 status=2 1a=60000 1z=60000 2b=0 8=0 9=60000 10=0 11a=60000 11b=60000 12e=31500 13b=0 14=31500 15=28500 16=2946 18=2946 19=0 21=0 22=2946 23=0 24=2946 25a=6000 25b=0 25c=0 25d=6000 26=0 28=0 27a=0 32=0 33=6000 34=3054
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=60000 sub=0 add=0 agi=60000 deduction=11412 basis=48588 regular=750 credits=306 health=0 other=0 tax=444 paid=1800 over=1356 due=0 wages=60000 withheld=1800 dependents=0 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 60,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 60,000.00 USD.
        Deduction 11,412.00 USD · taxable 48,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
        Form 540 · line 19 48,588.00 USD · line 31 750.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 48,588.00 USD
        - credits · 306.00 USD
        - additional · 0.00 USD
        - tax · 444.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Potential overpayment 1,356.00 USD before offsets and elections
        End of review · personal 2025 · 1 state worksheets
        """,
        "family25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Complete Schedule EIC for the verified qualifying children before filing. Check any Form 8862 requirement.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 6,000.00 USD of payments before the additional child credit.
        Federal payments · 25a 6,000.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 6,000.00 USD · 26 0.00 USD.
        Open the 2025 official forms kit in Finance to review elections, personal details and required attachments offline. Never send names, tax IDs or bank numbers here.
        CA-W2/1 2 60000.00,6000.00,60000.00,1800.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        8812 1=60000 2d=0 3=60000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=2946 14=2946 16a=1454 count=2 16b=3400 17=1454 18a=60000 19=57500 20=8625 27=1454
        1040 status=2 1a=60000 1z=60000 2b=0 8=0 9=60000 10=0 11a=60000 11b=60000 12e=31500 13b=0 14=31500 15=28500 16=2946 18=2946 19=2946 21=2946 22=0 23=0 24=0 25a=6000 25b=0 25c=0 25d=6000 26=0 28=1454 27a=928 32=2382 33=8382 34=8382
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=60000 sub=0 add=0 agi=60000 deduction=11412 basis=48588 regular=750 credits=1256 health=0 other=0 tax=0 paid=1800 over=1800 due=0 wages=60000 withheld=1800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 60,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 60,000.00 USD.
        Deduction 11,412.00 USD · taxable 48,588.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 48,588.00 USD · line 31 750.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 48,588.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 0.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Potential overpayment 1,800.00 USD before offsets and elections
        End of review · personal 2025 · 1 state worksheets
        """,
        "qbi25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 8995 · Enter business names and identifying numbers offline in the reviewed order. Verify each Section 199A amount and retain loss carryover records.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 16,500.00 USD of payments before the additional child credit.
        Federal payments · 25a 16,500.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 16,500.00 USD · 26 0.00 USD.
        Verify Schedule E line 28 details, column k guaranteed payments and any required separate activity statements. Totals appear on the first copy.
        Review basis, passive losses, section 179, QBI and state differences separately.
        ### Schedule E Part II · verify each recipient and passive or nonpassive column
        - north primary · 1065 box 1 12,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
          Reviewed net 12,000.00 USD · loss excluded 0.00 USD.
        - south spouse · 1065 box 1 8,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
          Reviewed net 8,000.00 USD · loss excluded 0.00 USD.
        Check all other boxes, state K-1 adjustments and qualified business income on Form 8995 or 8995-A. Keep distributions and basis separate from income.
        Schedule E copy 1 · A · rental birch
        Schedule E copy 1 · B · rental loft
        Schedule E copy 1 · line 28 row A · north primary
        Schedule E copy 1 · line 28 row B · south spouse
        Totals appear once on the first Schedule E. Verify property details, improvements, depreciation, loss limitations, carryovers and Forms 4562 and 8582.
        Official form transfer unavailable. Reconcile each activity and K-1, including basis, passive losses, qualified business income and state adjustments. Complete the required schedules separately. Keep this case in review.
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        8995 B1=12000 B2=8000 2=20000 3=0 4=20000 5=4000 6=0 7=0 8=0 9=0 10=4000 11=136500 12=0 13=136500 14=27300 15=4000 16=0 17=0
        8812 1=168000 2d=0 3=168000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=18978 14=4400 16a=0
        1040 status=2 1a=120000 1z=120000 2b=0 8=48000 9=168000 10=0 11a=168000 11b=168000 12e=31500 13a=4000 13b=0 14=35500 15=132500 16=18978 18=18978 19=4400 21=4400 22=14578 23=0 24=14578 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 34=1922
        S1 3=0 5=48000 10=48000 15=0 26=0
        E Adays=310 Ause=0 A3=24000 A12=3000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=10000 A21=14000 Bdays=310 Buse=0 B3=24000 B12=3000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=10000 B21=14000 PAg=0 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 23a=48000 23c=6000 23d=8000 23e=20000 24=28000 25=0 26=28000 32=20000 41=48000 29ah=20000 29ak=0 29bg=0 29bi=0 30=20000 31=0
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=168000 sub=0 add=0 agi=168000 deduction=11412 basis=156588 regular=7440 credits=1256 health=0 other=0 tax=6184 paid=1800 over=0 due=4384 wages=120000 withheld=1800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 168,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 168,000.00 USD.
        Deduction 11,412.00 USD · taxable 156,588.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 156,588.00 USD · line 31 7,440.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 156,588.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 6,184.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Estimated balance due 4,384.00 USD
        End of review · personal 2025 · 1 state worksheets
        """,
        "household25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 16,500.00 USD of payments before the additional child credit.
        Federal payments · 25a 16,500.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 16,500.00 USD · 26 0.00 USD.
        Verify Schedule E line 28 details, column k guaranteed payments and any required separate activity statements. Totals appear on the first copy.
        Review basis, passive losses, section 179, QBI and state differences separately.
        ### Schedule E Part II · verify each recipient and passive or nonpassive column
        - north primary · 1065 box 1 12,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
          Reviewed net 12,000.00 USD · loss excluded 0.00 USD.
        - south spouse · 1065 box 1 8,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 0.00 USD
          Reviewed net 8,000.00 USD · loss excluded 0.00 USD.
        Check all other boxes, state K-1 adjustments and qualified business income on Form 8995 or 8995-A. Keep distributions and basis separate from income.
        Schedule E copy 1 · A · rental birch
        Schedule E copy 1 · B · rental loft
        Schedule E copy 1 · line 28 row A · north primary
        Schedule E copy 1 · line 28 row B · south spouse
        Totals appear once on the first Schedule E. Verify property details, improvements, depreciation, loss limitations, carryovers and Forms 4562 and 8582.
        Official form transfer unavailable. Reconcile each activity and K-1, including basis, passive losses, qualified business income and state adjustments. Complete the required schedules separately. Keep this case in review.
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        8812 1=168000 2d=0 3=168000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=19858 14=4400 16a=0
        1040 status=2 1a=120000 1z=120000 2b=0 8=48000 9=168000 10=0 11a=168000 11b=168000 12e=31500 13b=0 14=31500 15=136500 16=19858 18=19858 19=4400 21=4400 22=15458 23=0 24=15458 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 34=1042
        S1 3=0 5=48000 10=48000 15=0 26=0
        E Adays=310 Ause=0 A3=24000 A12=3000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A13=0 A20=10000 A21=14000 Bdays=310 Buse=0 B3=24000 B12=3000 B14=1000 B18=4000 B16=1200 B17=200 B9=600 B13=0 B20=10000 B21=14000 PAg=0 PAh=12000 PAi=0 PAk=0 PBg=0 PBh=8000 PBi=0 PBk=0 23a=48000 23c=6000 23d=8000 23e=20000 24=28000 25=0 26=28000 32=20000 41=48000 29ah=20000 29ak=0 29bg=0 29bi=0 30=20000 31=0
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=168000 sub=0 add=0 agi=168000 deduction=11412 basis=156588 regular=7440 credits=1256 health=0 other=0 tax=6184 paid=1800 over=0 due=4384 wages=120000 withheld=1800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 168,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 168,000.00 USD.
        Deduction 11,412.00 USD · taxable 156,588.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 156,588.00 USD · line 31 7,440.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 156,588.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 6,184.00 USD
        - paid · 1,800.00 USD
        Using your reviewed state liability and payments
        Estimated balance due 4,384.00 USD
        End of review · personal 2025 · 1 state worksheets
        """,
        "north25" => """
        # 2025 form drafts · business 2025 north
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        - Form 1065 line 13 · 10,000.00 USD
        Form 1065 line 21 · Other deductions · 0.00 USD
        Verify deductibility, statements, limits and classification. Each cost belongs on one line only.
        - alpha · 4a services 0.00 USD · 4b capital 0.00 USD
        - beta · 4a services 0.00 USD · 4b capital 0.00 USD
        Verify line 7 and depreciation. Complete Schedule B, other K-1 items, capital, liabilities, ownership, book reconciliation, any required K-2/K-3 and state schedules.
        K-1 copy 1 · alpha
        K-1 copy 2 · beta
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=10000 23=20000 K1=20000 K4c=0 9=0 11=0 12=0 13=10000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
        K1 1=12000 4c=0 4a=0 4b=0
        K1 1=8000 4c=0 4a=0 4b=0
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
        2025 · 1065 · partnership · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · nexus
        Form 568 · regular LLC fee 0.00 USD plus annual tax 800.00 USD. Verify Schedule IW, member withholding, elective taxes and exceptions.
        Check entity and owner filings, apportionment, franchise, gross receipts, payroll and sales/use obligations.
        - revenue · 30,000.00 USD
        - tax · 800.00 USD
        - paid · 800.00 USD
        Using your reviewed state liability and payments
        Payments match estimated tax.
        End of review · business 2025 north · 1 state worksheets
        """,
        "south25" => """
        # 2025 form drafts · business 2025 south
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        - Form 1065 line 13 · 10,000.00 USD
        Form 1065 line 21 · Other deductions · 0.00 USD
        Verify deductibility, statements, limits and classification. Each cost belongs on one line only.
        - alpha · 4a services 0.00 USD · 4b capital 0.00 USD
        - beta · 4a services 0.00 USD · 4b capital 0.00 USD
        Verify line 7 and depreciation. Complete Schedule B, other K-1 items, capital, liabilities, ownership, book reconciliation, any required K-2/K-3 and state schedules.
        K-1 copy 1 · alpha
        K-1 copy 2 · beta
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=10000 23=20000 K1=20000 K4c=0 9=0 11=0 12=0 13=10000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
        K1 1=8000 4c=0 4a=0 4b=0
        K1 1=12000 4c=0 4a=0 4b=0
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
        2025 · 1065 · partnership · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · nexus
        Form 568 · regular LLC fee 0.00 USD plus annual tax 800.00 USD. Verify Schedule IW, member withholding, elective taxes and exceptions.
        Check entity and owner filings, apportionment, franchise, gross receipts, payroll and sales/use obligations.
        - revenue · 30,000.00 USD
        - tax · 800.00 USD
        - paid · 800.00 USD
        Using your reviewed state liability and payments
        Payments match estimated tax.
        End of review · business 2025 south · 1 state worksheets
        """,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    });
}
