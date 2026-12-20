using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.UI.Components.BusinessAffairs;
using CSweet.UI.Localization;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class BusinessAffairsRenderingTests
{
    private readonly Guid org = Guid.NewGuid(), actor = Guid.NewGuid(), manager = Guid.NewGuid();
    private AffairsWorkspace Sample() => new(org, actor, 2, new AffairsCompany { Name = "Example", State = "CA", Structure = "llc" },
        "Issued", "6789", [new() { Topic = "formation", Title = "Owner label", Due = new DateOnly(2030, 12, 10), Notes = "private note" }],
        [], [], [new(manager, "Business partner", true)]);

    private static ServiceProvider Services(HttpMessageHandler handler)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddMudServices();
        services.AddCSweetLocalization();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, Navigation>();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") });
        services.AddSingleton<AppRealtimeState>();
        services.AddSingleton<IChatTurnApiClient, ChatTurnApiClient>();
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("company", "Fill from a public bizfile record")]
    [InlineData("tax", "Enter it later")]
    [InlineData("deferred", "Save and open startup checklist")]
    public async Task ExistingEntityResumesCompanyOrTaxWithoutBanking(string step, string expected)
    {
        var data = Sample() with { EinStage = "Not started", EinLastFour = null, EinPreference = step == "deferred" ? "Later" : null };
        if (step != "company") data.Company.Registration = new() { State = "CA" };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessSetup>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org }));
            return page.ToHtmlString();
        });
        Assert.Contains(expected, html);
        Assert.DoesNotContain("Search California records", html);
        Assert.DoesNotContain("Setup token", html);
        Assert.DoesNotContain("GitHub", html);
        Assert.DoesNotContain("bank", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SimpleFIN", html);
        Assert.DoesNotContain("/finance", html);
        Assert.DoesNotContain("CSV", html);
        Assert.Equal($"/api/organizations/{org}/business-affairs", Assert.Single(handler.Paths));
        if (step == "company")
        {
            Assert.Contains("public search is free", html);
            Assert.Empty(handler.Searches);
        }
        Assert.Empty(handler.Changes);
        Assert.Empty(handler.Sends);
        if (Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_UI_FIXTURES") is { Length: > 0 } directory)
            await File.WriteAllTextAsync(Path.Combine(directory, "entity-" + step + ".html"), html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaliforniaPreviewRequiresReviewBeforeSavingAndKeepsFormationSeparate(bool useApi)
    {
        var sample = Sample() with { CaliforniaLookupAvailable = useApi };
        sample.Company.RegistryNumber = "B20260000001";
        var handler = new Transport(sample);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var wizard = await renderer.MountWizard(org);
            Assert.Empty(handler.Searches);
            if (useApi)
            {
                await renderer.Click(wizard, "Search California records");
                Assert.Equal(new CaliforniaSearch(null, "B20260000001"), Assert.Single(handler.Searches));
            }
            else
            {
                await renderer.Paste(wizard, "Example LLC (B20260000001)\nInitial Filing Date 03/01/2023\nPrincipal Address 1 Example Way");
                await renderer.Click(wizard, "Preview details");
                Assert.Empty(handler.Searches);
            }
            await renderer.Click(wizard, "Use these registration details");
            Assert.Empty(handler.Changes);
            await renderer.SubmitCompany(wizard);
            var company = Assert.Single(handler.Changes).Company!;
            Assert.Equal("Example LLC", company.Name);
            Assert.Equal("B20260000001", company.RegistryNumber);
            Assert.Equal("1 Example Way", company.Address);
            Assert.Null(company.Formed);
            Assert.Equal(new DateOnly(2023, 3, 1), company.Registration!.Filed);
            Assert.Equal("CA", company.Registration.State);
            Assert.Empty(handler.Sends);
            Assert.All(handler.Paths, path => Assert.StartsWith($"/api/organizations/{org}/business-affairs", path));
        });
    }

    [Theory]
    [InlineData("Later", "Finish and go to Overview", "command-center")]
    [InlineData("None", "Finish and go to Overview", "command-center")]
    [InlineData("Unsure", "Finish and go to Overview", "command-center")]
    [InlineData("Issued", "Finish and go to Overview", "command-center")]
    [InlineData("Later", "Save and open startup checklist", "business-affairs")]
    [InlineData("None", "Save and open EIN guide", "business-affairs/ein")]
    [InlineData("Unsure", "Save and open EIN guide", "business-affairs/ein")]
    public async Task ExistingEntityFinishesAfterTaxChoiceWithoutBankingOrHiring(string choice, string button, string destination)
    {
        var handler = new Transport(Sample() with { EinStage = "Not started", EinLastFour = null });
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var wizard = await renderer.MountWizard(org);
            await renderer.SubmitCompany(wizard);
            Assert.Equal("CA", Assert.Single(handler.Changes).Company!.Registration!.State);
            await renderer.ChooseEin(wizard, choice);
            await renderer.Click(wizard, button);
            Assert.Equal(2, handler.Changes.Count);
            var saved = handler.Changes.Last();
            if (choice == "Issued") Assert.Equal(new AffairsEin("Issued"), saved.Ein);
            else
            {
                Assert.Equal(choice, saved.EinPreference);
                Assert.Null(saved.Ein);
            }
            Assert.EndsWith($"/organizations/{org}/{destination}", services.GetRequiredService<NavigationManager>().Uri);
            Assert.Empty(handler.Sends);
            Assert.All(handler.Paths, path => Assert.StartsWith($"/api/organizations/{org}/business-affairs", path));
        });
    }

    [Fact]
    public async Task ResumingAnExistingEinFinishesWithoutAnotherWrite()
    {
        var sample = Sample();
        sample.Company.Registration = new() { State = "CA" };
        var handler = new Transport(sample);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var wizard = await renderer.MountWizard(org);
            await renderer.Click(wizard, "Finish and go to Overview");
            Assert.EndsWith($"/organizations/{org}/command-center", services.GetRequiredService<NavigationManager>().Uri);
            Assert.Empty(handler.Changes);
            Assert.Equal($"/api/organizations/{org}/business-affairs", Assert.Single(handler.Paths));
        });
    }

    [Theory]
    [InlineData("overview", "Set up company")]
    [InlineData("company", "Save company")]
    [InlineData("ein", "Open free IRS application")]
    [InlineData("filings", "Add filing")]
    [InlineData("documents", "Store original")]
    [InlineData("dates", "Set alert for")]
    [InlineData("ip", "Add IP record")]
    public async Task WorkspaceActionsHaveLabelsAndKeepTheCurrentSection(string section, string action)
    {
        var sample = Sample();
        var data = sample with
        {
            Company = new() { Name = "Juniper Studio" },
            EinLastFour = null, EinStage = "Not started",
            Sources = [new("SS-4", "https://www.irs.gov/pub/irs-pdf/fss4.pdf", "Matched", DateTimeOffset.UtcNow)],
            Assistants = section == "ip" ? [] : [new(manager, "Simone Walker", true)],
            Records = [sample.Records[0] with { Title = "State formation", Notes = "Review the draft before submitting." }],
            Protection = section == "ein" ? new(false, false, false, false, 0) : null
        };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var markup = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairs>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["Section"] = section }));
            return page.ToHtmlString();
        });
        Assert.Contains("aria-current=\"page\"", markup);
        Assert.Contains("aria-label=\"Business Affairs section\"", markup);
        Assert.Contains(action, markup);
        if (section == "ip") Assert.Contains("Find a Business Affairs manager", markup);
        if (section == "ein")
        {
            Assert.Contains("New application", markup);
            Assert.Contains("Find or check", markup);
            Assert.Contains("Save EIN record", markup);
            Assert.Contains("noopener noreferrer", markup);
            Assert.DoesNotContain("type=\"password\"", markup);
        }
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
        if (Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_UI_FIXTURES") is { Length: > 0 } directory)
            await File.WriteAllTextAsync(Path.Combine(directory, section + ".html"), markup);
    }

    [Fact]
    public async Task SwitchingEinTasksChangesOnlyTheGuideAndKeepsTheRecordPrivate()
    {
        var handler = new Transport(Sample());
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var desk = await renderer.MountDesk(org, "ein");
            renderer.AssertGuide(desk, "Existing EIN", null);
            await renderer.Click(desk, "Find or check");
            renderer.AssertGuide(desk, "Find or check", "https://www.irs.gov/businesses/employer-identification-number");
            await renderer.Click(desk, "Other methods");
            renderer.AssertGuide(desk, "Other methods", "https://www.irs.gov/instructions/iss4");
            await renderer.Click(desk, "New application");
            renderer.AssertGuide(desk, "New application", "https://www.irs.gov/businesses/small-businesses-self-employed/get-an-employer-identification-number");
            await renderer.Click(desk, "Existing EIN");
            renderer.AssertGuide(desk, "Existing EIN", null);
        });
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Theory]
    [InlineData("overview","Company overview")]
    [InlineData("company","Registered name")]
    [InlineData("ein","Employer identification number")]
    [InlineData("filings","Prepare formation packet")]
    [InlineData("ip","Add IP record")]
    [InlineData("dates","Set alert for")]
    [InlineData("documents","Store original")]
    public async Task AllPagesKeepHelpInContextWithoutSendingAnything(string section, string expected)
    {
        var handler = new Transport(Sample());
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairs>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["Section"] = section }));
            return WebUtility.HtmlDecode(page.ToHtmlString());
        });
        Assert.Contains(expected, html);
        Assert.Contains("Ask a general question", html);
        Assert.Contains("Business partner", html);
        Assert.DoesNotContain("12-3456789", html);
        if (section is "ein" or "overview") Assert.Contains("••-•••6789", html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Theory]
    [InlineData("documents", "Removal blocked", "Store original")]
    [InlineData("ein", "You can track status now", "Replace EIN")]
    [InlineData("filings", "Follow-up", "Prepare follow-up packet")]
    [InlineData("dates", "Confirm the date source", "Set alert for")]
    [InlineData("overview", "Review this document", "private.pdf")]
    public async Task RestrictedStorageAndUnverifiedEstimatesOnlyOfferSupportedActions(string section, string expected, string excluded)
    {
        var saved = Sample();
        var data = saved with
        {
            Records = [saved.Records[0] with { Topic = "follow-up", Source = "planning estimate" }],
            Documents = [new(Guid.NewGuid(), "private.pdf", "company", null, 16, DateTimeOffset.UtcNow, Keep: true)],
            Protection = new(false, false, false, false, 2),
            Alerts = [new("Review this document", "documents")]
        };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairs>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = org, ["Section"] = section }));
            return WebUtility.HtmlDecode(page.ToHtmlString());
        });
        Assert.Contains(expected, html);
        Assert.DoesNotContain(excluded, html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Fact]
    public async Task UnstaffedWorkspaceLinksToManagerWithoutOpeningAConversation()
    {
        var data = Sample() with { Assistants = [] };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<AffairsAssistantPanel>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Workspace"] = data }));
            return panel.ToHtmlString();
        });
        Assert.Contains($"/organizations/{org}/employees/marketplace?role=chief-business-affairs-officer", html);
        Assert.DoesNotContain("Ask a general question", html);
        Assert.Empty(handler.Sends);
        Assert.Equal(0, handler.Created);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelCreatesOrReusesPrivateChatAndRequiresExplicitReviewConfirmation(bool existing)
    {
        var data = Sample();
        var handler = new Transport(data) { Existing = existing };
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            var sent = Assert.Single(handler.Sends);
            Assert.Equal(AffairsConversation.Prepare(data.Records[0], data.Company), sent.Content);
            Assert.DoesNotContain("Owner label", sent.Content);
            renderer.AssertReply(panel);
            await renderer.Click(panel, "Request specialist review");
            Assert.Single(handler.Sends);
            await renderer.Click(panel, "Confirm");
            Assert.Equal("share 0123456789ab", handler.Sends.Last().Content);
            Assert.Equal(2, handler.Sends.Select(x => x.IdempotencyKey).Distinct().Count());
            Assert.Equal(existing ? 0 : 1, handler.Created);
        });
    }

    [Fact]
    public async Task ConfirmEachStepFromReviewToDraftWithoutLeavingThePage()
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            await renderer.Click(panel, "Cancel");
            Assert.Single(handler.Sends);
            foreach (var (label, expected) in new[]
            {
                ("Request specialist review", "share 0123456789ab"),
                ("Check official source", "research 123456789abc"),
                ("Get filing steps", "guide 23456789abcd"),
                ("Create company draft", "document 3456789abcde")
            })
            {
                var sent = handler.Sends.Count;
                await renderer.Click(panel, label);
                Assert.Equal(sent, handler.Sends.Count);
                await renderer.Click(panel, "Confirm");
                Assert.Equal(sent + 1, handler.Sends.Count);
                Assert.Equal(expected, handler.Sends.Last().Content);
            }
            renderer.AssertHidden(panel, "Create company draft", "Confirm");
            renderer.AssertReply(panel, "Draft saved");
            Assert.Equal(1, handler.Created);
        });
    }

    [Theory]
    [InlineData("Accepted", "Share acceptance", "accepted", "Share return")]
    [InlineData("Returned", "Share return", "returned", "Share acceptance")]
    public async Task FilingStatusRequiresASavedOutcomeAndSeparateConfirmation(string stage, string label, string command, string excluded)
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            foreach (var step in new[] { "Request specialist review", "Check official source", "Get filing steps" })
            {
                await renderer.Click(panel, step);
                await renderer.Click(panel, "Confirm");
            }
            renderer.AssertHidden(panel, "Share submission", label, excluded);
            var submitted = data.Records[0] with { Stage = "Submitted" };
            var view = data with { Revision = 3, Records = [submitted] };
            await renderer.Select(panel, view, submitted);
            await renderer.Click(panel, "Share submission");
            Assert.Equal(4, handler.Sends.Count);
            await renderer.Click(panel, "Confirm");
            Assert.Equal("sent 3456789abcde", handler.Sends.Last().Content);
            renderer.AssertHidden(panel, label, excluded);
            var outcome = submitted with { Stage = stage };
            var saved = view with { Revision = 4, Records = [outcome] };
            await renderer.Select(panel, saved, outcome);
            renderer.AssertHidden(panel, excluded);
            await renderer.Click(panel, label);
            await renderer.Select(panel, saved, null, "ein");
            renderer.AssertHidden(panel, "Confirm", label, excluded);
            Assert.Equal(5, handler.Sends.Count);
            await renderer.Select(panel, saved, outcome);
            await renderer.Click(panel, label);
            await renderer.Click(panel, "Confirm");
            Assert.Equal(6, handler.Sends.Count);
            Assert.Equal(command + " 456789abcdef", handler.Sends.Last().Content);
            renderer.AssertHidden(panel, label, excluded, "Confirm");
        });
    }

    [Theory]
    [InlineData("Prepare for the IRS", "ein prepare")]
    [InlineData("Find an existing EIN", "ein recover")]
    [InlineData("Other application options", "ein alternatives")]
    public async Task EinShortcutsSendOnlyTheChosenGuide(string label, string expected)
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data, "ein");
            await renderer.Click(panel, label);
            Assert.Equal(expected, Assert.Single(handler.Sends).Content);
            renderer.AssertReply(panel, "IRS guide");
        });
    }

    [Fact]
    public async Task SwitchingRecordsDropsConfirmationAndHidesAnotherPacketsActions()
    {
        var data = Sample();
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            await renderer.Select(panel, data, data.Records[0] with { Id = Guid.NewGuid(), Title = "A second business filing" });
            renderer.AssertHidden(panel, "Confirm", "Request specialist review");
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Request specialist review");
            Assert.Equal(2, handler.Sends.Count);
            Assert.NotEqual(handler.Sends[0].Content, handler.Sends[1].Content);
        });
    }

    [Fact]
    public async Task AmbiguousDeliveryRetriesTheSameKeyAndReadOnlyPerspectiveSendsNothing()
    {
        var data = Sample();
        var handler = new Transport(data) { Existing = true, LoseReply = true };
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.Mount(data);
            await renderer.Click(panel, "Prepare formation packet");
            await renderer.Click(panel, "Retry the same message");
            Assert.Equal(2, handler.Sends.Count);
            Assert.Single(handler.Sends.Select(x => x.IdempotencyKey).Distinct());
            handler.ReadOnly = true;
            await renderer.Click(panel, "Prepare formation packet");
            Assert.Equal(2, handler.Sends.Count);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "Finish host setup")]
    [InlineData(HttpStatusCode.Forbidden, "Ask a host administrator")]
    [InlineData(HttpStatusCode.Conflict, "Complete the initial")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Preserve existing key files")]
    public async Task OnlyHostAdministratorsSeeProvisioningControls(HttpStatusCode status, string expected)
    {
        var handler = new Diagnostics(status);
        await using var services = Services(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CSweet.UI.Pages.BusinessAffairsSetup>()).ToHtmlString());
        Assert.Contains(expected, html);
        Assert.Equal(status == HttpStatusCode.OK, html.Contains("Initialize-BusinessAffairsStorage.ps1"));
        Assert.Equal(status == HttpStatusCode.OK, html.Contains("127.0.0.1:3310:3310"));
        Assert.DoesNotContain("CSweet__BusinessAffairs__KeyDirectory=", html);
        Assert.Equal(1, handler.Checks);
    }

    private sealed class Diagnostics(HttpStatusCode status) : HttpMessageHandler
    {
        public int Checks;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/administration/business-affairs/test", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Content);
            Checks++;
            return Task.FromResult(new HttpResponseMessage(status)
                { Content = JsonContent.Create(new StorageReport(false, false, false, false, false, false)) });
        }
    }

    [Fact]
    public async Task SetupResumesBeforeApplyingAndDoesNotSharePrivateAnswers()
    {
        var data = Sample() with { Plan = new SetupPlan { Step = 1, Name = "Private name", Activity = "Private purpose",
            State = "CA", Structure = "llc", Topics = ["patent"] } };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var desk = await renderer.MountDesk(org, "overview");
            int Planner() => renderer.Child<AffairsPlanner>(desk);
            await renderer.Click(Planner(), "Resume setup");
            await renderer.Click(Planner(), "Save & continue");
            var draft = Assert.Single(handler.Changes).Setup!;
            Assert.False(draft.Apply);
            Assert.Equal(2, draft.Draft.Step);
            Assert.Equal("Private purpose", draft.Draft.Activity);
            await renderer.Click(Planner(), "Save & exit");
            await renderer.Click(Planner(), "Resume setup");
            await renderer.Click(Planner(), "Create checklist");
            var command = handler.Changes.Last();
            Assert.Equal(4, command.Revision);
            Assert.True(command.Setup!.Apply);
            Assert.Equal(new[] { "formation", "patent" }, command.Setup.Draft.SelectedTopics());
            Assert.Empty(handler.Sends);
            Assert.Equal(0, handler.Created);
        });
    }

    [Fact]
    public async Task NoticeCanBeCancelledAndDateRequiresIndependentConfirmation()
    {
        var sample = Sample();
        var item = sample.Records[0];
        var data = sample with
        {
            Documents = [new(Guid.NewGuid(), "letter.pdf", "record", item.Id, 100, DateTimeOffset.UtcNow)]
        };
        var handler = new Transport(data);
        await using var services = Services(handler);
        await using var renderer = new Events(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var desk = await renderer.MountDesk(org, "documents");
            await renderer.Click(desk, "Review notice");
            await renderer.Click(renderer.Child<AffairsIntake>(desk), "Cancel");
            Assert.Empty(handler.Changes);
            await renderer.Click(desk, "Review notice");
            await renderer.Click(renderer.Child<AffairsIntake>(desk), "Confirm record and link original");
            var change = Assert.Single(handler.Changes);
            Assert.Equal(item.Due, change.Record!.Due);
            Assert.Equal("Accepted", change.Record.Stage);
            Assert.Equal(data.Documents[0].Id, change.LinkOriginal);
            Assert.Empty(handler.Sends);
        });
    }

    private sealed class Transport(AffairsWorkspace data) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        private readonly Guid chat = Guid.NewGuid();
        public bool Existing, ReadOnly, LoseReply;
        public int Created;
        public List<AffairsChange> Changes { get; } = [];
        public List<CaliforniaSearch> Searches { get; } = [];
        public List<SendCommunicationMessageRequest> Sends { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var org = data.OrganizationId;
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var root = $"/api/organizations/{org}/communications/hub";
            static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            if (path == $"/api/organizations/{org}/business-affairs") return Ok(data);
            if (path == $"/api/organizations/{org}/business-affairs/california/search")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Searches.Add((await request.Content!.ReadFromJsonAsync<CaliforniaSearch>(token))!);
                return Ok(new CaliforniaMatches([new AffairsCompany
                {
                    Name = "Example LLC", RegistryNumber = "B20260000001", Address = "1 Example Way",
                    Structure = "llc", State = "CA", Registration = new() { State = "CA", Filed = new(2023, 3, 1) }
                }], false));
            }
            if (path == $"/api/organizations/{org}/business-affairs/changes")
            {
                var change = await request.Content!.ReadFromJsonAsync<AffairsChange>(token);
                Assert.Equal(data.Revision, change!.Revision);
                Changes.Add(change);
                data = data with { Revision = data.Revision + 1,
                    Company = change.Company ?? data.Company, EinPreference = change.EinPreference ?? data.EinPreference,
                    EinStage = change.Ein?.Stage ?? data.EinStage,
                    Plan = change.Setup is { } setup ? setup.Draft with { Applied = setup.Apply } : data.Plan };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path.EndsWith("/review", StringComparison.Ordinal))
                return Ok(new NoticeProposal(Assert.Single(data.Documents).Id, "formation", "Accepted", new DateOnly(2031, 1, 15),
                    false, true, false, "PDF"));
            var assistant = data.Assistants.Single();
            var dm = new CommunicationChatResponse(chat, "Private", null, true, true, true, false, DateTimeOffset.UtcNow,
                [new(data.ActorId, "Owner", "Human", "CEO"), new(assistant.EmployeeId, assistant.Name, "Agent", "Manager")], null, null, 0);
            if (path == root) return Ok(new CommunicationHubResponse(data.ActorId, data.ActorId, ReadOnly, true,
                Existing ? [dm] : [], [], []));
            if (path == root + "/chats" && request.Method == HttpMethod.Post)
            {
                var create = await request.Content!.ReadFromJsonAsync<CreateCommunicationChatRequest>(token);
                Assert.True(create!.IsDirect && create.IsPrivate);
                Assert.Equal(assistant.EmployeeId, Assert.Single(create.ParticipantOrganizationUserIds));
                Created++;
                Existing = true;
                return Ok(dm);
            }
            if (path == $"{root}/chats/{chat}/turns") return Ok(Array.Empty<ChatTurnResponse>());
            if (path != $"{root}/chats/{chat}/messages") throw new InvalidOperationException(path);
            if (request.Method == HttpMethod.Post)
            {
                Sends.Add((await request.Content!.ReadFromJsonAsync<SendCommunicationMessageRequest>(token))!);
                if (LoseReply && Sends.Count == 1) throw new HttpRequestException("Lost reply");
                return Ok(new { });
            }
            if (Sends.Count == 0) return Ok(Array.Empty<CommunicationHubMessageResponse>());
            var history = new List<CommunicationHubMessageResponse>();
            foreach (var sent in Sends)
            {
                var reply = sent.Content.Split(' ')[0] switch
                {
                    "share" => "Review saved. Send `research 123456789abc`.",
                    "research" => "Source checked. Send `guide 23456789abcd`.",
                    "guide" => "Steps prepared. Send `document 3456789abcde` or `sent 3456789abcde`.",
                    "sent" => "After checking, use `accepted 456789abcdef` or `returned 456789abcdef`.",
                    "accepted" or "returned" => "Progress recorded.",
                    "document" => "Draft saved.",
                    "ein" => "IRS guide.",
                    _ => "Review this packet. Send `share 0123456789ab` to request review."
                };
                history.Add(new(Guid.NewGuid(), history.Count + 1, chat, data.ActorId,
                    "Owner", "Human", sent.Content, DateTimeOffset.UtcNow));
                history.Add(new(Guid.NewGuid(), history.Count + 1, chat, assistant.EmployeeId,
                    assistant.Name, "Agent", reply, DateTimeOffset.UtcNow));
            }
            return Ok(history);
        }
    }

