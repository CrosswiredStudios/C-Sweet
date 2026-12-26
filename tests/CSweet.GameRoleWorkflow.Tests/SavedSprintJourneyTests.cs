using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private sealed class CloseoutCaptureAttribute : FactAttribute
    {
        public CloseoutCaptureAttribute(bool live)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_CLOSEOUT_CAPTURE")) ||
                live && Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODE") != "live")
                Skip = "Supply the private closeout capture and enable live inference for the live case.";
        }
    }

    [CloseoutCapture(false), Trait("Category", "AgentHarness")]
    public Task Saved_sprint_reconciles_the_full_correction_chain() => ReplayCloseoutAsync(false);

    [CloseoutCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_sprint_closes_and_starts_successor() => ReplayCloseoutAsync(true);

    private async Task ReplayCloseoutAsync(bool live)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_CLOSEOUT_CAPTURE")!));
        var saved = document.RootElement;
        await using var platform = new FreshTeamSprintPlatform();
        await platform.RestoreCloseoutAsync(saved);
        var db = platform.Db;
        var held = await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Status == WorkSprintStatus.AwaitingAcceptance);
        var next = await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Sequence == held.Sequence + 1);
        Assert.Equal(WorkSprintStatus.Planned, next.Status);
        var attempts = await db.WorkExecutionAttempts.CountAsync();
        var promotions = await db.WorkDeliveryPromotions.CountAsync();
        var open = await db.Set<WorkDeliveryFinding>().Where(f => f.Status == "Open").Select(f => f.Id).ToListAsync();
        Assert.Equal(2, open.Count);
        var producer = platform.Gabriel.OrganizationUserId;
        var cards = saved.GetProperty("cards").EnumerateArray().Select(x => SavedCommitment(x, producer)).ToArray();
        var team = new PlanningTeam(platform, new FirstSprintModel(false), planningCard: cards.First(),
            manager: platform.SavedParticipants.Single(p => p.Role == "game-director").OrganizationUserId, restoreTeam: true);
        var wake = saved.GetProperty("wake")[0];
        var correlation = wake.GetProperty("CorrelationId").GetString()!;
        Assert.StartsWith($"agent-attention:{platform.Gabriel.AgentInstallationId:N}:period:", correlation);
        Assert.Contains(WorkDeliveryCapabilities.Correct, wake.GetProperty("LastError").GetString());
        var occurrence = DateTimeOffset.FromUnixTimeSeconds(long.Parse(correlation.Split(':')[^1], System.Globalization.CultureInfo.InvariantCulture));
        var review = new AgentAttentionReviewDueEvent(wake.GetProperty("SourceId").GetGuid(), occurrence,
            occurrence.AddMinutes(5), AgentAttentionReasons.Periodic);
        team.RestoreCloseout(saved, cards);
        await team.ConnectSavedModelsAsync(live);
        Console.WriteLine($"Captured {saved.GetProperty("captured")} held sprint {held.Id} rev {held.Revision}, successor {next.Id}, wake {review.ReviewId}");
        await platform.PulseCloseoutAsync();
        for (var expected = 1; expected >= 0; expected--)
        {
            await team.StartHostsAsync();
            await team.DeliverStoppedAsync(review);
            await platform.PulseCloseoutAsync();
            Assert.Equal(expected, await db.Set<WorkDeliveryFinding>().CountAsync(f => f.Status == "Open"));
            Assert.Equal(expected > 0, (await SprintAcceptance.ReadAsync(db, platform.Organization, platform.Board, default)).Pending(held.Id));
            var status = (await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Id == held.Id)).Status;
            Assert.Equal(expected == 0 ? WorkSprintStatus.Completed : WorkSprintStatus.AwaitingAcceptance, status);
            Console.WriteLine($"Outstanding {expected}, sprint {held.Sequence} {status}");
        }
        // Hand back to the saved estimation timers as soon as the dispatcher commits closeout.
        await platform.PulseCloseoutAsync();
        Assert.Equal(2, await db.Set<WorkDeliveryFinding>().CountAsync(f => open.Contains(f.Id) && f.Status == "Resolved"));
        Assert.Equal(WorkSprintStatus.Completed, (await db.WorkSprints.SingleAsync(s => s.Id == held.Id)).Status);
        Assert.Single(await db.WorkSprintSnapshots.Where(s => s.SprintId == held.Id).ToArrayAsync());
        Assert.Equal(attempts, await db.WorkExecutionAttempts.CountAsync());
        Assert.Equal(promotions, await db.WorkDeliveryPromotions.CountAsync());
        var priorPlans = await db.WorkDeliveryPlans.CountAsync();
        await team.StartSavedSuccessorAsync(next.Id, live);
        Assert.Equal(priorPlans + 1, await db.WorkDeliveryPlans.CountAsync());
        Assert.False(await db.Set<WorkDeliveryFinding>().AnyAsync(f => f.Status == "Open"));
        Assert.Equal(promotions, await db.WorkDeliveryPromotions.CountAsync());
        Assert.Single(await db.WorkSprintSnapshots.Where(s => s.SprintId == held.Id).ToArrayAsync());
        Assert.Equal(WorkSprintStatus.Active, (await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Id == next.Id)).Status);
    }

    private static PersonalTodoItem SavedCommitment(JsonElement row, Guid owner)
    {
        var item = row.Deserialize<PersonalTodoItem>(JsonSerializerOptions.Web)!;
        var context = row.GetProperty("PersonalWorkContextJson");
        var wait = row.GetProperty("NextReviewAt");
        return item with { OwnerOrganizationUserId = owner, Rank = row.GetProperty("BoardRank").GetInt64(),
            Mentions = [], WorkContext = context.Deserialize<PersonalTodoWorkContext>(JsonSerializerOptions.Web),
            Wait = wait.ValueKind == JsonValueKind.Null ? null : new(wait.GetDateTimeOffset(), row.GetProperty("WaitingReason").GetString()!, null) };
    }

    internal sealed partial class PlanningTeam
    {
        public void RestoreCloseout(JsonElement saved, PersonalTodoItem[] cards)
        {
            reviewingRelease = true;
            foreach (var row in saved.GetProperty("sessions").EnumerateArray())
            {
                var id = row.GetProperty("Id").GetGuid();
                AgentCoordinationParticipant Actor(string field) =>
                    platform.SavedParticipants.Single(a => a.OrganizationUserId == row.GetProperty(field).GetGuid());
                var turns = saved.GetProperty("turns").EnumerateArray().Where(t => t.GetProperty("SessionId").GetGuid() == id)
                    .Select(t => t.Deserialize<AgentCoordinationTurn>()! with
                    {
                        Artifact = t.GetProperty("ArtifactType").GetString() is string type ? new(type,
                            t.GetProperty("ArtifactSchemaVersion").GetString()!, t.GetProperty("ArtifactKey").GetString()!,
                            t.GetProperty("ArtifactPageOrdinal").GetInt32(), t.GetProperty("ArtifactIsFinalPage").GetBoolean(),
                            JsonSerializer.Deserialize<JsonElement>(t.GetProperty("ArtifactPayloadJson").GetString()!),
                            t.GetProperty("ArtifactDigest").GetString()!) : null
                    }).ToArray();
                sessions.Add(row.GetProperty("IdempotencyKey").GetString()!, new(id, row.GetProperty("ConversationId").GetGuid(),
                    Guid.Empty, Guid.Empty, Guid.Empty, Actor("InitiatorOrganizationUserId"), Actor("TargetOrganizationUserId"),
                    row.GetProperty("Subject").GetString()!, row.GetProperty("Objective").GetString()!,
                    row.GetProperty("SuccessCriteriaJson").Deserialize<string[]>()!,
                    row.GetProperty("Status").GetString()!, row.GetProperty("Revision").GetInt64(), row.GetProperty("NextTurnOrdinal").GetInt32(),
                    null, row.GetProperty("IsFinalization").GetBoolean(), row.GetProperty("FinalSummary").GetString(),
                    row.GetProperty("CreatedAt").GetDateTimeOffset(), row.GetProperty("UpdatedAt").GetDateTimeOffset(), turns)
                    { SourceKind = "Board", BoardSource = new(row.GetProperty("SourceBoardId").GetGuid()) });
            }
            foreach (var card in cards) queue.Track(card);
            var project = saved.GetProperty("Workstreams")[0];
            var proposal = project.GetProperty("SourceProposalId").GetGuid().ToString("N");
            var records = saved.GetProperty("states").EnumerateArray().ToArray();
            // The platform stores the project decision and review input separately from SDK state.
            var approval = JsonSerializer.Deserialize<JsonElement>(records.Single(r =>
                r.GetProperty("ExternalKey").GetString() == proposal).GetProperty("PayloadJson").GetString()!);
            Assert.Equal(platform.Project, approval.GetProperty("projectId").GetGuid());
            Assert.Equal("Approve", approval.GetProperty("decision").GetString());
            foreach (var row in records.Where(r => r.GetProperty("ExternalKey").GetString() != proposal &&
                !r.GetProperty("ExternalKey").GetString()!.StartsWith("project-review-v2:", StringComparison.Ordinal)))
            {
                var state = JsonSerializer.Deserialize<AgentOperatingStateResponse>(row.GetProperty("PayloadJson").GetString()!, JsonSerializerOptions.Web)!;
                producerState.Seed(state with { Id = row.GetProperty("Id").GetGuid(), StateKey = row.GetProperty("ExternalKey").GetString()!,
                    Revision = row.GetProperty("Revision").GetInt64(), CreatedAt = row.GetProperty("CreatedAt").GetDateTimeOffset(), UpdatedAt = row.GetProperty("UpdatedAt").GetDateTimeOffset() });
            }
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            platform.ConnectCloseout(runtime);
            platform.ConnectLifecycle(runtime);
            queue.ConnectScheduling(runtime);
            runtime.RegisterCapability<JsonElement, JsonElement[]>("platform.project-approval.read.v1", (request, _) =>
            {
                Assert.Equal(project.GetProperty("SourceProposalId").GetGuid(), request.GetProperty("proposalId").GetGuid());
                Assert.Equal("Approved", project.GetProperty("Status").GetString());
                return Task.FromResult(new[] { JsonSerializer.SerializeToElement(new { status = project.GetProperty("Status"), decision = approval }) });
            });
            runtime.RegisterCapability<JsonElement, JsonElement>("platform.management.status-report.v1",
                (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(new { })));
            Assert.Empty(saved.GetProperty("DeliveryBuilds").EnumerateArray());
            Assert.Empty(saved.GetProperty("EvaluationSessions").EnumerateArray());
            runtime.RegisterCapability<ReadEvaluationSessionRequest, IReadOnlyList<EvaluationSession>>(
                PlatformCapabilities.EvaluationRead, (_, _) => Task.FromResult<IReadOnlyList<EvaluationSession>>([]));
            runtime.RegisterCapability<ReadBuildV2Request, IReadOnlyList<DeliveryBuildV2>>(
                PlatformCapabilities.BuildRead, (_, _) => Task.FromResult<IReadOnlyList<DeliveryBuildV2>>([]));
        }

        public async Task ConnectSavedModelsAsync(bool live, IEnumerable<AgentCoordinationParticipant>? participants = null)
        {
            foreach (var actor in participants ?? platform.SavedParticipants)
            {
                platform.ConnectDecisions(platforms[actor.OrganizationUserId], actor);
                if (!live)
                {
                    SetModel(actor, "scripted", (request, _) =>
                    {
                        var messages = request.GetProperty("messages");
                        var system = messages[0].GetProperty("text").GetString()!;
                        Assert.Contains("estimates", system);
                        var work = JsonSerializer.Deserialize<JsonElement>(messages[1].GetProperty("text").GetString()!).GetProperty("work");
                        var answer = new {
                            estimates = work.EnumerateArray().Select(_ => new { points = 2, confidence = "high", rationale = "One scoped deliverable." }).ToArray(),
                            capacityAssessment = new { offeredPoints = 12, rationale = "Capacity for this scope." },
                            assumptions = Array.Empty<string>(), blockers = Array.Empty<string>()
                        };
                        return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer) });
                    });
                    continue;
                }
                var endpoint = await CheckpointModelEndpoint.OpenAsync(platform.Db, actor, platform.Organization,
                    hiredProviders.GetValueOrDefault(actor.OrganizationUserId, ProviderId), "CSWEET_NEON_CHECKPOINT",
                    preserveConfiguration: hiredProviders.ContainsKey(actor.OrganizationUserId));
                SetModel(actor, endpoint.Model, async (r, ct) =>
                {
                    if (activeSavedLease is { } lease) await platform.RenewSavedLeaseAsync(lease, ct);
                    var answer = await endpoint.GenerateTextAsync(r, ct);
                    Console.WriteLine($"Live {actor.Role} {++LiveCalls}: {answer[..Math.Min(170,answer.Length)]}");
                    return new { text = answer };
                });
            }
        }

        public async Task StartSavedSuccessorAsync(Guid sprint, bool live)
        {
            await StartHostsAsync();
            var callsBeforePlanning = LiveCalls;
            try { await PlanScheduledSprintAsync(); }
            finally { Console.WriteLine(queue.Describe()); }
            if (live) Assert.True(LiveCalls > callsBeforePlanning);
            await VerifySuccessorLeaseAsync(sprint, live);
        }

        public async Task VerifySuccessorLeaseAsync(Guid sprint, bool live,
            Func<AgentCoordinationParticipant, CSweet.Infrastructure.Setup.ClaimedAgentWork, Task>? continueLease = null)
        {
            var db = platform.Db;
            var run = Assert.Single(await db.WorkSprintExecutions.AsNoTracking().Where(e => e.SprintId == sprint).ToArrayAsync());
            Assert.Equal(WorkSprintExecutionStatus.Active, run.Status);
            await platform.PulseCloseoutAsync();
            var scheduled = await db.WorkItemExecutions.Include(x => x.Stages).ThenInclude(s => s.Attempts)
                .Where(e => e.SprintExecutionId == run.Id).ToListAsync();
            foreach (var execution in scheduled)
            {
                var current = execution.Stages.Last(s => s.StageKey == execution.CurrentStageKey);
                Console.WriteLine($"Admitted {execution.ItemIdentifier} {execution.Status} {current.StageKey} " +
                    $"{current.Status} {current.Attempts.Count} attempts. {current.LastOutcomeCode} {current.LastSummary ?? execution.BlockedReason}");
            }
            var stage = scheduled.OrderBy(i => i.ItemIdentifier, StringComparer.Ordinal)
                .SelectMany(i => i.Stages).First(s => s.AgentInstallationId.HasValue && s.Attempts.Count > 0);
            var worker = platform.SavedParticipants.Single(a => a.AgentInstallationId == stage.AgentInstallationId);
            var lease = await platform.ClaimAsync(worker, useModelRuntime: live);
            Assert.NotNull(lease);
            var leasedId = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.StageExecutionId;
            stage = scheduled.SelectMany(i => i.Stages).Single(s => s.Id == leasedId &&
                s.AgentInstallationId == worker.AgentInstallationId && s.Attempts.Any(a => a.AgentWorkItemId == lease.WorkId));
            var item = scheduled.Single(s => s.Id == stage.ItemExecutionId);
            Assert.True(await db.ProjectParticipants.AnyAsync(p => p.WorkstreamId == platform.Project &&
                p.OrganizationUserId == worker.OrganizationUserId && p.RemovedAt == null));
            Console.WriteLine($"Active {sprint}, execution {run.Id}, {worker.Role} leased {item.ItemIdentifier} as {lease.WorkId}");

            var calls = LiveCalls;
            var original = LastPlanningDelivery;
            var count = await db.WorkExecutionAttempts.CountAsync();
            var plans = await db.WorkDeliveryPlans.CountAsync();
            await StartHostsAsync();
            var replay = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(
                PersonalTodoEvents.Available, original.Wake, original.Id);
            Assert.True(replay.Succeeded, replay.Error);
            await platform.PulseCloseoutAsync();
            Assert.Equal(run.Id, (await db.WorkSprintExecutions.SingleAsync(e => e.SprintId == sprint)).Id);
            Assert.Equal(count, await db.WorkExecutionAttempts.CountAsync());
            Assert.Equal(plans, await db.WorkDeliveryPlans.CountAsync());
            Assert.Equal(calls, LiveCalls);
            await platform.AssertNoSecondLeaseAsync(worker, live, stage.Id, lease.WorkId);
            Console.WriteLine($"Replayed readiness after restart. Same execution, {count} total attempts, {plans} plans, no second lease.");
            if (continueLease is not null) await continueLease(worker, lease);
        }
    }
}
