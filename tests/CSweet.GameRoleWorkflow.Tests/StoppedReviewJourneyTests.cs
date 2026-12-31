extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("resume-rework", false, false)]
    [InlineData("resume-rework", true, false)]
    [InlineData("hold", false, false)]
    [InlineData("resume-rework", false, true)]
    public Task Retained_failed_review_recovers_through_two_investigations_and_one_authorized_lease(
        string choice, bool missedEvent, bool reassigned)
        => ReplayStoppedReviewAsync(choice, false, missedEvent, reassigned);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_retained_failed_review_resumes_without_a_manual_retry() => ReplayStoppedReviewAsync("resume-rework", true);

    private async Task ReplayStoppedReviewAsync(string choice, bool live, bool missedEvent = false, bool reassigned = false)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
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
        var team = new PlanningTeam(platform, model, handoff, recovery, director.OrganizationUserId, includeQuality: true);
        var producer = team.ConnectPlanningDecisions();
        var run = await platform.Db.WorkSprintExecutions.Include(x => x.Items).SingleAsync();
        var item = Assert.Single(run.Items);
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(x => x.Id == item.WorkItemId);
        var now = DateTimeOffset.UtcNow;
        const string commit = "348d3159ba172555ad450d17c607b57e2e9e10d0";
        const string message = "Root neon-arena-shell passed 8/8 but differs from the generated fixture-passing record in site/harness-observations.md. " +
            "The fixture subpath independently passed 4/4 on the same deployment with value 42. Negative control failed as expected, 7 vs 42. " +
            "Stable API verified. The root comparison was the only remaining blocker.";
        // The original stage wake was consumed before the upgrade. Retain the accepted negative
        // result, the policy stop and the old planning snapshot with an invisible result.
        ticket.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        ticket.AssignmentRevision = 6;
        ticket.BlockReason = item.BlockedReason = message;
        item.CurrentStageKey = "quality";
        item.Status = WorkItemExecutionStatus.Blocked;
        item.Traversal = 5;
        void CompletedStage(string key, string code, object data)
        {
            var completed = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = key,
                StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Completed,
                LastOutcomeCode = code, CreatedAt = now, UpdatedAt = now, CompletedAt = now };
            var result = new WorkExecutionOutcomeV1(completed.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, code,
                code, JsonSerializer.SerializeToElement(data), [], []);
            completed.Attempts.Add(new() { Id = result.AttemptId, StageExecutionId = completed.Id, Attempt = 1, CreatedAt = now,
                CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = key,
                ResultJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) });
            platform.Db.WorkStageExecutions.Add(completed);
        }
        CompletedStage("specialist-execution", "code-published", new {
            CommitSha = "fa49512d6bbb0ec9994de5974b4769b00f4bd780", Summary = "Resubmitted unchanged. Fixture and negative controls pass.",
            Validations = new[] { new { Command = "node .csweet/browser-scenarios.cjs fixture --record harness-observations.md",
                ExitCode = 0, DiagnosticExcerpt = "Chromium scenario run passed 4 checks." } } });
        CompletedStage("technical-review", "approved", new { summary = "Approved. Negative control rejects a wrong build directory." });
        CompletedStage("task-integration", "merged", new { mergeCommitSha = commit });
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
            StageType = WorkOrchestrationStageType.AgentExecution, Traversal = item.Traversal, Status = WorkStageExecutionStatus.Blocked,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = platform.Quality.AgentInstallationId,
            OrganizationUserId = platform.Quality.OrganizationUserId, LastOutcomeCode = "failed", LastError = message, LastSummary = message,
            CreatedAt = now, UpdatedAt = now };
        var verdict = new WorkExecutionOutcomeV1(stage.Id, Guid.NewGuid(), WorkExecutionDispositions.Completed, "failed",
            message, JsonSerializer.SerializeToElement(new { summary = message, commitSha = commit, findings = new[] { message },
                validations = new[] { new { command = "run_scenario_contract (on test_web_build site build)", exitCode = 0, output = "8/8 root checks passed" },
                    new { command = "test_web_interactions (corrected fixture journey)", exitCode = 0, output = "4/4 fixture-passing and negative control verified." } } }),
            [new("commit", "integrated", commit)], []);
        stage.Attempts.Add(new() { Id = verdict.AttemptId, StageExecutionId = stage.Id, Attempt = 1, CreatedAt = now,
            CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "retained-attempt",
            ResultJson = JsonSerializer.Serialize(verdict, JsonSerializerOptions.Web) });
        platform.Db.WorkStageExecutions.Add(stage);
        platform.Db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            BoardId = platform.Board, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
            EventType = "stage.rework.stalled", IdempotencyKey = "prior-stop", OccurredAt = now });
        await platform.Db.SaveChangesAsync();
        var legacy = await producer.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
            "Should delivery stop pending independent investigation?", "work-planning",
            [new("choice-0", "Investigate", "Have QA and technical direction reconcile the results."),
             new("choice-1", "Keep waiting", "Do not retry.")], "choice-0",
            [new("artifact", brief.Document, brief.Revision, digest, "video-game.production-plan.v1", "Accepted"),
             new("board", platform.Board, null, null, "work-board", "Active")], null, message, null, "prior-inquiry",
            JsonSerializer.SerializeToElement(new { contract = "requirement-resolution.v1", facts = new {
                observations = new[] { new { item.WorkItemId, stage.Id, Status = "Blocked", LatestOutcome = (object?)null } } } })));
        await AnswerPlanningDecisionAsync(platform, director, model, legacy, "choice-0",
            "Pause until both specialists reconcile the discrepancy. Compare the commit, commands, outputs and checks. " +
            "Report the cause and whether a retest, record correction or implementation change is warranted. No scope or gate change.");
        Task<CheckpointModelEndpoint> Endpoint(AgentCoordinationParticipant actor) =>
            CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization, team.ProviderId, "CSWEET_NEON_CHECKPOINT");
        foreach (var actor in new[] { platform.Quality, platform.Victor })
        {
            var endpoint = live ? await Endpoint(actor) : null;
            team.SetModel(actor, endpoint?.Model ?? "scripted", async (r, ct) => {
                var prompt = r.GetRawText();
                Assert.Contains(commit, prompt);
                Assert.Contains("harness-observations.md", prompt);
                Assert.Contains("node .csweet/browser-scenarios.cjs fixture", prompt);
                Assert.Contains("run_scenario_contract", prompt);
                Assert.Contains("Pause until both", prompt);
                if (endpoint != null) return new { text = await endpoint.GenerateTextAsync(r, ct) };
                if (actor == platform.Victor && missedEvent && !prompt.Contains("unexecuted tool calls"))
                    return new { text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "neon-review-unexecuted-tools.txt")) };
                return new { text = actor == platform.Quality
                    ? "QA confirms root observations cannot be compared to the fixture. Recheck both independently."
                    : "Technical review confirms the record targets fixture. Keep root assertions and compare like scopes." };
            });
        }
        var card = recovery.Id;
        await team.StartHostsAsync();
        await team.DeliverRecoveryAsync(card);
        await team.AnswerReviewAsync(platform.Quality, finalize: !missedEvent);
        await team.StartHostsAsync();
        await team.DeliverRecoveryAsync(card);
        Assert.Single(await platform.Db.WorkstreamDecisions.ToListAsync());
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        await team.AnswerReviewAsync(platform.Victor, finalize: !missedEvent);
        if (!missedEvent && team.CoordinationSessionsTo(platform.Victor) == 1)
            Assert.Equal(2, await platform.Db.WorkstreamDecisions.CountAsync());
        await team.StartHostsAsync();
        await team.DeliverRecoveryAsync(card);
        if (missedEvent || live && team.CoordinationSessionsTo(platform.Victor) == 2)
        {
            Assert.Single(await platform.Db.WorkstreamDecisions.ToListAsync());
            await team.AnswerReviewAsync(platform.Victor);
            await team.StartHostsAsync();
            await team.DeliverRecoveryAsync(card);
        }
        var direction = Assert.Single(await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project)),
            d => d.Id != legacy.Id);
        if (!live)
        {
            Assert.Contains("QA confirms", direction.TypeData.ToString());
            Assert.Contains("Technical review confirms", direction.TypeData.ToString());
        }
        Assert.DoesNotContain("memory_search", direction.TypeData.ToString());
        Assert.Empty(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        await AnswerPlanningDecisionAsync(platform, director, model, direction, choice, choice == "hold"
            ? "Keep the current stop." : "Resume once with the findings and preserve independent verification.",
            live: live ? await Endpoint(director) : null, provider: team.ProviderId);
        var decided = Assert.Single(await producer.Platform.ReadDecisionsAsync(new(WorkstreamId: platform.Project)), d => d.Id == direction.Id);
        Assert.True(choice == decided.SelectedOptionId, decided.Rationale);
        if (live) output.WriteLine(decided.Rationale);
        if (reassigned)
        {
            // A late authorization cannot transfer to a different assignment.
            var changed = await platform.Db.CoreWorkTasks.SingleAsync(t => t.Id == item.WorkItemId);
            changed.AssignmentRevision++;
            await platform.Db.SaveChangesAsync();
        }
        if (missedEvent)
        {
            await team.StartHostsAsync();
            await team.DeliverRecoveryAsync(card);
            Assert.Single(await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync());
        }
        var notice = new GenericResourceEvent(Guid.NewGuid(), now, new(platform.Organization, platform.Project, null, null, null, null, null, Guid.NewGuid(), null, null),
            "Decision", direction.Id, direction.Revision + 1, direction.TypeKey, "decided", JsonSerializer.SerializeToElement(new {}));
        for (var replay = 0; replay < 2; replay++)
        {
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
        }
        Assert.Equal(1, team.CoordinationSessionsTo(platform.Quality));
        Assert.InRange(team.CoordinationSessionsTo(platform.Victor), missedEvent ? 2 : 1, missedEvent || live ? 2 : 1);
        Assert.Equal(2, await platform.Db.WorkstreamDecisions.CountAsync());
        Assert.Single(await platform.Db.WorkItemComments.Where(c => c.Body.Contains("Review reconciliation")).ToListAsync());
        var retries = await platform.Db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync();
        if (choice == "hold" || reassigned)
        {
            Assert.Empty(retries);
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            return;
        }
        Assert.Equal(stage.Id, Assert.Single(retries).StageExecutionId);
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(item.WorkItemId, assignment.ItemId);
        Assert.Equal("specialist-execution", assignment.StageKey);
        Assert.Contains(assignment.PriorOutcomes!, o => o.AttemptId == verdict.AttemptId);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    internal sealed partial class PlanningTeam
    {
        public async Task DeliverRecoveryAsync(Guid card)
        {
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available,
                queue.NextWake(c => c.Id == card), Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task AnswerReviewAsync(AgentCoordinationParticipant actor, bool finalize = false)
        {
            var session = Assert.Single(sessions.Values, s => s.Target == actor && s.Status == "Active");
            var turn = new AgentCoordinationTurnRequest(session.Id, session.Revision, session.NextTurnOrdinal, session.Subject,
                session.Objective, session.SuccessCriteria, session.Target, session.Initiator, false, session.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var result = await hosts[actor.OrganizationUserId].DeliverCoordinationTurnAsync(turn, Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
            var completedAdvice = sessions.Single(pair => pair.Value.Id == session.Id);
            if (completedAdvice.Key.StartsWith("retry-advice:", StringComparison.Ordinal))
            {
                // Project the real SDK turns into the platform's retained coordination table.
                // RetryAsync must see the transmitted recommendation, including a hold.
                var evidence = completedAdvice.Value;
                platform.Db.AgentCoordinationSessions.Add(new()
                {
                    Id = session.Id, OrganizationId = platform.Organization, WorkstreamId = platform.Project,
                    SourceKind = "Board", SourceBoardId = platform.Board, IdempotencyKey = completedAdvice.Key,
                    CreatedAt = evidence.CreatedAt, UpdatedAt = evidence.UpdatedAt,
                    InitiatorOrganizationUserId = session.Initiator.OrganizationUserId, InitiatorInstallationId = session.Initiator.AgentInstallationId,
                    TargetOrganizationUserId = actor.OrganizationUserId, TargetInstallationId = actor.AgentInstallationId,
                    Status = Enum.Parse<CSweet.Domain.Communications.AgentCoordinationStatus>(evidence.Status),
                    Turns = evidence.Turns.Select(t => new CSweet.Domain.Communications.AgentCoordinationTurn
                    {
                        Id = t.Id, SessionId = session.Id, SpeakerOrganizationUserId = t.SpeakerOrganizationUserId,
                        Ordinal = t.Ordinal, Disposition = t.Disposition, Content = t.Content,
                        ArtifactType = t.Artifact?.Type, ArtifactKey = t.Artifact?.Key, ArtifactIsFinalPage = t.Artifact?.IsFinalPage,
                        ArtifactPayloadJson = t.Artifact?.Payload.GetRawText(), ArtifactDigest = t.Artifact?.Digest
                    }).ToList()
                });
                await platform.Db.SaveChangesAsync();
            }
            if (!finalize) return;
            // The real platform sends the target's completed artifact back on a finalization
            // turn while the session is still Summarizing. Recreate the receiving host first.
            var (key, completed) = sessions.Single(s => s.Value.Id == session.Id);
            var summarizing = sessions[key] = completed with { Status = "Summarizing", NextTurnOrdinal = 2, IsFinalization = true };
            var recipient = platform.Gabriel.OrganizationUserId;
            platforms[recipient].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond, (r, _) =>
                {
                    Assert.Equal(session.Id, r.SessionId);
                    Assert.Equal("Completed", r.Disposition);
                    return Task.FromResult(sessions[key] = completed);
                });
            await StartHostsAsync();
            var reply = new AgentCoordinationTurnRequest(session.Id, summarizing.Revision, 2, session.Subject,
                session.Objective, session.SuccessCriteria, session.Initiator, session.Target, true, summarizing.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var received = await hosts[recipient].DeliverCoordinationTurnAsync(reply, Guid.NewGuid());
            Assert.True(received.Succeeded, received.Error);
        }

        public async Task DeliverReviewDecisionAsync(GenericResourceEvent notice)
        {
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(WorkstreamEventNames.DecisionDecidedV1,
                notice, notice.AggregateId);
            Assert.True(result.Succeeded, result.Error);
        }
    }
}
