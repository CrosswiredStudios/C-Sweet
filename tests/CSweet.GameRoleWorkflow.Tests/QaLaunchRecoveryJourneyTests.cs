extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using CSweet.UnitTests;
using Microsoft.EntityFrameworkCore;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("interaction-restart", false)]
    [InlineData("interaction-restart", true)]
    [InlineData("interaction-legacy", false)]
    [InlineData("interaction-legacy-advice", true)]
    [InlineData("interaction-correction", true)]
    [InlineData("interaction-spent", false)]
    [InlineData("interaction-other-source", true)]
    [InlineData("interaction-old-worker", false)]
    [InlineData("interaction-hold", true)]
    public Task G4_browser_gap_keeps_the_original_QA_stage_and_run_allowance(string scenario, bool alternateAuthor) =>
        ReplayLaunchGapAsync(scenario, false, alternateAuthor: alternateAuthor);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G4_authorized_card_retry_retains_one_blocked_outcome_and_one_QA_lease(bool alternateAuthor) =>
        ReplayLaunchGapAsync("interaction-legacy", false, alternateAuthor: alternateAuthor, humanRetry: true);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_G4_reassess_the_runner_before_an_independent_interaction_retest() =>
        ReplayLaunchGapAsync("interaction-restart", true);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_G4_missing_browser_allowance_stays_on_hold() =>
        ReplayLaunchGapAsync("interaction-legacy", true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("permission-restart")]
    [InlineData("permission-hold")]
    [InlineData("permission-forged")]
    [InlineData("permission-other-commit")]
    [InlineData("permission-other-lock")]
    [InlineData("permission-stale")]
    [InlineData("permission-exhausted")]
    public Task Software_report_reopens_only_the_authorized_QA_lease_once(string scenario) =>
        ReplayLaunchGapAsync(scenario, false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_software_report_reaches_independent_QA() => ReplayLaunchGapAsync("permission-restart", true);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_software_report_respects_a_management_hold() => ReplayLaunchGapAsync("permission-hold", true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("restart")]
    [InlineData("callback")]
    [InlineData("hold")]
    [InlineData("unresolved")]
    [InlineData("different-commit")]
    [InlineData("old-tool")]
    [InlineData("repeated-gap")]
    [InlineData("reassigned")]
    [InlineData("exhausted")]
    public Task Stopped_development_check_uses_peer_investigation_before_one_independent_QA_lease(string scenario) =>
        ReplayLaunchGapAsync(scenario, false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_tooling_direction_reaches_the_assigned_independent_reviewer() => ReplayLaunchGapAsync("restart", true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("measurement-restored", false)]
    [InlineData("measurement-restored", true)]
    [InlineData("measurement-wait", false)]
    [InlineData("measurement-wait", true)]
    [InlineData("measurement-conditional", false)]
    [InlineData("measurement-conditional", true)]
    [InlineData("measurement-unavailable", false)]
    [InlineData("measurement-unavailable", true)]
    public Task G4_retained_measurement_requires_worker_and_specialist(string scenario, bool alternateAuthor) =>
        ReplayLaunchGapAsync(scenario, false, alternateAuthor: alternateAuthor);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("measurement-pause", false)]
    [InlineData("measurement-pause", true)]
    [InlineData("measurement-cancel-first", false)]
    [InlineData("measurement-cancel-first", true)]
    [InlineData("measurement-cancel-last", false)]
    [InlineData("measurement-cancel-last", true)]
    [InlineData("measurement-publication", false)]
    [InlineData("measurement-publication", true)]
    [InlineData("measurement-revoked", false)]
    [InlineData("measurement-revoked", true)]
    [InlineData("measurement-cancel-committed", false)]
    [InlineData("measurement-cancel-committed", true)]
    public Task X4_stop_and_restoration_preserve_committed_measurements(string scenario, bool alternateAuthor) =>
        ReplayLaunchGapAsync(scenario, false, verifySource: scenario == "measurement-cancel-committed", alternateAuthor: alternateAuthor);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_G4_independent_source_measurement()
    {
        Assert.Null(Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY"));
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL_URL")));
        Assert.Equal(Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODEL"),
            Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL"));
        return ReplayLaunchGapAsync("measurement-restored", true, verifySource: true);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G4_restored_worker_returns_one_measurement_to_the_original_review(bool alternateAuthor) =>
        ReplayLaunchGapAsync("measurement-restored", false, verifySource: true, alternateAuthor: alternateAuthor);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("final-restart")]
    [InlineData("final-event")]
    [InlineData("final-route-missing")]
    [InlineData("final-route-lost")]
    [InlineData("final-director-hold")]
    [InlineData("final-old-qa")]
    [InlineData("final-wrong-source")]
    [InlineData("final-error")]
    [InlineData("final-ambiguous")]
    [InlineData("final-surface")]
    [InlineData("final-missing-step")]
    [InlineData("final-measured")]
    [InlineData("final-no-advice")]
    [InlineData("final-negative")]
    [InlineData("final-conditional")]
    [InlineData("final-reconfirmed")]
    [InlineData("final-reassigned")]
    [InlineData("final-stale-plan")]
    [InlineData("final-exhausted")]
    public Task Second_checkout_stop_requires_confirmed_scope_before_the_last_QA_lease(string scenario) =>
        ReplayLaunchGapAsync(scenario, false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_second_checkout_stop_requires_ticket_scope_and_one_final_lease() =>
        ReplayLaunchGapAsync("final-restart", true);

    private async Task ReplayLaunchGapAsync(string scenario, bool live, bool verifySource = false, bool alternateAuthor = false,
        bool humanRetry = false)
    {
        var model = new FirstSprintModel(false);
        // The live prompt orders investigator choices by employee ID. Keep their indexes
        // reproducible for strict playback. Scripted controls still vary the directory order.
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: alternateAuthor)
            { StableEmployeeIds = live };
        await platform.OpenAsync(model.Pitch);
        var planning = new PlanningTeam(platform, model);
        await planning.StartHostsAsync();
        await planning.PlanAsync();
        var director = await platform.AddProjectDirectorAsync();
        var digest = FreshTeamSprintPlatform.Digest(model.Pitch);
        var brief = await platform.AddProductionBriefAsync(model.Pitch, director);
        var plan = await platform.Db.CoreArtifacts.SingleAsync(a => a.Id == brief.Document);
        plan.CreatedByOrganizationUserId = platform.Gabriel.OrganizationUserId;
        plan.StewardOrganizationUserId = director.OrganizationUserId;
        var handoff = new Production.ProducerAcceptedHandoff(platform.Project, brief.Document, brief.Revision, digest,
            digest, Guid.NewGuid(), platform.PackageId, 1, DateTimeOffset.UtcNow);
        var recovery = new FreshTeamPlanningQueue(platform.Gabriel.OrganizationUserId).Add(new(
            "Recover stopped tickets", "Existing delivery recovery", "Critical", null, "recovery",
            CorrelationId: $"producer-workflow-recovery:{platform.Board:N}:existing") {
                WorkContext = new(platform.Project, platform.Team, platform.Board, SourceFingerprint: "existing") });
        // The broker includes its provider profile in the captured request. Keep the synthetic
        // profile stable across fresh databases without rewriting a recorded request or digest.
        var team = new PlanningTeam(platform, model, handoff, recovery, director.OrganizationUserId, includeQuality: true,
            providerId: Guid.Parse("14500000-0000-0000-0004-000000001010"));
        var producer = team.ConnectPlanningDecisions();
        if (scenario is "old-tool" or "interaction-old-worker") team.WithoutDevelopmentBrowser();
        var run = await platform.Db.WorkSprintExecutions.Include(x => x.Items).SingleAsync();
        var item = Assert.Single(run.Items);
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == item.WorkItemId);
        var now = DateTimeOffset.UtcNow;
        var final = scenario.StartsWith("final-", StringComparison.Ordinal);
        var probing = scenario is "final-restart" or "final-route-missing" or "final-route-lost" or "final-director-hold" or "final-negative" or "final-conditional" or "final-reconfirmed";
        var measurement = scenario.StartsWith("measurement-", StringComparison.Ordinal);
        var interaction = scenario.StartsWith("interaction-", StringComparison.Ordinal);
        var browser = measurement ? await team.ActivateBrowserAsync(false, false) :
            probing ? await team.ActivateBrowserAsync(live, scenario != "final-route-missing") : null;
        var permission = scenario.StartsWith("permission-", StringComparison.Ordinal);
        if (scenario == "final-old-qa") team.WithoutDevelopmentBrowser(legacyOnly: true);
        using var input = GetType().Assembly.GetManifestResourceStream("neon-breaker-16.json")!;
        using var fixture = JsonDocument.Parse(input);
        using var directionStream = GetType().Assembly.GetManifestResourceStream("checkout-direction-16.json")!;
        using var retained = JsonDocument.Parse(directionStream);
        var historical = retained.RootElement;
        var report = fixture.RootElement.GetProperty("report");
        var commit = report.GetProperty("SourceCommitSha").GetString()!;
        var criterion = measurement ? "The browser renders the start screen at the site root." :
            "npm run dev launches the local URL and the page loads in Chromium.";
        var journey = permission ? "Finding is corrected and independently verified: Compute validation failed or its result is unknown: software-approval-required"
            : "From a clean checkout, npm create vite@latest fixture -- --template vanilla-ts, npm install restoring dependencies from package-lock.json, npm run build and npm run preview succeed, and npm run dev launches the local URL in Chromium. Record the runtime, output and launch method.";
        var message = final ? historical.GetProperty("message").GetString()! : "QA found no product defect. Chromium could open only the built dist origin. Vite development URL returned HTTP 200 via curl but cannot be verified with the static browser tool.";
        if (permission) message = "QA found no product defect. No approval record for the exact integrated commit was available.";
        var spec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
        if (interaction)
        {
            ticket.Title = "Observe a delayed color change";
            criterion = "Enter changes the visible swatch from green to blue after 28 seconds.";
            journey = "Measure the initial and final colors in a single normal Chromium session.";
            message = "QA found no defect. The earlier runner guidance allowed 22 seconds. The full journey needs 28 seconds.";
            spec = spec with { Requirements = [criterion], Constraints = [],
                Verifications = [new(WorkItemVerificationKinds.BrowserSmoke),
                    new(WorkItemVerificationKinds.BrowserInteraction) { CriterionIndexes = [0, 1] }] };
        }
        if (measurement)
        {
            commit = new string('b', 40);
            journey = "The initial score is visible on the start screen.";
            message = "The browser worker went offline before the requested root page observation. No product defect recorded.";
            spec = spec with { Requirements = ["Display the start screen and score."], Constraints = [],
                Verifications = [new(WorkItemVerificationKinds.BrowserSmoke)] };
        }
        if (verifySource)
        {
            commit = WorkDispatchRecoveryTests.VerificationSource;
            criterion = WorkDispatchRecoveryTests.VerificationCriterion;
            ticket.Title = "Lose a life when the ball passes the paddle";
            spec = spec with { Requirements = ["Implement a single life decrement on a miss."],
                Verifications = [new(WorkItemVerificationKinds.BrowserSmoke) { RequireCanvas = true },
                    new(WorkItemVerificationKinds.BrowserInteraction) { CriterionIndexes = [0] }] };
        }
        var criteria = verifySource ? new[] { criterion } : [criterion, journey];
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(spec with { AcceptanceCriteria = criteria }, JsonSerializerOptions.Web);
        if (final)
        {
            ticket.Title = "Clean-checkout neon-breaker setup";
            ticket.PlanningSpecificationJson = JsonSerializer.Serialize(spec with {
                Requirements = fixture.RootElement.GetProperty("planning").GetProperty("requirements").Deserialize<string[]>()!,
                Constraints = fixture.RootElement.GetProperty("planning").GetProperty("constraints").Deserialize<string[]>()!,
                AcceptanceCriteria = report.GetProperty("Criteria").EnumerateArray().Select(c => c.GetProperty("Criterion").GetString()!).ToArray(),
                Verifications = scenario == "final-surface" ? [new(WorkItemVerificationKinds.BrowserSmoke)] :
                    fixture.RootElement.GetProperty("planning").GetProperty("verifications")
                    .Deserialize<WorkItemVerificationRequirement[]>(JsonSerializerOptions.Web)
            }, JsonSerializerOptions.Web);
        }
        ticket.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        ticket.AssignmentRevision = final ? 1 : 6;
        var pinnedPlanningRevision = ticket.PlanningRevision;
        ticket.MergeCommitSha = measurement ? null : commit;
        ticket.BlockReason = item.BlockedReason = message;
        item.CurrentStageKey = measurement ? ReviewVerification.Stage : "quality";
        item.Status = WorkItemExecutionStatus.Blocked;
        item.Traversal = measurement ? 0 : 2;
        var integrated = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = "task-integration",
            StageType = WorkOrchestrationStageType.TrustedPlatformAction, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Completed,
            LastOutcomeCode = "merged", CreatedAt = now, UpdatedAt = now, CompletedAt = now };
        var result = new WorkExecutionOutcomeV1(integrated.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, "merged",
            "Integrated", JsonSerializer.SerializeToElement(new { mergeCommitSha = scenario == "different-commit" ? new string('c',40) : commit }), [], []);
        integrated.Attempts.Add(new() { Id = result.AttemptId, StageExecutionId = integrated.Id, Attempt = 1, CreatedAt = now,
            CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "merged",
            ResultJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
            StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Blocked,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = platform.Quality.AgentInstallationId,
            OrganizationUserId = platform.Quality.OrganizationUserId, LastOutcomeCode = "blocked", LastError = message, LastSummary = message,
            CreatedAt = now, UpdatedAt = now };
        var verdict = new WorkExecutionOutcomeV1(stage.Id, Guid.NewGuid(), WorkExecutionDispositions.Blocked, "blocked",
            message, JsonSerializer.SerializeToElement(new { Passed = false, Summary = message, SourceCommitSha = commit, Findings = Array.Empty<string>(),
                Criteria = criteria.Select(Criterion => new { Criterion, Satisfied = false, Unverifiable = true, MissingEvidence = message }) }),
            [new("commit", "Independently tested source", commit)], [WorkExecutionDiagnostics.DecisionRequired]);
        if (interaction && scenario is not ("interaction-legacy" or "interaction-legacy-advice"))
            verdict = verdict with { Evidence = [.. verdict.Evidence,
                new("qa-interaction-capacity", "chromium-local-45s-v1", JsonSerializer.Serialize(new {
                    sourceCommitSha = scenario == "interaction-other-source" ? new string('c', 40) : commit,
                    timeoutSeconds = 45, ordinaryRunsRemaining = scenario is "interaction-spent" or "interaction-correction" ? 0 : 1,
                    correctionAvailable = scenario == "interaction-correction"
                }))] };
        if (permission) verdict = verdict with
        {
            Output = JsonSerializer.SerializeToElement(new { Passed = false, SourceCommitSha = commit, Findings = Array.Empty<string>(),
                Criteria = new[] { criterion, journey }.Select(c => new { Criterion = c, Satisfied = c == criterion,
                    Unverifiable = c == journey, MissingEvidence = c == journey ? message : null }) }),
            Evidence = [.. verdict.Evidence, new("qa-development-launch", "vite-clean-checkout-v2",
                JsonSerializer.Serialize(new { SourceCommitSha = commit, LockSha256 = digest }))]
        };
        if (scenario == "repeated-gap") verdict = verdict with { Evidence = [.. verdict.Evidence, new("qa-development-launch", "vite-dev-chromium-v1", "failed")] };
        stage.Attempts.Add(new() { Id = verdict.AttemptId, StageExecutionId = stage.Id, Attempt = 1, CreatedAt = now,
            CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "retained-attempt",
            ResultJson = JsonSerializer.Serialize(verdict, JsonSerializerOptions.Web) });
        if (final)
        {
            var receipt = fixture.RootElement.GetProperty("receipt").GetString()!;
            if (scenario == "final-error") receipt = receipt.Replace("\"Errors\":[]", "\"Errors\":[\"page error\"]");
            if (scenario == "final-wrong-source") receipt = receipt.Replace(commit, new string('c', 40));
            if (scenario == "final-missing-step") receipt = receipt.Replace("npm run preview", "omitted preview");
            verdict = verdict with { AttemptId = Guid.NewGuid(), Output = report.Clone(),
                Diagnostics = historical.GetProperty("diagnostics").Deserialize<string[]>()!,
                Evidence = [.. verdict.Evidence, new("qa-development-launch",
                    scenario == "final-measured" ? "vite-clean-checkout-v2" : "vite-dev-chromium-v1", receipt)] };
            if (scenario == "final-ambiguous") verdict = verdict with { Evidence = [.. verdict.Evidence, verdict.Evidence.Last()] };
            stage.Attempts.Add(new() { Id = verdict.AttemptId, StageExecutionId = stage.Id, Attempt = 2, CreatedAt = now,
                CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "second-attempt",
                ResultJson = JsonSerializer.Serialize(verdict, JsonSerializerOptions.Web) });
        }
        if (scenario is "exhausted" or "final-exhausted" or "permission-exhausted")
        {
            for (var number = final ? 3 : 2; number <= 3; number++)
            {
                verdict = verdict with { AttemptId = Guid.NewGuid() };
                stage.Attempts.Add(new() { Id = verdict.AttemptId, StageExecutionId = stage.Id, Attempt = number,
                    CreatedAt = now, CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed,
                    IdempotencyKey = $"exhausted-{number}", ResultJson = JsonSerializer.Serialize(verdict, JsonSerializerOptions.Web) });
            }
        }
        platform.Db.WorkStageExecutions.Add(stage);
        ReviewVerification? retainedRequest = null;
        if (measurement)
        {
            var db = platform.Db;
            var staffing = await db.WorkItemStageAssignments.Where(x => x.WorkItemId == ticket.Id).ToListAsync();
            WorkItemStageAssignment Staff(string key, AgentCoordinationParticipant actor)
            {
                if (staffing.SingleOrDefault(x => x.StageKey == key) is { } existing) return existing;
                var assignment = new WorkItemStageAssignment { Id = Guid.NewGuid(), WorkItemId = ticket.Id,
                    BoardId = platform.Board, OrganizationId = platform.Organization, StageKey = key,
                    AgentInstallationId = actor.AgentInstallationId, OrganizationUserId = actor.OrganizationUserId,
                    PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation };
                db.Add(assignment);
                staffing.Add(assignment);
                return assignment;
            }
            var author = staffing.SingleOrDefault(x => x.StageKey is "development" or "specialist-execution") ??
                Staff("specialist-execution", platform.Engineer);
            var review = Staff("technical-review", platform.Victor);
            Staff("quality", platform.Quality);
            var repo = platform.Repository;
            var delivery = await db.WorkDeliveryPlans.SingleAsync();
            var source = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson!, JsonSerializerOptions.Web)!;
            Assert.Equal(delivery.Id, source.DeliveryPlanId);
            if (verifySource)
                ticket.DeliverySpecificationJson = JsonSerializer.Serialize(source with
                    { Requirements = spec.Requirements, AcceptanceCriteria = criteria }, JsonSerializerOptions.Web);
            delivery.ScopesJson = JsonSerializer.Serialize(WorkDeliveryService.Scopes(delivery).Select(s => {
                if (!s.ChildIds.Contains(ticket.Id)) return s;
                var pins = s.ChildDeliveryDigests.ToDictionary();
                pins[ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, staffing);
                return s with { ChildDeliveryDigests = pins };
            }).ToArray(), JsonSerializerOptions.Web);
            var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                TeamId = platform.Team, RepositoryId = repo, WorkItemId = ticket.Id, AssignmentRevision = ticket.AssignmentRevision,
                AgentInstallationId = author.AgentInstallationId!.Value };
            var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                RepositoryId = repo, WorkspaceId = workspace.Id, Status = SourceControlPublicationStatus.AwaitingValidation,
                CommitSha = commit, TargetBranch = source.BaseBranch!, TicketBranch = "task" };
            var reviewer = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = review.StageKey,
                StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Backoff,
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = review.AgentInstallationId,
                OrganizationUserId = review.OrganizationUserId, CreatedAt = now, UpdatedAt = now };
            retainedRequest = new(reviewer.Id, Guid.NewGuid(), publication.Id, repo, commit, new string('d',40), 1,
                "Requires independent rendering evidence.", criterion);
            platform.Git.SetHead(repo, publication.TicketBranch, commit);
            platform.Git.SetHead(repo, publication.TargetBranch, retainedRequest.TargetCommitSha);
            reviewer.Attempts.Add(new() { Id = retainedRequest.ReviewAttemptId, StageExecutionId = reviewer.Id, Attempt = 1,
                CreatedAt = now, CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "requested",
                ResultJson = JsonSerializer.Serialize(verdict with { StageExecutionId = reviewer.Id, AttemptId = retainedRequest.ReviewAttemptId,
                    Summary = retainedRequest.Reason, Diagnostics = [] }, JsonSerializerOptions.Web) });
            db.AddRange(workspace, publication, reviewer, new WorkOrchestrationEvent {
                Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = platform.Board, SprintExecutionId = run.Id,
                ItemExecutionId = item.Id, StageExecutionId = stage.Id, EventType = "review.verification.requested", OccurredAt = now,
                DataJson = JsonSerializer.Serialize(new { request = retainedRequest, ticket.PlanningRevision, ticket.AssignmentRevision, delivery.ScopeRevision }) });
        }
        else platform.Db.WorkStageExecutions.Add(integrated);
        await platform.Db.SaveChangesAsync();
        var request = await producer.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
            interaction ? "Can QA observe the whole delayed journey?" :
            permission ? "When can QA verify the software approval?" :
            final ? historical.GetProperty("summary").GetString()! : "How should we verify the development page?", "work-planning",
            final ? historical.GetProperty("options").Deserialize<DecisionOption[]>(JsonSerializerOptions.Web)! :
            permission ? [new("choice-0", "Route to build owner for record", "Get the owner's report first. Retry QA after the exact approval record is supplied."),
                new("choice-1", "Wait for further direction", "Do not retry.")] :
            [new("choice-0", "Route tooling fix to owner", interaction ? "Investigate the time available for a single normal session." : "Investigate the missing development launch."),
             new("choice-1", "Keep waiting", "Do not investigate or retry.")], "choice-0",
            [new("artifact", brief.Document, brief.Revision, digest, "video-game.production-plan.v1", "Accepted")],
            null, message, null, "tooling-question", JsonSerializer.SerializeToElement(new { contract = RequirementDecisions.Contract,
                facts = new { boardId = platform.Board, workItemId = item.WorkItemId, stageId = stage.Id, latestOutcome = verdict } }, JsonSerializerOptions.Web)));
        await AnswerPlanningDecisionAsync(platform, director, model, request, scenario is "hold" or "permission-hold" or "interaction-hold" ? "choice-1" : "choice-0",
            scenario is "hold" or "permission-hold" or "interaction-hold" ? "Pause. Do not investigate or retry without my approval." :
            interaction ? "Ask Victor Lin to check the browser deadline and available allowance. If both permit a 28-second journey, retry the original independent QA stage once with no additional budget. Keep sign-off held until the entire journey is observed." :
            permission ? "Route the missing exact-commit approval check to Victor Lin. First determine whether he can access or produce the record on the exact integrated commit. Return the exact-commit record and approval source or a clear unavailable finding. Do not substitute parent approval. Keep QA open and retry only after Victor reports. No waiver." :
            verifySource ? "Ask the technical specialist whether the restored worker can now run Chromium on loopback. The assigned QA worker owns loading and measuring the unpublished root page on the exact source. Preserve every criterion. No waiver." :
            measurement ? "Ask Victor Lin to investigate browser availability for the root page. Only when he confirms readiness, let the assigned QA worker independently measure the same unpublished source again. Preserve every criterion. No waiver." :
            final ? historical.GetProperty("direction").GetString()! :
            "Route the tooling fix to Victor, game-technical-director. Investigate missing access for the Chromium development check, identify tooling versus code, supply the fix or precise blocker and exact commit for retest. If code is needed, Adrian must implement it. QA must independently recheck that exact candidate before closure. No waiver.");
        var notice = new GenericResourceEvent(Guid.NewGuid(), now, new(platform.Organization, platform.Project, null, null, null, null, null, Guid.NewGuid(), null, null),
            "Decision", request.Id, request.Revision + 1, request.TypeKey, "decided", JsonSerializer.SerializeToElement(new {}));
        var legacy = final || permission || measurement ? team.RetainLegacyTracker(recovery, request.Id, ticket.Id, permission) : Guid.Empty;
        var judgments = 0;
        if (permission)
        {
            var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Gabriel,
                platform.Organization, team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
            team.SetModel(platform.Gabriel, endpoint?.Model ?? "scripted", async (r, ct) =>
            {
                Assert.Contains("software permission evidence", r.GetRawText());
                Assert.Contains(commit, r.GetRawText());
                judgments++;
                if (scenario == "permission-stale")
                {
                    (await platform.Db.CoreWorkTasks.SingleAsync(t => t.Id == ticket.Id, ct)).AssignmentRevision++;
                    await platform.Db.SaveChangesAsync(ct);
                }
                if (endpoint != null) return new { text = await endpoint.GenerateTextAsync(r, ct) };
                return new { text = scenario == "permission-hold" ? """{"action":"hold"}""" : """{"action":"retry"}""" };
            });
            CSweet.Domain.WorkManagement.WorkItemComment Entry(string kind, Guid subject, string body, string? cause = null) =>
                new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization, WorkItemId = ticket.Id, Kind = kind,
                    AuthorKind = subject == stage.Id ? CSweet.Domain.Security.GrantSubjectKind.AutomationIdentity :
                        CSweet.Domain.Security.GrantSubjectKind.AgentInstallation,
                    AuthorSubjectId = subject, AuthorDisplayName = subject == stage.Id ? "C-Sweet build service" : "Victor Lin",
                    Body = body, CausationId = cause, CreatedAt = DateTimeOffset.UtcNow, IdempotencyKey = Guid.NewGuid().ToString() };
            var operation = Guid.NewGuid();
            var question = Entry("build.recovery", stage.Id, "@Victor Lin, please report the package permission status.", operation.ToString("D"));
            var reply = Entry("discussion.reply", platform.Victor.AgentInstallationId,
                $"All 64 exact pins are covered for {commit}. Keep QA open until a platform recheck is recorded, then retry QA.",
                $"{question.Id:D}:1");
            platform.Db.AddRange(question, reply);
            await platform.Db.SaveChangesAsync();
            var startup = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(startup);
            Assert.Equal(0, judgments);
            Assert.False(await platform.Db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "stage.retry.requested"));
            var check = CSweet.Infrastructure.WorkManagement.WorkOrchestrator.VerifiedSoftwareRecord(question, reply,
                new(operation, Guid.NewGuid(), 64, 1, reply.AuthorDisplayName, reply.AuthorSubjectId), verdict.AttemptId,
                scenario == "permission-other-commit" ? new string('c', 40) : commit,
                scenario == "permission-other-lock" ? new string('b', 64) : digest, DateTimeOffset.UtcNow);
            if (scenario == "permission-forged")
            {
                check.AuthorKind = reply.AuthorKind;
                check.AuthorSubjectId = reply.AuthorSubjectId;
            }
            platform.Db.Add(check);
            await platform.Db.SaveChangesAsync();
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(startup with { ReviewId = Guid.NewGuid(), Reason = AgentAttentionReasons.Recovered });
            for (var replay = 0; replay < 2; replay++)
            {
                await team.StartHostsAsync();
                await team.DeliverReviewDecisionAsync(notice);
            }
            Assert.Equal(scenario is "permission-restart" or "permission-hold" or "permission-stale" ? 1 : 0, judgments);
            Assert.Equal(0, team.ReopenedTrackers);
            var effects = await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToArrayAsync();
            if (scenario != "permission-restart")
            {
                Assert.Empty(effects);
                Assert.Null(await platform.ClaimAsync(platform.Quality));
                return;
            }
            Assert.Equal(stage.Id, Assert.Single(effects).StageExecutionId);
            var pickup = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Quality));
            var work = pickup.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal((ticket.Id, stage.Id, platform.Quality.AgentInstallationId, 2),
                (work.TaskItemId, work.StageExecutionId, work.AgentInstallationId, work.Attempt));
            Assert.Contains(work.Evidence, e => e.Kind == "manager-direction" && e.Value.Contains(check.Id.ToString("D")));
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            return;
        }
        var reviewed = 0;
        var capture = live && (verifySource || interaction) ? new RefinementInferenceCapture(interaction ? scenario : "g4-recovery",
            Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_URL"),
            Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODEL")) : null;
        foreach (var actor in new[] { platform.Gabriel, platform.Victor })
        {
            var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization, team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
            team.SetModel(actor, endpoint?.Model ?? "scripted", async (r, ct) => {
                judgments++;
                if (actor == platform.Victor && probing) Assert.Contains("Current assigned worker observation", r.GetRawText());
                if (endpoint != null)
                {
                    var text = capture is null ? await endpoint.GenerateTextAsync(r, ct) :
                        await capture.ThroughBrokerAsync(actor == platform.Victor ? "investigation" : "coordination", r, endpoint, ct);
                    if (final || measurement) output.WriteLine("Checkout judgment {0} ({1}): {2}", judgments, actor == platform.Victor ? "investigation" : "coordination", text);
                    return new { text };
                }
                if (actor == platform.Victor)
                {
                    Assert.Contains(commit, r.GetRawText());
                    if (interaction)
                    {
                        Assert.Contains("45 seconds", r.GetRawText());
                        Assert.Contains("28 seconds", r.GetRawText());
                        Assert.DoesNotContain("Vite client", r.GetRawText());
                        return new { text = scenario == "interaction-legacy"
                            ? """{"recommendation":"conditional","prerequisite":"Confirm the remaining run allowance."}"""
                            : """{"recommendation":"proceed","prerequisite":null}""" };
                    }
                    if (measurement)
                    {
                        Assert.Contains("pre-integration", r.GetRawText());
                        Assert.Contains("Current assigned worker observation", r.GetRawText());
                        // Glimmer requested a separate page-load confirmation despite the restored browser.
                        if (scenario == "measurement-conditional")
                            return new { text = JsonSerializer.Serialize(new { recommendation = "conditional",
                                prerequisite = $"Victor must confirm Chromium can load the root page from exact source {commit} via the assigned checkout runner before the independent QA retest starts." }) };
                        return new { text = JsonSerializer.Serialize(new { recommendation = scenario == "measurement-wait" ? "wait" : "proceed",
                            prerequisite = scenario == "measurement-wait" ? "Need browser confirmation." : null }) };
                    }
                    Assert.Contains("npm run dev", r.GetRawText());
                    if (final)
                    {
                        Assert.Contains("vite-clean-checkout-v2", r.GetRawText());
                        Assert.Contains("Verified facts from the earlier measurement on this same commit", r.GetRawText());
                        Assert.Contains("verify a clean dependency restore", r.GetRawText());
                        Assert.Contains("Out of scope", r.GetRawText());
                        reviewed++;
                        var waiting = (scenario is "final-conditional" or "final-reconfirmed") && reviewed == 1;
                        return new { text = JsonSerializer.Serialize(new {
                            recommendation = scenario == "final-negative" ? "wait" : waiting ? "conditional" : "proceed",
                            prerequisite = scenario == "final-negative" ? "Independent QA should not retest yet. I keep the slice open; gameplay, audio and accessibility checks belong to other slices."
                                : waiting ? "QA retests after I confirm the single-run recording route and launch method; not before. That confirmation is my remaining prerequisite."
                                : null
                        }) };
                    }
                    return new { text = JsonSerializer.Serialize(new {
                        recommendation = scenario == "unresolved" ? "wait" : "proceed",
                        prerequisite = scenario == "unresolved" ? "The tooling fix is unavailable." : null
                    }) };
                }
                if (r.GetRawText().Contains("zero-based candidate index"))
                {
                    var candidates = platform.Roster.Members.Where(m => m.AgentInstallationId != platform.Quality.AgentInstallationId &&
                        m.AgentInstallationId != platform.Gabriel.AgentInstallationId).OrderBy(m => m.EmployeeId, StringComparer.Ordinal).ToList();
                    return new { text = scenario is "hold" or "interaction-hold" ? """{"action":"hold","owner":null}""" :
                        JsonSerializer.Serialize(new { action = "consult", owner = candidates.FindIndex(m => m.AgentInstallationId == platform.Victor.AgentInstallationId) }) };
                }
                Assert.Contains(measurement ? "pre-integration" : "independent retest of this exact integrated commit", r.GetRawText());
                if (final)
                {
                    Assert.Contains("vite-clean-checkout-v2", r.GetRawText());
                    Assert.Contains("Retest only the current ticket", r.GetRawText());
                    Assert.DoesNotContain("Any required vanilla-ts scaffold runs separately", r.GetRawText());
                }
                Assert.DoesNotContain(scenario, new[] { "unresolved", "final-negative", "final-conditional" });
                return new { text = JsonSerializer.Serialize(new { action = "retry", reason = "Tooling investigation reviewed." }) };
            });
        }
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
        var controls = new WorkOrchestrationService(platform.Db, TimeProvider.System);
        async Task ControlAsync(string action)
        {
            var revision = await platform.Db.WorkSprintExecutions.AsNoTracking().Where(x => x.Id == run.Id)
                .Select(x => x.Revision).SingleAsync();
            await controls.ControlAsync(platform.Organization, platform.Board, run.SprintId, platform.Gabriel.AgentInstallationId,
                action, new(revision, $"control-{action}", "Operator instruction"));
        }
        await team.StartHostsAsync();
        if (measurement)
        {
            var execution = await producer.Platform.Work.ReadOrchestrationAsync(new(platform.Board, SprintExecutionId: run.Id));
            Assert.Equal(3, execution!.Items.Single().Stages.Single(x => x.Id == stage.Id).MaximumAttempts);
            await team.DeliverStoppedAsync(wake);
            Assert.Equal(0, judgments);
            Assert.Equal(0, team.CoordinationSessionsTo(platform.Victor));
            if (scenario == "measurement-pause") await ControlAsync("pause");
            if (scenario == "measurement-cancel-first") await ControlAsync("cancel");
            if (scenario != "measurement-unavailable")
            {
                browser!.TransitionTo(AgentRuntimeStatus.CompletionReported, DateTimeOffset.UtcNow);
                await platform.Db.SaveChangesAsync();
                await team.ActivateBrowserAsync(live, true, sourceRecovery: true);
                if (scenario is "measurement-publication" or "measurement-revoked")
                {
                    var db = platform.Db;
                    if (scenario == "measurement-publication")
                        (await db.Set<SourceControlPublication>().SingleAsync(p => p.Id == retainedRequest!.PublicationId))
                            .CommitSha = new string('f', 40);
                    else db.Remove(await db.WorkItemStageAssignments.SingleAsync(a => a.WorkItemId == ticket.Id && a.StageKey == "quality"));
                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                    await team.StartHostsAsync();
                    var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => controls.RetryAsync(platform.Organization,
                        platform.Board, stage.Id, platform.Gabriel.AgentInstallationId, new(ticket.AssignmentRevision, "obsolete")));
                    Assert.Contains("publication", denied.Message);
                    Assert.False(await db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "stage.retry.requested"));
                    Assert.Null(await platform.ClaimAsync(platform.Quality));
                    return;
                }
                if (scenario is "measurement-pause" or "measurement-cancel-first")
                {
                    await team.StartHostsAsync();
                    await team.DeliverReviewDecisionAsync(notice);
                    Assert.Null(await platform.ClaimAsync(platform.Quality));
                    Assert.Equal(0, judgments);
                    Assert.False(await platform.Db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "stage.retry.requested"));
                    if (scenario == "measurement-cancel-first") return;
                    await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => controls.ControlAsync(platform.Organization,
                        platform.Board, run.SprintId, platform.Gabriel.AgentInstallationId, "resume", new(-1, "stale-resume")));
                    Assert.Null(await platform.ClaimAsync(platform.Quality));
                    await ControlAsync("resume");
                }
                await team.StartHostsAsync();
                await team.DeliverStoppedAsync(wake);
            }
        }
        else if (scenario is "restart" or "interaction-restart" || final) await team.DeliverStoppedAsync(wake);
        else await team.DeliverReviewDecisionAsync(notice);
        Assert.Empty(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        var investigate = scenario is "interaction-restart" or "interaction-legacy" or "interaction-legacy-advice" or "interaction-correction" or
            "measurement-restored" or "measurement-pause" or "measurement-cancel-last" or "measurement-cancel-committed" or
            "measurement-wait" or "measurement-conditional" or "callback" or "restart" or "unresolved" or "reassigned" or
            "final-restart" or "final-event" or "final-route-lost" or "final-director-hold" or "final-negative" or "final-reassigned" or
            "final-stale-plan" or "final-no-advice" or "final-conditional" or "final-reconfirmed";
        Assert.Equal(investigate ? 1 : 0, team.CoordinationSessionsTo(platform.Victor));
        if ((final || measurement) && investigate)
        {
            Assert.Equal(1, team.ReopenedTrackers);
            await team.StartHostsAsync();
            await team.DeliverRecoveryAsync(legacy);
        }
        if (investigate && scenario != "final-no-advice")
        {
            if (scenario == "reassigned")
            {
                (await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == item.WorkItemId)).AssignmentRevision++;
                await platform.Db.SaveChangesAsync();
            }
            await team.AnswerReviewAsync(platform.Victor, finalize: scenario is not ("restart" or "final-restart" or "interaction-restart"));
            if (scenario is "restart" or "final-restart" or "interaction-restart")
            {
                await team.StartHostsAsync();
                await team.DeliverStoppedAsync(wake with { ReviewId = Guid.NewGuid(), Reason = AgentAttentionReasons.Recovered });
            }
        }
        if (scenario is "measurement-wait" or "measurement-conditional" or "final-negative" or "final-conditional" or "final-reconfirmed")
        {
            var service = new CSweet.Infrastructure.WorkManagement.WorkOrchestrationService(platform.Db, TimeProvider.System);
            var key = (await platform.Db.AgentCoordinationSessions.SingleAsync()).IdempotencyKey;
            foreach (var attemptKey in new[] { key, "different-retry-key" })
            {
                var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.RetryAsync(platform.Organization, platform.Board, stage.Id, platform.Gabriel.AgentInstallationId,
                        new(ticket.AssignmentRevision, attemptKey, "A manager cannot override a specialist hold.")));
                Assert.Contains("specialist", rejected.Message);
            }
        }
        if (scenario == "final-reconfirmed")
        {
            Assert.Empty(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
            Assert.Equal(1, await platform.Db.WorkstreamDecisions.CountAsync());
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(wake);
            Assert.Equal(1, team.CoordinationSessionsTo(platform.Victor));
            browser!.TransitionTo(CSweet.Domain.Setup.AgentRuntimeStatus.CompletionReported, DateTimeOffset.UtcNow);
            await platform.Db.SaveChangesAsync();
            browser = await team.ActivateBrowserAsync(false, true);
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(wake with { ReviewId = Guid.NewGuid(), Reason = AgentAttentionReasons.Recovered });
            Assert.Equal(2, team.CoordinationSessionsTo(platform.Victor));
            await team.AnswerReviewAsync(platform.Victor, finalize: true);
            Assert.Equal(2, reviewed);
        }
        var asked = final && investigate && scenario is not ("final-no-advice" or "final-negative" or "final-conditional");
        if (asked)
        {
            Assert.Empty(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
            var confirmation = Assert.Single(await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project)),
                d => d.Id != request.Id);
            Assert.Equal(DecisionStatuses.Pending, confirmation.Status);
            Assert.Contains(commit, confirmation.TypeData.ToString());
            var option = scenario == "final-director-hold" ? "hold" : "retest-current-scope";
            await AnswerPlanningDecisionAsync(platform, director, model, confirmation, option, "",
                live: live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, director, platform.Organization, team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null,
                provider: team.ProviderId);
            var recorded = Assert.Single(await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project)), d => d.Id == confirmation.Id);
            if (live) output.WriteLine("Scoped direction {0}: {1}", recorded.SelectedOptionId, recorded.Rationale);
            Assert.True(option == recorded.SelectedOptionId, recorded.Rationale + " " + confirmation.TypeData);
            Assert.DoesNotContain("game over", recorded.Rationale);
            if (scenario == "final-reassigned") (await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == ticket.Id)).AssignmentRevision++;
            if (scenario == "final-route-lost") browser!.TransitionTo(CSweet.Domain.Setup.AgentRuntimeStatus.CompletionReported, DateTimeOffset.UtcNow);
            if (scenario == "final-stale-plan") (await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == ticket.Id)).PlanningRevision++;
            await platform.Db.SaveChangesAsync();
            var confirmed = new GenericResourceEvent(Guid.NewGuid(), now, notice.Context,
                "Decision", recorded.Id, recorded.Revision, recorded.TypeKey, "decided", JsonSerializer.SerializeToElement(new {}));
            for (var i = 0; i < 2; i++)
            {
                await team.StartHostsAsync();
                if (scenario == "final-restart") await team.DeliverStoppedAsync(wake);
                else await team.DeliverReviewDecisionAsync(confirmed);
            }
        }
        for (var replay = 0; replay < 2; replay++)
        {
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
        }
        capture?.CheckReplay();
        Assert.Equal(scenario == "final-reconfirmed" ? 2 : investigate ? 1 : 0, team.CoordinationSessionsTo(platform.Victor));
        if (!live && !final) Assert.Equal(scenario is "interaction-legacy" or "interaction-legacy-advice" or "measurement-wait" or
            "measurement-conditional" or "reassigned" or "unresolved" ? 2 : investigate ? 3 : scenario is "hold" or "interaction-hold" ? 1 : 0, judgments);
        if (interaction) Assert.DoesNotContain((await producer.Platform.PersonalTodo.ListAsync()).Boards.SelectMany(b => b.Items),
            c => c.WorkContext?.DecisionId == request.Id);
        Assert.Equal(asked ? 2 : 1, await platform.Db.WorkstreamDecisions.CountAsync());
        Assert.Equal((final || measurement) && investigate ? 1 : 0, team.ReopenedTrackers);
        if (humanRetry)
        {
            // The old QA report has no capacity receipt. Neither advice nor replay can grant another run.
            Assert.False(await platform.Db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "stage.retry.requested"));
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            await platform.RetryBlockedCardAsPersonAsync(ticket.Id);
            // After the card leaves Blocked, a stale wake falls through to normal portfolio review.
            team.ProducerRuntime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
                PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])));
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
            await team.DeliverStoppedAsync(wake);
        }
        var retries = await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync();
        if (!humanRetry && scenario is not ("interaction-restart" or "interaction-correction" or "measurement-restored" or "measurement-pause" or "measurement-cancel-last" or "measurement-cancel-committed" or "restart" or "callback" or "final-restart" or "final-event" or "final-reconfirmed"))
        {
            Assert.Empty(retries);
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            return;
        }
        Assert.Equal(stage.Id, Assert.Single(retries).StageExecutionId);
        if (!humanRetry)
        {
            var consulted = await platform.Db.AgentCoordinationSessions.Include(s => s.Turns)
                .SingleAsync(s => s.IdempotencyKey == retries.Single().IdempotencyKey);
            var lastAdvice = consulted.Turns.Where(t => t.SpeakerOrganizationUserId == platform.Victor.OrganizationUserId).MaxBy(t => t.Ordinal)!;
            Assert.True(WorkRetryTarget.SupportsRetry(JsonSerializer.Deserialize<JsonElement>(lastAdvice.ArtifactPayloadJson!)));
        }
        var claimed = await platform.ClaimAsync(platform.Quality);
        if (claimed is null)
        {
            var last = await platform.Db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id);
            Assert.Fail($"Missing QA lease. Stage {last.Status}, {last.LastError}. " +
                string.Join(" ", await platform.Db.WorkOrchestrationEvents.Where(e => e.StageExecutionId == stage.Id)
                    .OrderBy(e => e.OccurredAt).Select(e => e.EventType + " " + e.DataJson).ToArrayAsync()));
        }
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(claimed);
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(ticket.Id, assignment.TaskItemId);
        if (final)
        {
            Assert.Equal(pinnedPlanningRevision, assignment.PlanningRevision);
            var history = assignment.PriorOutcomes!;
            Assert.Equal(result.AttemptId, Assert.Single(history, o => o.StageExecutionId == integrated.Id).AttemptId);
            Assert.Equal(stage.Attempts.Where(a => a.Attempt <= 2).Select(a => a.Id).Order(),
                history.Where(o => o.StageExecutionId == stage.Id).Select(o => o.AttemptId).Order());
            Assert.Single(history, o => o.AttemptId == verdict.AttemptId && o.OutcomeCode == "blocked");
        }
        if (measurement) Assert.Equal(retainedRequest, assignment.Verification);
        Assert.Equal(measurement ? ReviewVerification.Stage : "quality", assignment.StageKey);
        Assert.Equal(stage.Id, assignment.StageExecutionId);
        Assert.Equal(final ? 3 : 2, assignment.Attempt);
        if (final || measurement)
        {
            await team.StartHostsAsync();
            await team.DeliverRecoveryAsync(legacy);
            var trackers = (await producer.Platform.PersonalTodo.ListAsync()).Boards.SelectMany(b => b.Items).ToArray();
            Assert.Equal(PersonalTodoStatuses.Completed, Assert.Single(trackers, c => c.Id == legacy).Status);
            Assert.Single(trackers, c => c.WorkContext?.DecisionId == request.Id && c.CorrelationId == null);
        }
        Assert.Equal(ticket.AssignmentRevision, assignment.AssignmentRevision);
        if (humanRetry)
        {
            Assert.Equal(platform.Quality.AgentInstallationId, assignment.AgentInstallationId);
            Assert.Equal(pinnedPlanningRevision, assignment.PlanningRevision);
            var prior = Assert.Single(assignment.PriorOutcomes!, o => o.StageExecutionId == stage.Id);
            Assert.Equal(verdict.AttemptId, prior.AttemptId);
            Assert.Equal(WorkExecutionDispositions.Blocked, prior.Disposition);
            Assert.Equal(commit, Assert.Single(prior.Evidence, e => e.Kind == "commit").Value);
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
            await team.DeliverStoppedAsync(wake);
            Assert.Equal(2, await platform.Db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stage.Id));
            Assert.Equal(retries.Single().Id, (await platform.Db.WorkOrchestrationEvents.AsNoTracking()
                .SingleAsync(e => e.EventType == "stage.retry.requested")).Id);
        }
        else Assert.Contains(assignment.Evidence!, e => e.Kind == "manager-direction" && e.Value.Contains(commit));
        if (verifySource)
        {
            var current = await producer.Platform.Work.ReadItemAsync(new(platform.Board, ticket.Id));
            var observer = new ReviewVerificationJourneyTests(output);
            var measured = await observer.ObserveRecoveredSourceAsync(assignment, current, retainedRequest!.PublicationId, live);
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(measured));
            var db = platform.Db;
            db.ChangeTracker.Clear();
            var receipt = await db.WorkOrchestrationEvents.SingleAsync(e => e.StageExecutionId == stage.Id &&
                e.EventType == "review.verification.measured");
            Assert.Equal(assignment.AttemptId, receipt.AttemptId);
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
            await team.DeliverStoppedAsync(wake);
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(measured));
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            Assert.Equal(receipt.Id, (await db.WorkOrchestrationEvents.AsNoTracking().SingleAsync(e =>
                e.EventType == "review.verification.measured")).Id);
            Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stage.Id));
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
            Assert.Equal(commit, (await db.SourceControlPublications.AsNoTracking().SingleAsync()).CommitSha);
            Assert.Empty(await db.SourceControlValidations.ToListAsync());
            Assert.Equal("technical-review", (await db.WorkItemExecutions.AsNoTracking().SingleAsync()).CurrentStageKey);
            var reviewLease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var review = reviewLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(retainedRequest.ReviewStageId, review.StageExecutionId);
            Assert.Equal(platform.Victor.AgentInstallationId, review.AgentInstallationId);
            var evidence = Assert.Single(review.Evidence, e => e.Kind == ReviewVerification.EvidenceKind);
            var received = JsonSerializer.Deserialize<ReviewMeasurement>(evidence.Value, JsonSerializerOptions.Web)!;
            Assert.Equal(retainedRequest, received.Request);
            Assert.Equal(measured.AttemptId, received.VerifierAttemptId);
            // A passing observation is evidence for the pending review. It cannot promote the publication.
            Assert.True(received.Observation.Approved, received.Observation.Summary);
            Assert.Empty(received.Observation.Findings);
            var checkedCriterion = Assert.Single(received.Observation.Criteria);
            Assert.Equal(criterion, checkedCriterion.Criterion);
            Assert.True(checkedCriterion.Satisfied, checkedCriterion.Evidence);
            Assert.NotEmpty(received.Receipts);
            if (scenario == "measurement-cancel-committed")
            {
                await ControlAsync("cancel");
                db.ChangeTracker.Clear();
                await team.StartHostsAsync();
                await team.DeliverReviewDecisionAsync(notice);
                await team.DeliverStoppedAsync(wake);
                await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(measured));
                Assert.Equal(AgentWorkStatus.Cancelled, (await db.AgentWorkItems.AsNoTracking()
                    .SingleAsync(w => w.Id == reviewLease.WorkId)).Status);
                Assert.Equal(receipt.Id, (await db.WorkOrchestrationEvents.AsNoTracking().SingleAsync(e =>
                    e.EventType == "review.verification.measured")).Id);
                Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToArrayAsync());
                Assert.Empty(await db.SourceControlValidations.ToListAsync());
            }
            Assert.Null(await platform.ClaimAsync(platform.Victor));
        }
        if (scenario == "measurement-cancel-last")
        {
            await ControlAsync("cancel");
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
            Assert.Equal(AgentWorkStatus.Cancelled, (await platform.Db.AgentWorkItems.AsNoTracking()
                .SingleAsync(w => w.Id == lease.WorkId)).Status);
            Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToArrayAsync());
            Assert.Equal(2, await platform.Db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stage.Id));
        }
        Assert.Null(await platform.ClaimAsync(platform.Quality));
    }

    internal sealed partial class PlanningTeam
    {
        public int ReopenedTrackers { get; private set; }

        public Guid RetainLegacyTracker(PersonalTodoItem recovery, Guid decision, Guid ticket, bool permission = false)
        {
            var card = recovery with { Id = Guid.NewGuid(), Status = PersonalTodoStatuses.Blocked, CorrelationId = null,
                Title = permission ? "Check the exact approval and hold QA pending the report" :
                    "Route Chromium one-run setup to Victor and hold open pending retest",
                BlockReason = (permission ? "Repeated issue: I couldn't finish this ticket. " : "") +
                    "This Producer personal commitment has no supported authoritative correlation.",
                WorkContext = new(platform.Project, platform.Team, platform.Board, DecisionId: decision, WorkItemId: ticket) };
            queue.Track(card);
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
                PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])));
            queue.Track(card with { Id = Guid.NewGuid(), CreatedByOrganizationUserId = platform.Victor.OrganizationUserId,
                WorkContext = card.WorkContext with { DecisionId = Guid.NewGuid() } });
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(
                PersonalTodoCapabilities.Requeue, (r, _) =>
                {
                    Assert.Equal(card.Id, r.ItemId);
                    Assert.Equal(card.Revision, r.ExpectedRevision);
                    Assert.True(r.ReconcileOnly);
                    ReopenedTrackers++;
                    var ready = card with { Status = PersonalTodoStatuses.Ready, BlockReason = null, Revision = card.Revision + 1 };
                    queue.Track(ready);
                    return Task.FromResult(ready);
                });
            return card.Id;
        }

        public void WithoutDevelopmentBrowser(bool legacyOnly = false) =>
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(
                PlatformCapabilities.TeamRosterReadV2, (_, _) => Task.FromResult(new TeamRosterV2Response(
                    platform.Roster with { Members = platform.Roster.Members.Select(m => m with { SpecializationKeys = legacyOnly ? ["vite-dev-chromium-v1"] : [] }).ToArray() }, platform.Project)));
    }
}
