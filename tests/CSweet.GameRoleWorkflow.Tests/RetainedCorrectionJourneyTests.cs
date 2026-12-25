extern alias Producer;
extern alias Quality;

using System.IO.Compression;
using CSweet.Agent.Testing;
using ComputeApi = CSweet.Agent.SDK.Compute;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Q = Quality::CSweet.Agent.QA.VideoGame;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("resume")]
    [InlineData("revoked")]
    [InlineData("hold")]
    [InlineData("unavailable")]
    [InlineData("revoked-during-lease")]
    [InlineData("prior-commit")]
    [InlineData("missing-digest")]
    [InlineData("missing-outputs")]
    [InlineData("audit-gap")]
    [InlineData("missed-finalization")]
    public Task Retained_correction_reaches_independent_QA_once_after_restart(string scenario) =>
        ReplayCorrectionAsync(scenario, false);

    private sealed class RetainedCheckoutLiveFactAttribute : FactAttribute
    {
        public RetainedCheckoutLiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODE") != "live" ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_RETAINED_CASE")))
                Skip = "Select live inference and a local retained candidate capture.";
        }
    }

    [RetainedCheckoutLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_retained_correction_reaches_independent_QA() => ReplayCorrectionAsync("resume", true);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("clarify-hold")]
    [InlineData("clarify-edited")]
    [InlineData("clarify-publication")]
    [InlineData("clarify-drift")]
    [InlineData("clarify-stack-gap")]
    [InlineData("clarify-setup-audit")]
    [InlineData("clarify-history-audit")]
    [InlineData("clarify-release-audit")]
    [InlineData("clarify-receipt")]
    public Task Clarified_release_rejects_unverified_input(string scenario) => ReplayCorrectionAsync(scenario, false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Clarified_release_reaches_acceptance() => ReplayCorrectionAsync("clarify", false);

    [RetainedCheckoutLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_clarified_release_reaches_acceptance() => ReplayCorrectionAsync("clarify", true);

    private async Task ReplayCorrectionAsync(string scenario, bool live)
    {
        var clarified = scenario.StartsWith("clarify", StringComparison.Ordinal);
        var folder = live ? Environment.GetEnvironmentVariable("CSWEET_RETAINED_CASE")! :
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "RetainedCorrection");
        using var material = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, clarified && live ? "input29.json" : "input26.json")));
        var seed = material.RootElement;
        var paired = scenario.StartsWith("clarify-saved", StringComparison.Ordinal);
        JsonElement? held = paired && live ? JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "held29.json"))) : null;
        JsonElement? earlier = paired ? live ? JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "input26.json"))) :
            PreviousFixture(seed) : null;
        var candidate = seed.GetProperty("candidate").Deserialize<WorkDeliveryCandidate>(JsonSerializerOptions.Web)!;
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch, candidate.Repositories.Single().RepositoryId);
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
        var team = new PlanningTeam(platform, model, handoff, recovery with { Status = PersonalTodoStatuses.Running }, director.OrganizationUserId, includeQuality: true);
        var producer = team.ConnectPlanningDecisions();
        var run = await platform.Db.WorkSprintExecutions.Include(x => x.Items).SingleAsync();
        var item = Assert.Single(run.Items);
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == item.WorkItemId);
        var now = DateTimeOffset.UtcNow;
        using var input = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"incident.json")));
        var capture=input.RootElement;
        string Text(string key) => capture.GetProperty(key).GetString()!;
        Guid? previous = clarified ? held?.GetProperty("records")[0].GetProperty("WorkItemId").GetGuid() ?? Guid.NewGuid() : null;
        var verdict = previous.HasValue ? platform.SeedRejectedRepair(seed, ticket, run, item, previous.Value, live, earlier, held) : capture.GetProperty("verdict").Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        var message = verdict.Summary;
        ticket.AssignmentRevision = clarified ? 2 : 1;
        ticket.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        ticket.BlockReason = item.BlockedReason = message;
        item.CurrentStageKey = "specialist-execution";
        item.Status = WorkItemExecutionStatus.Blocked;
        item.Traversal = clarified ? 1 : 0;
        var stage = new WorkStageExecution { Id = verdict.StageExecutionId, ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
            StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Blocked,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = platform.Engineer.AgentInstallationId,
            OrganizationUserId = platform.Engineer.OrganizationUserId, LastOutcomeCode = "blocked", LastError = message, LastSummary = message,
            CreatedAt = now, UpdatedAt = now };
        stage.Attempts.Add(new() { Id = verdict.AttemptId, StageExecutionId = stage.Id, Attempt = 1, CreatedAt = now,
            CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "retained-attempt",
            ResultJson = JsonSerializer.Serialize(verdict, JsonSerializerOptions.Web) });
        platform.Db.WorkStageExecutions.Add(stage);
        await platform.Db.SaveChangesAsync();
        using var verification = live && !clarified ? JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "record.json"))) : null;
        await platform.PrepareCorrectionAsync(seed, ticket, run, scenario == "revoked", live && clarified ? seed.GetProperty("inventory").GetString() : verification?.RootElement.GetProperty("inventory").GetString(), previous, earlier, held);
        var receipt = await RetainedCorrection.ReadAsync(platform.Db, ticket, default);
        Assert.Equal(scenario == "revoked", receipt == null);
        if (verification != null)
        {
            Assert.Equal(verification.RootElement.GetProperty("report").GetString(), receipt!.Report);
            Assert.Equal(verification.RootElement.GetProperty("inventory").GetString(), receipt.Inventory);
        }
        Assert.Equal(scenario == "revoked" ? 0 : paired ? 2 : 1, await platform.Db.WorkItemComments.CountAsync(c => c.Kind == RetainedCorrection.Kind));
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
        DecisionRecord request;
        if (clarified)
        {
            if (live) Assert.Equal(seed.GetProperty("report").GetString(), receipt!.Report);
            await team.ConfigureReplayAsync(recovery with { Id = Guid.NewGuid(), CorrelationId = null,
                Status = PersonalTodoStatuses.Blocked, WorkContext = new(platform.Project, platform.Team, platform.Board, WorkItemId: ticket.Id) },
                live, scenario, seed);
            if (held is { } saved)
                await team.RestoreDirectionAsync(saved, director.OrganizationUserId, brief.Document, brief.Revision, digest, ticket.Id, verdict);
            else
            {
                await team.StartHostsAsync();
                await team.DeliverStoppedAsync(wake);
                var decisions = await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project));
                Assert.True(decisions.Count == 1, team.ReplayDiagnostics);
                request = decisions.Single();
                var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, director, platform.Organization,
                    team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
                await AnswerPlanningDecisionAsync(platform, director, model, request, scenario == "clarify-hold" ? "choice-1" : "choice-0",
                    "Verify the approved inventory with the technical owner and independently test the retained source. Preserve every criterion.",
                    live: endpoint, provider: team.ProviderId);
            }
            var resolved = (await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project))).Single();
            if (paired) await team.RestoreHoldAsync(held, resolved, ticket.Id, verdict, candidate, brief.Document, brief.Revision, digest);
            if (live) Console.WriteLine($"Director {resolved.SelectedOptionId} {resolved.Rationale}");
        }
        else
        {
            request = await producer.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
                Text("summary"), "work-planning", capture.GetProperty("options").Deserialize<DecisionOption[]>(JsonSerializerOptions.Web)!,
                Text("recommended"), [new("artifact", brief.Document, brief.Revision, digest, "video-game.production-plan.v1", "Accepted")],
                null, message, null, "review-retained", JsonSerializer.SerializeToElement(new { contract = RequirementDecisions.Contract,
                    facts = new { boardId = platform.Board, workItemId = item.WorkItemId, stageId = stage.Id, latestOutcome = verdict,
                        lastError = message, lastOutcomeCode = verdict.OutcomeCode } }, JsonSerializerOptions.Web)));
            await AnswerPlanningDecisionAsync(platform, director, model, request, Text("selected"), Text("direction"));
            var recorded = Assert.Single(await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project)), d => d.Id == request.Id);
            Assert.Equal(Text("selected"), recorded.SelectedOptionId);
            await team.StartHostsAsync();
            var tracker = recovery with { Id = Guid.NewGuid(), CorrelationId = null, Status = PersonalTodoStatuses.Blocked,
                BlockReason = "Repeated issue: I couldn't finish this ticket. This Producer personal commitment has no supported authoritative correlation.",
                Title = Text("cardTitle"), Description = Text("cardDescription"),
                WorkContext = new(platform.Project, platform.Team, platform.Board, DecisionId: request.Id, WorkItemId: ticket.Id) };
            await team.ConfigureReplayAsync(tracker, live, scenario, seed);
        }
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);

        if (scenario is "hold" or "revoked" or "clarify-hold")
        {
            Assert.Equal(0, team.CoordinationSessionsTo(platform.Victor));
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            return;
        }
        Assert.True(team.CoordinationSessionsTo(platform.Victor) == (paired ? 2 : 1), team.ReplayDiagnostics);
        await team.StartHostsAsync();
        await team.AnswerReviewAsync(platform.Victor);
        await team.FinalizePeerReportAsync(missed: scenario is "missed-finalization" or "clarify-saved-missed");
        if (scenario == "clarify-saved-hold")
        {
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(wake);
            Assert.True(team.Reconsidered);
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            Assert.Equal(2,team.CoordinationSessionsTo(platform.Victor));
            return;
        }
        Assert.Equal(scenario is "unavailable" or "missed-finalization" or "clarify-saved-missed" ? 0 : 1, await platform.Db.WorkOrchestrationEvents
            .CountAsync(e => e.EventType == RetainedCorrection.Event && e.ItemExecutionId == item.Id));
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);
        if (scenario == "unavailable")
        {
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            return;
        }
        if (live) platform.AdvanceToReviewRetry(DateTimeOffset.UtcNow);
        var lease = await platform.ClaimAsync(platform.Quality, useModelRuntime: live);
        Assert.True(lease != null, team.ReplayDiagnostics + " " + string.Join(" | ", await platform.Db.WorkStageExecutions.Select(x => x.LastError).ToArrayAsync()));
        var work = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal((ticket.Id, candidate.Digest, platform.Quality.AgentInstallationId), (work.TaskItemId, work.Candidate!.Digest, work.AgentInstallationId));
        Assert.Equal("quality", work.StageKey);
        if (paired)
        {
            Assert.True(team.Reconsidered);
            Assert.Single(work.Evidence, e => e.Kind == EarlierCheckout.Kind);
            Assert.DoesNotContain(work.Evidence, e => e.Kind == "correction.prior-verification.v1");
        }
        else if (clarified) Assert.Single(work.Evidence, e => e.Kind == "correction.prior-verification.v1");
        var read = new ReadWorkDeliveryEvidenceRequest(work.DeliveryPlanId!.Value, work.ExecutionId, platform.Repository);
        var service = platform.RecoveryService;
        var reviewer = platform.Quality.OrganizationUserId;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ReadEvidenceAsync(platform.Organization, platform.Engineer.OrganizationUserId, read));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ReadEvidenceAsync(platform.Organization, reviewer, read with { RepositoryId = Guid.NewGuid() }));
        var extraRead = read with { ExecutionId = work.StageExecutionId };
        if (paired)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.ReadEvidenceAsync(platform.Organization, platform.Engineer.OrganizationUserId, extraRead));
            var prior = (await service.ReadEvidenceAsync(platform.Organization, reviewer, extraRead));
            Assert.Equal(earlier!.Value.GetProperty("archive").GetBytesFromBase64(), prior.Archive);
            Assert.Equal(earlier.Value.GetProperty("candidate").GetProperty("digest").GetString(), prior.Candidate.Digest);
            if (scenario == "clarify-saved-edited")
            {
                (await platform.Db.WorkItemComments.SingleAsync(c => c.WorkItemId == previous)).EditedAt = DateTimeOffset.UtcNow;
                await platform.Db.SaveChangesAsync();
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadEvidenceAsync(platform.Organization, reviewer, extraRead));
                Assert.Equal(0,team.CheckoutCount);
                return;
            }
        }
        if (scenario is "clarify-edited" or "clarify-publication")
        {
            if (scenario == "clarify-edited")
                (await platform.Db.WorkItemComments.SingleAsync(c => c.Kind == "discussion.reply")).Revision++;
            else (await platform.Db.SourceControlPublications.SingleAsync()).CommitSha = new string('9',40);
            await platform.Db.SaveChangesAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadEvidenceAsync(platform.Organization, reviewer, read));
            Assert.Equal(0,team.CheckoutCount);
            return;
        }
        if (scenario == "revoked-during-lease")
        {
            var pin = await platform.Db.Set<ProjectSoftware>().FirstAsync();
            pin.State = "Revoked";
            await platform.Db.SaveChangesAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadEvidenceAsync(platform.Organization, reviewer, read));
            Assert.NotEqual(CSweet.Domain.Core.WorkTaskStatus.Completed, ticket.Status);
            return;
        }
        AgentWorkResult result;
        using (CSweet.UnitTests.LeasedInferenceScope.Enter(lease))
            result = await team.CheckRetainedAsync(work, live, folder);
        Assert.True(result.Succeeded, result.Error);
        var report = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        if (scenario is "clarify-stack-gap" or "clarify-setup-audit" or "clarify-history-audit")
        {
            Assert.Equal("blocked",report.OutcomeCode);
            Assert.Contains(scenario switch {
                "clarify-stack-gap" => "AudioContext",
                "clarify-history-audit" => "Criterion 12",
                _ => "verify-setup.mjs"
            }, report.Summary);
            await platform.ReportExecutionAsync(lease,result);
            await service.PulseAsync();
            Assert.Equal(CSweet.Domain.Core.WorkTaskStatus.Blocked,
                (await platform.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t=>t.Id==ticket.Id)).Status);
            Assert.Equal(1,platform.Git.SuccessfulPromotions[platform.Repository]);
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            return;
        }
        if (scenario is "audit-gap" or "missing-digest" or "missing-outputs")
        {
            Assert.Equal("blocked", report.OutcomeCode);
            Assert.Contains(scenario == "audit-gap" ? "Criterion 6" : "independent complete checkout", report.Summary);
            await platform.ReportExecutionAsync(lease, result);
            Assert.Equal(CSweet.Domain.Core.WorkTaskStatus.Blocked,
                (await platform.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == ticket.Id)).Status);
            return;
        }
        Assert.True(report.OutcomeCode == "passed", report.Summary);
        if (clarified) Assert.Contains("node scripts/verify-setup.mjs exited 0", report.Summary);
        Assert.Contains(report.Evidence, e => e.Kind == "commit" && e.Value == candidate.Repositories.Single().CandidateCommitSha);
        var firstCalls = team.LiveCalls;
        using (CSweet.UnitTests.LeasedInferenceScope.Enter(lease))
        {
            var duplicate = await team.CheckRetainedAsync(work, live, folder);
            Assert.True(duplicate.Succeeded, duplicate.Error);
            Assert.Equal(result.Value.Value.GetRawText(), duplicate.Value!.Value.GetRawText());
        }
        Assert.Equal(firstCalls, team.LiveCalls);
        Assert.Equal(paired ? 2 : 1, team.CheckoutCount);
        if (paired)
        {
            var first = earlier!.Value.GetProperty("candidate").Deserialize<WorkDeliveryCandidate>(JsonSerializerOptions.Web)!;
            Assert.Equal(new[] { first.Repositories.Single().CandidateCommitSha, candidate.Repositories.Single().CandidateCommitSha },
                team.Runs.Select(r => r.Sha));
            Assert.Equal(new[] { first.Digest, candidate.Digest },team.Runs.Select(r => r.Digest));
            var previousResult = await platform.Db.WorkStageExecutions.Include(s=>s.Attempts)
                .SingleAsync(s=>s.ItemExecution!.WorkItemId == previous && s.StageKey == "quality");
            var original = WorkOrchestrationService.ReadCompletedOutcome(previousResult)!.Evidence.Single(e=>e.Kind=="qa-development-launch");
            var old = JsonSerializer.Deserialize<JsonElement>(original.Value).GetProperty("RequestId").GetGuid();
            Assert.DoesNotContain(team.Runs, r => r.Id == old);
            if (scenario == "clarify-saved-reuse")
            {
                var replay = report with { Evidence = report.Evidence.Select(e=>e.Kind == "qa-prior-launch" ?
                    e with { Value = e.Value.Replace(team.Runs[0].Id.ToString(), old.ToString()) } : e).ToArray() };
                await platform.ReportExecutionAsync(lease,AgentWorkResult.Success(replay));
                var rejected = await platform.Db.WorkStageExecutions.AsNoTracking().SingleAsync(s=>s.Id==work.StageExecutionId);
                Assert.NotEqual(WorkStageExecutionStatus.Completed, rejected.Status);
                Assert.Contains("Two distinct", rejected.LastError ?? rejected.LastSummary);
                return;
            }
        }
        if (scenario == "prior-commit")
        {
            var stale = report with { Evidence = report.Evidence.Select(e => e.Kind == "commit"
                ? e with { Value = candidate.Repositories.Single().TargetCommitSha } : e).ToArray() };
            await platform.ReportExecutionAsync(lease, AgentWorkResult.Success(stale));
            var rejected = await platform.Db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == work.StageExecutionId);
            Assert.NotEqual(WorkStageExecutionStatus.Completed, rejected.Status);
            Assert.Contains("retained candidate", rejected.LastError ?? rejected.LastSummary);
            return;
        }
        await platform.ReportExecutionAsync(lease, result);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadEvidenceAsync(platform.Organization, reviewer, read));
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);
        Assert.Null(await platform.ClaimAsync(platform.Quality));
        Assert.Equal(paired ? 2 : 1, team.CoordinationSessionsTo(platform.Victor));
        if (paired) await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ReadEvidenceAsync(platform.Organization, reviewer, extraRead));
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == RetainedCorrection.Event && e.ItemExecutionId == item.Id).ToListAsync());
        Assert.Single(await platform.Db.WorkExecutionAttempts.Where(a => a.StageExecutionId == work.StageExecutionId).ToListAsync());
        var final = await platform.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == ticket.Id);
        Assert.True(final.Status == CSweet.Domain.Core.WorkTaskStatus.Completed, $"{final.Status} {final.BlockReason} " +
            string.Join(" | ", await platform.Db.WorkStageExecutions.Select(x => x.LastError).ToArrayAsync()));
        Assert.Null(final.MergeCommitSha);
        if (clarified)
        {
            var preserved = Assert.Single(await platform.Db.SourceControlPublications.AsNoTracking().ToListAsync());
            Assert.Equal(CSweet.Domain.Setup.SourceControlPublicationStatus.AwaitingValidation, preserved.Status);
        }
        else Assert.Empty(await platform.Db.SourceControlPublications.ToListAsync());
        Assert.Equal(paired ? 6 : 3, await platform.Db.Set<WorkDeliveryFinding>().CountAsync(f => f.Status == "Open"));
        if (scenario is "clarify-drift" or "clarify-receipt")
        {
            var db = platform.Db;
            var repo = candidate.Repositories.Single();
            if (scenario == "clarify-drift")
                platform.Git.SetHead(platform.Repository,repo.SourceBranch,new string('8',40));
            else
            {
                var receiptRow = await db.WorkDeliveryPromotions.SingleAsync(p=>p.MergeCommitSha==repo.SourceCommitSha);
                receiptRow.Status = "Failed";
                await db.SaveChangesAsync();
            }
            await service.PulseAsync();
            Assert.Equal(1,platform.Git.SuccessfulPromotions[platform.Repository]);
            Assert.Contains(await db.WorkDeliveryExecutions.AsNoTracking().Where(e=>e.PlanId==work.DeliveryPlanId).ToListAsync(),
                e => e.Scope == "Story" && e.Status == "Blocked");
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            return;
        }
        if (clarified) await team.ReviewReleaseAsync(candidate, live, folder);
        if (live)
        {
            Assert.True(team.LiveCalls >= (clarified ? 8 : 5), team.ReplayDiagnostics);
            var calls = await platform.Db.AgentRunLogs.AsNoTracking().Where(l => l.AgentWorkItemId == lease.WorkId).ToListAsync();
            Assert.True(calls.Count >= 2);
            Assert.All(calls, call => Assert.Equal(platform.Project, call.WorkstreamId));
        }
    }

    internal sealed partial class PlanningTeam
    {
        public int LiveCalls { get; private set; }
        public int CheckoutCount { get; private set; }
        private OperatingStateFixture? technicalState;
        private bool reviewingRelease;

        // Replay only the compute boundary. The Technical Director resumes with
        // the provider publication pending observation and authors its own verdict.
        private void ConnectBuildReceipt(WorkExecutionAssignment work)
        {
            var ready = platform.Readiness!;
            Assert.Equal(work.Candidate!.Digest, ready.CandidateDigest);
            var proof = Assert.Single(ready.ComputeTests);
            var epoch = FreshTeamSprintPlatform.Digest(ready.CandidateDigest + ":initial");
            technicalState!.Seed($"compute-node2:{work.ExecutionId:N}:{epoch}", new {
                proof.EnvironmentId, archiveHash = proof.ArchiveSha256, mode = "node", networked = false, step = 4,
                validationId = proof.ValidationOperationId, publicationId = proof.PublicationOperationId,
                generation = proof.Generation - 1, publicationExpectedGeneration = proof.Generation - 1
            });
            platforms[platform.Victor.OrganizationUserId].RegisterCapability<JsonElement,JsonElement>(
                ComputeApi.ComputeCapabilities.Read, (request, token) =>
                {
                    var json = JsonSerializerOptions.Web;
                    if (request.TryGetProperty("defaults", out _))
                    {
                        Assert.Equal(platform.Project, request.GetProperty("workstreamId").GetGuid());
                        return Task.FromResult(JsonSerializer.SerializeToElement(new ComputeApi.ComputeDefaults(
                            "Ready", platform.Project,"test",null) { Features = ["guest-execution","python","docker-apps-v1",
                                "office-npm-restore-v1","browser-build-archive-v1"], CachedImages = ["csweet/python:3.12","csweet/node:22"] },json));
                    }
                    if (request.TryGetProperty("operationId",out var id))
                    {
                        Assert.Equal(proof.PublicationOperationId,id.GetGuid());
                        return Task.FromResult(JsonSerializer.SerializeToElement(new ComputeApi.ComputeOperation(id.GetGuid(),
                            proof.EnvironmentId, proof.Generation, "Completed", null, new(Url:proof.Url, UrlExpiresAt:proof.UrlExpiresAt)),json));
                    }
                    Assert.Equal(proof.EnvironmentId, request.GetProperty("environmentId").GetGuid());
                    return Task.FromResult(JsonSerializer.SerializeToElement(new ComputeApi.ComputeEnvironment(proof.EnvironmentId,
                        1, proof.Generation, "ready","ready","ephemeral", DateTimeOffset.UtcNow.AddHours(-1),
                        DateTimeOffset.UtcNow.AddHours(1),null),json));
                });
        }
        public async Task ReviewReleaseAsync(WorkDeliveryCandidate candidate, bool live, string folder)
        {
            reviewingRelease = true;
            var json = JsonSerializerOptions.Web;
            var service = platform.RecoveryService;
            var db = platform.Db;
            async Task<string> StatusAsync() => string.Join(" | ", (await db.WorkDeliveryExecutions.AsNoTracking()
                .Where(e => e.Plan!.Status != "Paused").Include(e => e.Stages).ToListAsync())
                .Select(e => $"{e.Scope} {e.Status} {e.CurrentStageKey} {e.BlockedReason} {e.Stages.LastOrDefault()?.LastSummary}"));
            Guid? observedPlan = null;
            foreach (var (key, worker) in new[] { ("build-readiness",platform.Victor), ("technical-review",platform.Victor),
                ("quality",platform.Quality), ("manager-review",platform.Gabriel) })
            {
                await StartHostsAsync();
                platform.AdvanceToReviewRetry(DateTimeOffset.UtcNow);
                await service.PulseAsync();
                await service.PulseAsync();
                var lease = await platform.ClaimAsync(worker, useModelRuntime:live);
                Assert.True(lease != null, await StatusAsync());
                var work = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
                observedPlan ??= work.DeliveryPlanId;
                Assert.Equal(observedPlan, work.DeliveryPlanId);
                Assert.Equal((platform.AcceptanceTicket,key,candidate.Digest,worker.AgentInstallationId),
                    (work.WorkflowTicketId,work.StageKey,work.Candidate?.Digest,work.AgentInstallationId));
                AgentWorkResult result;
                using (CSweet.UnitTests.LeasedInferenceScope.Enter(lease))
                {
                    if (key == "build-readiness") ConnectBuildReceipt(work);
                    if (key == "quality")
                    {
                        Assert.Single(work.Evidence, e => e.Kind == RetainedCorrection.Kind);
                        result = await CheckRetainedAsync(work,live,folder);
                    }
                    else result = await hosts[worker.OrganizationUserId].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, work);
                }
                Assert.True(result.Succeeded,result.Error);
                var report = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
                if (key == "build-readiness" && report.OutcomeCode == "approved")
                {
                    var check = report.Output.Deserialize<WorkDeliveryReviewResult>(json)!;
                    Assert.Equal(platform.Readiness!.ComputeTests, check.ComputeTests);
                    if (live) Assert.Equal(platform.Readiness.Criteria, check.Criteria);
                }
                Console.WriteLine($"Release {key} {report.OutcomeCode} {report.Summary}");
                await platform.ReportExecutionAsync(lease,result);
                await service.PulseAsync();
                if (key == "quality" && retainedCase == "clarify-release-audit")
                {
                    Assert.Equal("blocked", report.OutcomeCode);
                    Assert.Contains("Web Audio", report.Summary);
                    Assert.Equal(1, platform.Git.SuccessfulPromotions[platform.Repository]);
                    Assert.NotEqual(CSweet.Domain.Core.WorkTaskStatus.Completed,
                        (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == platform.AcceptanceTicket)).Status);
                    Assert.False(await db.WorkDeliveryExecutions.AnyAsync(e => e.PlanId == observedPlan &&
                        e.Scope == "Release" && e.AcceptanceJson != null));
                    return;
                }
                Assert.True(report.OutcomeCode == "approved", report.Summary);
                var stage = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s=>s.Id==work.StageExecutionId);
                Assert.True(stage.Status == WorkStageExecutionStatus.Completed, await StatusAsync());
            }
            await StartHostsAsync();
            await service.PulseAsync();
            await service.PulseAsync();
            var final = await db.WorkDeliveryExecutions.AsNoTracking().Include(e=>e.Stages).ThenInclude(s=>s.Attempts)
                .Include(e=>e.Promotions).SingleAsync(e=>e.Scope=="Release" && e.PlanId == observedPlan);
            Assert.True(final.Status == "Completed",await StatusAsync());
            Assert.Equal(4,final.Stages.Count);
            Assert.All(final.Stages,s=>{Assert.Equal("approved",s.LastOutcomeCode);Assert.Single(s.Attempts);});
            Assert.Equal(candidate.Repositories.Single().CandidateCommitSha, Assert.Single(final.Promotions).MergeCommitSha);
            Assert.Equal(2,platform.Git.SuccessfulPromotions[platform.Repository]);
            Assert.Equal(Reconsidered ? 3 : 2, CheckoutCount);
            Assert.Equal(CheckoutCount, Runs.Select(r=>r.Id).Distinct().Count());
            Assert.Equal(candidate.Digest, Runs.Last().Digest);
            foreach (var run in Runs) Console.WriteLine($"Checkout {run.Id} {run.Sha} {run.Digest}");
            Assert.True((await db.CoreWorkTasks.AsNoTracking().SingleAsync(t=>t.Id==platform.AcceptanceTicket)).Status ==
                CSweet.Domain.Core.WorkTaskStatus.Completed);
            Assert.Equal("Completed",(await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p=>p.Id==final.PlanId)).Status);
            var active = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == observedPlan);
            var containers = WorkDeliveryService.Scopes(active).Single(s => s.Scope == "Release").TicketWorkflow!.CompleteContainerItemIds;
            Assert.Equal(2, await db.CoreWorkTasks.CountAsync(t => containers.Contains(t.Id) &&
                t.Status == CSweet.Domain.Core.WorkTaskStatus.Completed));
            Console.WriteLine($"Accepted {platform.AcceptanceTicket} {candidate.Digest}; four distinct approved stages, one release promotion.");
            var recipient = platform.Gabriel.OrganizationUserId;
            platforms[recipient].RegisterCapability<CoordinateWorkDeliveryCorrectionRequest, WorkDeliveryPlanResponse>(
                WorkDeliveryCapabilities.Correct, (r, ct) => service.CoordinateCorrectionAsync(platform.Organization,recipient,r,ct));
            var notice = new AgentAttentionReviewDueEvent(Guid.NewGuid(), DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddMinutes(5), AgentAttentionReasons.Startup);
            await StartHostsAsync();
            await DeliverStoppedAsync(notice);
            var findings = await db.Set<WorkDeliveryFinding>().AsNoTracking().Where(f=>f.CandidateDigest==candidate.Digest).ToListAsync();
            Assert.Equal(3, findings.Count);
            Assert.All(findings, f=>Assert.Equal("Resolved",f.Status));
            await StartHostsAsync();
            await DeliverStoppedAsync(notice);
            if (Reconsidered)
            {
                Assert.Equal(6, await db.Set<WorkDeliveryFinding>().CountAsync(f => f.Status == "Resolved"));
                await StartHostsAsync();
                await DeliverStoppedAsync(notice);
            }
            Assert.Equal(2, platform.Git.SuccessfulPromotions[platform.Repository]);
        }
        private string? retainedCase;
        public string ReplayDiagnostics => queue.Describe() + " " + queue.BlockReason + " " + LiveCalls;
        public async Task ConfigureReplayAsync(PersonalTodoItem card, bool live, string scenario, JsonElement seed)
        {
            retainedCase = scenario;
            queue.AllowBlock = true;
            queue.Track(card);
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
                PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])));
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(
                PersonalTodoCapabilities.Requeue, (_, _) => throw new InvalidOperationException("A repeated failure cannot be self-requeued."));
            var service = platform.RecoveryService;
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<RecoverWorkDeliveryRequest, WorkDeliveryPlanResponse>(
                WorkDeliveryCapabilities.Recover, (r, ct) => service.RecoverAsync(platform.Organization,
                    platform.Gabriel.OrganizationUserId, r, ct));

            var originalCount = seed.GetProperty("planning").GetProperty("acceptanceCriteria").GetArrayLength();
            foreach (var actor in new[] { platform.Gabriel, platform.Victor, platform.Quality })
            {
                platforms[actor.OrganizationUserId].RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
                    WorkDeliveryCapabilities.Evidence, (r, ct) => service.ReadEvidenceAsync(platform.Organization, actor.OrganizationUserId, r, ct));
                var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization,
                    ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
                SetModel(actor, endpoint?.Model ?? "scripted", async (r, ct) =>
                {
                    var prompt = r.GetRawText();
                    if (actor == platform.Gabriel && prompt.Contains("two NEW independent"))
                    {
                        var user = JsonSerializer.Deserialize<JsonElement>(r.GetProperty("messages")[1].GetProperty("text").GetString()!);
                        var evidence = JsonSerializer.Deserialize<JsonElement>(user.GetProperty("answer").GetString()!);
                        Assert.Equal("hold", evidence.GetProperty("priorVerdict").GetString());
                        Assert.NotEqual(evidence.GetProperty("earlier").GetProperty("record").GetString(),
                            evidence.GetProperty("current").GetProperty("record").GetString());
                        Reconsidered = true;
                    }
                    if (endpoint != null)
                    {
                        if (actor == platform.Victor && !reviewingRelease)
                        {
                            Assert.Contains("Verified inventory", prompt);
                            var packages = seed.GetProperty("ops")[2].GetProperty("work").GetProperty("nodeDependencies")
                                .GetProperty("packages");
                            foreach (var pin in packages.EnumerateArray())
                                Assert.Contains(pin.GetProperty("url").GetString()!, prompt);
                        }
                        string answer;
                        try { answer = await endpoint.GenerateTextAsync(r, ct); }
                        catch (Exception ex) { Console.WriteLine($"Inference {actor.Role} failed: {ex.Message}"); throw; }
                        LiveCalls++;
                        Console.WriteLine($"Live {actor.Role} {LiveCalls} {answer[..Math.Min(2200,answer.Length)]}");
                        return new { text = answer };
                    }
                    if (reviewingRelease && actor != platform.Quality)
                    {
                        var plan = platform.Readiness!;
                        Assert.Contains(plan.CandidateDigest, prompt);
                        using var input = JsonDocument.Parse(r.GetProperty("messages")[1].GetProperty("text").GetString()!);
                        var claims = input.RootElement.GetProperty("acceptanceCriteria").Deserialize<string[]>()!;
                        const string summary = "The independent clean checkout satisfies the setup criteria.";
                        if (input.RootElement.TryGetProperty("assessments",out _))
                            return new { text = JsonSerializer.Serialize(new { summary, findings = Array.Empty<string>() }) };
                        return new { text = JsonSerializer.Serialize(plan with { ComputeTests = [],
                            Criteria = plan.Criteria.Where(c => claims.Contains(c.Criterion)).ToArray(), Summary = summary }, JsonSerializerOptions.Web) };
                    }
                    if (actor == platform.Victor)
                    {
                        Assert.Contains("authenticated source archive", prompt);
                        return new { text = scenario is "unavailable" or "clarify-saved-hold" ? "Permission evidence is missing. Hold." :
                            "The exact commit, lock hash, package inventory and approvals match. Proceed with independent verification." };
                    }
                    if (actor == platform.Gabriel)
                    {
                        Assert.Contains("technical owner", prompt);
                        return new { text = scenario == "hold" || prompt.Contains("Permission evidence is missing") ?
                            """{"action":"hold"}""" : """{"action":"proceed"}""" };
                    }
                    var inherited = !reviewingRelease && scenario.StartsWith("clarify", StringComparison.Ordinal);
                    var count = reviewingRelease ? platform.Readiness!.Criteria.Count : inherited ? originalCount + 2 : originalCount;
                    if (inherited && prompt.Contains("Audit the proposed QA pass"))
                    {
                        var body = JsonSerializer.Deserialize<JsonElement>(r.GetProperty("messages")[1].GetProperty("text").GetString()!);
                        var runs = body.GetProperty("independentRuns");
                        var previous = runs.GetProperty((count - 2).ToString()).GetString();
                        var current = runs.GetProperty((count - 1).ToString()).GetString();
                        if (Reconsidered) Assert.Contains(Runs[0].Id.ToString(), previous);
                        else Assert.Contains("Earlier checkout outputs.", previous);
                        Assert.DoesNotContain("Earlier checkout outputs.", current);
                        Assert.Contains(seed.GetProperty("candidate").GetProperty("digest").GetString()!, current);
                    }
                    var releaseGap = reviewingRelease && scenario == "clarify-release-audit";
                    if (prompt.Contains("Audit the proposed QA pass") &&
                        (releaseGap || scenario is "clarify-setup-audit" or "clarify-history-audit"))
                    {
                        var audit = Enumerable.Range(0,count).Select(i => JsonSerializer.SerializeToElement(new {
                            supported = true, requiresJourney = i == 5, reason = "Clean checkout of the retained source." })).ToArray();
                        var history = scenario == "clarify-history-audit";
                        audit[releaseGap ? 0 : history ? count - 2 : 7] = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
                            Path.Combine(AppContext.BaseDirectory, "Fixtures", "RetainedCorrection",
                                releaseGap ? "release-stack-audit-gap.json" : history ? "history-audit-gap.json" : "setup-audit-gap.json"), ct));
                        return new { text = JsonSerializer.Serialize(new { assessments = audit }) };
                    }
                    if (prompt.Contains("Audit the proposed QA pass"))
                        return new { text = JsonSerializer.Serialize(new { assessments = Enumerable.Range(0,count)
                            .Select(i => new { supported = scenario != "audit-gap" || i != 5, requiresJourney = i == 5,
                                reason = scenario == "audit-gap" && i == 5 ? seed.GetProperty("auditGap").GetString() :
                                    "One current recorded checkout." }) }) };
                    Assert.Contains("retained release", prompt);
                    var checks = Enumerable.Range(0,count).Select(i => JsonSerializer.SerializeToElement(new {
                        supported = true, evidence = $"Check {i+1} verified by this checkout and inventory." })).ToArray();
                    if (scenario == "clarify-stack-gap")
                        checks[0] = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
                            Path.Combine(AppContext.BaseDirectory, "Fixtures", "RetainedCorrection", "stack-gap.json"), ct));
                    return new { text = JsonSerializer.Serialize(new { checks }) };
                });
            }
        }

        // Mirror the actual returned participant turn into the isolated broker store. The
        // planning harness normally retains coordination turns only in its SDK test runtime.
        public async Task FinalizePeerReportAsync(bool missed, bool restored = false)
        {
            var mirrored = await platform.Db.AgentCoordinationSessions.Select(s=>s.Id).ToArrayAsync();
            var (key, session) = sessions.Single(x => x.Value.Target == platform.Victor && !mirrored.Contains(x.Value.Id));
            Assert.Equal(WorkContributions.AnswerType, session.Turns.Last().Artifact!.Type);
            Assert.Equal("Completed", session.Status);
            var record = new CSweet.Domain.Communications.AgentCoordinationSession {
                Id = session.Id, OrganizationId = platform.Organization, WorkstreamId = platform.Project, SourceBoardId = platform.Board,
                InitiatorOrganizationUserId = session.Initiator.OrganizationUserId, InitiatorInstallationId = session.Initiator.AgentInstallationId,
                TargetOrganizationUserId = session.Target.OrganizationUserId, TargetInstallationId = session.Target.AgentInstallationId,
                SourceKind = "Board", IdempotencyKey = key, CreatedAt = session.CreatedAt, IsFinalization = true,
                CurrentOrganizationUserId = session.Initiator.OrganizationUserId,
                Status = restored ? CSweet.Domain.Communications.AgentCoordinationStatus.Completed : CSweet.Domain.Communications.AgentCoordinationStatus.Summarizing
            };
            foreach (var turn in session.Turns)
                record.Turns.Add(new() { Id = Guid.NewGuid(), SessionId = session.Id, Ordinal = turn.Ordinal,
                    SpeakerOrganizationUserId = turn.SpeakerOrganizationUserId, Disposition = turn.Disposition,
                    Content = turn.Content, ArtifactKey = turn.Artifact!.Key, ArtifactType = turn.Artifact.Type,
                    ArtifactIsFinalPage = turn.Artifact.IsFinalPage });
            platform.Db.AgentCoordinationSessions.Add(record);
            await platform.Db.SaveChangesAsync();
            if (missed && retainedCase == "missed-finalization") return;
            if (missed)
            {
                record.Status = CSweet.Domain.Communications.AgentCoordinationStatus.Completed;
                record.CurrentOrganizationUserId = null;
                await platform.Db.SaveChangesAsync();
                return; // A fresh attention review can still read the accepted terminal turn.
            }
            var recipient = session.Initiator.OrganizationUserId;
            var finalizing = sessions[key] = session with { Status = "Summarizing", NextTurnOrdinal = 2, IsFinalization = true };
            platforms[recipient].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond, async (r, ct) =>
                {
                    Assert.Equal(session.Id, r.SessionId);
                    Assert.Equal("Completed", r.Disposition);
                    record.Status = CSweet.Domain.Communications.AgentCoordinationStatus.Completed;
                    record.CurrentOrganizationUserId = null;
                    await platform.Db.SaveChangesAsync(ct);
                    return sessions[key] = session;
                });
            await StartHostsAsync();
            var callback = new AgentCoordinationTurnRequest(session.Id, finalizing.Revision, 2, session.Subject,
                session.Objective, session.SuccessCriteria, session.Initiator, session.Target, true, finalizing.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var result = await hosts[recipient].DeliverCoordinationTurnAsync(callback, Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task<AgentWorkResult> CheckRetainedAsync(WorkExecutionAssignment assignment, bool live, string folder)
        {
            var worker = platform.Quality;
            var runtime = platforms[worker.OrganizationUserId];
            var agent = new Q.SpecialistAgent(async (run, ct) =>
            {
                CheckoutCount++;
                Runs.Add((run.RequestId,run.Commit,run.CandidateDigest));
                Assert.True(run.ViteLaunch && run.Scaffold);
                if (live)
                {
                    try { return await RunCheckoutAsync(run, folder, ct); }
                    catch (Exception e) { Console.WriteLine(e.Message); throw; }
                }
                var evidence = JsonSerializer.Deserialize<Q.ViteLaunch.Report>(await File.ReadAllTextAsync(
                    Path.Combine(folder, "qa26-report.json"), ct), JsonSerializerOptions.Web)! with
                    { RequestId = run.RequestId, SourceCommitSha = run.Commit, SourceSha256 = run.BuildHash,
                      SetupCheck = run.VerifySetup ? "node scripts/verify-setup.mjs exited 0 after build, before preview. Checked scaffold." : null,
                      BrowserWebAudioAvailable = retainedCase == "clarify-stack-gap" ? null : true,
                      CandidateDigest = retainedCase == "missing-digest" ? null : run.CandidateDigest,
                      ProjectDirectory = "sample", VerifiedSourceFiles = 4,
                      Outputs = retainedCase == "missing-outputs" ? null :
                          ["Generated sample", "Installed", "Built dist", "Preview started", "Dev started"] };
                using var bytes = new MemoryStream();
                using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                {
                    using (var file = zip.CreateEntry("result.json").Open()) JsonSerializer.Serialize(file, evidence, JsonSerializerOptions.Web);
                    using var image = zip.CreateEntry("dev.png").Open();
                    image.WriteByte(1);
                }
                return new Q.LocalBrowserResult(bytes.ToArray());
            });
            var identity = new AgentIdentity(worker.OrganizationUserId.ToString(), worker.DisplayName, null, worker.Role, null, [], null, null, null)
                { TeamContext = platform.Roster };
            var host = new AgentTestHost(agent, runtime, identity, platform.Organization.ToString(), worker.AgentInstallationId.ToString());
            var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(ProviderId),
                ["llmModel"] = JsonSerializer.SerializeToElement(modelNames.GetValueOrDefault(worker.OrganizationUserId, "scripted")) };
            var configured = await host.ApplyConfigurationAsync(new(worker.AgentInstallationId, "1.0", settings, settings.Keys.ToArray(), 1, "fixture"));
            Assert.True(configured.Succeeded, configured.Error);
            return await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        }
    }
}
