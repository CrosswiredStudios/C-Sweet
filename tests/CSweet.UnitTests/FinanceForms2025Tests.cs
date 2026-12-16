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

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025PrivatePayrollReviewKeepsBothMemberSchedules()
    {
        const string sample = "payroll-household25";
        var packet = Reply2025(sample);
        var output = ReturnForms2026.CreateOfficialTransfer("personal 2025", packet);
        using var zip = new ZipArchive(new MemoryStream(output));
        using var reader = new StreamReader(zip.GetEntry("Start.html")!.Open());
        var page = reader.ReadToEnd();
        using var json = System.Text.Json.JsonDocument.Parse(page.Split("<script type=\"application/json\" id=\"source\">")[1].Split("</script>")[0]);
        var root = json.RootElement;
        Assert.Equal(2, root.GetProperty("jobs").GetArrayLength());
        Assert.Equal(2, root.GetProperty("kids").GetInt32());
        Assert.Equal(2, root.GetProperty("properties").GetArrayLength());
        Assert.Equal(2, root.GetProperty("owners").GetArrayLength());
        var lines = root.GetProperty("lines");
        Assert.Equal(190000, lines.GetProperty("SE-primary").GetProperty("8a").GetInt32());
        Assert.Equal(0, lines.GetProperty("SE-spouse").GetProperty("8a").GetInt32());
        Assert.Equal(7331, lines.GetProperty("1040").GetProperty("37").GetInt32());
        Assert.True(root.GetProperty("supplemental").TryGetProperty("S3", out _));
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), output);
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("payroll-credit25", 0)]
    [InlineData("payroll-extension25", 100)]
    public void Finance2025MultipleW2sOpenPrivateSocialSecurityReview(string sample, int extension)
    {
        var packet = Reply2025(sample);
        var output = ReturnForms2026.CreateOfficialTransfer("personal 2025", packet);
        using var zip = new ZipArchive(new MemoryStream(output));
        using var reader = new StreamReader(zip.GetEntry("Start.html")!.Open());
        var page = reader.ReadToEnd();
        using var json = System.Text.Json.JsonDocument.Parse(page.Split("<script type=\"application/json\" id=\"source\">")[1].Split("</script>")[0]);
        var root = json.RootElement;
        Assert.Contains("private Social Security review", packet);
        Assert.Contains("SocialSecurity.mount(", page);
        Assert.Equal(2, root.GetProperty("jobs").GetArrayLength());
        Assert.Equal(176100, root.GetProperty("socialWageCap").GetDecimal());
        Assert.Equal(620, root.GetProperty("assembly").GetProperty("socialSecurity").GetProperty("employeeBps").GetInt32());
        Assert.EndsWith(".f1_28[0]", root.GetProperty("maps").GetProperty("S3").GetProperty("11")[0].GetString());
        var lines = root.GetProperty("lines");
        Assert.Equal(398-extension, lines.GetProperty("1040").GetProperty("37").GetInt32());
        Assert.Equal(extension > 0, lines.TryGetProperty("S3", out var schedule));
        if (extension > 0)
        {
            Assert.Equal(extension, schedule.GetProperty("15").GetInt32());
            Assert.False(schedule.TryGetProperty("11", out _));
        }
        Assert.Equal(extension == 0, root.GetProperty("supplemental").TryGetProperty("S3", out _));
        Assert.NotEmpty(root.GetProperty("splitOriginal").GetProperty("plan").GetBytesFromBase64());
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), output);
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
        if (sample == "family25") reply = LiveWageReply(sample, reply);
        // The corrected entry journey and two-photo journey must reach the identical forms payload.
        if (sample == "single25" && Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 })
            Assert.Equal(reply, FormReply("entry-final25", ""));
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
        Assert.Contains("PaperReview.mount(", page);
        Assert.DoesNotContain("__OFFLINE_PAPER__", page);
        Assert.Contains("Print private checklist", page);
        Assert.Contains("TaxResidence.mount(", page);
        Assert.Contains("RenterCredit.mount(", page);
        Assert.Contains("Installments.mount(", page);
        Assert.DoesNotContain("__OFFLINE_INSTALLMENTS__", page);
        Assert.DoesNotContain("__OFFLINE_RESIDENCE__", page);
        Assert.DoesNotContain("__OFFLINE_RENTER__", page);
        Assert.DoesNotContain("__OFFLINE_PAYMENTS__", page);
        Assert.Contains("settlement.entityFilings=memberFiling.read()", page);
        Assert.Contains("TaxPdf.bundle(settlement,docs,attachments)", page);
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
        var postal = assembly.GetProperty("postal");
        Assert.Equal("original-resident-usps-v1", postal.GetProperty("method").GetString());
        Assert.Equal("CA", postal.GetProperty("state").GetString());
        Assert.Equal(new[] { "1040", "CA540" },
            postal.GetProperty("forms").EnumerateArray().Select(r => r.GetProperty("form").GetString()));
        Assert.Equal(new[] { "37", "114" },
            postal.GetProperty("forms").EnumerateArray().Select(r => r.GetProperty("line").GetString()));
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
        Assert.Equal(new[] { "01","1A","02","03","07","08","13","17","21","32","43","47","55","56","71","72","179","858" },
            us.Skip(1).Select(row => row.GetProperty("sequence").GetString()));
        Assert.Equal(6, assembly.GetProperty("state")[0].GetProperty("pages").GetInt32());
        var minimum = assembly.GetProperty("minimumTax");
        Assert.Equal("ordinary-income-v1", minimum.GetProperty("method").GetString());
        var extra = data.RootElement.GetProperty("supplemental");
        Assert.Equal(count == 5 ? new[] { "6251", "CAP", "S2", "2441", "CA3506", "S3" }
            : sample == "single25" ? new[] { "6251", "CAP", "S2", "S3" }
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
        Assert.Equal("private-originals-v1", deposit.GetProperty("editable").GetString());
        Assert.Equal("Federal-Copy", assembly.GetProperty("prepared").GetProperty("federalCopyFolder").GetString());
        var split = data.RootElement.GetProperty("splitOriginal");
        var bytes8888 = split.GetProperty("bytes").GetBytesFromBase64();
        Assert.Equal(split.GetProperty("length").GetInt32(), bytes8888.Length);
        Assert.True(bytes8888.AsSpan().StartsWith("%PDF-"u8));
        Assert.Null(zip.GetEntry("8888.pdf"));
        Assert.False(data.RootElement.GetProperty("originals").TryGetProperty("8888", out _));
        using (var form = System.Text.Json.JsonDocument.Parse(split.GetProperty("plan").GetBytesFromBase64()))
        {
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
        "payroll-household25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 8995 · Enter business names and identifying numbers offline in the reviewed order. Verify each Section 199A amount and retain loss carryover records.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 24,300.00 USD of payments before the additional child credit.
        Federal payments · 25a 24,300.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 24,300.00 USD · 26 0.00 USD.
        Verify Schedule E line 28 details, column k guaranteed payments and any required separate activity statements. Totals appear on the first copy.
        Review basis, passive losses, section 179, QBI and state differences separately.
        ### Schedule E Part II · verify each recipient and passive or nonpassive column
        - north primary · 1065 box 1 12,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 12,000.00 USD
          Reviewed net 12,000.00 USD · loss excluded 0.00 USD.
        - south spouse · 1065 box 1 8,000.00 USD · box 2 0.00 USD · guaranteed 0.00 USD · SE input 8,000.00 USD
          Reviewed net 8,000.00 USD · loss excluded 0.00 USD.
        Check all other boxes, state K-1 adjustments and qualified business income on Form 8995 or 8995-A. Keep distributions and basis separate from income.
        Schedule E copy 1 · A · rental birch
        Schedule E copy 1 · B · rental loft
        Schedule E copy 1 · line 28 row A · north primary
        Schedule E copy 1 · line 28 row B · south spouse
        Totals appear once on the first Schedule E. Verify property details, improvements, depreciation, loss limitations, carryovers and Forms 4562 and 8582.
        Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
        Check Form 1040 and California Form 540 against the original W-2 records (2 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
        Check the California home at filing section privately, including whether you filed a 2024 resident return. If you paid rent for your own principal home, review the California renter’s credit in Start.html before allocating a refund. This estimate excludes that credit. Keep landlord and address details out of chat.
        Check W-2 boxes 3, 4 and 7 separately for each spouse in the private Social Security review in Start.html. Check for excess withholding across employers on Schedule 3 line 11. This estimate excludes it. Do not add it to income tax withholding. Resolve any single-employer error with payroll first. Keep employer IDs and payroll details offline.
        Check estimated tax in Start.html even if a refund appears. Have both prior returns and dated payment confirmations ready. Use the private installment review for Form 2210 and FTB 5805. Verify any waivers, special deadlines and required attachments separately. Keep prior-year figures offline.
        Check each W-2 box 10 and work-related care receipts. Use the private child care review in the current Start.html for Form 2441 and California FTB 3506. Keep provider names, addresses and tax IDs offline. This estimate precedes care credits and minimum tax. If the review is missing, stop and check the agency instructions.
        Reconcile Schedule E. Direct rentals 2 · recipient K-1s 2. Keep each partnership return separate.
        Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
        Form 4562 · rental birch · building 07/2025 · basis 330,000.00 USD · line 22 5,500.00 USD.
        Form 4562 · rental loft · building 10/2025 · basis 132,000.00 USD · line 22 1,000.00 USD.
        Answer Schedule E questions A and B in the private guide. Check rental payments and required information returns separately. The guide cannot file Forms 1099.
        Verify each filer’s Schedule SE line 8a, box 14 code A amount, deductible half and adjustments to qualified business income. No optional methods or additional payroll taxes.
        CA-ROWS/1 birch,loft|north:primary,south:spouse|2|build=7:330000,10:132000|earn=12000,8000
        CA-E/1 2 110000.00,13500.00,110000.00,3900.00 80000.00,10800.00,80000.00,3900.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=190000 9=0 10=0 11=321 12=321 13=161
        SE-spouse 2=8000 3=8000 4a=7388 4c=7388 6=7388 8d=0 9=176100 10=916 11=214 12=1130 13=565
        8995 B1=11839 B2=7435 2=19274 3=0 4=19274 5=3855 6=0 7=0 8=0 9=0 10=3855 11=207274 12=0 13=207274 14=41455 15=3855 16=0 17=0
        8812 1=238774 2d=0 3=238774 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=34580.18 14=4400 16a=0
        1040 status=2 1a=190000 1z=190000 2b=0 8=49500 9=239500 10=726 11a=238774 11b=238774 12e=31500 13a=3855 13b=0 14=35355 15=203419 16=34580.18 18=34580.18 19=4400 21=4400 22=30180.18 23=1451 24=31631.18 25a=24300 25b=0 25c=0 25d=24300 26=0 28=0 27a=0 32=0 33=24300 37=7331.18
        S1 3=0 5=49500 10=49500 15=726 26=726
        S2 4=1451 11=0 12=0 21=1451
        E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=80 Buse=0 B3=24000 B12=3000 B14=1000 B18=1000 B16=1200 B17=200 B9=600 B13=0 B20=7000 B21=17000 PAg=0 PAh=0 PAi=0 PAk=12000 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=6000 23d=6500 23e=18500 24=29500 25=0 26=29500 32=20000 41=49500 29ah=0 29ak=20000 29bg=0 29bi=0 30=20000 31=0
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=238774 sub=0 add=0 agi=238774 deduction=11412 basis=227362 regular=14022 credits=1256 health=0 other=0 tax=12766 paid=7800 over=0 due=4966 wages=190000 withheld=7800 dependents=2 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 238,774.00 USD less 0.00 USD plus 0.00 USD gives state AGI 238,774.00 USD.
        Deduction 11,412.00 USD · taxable 227,362.00 USD · credits 1,256.00 USD · other tax 0.00 USD.
        Form 540 · line 19 227,362.00 USD · line 31 14,022.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 227,362.00 USD
        - credits · 1,256.00 USD
        - additional · 0.00 USD
        - tax · 12,766.00 USD
        - paid · 7,800.00 USD
        Using your reviewed state liability and payments
        Estimated balance due 4,966.00 USD
        End of review · personal 2025 · 1 state worksheets
        """,
        "payroll-credit25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 24,300.00 USD of payments before the additional child credit.
        Federal payments · 25a 24,300.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 24,300.00 USD · 26 0.00 USD.
        Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
        Check Form 1040 and California Form 540 against the original W-2 records (2 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
        Check the California home at filing section privately, including whether you filed a 2024 resident return. If you paid rent for your own principal home, review the California renter’s credit in Start.html before allocating a refund. This estimate excludes that credit. Keep landlord and address details out of chat.
        Check W-2 boxes 3, 4 and 7 separately for each spouse in the private Social Security review in Start.html. Check for excess withholding across employers on Schedule 3 line 11. This estimate excludes it. Do not add it to income tax withholding. Resolve any single-employer error with payroll first. Keep employer IDs and payroll details offline.
        Check estimated tax in Start.html even if a refund appears. Have both prior returns and dated payment confirmations ready. Use the private installment review for Form 2210 and FTB 5805. Verify any waivers, special deadlines and required attachments separately. Keep prior-year figures offline.
        Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
        CA-W2/1 0 110000.00,13500.00,110000.00,3900.00 80000.00,10800.00,80000.00,3900.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1040 status=2 1a=190000 1z=190000 2b=0 8=0 9=190000 10=0 11a=190000 11b=190000 12e=31500 13b=0 14=31500 15=158500 16=24698 18=24698 19=0 21=0 22=24698 23=0 24=24698 25a=24300 25b=0 25c=0 25d=24300 26=0 28=0 27a=0 32=0 33=24300 37=398
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=190000 sub=0 add=0 agi=190000 deduction=11412 basis=178588 regular=9486 credits=306 health=0 other=0 tax=9180 paid=7800 over=0 due=1380 wages=190000 withheld=7800 dependents=0 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 190,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 190,000.00 USD.
        Deduction 11,412.00 USD · taxable 178,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
        Form 540 · line 19 178,588.00 USD · line 31 9,486.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 178,588.00 USD
        - credits · 306.00 USD
        - additional · 0.00 USD
        - tax · 9,180.00 USD
        - paid · 7,800.00 USD
        Using your reviewed state liability and payments
        Estimated balance due 1,380.00 USD
        End of review · personal 2025 · 1 state worksheets
        """,
        "payroll-extension25" => """
        # 2025 form drafts · personal 2025
        Incomplete review copy only. Do not file, sign or issue. This snapshot stays in chat. Regenerate after edits.
        Check the current instructions, missing lines, attachments, names, identifiers and elections offline. Blank fields are unresolved or outside this calculation.
        Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
        Check all identifying fields, dependent details, elections, digital assets, qualified business income, EITC, credits, estimated penalties, refund instructions and signatures separately. California or other state returns may require further schedules.
        Form 1040 · joint. Check age, blindness, dependents, income classifications, deduction eligibility, credit limits, AMT, NIIT and Additional Medicare Tax.
        Reconcile 24,400.00 USD of payments before the additional child credit.
        Federal payments · 25a 24,300.00 USD · 25b 0.00 USD · 25c 0.00 USD · 25d 24,300.00 USD · 26 0.00 USD. Schedule 3 line 10 and Form 1040 line 31 · extension 100.00 USD.
        Attach Schedule 3. Check the federal extension payment against IRS records. Exclude fees and payments already claimed on line 26. Review any allocation with a former spouse separately.
        Extract the official forms kit from Finance. Open Start.html offline, verify the assumptions and save editable review PDFs in the updated guide. Enter identity details only on your private device. Never send names, tax IDs or bank numbers here.
        Check Form 1040 and California Form 540 against the original W-2 records (2 expected). Review the attachment instructions and compare every printed checkbox and repeated field.
        Check the California home at filing section privately, including whether you filed a 2024 resident return. If you paid rent for your own principal home, review the California renter’s credit in Start.html before allocating a refund. This estimate excludes that credit. Keep landlord and address details out of chat.
        Check W-2 boxes 3, 4 and 7 separately for each spouse in the private Social Security review in Start.html. Check for excess withholding across employers on Schedule 3 line 11. This estimate excludes it. Do not add it to income tax withholding. Resolve any single-employer error with payroll first. Keep employer IDs and payroll details offline.
        Check estimated tax in Start.html even if a refund appears. Have both prior returns and dated payment confirmations ready. Use the private installment review for Form 2210 and FTB 5805. Verify any waivers, special deadlines and required attachments separately. Keep prior-year figures offline.
        Finish any missing fields and attachments, review signatures and check the required filing channel. This download does not file a return.
        Check 2025 payments against both accounts. Form 1040 line 26 including any 2024 amount applied 0.00 USD. Schedule 3 line 10 federal extension 100.00 USD. Form 540 line 72 estimates 0.00 USD, 2024 amount applied 0.00 USD, 3519 extension 0.00 USD. Keep LLC payments separate. Review late or uneven payments and any required penalty forms separately.
        CA-W2/2 0 0.00,0.00,0.00,0.00,100.00 110000.00,13500.00,110000.00,3900.00 80000.00,10800.00,80000.00,3900.00
        Download in Finance. The private ZIP contains federal PDF drafts and separate state worksheets.
        ```text
        CSWEET-2025/1
        1040 status=2 1a=190000 1z=190000 2b=0 8=0 9=190000 10=0 11a=190000 11b=190000 12e=31500 13b=0 14=31500 15=158500 16=24698 18=24698 19=0 21=0 22=24698 23=0 24=24698 25a=24300 25b=0 25c=0 25d=24300 26=0 28=0 27a=0 31=100 32=100 33=24400 37=298
        S3 10=100 15=100
        END
        ```
        ## State worksheet · CA
        CSWEET-STATE/1 CA resident california STATE federal=190000 sub=0 add=0 agi=190000 deduction=11412 basis=178588 regular=9486 credits=306 health=0 other=0 tax=9180 paid=7800 over=0 due=1380 wages=190000 withheld=7800 dependents=0 taxpayers=2
        2025 · 1040 · joint · Review only. Verify state adjustments, taxes and payments separately.

        ### [CA authority](https://www.ftb.ca.gov/forms/) · 2025 · resident
        Resident reconciliation · joint. Federal AGI 190,000.00 USD less 0.00 USD plus 0.00 USD gives state AGI 190,000.00 USD.
        Deduction 11,412.00 USD · taxable 178,588.00 USD · credits 306.00 USD · other tax 0.00 USD.
        Form 540 · line 19 178,588.00 USD · line 31 9,486.00 USD · behavioral health tax 0.00 USD. Verify Schedule CA, standard or itemized deduction, exemption phaseout, coverage and other taxes.
        Reconcile resident and source income, part-year dates, additions, subtractions, credits and local tax.
        - base · 178,588.00 USD
        - credits · 306.00 USD
        - additional · 0.00 USD
        - tax · 9,180.00 USD
        - paid · 7,800.00 USD
        Using your reviewed state liability and payments
        Estimated balance due 1,380.00 USD
        End of review · personal 2025 · 1 state worksheets
        """,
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