#pragma warning disable BL0006 // Dispatch native button events against the real Razor component.
    private sealed class Events(IServiceProvider services, ILoggerFactory logs) : Renderer(services, logs)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        protected override void HandleException(Exception ex) => throw new InvalidOperationException("Render failed", ex);
        public int Child<T>(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return Assert.Single(frames.Array.Take(frames.Count), f => f.FrameType == RenderTreeFrameType.Component &&
                f.Component is T).ComponentId;
        }
        public async Task<int> MountDesk(Guid organizationId, string section)
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(AffairsDesk)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
                { ["OrganizationId"] = organizationId, ["Section"] = section }));
            return id;
        }
        public async Task<int> MountWizard(Guid organizationId)
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(EntityWizard)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
                { ["OrganizationId"] = organizationId }));
            return id;
        }
        public Task Paste(int id, string text)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var change = frames.Array.Take(frames.Count).SkipWhile(f =>
                f.FrameType != RenderTreeFrameType.Element || f.ElementName != "textarea")
                .First(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onchange");
            return DispatchEventAsync(change.AttributeEventHandlerId, null!, new ChangeEventArgs { Value = text });
        }
        public Task SubmitCompany(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var submit = Assert.Single(frames.Array.Take(frames.Count), f =>
                f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onsubmit");
            return DispatchEventAsync(submit.AttributeEventHandlerId, null!, EventArgs.Empty);
        }
        public Task ChooseEin(int id, string choice)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var change = frames.Array.Take(frames.Count).SkipWhile(f =>
                f.FrameType != RenderTreeFrameType.Attribute || f.AttributeName != "value" || !Equals(f.AttributeValue, choice))
                .First(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "onchange");
            return DispatchEventAsync(change.AttributeEventHandlerId, null!, new ChangeEventArgs { Value = choice });
        }
        public void AssertGuide(int id, string selected, string? url)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var nodes = frames.Array.Take(frames.Count).ToArray();
            var pressed = Assert.Single(nodes, f => f.FrameType == RenderTreeFrameType.Attribute &&
                f.AttributeName == "aria-pressed" && f.AttributeValue is "true");
            var index = Array.IndexOf(nodes, pressed);
            Assert.Equal(selected, nodes.Skip(index).First(f => f.FrameType == RenderTreeFrameType.Text).TextContent);
            var external = nodes.Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == "href")
                .Select(f => (string)f.AttributeValue).Where(h => h.StartsWith("https://", StringComparison.Ordinal)).ToArray();
            if (url == null) Assert.Empty(external);
            else Assert.Equal(url, Assert.Single(external));
            Assert.Contains(nodes, f => f.FrameType == RenderTreeFrameType.Text && f.TextContent == "••-•••6789");
        }
        public async Task<int> Mount(AffairsWorkspace view, string section = "filings")
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(AffairsAssistantPanel)));
            await Select(id, view, section == "filings" ? view.Records[0] : null, section);
            return id;
        }
        public Task Select(int id, AffairsWorkspace view, AffairsRecord? record, string section = "filings") =>
            RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            { ["Workspace"] = view, ["Section"] = section, ["Record"] = record }));
        public void AssertHidden(int id, params string[] labels)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            Assert.DoesNotContain(frames.Array.Take(frames.Count), f => f.FrameType == RenderTreeFrameType.Text &&
                labels.Contains(f.TextContent.Trim()));
        }
        public void AssertReply(int id, string expected = "Review this packet")
        {
            var frames = GetCurrentRenderTreeFrames(id);
            Assert.Contains(frames.Array.Take(frames.Count), f => f.FrameType == RenderTreeFrameType.Component &&
                f.Component is CSweet.UI.Components.ChatMarkdown markdown && markdown.Content!.Contains(expected));
        }
        public async Task Click(int id, string text)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var i = 0; i < frames.Count; i++)
            {
                var element = frames.Array[i];
                if (element.FrameType != RenderTreeFrameType.Element || element.ElementName != "button") continue;
                var button = frames.Array.Skip(i + 1).Take(element.ElementSubtreeLength - 1).ToArray();
                var title = string.Concat(button.Where(x => x.FrameType == RenderTreeFrameType.Text).Select(x => x.TextContent));
                if (title.Trim() != text) continue;
                Assert.DoesNotContain(button, x => x.FrameType == RenderTreeFrameType.Attribute && x.AttributeName == "disabled" && x.AttributeValue is true);
                var click = Assert.Single(button, x => x.FrameType == RenderTreeFrameType.Attribute && x.AttributeName == "onclick");
                await DispatchEventAsync(click.AttributeEventHandlerId, null!, new MouseEventArgs());
                return;
            }
            Assert.Fail("Missing button " + text);
        }
    }
#pragma warning restore BL0006

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://localhost/", "https://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) => Uri = ToAbsoluteUri(uri).ToString();
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string id, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string id, CancellationToken ct, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
