using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Contracts.Compute;
using CSweet.UI.Components;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;
using CSweet.UI.Localization;
namespace CSweet.UnitTests;

public sealed class CompanyDashboardRenderingTests
{
    [Fact]
    public async Task OwnerCanReadEveryIncidentChoiceOutcomeBeforeSelectingAnAnswer()
    {
        var id = Guid.NewGuid();
        const string question = "Which version should the team prepare for Friday?";
        var decision = new ExecutiveDecisionCardResponse(Guid.NewGuid(), question, "Pending",
            [new("small", "Prepare the short demo", "Use the features already tested.", true)
                { Impact = "The demo stays on Friday and leaves out the new level." },
             new("full", "Prepare the full demo", "Finish testing the new level first.", false)
                { Impact = "The team needs two extra days to prepare the demo." }],
            "small", null, null, DateTimeOffset.UtcNow, null) { IncidentId = id };
        var incident = new ProjectIncidentAttentionResponse(id, Guid.NewGuid(), "Neon Breaker", "Marcus",
            "Choose a demo", "Testing the new level will take two more days.", question, "/report", DateTimeOffset.UtcNow)
            { ResolutionDecision = decision, ReportConversationId = Guid.NewGuid() };

        var issue = new OverviewIssueCard("incident", id, incident.WorkstreamId, incident.ProjectName, incident.Reason,
            incident.Facts, incident.ReporterName, question, true, false, [], [], [incident], "", "Open");
        var html = await Render(false, issue: issue);
        Assert.Contains("The demo stays on Friday and leaves out the new level.", html);
        Assert.Contains("The team needs two extra days to prepare the demo.", html);
        Assert.Contains("type=\"radio\"", html);
        Assert.DoesNotContain(" checked", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, System.Text.RegularExpressions.Regex.Escape(question)));
    }

    [Fact]
    public async Task OnlyOwnerActionableHiresAppearInTheAttentionQueueAndBadge()
    {
        var interviewing = Recommendation("Video Game Director", 1) with { AutomaticHiringEnabled = true };
        var selected = interviewing with { Id = Guid.NewGuid(), Title = "Automatic selection",
            SelectedCatalogAgentJson = """{"agentReference":"catalog:naomi","name":"Naomi Chen"}""" };
        var retrying = interviewing with { Id = Guid.NewGuid(), Title = "Scheduled retry", AutomaticHiringStatus = "WaitingDependency",
            AutomaticHiringBlockReason = "Catalog unavailable", AutomaticHiringRetryAt = DateTimeOffset.UtcNow.AddMinutes(2) };
        var manual = Recommendation("Choose a producer", 0) with { ManualSelectionRequested = true };
        var suggested = selected with { Id = Guid.NewGuid(), Title = "Approve a candidate", AutomaticHiringEnabled = false };
        var unmatched = interviewing with { Id = Guid.NewGuid(), Title = "No matching director", NoSuitableAgentFound = true };
        var blocked = selected with { Id = Guid.NewGuid(), Title = "Review package permissions", AutomaticHiringBlockReason = "Permission approval required" };
        HiringRecommendationResponse[] roles = [interviewing, selected, retrying, manual, suggested, unmatched, blocked];
        var chief = Guid.NewGuid();
        var ticket = Guid.NewGuid();
        var work = new CurrentActivityItem("director", ticket, Guid.NewGuid(), null, null, 0, chief, "Evelyn Brooks",
            $"Hire {interviewing.Title}", null, "Personal", "Evelyn Brooks's To Do", "Waiting", "Waiting for an agent claim",
            DateTimeOffset.UtcNow, null, null, null, null, true, [], PersonalBoardOwnerId: chief) { HiringRecommendationId = interviewing.Id };
        var awaitingOwner = work with { Key = "manual", WorkItemId = Guid.NewGuid(), Title = "Tracking manual hire",
            HiringRecommendationId = manual.Id, WaitKind = ActivityWaitKind.Dependency };
        var html = await Render(false, recommendations: roles, activity: new(DateTimeOffset.UtcNow, 2, [work, awaitingOwner], null));
        var activity = html[html.IndexOf("class=\"current-activity ", StringComparison.Ordinal)..];
        Assert.DoesNotContain(awaitingOwner.Title, html);
        Assert.Contains("1 of 1", activity);
        Assert.Contains(work.Title, activity);
        Assert.Contains($"employees/{chief}?tab=personal-board&amp;item={ticket}", activity);
        Assert.Contains("Choose this role manually", activity);
        Assert.DoesNotContain($">{interviewing.Title}<", html);
        Assert.DoesNotContain(selected.Title, html);
        Assert.DoesNotContain(retrying.Title, html);
        Assert.Contains(manual.Title, html);
        Assert.Contains("Hire Naomi Chen", html);
        Assert.Contains("No suitable agent found", html);
        Assert.Contains(blocked.AutomaticHiringBlockReason, await Render(false, recommendations: [blocked]));
        Assert.Contains("4 pending", html);
        Assert.Equal(4, OverviewAttentionItems.Count(null, new(roles), null, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HiringCardShowsCorrectionOnlyWhenTheServerAuthorizesIt(bool canCorrect)
    {
        var recommendation = new HiringRecommendationResponse(Guid.NewGuid(), null, "Incorrect staffing slot", "Technical planning", "Pending", null, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            { RemainingHeadcount = 1, CorrectionSourceRevision = canCorrect ? 3 : null };
        var html = await Render(false, recommendations: [recommendation]);
        Assert.Equal(canCorrect, html.Contains("Request correction"));
    }

    [Fact]
    public async Task SubmittedCorrectionRemainsVisibleAsTeamOwnedProgressAfterTheOldHireStops()
    {
        var correction = new StaffingCorrectionResponse(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null,
            "misclassified-role", "Use technical planning capacity instead.", "Pending", null, 1, DateTimeOffset.UtcNow);
        var html = await Render(false, corrections: [correction]);
        Assert.Contains("Staffing correction in progress", html);
        Assert.Contains(correction.Reason, html); Assert.Contains("View responsible agent", html);
        Assert.DoesNotContain("Request correction", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlockedWorkHasAnOverviewCardWithOnlyAuthorizedRecoveryChoices(bool canRetry)
    {
        var item = new BlockedWorkAttentionResponse(Guid.NewGuid(), Guid.NewGuid(), "Gabriel", "Marcus",
            "Reconcile planning evidence", "The accepted source is unavailable.", 3, canRetry, "/affected-work") { RetryKey = canRetry ? "overview-retry:verified" : null };
        var html = await Render(false, blockedWork: [item]);
        Assert.Contains(item.Title, html); Assert.Contains(item.Reason, html);
        Assert.Contains("View affected work", html); Assert.Contains("/affected-work", html);
        Assert.Equal(canRetry, html.Contains(">Retry<"));
        var activity = html[html.IndexOf("class=\"current-activity ", StringComparison.Ordinal)..];
        Assert.Equal(!canRetry, activity.Contains(item.Title));
        Assert.Equal(canRetry, html.Contains("1 pending"));
    }

    [Fact]
    public async Task CurrentActivityShowsRoutineWaitsAndOneGroupedTeamBlocker()
    {
        var owner = Guid.NewGuid();
        var blocked = new BlockedWorkAttentionResponse(Guid.NewGuid(), owner, "Gabriel", "Marcus",
            "Blocked technical proposal", "No accepted verification result.", 1, false, "/work");
        var row = new CurrentActivityItem("blocked", blocked.ItemId, Guid.NewGuid(), null, null, 0, owner, "Gabriel",
            blocked.Title, null, "Personal", "Production", "Needs attention", blocked.Reason,
            DateTimeOffset.UtcNow, null, null, null, null, false, []);
        var waiting = row with { Key = "routine", WorkItemId = Guid.NewGuid(), Title = "Await scheduled review", State = "Waiting" };
        var html = await Render(false, blockedWork: [blocked], activity: new(DateTimeOffset.UtcNow, 2, [waiting, row], null));
        var start = html.IndexOf("class=\"current-activity ", StringComparison.Ordinal);
        Assert.DoesNotContain(blocked.Title, html[..start]);
        Assert.DoesNotContain(waiting.Title, html[..start]);
        Assert.Contains(waiting.Title, html[start..]);
        Assert.Contains("aria-label=\"Blocked from Gabriel\"", html[start..]);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html[start..], $">{blocked.Title}</h3>"));
        Assert.DoesNotContain("aria-label=\"Needs attention\"", html[start..]);
    }

    [Fact]
    public async Task FailedCollaborationInFallbackDoesNotTurnRetryPermissionIntoAttention()
    {
        var project = Guid.NewGuid();
        var incident = new ProjectIncidentAttentionResponse(Guid.NewGuid(), project, "Prism Breaker", "Marcus",
            "Legacy report", "Move the task back to To Do.", "Retry now", "/report", DateTimeOffset.UtcNow)
        {
            Collaboration = new(Guid.NewGuid(), Guid.NewGuid(), 1, "Failed", true, "/collaboration")
        };
        var html = await Render(false, incidents: [incident]);
        var activityStart = html.IndexOf("class=\"current-activity ", StringComparison.Ordinal);
        Assert.DoesNotContain("Agent collaboration is paused", html[..activityStart]);
        Assert.Contains("Agent collaboration is paused", html[activityStart..]);
        Assert.Contains("Waiting for manager review", html[activityStart..]);
        Assert.Contains("href=\"/collaboration\"", html[activityStart..]);
        Assert.DoesNotContain("Move the task back to To Do.", html);
        Assert.DoesNotContain("1 pending", html);
    }

    [Fact]
    public async Task NewBusinessShowsAnOptionalLimitAndExplicitZeroShowsItsSpendingDecision()
    {
        var unlimited = await Render(false, budget: new(null));
        Assert.Contains("No business limit", unlimited);
        Assert.DoesNotContain("Review spending decisions", unlimited);
        var limited = await Render(false, budget: new(0m), spending: 1);
        Assert.Contains("USD 0.00", limited);
        Assert.Contains("Review spending decisions (1)", limited);
        Assert.DoesNotContain("Nothing needs your attention", limited);
        Assert.Equal(1, OverviewAttentionItems.Count(new(Guid.NewGuid(), 1, []) { PendingSpendingCount = 1 }, null, [], null));
    }

    [Fact]
    public async Task FailedBlockedWorkReadCannotClaimNothingNeedsAttention()
    {
        var html = await Render(false, failBlockedWork: true);
        Assert.Contains("This information could not be loaded", html);
        Assert.DoesNotContain("Nothing needs your attention", html);
    }

    [Fact]
    public async Task RoutineManagerReportsRemainVisibleWithoutRequestingOwnerAttention()
    {
        var routine = new ProjectIncidentAttentionResponse(Guid.NewGuid(), Guid.NewGuid(), "Prism Break", "Naomi",
            "Prism Break: help needed", "QA is waiting for an assigned Bug fix.", "The manager will retry QA after integration.", "/report", DateTimeOffset.UtcNow)
            { IsStatusReport = true };
        var decision = routine with { Id = Guid.NewGuid(), IsStatusReport = false, Reason = "Approve an external dependency", Facts = "An external dependency needs owner approval.",
            ReportConversationId = Guid.NewGuid(), ResolutionDecision = new(Guid.NewGuid(), "Approve this change?", "Pending", [], "", null, null, DateTimeOffset.UtcNow, null) };
        var html = await Render(false, incidents: [routine, decision]);
        var attention = html[html.IndexOf("aria-label=\"Pending attention items\"", StringComparison.Ordinal)..
            html.IndexOf("class=\"current-activity ", StringComparison.Ordinal)];
        Assert.Contains("1 pending", attention);
        Assert.Contains("Approve an external dependency", attention);
        Assert.DoesNotContain("QA is waiting", attention);
        Assert.Contains("View affected work", html);
        Assert.Contains("QA is waiting for an assigned Bug fix.", html[html.IndexOf("class=\"current-activity ", StringComparison.Ordinal)..]);
        Assert.Contains("No action needed from you.", html);
        Assert.DoesNotContain("Prism Break: help needed", attention);
        Assert.Equal(1, OverviewAttentionItems.Count(new(Guid.NewGuid(), 0, []) { ProjectIncidents = [routine, decision] }, null, [], null));

        html = await Render(false, incidents: [routine]);
        Assert.Contains("Status incomplete", html); // Legacy reports remain visible while the current issue endpoint is unavailable.
        Assert.Contains("QA is waiting for an assigned Bug fix.", html);
        Assert.Equal(0, OverviewAttentionItems.Count(new(Guid.NewGuid(), 0, []) { ProjectIncidents = [routine] }, null, [], null));
    }

    [Fact]
    public async Task FirstRunMergesActionQueuesAndPreservesSavedWidgetOrder()
    {
        var html = await Render(false);
        Assert.Contains("Hire a finance agent", html);
        Assert.Contains("Hire a business affairs agent", html);
        Assert.DoesNotContain("Hire a CLO", html);
        Assert.Contains("Nothing needs your attention", html);
        Assert.Contains("No projects yet", html);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "class=\"overview-widget ").Count);
        Assert.Contains("Move Current Activity up", html);
        Assert.Contains("No active agent work", html);
        Assert.Contains("Move Needs your attention up", html);
        Assert.Contains("aria-label=\"Business Affairs\"", html);
        Assert.True(html.IndexOf("aria-label=\"Business Affairs\"", StringComparison.Ordinal) < html.IndexOf("aria-label=\"Pending attention items\"", StringComparison.Ordinal));
        Assert.Contains("Move Business Affairs down", html);
        Assert.Contains("Briefing settings", html);
        Assert.DoesNotContain("role=\"tab\"", html);
        Assert.DoesNotContain("role=\"tabpanel\"", html);
        Assert.DoesNotContain("Overview appearance", html);
        Assert.Contains("company-overview aurora-page", html);
        if (Environment.GetEnvironmentVariable("CSWEET_OVERVIEW_PREVIEW") is string path) await File.WriteAllTextAsync(path, html);
    }
    [Fact]
    public async Task PopulatedReportsKeepUnknownAmountsUnknownAndEncodeLeadUpdates()
    {
        var html = await Render(true);
        Assert.Contains("Team follow-up", html);
        Assert.Contains("The draft counts an earlier result as new work", html);
        Assert.Contains("WEB-26", html);
        Assert.Contains("WEB-27", html);
        Assert.Contains("Planned author", html);
        Assert.Contains("activate the plan before work can start", html);
        Assert.Contains("?tab=work&amp;board=", html);
        Assert.DoesNotContain("Hire a finance agent", html);
        Assert.Contains("Not reported", html);
        Assert.Contains("No report for this month yet", html);
        Assert.Contains("Awaiting first update", html);
        Assert.Contains("Contact Legal Agent", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Finance Agent", html);
    }
    [Fact]
    public async Task FailedReportLoadDoesNotPretendAnAgentNeedsHiring()
    {
        var html = await Render(false, true);
        Assert.Contains("could not be loaded", html);
        Assert.DoesNotContain("Hire a finance agent", html);
        Assert.Contains("Nothing needs your attention", html);
    }
    [Fact]
    public async Task HiringGroupsOnlyActionableApprovalsAndShowsTheBacklogWithoutChatActions()
    {
        var plan = Approval("Plan approval", ApprovalDashboardKinds.ResourceChange);
        var hire = Approval("Hire approval", ApprovalDashboardKinds.HiringWorkflow);
        var suggestions = new[]
        {
            Recommendation("Lower priority", 50), Recommendation("<script>Developer</script>", 1) with
            { Headcount = 3, FulfilledHeadcount = 1, RemainingHeadcount = 2, RequestingTeam = "Product team", SuggestedBy = "Chief" },
            Recommendation("Withdrawn suggestion", 1) with { Status = "Cancelled" },
            Recommendation("Fulfilled suggestion", 1) with { RemainingHeadcount = 0 }
        };
        var html = await Render(false, approvals: [plan, hire, Approval("Other approval", ApprovalDashboardKinds.AgentAction),
            Approval("Not yours", ApprovalDashboardKinds.ResourceChange) with { CanDecide = false },
            Approval("Old plan", ApprovalDashboardKinds.ResourceChange) with { Status = "Approved" }], recommendations: suggestions);
        var hiring = html[html.IndexOf("aria-label=\"Pending attention items\"", StringComparison.Ordinal)..];
        Assert.Contains("Plan approval", hiring);
        Assert.Contains("Hire approval", hiring);
        Assert.Contains($"approvalId={plan.Id:D}", hiring);
        var candidates = await Render(false, recommendations: suggestions);
        Assert.Contains("recommendationId=", candidates);
        Assert.Contains("2 of 3 positions remaining", candidates);
        Assert.Contains("Product team", candidates);
        Assert.Contains("Chief", candidates);
        Assert.Contains("&lt;script&gt;Developer&lt;/script&gt;", candidates);
        Assert.DoesNotContain("<script>", candidates);
        Assert.DoesNotContain("Not yours", html);
        Assert.DoesNotContain("Old plan", html);
        Assert.DoesNotContain("Withdrawn suggestion", html);
        Assert.DoesNotContain("Fulfilled suggestion", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, ">Plan approval<").Cast<System.Text.RegularExpressions.Match>());
        Assert.True(candidates.IndexOf("Developer", StringComparison.Ordinal) < candidates.IndexOf("Lower priority", StringComparison.Ordinal));
        Assert.Contains("Other approval", hiring);
        Assert.Contains("5 pending", hiring);
        Assert.Contains("attention-request approval", hiring);
        Assert.Contains("attention-request hiring", hiring);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HiringGroupFailuresDoNotHideTheOtherGroup(bool failApprovals)
    {
        var html = await Render(false, approvals: [Approval("Review plan", ApprovalDashboardKinds.ResourceChange)],
            recommendations: [Recommendation("Suggested developer", 1)], failApprovals: failApprovals, failHiring: !failApprovals);
        Assert.Contains("could not be loaded", html);
        Assert.Contains(failApprovals ? "Suggested developer" : "Review plan", html);
        Assert.DoesNotContain(failApprovals ? "No hiring approvals" : "No pending hiring suggestions", html);
    }

    [Fact]
    public async Task HiringCandidateShowsPortraitPublisherCostAndRationaleWithinTheCandidatePanel()
    {
        var recommendation = Recommendation("Creative Director", 1) with
        {
            SuggestedBy = "Evelyn Brooks",
            SelectedCatalogAgentJson = """{"agentReference":"catalog:creative-director","name":"Naomi Chen","publisher":"C-Sweet","price":null,"imageUrl":"https://example.com/naomi.jpg"}""",
            SelectionRationale = "Matches the approved role. <script>unsafe</script>"
        };
        var html = await Render(false, recommendations: [recommendation]);
        Assert.Contains("https://example.com/naomi.jpg", html);
        Assert.Contains("Naomi Chen", html);
        Assert.Contains("Cost unavailable", html);
        Assert.Contains("Hire Naomi Chen", html);
        Assert.Contains("Browse Candidates", html);
        Assert.Contains("Role scope", html);
        Assert.Contains("candidate-rationale", html);
        Assert.Contains("&lt;script&gt;unsafe&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("align-actions-right", html);
        Assert.DoesNotContain("Interviewing agents", html);
        Assert.DoesNotContain("candidate-preparation", html);
    }

    [Theory]
    [InlineData(null, null, "Interviewing agents")]
    [InlineData(" ", " ", "Interviewing agents")]
    [InlineData(null, "Choose the candidate for this approved role.", "Candidate review")]
    [InlineData(null, "No eligible candidate is available under your publisher preference.", "Candidate review")]
    [InlineData(null, "This approved role requires a human.", "Candidate review")]
    [InlineData("broken json", null, "Recommendation unavailable")]
    [InlineData("null", null, "Recommendation unavailable")]
    [InlineData("{}", null, "Recommendation unavailable")]
    public async Task UnselectedOrInvalidCandidatesShowSelectionProgressAndKeepContextualBrowsing(
        string? candidateJson, string? rationale, string expectedStatus)
    {
        var recommendation = Recommendation("Creative Director", 1) with
        { SelectedCatalogAgentJson = candidateJson, SelectionRationale = rationale };
        var html = await Render(false, recommendations: [recommendation]);
        Assert.Contains(expectedStatus, html);
        Assert.Contains("candidate-preparation", html);
        Assert.Contains("role=\"status\"", html);
        if (!string.IsNullOrWhiteSpace(rationale)) Assert.Contains(rationale, html);
        if (expectedStatus != "Interviewing agents") Assert.DoesNotContain("Interviewing agents", html);
        Assert.Contains("Browse Candidates", html);
        Assert.Contains($"recommendationId={recommendation.Id}", html);
        Assert.DoesNotContain("Recommended agent", html);
        Assert.DoesNotContain("Hire Naomi", html);
    }

    [Fact]
    public async Task MixedQueueShowsAllCardsWithoutPaging()
    {
        var approvals = Enumerable.Range(0, 6).Select(i => Approval($"Plan {i}", ApprovalDashboardKinds.ResourceChange)).ToArray();
        var recommendations = Enumerable.Range(0, 6).Select(i => Recommendation($"Suggestion {i}", i + 1)).ToArray();
        var html = await Render(false, approvals: approvals, recommendations: recommendations);
        Assert.Contains("12 pending", html);
        Assert.DoesNotContain("Next requests", html);
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(html, "<div (?!hidden)[^>]*class=\"queue-row\"").Count);
        Assert.Contains(">Plan 5<", html);
        Assert.Contains(">Suggestion 5<", html);
    }

    private static ApprovalDashboardItemResponse Approval(string title, string kind) =>
        new(Guid.NewGuid(), kind, title, "Review the proposed team", "Pending", "Producer", "Manager",
            DateTimeOffset.UtcNow, null, "/approvals", true) { RequestingTeam = "Product team" };
    private static HiringRecommendationResponse Recommendation(string title, int priority)
    {
        var id = Guid.NewGuid();
        return new(id, null, title, "Build the product", "Pending", null, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        { Priority = priority, RemainingHeadcount = 1, HiringUrl = $"/marketplace?role=developer&recommendationId={id:D}" };
    }

    [Theory]
    [InlineData("Unavailable", "WaitingForOffice", 0)]
    [InlineData("Pending", "WaitingForOffice", 2)]
    [InlineData("Pending", ComputeSetupStatus.AwaitingOfficeRegistration, 0)]
    [InlineData("Ready", "Ready", 1)]
    public async Task OfficeCapacitySummaryDoesNotCreateAnAnonymousOverviewItem(string state, string health, int waitingEmployees)
    {
        var now = DateTimeOffset.UtcNow;
        var setup = new ComputeSetupStatus(state, "Office compute capacity", null, null, null)
        {
            Health = health,
            OfficeCapacity = new(state == "Ready", waitingEmployees, waitingEmployees > 0 ? "Victor Lin" : null,
                waitingEmployees > 0 ? now : null)
        };
        var compute = new ComputeDashboard(now, setup, [], false, true);

        var html = await Render(false, compute: compute);

        Assert.Equal(0, OverviewAttentionItems.Count(null, null, null, compute));
        Assert.Contains("0 pending", html);
        Assert.DoesNotContain("An employee is waiting for an Office with compute capacity.", html);
    }

    [Fact]
    public async Task ComputePermissionsJoinTheQueueWithInstanceContextAndExcludeResolvedOrUnavailableInstances()
    {
        var pending = ComputeResource();
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null,
            [pending, ComputeResource() with { LocalLinkAllowed = true },
                ComputeResource() with { LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
                ComputeResource() with { State = "Destroyed" }, ComputeResource() with { State = "Destroying" },
                ComputeResource() with { DesiredState = "Destroyed" }], false, true));
        Assert.Contains("1 pending", html);
        Assert.Contains("Allow a local test link", html);
        Assert.Contains("Victor Lin", html);
        Assert.Contains("Prismatic Break", html);
        Assert.Contains("Allow access", html);
        Assert.DoesNotContain($"/compute#compute-access-{pending.Id:D}", html);
        Assert.Contains("person-portrait", html);
        Assert.DoesNotContain("Nothing needs your attention", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "attention-request compute").Cast<System.Text.RegularExpressions.Match>());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ComputePermissionQueueIsEmptyForNonOwnersAndAlreadyAllowedAccess(bool canManage, bool allowed)
    {
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null,
            [ComputeResource() with { LocalLinkAllowed = allowed }], false, canManage));
        Assert.Contains("Nothing needs your attention", html);
        Assert.DoesNotContain("Allow a local test link", html);
    }

    [Fact]
    public async Task ResourceFailureCannotLookLikeAnEmptyQueue()
    {
        var html = await Render(false, failResources: true);
        Assert.Contains("Resource setup could not be refreshed.", html);
        Assert.Contains("Status incomplete", html);
        Assert.DoesNotContain("Nothing needs your attention", html);
        Assert.DoesNotContain("0 pending", html);
    }

    [Fact]
    public async Task ComputeReadFailureDoesNotHideOtherRequestsOrClaimTheQueueIsEmpty()
    {
        var html = await Render(false, failCompute: true, recommendations: [Recommendation("Suggested developer", 1)]);
        Assert.Contains("Suggested developer", html);
        Assert.Contains("could not be loaded", html);
        Assert.DoesNotContain("Nothing needs your attention", html);
        html = await Render(false, failCompute: true);
        Assert.DoesNotContain("Nothing needs your attention", html);
    }

    [Fact]
    public async Task LongComputeQueuesShowEveryEligibleInstance()
    {
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null,
            Enumerable.Range(0, 6).Select(_ => ComputeResource()).ToArray(), false, true));
        Assert.Contains("6 pending", html);
        Assert.DoesNotContain("Next requests", html);
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(html, "attention-request compute").Count);
    }

    private static ComputeResourceStatus ComputeResource() => new(Guid.NewGuid(), "Victor Lin", "Prismatic Break", "Ready",
        "Running", "linux", 2, 2048, 20480, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), null)
        { LocalLinkRequested = true, EmployeeId = Guid.NewGuid() };

    [Fact]
    public async Task PackageRestoreLinksToTheScopedApprovalInsteadOfEnablingNetworkAccess()
    {
        var request = ComputeResource() with { LocalLinkRequested = false, RecoverableLockfileSha256 = new string('c', 64),
            LatestOperation = new(Guid.NewGuid(), "restore", "Failed", 1, DateTimeOffset.UtcNow, "approval-required") };
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null, [request], false, true));
        Assert.Contains("Review a package restore", html);
        Assert.Contains($"compute?tab=instances#restore-{request.Id:N}", html);
        Assert.DoesNotContain("Allow access", html);
    }

    [Fact]
    public async Task ComputeWithoutAPreviewRequestDoesNotAskForAccess()
    {
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null,
            [ComputeResource() with { LocalLinkRequested = false }], false, true));
        Assert.Contains("Nothing needs your attention", html);
        Assert.DoesNotContain("Allow access", html);
    }

    [Fact]
    public async Task TruncatedComputeReadsDoNotClaimThereAreNoPendingRequests()
    {
        var html = await Render(false, compute: new(DateTimeOffset.UtcNow, null, [], true, true));
        Assert.Contains("100 most recent compute instances", html);
        Assert.DoesNotContain("Nothing needs your attention", html);
    }

    [Fact]
    public async Task ExistingEmployeeMatchReplacesDuplicateHiringAction()
    {
        var match = new StaffingMatch(Guid.NewGuid(), Guid.NewGuid(), "game-engineer", "Game Engineer",
            Guid.NewGuid(), "Gabriel Reyes", Guid.NewGuid(), "Video Game Team", 5,
            Guid.NewGuid(), "Neon Breakout", Guid.NewGuid(), "Adrian Silva", Guid.NewGuid());
        var plan = Recommendation("Hire another engineer", 1) with
            { SourceResourceChangeRequestId = match.RequestId, RoleKey = match.RoleKey, RemainingHeadcount = 1 };
        var html = await Render(false, recommendations: [plan], matches: [match]);
        Assert.Contains("Gabriel Reyes", html);
        Assert.Contains("Add Adrian Silva to Video Game Team?", html);
        Assert.Contains("Neon Breakout", html);
        Assert.Contains("Keep unassigned", html);
        Assert.Contains("Add to team", html);
        Assert.DoesNotContain(plan.Title, html);
        Assert.Equal(1, OverviewAttentionItems.Count(null, new([plan]) { StaffingMatches = [match] }, null, null));
    }

    private static async Task<string> Render(bool populated, bool failReports = false,
        IReadOnlyList<ApprovalDashboardItemResponse>? approvals = null, IReadOnlyList<HiringRecommendationResponse>? recommendations = null,
        bool failApprovals = false, bool failHiring = false, ComputeDashboard? compute = null, bool failCompute = false,
        IReadOnlyList<ProjectIncidentAttentionResponse>? incidents = null,
        IReadOnlyList<BlockedWorkAttentionResponse>? blockedWork = null, bool failBlockedWork = false,
        IReadOnlyList<StaffingCorrectionResponse>? corrections = null, CurrentActivityPage? activity = null,
        BusinessInferenceBudget? budget = null, int spending = 0, OverviewIssueCard? issue = null, IReadOnlyList<StaffingMatch>? matches = null, bool failResources = false)
    {
        var services = new ServiceCollection().AddLogging(); services.AddMudServices(); services.AddCSweetLocalization();
        services.AddCSweetApiClients();
        services.AddSingleton<IJSRuntime, NoJavaScript>(); services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new HttpClient(new Handler(populated, failReports, approvals, recommendations, failApprovals, failHiring, compute, failCompute, incidents, blockedWork, failBlockedWork, corrections, activity, budget, spending, matches, failResources)) { BaseAddress = new Uri("http://localhost") });
        services.AddScoped<IModelInspectionClient, ModelInspectionClient>();
        services.AddScoped<ICurrentActivityClient, CurrentActivityClient>();
        services.AddScoped<IActivityRealtime>(sp => sp.GetRequiredService<AppRealtimeState>());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AppRealtimeState>();
        services.AddScoped<IAgentApiClient, AgentApiClient>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            if (issue is not null)
            {
                var card = await renderer.RenderComponentAsync<PreparedIssueCard>(ParameterView.FromDictionary(
                    new Dictionary<string, object?> { [nameof(PreparedIssueCard.OrganizationId)] = Guid.NewGuid(),
                        [nameof(PreparedIssueCard.Preparation)] = new DecisionPreparation(provider.GetRequiredService<HttpClient>()),
                        [nameof(PreparedIssueCard.Item)] = issue }));
                return card.ToHtmlString();
            }
            var component = await renderer.RenderComponentAsync<CommandCenter>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CommandCenter.OrganizationId)] = Guid.NewGuid() }));
            return component.ToHtmlString();
        });
    }
    private sealed class Handler(bool populated, bool failReports,
        IReadOnlyList<ApprovalDashboardItemResponse>? approvals, IReadOnlyList<HiringRecommendationResponse>? recommendations,
        bool failApprovals, bool failHiring, ComputeDashboard? compute, bool failCompute,
        IReadOnlyList<ProjectIncidentAttentionResponse>? incidents,
        IReadOnlyList<BlockedWorkAttentionResponse>? blockedWork, bool failBlockedWork,
        IReadOnlyList<StaffingCorrectionResponse>? corrections, CurrentActivityPage? activity, BusinessInferenceBudget? budget, int spending, IReadOnlyList<StaffingMatch>? matches, bool failResources) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            object result;
            if (path.EndsWith("/personal-todos/issues"))
            {
                // These rendering cases supply legacy incident/work cards explicitly; exercise their fallback.
                // Otherwise model the current endpoint's empty typed directory, not the company-name response.
                if ((blockedWork?.Count ?? 0) > 0 || (incidents?.Count ?? 0) > 0 || failBlockedWork)
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new OverviewIssueDirectory([])) });
            }
            if (path.EndsWith("/personal-todos/attention"))
            {
                if (failBlockedWork) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                result = blockedWork ?? [];
            }
            else if (path.EndsWith("/inference-budgets/finance"))
                result = new BusinessFinance(DateTimeOffset.UtcNow, budget?.LimitUsd, true, budget?.LimitUsd,
                    null, null, false, [], [], 0);
            else if (path.EndsWith("/dashboard/layout")) result = new DashboardLayoutRequest(["legal", "approvals", "finance", "projects"]);
            else if (path.EndsWith("/compute"))
            {
                if (failCompute) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                result = compute ?? new ComputeDashboard(DateTimeOffset.UtcNow, null, [], false);
            }
            else if (path.EndsWith("/dashboard/hiring"))
            {
                if (failHiring) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                result = new HiringBacklogResponse(recommendations ?? []) { PendingCorrections = corrections ?? [], StaffingMatches = matches ?? [] };
            }
            else if (path.EndsWith("/dashboard/activity")) result = activity ?? new CurrentActivityPage(DateTimeOffset.UtcNow, 0, [], null);
            else if (path.EndsWith("/users") || path.EndsWith("/installations")) result = Array.Empty<object>();
            else if (path.EndsWith("/dashboard"))
            {
                if (failReports) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                result = new CompanyDashboardResponse(
                    new(populated ? [new(Guid.NewGuid(), "Finance Agent")] : [], populated ? new(new(new(2025, 1, 5), "USD", 0, null, 100, null), Guid.NewGuid(), "Finance Agent", DateTimeOffset.UtcNow) : null),
                    new(populated ? [new(Guid.NewGuid(), "Legal Agent")] : [], null));
            }
            else if (path.EndsWith("/marketing/overview")) result = new { visible = false };
            else if (path.EndsWith("/resources") && failResources) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            else if (path.EndsWith("/resources") || path.EndsWith("/dashboard/suggestions")) result = Array.Empty<object>();
            else if (path.EndsWith("/questions/pending")) result = Array.Empty<CSweet.Contracts.Communications.PendingAgentQuestionResponse>();
            else if (path.EndsWith("/approvals"))
            {
                if (failApprovals) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                result = new ApprovalDashboardResponse(Guid.NewGuid(), (approvals?.Count ?? 0) + spending, approvals ?? [])
                    { ProjectIncidents = incidents ?? [], BusinessBudget = budget, PendingSpendingCount = spending };
            }
            else if (path.EndsWith("/inspection"))
            {
                var id = Guid.NewGuid();
                result = new ProjectPortfolioResponse(DateTimeOffset.UtcNow, populated ? 1 : 0, populated ? 1 : 0, populated ?
                    [new(id, "Portal", "Launch", "Active", "Delivery", null, null, Guid.NewGuid(), null, null, null, 1, DateTimeOffset.UtcNow, 1, 1, 2, 0, 0, null)
                    { LatestLeadUpdate = new(new(id, "<script>untrusted</script>"), Guid.NewGuid(), "Lead", DateTimeOffset.UtcNow),
                      BlockedItems = 2, Blocker = new(Guid.NewGuid(), Guid.NewGuid(), "Verify the release", "Blocked",
                        "Reviewer", "The evidence refers to an earlier release.", DateTimeOffset.UtcNow)
                        { Identifier = "WEB-26", Correction = new("Manager", "Draft", [new(Guid.NewGuid(), "WEB-27", "Ready", null, "Taylor")])
                            { DraftIncludesReplacedInput = true } } }] : []);
            }
            else result = new { name = "Example company" };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(result, result.GetType()) });
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
