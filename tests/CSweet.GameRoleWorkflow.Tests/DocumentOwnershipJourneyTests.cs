using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private static JsonElement FeasibilityReview() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-feasibility-review.json"))).RootElement.Clone();

    [Fact, Trait("Category", "AgentHarness")]
    public Task Related_planning_questions_remain_owned_without_blocking_the_first_ticket() => PlanWithDeferredQuestions(false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_planner_distinguishes_later_approvals_from_current_evidence() => PlanWithDeferredQuestions(true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Unassigned_planning_check_survives_restart_without_commissioning_unrelated_work() =>
        PlanWithDeferredQuestions(false, unassigned: true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("deferred-optional-review.json")]
    [InlineData("deferred-premature-closure.json")]
    [InlineData("deferred-partial-answer.json")]
    public Task Unsupported_answer_cannot_erase_a_deferred_decision_on_restart(string response) =>
        PlanWithDeferredQuestions(false, invalidReview: response);

    private async Task PlanWithDeferredQuestions(bool live, bool unassigned = false, string? invalidReview = null)
    {
        var fixture = FeasibilityReview();
        var model = new FirstSprintModel(false) {
            Pitch = "Deliver a browser puzzle with a tile that moves one square. Record only pending gates here. " +
                "A future staffing proposal is a Director decision after CEO approval. The design owner locks power-ups later before implementation.",
            DeferredQuestions = ["After CEO approval, is staffing still intended and at what scope?",
                "Which power-ups will the design owner lock for Director review before implementation?"]
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model, providerId: Guid.Parse("14500000-0000-0000-0001-000000001010"));
        var capture = live && (Environment.GetEnvironmentVariable("CSWEET_PHASE1_CAPTURE") != null ||
            Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY") != null) ? new RefinementInferenceCapture("deferred") : null;
        var endpoint = live && Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY") == null ?
            await CheckpointModelEndpoint.OpenAsync(platform.Db, platform.Victor, platform.Organization,
            team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
        var calls = 0;
        var selectedModel = live ? endpoint?.Model ?? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "scripted";
        team.SetModel(platform.Victor, selectedModel, async (request, ct) => {
            var prompt = request.GetRawText();
            if (prompt.Contains("Review each indexed item against the accepted requirements"))
            {
                calls++;
                Assert.Contains("evidenceWorkIndex", prompt);
                if (capture != null)
                {
                    return new { text = await capture.ThroughBrokerAsync(platform.Victor.Role, request, endpoint, ct) };
                }
                if (endpoint != null)
                {
                    var text = await endpoint.GenerateTextAsync(request, ct);
                    // Keep the actual classification on this synthetic fixture when a later callback fails.
                    output.WriteLine("Deferred-question review {0}: {1}", calls, text);
                    return new { text };
                }
                if (invalidReview != null && calls == 1)
                    return new { text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", invalidReview)) };
                if (unassigned)
                    return new { text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "deferred-planning-checks.json")) };
                // Rebind the two recorded judgments to the single source and related epic in this fixture.
                return new { text = JsonSerializer.Serialize(new { questions = fixture.GetProperty("questions").EnumerateArray()
                    .Skip(1).Take(2).Select((q, index) => new { index, disposition = q.GetProperty("Disposition"),
                        reason = q.GetProperty("Reason"), check = q.GetProperty("Check"),
                        evidenceIndexes = new[] { 0 }, workIndexes = new[] { 0 } }) }) };
            }
            Assert.DoesNotContain("Owned planning checks for this scope", prompt);
            return new { text = JsonSerializer.Serialize(model.Answer(platform.Victor, request), JsonSerializerOptions.Web) };
        });
        await team.StartHostsAsync();
        await team.PlanAsync();
        Assert.True(calls > 0);
        if (invalidReview != null) Assert.Equal(2, calls);
        var reviewed = calls;
        await team.RestartAndRedeliverAsync();
        Assert.Equal(reviewed, calls);
        capture?.CheckReplay();
        var issues = await platform.Db.WorkIssueCases.Where(x => x.Status == "Open").ToListAsync();
        Assert.Equal(2, issues.Count);
        Assert.All(issues, issue => Assert.Equal(platform.Gabriel.OrganizationUserId, issue.AccountableEmployeeId));
        if (unassigned)
            Assert.Single(issues, issue => issue.Phase == "Working");
        Assert.Single(await platform.Db.WorkSprints.Where(s => s.Status == WorkSprintStatus.Active).ToListAsync());
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(t => t.Id == assignment.ItemId);
        foreach (var issue in issues)
            Assert.DoesNotContain(issue.Detail.Split("\n")[0]["Evidence to collect: ".Length..],
                JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, JsonSerializerOptions.Web)!.AcceptanceCriteria);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public Task Stopped_document_returns_linked_checks_and_leases_one_review_after_restart(bool startup) =>
        RecoverFeasibilityReview(startup, false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_manager_repairs_misplaced_document_checks() => RecoverFeasibilityReview(true, true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Rejected_document_amendment_stops_after_one_correction_across_restarts() =>
        RecoverFeasibilityReview(false, false, reject: true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(0)]
    [InlineData(1)]
    public Task Partial_document_return_preserves_the_review_until_both_owners_are_reconciled(int misplaced) =>
        RecoverFeasibilityReview(true, false, partial: misplaced);

    private static async Task RecoverFeasibilityReview(bool startup, bool live, bool reject = false, int? partial = null)
    {
        var fixture = FeasibilityReview();
        var criteria = fixture.GetProperty("criteria").Deserialize<string[]>()!;
        var brief = fixture.GetProperty("admission").GetProperty("taskOutcomes")[0][0].GetString()!;
        var model = new FirstSprintModel(false) {
            Pitch = "The feasibility document records the stack and pending gates. The Director decides whether to propose staffing after CEO approval. " +
                "The design deliverable must lock all three power-ups or two with workload rationale for Director review before implementation lock."
        };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var initial = new PlanningTeam(platform, model);
        await initial.StartHostsAsync();
        await initial.PlanAsync();
        var director = await platform.AddProjectDirectorAsync();
        var team = new PlanningTeam(platform, model, manager: director.OrganizationUserId, includeQuality: true);
        var manager = team.ConnectPlanningDecisions();
        var db = platform.Db;
        var now = DateTimeOffset.UtcNow;
        var json = JsonSerializerOptions.Web;
        string Wire<T>(T value) => JsonSerializer.Serialize(value, json);
        // Seed the state left by the earlier planner on an isolated sprint. Preserve its real policy,
        // grants, accepted package and independent assignees. No application data is touched.
        var run = await db.WorkSprintExecutions.Include(x => x.Items).ThenInclude(i => i.Stages).SingleAsync();
        var item = Assert.Single(run.Items);
        var ticket = await db.CoreWorkTasks.Include(t => t.StageAssignments).SingleAsync(t => t.Id == item.WorkItemId);
        var plan = await db.WorkDeliveryPlans.SingleAsync(p => p.Status == "Active");
        var reviewer = startup ? platform.Gabriel : platform.Quality;
        var assignment = ticket.StageAssignments.Single(a => a.StageKey == "quality");
        assignment.AgentInstallationId = reviewer.AgentInstallationId;
        assignment.OrganizationUserId = reviewer.OrganizationUserId;
        var spec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, json)! with {
            DeliveryKind = "Artifact", Requirements = [brief], AcceptanceCriteria = criteria,
            Constraints = criteria[14..].Select(c => "Approved criterion reference: " + c).ToArray(), Verifications = []
        };
        ticket.Title = "Publish feasibility evidence for selected desktop-web stack";
        ticket.Description = brief;
        ticket.PlanningSpecificationJson = Wire(spec);
        ticket.DeliverySpecificationJson = Wire(new WorkItemDeliverySpecification(Guid.Empty, [brief], criteria, spec.Constraints)
            { DeliveryPlanId = plan.Id, DeliveryKind = "Artifact" });
        var scopes = WorkDeliveryService.Scopes(plan).Select(s => {
            if (!s.ChildDeliveryDigests.ContainsKey(ticket.Id)) return s;
            var pins = s.ChildDeliveryDigests.ToDictionary();
            pins[ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, ticket.StageAssignments.ToList());
            return s with { ChildDeliveryDigests = pins, ChildInputs = s.ChildInputs?.Select(x =>
                x.ItemId == ticket.Id ? x with { DeliverySpecificationJson = ticket.DeliverySpecificationJson } : x).ToArray() };
        }).ToArray();
        plan.ScopesJson = Wire(scopes);
        var source = new WorkApprovedSource(platform.PitchId, platform.RevisionId, FreshTeamSprintPlatform.Digest(model.Pitch));
        var owners = new List<ReviewCriterionOwner>();
        foreach (var index in new[] { 14, 15 })
        {
            var issueId = Guid.NewGuid();
            owners.Add(new(index, issueId, 1));
            db.WorkIssueCases.Add(new() { Id = issueId, BoardId = platform.Board, OrganizationId = platform.Organization,
                WorkstreamId = platform.Project, AccountableEmployeeId = platform.Gabriel.OrganizationUserId,
                SourceJson = Wire(source), ScopeKeysJson = Wire(new[] { "roadmap-epic-1" }), Phase = "AwaitingEvidence",
                ObligationKey = "planning-check:" + index, Statement = criteria[index], Revision = 1,
                Detail = $"Evidence to collect: {criteria[index]}\n\nReview basis: {model.Pitch}",
                LinksJson = Wire(new[] { index == 14 ? new WorkIssueLink("WorkItem", ticket.Id)
                    : WorkObligation.Link(ticket.Id, criteria[index]) }) });
        }
        var doc = new WorkArtifactDelivery(Guid.NewGuid(), Guid.NewGuid(), FreshTeamSprintPlatform.Digest(brief));
        var writer = platform.Engineer;
        db.CoreArtifacts.Add(new() { Id = doc.ArtifactId, OrganizationId = platform.Organization, WorkstreamId = platform.Project,
            TeamId = platform.Team, OriginWorkItemId = ticket.Id, Title = ticket.Title, DocumentStatus = ArtifactDocumentStatus.InReview,
            LatestRevisionId = doc.RevisionId, SubmittedRevisionId = doc.RevisionId, CreatedByOrganizationUserId = writer.OrganizationUserId,
            Revisions = [new() { Id = doc.RevisionId, Number = 1, OrganizationId = platform.Organization, Content = brief,
                ContentSha256 = doc.Sha256, CreatedByOrganizationUserId = writer.OrganizationUserId,
                CreatedByAgentInstallationId = writer.AgentInstallationId, Status = ArtifactRevisionStatus.Submitted }] });
        var author = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = "specialist-execution",
            StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = writer.AgentInstallationId,
            OrganizationUserId = writer.OrganizationUserId, CreatedAt = now, UpdatedAt = now };
        author.Status = WorkStageExecutionStatus.Completed;
        author.LastOutcomeCode = "completed";
        author.CompletedAt = now;
        var submitted = new WorkExecutionOutcomeV1(author.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, "completed",
            "Submitted feasibility record", doc.ToOutput(), [], []);
        author.Attempts.Add(Attempt(submitted));
        db.WorkStageExecutions.Add(author);
        WorkExecutionAttempt Attempt(WorkExecutionOutcomeV1 outcome) => new() { Id = outcome.AttemptId, StageExecutionId = outcome.StageExecutionId,
            Attempt = 1, IdempotencyKey = outcome.AttemptId.ToString(), Status = WorkExecutionAttemptStatus.Completed,
            CreatedAt = now, CompletedAt = now, ResultJson = Wire(outcome) };
        ticket.Status = WorkTaskStatus.Blocked;
        ticket.BlockReason = item.BlockedReason = "Stopped after repeated reviews without progress.";
        item.Status = WorkItemExecutionStatus.Blocked;
        item.CurrentStageKey = "quality";
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = "quality",
            Traversal = item.Traversal, StageType = WorkOrchestrationStageType.AgentExecution, Status = WorkStageExecutionStatus.Blocked,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = reviewer.AgentInstallationId,
            OrganizationUserId = reviewer.OrganizationUserId, LastOutcomeCode = "changes_requested", LastError = item.BlockedReason,
            CreatedAt = now, UpdatedAt = now };
        var review = new WorkArtifactQualityResult(doc.ArtifactId, doc.RevisionId, doc.Sha256, false,
            "The pending gates are recorded. Both later decisions remain unevidenced.",
            criteria.Select((c,i) => new WorkDeliveryCriterionResult(c, i < 14, i < 14 ? "Recorded." : "Pending decision.")).ToArray(), criteria[14..]);
        var verdict = new WorkExecutionOutcomeV1(stage.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, "changes_requested",
            review.Summary, JsonSerializer.SerializeToElement(review, json), [new("artifact-revision","document",Wire(doc))], []);
        stage.Attempts.Add(Attempt(verdict));
        db.WorkStageExecutions.Add(stage);
        db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = platform.Board,
            SprintExecutionId = run.Id, StageExecutionId = stage.Id, ItemExecutionId = item.Id, EventType = "stage.rework.stalled",
            IdempotencyKey = "stop", OccurredAt = now });
        await db.SaveChangesAsync();
        var prior = await manager.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
            "How should we handle the outstanding staffing and design checks?", "work-planning",
            [new("choice-0", "Keep decisions separate", "Design drafts three options. Hiring stays gated."),
             new("choice-1", "Hold", "Wait for another direction.")], "choice-0",
            [new("artifact", source.DocumentId, source.RevisionId, source.Digest, "video-game.production-plan.v1", "Accepted"),
             new("board", platform.Board, null, null, "work-board", "Active")], null, brief, null, "prior-inquiry",
            JsonSerializer.SerializeToElement(new { contract = "requirement-resolution.v1", facts = new {
                observations = new[] { new { item.WorkItemId, stage.Id, Status = "Blocked" } } } })));
        const string direction = "Draft all three power-ups for Director review in the design deliverable. Keep hiring gated.";
        var directorRuntime = new AgentTestRuntime();
        platform.ConnectDecisions(directorRuntime, director);
        var stop = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.StateChanged)
            { TriggerCategory = "work.stage-stopped", CorrelationId = stage.Id };
        if (!startup)
        {
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(stop);
            Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
            Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.criteria.returned").ToListAsync());
        }
        await directorRuntime.CreateContext().Platform.DecideDecisionAsync(
            new(prior.Id, prior.Revision, "choice-0", direction, "director-direction"));
        var edit = new ReturnReviewCriteria(ticket.Id, ticket.Revision, ticket.PlanningRevision, stage.Id, verdict.AttemptId, owners);
        Task AttemptEdit(ReturnReviewCriteria change) => manager.Platform.Work.ControlDeliveryPlanAsync(
            new(plan.Id, plan.Revision, "return-review-criteria", "invalid", "Verify scope.") { ReturnCriteria = change });
        await Assert.ThrowsAsync<ArgumentException>(() => AttemptEdit(edit with { Owners = [owners[0] with { CriterionIndex = 0 }] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AttemptEdit(edit with { Owners = [owners[1] with { IssueRevision = 99 }] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AttemptEdit(edit with { Owners = [owners[0] with { IssueId = owners[1].IssueId }] }));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => AttemptEdit(edit with { ItemRevision = 0 }));
        foreach (var one in owners)
            await Assert.ThrowsAsync<ArgumentException>(() => AttemptEdit(edit with { Owners = [one] }));
        Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.criteria.returned").ToListAsync());
        Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
        var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(db, platform.Gabriel, platform.Organization,
            team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
        team.ProducerRuntime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
            PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])));
        var judgments = 0;
        var rejected = 0;
        if (reject) team.RejectScopeCorrections(() => rejected++);
        team.SetModel(platform.Gabriel, endpoint?.Model ?? "scripted", async (r, ct) => {
            Assert.Contains("Review ownership of a stopped document", r.GetRawText());
            Assert.Contains("Draft all three power-ups", r.GetRawText());
            judgments++;
            if (judgments > 1)
            {
                Assert.True(judgments == 2);
                Assert.Contains(reject ? "The retained submission changed" : "Only part of the separately owned obligations", r.GetRawText());
                Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
                Assert.Equal(criteria, JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, json)!.AcceptanceCriteria);
                Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.criteria.returned").ToListAsync());
            }
            if (partial is int retained && judgments == 1)
                return new { text = Wire(new { decisions = new[] { 0, 1 }.Select(item => new { item,
                    choice = item == retained ? "author" : "issue", reason = "Partial ownership proposal from review." }) }) };
            return new { text = endpoint != null ? await endpoint.GenerateTextAsync(r, ct) :
                Wire(new { decisions = new[] { 0, 1 }.Select(item => new { item, choice = "issue",
                    reason = "The decision belongs to later work." }) }) };
        });
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(startup ? new(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup) : stop);
        if (reject)
        {
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(stop);
            Assert.Equal(2, judgments);
            Assert.Equal(2, rejected);
            Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
            Assert.Single(stage.Attempts);
            Assert.Equal(criteria, JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, json)!.AcceptanceCriteria);
            Assert.Null(await platform.ClaimAsync(reviewer));
            return;
        }
        if (partial.HasValue) Assert.Equal(2, judgments);
        else if (live) Assert.InRange(judgments, 1, 2);
        else Assert.Equal(1, judgments);
        var beforeReplay = judgments;
        Assert.Equal(criteria[..14], JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, json)!.AcceptanceCriteria);
        Assert.Equal(criteria[..14], JsonSerializer.Deserialize<WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson!, json)!.AcceptanceCriteria);
        Assert.Single(await db.ScopedActionGrants.Where(g => g.GrantedBySubjectId == stage.Id &&
            g.ScopeId == doc.ArtifactId && g.SubjectId == reviewer.AgentInstallationId && g.RevokedAt == null).ToListAsync());
        Assert.Equal(2, await db.WorkIssueCases.CountAsync(i => i.Status == "Open"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkDeliveryService.RequireDeferredEvidenceAsync(db, platform.Organization, platform.Project, default));
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(stop);
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(reviewer));
        var assigned = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.Equal(ticket.Id, assigned.TaskItemId);
        Assert.Equal(stage.Id, assigned.StageExecutionId);
        Assert.Equal(reviewer.OrganizationUserId, assigned.OrganizationUserId);
        Assert.Equal(ticket.PlanningRevision, assigned.Input.Deserialize<WorkExecutionInputV1>(json)!.PlanningRevision);
        Assert.Contains(assigned.PriorOutcomes!, o => o.AttemptId == submitted.AttemptId);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.criteria.returned").ToListAsync());
        var attempts = await db.WorkExecutionAttempts.AsNoTracking().Where(a => a.StageExecutionId == stage.Id).ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Contains(attempts, a => a.Id == assigned.AttemptId);
        // Send the actual lease through the independent review callback. The review outcome is
        // scripted here to verify the revised contract, document grant and normal submission path.
        team.SetModel(reviewer, "scripted", (r, _) => {
            Assert.Contains("Independently QA the exact delivered document", r.GetRawText());
            Assert.Contains(doc.RevisionId.ToString(), r.GetRawText());
            return Task.FromResult<object>(new { text = Wire(new { summary = "All document checks verified.",
                criteria = criteria[..14].Select(c => new { satisfied = true, evidence = "Document covers " + c }),
                findings = Array.Empty<string>() }) });
        });
        await team.StartHostsAsync();
        var pass = await team.ReviewRetainedDocumentAsync(reviewer, assigned);
        Assert.True(pass.Succeeded, pass.Error);
        var outcome = pass.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
        Assert.Equal("passed", outcome.OutcomeCode);
        Assert.Equal(criteria[..14], outcome.Output.Deserialize<WorkArtifactQualityResult>(json)!.Criteria.Select(c => c.Criterion));
        await platform.ReportExecutionAsync(lease, pass);
        stage = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == assigned.StageExecutionId);
        item = await db.WorkItemExecutions.AsNoTracking().SingleAsync(i => i.Id == stage.ItemExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Completed, stage.Status);
        Assert.Equal("passed", stage.LastOutcomeCode);
        Assert.NotEqual("quality", item.CurrentStageKey);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkDeliveryService.RequireDeferredEvidenceAsync(db, platform.Organization, platform.Project, default));
        Assert.Null(await platform.ClaimAsync(reviewer));
        Assert.Equal(beforeReplay, judgments);
        var open = await db.WorkIssueCases.ToListAsync();
        await manager.Platform.Issues.ReconcileAsync(new(platform.Board, source, open.Select(i =>
            new WorkIssueUpdate(i.ObligationKey, i.Statement, i.Detail, ["roadmap-epic-1"]) {
                IssueId = i.Id, ExpectedRevision = i.Revision, Phase = "AwaitingReview", Status = "Resolved",
                ResolutionEvidence = "Independent follow-up evidence received for " + i.Statement
            }).ToArray(), "later-evidence"));
        await WorkDeliveryService.RequireDeferredEvidenceAsync(db, platform.Organization, platform.Project, default);
    }

    internal sealed partial class PlanningTeam
    {
        public void RejectScopeCorrections(Action rejected) =>
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ControlWorkDeliveryPlanRequest, WorkDeliveryPlanResponse>(
                WorkDeliveryCapabilities.Control, (request, _) => {
                    Assert.Equal("return-review-criteria", request.Action);
                    rejected();
                    throw new PlatformCapabilityException(WorkDeliveryCapabilities.Control,
                        PlatformCapabilityErrorCode.Conflict, "The retained submission changed.", retryable: false);
                });

        public Task<AgentWorkResult> ReviewRetainedDocumentAsync(AgentCoordinationParticipant reviewer, WorkExecutionAssignment assignment) =>
            hosts[reviewer.OrganizationUserId].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
    }
}
