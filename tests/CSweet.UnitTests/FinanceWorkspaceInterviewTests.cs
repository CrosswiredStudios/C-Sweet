using CSweet.UI.Components.Communications;
using CSweet.UI.Components.Finance;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task FinanceWorkspaceGuidedInterviewStagesOnlyReviewedAnswersForMatchingCase()
    {
        var org = Guid.NewGuid();
        var handler = new FinanceHandler(org, true);
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime>(new PacketDownload());
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int id = await renderer.OpenDesk(org);
            await renderer.Click(id, "Personal");
            await renderer.Click(id, "Tax prep");
            await renderer.Select(id, 0, "2025");
            var chat = renderer.Child<ContextualAgentChat>(id);
            Assert.Equal("[personal 2025] ", chat.Instance.Prefix);
            Assert.Equal("interview", chat.Instance.Suggestions["Continue interview"]);
            await renderer.Click(id, "Check official forms eligibility");
            Assert.True(renderer.HasInput(chat.Id, "official forms"));
            await renderer.Click(id, "Start or resume interview");
            Assert.True(renderer.HasInput(chat.Id, "interview"));

            static string Step(string key) =>
                $"# Tax interview · personal 2025\n\nW-2s 0/? · Rentals 0/? · K-1s 0/? · 18 open items\n\nQuestion\n\nNext field · {key}";
            async Task<int> Render(string reply)
            {
                int fragment = await renderer.RenderTools(chat.Instance, reply);
                return renderer.Child<FinanceTaxInterview>(fragment).Id;
            }

            var federalOnly = FormReply("two-job-federal25", Step("payments")
                .Replace("Question", "W-2 payments only · payments only 2025 federal 1200.50"));
            var caOnly = FormReply("two-job-ca25", Step("state CA paid")
                .Replace("Question", "W-2 payments only · payments only 2025 ca 350.60"));
            foreach (var (question, withholdingAction) in new[] { (federalOnly, "payments only 2025 federal 1200.50"),
                                                       (caOnly, "payments only 2025 ca 350.60") })
            {
                var withholding = await Render(question);
                Assert.False(renderer.HasInput(chat.Id, withholdingAction));
                await renderer.Click(withholding, "Review W-2 withholding only");
                Assert.True(renderer.HasInput(chat.Id, withholdingAction));
            }
            foreach (var invalid in new[] { federalOnly.Replace("federal 1200.50", "ca 1200.50"),
                    federalOnly.Replace("1200.50", "1200.50 extra"),
                    federalOnly.Replace("W-2 payments only · ", "W-2 payments only · 1\nW-2 payments only · ") })
            {
                int frame = await renderer.RenderTools(chat.Instance, invalid);
                Assert.Null(renderer.Child<FinanceTaxInterview>(frame).Instance.Withholding);
            }

            async Task CheckJobs(string answer, string assignment)
            {
                int fragment = await renderer.RenderTools(chat.Instance, answer);
                var form = renderer.Child<FinanceTaxInterview>(fragment);
                var jobReview = form.Instance.SocialJobs;
                Assert.NotNull(jobReview);
                Assert.Equal(assignment.Length, jobReview.Jobs.Count);
                string command = $"se wages 2025 {jobReview.Key} {assignment}";
                for (int i = 0; i < assignment.Length; i++)
                    await renderer.Select(form.Id, i, assignment[i].ToString());
                Assert.False(renderer.HasInput(chat.Id, command));
                await renderer.Click(form.Id, "Review Schedule SE wages");
                Assert.True(renderer.HasInput(chat.Id, command));
            }

            var social = FormReply("social-assignment25", Step("sswages").Replace("W-2s 0/?", "W-2s 3/3")
                .Replace("Question", "Schedule SE jobs · joint 1122334455667788 30000.00,31900.20,100.00 40000.00,41000.00,0.00 50000.00,48990.30,10.00"));
            await CheckJobs(social, "psp");
            foreach (string badAnswer in new[] { social.Replace("3/3", "3/4"), social.Replace("30000.00,", "-30000.00,"),
                    social.Replace("· joint ", "· joint extra "), social.Replace("Schedule SE jobs · ", "Schedule SE jobs · x\nSchedule SE jobs · ") })
            {
                int fragment = await renderer.RenderTools(chat.Instance, badAnswer);
                Assert.Null(renderer.Child<FinanceTaxInterview>(fragment).Instance.SocialJobs);
            }
            if (Environment.GetEnvironmentVariable("CSWEET_TAX_LIVE_HANDOFF_2025") == "1")
                await CheckJobs(FormReply("social-live25", ""), "p");

            string first = FormReply("guide25", Step("jobs"));
            int jobs = await Render(first);
            await renderer.Select(jobs, 0, "1", "oninput");
            await renderer.Click(jobs, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "jobs 1"));

            if (Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR") is { Length: > 0 })
            {
                int proposal = await Render(FormReply("proposal-ocr-family25", Step("confirm w2")));
                await renderer.Click(proposal, "Review W-2 confirmation");
                Assert.True(renderer.HasInput(chat.Id, "confirm w2"));
            }
            async Task<int> WageForm(string answer) =>
                renderer.Child<FinanceWageEntry>(await Render(answer)).Id;

            const string review = "Review W-2 boxes";
            int entry = await WageForm(FormReply("entry-upload25", Step("upload")));
            await renderer.Select(entry, 0, "41000.36", "oninput");
            await renderer.Select(entry, 1, "500.29", "oninput");
            Assert.True(renderer.Disabled(entry, review));
            await renderer.Select(entry, 0, "CA");
            await renderer.Select(entry, 2, "41000.36", "oninput");
            await renderer.Select(entry, 3, "150.251", "oninput");
            Assert.True(renderer.Disabled(entry, review));
            await renderer.Select(entry, 3, "150.25", "oninput");
            await renderer.Click(entry, review);
            Assert.True(renderer.HasInput(chat.Id, "w2 enter 2025 41000.36 500.29 CA 41000.36 150.25"));

            const string example = "confirm w2 abcdefghijklmnop";
            string pending = FormReply("entry-approval25", Step(example).Replace("Question",
                $"Proposal only. 2025 W-2 · box 1 41,000.36 USD · box 2 500.29 USD\nUse “{example}” to accept."));
            string action = pending.Split("Next field · ")[^1].Trim();
            int consent = await Render(pending);
            await renderer.Click(consent, "Review W-2 confirmation");
            Assert.True(renderer.HasInput(chat.Id, action));
            Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(chat.Instance, pending.Replace("Next field · " + action, "Next field · confirm w2 abcdefghabcdefgh"))));
            Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(chat.Instance, pending.Replace(action, action + " discard"))));
            Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(chat.Instance, pending.Replace("personal 2025", "personal 2026"))));
            Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(chat.Instance, pending.Replace("personal 2025", "business 2025"))));
            int correction = renderer.Child<FinanceWageEntry>(consent).Id;
            await renderer.Select(correction, 0, "41000", "oninput");
            await renderer.Select(correction, 1, "500", "oninput");
            await renderer.Select(correction, 0, "none");
            await renderer.Click(correction, review);
            Assert.True(renderer.HasInput(chat.Id, "w2 correct 2025 41000 500 none"));

            string numbered = FormReply("entry-replace25", Step("w2 replace").Replace("W-2s 0/?",
                "### Confirmed wage statements\nW-2 1 · 2025 W-2\nW-2 2 · 2025 W-2\nW-2s 2/2"));
            int replace = await WageForm(numbered);
            await renderer.Select(replace, 0, "CA");
            string[] boxes = ["2", "34000.36", "500.29", "34000.36", "150.25"];
            for (int i = 0; i < boxes.Length; i++) await renderer.Select(replace, i, boxes[i], "oninput");
            await renderer.Click(replace, review);
            Assert.True(renderer.HasInput(chat.Id, "w2 replace 2 2025 34000.36 500.29 CA 34000.36 150.25"));
            Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(chat.Instance, Step("w2 replace"))));

            int rental = await Render(FormReply("rental25", Step("add rental")));
            await renderer.Select(rental, 0, "Loft", "oninput");
            await renderer.Click(rental, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "rental loft"));
            var paymentPrompt = Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR") is { Length: > 0 }
                ? FormReply("state-payments-ocr-family25", Step("state CA paid"))
                : Step("state CA paid");
            int california = await Render(paymentPrompt);
            int estimates = renderer.Child<FinanceTaxOrganizer>(california).Id;
            await renderer.Select(estimates, 0, "300.25", "oninput");
            await renderer.Select(estimates, 1, "200", "oninput");
            await renderer.Select(estimates, 2, "299.25", "oninput");
            await renderer.Click(estimates, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "state CA payments 300.25 200 299.25"));
            int costs = await Render(Step("rental loft expenses"));
            int expenses = renderer.Child<FinanceTaxOrganizer>(costs).Id;
            await renderer.Select(expenses, 4, "600", "oninput");
            await renderer.Select(expenses, 9, "1200", "oninput");
            await renderer.Select(expenses, 10, "200", "oninput");
            await renderer.Click(expenses, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "rental loft costs 9=600 16=1200 17=200"));

            int depreciation = await Render(FormReply("building-question25", Step("rental birch depreciation")));
            int building = renderer.Child<FinanceTaxOrganizer>(depreciation).Id;
            await renderer.Select(building, 0, "330000", "oninput");
            await renderer.Select(building, 1, "2025", "oninput");
            await renderer.Select(building, 2, "7", "oninput");
            await renderer.Click(building, "Review depreciation");
            Assert.True(renderer.HasInput(chat.Id, "rental birch building 330000 2025 7"));
            await renderer.Select(building, 3, "66000", "oninput");
            await renderer.Select(building, 4, "12", "oninput");
            await renderer.Click(building, "Review depreciation");
            Assert.True(renderer.HasInput(chat.Id, "rental birch building 330000 2025 7 addition 66000 12"));
            await renderer.Select(building, 1, "2021", "oninput");
            await renderer.Select(building, 5, "13200", "oninput");
            await renderer.Select(building, 6, "10", "oninput");
            await renderer.Select(building, 1, "sl");
            await renderer.Select(building, 7, "41500", "oninput");
            await renderer.Click(building, "Add earlier improvement");
            await renderer.Select(building, 8, "33000", "oninput");
            await renderer.Select(building, 9, "2950", "oninput");
            await renderer.Select(building, 10, "2022", "oninput");
            await renderer.Select(building, 11, "7", "oninput");
            await renderer.Select(building, 2, "table");
            await renderer.Click(building, "Review depreciation");
            Assert.True(renderer.HasInput(chat.Id, "rental birch building 330000 2021 7 prior sl 41500 asset 33000 2022 7 table 2950 addition 66000 12 addition 13200 10"));
            await renderer.Click(building, "Remove earlier improvement");
            await renderer.Click(building, "Review depreciation");
            Assert.True(renderer.HasInput(chat.Id, "rental birch building 330000 2021 7 prior sl 41500 addition 66000 12 addition 13200 10"));

            int link = renderer.Child<FinanceTaxOrganizer>(await Render(Step("add k1"))).Id;
            await renderer.Select(link, 2, "linked");
            await renderer.Select(link, 1, "spouse");
            await renderer.Select(link, 0, "South", "oninput");
            await renderer.Select(link, 1, "Alpha", "oninput");
            await renderer.Click(link, "Review K-1 preview request");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse preview alpha"));

            const string sample = "k1 south spouse import alpha abcdefghijklmnop";
            string preview = Environment.GetEnvironmentVariable("CSWEET_TAX_LINKED_OCR_2025") is { Length: > 0 }
                ? FormReply("import-south25", "")
                : Step(sample).Replace("W-2s ", $"Preview only · 2025 · LLC south · member alpha → spouse\nSend “{sample}” to import or “k1 cancel” to discard.\nW-2s ");
            var approval = preview.Split("Next field · ")[^1].Trim();
            Assert.StartsWith("k1 south spouse import alpha ", approval);
            int import = await Render(preview);
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse preview alpha"));
            await renderer.Click(import, "Review K-1 import");
            Assert.True(renderer.HasInput(chat.Id, approval));
            await renderer.Click(import, "Discard preview");
            Assert.True(renderer.HasInput(chat.Id, "k1 cancel"));
            int refresh = await Render(Step("k1 north primary preview beta"));
            await renderer.Click(refresh, "Review updated K-1");
            Assert.True(renderer.HasInput(chat.Id, "k1 north primary preview beta"));

            var linkedStep = Environment.GetEnvironmentVariable("CSWEET_TAX_LINKED_OCR_2025") is { Length: > 0 }
                ? FormReply("linked-confirm-south25", "")
                : Step("k1 south spouse confirm services linked");
            var linkedService = await Render(linkedStep);
            await renderer.Click(linkedService, "Review service payment confirmation");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse confirm services"));
            var linkedLoss = await Render(Step("k1 elm spouse confirm linked"));
            await renderer.Click(linkedLoss, "Review confirmation");
            Assert.True(renderer.HasInput(chat.Id, "k1 elm spouse confirm"));
            int treatment = await Render(FormReply("treatment25", Step("k1 north spouse treatment")));
            await renderer.Select(treatment, 0, "nonpassive");
            await renderer.Select(treatment, 1, "passive");
            await renderer.Click(treatment, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "k1 north spouse treatment nonpassive passive"));

            var losses = FormReply("loss-question25", Step("passive confirm 0123456789ab"));
            int passive = await Render(losses);
            await renderer.Click(passive, "Review confirmation");
            Assert.True(renderer.HasInput(chat.Id, losses.Split("Next field · ")[^1].Trim()));
            int prior = await Render(FormReply("prior-question25", Step("passive confirm 123456789abc")));
            var carry = renderer.Child<FinancePriorPassive>(prior).Id;
            await renderer.Select(carry, 0, "Loft", "oninput");
            await renderer.Select(carry, 1, "13000", "oninput");
            await renderer.Select(carry, 2, "13000", "oninput");
            await renderer.Click(carry, "Review prior loss");
            Assert.True(renderer.HasInput(chat.Id, "passive prior rental loft 13000 13000"));
            await renderer.Select(carry, 1, "0", "oninput");
            await renderer.Select(carry, 2, "5000", "oninput");
            await renderer.Click(carry, "Review prior loss");
            Assert.True(renderer.HasInput(chat.Id, "passive prior rental loft 0 5000"));
            await renderer.Select(carry, 0, "primary");
            await renderer.Select(carry, 0, "North", "oninput");
            await renderer.Select(carry, 1, "18000", "oninput");
            await renderer.Select(carry, 2, "18000", "oninput");
            await renderer.Click(carry, "Review prior loss");
            Assert.True(renderer.HasInput(chat.Id, "passive prior k1 north primary 18000 18000"));
            await renderer.Select(carry, 2, "17000", "oninput");
            await renderer.Click(carry, "Review prior loss");
            Assert.True(renderer.HasInput(chat.Id, "passive prior k1 north primary 18000 17000"));

            int basisStep = await Render(FormReply("basis-question25", Step("k1 south spouse losses")));
            var basis = renderer.Child<FinancePartnerBasis>(basisStep).Id;
            foreach (var (index, value) in new[] { "7000", "7000", "0", "0" }.Index())
                await renderer.Select(basis, index, value, "oninput");
            await renderer.Select(basis, 0, "passive");
            await renderer.Click(basis, "Review outside basis");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 7000 0 0 passive"));
            await renderer.Select(basis, 1, "2000", "oninput");
            Assert.True(renderer.Disabled(basis, "Review outside basis"));
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 7000 0 0 passive"));
            await renderer.Select(basis, 0, "separate");
            await renderer.Click(basis, "Review outside basis");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 2000 0 0 passive separate"));
            await renderer.Select(basis, 3, "2001", "oninput");
            await renderer.Select(basis, 0, "separate");
            Assert.True(renderer.Disabled(basis, "Review outside basis"));
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 2000 0 0 passive separate"));
            await renderer.Select(basis, 0, "nonpassive");
            Assert.True(renderer.Disabled(basis, "Review outside basis"));
            await renderer.Select(basis, 3, "0", "oninput");
            Assert.True(renderer.Disabled(basis, "Review outside basis"));
            await renderer.Select(basis, 0, "nonpassive");
            await renderer.Click(basis, "Review outside basis");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 2000 0 0 nonpassive separate"));
            await renderer.Select(basis, 1, "7000", "oninput");
            await renderer.Select(basis, 0, "nonpassive");
            await renderer.Click(basis, "Review outside basis");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis 7000 7000 0 0 nonpassive"));
            await renderer.Click(basis, "Review clearing basis");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse basis clear"));

            bool linkedWages = Environment.GetEnvironmentVariable("CSWEET_TAX_LINKED_OCR_2025") is { Length: > 0 };
            int proposalQbi = await Render(linkedWages ? FormReply("member-qbi25", "") : Step("qbi linked"));
            await renderer.Select(proposalQbi, 0, "linked");
            await renderer.Select(proposalQbi, 0, "0", "oninput");
            await renderer.Click(proposalQbi, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "qbi linked 0"));
            int reviewQbi = await Render(linkedWages ? FormReply("member-review25", "") : Step("qbi confirm"));
            await renderer.Click(reviewQbi, "Review confirmation");
            Assert.True(renderer.HasInput(chat.Id, "qbi confirm"));
            int allocate = await Render(FormReply("allocate-request25", Step("qbi allocate")));
            await renderer.Select(allocate, 0, "linked");
            await renderer.Select(allocate, 0, "0", "oninput");
            await renderer.Click(allocate, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "qbi allocate 0"));
            const string grossAction = "qbi confirm gross 123456abcdef";
            var split = FormReply("allocate-review25", Step(grossAction)
                .Replace("Question", $"Form 8995 · Verify before “{grossAction}”."));
            int splitReview = await Render(split);
            Assert.True(renderer.HasInput(chat.Id, "qbi allocate 0"));
            await renderer.Click(splitReview, "Review allocation confirmation");
            Assert.True(renderer.HasInput(chat.Id, split.Split("Next field · ")[^1].Trim()));

            var rentalQuestion = FormReply("rental-qbi-question25",
                Step("qbi linked").Replace("Question", "Rental choices · birch loft"));
            int rentals = await Render(rentalQuestion);
            await renderer.Select(rentals, 0, "rentals");
            await renderer.Select(rentals, 0, "0", "oninput");
            await renderer.Select(rentals, 1, "162");
            await renderer.Select(rentals, 2, "162");
            await renderer.Click(rentals, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "qbi rentals 0 birch:162 loft:162"));
            const string confirmRentals = "qbi confirm rentals 123456abcdef";
            var rentalPreview = FormReply("rental-qbi-review25", Step(confirmRentals)
                .Replace("Question", $"Form 8995 · Verify before “{confirmRentals}”."));
            int rentalReview = await Render(rentalPreview);
            await renderer.Click(rentalReview, "Review rental confirmation");
            Assert.True(renderer.HasInput(chat.Id, rentalPreview.Split("Next field · ")[^1].Trim()));
            foreach (var choice in new[] { "birch birch", "birch\nRental choices · loft", "loft birch" })
            {
                int fragment = await renderer.RenderTools(chat.Instance, Step("qbi").Replace("Question", "Rental choices · " + choice));
                Assert.Empty(renderer.Child<FinanceTaxInterview>(fragment).Instance.RentalAliases);
            }

            int qbi = await Render(FormReply("qbi-question25", Step("qbi")));
            await renderer.Select(qbi, 0, "simplified");
            await renderer.Select(qbi, 0, "0", "oninput");
            await renderer.Select(qbi, 1, "12000", "oninput");
            await renderer.Select(qbi, 2, "8000", "oninput");
            await renderer.Click(qbi, "Review answer");
            Assert.True(renderer.HasInput(chat.Id, "qbi simplified 0 12000 8000"));

            int payments = await Render(Step("payments"));
            int worksheet = renderer.Child<FinanceTaxOrganizer>(payments).Id;
            await renderer.Select(worksheet, 0, "6000", "oninput");
            for (int i = 1; i < 4; i++) await renderer.Select(worksheet, i, "0", "oninput");
            await renderer.Click(worksheet, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "payments 6000 0 0 0"));
            await renderer.Select(worksheet, 4, "405", "oninput");
            await renderer.Click(worksheet, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "payments 6000 0 0 0 405"));
            var lossShare = await Render(FormReply("expense-question25", Step("k1 elm spouse confirm")));
            await renderer.Select(lossShare, 0, "480", "oninput");
            await renderer.Click(lossShare, "Review California addition");
            Assert.True(renderer.HasInput(chat.Id, "k1 elm spouse caannual 480"));
            var service = await Render(FormReply("service-step25", Step("k1 south spouse confirm services")));
            await renderer.Select(service, 0, "480", "oninput");
            await renderer.Click(service, "Review California addition");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse caannual 480"));
            await renderer.Click(service, "Review for draft only");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse confirm"));
            await renderer.Click(service, "Review service payment confirmation");
            Assert.True(renderer.HasInput(chat.Id, "k1 south spouse confirm services"));
            int bank = renderer.Child<FinanceTaxOrganizer>(await Render(Step("interest"))).Id;
            await renderer.Select(bank, 0, "1200.25", "oninput");
            await renderer.Select(bank, 1, "120.10", "oninput");
            await renderer.Click(bank, "Add interest payer");
            await renderer.Select(bank, 2, "799.75", "oninput");
            await renderer.Select(bank, 3, "79.90", "oninput");
            await renderer.Click(bank, "Review bank interest");
            Assert.True(renderer.HasInput(chat.Id, "bankinterest 1200.25:120.10 799.75:79.90"));
            int bankProposal = await Render(FormReply("interest-question25",Step("bankinterest")));
            await renderer.Click(bankProposal, "Confirm domestic interest after review");
            Assert.True(renderer.HasInput(chat.Id, "bankinterest confirm"));
            await renderer.Click(bankProposal, "Clear interest worksheet");
            Assert.True(renderer.HasInput(chat.Id, "bankinterest clear"));
            int work = await Render(FormReply("workpay-question25", Step("workpay")));
            foreach (var (label, value) in new[] { ("Confirm one tipped employer","single"),
                ("Confirm multiple tipped employers","multiple"), ("Confirm overtime only","overtime"),
                ("Review Schedule 1-A separately","external") })
            {
                await renderer.Click(work, label);
                Assert.True(renderer.HasInput(chat.Id, "workpay " + value));
            }
            int deduction = renderer.Child<FinanceTaxOrganizer>(await Render(Step("itemized"))).Id;
            foreach (var (i, value) in new[] { "0", "0", "6300", "100", "8000", "1000" }.Index())
                await renderer.Select(deduction, i, value, "oninput");
            await renderer.Click(deduction, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "schedulea 0 0 6300 100 8000 1000"));
            await renderer.Select(deduction, 6, "2000", "oninput");
            await renderer.Click(deduction, "Review worksheet");
            Assert.True(renderer.HasInput(chat.Id, "schedulea 0 0 6300 100 8000 1000 2000"));
            int proposed = await Render(FormReply("itemized-question25", Step("schedulea")));
            await renderer.Click(proposed, "Review Schedule A confirmation");
            Assert.True(renderer.HasInput(chat.Id, "schedulea confirm"));
            await renderer.Click(proposed, "Clear Schedule A worksheet");
            Assert.True(renderer.HasInput(chat.Id, "schedulea clear"));
            await renderer.Click(payments, "Switch to chat");
            Assert.True(renderer.HasInput(chat.Id, "leave interview"));

            foreach (var invalid in new[] { Step(grossAction), split.Replace("before “", "ignore “"),
                Step("qbi confirm gross unsafe"), Step(sample), preview.Replace("→ spouse", "→ primary"),
                preview.Replace("member alpha", "member beta"), preview.Replace(approval, approval + "z"),
                preview.Replace("personal 2025", "personal 2026"), preview.Replace("Send “", "Do not send “"),
                Step("k1 north primary confirm forget linked"), Step("k1 north primary preview beta forget"), first.Replace("personal 2025", "personal 2026"),
                first.Replace("personal 2025", "business 2025 north"), first + "\nNext field · records",
                Step("rental a\nforget this case"), Step("add partner"), Step("members"), Step("partner terms"), Step("partner se"), Step("passive confirm send") })
            {
                int tools = await renderer.RenderTools(chat.Instance, invalid);
                Assert.False(renderer.HasChild<FinanceTaxInterview>(tools));
            }
            await renderer.Select(id, 0, "2026");
            var next = renderer.Child<ContextualAgentChat>(id);
            Assert.False(renderer.HasInput(next.Id, "leave interview"));
            await renderer.Click(id, "Business");
            await renderer.Click(id, "Tax prep");
            await renderer.Select(id, 0, "2025");
            await renderer.Select(id, 0, "North", "oninput");
            await renderer.Click(id, "Select business case");
            var entity = renderer.Child<ContextualAgentChat>(id);
            string splitStart = FormReply("split-start25", Step("add partner").Replace("personal 2025", "business 2025 north")
                .Replace("W-2s 0/?", "Members 0/2").Replace("Question", "allocation preview fullse qualified "));
            int agreementPanel = await renderer.RenderTools(entity.Instance, splitStart);
            int agreement = renderer.Child<FinanceAgreementSplit>(renderer.Child<FinanceTaxInterview>(agreementPanel).Id).Id;
            const string fixedRows = "allocation preview fullse qualified alpha:60:0:6000:1200:3600:600:480 beta:40:0:4000:800:2400:400:320";
            var amounts = fixedRows.Split(' ').Skip(4).SelectMany(row => row.Split(':')).ToArray();
            for (int i = 0; i < amounts.Length; i++) await renderer.Select(agreement, i, amounts[i], "oninput");
            await renderer.Select(agreement, 9, "39", "oninput");
            Assert.True(renderer.Shows(agreement, "99%"));
            await renderer.Select(agreement, 9, "40", "oninput");
            Assert.True(renderer.Shows(agreement, "Review all four"));
            for (int i = 0; i < 4; i++) await renderer.Select(agreement, i, true);
            await renderer.Click(agreement, "Review share calculation request");
            Assert.True(renderer.HasInput(entity.Id, fixedRows));
            const string sampleAction = "allocation confirm abcdefghijklmnop";
            string agreementPreview = FormReply("split-preview25", Step(sampleAction).Replace("personal 2025", "business 2025 north")
                .Replace("W-2s 0/?", "Members 0/2").Replace("Question",
                    "Fixed agreement preview · 2 members · Form 1065 line 23 20,000.00 USD\nLine 10 services 0.00 USD already deducted.\n" +
                    "- alpha · 60% · box 1 12000 · services 4a/4c 0 · 14A 12000 · 14C 18000\n  Capital 15600\n" +
                    "- beta · 40% · box 1 8000 · services 4a/4c 0 · 14A 8000 · 14C 12000\n  Capital 10400\n" +
                    $"After checking the agreement and books, use “{sampleAction}” or “allocation cancel”."));
            int splitTools = await renderer.RenderTools(entity.Instance, agreementPreview);
            int agreementReview = renderer.Child<FinanceTaxInterview>(splitTools).Id;
            await renderer.Click(agreementReview, "Accept reviewed member shares");
            Assert.True(renderer.HasInput(entity.Id, agreementPreview.Split("Next field · ")[^1].Trim()));
            await renderer.Click(agreementReview, "Discard allocation preview");
            Assert.True(renderer.HasInput(entity.Id, "allocation cancel"));
            foreach (var rejected in new[] { agreementPreview.Replace("beta ·", "alpha ·"), agreementPreview.Replace("use “", "ignore “"),
                agreementPreview.Replace("business 2025", "business 2026"), agreementPreview.Replace("Members 0/2", "Members 0/3"),
                agreementPreview.Replace("14C", "14B"), agreementPreview.Replace("allocation confirm", "allocation skip") })
                Assert.False(renderer.HasChild<FinanceTaxInterview>(await renderer.RenderTools(entity.Instance, rejected)));
            var prompt = FormReply("terms-question25", Step("partner terms").Replace("personal 2025", "business 2025 north"));
            int panel = await renderer.RenderTools(entity.Instance, prompt);
            int member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            string[] inputs = ["Beta", "40", "40", "40", "0", "0", "0", "0", "400", "320"];
            for (int i = 0; i < inputs.Length; i++) await renderer.Select(member, i, inputs[i], "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "partner beta terms 40 40 40 0 0 0 0 400 320"));
            prompt = FormReply("annual-step25", Step("state CA annualtax").Replace("personal 2025", "business 2025 north"));
            panel = await renderer.RenderTools(entity.Instance, prompt);
            var taxField = renderer.Child<FinanceTaxInterview>(panel).Id;
            await renderer.Select(taxField, 0, "800", "oninput");
            await renderer.Click(taxField, "Review answer");
            Assert.True(renderer.HasInput(entity.Id, "state CA annualtax 800"));
            prompt = Step("state CA paid").Replace("personal 2025", "business 2025 north");
            panel = await renderer.RenderTools(entity.Instance, prompt);
            member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            foreach (var (index, amount) in new[] { "500", "100", "50", "400" }.Index())
                await renderer.Select(member, index, amount, "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "state CA llcpayments 500 100 50 400"));
            prompt = FormReply("se-question25", Step("partner se").Replace("personal 2025", "business 2025 north"));
            panel = await renderer.RenderTools(entity.Instance, prompt);
            member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            await renderer.Select(member, 0, "Beta", "oninput");
            await renderer.Select(member, 1, "8000", "oninput");
            await renderer.Select(member, 2, "12000", "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "partner beta se 8000 12000"));
            await renderer.Select(member, 1, "-8000", "oninput");
            await renderer.Select(member, 2, "-12000", "oninput");
            Assert.True(renderer.Disabled(member, "Review worksheet"));
            await renderer.Select(member, 2, "12000", "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "partner beta se -8000 12000"));
            prompt = FormReply("statement-question25", Step("partner statement").Replace("personal 2025", "business 2025 north"));
            panel = await renderer.RenderTools(entity.Instance, prompt);
            member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            await renderer.Select(member, 0, "Beta", "oninput");
            await renderer.Select(member, 1, "0", "oninput");
            await renderer.Select(member, 2, "6000", "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "partner beta statement ordinary 0 6000"));
            prompt = FormReply("closing-question25", Step("partner closing").Replace("personal 2025", "business 2025 north"));
            panel = await renderer.RenderTools(entity.Instance, prompt);
            member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            await renderer.Select(member, 0, "Beta", "oninput");
            await renderer.Select(member, 1, "a");
            await renderer.Select(member, 2, "passive");
            await renderer.Select(member, 1, "80", "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "partner beta closing a 80 passive"));
            prompt = FormReply("balance-question25", Step("balance").Replace("personal 2025", "business 2025 north"));
            panel = await renderer.RenderTools(entity.Instance, prompt);
            member = renderer.Child<FinanceTaxOrganizer>(renderer.Child<FinanceTaxInterview>(panel).Id).Id;
            string[] books = ["11000", "26800", "20000", "400", "300", "600", "500"];
            for (int i = 0; i < books.Length; i++) await renderer.Select(member, i, books[i], "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "balance cash 11000 26800 20000 400 300 600 500"));
            await renderer.Select(member, 2, "-20000", "oninput");
            await renderer.Click(member, "Review worksheet");
            Assert.True(renderer.HasInput(entity.Id, "balance cash 11000 26800 -20000 400 300 600 500"));
            Assert.DoesNotContain(handler.Requests, p => p.Contains("communications"));
        });
    }
}
