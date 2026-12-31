using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    // Retained, independently authored work is the fixture boundary. All review and closure effects
    // after this point go through the normal delivery, inbox and completion contracts.
    public async Task<Guid> RetainDeliveryAsync(string content,bool submitted=false)
    {
        var ticket = Guid.NewGuid();
        var doc = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var sha = Digest(content);
        var done = await Db.WorkBoardColumns.FirstAsync(x => x.BoardId == Board && x.Category == WorkBoardColumnCategory.Done);
        Db.CoreWorkTasks.Add(new() { Id = ticket, BoardColumnId = done.Id, BoardId = Board, OrganizationId = Organization,
            Title = "Delivered reference", Status = WorkTaskStatus.Completed, PlanningRevision = 1,
            IsExecutable = false, TypeKey = WorkItemTypeKeys.WorkflowTicketV1, Identifier = "ARC-" + (1+await Db.CoreWorkTasks.CountAsync()), AssignedEmployeeId = Engineer.OrganizationUserId });
        Db.CoreArtifacts.Add(new() { Id = doc, OrganizationId = Organization, WorkstreamId = Project,
            Title = "Review evidence", OriginWorkItemId = ticket, CreatedByOrganizationUserId = Engineer.OrganizationUserId,
            TeamId = Team, AcceptedRevisionId = submitted ? null : revision, SubmittedRevisionId = submitted ? revision : null,
            LatestRevisionId = revision, DocumentStatus = submitted ? ArtifactDocumentStatus.InReview : ArtifactDocumentStatus.Approved });
        Db.ArtifactRevisions.Add(new() { Id = revision, OrganizationId = Organization, ArtifactId = doc,
            Content = content, Number = 1, ContentSha256 = sha, Status = submitted ? ArtifactRevisionStatus.Submitted : ArtifactRevisionStatus.Accepted,
            CreatedByOrganizationUserId = Engineer.OrganizationUserId });
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "development",
            Status = WorkStageExecutionStatus.Completed, OrganizationUserId = Engineer.OrganizationUserId };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Status = WorkExecutionAttemptStatus.Completed };
        attempt.ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(stage.Id, attempt.Id, "completed", "artifact-delivered",
            "Retained exact document", JsonSerializer.SerializeToElement(new WorkArtifactDelivery(doc, revision, sha)), [], []), JsonSerializerOptions.Web);
        stage.Attempts.Add(attempt);
        var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = ticket, Status = WorkItemExecutionStatus.Completed };
        item.Stages.Add(stage);
        Db.WorkItemExecutions.Add(item);
        foreach (var peer in new[] { Quality, Victor })
            Grant(peer.AgentInstallationId, "artifact.read", GrantScopeKind.Artifact, doc);
        await Db.SaveChangesAsync();
        return ticket;
    }

    public WorkstreamDeliveryCompletionService Completion() => new(Db, clock, RecoveryService);
}

public sealed partial class FreshTeamSprintJourneyTests
{
    private const string ScoreRule = "Write a scoring reference that states that each destroyed brick earns exactly 10 points.";
    private const string LifeRule = "The scoring reference must state that losing a life preserves the current score.";

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task P8_final_review_binds_the_full_request_after_restart(bool correct, bool substitute) =>
        VerifyFinalAsync(false, correct, substitute);

