extern alias Producer;
extern alias Quality;

using System.IO.Compression;
using CSweet.Agent.Testing;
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

    private async Task ReplayCorrectionAsync(string scenario, bool live)
    {
        var folder = live ? Environment.GetEnvironmentVariable("CSWEET_RETAINED_CASE")! :
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "RetainedCorrection");
        using var material = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"input26.json")));
        var seed = material.RootElement;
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
        var verdict = capture.GetProperty("verdict").Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        var message = verdict.Summary;
        ticket.AssignmentRevision = 1;
        ticket.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        ticket.BlockReason = item.BlockedReason = message;
        item.CurrentStageKey = "specialist-execution";
        item.Status = WorkItemExecutionStatus.Blocked;
        item.Traversal = 0;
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
        using var verification = live ? JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "record.json"))) : null;
        await platform.PrepareCorrectionAsync(seed, ticket, run, scenario == "revoked", verification?.RootElement.GetProperty("inventory").GetString());
        var receipt = await RetainedCorrection.ReadAsync(platform.Db, ticket, default);
        Assert.Equal(scenario == "revoked", receipt == null);
        if (verification != null)
        {
            Assert.Equal(verification.RootElement.GetProperty("report").GetString(), receipt!.Report);
            Assert.Equal(verification.RootElement.GetProperty("inventory").GetString(), receipt.Inventory);
        }
        Assert.Equal(scenario == "revoked" ? 0 : 1, await platform.Db.WorkItemComments.CountAsync(c => c.Kind == RetainedCorrection.Kind));
        var request = await producer.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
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
        var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
        await team.ConfigureReplayAsync(tracker, live, scenario, seed);
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(wake);

        if (scenario is "hold" or "revoked")
        {
            Assert.Equal(0, team.CoordinationSessionsTo(platform.Victor));
            Assert.Null(await platform.ClaimAsync(platform.Quality));
            return;
        }
        Assert.True(team.CoordinationSessionsTo(platform.Victor) == 1, team.ReplayDiagnostics);
        await team.StartHostsAsync();
        await team.AnswerReviewAsync(platform.Victor);
        await team.FinalizePeerReportAsync(missed: scenario == "missed-finalization");
        Assert.Equal(scenario is "unavailable" or "missed-finalization" ? 0 : 1, await platform.Db.WorkOrchestrationEvents
            .CountAsync(e => e.EventType == RetainedCorrection.Event));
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
        var read = new ReadWorkDeliveryEvidenceRequest(work.DeliveryPlanId!.Value, work.ExecutionId, platform.Repository);
        var service = platform.RecoveryService;
        var reviewer = platform.Quality.OrganizationUserId;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ReadEvidenceAsync(platform.Organization, platform.Engineer.OrganizationUserId, read));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ReadEvidenceAsync(platform.Organization, reviewer, read with { RepositoryId = Guid.NewGuid() }));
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
        Assert.Contains(report.Evidence, e => e.Kind == "commit" && e.Value == candidate.Repositories.Single().CandidateCommitSha);
        var firstCalls = team.LiveCalls;
        using (CSweet.UnitTests.LeasedInferenceScope.Enter(lease))
        {
            var duplicate = await team.CheckRetainedAsync(work, live, folder);
            Assert.True(duplicate.Succeeded, duplicate.Error);
            Assert.Equal(result.Value.Value.GetRawText(), duplicate.Value!.Value.GetRawText());
        }
        Assert.Equal(firstCalls, team.LiveCalls);
        Assert.Equal(1, team.CheckoutCount);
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
        Assert.Equal(1, team.CoordinationSessionsTo(platform.Victor));
        Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == RetainedCorrection.Event).ToListAsync());
        Assert.Single(await platform.Db.WorkExecutionAttempts.Where(a => a.StageExecutionId == work.StageExecutionId).ToListAsync());
        var final = await platform.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == ticket.Id);
        Assert.True(final.Status == CSweet.Domain.Core.WorkTaskStatus.Completed, $"{final.Status} {final.BlockReason} " +
            string.Join(" | ", await platform.Db.WorkStageExecutions.Select(x => x.LastError).ToArrayAsync()));
        Assert.Null(final.MergeCommitSha);
        Assert.Empty(await platform.Db.SourceControlPublications.ToListAsync());
        Assert.Equal(3, await platform.Db.Set<WorkDeliveryFinding>().CountAsync(f => f.Status == "Open"));
        if (live)
        {
            Assert.True(team.LiveCalls >= 5, team.ReplayDiagnostics);
            var calls = await platform.Db.AgentRunLogs.AsNoTracking().Where(l => l.AgentWorkItemId == lease.WorkId).ToListAsync();
            Assert.True(calls.Count >= 2);
            Assert.All(calls, call => Assert.Equal(platform.Project, call.WorkstreamId));
        }
    }

    internal sealed partial class PlanningTeam
    {
        public int LiveCalls { get; private set; }
        public int CheckoutCount { get; private set; }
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
            platforms[platform.Quality.OrganizationUserId].RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
                WorkDeliveryCapabilities.Evidence, (r, ct) => service.ReadEvidenceAsync(platform.Organization,
                    platform.Quality.OrganizationUserId, r, ct));
            var count = seed.GetProperty("planning").GetProperty("acceptanceCriteria").GetArrayLength();
            foreach (var actor in new[] { platform.Gabriel, platform.Victor, platform.Quality })
            {
                var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization,
                    ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
                SetModel(actor, endpoint?.Model ?? "scripted", async (r, ct) =>
                {
                    var prompt = r.GetRawText();
                    if (endpoint != null)
                    {
                        if (actor == platform.Victor)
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
                    if (actor == platform.Victor)
                    {
                        Assert.Contains("authenticated source archive", prompt);
                        return new { text = scenario == "unavailable" ? "Permission evidence is missing. Hold." :
                            "The exact commit, lock hash, package inventory and approvals match. Proceed with independent verification." };
                    }
                    if (actor == platform.Gabriel)
                    {
                        Assert.Contains("technical owner", prompt);
                        return new { text = scenario == "hold" || prompt.Contains("Permission evidence is missing") ?
                            """{"action":"hold"}""" : """{"action":"proceed"}""" };
                    }
                    if (prompt.Contains("Audit the proposed QA pass"))
                        return new { text = JsonSerializer.Serialize(new { assessments = Enumerable.Range(0,count)
                            .Select(i => new { supported = scenario != "audit-gap" || i != 5, requiresJourney = i == 5,
                                reason = scenario == "audit-gap" && i == 5 ? seed.GetProperty("auditGap").GetString() :
                                    "One current recorded checkout." }) }) };
                    Assert.Contains("retained release", prompt);
                    return new { text = JsonSerializer.Serialize(new { checks = Enumerable.Range(0,count)
                        .Select(i => new { supported = true, evidence = $"Check {i+1} verified by this checkout and inventory." }) }) };
                });
            }
        }

        // Mirror the actual returned participant turn into the isolated broker store. The
        // planning harness normally retains coordination turns only in its SDK test runtime.
        public async Task FinalizePeerReportAsync(bool missed)
        {
            var (key, session) = sessions.Single(x => x.Value.Target == platform.Victor);
            Assert.Equal(WorkContributions.AnswerType, session.Turns.Last().Artifact!.Type);
            Assert.Equal("Completed", session.Status);
            var record = new CSweet.Domain.Communications.AgentCoordinationSession {
                Id = session.Id, OrganizationId = platform.Organization, WorkstreamId = platform.Project, SourceBoardId = platform.Board,
                InitiatorOrganizationUserId = session.Initiator.OrganizationUserId, InitiatorInstallationId = session.Initiator.AgentInstallationId,
                TargetOrganizationUserId = session.Target.OrganizationUserId, TargetInstallationId = session.Target.AgentInstallationId,
                SourceKind = "Board", IdempotencyKey = key, CreatedAt = session.CreatedAt, IsFinalization = true,
                CurrentOrganizationUserId = session.Initiator.OrganizationUserId,
                Status = CSweet.Domain.Communications.AgentCoordinationStatus.Summarizing
            };
            foreach (var turn in session.Turns)
                record.Turns.Add(new() { Id = Guid.NewGuid(), SessionId = session.Id, Ordinal = turn.Ordinal,
                    SpeakerOrganizationUserId = turn.SpeakerOrganizationUserId, Disposition = turn.Disposition,
                    Content = turn.Content, ArtifactKey = turn.Artifact!.Key, ArtifactType = turn.Artifact.Type,
                    ArtifactIsFinalPage = turn.Artifact.IsFinalPage });
            platform.Db.AgentCoordinationSessions.Add(record);
            await platform.Db.SaveChangesAsync();
            if (missed) return; // A fresh attention review can still read the accepted terminal turn.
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
                Assert.True(run.ViteLaunch && run.Scaffold);
                if (live)
                {
                    try { return await RunCheckoutAsync(run, folder, ct); }
                    catch (Exception e) { Console.WriteLine(e.Message); throw; }
                }
                var evidence = JsonSerializer.Deserialize<Q.ViteLaunch.Report>(await File.ReadAllTextAsync(
                    Path.Combine(folder, "qa26-report.json"), ct), JsonSerializerOptions.Web)! with
                    { RequestId = run.RequestId, SourceCommitSha = run.Commit, SourceSha256 = run.BuildHash,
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
