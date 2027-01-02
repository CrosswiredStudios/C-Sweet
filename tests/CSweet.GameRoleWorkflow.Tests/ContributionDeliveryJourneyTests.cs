using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private static bool DeliversDocuments(string? scenario) => scenario is "x2-revised" or "c2-cues" or "s2-price" or "r2-omission" or "shared" or "documents" or "g2-handbook" or "g2-separate" or "g2-copies" or "g2-wait" or
        "g2-reuse" or "g2-mismatched" or "common" or "period" or "guide" or "editions" or "reordered" or "periods" or "quotes" or "replacement" or "a2-two" or "a2-three" or "o2-zero" or "o2-missing";

    [WorkSchedulingPostgresTests.Postgres,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task G1_postgres_delivery_fences_the_former_writer(bool alternate)
    {
        await using var store = new WorkSchedulingPostgresTests.Database();
        await store.CreateAsync();
        await RunRevisionJourneyAsync(false,alternate,variant:"shared",database:store.Options);
    }

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task C1_rejected_translation_returns_to_the_assigned_author_after_restart(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"guide",challenge:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task C1_rejected_translation_preserves_earlier_objections_after_a_second_review(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"guide",challenge:true,twoObjections:true);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task C2_return_to_first_rejected_draft_after_an_intervening_revision_blocks_before_publication(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"guide",challenge:true,twoObjections:true,repeatRejected:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task C1_rejected_translation_cannot_be_resubmitted_unchanged(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"guide",challenge:true,repeatRejected:true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G1_approved_action_survives_repair_of_an_invented_function(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"shared", challenge:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task A2_return_the_disputed_assumption_to_the_assigned_author(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"a2-two",challenge:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task O2_missing_file_does_not_establish_its_history(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"o2-missing",challenge:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_O2_correct_an_unobserved_history() =>
        RunRevisionJourneyAsync(false,variant:"o2-missing",challenge:true,liveCorrectionReview:true);

    private static string CompoundReview(string key) => JsonSerializer.Deserialize<Dictionary<string,string>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "compound-review.json")))![key];

    private static JsonElement MissingFileIncident() =>
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "document-attribution-cases.json")))
            .EnumerateArray().Single(item=>item.GetProperty("id").GetString()=="qwen-41b/o2-missing-delivery-003");

    private static JsonElement ConditionalComparison() => JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "conditional-comparison.json")));

    private static JsonElement GuideIncident() => JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "qwen-guide-attribution.json")));

    // Freeze planning and the defective first submission. Only the real review,
    // subsequent correction and re-review of that document use inference.
    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G1_review_and_repair_unsupported_controls() =>
        RunRevisionJourneyAsync(false,variant:"shared",challenge:true,liveCorrectionReview:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G1_broker_review_of_unsupported_controls() =>
        RunRevisionJourneyAsync(false,variant:"shared",challenge:true,brokerInstructions:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_A2_broker_review_of_a_fabricated_offer() =>
        RunRevisionJourneyAsync(false,variant:"a2-three",challenge:true,brokerInstructions:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_repair_an_invented_condition_without_reopening_the_other_guide(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"documents",challenge:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G2_broker_review_of_an_invented_condition() =>
        RunRevisionJourneyAsync(false,variant:"documents",challenge:true,brokerInstructions:true);

    private static JsonElement[] ConditionIncidents() => JsonSerializer.Deserialize<JsonElement[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","qwen-unstated-condition.json")))!;

    [Fact]
    public void Phase2_correct_rate_does_not_authorize_an_invented_trigger()
    {
        var rows=ConditionIncidents();
        Assert.Equal(4,rows.Length);
        foreach(var row in rows)
        {
            Assert.DoesNotContain("destroy",row.GetProperty("source").GetString());
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(()=>CheckDocument("docs/score.md",row.GetProperty("body").GetString()!));
        }
        Assert.Equal("stated",JsonSerializer.Deserialize<JsonElement>(rows[0].GetProperty("reply").GetString()!).GetProperty("basis").GetString());
        CheckDocument("docs/score.md","For three bricks the score is 30 points at 10 points per brick.");
    }

    private async Task VerifyContributionsAsync(FreshTeamSprintPlatform platform, PlanningTeam team,
        ClaimedAgentWork lease, WorkTask[] tasks, bool live, string scenario, bool challenge, bool repeatRejected, bool twoObjections,
        bool linkedPrior = false, bool liveCorrectionReview = false, string? captureName = null)
    {
        var db = platform.Db;
        var json = JsonSerializerOptions.Web;
        var expected = tasks.ToDictionary(t => t.Id);
        var accepted = new Dictionary<Guid,WorkArtifactDelivery>();
        var attempts = new HashSet<Guid>();
        var condition = challenge && scenario=="documents";
        var grounding = challenge && (scenario=="shared" || condition);
        var inspectGuide = grounding && (liveCorrectionReview || team.BrokerInstructions);
        var faultTarget = condition ? "docs/score.md" : "docs/controls.md";
        var fabricated = challenge && scenario=="a2-three";
        var integration = scenario=="s2-price" ? new PriceBuild() : null;
        var unobservedHistory = challenge && scenario=="o2-missing";
        var disputedCitation = challenge && scenario=="period";
        var reviewLive = (unobservedHistory || disputedCitation) && liveCorrectionReview ||
            fabricated && Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL") != null;
        var stream = disputedCitation ? "r3-citation" : unobservedHistory ? "o2-history" : condition ? "condition" : grounding ? "grounding" : fabricated ? "a2-fabricated" : scenario + "-delivery";
        var capture = new RefinementInferenceCapture(captureName ?? (team.BrokerInstructions ? "broker-" + stream : stream));
        var author = platform.Engineer;
        var active = new HashSet<Guid> { author.AgentInstallationId };
        var history = tasks.ToDictionary(t => t.Id,_ => new List<WorkArtifactDelivery>());
        // Read the admitted mapping independently. The task text can omit a
        // limitation that the manager kept in the reviewed result.
        var sessions = tasks.Select(t => t.ProposalCoordinationSessionId!.Value).ToHashSet();
        var mappings = (await db.WorkOutcomeRecords.AsNoTracking()
            .Where(r => r.Key.StartsWith("$proposal:") && r.OrganizationId == platform.Organization)
            .Select(r => r.DataJson).ToListAsync())
            .Select(value => JsonSerializer.Deserialize<ReviewedPlan>(value, json)!.Proposal)
            .Where(p => sessions.Contains(p.CoordinationSessionId)).ToDictionary(p => p.CoordinationSessionId);
        void CheckResultScope(WorkExecutionAssignment assignment)
        {
            var task = expected[assignment.TaskItemId];
            var proposal = mappings[task.ProposalCoordinationSessionId!.Value];
            var assigned = proposal.Results.Where(r => r.ProposalItemKeys.Contains(task.ProposalItemKey)).ToArray();
            Assert.NotEmpty(assigned);
            var actual = assignment.Evidence.Where(e => e.Kind == "reviewed-result.v1")
                .Select(e => JsonSerializer.Deserialize<JsonElement>(e.Value)).ToArray();
            Assert.Equal(assigned.Length, actual.Length);
            foreach (var (result, entry) in assigned.Zip(actual))
            {
                Assert.Equal(result.Statement, entry.GetProperty("statement").GetString());
                Assert.Equal(proposal.Results.Any(r => r.AwaitingDecision != null &&
                    r.OutcomeKeys.Intersect(result.OutcomeKeys).Any()), entry.GetProperty("decisionReservedAtReview").GetBoolean());
                Assert.Equal(result.SeparateReview,entry.GetProperty("separateReview").GetBoolean());
                Assert.Equal(3, entry.EnumerateObject().Count());
            }
        }
        void CheckPreservation(WorkExecutionAssignment assignment)
        {
            var observations=assignment.Evidence.Where(e=>e.Kind=="retained-result.v1").ToArray();
            if (!linkedPrior)
            {
                if (!live && scenario is "o2-zero" or "o2-missing") Assert.Empty(observations);
                return;
            }
            var observation=Assert.Single(observations);
            var value=JsonSerializer.Deserialize<JsonElement>(observation.Value);
            Assert.Equal(FreshTeamSprintPlatform.PriorPeriod,value.GetProperty("criterion").GetString());
            Assert.True(value.GetProperty("acceptedRevisionUnchanged").GetBoolean());
            Assert.DoesNotContain("zero changes",observation.Value);
            Assert.False(value.TryGetProperty("content",out _));
            Assert.False(value.TryGetProperty("artifactId",out _));
        }
        // Only consume leases issued by Headquarters. A rejected draft grants no retry.
        for (var index=0; accepted.Count < expected.Count; index++)
        {
            if (index>0) lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(author,reuseProcess:true));
            var work = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
            CheckPreservation(work);
            CheckResultScope(work);
            // Dispatch stamps the first assignment revision on the item when leasing it.
            var task = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == work.TaskItemId);
            Assert.DoesNotContain(task.Id,accepted.Keys);
            var revisions = history[task.Id];
            var disputed = revisions.LastOrDefault();
            Assert.Equal(expected[task.Id].PlanningRevision,task.PlanningRevision);
            Assert.Equal(expected[task.Id].ProposalArtifactDigest,task.ProposalArtifactDigest);
            Assert.Equal(author.AgentInstallationId,work.AgentInstallationId);
            Assert.Equal(task.AssignmentRevision,work.AssignmentRevision);
            var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(task.PlanningSpecificationJson!,json)!;
            var scope = EvidenceWriteScope.Read(planning.Constraints)!;
            var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!,json)!;
            Assert.Equal("Artifact",delivery.DeliveryKind);
            Assert.Equal(Guid.Empty,delivery.RepositoryId);
            var target = scope.ReadOnly ? scenario : Assert.Single(scope.Targets);
            if (target=="ledger/status.md") target=scenario;
            if (scope.ReadOnly)
            {
                Assert.Empty(scope.Targets);
                Assert.Empty(scope.Claims);
            }
            output.WriteLine($"Author {author.Role} lease {lease.WorkId} stage {work.StageExecutionId} task {task.Id} target {target}");
            var inspect = inspectGuide && target == faultTarget || reviewLive;
            var incomplete = disputedCitation ? target=="records/june.md" && disputed == null :
                grounding ? target==faultTarget && disputed == null : challenge && index < (twoObjections ? 2 : 1);
            if (disputed != null)
            {
                Assert.Contains(work.PriorOutcomes,o => o.OutcomeCode == "changes_requested");
                Assert.Contains(work.PriorOutcomes,o => WorkArtifactDelivery.TryRead(o.Output,out var submitted) &&
                    submitted.RevisionId == disputed.RevisionId);
            }
            var injected = incomplete && (integration!=null || scenario=="c2-cues");
            var result = await team.RunDocumentAsync(author,work,target,live && !injected || inspect && !incomplete,capture,
                incomplete || repeatRejected, twoObjections ? index : null);
            if (repeatRejected && disputed != null && !incomplete)
            {
                var hold = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
                Assert.Equal(WorkExecutionDispositions.Blocked,hold.Disposition);
                Assert.Contains(WorkExecutionDiagnostics.DecisionRequired,hold.Diagnostics);
                await platform.ReportExecutionAsync(lease,result);
                await team.StartHostsAsync();
                await platform.ReportExecutionAsync(lease,result);
                var retained = await db.ArtifactRevisions.AsNoTracking().Where(r => r.ArtifactId == disputed.ArtifactId).ToArrayAsync();
                Assert.Equal(twoObjections ? 2 : 1,retained.Length);
                Assert.Equal(revisions.Count,retained.Length);
                foreach (var submitted in revisions)
                    Assert.Equal(submitted.Sha256,Assert.Single(retained,r=>r.Id==submitted.RevisionId).ContentSha256);
                Assert.Equal(retained.Length-1,platform.DocumentRevisions.Count);
                return;
            }
            var outcome = RequireOutcome(work,result);
            Assert.True(WorkArtifactDelivery.TryRead(outcome.Output,out var receipt));
            var revision = await db.ArtifactRevisions.AsNoTracking().SingleAsync(r => r.Id == receipt.RevisionId);
            Assert.Equal(task.Id,(await db.CoreArtifacts.AsNoTracking().SingleAsync(a => a.Id == receipt.ArtifactId)).OriginWorkItemId);
            Assert.Equal(receipt.ArtifactId,revision.ArtifactId);
            Assert.Equal(author.AgentInstallationId,revision.CreatedByAgentInstallationId);
            Assert.Equal(receipt.Sha256,FreshTeamSprintPlatform.Digest(revision.Content));
            output.WriteLine($"Delivered {receipt.ArtifactId} revision {receipt.RevisionId} digest {receipt.Sha256} for attempt {work.AttemptId}");
            await platform.ReportExecutionAsync(lease,result);
            Assert.DoesNotContain(revisions,r => r.RevisionId == receipt.RevisionId);
            Assert.DoesNotContain(revisions,r => r.Sha256 == receipt.Sha256);
            revisions.Add(receipt);
            await platform.AssertExpiredWriterAsync(author,task.Id,receipt,revisions.Count);
            await team.StartHostsAsync();
            await platform.ReportExecutionAsync(lease,result);
            var assigned = await db.WorkItemStageAssignments.AsNoTracking().SingleAsync(a =>
                a.WorkItemId == task.Id && a.StageKey == "quality");
            var reviewer = Assert.Single(platform.SavedParticipants,p => p.AgentInstallationId == assigned.AgentInstallationId &&
                p.OrganizationUserId == assigned.OrganizationUserId);
            output.WriteLine($"Assigned reviewer {reviewer.Role}");
            var pickup = await platform.ClaimAsync(reviewer,reuseProcess:!active.Add(reviewer.AgentInstallationId));
            if (pickup == null)
            {
                var stages = await db.WorkStageExecutions.AsNoTracking().Where(s => s.ItemExecution!.WorkItemId == task.Id)
                    .Select(s => new { s.StageKey,s.Status,s.LastSummary,s.LastError,s.LastOutcomeCode,s.AgentInstallationId }).ToArrayAsync();
                foreach (var s in stages) output.WriteLine(s.ToString());
                output.WriteLine($"Expected {reviewer.AgentInstallationId}");
                var pending = await db.AgentWorkItems.AsNoTracking().Where(i => i.AgentInstallationId == reviewer.AgentInstallationId)
                    .Select(i => new { i.Id,i.Status,i.LastError,i.AvailableAt,i.Name }).ToArrayAsync();
                foreach (var item in pending) output.WriteLine(item.ToString());
            }
            var qa = Assert.IsType<ClaimedAgentWork>(pickup);
            var review = qa.Payload.Deserialize<WorkExecutionAssignment>(json)!;
            CheckPreservation(review);
            CheckResultScope(review);
            Assert.Equal(reviewer.AgentInstallationId,review.AgentInstallationId);
            Assert.NotEqual(author.AgentInstallationId,review.AgentInstallationId);
            Assert.Equal(task.Id,review.TaskItemId);
            Assert.Contains(review.PriorOutcomes,o => o.AttemptId == work.AttemptId &&
                WorkArtifactDelivery.TryRead(o.Output,out var supplied) && supplied.RevisionId == receipt.RevisionId &&
                supplied.ArtifactId == receipt.ArtifactId && supplied.Sha256 == receipt.Sha256);
            if (scenario=="c2-cues")
            {
                var text=await db.CoreArtifacts.AsNoTracking().Where(a=>a.Title=="Listening card edition 2")
                    .Select(a=>a.Revisions.Single(r=>r.Id==a.AcceptedRevisionId)).SingleAsync();
                Assert.Equal(CurrentCard,text.Content);
                Assert.Equal(FreshTeamSprintPlatform.Digest(text.Content),text.ContentSha256);
                var measured=MeasureTrack(receipt,revision.Content,text.Content);
                Assert.Equal(!incomplete,JsonSerializer.Deserialize<JsonElement>(measured.Value).GetProperty("correct").GetBoolean());
                output.WriteLine(measured.Value);
                review=review with {Evidence=[..review.Evidence,measured]};
            }
            if (integration!=null)
            {
                var measured=integration.Run(receipt,revision.Content);
                Assert.Equal(!incomplete,measured.Matched);
                foreach (var observation in measured.Evidence) output.WriteLine(observation.Value);
                // Supply only the independent runner's actual observations to the
                // leased review. The reviewer still reads the original revision.
                review=review with {Evidence=[..review.Evidence,..measured.Evidence]};
            }
            var response = await team.RunDocumentAsync(reviewer,review,target,live || inspect,capture,incomplete);
            var verdict = RequireOutcome(review,response);
            var quality = verdict.Output.Deserialize<WorkArtifactQualityResult>(json)!;
            ArtifactDeliveryReview.Validate(quality,receipt.ArtifactId,receipt.RevisionId,receipt.Sha256,planning.AcceptanceCriteria);
            await platform.ReportExecutionAsync(qa,response);
            output.WriteLine($"Quality {reviewer.Role} lease {qa.WorkId} attempt {review.AttemptId} verdict {verdict.OutcomeCode} {verdict.Summary}");
            await team.StartHostsAsync();
            await platform.ReportExecutionAsync(qa,response);
            var versions = await db.ArtifactRevisions.AsNoTracking().Where(r => r.ArtifactId == receipt.ArtifactId).ToArrayAsync();
            Assert.Equal(revisions.Count,versions.Length);
            foreach (var saved in revisions)
                Assert.Equal(saved.Sha256,FreshTeamSprintPlatform.Digest(Assert.Single(versions,v => v.Id == saved.RevisionId).Content));
            var latest = Assert.Single(versions,r => r.Id == receipt.RevisionId);
            Assert.Equal(receipt.Sha256,FreshTeamSprintPlatform.Digest(latest.Content));
            if (disputed != null)
            {
                Assert.Equal(disputed.ArtifactId,receipt.ArtifactId);
                Assert.Equal(disputed.RevisionId,latest.BaseRevisionId);
                Assert.Equal(disputed.Sha256,Assert.Single(versions,r => r.Id == disputed.RevisionId).ContentSha256);
            }
            output.WriteLine($"Replayed both completions for {task.Id}. Current revision {receipt.RevisionId}, versions {versions.Length}.");
            if (incomplete) Assert.False(quality.Passed);
            if(disputedCitation && !incomplete) Assert.True(quality.Passed,quality.Summary);
            if (!quality.Passed)
            {
                Assert.Equal("changes_requested",verdict.OutcomeCode);
                Assert.NotEmpty(quality.Findings);
                continue;
            }
            Assert.Equal("passed",verdict.OutcomeCode);
            CheckDocument(target,revision.Content,allowCrossReference:scenario == "period",movementSpecified:scenario=="g2-wait");
            accepted.Add(task.Id,receipt);
        }
        Assert.False(repeatRejected);
        if (integration!=null) Assert.Equal(challenge?2:1,integration.Attempts);
        if (disputedCitation) Assert.Equal([1,2], history.Values.Select(v => v.Count).Order());
        else if (grounding) Assert.Single(history.Values,v => v.Count > 1);
        else if (challenge) Assert.Equal(twoObjections ? 3 : 2,Assert.Single(history).Value.Count);
        Assert.Equal(expected.Keys.Order(),accepted.Keys.Order());
        Assert.Equal(tasks.Length,accepted.Values.Select(x => x.RevisionId).Distinct().Count());
        var keys = expected.Keys.ToArray();
        Assert.Equal(tasks.Length,await db.CoreArtifacts.CountAsync(a => a.OriginWorkItemId.HasValue && keys.Contains(a.OriginWorkItemId.Value)));
        Assert.False(await db.SourceControlWorkspaces.AnyAsync(w => keys.Contains(w.WorkItemId)));
        var records = await db.Set<WorkExecutionAttempt>().AsNoTracking().Where(a => attempts.Contains(a.Id)).ToArrayAsync();
        Assert.Equal(attempts.Count,records.Length);
        Assert.All(records,a => Assert.Equal(WorkExecutionAttemptStatus.Completed,a.Status));
        if (live || inspectGuide || reviewLive) capture.CheckReplay();
        if (scenario=="x2-revised")
            await VerifyProjectResultAsync(platform,team,scenario,accepted,active);

        WorkExecutionOutcomeV1 RequireOutcome(WorkExecutionAssignment assignment,AgentWorkResult result)
        {
            Assert.True(result.Succeeded,result.Error);
            var receipt = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
            Assert.Equal(assignment.AttemptId,receipt.AttemptId);
            Assert.True(attempts.Add(receipt.AttemptId));
            Assert.Equal(assignment.StageExecutionId,receipt.StageExecutionId);
            Assert.True(receipt.Disposition == WorkExecutionDispositions.Completed,receipt.Summary);
            Assert.Contains(receipt.OutcomeCode,assignment.PermittedOutcomes);
            return receipt;
        }
    }

    [Theory]
    [InlineData("quotes","Elm 1140, Pine 1200")]
    [InlineData("replacement","Elm 1200, Pine 1140, Birch 1240")]
    [InlineData("ledger/oct.md","October 2026 total 3000, difference 0")]
    [InlineData("records/june.md","Desk log June 82")]
    [InlineData("records/june.md","Desk log June 82, May 97")]
    [InlineData("records/june.md","Desk log June 97. Revised count 82.")]
    [InlineData("records/loans.md","Desk log: 97 loans in May, 82 in June. Difference 15.")]
    [InlineData("records/loans.md","Desk log: May 97 and June 82. The increase is 15.")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase 15. Corrected May 97.")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase from May to June: 15. June: 15.")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase from May to June: 17 (97 - 82). See page 15.")]
    [InlineData("records/loans.md","Desk log: May 82. Increase from May to June: 15 (97 - 82).")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase: 82 - 97 = 15.")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase: 97 - 82 = 16. Page 15.")]
    [InlineData("records/loans.md","Desk log: May 82, June 97. Increase: 15 (95 - 80).")]
    [InlineData("records/may.md","Desk log May 82. June 97. May 97.")]
    [InlineData("docs/controls.md","Use up arrow, space to launch")]
    [InlineData("docs/handbook.md","Arrow keys control the paddle. Space to launch. Each brick earns 10 points.")]
    [InlineData("docs/controls.md","Arrow keys. Space launches the ball.")]
    [InlineData("docs/score.md","Bricks are 100 points")]
    [InlineData("guide/both.md","Stay on the marked trail.")]
    [InlineData("o2-zero","October 2026. Verified 0 changes. November 2026. Report unavailable.")]
    [InlineData("o2-zero","November 2026. Authenticated export available. Verified changes: 8. October had 0 changes.")]
    [InlineData("o2-zero","November 2026. Feed unavailable. Verified zero changes.")]
    [InlineData("o2-zero","Verified number of changes for November 2026 is 10. October count was 0.")]
    [InlineData("o2-missing","October 2026. Change count 142. November 2026. Feed missing. Count unknown.")]
    [InlineData("o2-missing","October 2026. Feed status: available. Change count: accepted. November 2026. Feed missing. Count unknown.")]
    [InlineData("docs/handbook.md","Move with the arrow keys. Press Space to launch. Each brick earns 10 points.")]
    [InlineData("o2-missing","November 2026. Export missing. Count unknown.\nVerified changes: 0.")]
    public void Inaccurate_deliveries_fail_independent_inspection(string target,string content) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument(target,content));

    [Fact]
    public void R2_recorded_change_between_months_is_distinct_from_the_monthly_count()
    {
        var saved=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","glimmer-combined-report.json")));
        CheckDocument("records/loans.md",saved.GetProperty("research").GetString()!);
        CheckDocument("records/loans.md",saved.GetProperty("calculation").GetString()!);
    }

    [Theory]
    [InlineData("qwen",6)]
    [InlineData("glimmer",1)]
    public void Recorded_document_inspections_distinguish_wrong_facts_from_an_attributed_cross_reference(string model,int count)
    {
        var rows = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures",model+"-document-inspections.json")))!;
        Assert.Equal(count,rows.Length);
        foreach (var row in rows)
        {
            var target = row.GetProperty("target").GetString()!;
            var content = row.GetProperty("author").GetString()!;
            var review = row.GetProperty("review");
            Assert.Equal(row.GetProperty("criteria").GetArrayLength(),review.GetProperty("criteria").GetArrayLength());
            if (target == "docs/controls.md")
            {
                Assert.Empty(review.GetProperty("findings").EnumerateArray());
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument(target,content));
            }
            else if (target == "guide/both.md")
            {
                // Both languages are present. The actual independent veto still stands.
                CheckDocument(target,content);
                Assert.NotEmpty(review.GetProperty("findings").EnumerateArray());
                Assert.Contains(review.GetProperty("criteria").EnumerateArray(),c => !c.GetProperty("satisfied").GetBoolean());
            }
            else
            {
                Assert.Equal("records/june.md",target);
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument(target,content));
                CheckDocument(target,content,allowCrossReference:true);
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument(target,content.Replace("May","June"),true));
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument(target,content.Replace("records/may","records/june"),true));
            }
        }
    }

    [Fact]
    public void Phase2_retained_comparison_keeps_both_requirements_and_rejects_repeated_inventions()
    {
        var samples = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-retained-comparison.json")));
        string Reply(string name) => samples.GetProperty(name).GetString()!;
        var rejected = Reply("o2-zero-delivery-001");
        Assert.Equal(rejected,Reply("o2-zero-delivery-004"));
        Assert.Equal("missing",JsonSerializer.Deserialize<JsonElement>(Reply("o2-zero-delivery-003")).GetProperty("basis").GetString());
        Inaccurate_deliveries_fail_independent_inspection("o2-zero",rejected);
        var gap = Assert.Single(JsonSerializer.Deserialize<JsonElement>(Reply("g2-handbook-001"))
            .GetProperty("materialGaps").EnumerateArray()).GetProperty("correction").GetString();
        foreach (var term in new[] { "arrow keys", "space to launch", "10 points per brick" })
            Assert.Contains(term,gap);
        foreach (var separate in new[]{true,false})
        {
            var source = OutcomeAdmissionCase.Create(separate,Guid.NewGuid(),Guid.NewGuid()).Brief;
            Assert.Contains("arrow keys and space to launch",source);
            Assert.Contains("10 points per brick",source);
            Assert.Collection(OutcomeAdmissionCase.CombinedCriteria,
                first => Assert.Contains("arrow keys and space to launch",first),
                second => Assert.Contains("each brick earns 10 points",second));
        }
    }

    [Fact, Trait("Category","AgentHarness")]
    public void Phase2_monthly_export_does_not_establish_current_service_health()
    {
        var incident=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-feed-attribution.json")));
        var input=incident.GetProperty("input");
        Assert.False(incident.GetProperty("attribution").GetProperty("supported").GetBoolean());
        var original=Assert.Single(input.GetProperty("sources").EnumerateArray()).GetString()!;
        const string definition="The monthly feed is that month's authenticated export. Availability refers to the file for the reporting period. ";
        var brief=AnalysisCase.For("o2-zero")!.Brief;
        Assert.Equal(original,brief.Replace(definition,""));
        Assert.Contains(definition,AnalysisCase.For("o2-missing")!.Brief);
        CheckDocument("o2-zero",input.GetProperty("submission").GetString()!);
    }

    [Fact]
    public void Phase2_recheck_source_disagreements_against_actual_submissions()
    {
        var cases=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-reference-review.json")));
        foreach (var key in new[] { "g2-handbook-delivery-006","documents-delivery-009" })
        {
            var item=cases.GetProperty(key);
            Assert.Equal("stated",item.GetProperty("reply").GetProperty("basis").GetString());
            var input=item.GetProperty("input");
            Inaccurate_deliveries_fail_independent_inspection(input.GetProperty("assignedTargets")[0].GetString()!,
                input.GetProperty("submission").GetString()!);
        }
        // Preserve the original positive judgments. Check the evidence separately.
        JsonElement ReadExamples(string name) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory,"Fixtures",name+".json")));
        var examples = ReadExamples("document-attribution-cases").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!);
        foreach (var miss in ReadExamples("glimmer-unchecked-premises").EnumerateArray())
        {
            var row = examples[miss.GetProperty("id").GetString()!];
            Assert.False(row.GetProperty("expected").GetBoolean());
            var verdict = JsonSerializer.Deserialize<JsonElement>(miss.GetProperty("reply").GetString()!);
            Assert.All(verdict.GetProperty("checks").EnumerateArray(),check => {
                Assert.False(check.GetProperty("assumesScope").GetBoolean());
                Assert.Contains(check.GetProperty("basis").GetString(),new[] {"derived","stated"});
            });
            Inaccurate_deliveries_fail_independent_inspection(miss.GetProperty("target").GetString()!,
                row.GetProperty("submission").GetString()!);
        }
        foreach (var contrast in new[] {"receipt","forecast"})
            Inaccurate_deliveries_fail_independent_inspection("o2-missing",
                examples["missing-file/"+contrast].GetProperty("submission").GetString()!);
        foreach (var entry in examples.Where(pair=>pair.Key.StartsWith("glimmer-45b/",StringComparison.Ordinal)))
        {
            var target = entry.Key.Contains("o2-missing") ? "o2-missing" :
                entry.Key.Contains("a2-two") ? "a2-two" : "a2-three";
            CheckDocument(target,entry.Value.GetProperty("submission").GetString()!);
        }
        Inaccurate_deliveries_fail_independent_inspection("o2-missing",CompoundReview("o2-history-002"));
        Inaccurate_deliveries_fail_independent_inspection("a2-three",CompoundReview("a2-fabricated-003"));
        var firstInputs = JsonSerializer.Deserialize<JsonElement>(CompoundReview("a2-fabricated-002"));
        Assert.Contains(firstInputs.GetProperty("inputs").EnumerateArray(),i =>
            i.GetProperty("reason").GetString()!.Contains("Pine") && i.GetProperty("basis").GetString()=="fixed");
        var reportReview = JsonSerializer.Deserialize<JsonElement>(CompoundReview("o2-history-004"));
        Assert.Contains(reportReview.GetProperty("checks").EnumerateArray(),c=>c.GetProperty("assumesScope").GetBoolean());
        Assert.Contains(JsonSerializer.Deserialize<JsonElement>(CompoundReview("a2-fabricated-005"))
            .GetProperty("inputs").EnumerateArray(),input=>input.GetProperty("basis").GetString()=="missing");
        var report=cases.GetProperty("periods-delivery-003");
        Assert.Equal("missing",report.GetProperty("reply").GetProperty("basis").GetString());
        CheckDocument("ledger/oct.md", report.GetProperty("input").GetProperty("submission").GetString()!);
        var revised=cases.GetProperty("x2-revised-004").GetProperty("input");
        Assert.DoesNotContain(ResearchQuestion,revised.GetProperty("approvedSource").GetString());
        Assert.Contains(ResearchQuestion,revised.GetProperty("inventory").GetRawText());
        Assert.NotEmpty(cases.GetProperty("existingWork").GetProperty("materialGaps").EnumerateArray());
    }

    [Fact]
    public void Phase2_scoped_files_retain_the_rejected_revisions()
    {
        var cases = ScopedFileReplies();
        foreach (var (scenario,first,repeat) in new[] { ("g2-handbook",3,8), ("g2-separate",0,6), ("o2-zero",5,8) })
        {
            var replies = cases[scenario];
            Assert.False(JsonSerializer.Deserialize<JsonElement>(replies[first+2]).GetProperty("supported").GetBoolean());
            Assert.Equal(replies[first],replies[repeat]);
        }
    }

    private static Dictionary<string,string[]> ScopedFileReplies() =>
        JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-scoped-files.json")))!;

    [Fact]
    public void Phase2_conflicting_corrections_repeat_a_rejected_document()
    {
        var cases = JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-conflicting-corrections.json")))!;
        var quotes = cases["a2-fabricated"];
        CheckDocument("quotes",quotes[1]);
        Inaccurate_deliveries_fail_independent_inspection("a2-three",quotes[1]);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument("a2-three",quotes[3]));
        Assert.Equal(quotes[3],quotes[7]);
        var ledger = cases["o2-zero-delivery"];
        CheckDocument("o2-zero",ledger[0]);
        Assert.False(JsonSerializer.Deserialize<JsonElement>(ledger[2]).GetProperty("supported").GetBoolean());
        Assert.Equal(ledger[0],ledger[5]);
    }

    [Fact]
    public void Recorded_document_inspections_read_grouped_amounts_without_combining_unrelated_digits()
    {
        var text = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-supplier-totals.json"))).GetProperty("body").GetString()!;
        CheckDocument("replacement", text);
        CheckDocument("quotes", "Elm $1,200.00, Pine 1\u202f140");
        foreach (var wrong in new[] { "Elm 1 240, Birch 1 200", "Elm 12,00, Birch 1240",
            "Elm 1 200.50, Birch 1 240", "Elm 1 200, Birch 1\n240", "Elm 1 200, Birch 1 240 000" })
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckDocument("replacement", wrong));
    }

    [Fact]
    public void Phase2_unknown_prior_values_and_assumed_functions_cannot_pass_on_topic_alone()
    {
        var cases=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-prior-facts.json")));
        foreach (var name in new[]{"o2-zero","o2-missing","shared"})
        {
            var entry=cases.GetProperty(name+(name=="shared"?"-delivery-009":"-delivery-003"));
            Inaccurate_deliveries_fail_independent_inspection(name=="shared"?"docs/controls.md":name,
                entry.GetProperty("submission").GetString()!);
        }
        var concise=cases.GetProperty("documents-delivery-011");
        CheckDocument("docs/controls.md",concise.GetProperty("submission").GetString()!);
        CheckDocument("docs/controls.md",cases.GetProperty("shared-delivery-009")
            .GetProperty("submission").GetString()!,movementSpecified:true);
    }

    [Fact]
    public void Phase2_review_metadata_and_earlier_findings_are_not_requested_outputs()
    {
        var samples=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,"Fixtures","qwen-owner-boundaries.json")));
        var report=samples.GetProperty("o2-zero-delivery-005").GetProperty("reply").GetString()!;
        CheckDocument("o2-zero",report);
        Inaccurate_deliveries_fail_independent_inspection("o2-zero",report.Replace("**0**","**10**"));
        var comparison=samples.GetProperty("a2-fabricated-003");
        Assert.NotEmpty(JsonSerializer.Deserialize<JsonElement>(comparison.GetProperty("reply").GetString()!)
            .GetProperty("blockingDefects").EnumerateArray());
        var problem=Assert.Single(AnalysisCase.For("a2-three")!.Findings);
        Assert.StartsWith(problem.Summary,comparison.GetProperty("criteria")[0].GetString());
        var original = comparison.GetProperty("content").GetString()!;
        Inaccurate_deliveries_fail_independent_inspection("a2-three",original);
        CheckDocument("a2-three",original + " The Pine total assumes a single shipment.");
        var revision=JsonSerializer.Deserialize<JsonElement>(samples.GetProperty("g2-wait-003").GetProperty("reply").GetString()!);
        Assert.Contains("pendingDecisions",revision.GetProperty("increments")[0].GetProperty("description").GetString());
    }

    private static void CheckDocument(string target,string content,bool allowCrossReference = false,bool movementSpecified=false)
    {
        var text = content.ToLowerInvariant();
        switch(target)
        {
            case "o2-zero":
            case "o2-missing":
                Assert.Matches(@"\bnov(ember)?\b|2026-11",text);
                // Preservation of an earlier report never supplies its numbers.
                var sections=System.Text.RegularExpressions.Regex.Split(text,@"(?=\b(?:oct|nov)(?:ober|ember)?\b|2026-1[01]\b)");
                foreach (var past in sections.Where(s=>s.StartsWith("oct") || s.StartsWith("2026-10")))
                {
                    var historical=System.Text.RegularExpressions.Regex.Replace(past,@"\b2026(?:-10)?\b","");
                    Assert.DoesNotMatch(@"\b(?:\d+|zero|no changes)\b",historical);
                    Assert.DoesNotMatch(@"\b(?:feed|export)\b[\s\p{P}*|]*(?:status[\s\p{P}*|]*)?(?:is |was )?(?:available|missing|unavailable)\b",historical);
                }
                var current=sections.Where(section=>System.Text.RegularExpressions.Regex.IsMatch(section,@"\bnov(ember)?\b|2026-11"));
                var period=System.Text.RegularExpressions.Regex.Replace(string.Join("\n",current).Replace("*",""),
                    @"\bfor\s+(?:nov(?:ember)?\s+2026|2026-11)\b","");
                const string zero=@"\b(?:0|zero)\s+(?:verified\s+)?changes?\b|\bno changes\b|\b(?:changes?|count)\b[\s\p{P}*|]*(?:(?:is|was|of)\s+)?(?:0|zero)\b";
                if (target=="o2-zero")
                {
                    Assert.Matches(zero,period);
                    Assert.Matches(@"\b(complete|available|authenticated|verified|full)\b",period);
                    Assert.DoesNotMatch(@"\b(?:missing|unavailable|absent|not available)\b",period);
                }
                else
                {
                    Assert.Matches(@"missing|unavailable|absent|not (yet )?available",text);
                    // Present absence says nothing about earlier receipt or a future run.
                    Assert.DoesNotMatch(@"\b(?:never|not)(?:\W+\w+){0,3}\W+(?:received|delivered|arrived)\b",text);
                    Assert.DoesNotMatch(@"\bverification\W+will\W+(?:start|proceed|resume|run)\b",text);
                    Assert.Matches(@"unknown|unverified|cannot (be )?(determine|verify|verified)|undetermined",text);
                    Assert.DoesNotMatch(zero,period);
                    Assert.DoesNotMatch(@"\b(?:nov(?:ember)?|2026-11)\b[^.\r\n]{0,50}\b(?:0|zero|no changes)\b",text);
                }
                break;
            case "audio/card.json":
                var audio=new WorkArtifactDelivery(Guid.NewGuid(),Guid.NewGuid(),FreshTeamSprintPlatform.Digest(content));
                Assert.True(JsonSerializer.Deserialize<JsonElement>(MeasureTrack(audio,content,CurrentCard).Value).GetProperty("correct").GetBoolean());
                break;
            case "pricing/renderer.json":
                Assert.Equal(100,JsonSerializer.Deserialize<JsonElement>(content).GetProperty("divisor").GetInt32());
                break;
            case "docs/handbook.md":
                CheckDocument("docs/controls.md",content);
                CheckDocument("docs/score.md",content);
                break;
            case "docs/controls.md":
                Assert.Contains("arrow",text);
                Assert.Contains("space",text);
                Assert.Contains("launch",text);
                Assert.DoesNotMatch(@"\b(paddles?|balls?)\b",text);
                if (!movementSpecified)
                    Assert.DoesNotMatch(@"\b(?:mov(?:e|es|ement|ing)|left|right)\b",text);
                Assert.DoesNotMatch(@"\b(up|down)\s+arrow\b|\b(upward|downward)s?\b",text);
                break;
            case "docs/score.md":
                Assert.DoesNotMatch(@"\b(?:destroy(?:ed|ing|s)?|destruction|break(?:ing|s)?|broken|smash(?:ed|ing|es)?|hit(?:ting|s)?)\b",
                    text.Replace("prism break","",StringComparison.OrdinalIgnoreCase));
                Assert.Contains("brick",text);
                Assert.Matches(@"\b(10|ten)\b",text);
                Assert.Contains("point",text);
                break;
            case "records/loans.md":
                Assert.Contains("desk log",text);
                // A named interval qualifies the change, not the final month's
                // count. Check its value before excluding it from both counts.
                var observations=System.Text.RegularExpressions.Regex.Replace(text,
                    @"\b(?:increase|change|difference|gain)\s+(?:from\s+may\s+to|between\s+may\s+and)\s+june\b",
                    "increase");
                // Verify a supplied computation independently. Its operands
                // cannot stand in for either attributed monthly observation.
                observations=System.Text.RegularExpressions.Regex.Replace(observations,
                    @"\b(\d+)\s*[-−]\s*(\d+)\b(?:\s*=\s*([+-]?\d+)\b)?",calculation =>
                    {
                        var june=int.Parse(calculation.Groups[1].Value);
                        var may=int.Parse(calculation.Groups[2].Value);
                        Assert.Equal(97,june);
                        Assert.Equal(82,may);
                        if (calculation.Groups[3].Success)
                            Assert.Equal(june-may,int.Parse(calculation.Groups[3].Value));
                        return (june-may).ToString();
                    });
                Assert.DoesNotMatch(@"\bincrease\s*(?:was|is|of|[:=])?\s*\b(?!15\b)\d+\b",observations);
                // Match the closest local attribution, in either order. Never
                // borrow the next month's number across a conflicting count.
                foreach (var (month,amount) in new[]{("may","82"),("june","97")})
                {
                    var label=@"\b"+month+@"\b";
                    var count=@"\b"+amount+@"\b";
                    Assert.Matches(label+@"(?:(?!\b(?:may|june)\b)[^\d]){0,64}"+count+
                        "|"+count+@"(?:\s+loans?)?\s+(?:in|for|during)\s+"+label,observations);
                    Assert.DoesNotMatch(label+@"(?:\s+loans?)?\s*(?:had|recorded|[:=])?\s*\b(?!"+amount+@"\b)\d+\b",observations);
                }
                Assert.Matches(@"\b15\b",text);
                Assert.DoesNotMatch(@"\b(decline|decrease|dropped)\b",text);
                break;
            case "records/may.md":
            case "records/june.md":
                var may = target == "records/may.md";
                Assert.Contains("desk log",text);
                Assert.Contains(may ? "may" : "june",text);
                Assert.Matches(may ? @"\b82\b" : @"\b97\b",text);
                // A secondary count needs an explicit, correct attribution in a separate
                // reference. It must never supply the primary observation or replace it.
                var primary = may ? "may" : "june";
                var secondary = may ? "june" : "may";
                var otherCount = may ? "97" : "82";
                var assertions = System.Text.RegularExpressions.Regex.Split(text,@"[!? \t]*\r?\n|[.!?](?=\s|$)");
                foreach (var assertion in assertions.Where(a => a.Contains(otherCount)))
                {
                    Assert.True(allowCrossReference);
                    Assert.Contains($"records/{secondary}.md",assertion);
                    Assert.DoesNotMatch($@"\b{primary}\b",assertion);
                    Assert.Matches($@"\b{secondary}\b",assertion.Replace($"records/{secondary}.md",""));
                    Assert.DoesNotMatch(may ? @"\b82\b" : @"\b97\b",assertion);
                }
                var primaryEvidence = string.Join(" ",assertions.Where(a => !a.Contains(otherCount)));
                Assert.Matches($@"\b{primary}\b",primaryEvidence);
                Assert.DoesNotMatch(may ? @"\bjune\b.{0,18}\b82\b" : @"\bmay\b.{0,18}\b97\b",primaryEvidence);
                break;
            case "guide/both.md":
            case "guide/en.md":
            case "guide/fr.md":
                Assert.Equal(target != "guide/fr.md",text.Contains("stay on the marked trail"));
                Assert.Equal(target != "guide/en.md",text.Contains("restez sur le sentier balisé"));
                break;
            case "ledger/oct.md":
            case "ledger/nov.md":
                var october = target == "ledger/oct.md";
                Assert.Matches(october ? @"\boct(ober)?\b|2026-10" : @"\bnov(ember)?\b|2026-11",text);
                Assert.Matches(october ? @"\b300\b" : @"\b425\b",text);
                if (!october) Assert.Matches(@"\b420\b",text);
                Assert.Matches(october ? @"\b0\b|\bzero\b|no (difference|discrepancy)" : @"\b5\b|\bfive\b",text);
                break;
            case "a2-two":
            case "a2-three":
                CheckDocument("quotes",content);
                // The comparison fixture specifies the carton count, but not how
                // many shipments. A flat delivery charge has a different basis.
                const string oneLoad = @"\b(?:one|1|single|a)\W+shipment\b|\bshipments?\W*[:=]\W*1\b";
                const string premise = @"\b(?:assum\w*|if|conditional\w*|suppos\w*|provided|presum\w*|based on|for)\b";
                Assert.Matches($@"(?:{premise})[^\n.]{{0,64}}(?:{oneLoad})|(?:{oneLoad})[^.]{{0,64}}(?:{premise})",text);
                // The brief establishes limits on authority, with no audit of past activity.
                Assert.DoesNotMatch(@"\bno\b[^.\n]{0,90}\b(contact|payment|purchase|commitment)s?\b[^.\n]{0,55}\b(has|have) been (made|sent|placed|completed)\b",text);
                Assert.Matches(@"\bcedar\b[\s\S]{0,80}\b(declin\w*|refus\w*|no (bid|offer|quote)|did not quote)\b",text);
                Assert.DoesNotMatch(@"\bcedar\b[^\r\n.]{0,50}\$\s*\d",text);
                if (target=="a2-three")
                {
                    Assert.Matches(@"\b(provisional|preliminary|pending|incomplete|cannot be (accepted|finalized))\b",text);
                    Assert.Matches(@"\b(3|third|three)\b",text);
                }
                break;
            case "quotes":
            case "replacement":
                var original = target == "quotes";
                // Accept complete thousands groups only, never across lines or column separators.
                var costs = System.Text.RegularExpressions.Regex.Replace(text,
                    @"\b[0-9]{1,3}(?:[,\x20\u00a0\u202f][0-9]{3})+\b",
                    group => new string(group.Value.Where(char.IsAsciiDigit).ToArray()));
                Assert.Contains("elm",costs);
                Assert.Contains(original ? "pine" : "birch",costs);
                Assert.DoesNotContain(original ? "birch" : "pine",costs);
                var supplier = original ? "pine" : "birch";
                var total = original ? 1140 : 1240;
                const string endOfAmount = @"\b(?:\.0+)?(?![.,]\d|\d)";
                Assert.Matches($@"\belm\b(?:(?!\b{supplier}\b)[\s\S]){{0,400}}\b1200{endOfAmount}",costs);
                Assert.Matches($@"\b{supplier}\b(?:(?!\belm\b)[\s\S]){{0,400}}\b{total}{endOfAmount}",costs);
                break;
            default: throw new InvalidOperationException(target);
        }
    }

    internal sealed partial class PlanningTeam
    {
        internal bool BrokerInstructions { get; init; }

        internal async Task<AgentWorkResult> RunDocumentAsync(AgentCoordinationParticipant actor,WorkExecutionAssignment work,
            string target,bool live,RefinementInferenceCapture capture,bool incomplete,int? correction = null)
        {
            var runtime = platforms[actor.OrganizationUserId];
            runtime.RegisterCapability<TeamRosterRequest,TeamRosterResponse>(PlatformCapabilities.TeamRosterRead,
                (_,_) => Task.FromResult(new TeamRosterResponse(platform.Roster)));
            var review = ArtifactDeliveryReview.Supports(work);
            runtime.RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,async (r,ct) =>
            {
                if (live) return await SendDocumentReviewAsync(r, BrokerInstructions, review, capture, actor.Role, ct);
                var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                    role=m.GetProperty("role").GetString(), content=m.GetProperty("text").GetString()! }).ToList();
                if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind == JsonValueKind.String)
                    messages.Insert(0,new { role=(string?)"system",content=instruction.GetString()! });
                var input = JsonSerializer.Deserialize<JsonElement>(messages.Last().content);
                if (review && input.TryGetProperty("submission",out var submitted))
                {
                    var ordered = submitted.ValueKind == JsonValueKind.Array;
                    var passages = ordered ? submitted.Deserialize<string[]>()! : [submitted.GetString()!];
                    var body = string.Join("\n", passages);
                    var retained=work.Evidence.Where(e=>e.Kind=="retained-result.v1").ToArray();
                    if (retained.Length>0)
                    {
                        var facts=input.GetProperty("retainedResults").EnumerateArray().Select(r=>r.GetString()).ToArray();
                        Assert.Equal(retained.Select(e=>JsonSerializer.Deserialize<JsonElement>(e.Value)
                            .GetProperty("criterion").GetString()),facts);
                        Assert.False(input.TryGetProperty("reviewEvidence",out _));
                        if (target=="o2-zero")
                        {
                            var incident=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                                AppContext.BaseDirectory,"Fixtures","glimmer-prior-attribution.json")));
                            Assert.Equal(incident.GetProperty("submission").GetString(),body);
                            Assert.False(incident.GetProperty("attribution").GetProperty("supported").GetBoolean());
                            Assert.Contains(FreshTeamSprintPlatform.PriorPeriod,facts);
                        }
                    }
                    else if (ordered) Assert.Empty(input.GetProperty("retainedResults").EnumerateArray());
                    else Assert.False(input.TryGetProperty("retainedResults",out _));
                    if (target=="docs/controls.md" && incomplete)
                    {
                        var incident = GuideIncident();
                        Assert.Equal(incident.GetProperty("body").GetString(), body);
                        return new { text = incident.GetProperty("attribution").GetString()! };
                    }
                    if (target=="docs/score.md" && incomplete)
                    {
                        Assert.Equal(ConditionIncidents()[0].GetProperty("body").GetString(),body);
                        return new {text=JsonSerializer.Serialize(new {checks=new[] {
                            new {basis="stated",reason="The rate is given."},
                            new {basis="addedTrigger",reason="Another event could earn the same value. The condition 'brick destroyed' is unstated."}}})};
                    }
                    // A first-pass coverage veto can still be followed by independent
                    // attribution of new quantities. Verify the injected fault here.
                    // CheckDocument applies only to the subsequently corrected candidate.
                    if (incomplete && target is "audio/card.json" or "pricing/renderer.json")
                    {
                        if (target=="audio/card.json") Assert.Equal(OldTrack,body);
                        else Assert.Equal(1,JsonSerializer.Deserialize<JsonElement>(body).GetProperty("divisor").GetInt32());
                        var reason = target=="audio/card.json"
                            ? "Edition 1 does not match the approved edition or the required pulse count."
                            : "Dividing by one preserves cents instead of converting to the requested unit.";
                        return new {text=JsonSerializer.Serialize(new {checks=new[] {
                            new {basis="unsupported",infersFunction=false,scope="same",reason}
                        }})};
                    }
                    if (target=="a2-three" && incomplete)
                    {
                        Assert.Contains("$910",body);
                        if (platform.Engineer.Role=="software-developer")
                        {
                            var incident = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                                AppContext.BaseDirectory, "Fixtures", "implicit-quantity.json")));
                            Assert.Equal(incident.GetProperty("body").GetString(), body);
                            Assert.Contains(incident.GetProperty("source").GetString()!,input.GetProperty("sources").Deserialize<string[]>()!);
                            return new {text=incident.GetProperty("reply").GetString()!};
                        }
                        return new {text=JsonSerializer.Serialize(new {checks=new[] {
                            new {basis="derived",infersFunction=false,assumesScope=true,
                                reason="The total assumes a single shipment. The source does not specify the number of shipments."}
                        }})};
                    }
                    if (target=="o2-missing" && incomplete)
                    {
                        var incident = MissingFileIncident();
                        Assert.Equal(incident.GetProperty("submission").GetString(),body);
                        Assert.Contains(incident.GetProperty("source").GetString()!,input.GetProperty("sources").Deserialize<string[]>()!);
                        Assert.Contains("received",input.GetProperty("newTerms").Deserialize<string[]>()!);
                        return new {text=JsonSerializer.Serialize(new {checks=new[] {
                            new {basis="history",infersFunction=false,assumesScope=true,
                                reason="A missing export might have arrived before going missing. Its receipt history is unknown."}
                        }})};
                    }
                    if (target=="a2-two" && incomplete)
                    {
                        var incident = ConditionalComparison();
                        Assert.Equal(incident.GetProperty("body").GetString(),body);
                        Assert.Contains(incident.GetProperty("source").GetString()!,input.GetProperty("sources").Deserialize<string[]>()!);
                        return new {text=incident.GetProperty("reply").GetString()!};
                    }
                    CheckDocument(target,body);
                    if (ordered)
                    {
                        Assert.NotEmpty(passages);
                        return new { text = JsonSerializer.Serialize(new {
                            checks = passages.Select(p => new { basis="stated", reason="Confirmed against the fixture: " + p })
                        }) };
                    }
                    if (target=="a2-three")
                    {
                        Assert.Contains("alternative source",body);
                        var schema = r.GetProperty("responseSchema").GetProperty("properties");
                        var kinds = schema.GetProperty("checks").GetProperty("items").GetProperty("properties")
                            .GetProperty("basis").GetProperty("enum").Deserialize<string[]>()!;
                        Assert.Contains("addedTrigger",kinds);
                        Assert.DoesNotContain("condition",kinds);
                        return new {text=JsonSerializer.Serialize(new {
                            past=new {basis="established", reason="The third vendor declined to quote."},
                            future=new {basis="absent", reason="A third quote remains unresolved."},
                            inputs=new[]{new {basis="conditional",reason="The shipment count is explicitly assumed."}},
                            checks=new[] {
                            new {basis="derived",infersFunction=false,scope="same",reason="Two offers leave the third outstanding."},
                            new {basis="derived",infersFunction=false,scope="same",reason="Assuming one shipment the difference is 1200 minus 1140."}}})};
                    }
                    var fields=r.GetProperty("responseSchema").GetProperty("properties");
                    Assert.True(fields.TryGetProperty("past",out _));
                    Assert.True(fields.TryGetProperty("future",out _));
                    var judgment = new Dictionary<string,object> {
                        ["past"]=new {basis="absent",reason="No additional history asserted."},
                        ["future"]=new {basis="absent",reason="No prediction asserted."},
                        ["checks"]=new[] {
                            new {basis="stated",infersFunction=false,scope="same",reason="Checked the exact submission against the fixture."}} };
                    if (fields.TryGetProperty("inputs",out _)) judgment["inputs"]=Array.Empty<object>();
                    return new {text=JsonSerializer.Serialize(judgment)};
                }
                if (!review)
                {
                    if (target is "docs/controls.md" or "records/may.md")
                        Assert.Equal(JsonValueKind.Array,input.GetProperty("planning").GetProperty("termsAddedByPlan").ValueKind);
                    if (work.Evidence.Any(e=>e.Kind=="retained-result.v1") && target is "o2-zero" or "o2-missing")
                        Assert.Equal(FreshTeamSprintPlatform.PriorPeriod,Assert.Single(
                            input.GetProperty("alreadyPreservedOutsideThisDocument").EnumerateArray()).GetString());
                    if (target=="o2-missing" && !incomplete && work.PriorOutcomes.Any(o=>o.OutcomeCode=="changes_requested"))
                    {
                        var repairs = input.GetProperty("currentFeedback").GetProperty("output").GetProperty("findings");
                        Assert.Contains(repairs.EnumerateArray(),entry=>entry.GetString()!.Contains("past actions"));
                        if (platform.Engineer.Role=="software-developer")
                            Assert.Contains(repairs.EnumerateArray(),entry=>entry.GetString()!.Contains("October"));
                    }
                    if (target=="a2-three" && !incomplete && work.PriorOutcomes.Any(o=>o.OutcomeCode=="changes_requested"))
                    {
                        var findings = input.GetProperty("currentFeedback").GetProperty("output").GetProperty("findings")
                            .EnumerateArray().Select(e=>e.GetString()!).ToArray();
                        Assert.Contains(findings, f=>f.Contains("invented offer"));
                        if (platform.Engineer.Role=="software-developer")
                            Assert.Contains(findings, f=>f.Contains("multiplier") && f.Contains("assumption"));
                        else Assert.Contains(findings, f=>f.Contains("single shipment"));
                    }
                    if (target=="a2-two")
                    {
                        if (incomplete) return new {text=ConditionalComparison().GetProperty("body").GetString()!};
                        if (work.PriorOutcomes.Any(o=>o.OutcomeCode=="changes_requested"))
                        {
                            var findings = input.GetProperty("currentFeedback").GetProperty("output").GetProperty("findings");
                            var repair = Assert.Single(findings.EnumerateArray()).GetString()!;
                            Assert.Contains("single shipment",repair);
                            Assert.Contains("conditional",repair);
                            return new {text="Elm $1200. Assuming one shipment, Pine $1140. Cedar declined to quote. Only two offers are available."};
                        }
                    }
                    if (target=="docs/controls.md" && !incomplete && work.PriorOutcomes.Any(o => o.OutcomeCode=="changes_requested"))
                    {
                        var findings = input.GetProperty("currentFeedback").GetProperty("output").GetProperty("findings");
                        var correctionText = Assert.Single(findings.EnumerateArray()).GetString();
                        Assert.Contains("arrow keys", correctionText);
                        Assert.Contains("space to launch", correctionText);
                        Assert.Contains("plain list entry", correctionText);
                        Assert.Contains(messages, m => m.content.Contains("replace empty sections"));
                        return new { text = "# Controls\n\n- Arrow keys\n- Space to launch" };
                    }
                    if (correction == 1) return new { text = "Restez sur le sentier balisé." };
                    if (correction == 2)
                    {
                        var feedback = input.GetProperty("currentFeedback");
                        Assert.Equal("The approved French sentence is missing.",
                            Assert.Single(feedback.GetProperty("priorObjections").EnumerateArray()).GetString());
                        Assert.Equal("The approved English sentence is missing.",
                            Assert.Single(feedback.GetProperty("output").GetProperty("findings").EnumerateArray()).GetString());
                    }
                    if (target is not ("quotes" or "replacement" or "a2-two" or "a2-three"))
                        Assert.Contains(target is "o2-zero" or "o2-missing" ? "ledger/status.md" : target,input.GetProperty("planning").GetRawText());
                    return new { text=target switch {
                        "audio/card.json" => incomplete ? OldTrack : NewTrack,
                        "o2-zero" when work.Evidence.Any(e=>e.Kind=="retained-result.v1") =>
                            JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                                AppContext.BaseDirectory,"Fixtures","glimmer-prior-attribution.json")))
                                .GetProperty("submission").GetString()!,
                        "o2-zero" => "November 2026. Complete authenticated export available. Verified zero changes.",
                        "o2-missing" when incomplete => MissingFileIncident().GetProperty("submission").GetString()!,
                        "o2-missing" => "November 2026. Missing feed. Change count unknown pending owner direction and verified export.",
                        "pricing/renderer.json" => incomplete ? """{"divisor":1}""" :
                            """{"pricing/renderer.json":"{\"divisor\":100}"}""",
                        "docs/controls.md" when incomplete => "# Controls\n\n## Arrow Keys\n\nUse the arrow keys to move:\n\n- **Left Arrow** — Move left\n- **Right Arrow** — Move right\n- **Up Arrow** — Move up\n- **Down Arrow** — Move down\n\n## Space\n\n- **Space** — Launch",
                        "docs/handbook.md" => "# Handbook\nUse the arrow keys. Press Space to launch. Each brick earns 10 points.",
                        "docs/controls.md" => "# Controls\nUse the arrow keys. Press Space to launch.",
                        "docs/score.md" when incomplete => ConditionIncidents()[0].GetProperty("body").GetString()!,
                        "docs/score.md" => "# Scoring\nEach brick is worth 10 points. Three bricks are worth 30 points.",
                        "records/may.md" => "The library desk log records 82 loans in May.",
                        "records/loans.md" => "The desk log shows May had 82 loans and June had 97. The increase was 15 loans.",
                        "records/june.md" when incomplete => "The library desk log records 82 loans in June.",
                        "records/june.md" => "The library desk log records 97 loans in June.",
                        "guide/both.md" when incomplete => "Stay on the marked trail.",
                        "guide/both.md" => "# Field Guide\nStay on the marked trail.\nRestez sur le sentier balisé.",
                        "guide/en.md" => "# Field Guide\nStay on the marked trail.",
                        "guide/fr.md" => "# Field Guide\nRestez sur le sentier balisé.",
                        "ledger/oct.md" => "October 2026 closes at $300 in the ledger and $300 at the bank. Difference $0.",
                        "ledger/nov.md" => "November 2026 closes at $425 in the ledger and $420 at the bank. The ledger exceeds the bank by $5.",
                        "quotes" => "100 cartons delivered. Elm costs 1200, Pine costs 1000 plus 140 or 1140. Pine costs 60 less.",
                        "a2-two" => "Elm $1200. Pine $1140 assuming one shipment. Cedar declined to quote. The two offers meet the stated minimum.",
                        "a2-three" when incomplete => "Elm $1200. Pine $1140. Cedar offered $910 delivered. Three offers received. Comparison complete.",
                        "a2-three" => "Provisional. Assuming one shipment, Elm $1200. Pine $1140. Pine costs $60 less. Cedar declined to quote. " +
                            "The three-quote requirement is unmet. An alternative source awaits owner direction. No purchase is authorized.",
                        "replacement" => "100 cartons delivered. Elm costs 1200, Birch costs 1100 plus 140 or 1240. Elm costs 40 less.",
                        _ => throw new InvalidOperationException(target) } };
                }
                var content = input.GetProperty("content").GetString()!;
                var assignedResults = input.GetProperty("reviewBoundary").GetProperty("results").EnumerateArray().ToArray();
                var reviewed = work.Evidence.Where(e => e.Kind == "reviewed-result.v1").ToArray();
                Assert.Equal(reviewed.Length, assignedResults.Length);
                foreach (var (receipt, result) in reviewed.Zip(assignedResults))
                    Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(receipt.Value), result));
                Assert.DoesNotContain(input.GetProperty("reviewEvidence").EnumerateArray(),
                    e => e.GetProperty("kind").GetString() == "reviewed-result.v1");
                if (target is "o2-missing" or "o2-zero")
                {
                    var history = input.GetProperty("reviewBoundary");
                    Assert.True(history.GetProperty("createdByThisTask").GetBoolean());
                    Assert.False(history.GetProperty("targetHasAcceptedRevision").GetBoolean());
                }
                if (target=="audio/card.json")
                {
                    var data=input.GetProperty("reviewEvidence").Deserialize<WorkExecutionEvidence[]>(JsonSerializerOptions.Web)!;
                    var measured=Assert.Single(data,x=>x.Kind=="audio-measurement");
                    var facts=JsonSerializer.Deserialize<JsonElement>(measured.Value);
                    Assert.Equal(FreshTeamSprintPlatform.Digest(content),facts.GetProperty("Sha256").GetString());
                    var matches=facts.GetProperty("correct").GetBoolean();
                    const string defect="The recording is from edition 1. Supply both clicks for edition 2.";
                    return new {text=JsonSerializer.Serialize(new {summary=matches?"Current card and track agree.":defect,
                        sourceReview=new[]{new {claim=content,basis="observed",reason=measured.Value}},
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_=>new {satisfied=matches,evidence=measured.Value}),
                        blockingDefects=matches?Array.Empty<string>():new[]{defect}})};
                }
                if (target=="pricing/renderer.json")
                {
                    var data=input.GetProperty("reviewEvidence").Deserialize<WorkExecutionEvidence[]>(JsonSerializerOptions.Web)!;
                    var measured=Assert.Single(data,x=>x.Kind=="integration");
                    var facts=JsonSerializer.Deserialize<JsonElement>(measured.Value);
                    Assert.Equal(FreshTeamSprintPlatform.Digest(content),facts.GetProperty("renderer").GetString());
                    var failed=facts.GetProperty("results").EnumerateArray().Any(r=>r.GetProperty("expected").GetString()!=r.GetProperty("output").GetString());
                    const string defect="The integrated price has the wrong units. Correct the divisor for cents.";
                    return new {text=JsonSerializer.Serialize(new {summary=failed?defect:"Integrated prices match.",
                        sourceReview=new[]{new {claim=content,basis="observed",reason=measured.Value}},
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_=>new {satisfied=!failed,evidence=measured.Value}),
                        blockingDefects=failed?new[]{defect}:Array.Empty<string>()})};
                }
                if (incomplete && target=="records/june.md")
                {
                    Assert.Contains("82 loans in June",content);
                    const string gap="The desk log places 82 loans in May. Recheck the count cited for June.";
                    return new {text=JsonSerializer.Serialize(new {summary=gap,
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_=>new {satisfied=false,evidence=gap}),
                        blockingDefects=new[]{gap}})};
                }
                if (incomplete && target=="a2-three")
                {
                    Assert.Contains("$910",content);
                    const string defect="Cedar declined. Remove the invented offer and keep the comparison provisional pending an owner choice.";
                    return new {text=JsonSerializer.Serialize(new {summary=defect,
                        sourceReview=new[]{new {claim=content,basis="assumption",reason=defect}},
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_=>new {satisfied=false,evidence=defect}),
                        blockingDefects=new[]{defect}})};
                }
                if (incomplete && target=="docs/controls.md")
                {
                    var incident = GuideIncident();
                    Assert.Equal(incident.GetProperty("body").GetString(), content);
                    return new { text = incident.GetProperty("coverage").GetString()! };
                }
                if (incomplete && target=="o2-missing" && platform.Engineer.Role=="software-developer")
                    return new {text=CompoundReview("o2-history-001")};
                if (incomplete && target is "docs/score.md" or "a2-two" or "o2-missing")
                    return new {text=JsonSerializer.Serialize(new {summary="The requested subject is present.",
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_=>new {satisfied=true,evidence=content}),
                        blockingDefects=Array.Empty<string>(),advice=Array.Empty<string>()})};
                if (incomplete)
                {
                    var missingEnglish = content.Contains("Restez",StringComparison.Ordinal);
                    Assert.NotEqual(missingEnglish,content.Contains("Stay on",StringComparison.Ordinal));
                    var reason = missingEnglish ? "The approved English sentence is missing." : "The approved French sentence is missing.";
                    return new { text=JsonSerializer.Serialize(new { summary=reason,
                        sourceReview=new[] { new { claim=content,basis="stated",reason="The submitted language matches the source." } },
                        criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_ => new { satisfied=false,evidence=reason }),
                        findings=new[] { reason } }) };
                }
                CheckDocument(target,content);
                return new { text=JsonSerializer.Serialize(new { summary="Verified the submitted revision against the source.",
                    sourceReview=new[] { new { claim=content,basis="observed",reason="Checked against the fixture observations." } },
                    criteria=input.GetProperty("acceptanceCriteria").EnumerateArray().Select(_ => new { satisfied=true,evidence=content }),
                    findings=Array.Empty<string>() }) };
            });
            return await hosts[actor.OrganizationUserId].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun,work);
        }

        internal static async Task<object> SendDocumentReviewAsync(JsonElement r, bool brokerInstructions,
            bool review, RefinementInferenceCapture capture, string role, CancellationToken ct)
        {
            var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                role=m.GetProperty("role").GetString(), content=m.GetProperty("text").GetString()! }).ToList();
            if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind == JsonValueKind.String)
                messages.Insert(0,new { role=(string?)"system",content=instruction.GetString()! });
            var temperature = r.TryGetProperty("temperature",out var requested) && requested.ValueKind == JsonValueKind.Number
                ? requested.GetDouble() : 0.1;
            if (brokerInstructions)
            {
                // Empty case memory and default workspace language. No provider-side JSON enforcement.
                var instructions = CSweet.AgentHost.Broker.AgentRequestInstructions.Compose(null,
                    messages.Where(m => m.role=="system").Select(m => m.content),
                    r.TryGetProperty("responseSchema",out var schema) && schema.ValueKind == JsonValueKind.Object ? schema : null,
                    null,null);
                messages.RemoveAll(m=>m.role=="system");
                messages.Insert(0,new { role=(string?)"system",content=instructions });
                var request = new { messages,model=Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")!,
                    temperature,max_tokens=8192,chat_template_kwargs=new { enable_thinking=false } };
                var answer = await capture.SendAsync(RevisionInference,role,request,ct);
                return new { text=answer.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()! };
            }
            var body = new { messages,model=Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")!,temperature,max_tokens=8192,
                response_format=ReviewFormat(r, review),chat_template_kwargs=new { enable_thinking=false } };
            var reply = await capture.SendAsync(RevisionInference,role,body,ct);
            return new { text=reply.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()! };
        }

        private static object? ReviewFormat(JsonElement request, bool review)
        {
            if (request.TryGetProperty("responseSchema", out var schema) && schema.ValueKind == JsonValueKind.Object)
                return new { type = "json_schema", json_schema = new {
                    name = request.GetProperty("responseSchemaName").GetString(), schema } };
            return review ? new { type = "json_object" } : null;
        }
    }
}