    [Fact, Trait("Category","AgentHarness")]
    public Task P8_managed_acceptance_uses_the_same_proof_as_direct_completion() =>
        VerifyFinalAsync(false, true, true, managed: true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P8_QA_checks_the_delivered_rules_before_closure() => VerifyFinalAsync(true, true, false);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P8_QA_returns_the_wrong_score_rule() => VerifyFinalAsync(true, false, false);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P8_independent_peer_checks_the_same_delivery() => VerifyFinalAsync(true, true, true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public async Task Live_P8_QA_checks_deployment_readback()
    {
        var path = Environment.GetEnvironmentVariable("CSWEET_DEPLOYMENT_REPORT") ??
            throw new InvalidOperationException("Run the isolated deployment exercise first.");
        var bundle = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path));
        Assert.True(bundle.GetProperty("cleanup").GetBoolean());
        var receipt = bundle.GetProperty("receipts").EnumerateArray().Single(x => x.GetProperty("operation").GetString()=="recovery");
        var seen = bundle.GetProperty("observations").GetProperty("recovered");
        var observed = new { servingImage = seen.GetProperty("image").GetString(), ready = seen.GetProperty("ready"),
            privateExportStatusWithoutCredentials = seen.GetProperty("denied"), unfilteredCount = seen.GetProperty("priorCount"),
            inclusiveExportRows = seen.GetProperty("rows") };
        Assert.Equal(receipt.GetProperty("image").GetString(), observed.servingImage);
        Assert.True(observed.ready.GetBoolean());
        Assert.Equal(403, observed.privateExportStatusWithoutCredentials.GetInt32());
        Assert.Equal(5, observed.unfilteredCount.GetInt32());
        Assert.Equal(new[] { "start", "inside", "end" }, observed.inclusiveExportRows.EnumerateArray().Select(row => row.GetString()));
        var inspection = seen.GetProperty("inspection");
        var requests = seen.GetProperty("requests").EnumerateArray().ToArray();
        Assert.Equal(receipt.GetProperty("provider").GetString(), inspection.GetProperty("provider").GetString());
        Assert.Equal(observed.servingImage, inspection.GetProperty("value").GetString());
        Assert.Equal(new[] { 200,403,200,200 }, requests.Select(r => r.GetProperty("status").GetInt32()));
        Assert.Equal(new[] { true,false,true,true }, requests.Select(r => r.GetProperty("authenticated").GetBoolean()));
        Assert.Equal(requests[1].GetProperty("path").GetString(), requests[3].GetProperty("path").GetString());
        Assert.True(JsonElement.DeepEquals(observed.inclusiveExportRows, requests[3].GetProperty("body")),
            "The ordered export rows must equal the independent HTTP response.");
        await VerifyFinalAsync(true, true, false, "The running export service must serve the exact approved recovery image.",
            "The inclusive export must return only start, inside and end in that order, deny anonymous access with HTTP 403 and retain the original count of five.",
            JsonSerializer.Serialize(new { target = bundle.GetProperty("target"), recoveryReceipt = receipt,
                approvedImage = receipt.GetProperty("image"), independentProviderInspection = inspection, requests }),
            evidenceBasis: "The supplied document contains a provider operation receipt and a separate read-only observer's image inspection and HTTP transcript for that provider. Compare their identities and the results against the required behavior. The deliverable under review is the operational verification record for this deployment.");
    }

    private async Task VerifyFinalAsync(bool live, bool correct, bool substitute, string goal = ScoreRule, string criterion = LifeRule, string? document = null, bool managed = false, string? evidenceBasis = null)
    {
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(goal);
        var db = platform.Db;
        var project = await db.Workstreams.SingleAsync();
        project.SuccessCriteriaJson = JsonSerializer.Serialize(new[] { criterion });
        var ticket = await platform.RetainDeliveryAsync(document ?? "Scoring reference\nEach destroyed brick earns exactly 10 points. " +
            (correct ? "Losing a life preserves the current score." : "Losing a life resets the score to zero."));
        var team = new PlanningTeam(platform, new FirstSprintModel(false) { Pitch = goal }, includeQuality: true);
        var worker = substitute ? platform.Victor : platform.Quality;
        var source = new WorkApprovedSource(platform.PitchId, platform.RevisionId, FreshTeamSprintPlatform.Digest(goal));
        var step = substitute ? "technical-review" : "quality";
        var spec = new FinalProductSpecification(project.Id, platform.Board, platform.Gabriel.OrganizationUserId,
            source.Digest, new([goal], [goal], evidenceBasis == null ? null : [evidenceBasis]) { DeliveryKind = "Artifact" }, [ticket], [],
            [new(step, substitute ? "review" : "quality", new(step, "AgentInstallation", worker.OrganizationUserId, worker.AgentInstallationId))])
            { CompletionSource = source };
        var board = await team.ManagerContext().Platform.Work.ReadBoardAsync(platform.Board,default);
        Assert.Equal(platform.Gabriel.OrganizationUserId,board.Board.ManagerOrganizationUserId);
        Assert.Equal(project.Id,board.Board.WorkstreamId);
        Assert.Equal("Completed",Assert.Single(board.Items).Status);
        var final = await FinalProductDelivery.PrepareAsync(spec, team.ManagerContext(), default);
        var scope = Assert.Single(final.Scopes);
        Assert.Contains(criterion, scope.Planning.AcceptanceCriteria);
        Assert.Equal(2, scope.Planning.AcceptanceCriteria.Count);
        var service = platform.RecoveryService;
        await service.PulseAsync();
        var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(db, worker, platform.Organization,
            team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
        var lease = await platform.ClaimAsync(worker, useModelRuntime: live);
        Assert.True(lease != null, string.Join(" ", (await db.WorkDeliveryExecutions.ToListAsync()).Select(e=>e.Status+" "+e.BlockedReason)));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(final.Id, assignment.DeliveryPlanId);
        Assert.Single(assignment.Candidate!.Documents);
        AgentWorkResult result;
        using (CSweet.UnitTests.LeasedInferenceScope.Enter(lease))
            result = await team.CheckFinalAsync(assignment, endpoint, correct, substitute);
        Assert.True(result.Succeeded, result.Error);
        if (live) Assert.True(await db.AgentRunLogs.AsNoTracking().AnyAsync(x => x.AgentWorkItemId == lease.WorkId && x.WorkstreamId == platform.Project));
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Assert.True(outcome.Disposition == WorkExecutionDispositions.Completed, outcome.Summary);
        var report = outcome.Output.Deserialize<WorkDeliveryReviewResult>(JsonSerializerOptions.Web)!;
        Assert.True(report.Approved == correct, report.Summary);
        Assert.Equal(assignment.Candidate.Digest, report.CandidateDigest);
        await platform.ReportExecutionAsync(lease, result);
        await service.PulseAsync();
        await team.StartHostsAsync();
        var command = new CompleteWorkstreamDeliveryRequest(project.Id, project.Revision,
            new(final.Id, final.ScopeRevision, source), $"finish:{final.Id:N}");
        async Task<MutationResponse> Complete() => await platform.Completion().CompleteAsync(platform.Organization,
            platform.Gabriel.OrganizationUserId, command, default);
        if (!correct)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Complete);
            Assert.NotEqual(WorkstreamStatus.Completed, project.Status);
            Assert.True(await db.Set<WorkDeliveryFinding>().AnyAsync(f => f.PlanId == final.Id && f.Status == "Open"));
            Assert.Empty(await db.WorkOutcomeRecords.Where(r => r.Key == WorkOutcomeService.AcceptanceKey).ToListAsync());
            return;
        }
        if (managed)
        {
            var changes = JsonSerializer.SerializeToElement(new { deliveryCompletion = command.Evidence }, JsonSerializerOptions.Web);
            var request = new WorkstreamChangeProposalRequest(project.Id, project.Revision, "Accept reviewed delivery",
                changes, "Independent verification is complete", "approve-delivery");
            var proposal = new ActionProposal { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                ActionType = "workstream.change.v1", Status = ProposalStatus.Approved,
                PayloadJson = JsonSerializer.Serialize(new { profileDefinitionDigest = project.ProfileDefinitionDigest, payload = request }, JsonSerializerOptions.Web) };
            var actor = await db.CoreOrganizationUsers.SingleAsync(u => u.Id == platform.Gabriel.OrganizationUserId);
            var executor = new CSweet.Infrastructure.Core.WorkstreamManagedActionExecutor(db, TimeProvider.System, service);
            var mixed = request with { Changes = JsonSerializer.SerializeToElement(
                new { outcome = "Ignore the original scope", deliveryCompletion = command.Evidence }, JsonSerializerOptions.Web) };
            var rejected = new ActionProposal { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                ActionType = proposal.ActionType, Status = proposal.Status,
                PayloadJson = JsonSerializer.Serialize(new { profileDefinitionDigest = project.ProfileDefinitionDigest, payload = mixed }, JsonSerializerOptions.Web) };
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(rejected, actor));
            Assert.False(db.ChangeTracker.HasChanges());
            await executor.ExecuteAsync(proposal, actor);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(Complete);
        }
        else
        {
            Assert.True((await Complete()).Applied);
            db.ChangeTracker.Clear();
            Assert.True((await Complete()).Applied);
        }
        Assert.Equal(WorkstreamStatus.Completed, (await db.Workstreams.SingleAsync()).Status);
        var receipt = Assert.Single(await db.WorkOutcomeRecords.Where(r => r.Key == WorkOutcomeService.AcceptanceKey).ToListAsync());
        var accepted = JsonSerializer.Deserialize<DeliveryAcceptance>(receipt.DataJson, JsonSerializerOptions.Web)!;
        Assert.Equal(2, accepted.Outcomes.Length);
        Assert.All(accepted.Outcomes, row => {
            var evidence = Assert.Single(row.Evidence);
            Assert.Equal(worker.OrganizationUserId, evidence.ReviewerId);
            Assert.Equal(assignment.AttemptId, evidence.AttemptId);
            Assert.Equal(assignment.Candidate.Digest, evidence.CandidateDigest);
        });
        var outcomes = await new WorkOutcomeService(db, TimeProvider.System, service)
            .ReadAsync(await db.Workstreams.SingleAsync(), new(project.Id), true, default);
        Assert.All(outcomes.Outcomes, x => Assert.Equal("Verified", x.Status));
        if (managed)
            Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.DataJson.Contains("deliveryCompletion")).ToListAsync());
        else
        {
            Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.IdempotencyKey.StartsWith("delivery-completed:")).ToListAsync());
            Assert.Single(await db.WorkDeliveryMutationReceipts.Where(x => x.Operation == "project-completion").ToListAsync());
        }
        Assert.Single(await db.WorkItemExecutions.Where(x => x.WorkItemId == ticket).ToListAsync());
        Assert.Empty(await db.WorkSprints.ToListAsync());
        Assert.Null(await platform.ClaimAsync(worker));
    }

    internal sealed partial class PlanningTeam
    {
        public AgentRuntimeContext ManagerContext() => platforms[platform.Gabriel.OrganizationUserId].CreateContext();

        public async Task<AgentWorkResult> CheckFinalAsync(WorkExecutionAssignment assignment, CheckpointModelEndpoint? endpoint, bool correct, bool substitute)
        {
            var worker = substitute ? platform.Victor : platform.Quality;
            var id = worker.OrganizationUserId;
            platforms[id].RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
                WorkDeliveryCapabilities.Evidence, (r, ct) => platform.RecoveryService.ReadEvidenceAsync(platform.Organization, id, r, ct));
            var calls = 0;
            SetModel(worker, endpoint?.Model ?? "fixture", async (input, ct) =>
            {
                calls++;
                if (endpoint == null)
                {
                    var response = new WorkDeliveryReviewResult(assignment.Candidate!.Digest, correct, "Read the scoring reference.",
                        [new(ScoreRule, true, "Destroying a brick gives ten points."),
                        new(LifeRule, correct, correct ? "The score is preserved." : "The document says the score resets.")],
                        correct ? [] : ["Correct the rule about keeping the score when losing a life."]);
                    return new { text = JsonSerializer.Serialize(response, JsonSerializerOptions.Web) };
                }
                var text = await endpoint.GenerateTextAsync(input, ct);
                return new { text };
            });
            await StartHostsAsync();
            var verdict = await hosts[id].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(calls > 0, verdict.Error ?? verdict.Value?.ToString());
            return verdict;
        }
    }
}