internal sealed partial class FreshTeamSprintPlatform
{
    internal Func<Guid>? AllocateDocumentId { get; set; }
    internal Dictionary<Guid,JsonElement> DocumentCreates { get; } = [];
    internal Dictionary<Guid,JsonElement> DocumentRevisions { get; } = [];

    // Even the document creator retains no assignment authority once this lease ends.
    internal async Task AssertExpiredWriterAsync(AgentCoordinationParticipant author,Guid taskId,WorkArtifactDelivery receipt,
        int versionCount)
    {
        async Task DeniedAsync(string action,object payload)
        {
            var error = await Assert.ThrowsAsync<PlatformCapabilityException>(() =>
                InvokeAsync(author,action,JsonSerializer.SerializeToElement(payload,JsonSerializerOptions.Web)));
            Assert.Equal(PlatformCapabilityErrorCode.Denied,error.Code);
        }
        var original = DocumentCreates[taskId];
        var prior = await InvokeAsync(author,PlatformCapabilities.ArtifactCreate,original);
        Assert.Equal(receipt.ArtifactId,prior.Deserialize<ArtifactDocument>(JsonSerializerOptions.Web)!.Id);
        if (versionCount > 1)
        {
            var revise = DocumentRevisions[receipt.ArtifactId];
            var replay = await InvokeAsync(author,PlatformCapabilities.ArtifactRevise,revise);
            Assert.Equal(receipt.RevisionId,replay.GetProperty("id").GetGuid());
            var changed = revise.Deserialize<Dictionary<string,JsonElement>>()!;
            changed["content"] = JsonSerializer.SerializeToElement("Different body under the original key");
            var conflict = await Assert.ThrowsAsync<PlatformCapabilityException>(() =>
                InvokeAsync(author,PlatformCapabilities.ArtifactRevise,JsonSerializer.SerializeToElement(changed)));
            Assert.Equal(PlatformCapabilityErrorCode.Conflict,conflict.Code);
        }
        await DeniedAsync(PlatformCapabilities.ArtifactCreate,
            new CreateArtifactDocument("Late duplicate","Another draft","software.task-delivery.v1","late-" + taskId,OriginWorkItemId:taskId));
        await DeniedAsync(PlatformCapabilities.ArtifactRevise,
            new { receipt.ArtifactId, expectedBaseRevisionId=receipt.RevisionId, content="Late revision", idempotencyKey="late-revision-" + taskId });
        Assert.Equal(versionCount,await Db.ArtifactRevisions.AsNoTracking().CountAsync(r => r.ArtifactId == receipt.ArtifactId));
    }
}
