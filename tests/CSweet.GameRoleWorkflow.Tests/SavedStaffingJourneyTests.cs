using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.WorkManagement;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.WorkManagement;
using W = CSweet.WorkManagement.Contracts;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.Core;
using CSweet.UnitTests;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.Contracts.Core;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private sealed class StaffingCaptureAttribute : FactAttribute
    {
        public StaffingCaptureAttribute(bool live = false, bool hiring = false)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_STAFFING_CAPTURE")) ||
                live && Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODE") != "live" ||
                hiring && (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_HIRING_CAPTURE")) ||
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_URL"))))
                Skip = "Requires an isolated project capture and, for live runs, the checkpoint model.";
        }
    }

    [StaffingCapture, Trait("Category", "AgentHarness")]
    public Task Saved_returned_staffing_revises_original_request_once() => ReplayReturnedStaffingAsync(false);

    [StaffingCapture, Trait("Category", "AgentHarness")]
    public async Task Saved_completed_repair_advice_neither_duplicates_the_request_nor_proves_deployment()
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_STAFFING_CAPTURE")!));
        var saved = document.RootElement;
        await using var platform = new FreshTeamSprintPlatform();
        await platform.RestoreCloseoutAsync(saved);
        var cards = saved.GetProperty("cards").EnumerateArray().Select(r => SavedCommitment(r, platform.Gabriel.OrganizationUserId)).ToArray();
        var team = new PlanningTeam(platform, new FirstSprintModel(false), planningCard: cards.First(),
            manager: platform.SavedParticipants.Single(p => p.Role == "game-director").OrganizationUserId, restoreTeam: true);
        team.RestoreCloseout(saved, cards);
        var prior = Assert.Single(saved.GetProperty("sessions").EnumerateArray(), s =>
            s.GetProperty("IdempotencyKey").GetString()!.StartsWith("demo-repair:", StringComparison.Ordinal));
        await team.ReplayPipelineHintAsync(false, prior.GetProperty("Id").GetGuid());
        await platform.VerifySavedBuildFailureAsync(Environment.GetEnvironmentVariable("CSWEET_STAFFING_CAPTURE")!);
    }

    [StaffingCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_returned_staffing_revises_original_request_once() => ReplayReturnedStaffingAsync(true);

    [StaffingCapture(false, true), Trait("Category", "AgentHarness")]
    public Task Saved_hiring_before_estimation() => ReplayReturnedStaffingAsync(false, true);

    [StaffingCapture(true, true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_hiring_before_estimation() => ReplayReturnedStaffingAsync(true, true);

    [StaffingCapture(true, true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_hiring_after_estimation() => ReplayReturnedStaffingAsync(true, false);

    [StaffingCapture(true, true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_release_hands_off_next_sprint() => ReplayReturnedStaffingAsync(true, true, followRelease: true);

    private static async Task ReplayReturnedStaffingAsync(bool live, bool? hiresFirst = null, bool followRelease = false)
    {
        var file = Environment.GetEnvironmentVariable("CSWEET_STAFFING_CAPTURE")!;
        // Preserve PostgreSQL's exact JSON text. Serializing a parsed capture again compacts
        // assignment evidence and makes an unchanged completed delivery fail its integrity check.
        var raw = await File.ReadAllTextAsync(file);
        using var document = JsonDocument.Parse(raw);
        var saved = document.RootElement;
        var capture = JsonNode.Parse(raw)!.AsObject();
        var management = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(file, null) + "-mgmt.json"))!.AsObject();
        await using var platform = new FreshTeamSprintPlatform();
        await platform.RestoreCloseoutAsync(saved);
        var db = platform.Db;
        var cards = saved.GetProperty("cards").EnumerateArray().Select(r => SavedCommitment(r, platform.Gabriel.OrganizationUserId)).ToArray();
        var estimate = Assert.Single(cards, c => c.CorrelationId?.StartsWith("producer-estimation:") == true);
        await platform.RestoreStaffingContextAsync(management, capture, estimate.Id);
        if (live) await platform.VerifySavedBuildFailureAsync(file);
        var original = await db.ResourceChangeRequests.AsNoTracking().SingleAsync(r =>
            r.Status == CSweet.Domain.Core.ResourceChangeRequestStatus.RevisionRequested);
        Assert.Equal("Blocked", estimate.Status);
        Assert.Contains(original.Id.ToString(), estimate.BlockReason);
        Assert.Equal("Pending", saved.GetProperty("ownerHold")[0].GetProperty("Status").GetString());
        var planned = Assert.Single(await db.WorkSprints.AsNoTracking().Where(s => s.Sequence == 5).ToListAsync());
        Assert.Equal("Planned", planned.Status.ToString());
        var team = new PlanningTeam(platform, new FirstSprintModel(false), planningCard: cards.First(),
            manager: platform.SavedParticipants.Single(p => p.Role == "game-director").OrganizationUserId, restoreTeam: true);
        team.RestoreCloseout(saved, cards);
        using var technical = JsonDocument.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(file, null) + "-technical.json"));
        team.RestoreTechnicalPlanning(technical.RootElement, saved.GetProperty("captured").GetDateTimeOffset());
        await team.ConnectSavedModelsAsync(live);
        team.ConnectStaffingRecords(original.ConversationId, original.ManagerOrganizationUserId, live, saved);
        var wake = saved.GetProperty("wake")[0];
        var at = wake.GetProperty("CreatedAt").GetDateTimeOffset();
        var notification = new AgentAttentionReviewDueEvent(wake.GetProperty("SourceId").GetGuid(), at,
            at.AddMinutes(5), AgentAttentionReasons.Recovered);
        Console.WriteLine($"Capture {saved.GetProperty("captured")} sprint {planned.Sequence} staffing {original.Id}, estimate {estimate.Id}");
        Guid? accepted = null;
        for (var i = 0; i < 2; i++)
        {
            await team.StartHostsAsync();
            if (live) await team.DeliverStaffingAttentionAsync(notification);
            else await team.DeliverStaffingDecisionAsync(management["decision"]!);
            db.ChangeTracker.Clear();
            var revised = Assert.Single(await db.ResourceChangeRequests.AsNoTracking().Include(x => x.Roles)
                .Where(x => x.RevisesRequestId == original.Id).ToListAsync());
            Assert.Equal("Pending", revised.Status.ToString());
            Assert.Equal(original.ManagerOrganizationUserId, revised.ManagerOrganizationUserId);
            Assert.Equal(original.RequesterOrganizationUserId, revised.RequesterOrganizationUserId);
            Assert.Equal(new[] { "game-designer", "game-ui-ux-accessibility-designer" },
                revised.Roles.Where(r => r.ChangeKind == "Add").Select(r => r.RoleKey).Order().ToArray());
            Assert.Equal(accepted ??= revised.Id, revised.Id);
            Console.WriteLine($"Returned for independent review {revised.Id} on delivery {i + 1}");
        }
        var outgoing = Assert.Single(await db.AgentPlatformEventOutbox.AsNoTracking()
            .Where(o => o.EventType == ManagementEvents.ResourceChangeRequested).ToArrayAsync());
        var manager = platform.SavedParticipants.Single(p => p.OrganizationUserId == original.ManagerOrganizationUserId);
        Assert.Equal(manager.AgentInstallationId, outgoing.TargetInstallationId);
        var before = team.LiveCalls;
        if (live) Assert.True(before > 0);
        for (var i = 0; i < 2; i++)
        {
            await team.StartHostsAsync();
            await team.DeliverStaffingRequestAsync(manager, outgoing);
            db.ChangeTracker.Clear();
            var decision = await db.ResourceChangeRequests.AsNoTracking().SingleAsync(r => r.Id == accepted);
            Console.WriteLine($"Director {decision.Status} {decision.DecisionComment?[..Math.Min(190, decision.DecisionComment.Length)]}");
            Assert.True(decision.Status.ToString() == "Approved", decision.DecisionComment);
            Assert.Equal(manager.OrganizationUserId, decision.DecidedByOrganizationUserId);
            Assert.Single(await db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(o => o.EventType == ManagementEvents.ResourceChangeDecided).ToArrayAsync());
            if (live) Assert.Equal(before + 1, team.LiveCalls);
        }
        async Task FulfillAsync()
        {
            var hires = await platform.ContinueApprovedHiringAsync(Environment.GetEnvironmentVariable("CSWEET_HIRING_CAPTURE")!, accepted!.Value);
            await team.ConnectHiresAsync(hires, live);
            await team.StartHostsAsync();
        }
        if (hiresFirst == true)
        {
            await FulfillAsync();
            platform.UseConcurrentDispatch();
        }
        var creative = platform.SavedParticipants.Single(p => p.Role == "creative-director");
        Assert.DoesNotContain(saved.GetProperty("ProjectParticipants").EnumerateArray(), p =>
            p.GetProperty("OrganizationUserId").GetGuid() == creative.OrganizationUserId);
        Assert.Single(await db.ProjectParticipants.AsNoTracking().Where(p => p.OrganizationUserId == creative.OrganizationUserId &&
            p.WorkstreamId == platform.Project && p.RemovedAt == null).ToArrayAsync());
        Assert.Single(await db.AgentPlatformEventOutbox.AsNoTracking().Where(o => o.TargetInstallationId == creative.AgentInstallationId &&
            o.IdempotencyKey.StartsWith("project-assignment:")).ToArrayAsync());
        Assert.False(await db.ProjectParticipants.AnyAsync(p => p.OrganizationUserId == manager.OrganizationUserId));
        await team.RecoverStaffingReviewAsync(manager, saved, estimate, management["review"]!["Id"]!.GetValue<Guid>(), live);
        await team.VerifySuccessorLeaseAsync(planned.Id, live,
            live ? team.ExecuteCreativeDeliveryAsync : hiresFirst == true ? platform.CheckDesignerInputsAsync : null);
        if (hiresFirst == true)
        {
            var stages = await db.WorkStageExecutions.AsNoTracking().Where(s =>
                s.ItemExecution!.SprintExecution!.SprintId == planned.Id).ToArrayAsync();
            Assert.DoesNotContain(stages, s => s.LastOutcomeCode == "prerequisite-unavailable");
            await platform.ReportDeliveryInputsAsync(planned.Id);
            if (live)
            {
                await team.ContinueDesignIncrementAsync(planned.Id);
                var failed = (await ProjectPipelines.ReadAsync(db, platform.Organization, platform.Project, default)).Runs.First();
                bool ReviewedPipeline() => team.CallsOf(platform.Gabriel).Any(call =>
                    call.Capability == PlatformCapabilities.LlmChatStream &&
                    call.Arguments.GetRawText().Contains("deployment-repair") &&
                    call.Arguments.GetRawText().Contains(failed.CommitSha) &&
                    call.Arguments.GetRawText().Contains("directly runnable, maintained browser source"));
                Console.WriteLine($"Planning considered the retained build failure: {ReviewedPipeline()}.");
                await VerifyAggregateDeliveryAsync(platform, team, remainingCorrections: 2);
                if (followRelease) await team.VerifyPostAcceptancePickupAsync();
                Assert.True(ReviewedPipeline(), "The manager must consider the failed commit in planning.");
            }
        }
        if (hiresFirst == false) await FulfillAsync();
        Assert.Equal(2, await db.ResourceChangeRequests.AsNoTracking().CountAsync(r => r.Id == original.Id || r.RevisesRequestId == original.Id));
    }

    internal sealed partial class PlanningTeam
    {
        public void RestoreTechnicalPlanning(JsonElement states, DateTimeOffset captured)
        {
            var rows = states.EnumerateArray().ToArray();
            Assert.All(rows, r => Assert.True(r.GetProperty("UpdatedAt").GetDateTimeOffset() <= captured));
            Assert.Contains(rows, r => r.GetProperty("ExternalKey").GetString()!.StartsWith("adaptive:"));
            Assert.Single(rows, r => r.GetProperty("ExternalKey").GetString()!.StartsWith("game-stack:"));
            RestoreOperatingStates(states, technicalState);
        }

        public async Task DeliverStaffingRequestAsync(AgentCoordinationParticipant manager, CSweet.Domain.Core.AgentPlatformEventOutboxItem outgoing)
        {
            var result = await hosts[manager.OrganizationUserId].DeliverEventAsync(
                outgoing.EventType, JsonSerializer.Deserialize<JsonElement>(outgoing.DataJson), outgoing.Id);
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task DeliverStaffingDecisionAsync(JsonNode decision)
        {
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(
                decision["EventType"]!.GetValue<string>(), JsonSerializer.SerializeToElement(decision["DataJson"]),
                decision["Id"]!.GetValue<Guid>());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task DeliverStaffingAttentionAsync(AgentAttentionReviewDueEvent notification)
        {
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(
                AgentAttentionEvents.ReviewDue, notification, notification.ReviewId);
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task RecoverStaffingReviewAsync(AgentCoordinationParticipant manager, JsonElement saved,
            W.PersonalTodoItem estimate, Guid review, bool live)
        {
            var db = platform.Db;
            var runtime = platforms[manager.OrganizationUserId];
            var actor = new PersonalTodoActor(manager.OrganizationUserId, manager.AgentInstallationId);
            var org = platform.Organization;
            var auth = new ScopedActionAuthorizationService(db);
            var todo = new PersonalTodoService(db, TimeProvider.System);
            var recovery = new WorkRecoveryService(db, todo, auth, new WorkIssueService(db, auth, TimeProvider.System));
            var key = ManagerWorkRecovery.Prefix + estimate.Id.ToString("N");
            var row = saved.GetProperty("directorStates").EnumerateArray().Single(r => r.GetProperty("ExternalKey").GetString() == key);
            var receipt = JsonSerializer.Deserialize<AgentOperatingStateResponse>(row.GetProperty("PayloadJson").GetString()!, JsonSerializerOptions.Web)!;
            var facts = await recovery.ReadAsync(org, actor, new(estimate.Id), default);
            Assert.Equal("Unknown", facts.Eligibility);
            Assert.NotEqual(receipt.Payload.GetProperty("reviewedBasis").GetString(), facts.Basis);
            Console.WriteLine($"Review of original stop {facts.FailureEventId} {facts.Explanation}");
            var retries = 0;
            runtime.RegisterCapability<object, W.PersonalTodoDirectory>(W.PersonalTodoCapabilities.Read,
                    (_, ct) => todo.ListAsync(org, actor, cancellationToken: ct))
                .RegisterCapability<W.ReadWorkRecoveryRequest, W.WorkRecoveryFacts>(W.WorkRecoveryCapabilities.Read,
                    (r, ct) => recovery.ReadAsync(org, actor, r, ct))
                .RegisterCapability<W.RequeuePersonalTodoItemRequest, W.PersonalTodoItem>(W.PersonalTodoCapabilities.Requeue, async (r, ct) =>
                {
                    if (r.ItemId == estimate.Id) retries++;
                    else Assert.Equal(review, r.ItemId);
                    return await todo.RequeueAsync(org, actor, r, ct);
                })
                .RegisterCapability<W.CompletePersonalTodoItemRequest, W.PersonalTodoItem>(W.PersonalTodoCapabilities.Complete,
                    (r, ct) => todo.CompleteAsync(org, actor, r, ct))
                .RegisterCapability<W.DeferPersonalTodoItemRequest, W.PersonalTodoItem>(W.PersonalTodoCapabilities.Defer,
                    (r, ct) => todo.DeferAsync(org, actor, r, ct))
                .RegisterCapability<W.BlockPersonalTodoItemRequest, W.PersonalTodoItem>(W.PersonalTodoCapabilities.Block,
                    (r, ct) => todo.BlockAsync(org, actor, r, ct))
                .RegisterCapability<W.ClaimPersonalTodoItemRequest, W.PersonalTodoClaim>(W.PersonalTodoCapabilities.Claim, async (r, ct) =>
                {
                    // EF InMemory lacks ExecuteUpdate. Emulate lease acquisition, then use the production retained-lease read.
                    var ready = await db.CoreWorkTasks.SingleOrDefaultAsync(t => t.Id == review && t.AssignedEmployeeId == actor.OrganizationUserId &&
                        t.Status == CSweet.Domain.Core.WorkTaskStatus.Ready && (r.ItemId == null || r.ItemId == t.Id) &&
                        (r.ExpectedRevision == null || r.ExpectedRevision == t.Revision), ct);
                    if (ready is null) return new(null);
                    ready.Status = CSweet.Domain.Core.WorkTaskStatus.Running;
                    ready.ClaimEventId = r.EventId;
                    ready.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
                    ready.Revision++;
                    await db.SaveChangesAsync(ct);
                    return await todo.ClaimAsync(org, actor, r, ct);
                });
            var changed = Guid.NewGuid();
            for (var pass = 0; pass < 2; pass++)
            {
                await StartHostsAsync();
                var host = hosts[manager.OrganizationUserId];
                var discovery = await host.DeliverEventAsync(W.WorkRecoveryEvents.Changed, new { itemId = estimate.Id }, changed);
                Assert.True(discovery.Succeeded, discovery.Error);
                var ticket = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == review);
                if (pass == 0) Assert.Equal("Ready", ticket.Status.ToString());
                var run = await host.DeliverEventAsync(W.PersonalTodoEvents.Available,
                    new W.PersonalTodoAvailableEvent(actor.OrganizationUserId, ticket.BoardId!.Value, review), review);
                Assert.True(run.Succeeded, run.Error);
                db.ChangeTracker.Clear();
                var observed = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == review);
                Console.WriteLine($"Review {observed.Status} {observed.BlockReason ?? observed.WaitingReason}");
                Assert.Equal(1, retries);
                Assert.Equal("Ready", (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == estimate.Id)).Status.ToString());
            }
            var wake = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(o => o.EventType == W.PersonalTodoEvents.Available &&
                o.TargetInstallationId == platform.Gabriel.AgentInstallationId && o.IdempotencyKey.StartsWith($"personal-todo-available:{estimate.Id:N}:"));
            var notice = JsonSerializer.Deserialize<W.PersonalTodoAvailableEvent>(wake.DataJson, JsonSerializerOptions.Web)!;
            var directory = await todo.ListAsync(org, actor, cancellationToken: default);
            var resumed = directory.Boards.SelectMany(b => b.Items).Single(t => t.Id == estimate.Id);
            Assert.Equal("Ready", resumed.Status);
            Assert.True(resumed.Revision > estimate.Revision);
            // Only the deterministic callback test isolates unrelated collaboration work.
            // Live replay keeps the entire saved queue and uses the production claim policy.
            queue.FollowAutomaticRetries = live;
            if (!live) queue.Claimable = card => card.Id == estimate.Id ||
                card.CorrelationId?.StartsWith("producer-readiness:") == true;
            queue.Track(resumed);
            await StartHostsAsync();
            var first = true;
            try
            {
                await PlanAsync(() =>
                {
                    if (!first) return Task.FromResult((queue.NextWake(c => c.Id == estimate.Id ||
                        c.CorrelationId?.StartsWith("producer-readiness:") == true), Guid.NewGuid()));
                    first = false;
                    return Task.FromResult((notice, wake.Id));
                }, () => queue.Get(estimate.Id).Wait?.Dependency != null, s => !saved.GetProperty("sessions").EnumerateArray()
                    .Any(prior => prior.GetProperty("Id").GetGuid() == s.Id), false);
            }
            finally
            {
                var sprint = await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Sequence == 5);
                var items = await db.CoreWorkTasks.AsNoTracking().Where(t => t.SprintId == sprint.Id).Select(t => t.Id).ToListAsync();
                var assigned = await db.WorkItemStageAssignments.AsNoTracking().CountAsync(a => items.Contains(a.WorkItemId) && a.AgentInstallationId != null);
                var card = queue.Get(estimate.Id);
                var reason = card.Wait?.Reason ?? card.BlockReason ?? "";
                Console.WriteLine($"Sprint {sprint.Sequence} {sprint.Status}, assigned {assigned}, estimate {card.Status}: {reason[..Math.Min(reason.Length,180)]}");
                foreach (var next in sessions.Values.Where(s => !saved.GetProperty("sessions").EnumerateArray().Any(p => p.GetProperty("Id").GetGuid() == s.Id)))
                    Console.WriteLine($"New session {next.Target.Role} {next.Subject}: {next.Status}");
            }
        }

        public async Task ContinueDesignIncrementAsync(Guid sprint)
        {
            var db = platform.Db;
            var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Status == "Active");
            var scopes = WorkDeliveryService.Scopes(plan);
            var tickets = scopes.Select(s => s.TicketWorkflow!.TicketId).ToHashSet();
            var inputs = scopes.SelectMany(s => s.PredecessorItemIds).Except(tickets).ToArray();
            // An increment can span multiple sprints. Its final acceptance must wait for every
            // declared source ticket, including those outside the initially estimated capacity.
            for (var pass = 0; pass < inputs.Length; pass++)
            {
                await ContinueDesignAsync(sprint);
                for (int i = 0; i <= scopes.Count; i++)
                {
                    await platform.AdvanceDeliveryAsync();
                    if (await db.WorkSprints.AnyAsync(s => s.Id == sprint &&
                        s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Completed)) break;
                }
                await platform.ReportDeliveryInputsAsync(sprint);
                var remaining = await db.CoreWorkTasks.AsNoTracking().Where(t => inputs.Contains(t.Id) &&
                    t.Status != CSweet.Domain.Core.WorkTaskStatus.Completed).Select(t => t.Id).ToListAsync();
                if (remaining.Count == 0) return;
                Assert.Equal("Completed", (await db.WorkSprints.AsNoTracking().SingleAsync(s => s.Id == sprint)).Status.ToString());
                await StartHostsAsync();
                var previous = sessions.Values.Select(s => s.Id).ToHashSet();
                try
                {
                    await PlanAsync(() => Task.FromResult((queue.NextWake(c => c.CorrelationId is string key &&
                        (key.StartsWith("producer-planning:") || key.StartsWith("producer-readiness:") ||
                         key.StartsWith("producer-estimation:"))), Guid.NewGuid())),
                        deliverSession: s => !previous.Contains(s.Id), replayStory: false);
                }
                finally { Console.WriteLine(queue.Describe()); }
                var next = await db.WorkSprints.AsNoTracking().SingleAsync(s =>
                    s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Active);
                Assert.NotEqual(sprint, next.Id);
                Assert.True(await db.CoreWorkTasks.AnyAsync(t => t.SprintId == next.Id && remaining.Contains(t.Id)));
                Console.WriteLine($"Next design sprint {next.Sequence} active with {remaining.Count} remaining inputs.");
                sprint = next.Id;
                await VerifySuccessorLeaseAsync(sprint, true, ExecuteCreativeDeliveryAsync);
            }
            throw new InvalidOperationException("The design increment exhausted its progress bound.");
        }

        public async Task VerifyPostAcceptancePickupAsync()
        {
            var db = platform.Db;
            var previous = sessions.Values.Select(s => s.Id).ToHashSet();
            await platform.AdvanceDeliveryAsync();
            var closed = await db.WorkSprints.AsNoTracking().Where(s => s.BoardId == platform.Board &&
                s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Completed)
                .MaxAsync(s => s.Sequence);
            await StartHostsAsync();
            try
            {
                await PlanAsync(() => Task.FromResult((queue.NextWake(c => c.CorrelationId is string key &&
                    (key.StartsWith("producer-planning:") || key.StartsWith("producer-readiness:") ||
                     key.StartsWith("producer-estimation:"))), Guid.NewGuid())),
                    deliverSession: s => !previous.Contains(s.Id), replayStory: false);
            }
            finally
            {
                Console.WriteLine(queue.Describe());
                if (Environment.GetEnvironmentVariable("CSWEET_REPAIR_CAPTURE") is { Length: > 0 } capture)
                {
                    var board = await db.CoreWorkTasks.AsNoTracking().Where(t => t.BoardId == platform.Board && t.IsExecutable)
                        .Select(t => new { t.Id, t.Identifier, t.Title, t.Description, t.PlanningSpecificationJson, t.DevelopmentBriefJson,
                            t.DeliverySpecificationJson, t.SprintId, t.AssignedEmployeeId, t.Status, t.PlanningRevision }).ToListAsync();
                    await using var snapshot = new FileStream(capture + ".planning.json", FileMode.CreateNew, FileAccess.Write);
                    await JsonSerializer.SerializeAsync(snapshot, board, JsonSerializerOptions.Web);
                }
                foreach (var next in sessions.Values.Where(s => !previous.Contains(s.Id)))
                    Console.WriteLine($"Post-release coordination {next.Target.Role} {next.Subject}: {next.Status}");
            }
            var active = await db.WorkSprints.AsNoTracking().SingleAsync(s => s.BoardId == platform.Board &&
                s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Active);
            Assert.True(active.Sequence > closed);
            var work = await db.CoreWorkTasks.AsNoTracking().Where(t => t.SprintId == active.Id && t.IsExecutable)
                .Select(t => new { t.Identifier, t.Title }).ToListAsync();
            Console.WriteLine($"After acceptance sprint {active.Sequence}: " +
                string.Join(", ", work.Select(t => $"{t.Identifier} {t.Title}")));
            var output = Environment.GetEnvironmentVariable("CSWEET_REPAIR_CAPTURE");
            await VerifySuccessorLeaseAsync(active.Id, true, async (actor, first) =>
            {
                if (string.IsNullOrEmpty(output)) return;
                var author = platform.Engineer;
                var lease = actor.AgentInstallationId == author.AgentInstallationId ? first :
                    Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(author, true));
                var assignment = lease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Equal(active.Id, assignment.SprintId);
                var item = work.Single(t => t.Identifier == assignment.Identifier);
                Console.WriteLine($"Engineering lease {lease.WorkId} {item.Identifier} {item.Title}, evidence " +
                    string.Join(", ", assignment.Evidence.Select(e => e.Kind)));
                var pipeline = await ProjectPipelines.ReadAsync(db, platform.Organization, platform.Project, default);
                await using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                var ticket = await platform.ReadLeasedItemAsync(author, assignment);
                await JsonSerializer.SerializeAsync(file, new { author, lease.WorkId, lease.Payload, pipeline, work, ticket },
                    JsonSerializerOptions.Web);
            });
        }

        public async Task VerifyCorrectiveDeliveryAsync(Guid planId, W.WorkDeliveryCorrection rejection, int remainingCorrections)
        {
            var db = platform.Db;
            var findings = await db.Set<CSweet.Domain.WorkManagement.WorkDeliveryFinding>().AsNoTracking()
                .Where(f => f.PlanId == planId && f.ExecutionId == rejection.ExecutionId && f.Status == "Open")
                .ToArrayAsync();
            Assert.NotEmpty(findings);
            Assert.Equal(rejection.FindingIds.Order(), findings.Select(f => f.Id).Order());
            Assert.All(findings, f => Assert.Equal(rejection.CandidateDigest, f.CandidateDigest));
            Assert.Equal(platform.Gabriel.OrganizationUserId, rejection.OwnerOrganizationUserId);
            foreach (var finding in findings)
                Console.WriteLine($"Release correction {finding.Id}: {finding.Summary}");

            async Task DeliverChangeAsync(Guid id)
            {
                await platform.AdvanceDeliveryAsync();
                var prefix = $"delivery:{id:N}:";
                var entries = await db.AgentPlatformEventOutbox.AsNoTracking().Where(e =>
                    e.OrganizationId == platform.Organization && e.EventType == W.WorkDeliveryCapabilities.Changed &&
                    (e.TargetInstallationId == null || e.TargetInstallationId == platform.Gabriel.AgentInstallationId) &&
                    e.IdempotencyKey.StartsWith(prefix)).ToArrayAsync();
                var notice = entries.Select(e => JsonSerializer.Deserialize<W.GenericResourceEvent>(e.DataJson, JsonSerializerOptions.Web)!)
                    .OrderByDescending(e => e.Revision).First();
                Assert.Equal(id, notice.AggregateId);
                await StartHostsAsync();
                var observed = await hosts[platform.Gabriel.OrganizationUserId]
                    .DeliverEventAsync(W.WorkDeliveryCapabilities.Changed, notice, notice.EventId);
                Assert.True(observed.Succeeded, observed.Error);
                db.ChangeTracker.Clear();
            }

            async Task<W.WorkDeliveryCorrection> ReadAsync() =>
                WorkDeliveryService.Corrections(await db.WorkDeliveryPlans.AsNoTracking()
                    .SingleAsync(p => p.Id == planId)).Single(c => c.Id == rejection.Id);

            var previous = sessions.Values.Select(s => s.Id).ToHashSet();
            await DeliverChangeAsync(planId);
            var binding = await ReadAsync();
            Console.WriteLine($"Correction {binding.Id} {binding.Status}, successor {binding.FollowUpPlanId}. {binding.WaitingReason}");
            // Continue only from work the manager actually queued. A referral, missing authority,
            // or retained wait cannot substitute for completed corrective tasks and fresh acceptance.
            try
            {
                await PlanAsync(() => Task.FromResult((queue.NextWake(c => c.CorrelationId is string key &&
                    (key.StartsWith("producer-corrective-planning:") || key.StartsWith("producer-readiness:") ||
                     key.StartsWith("producer-estimation:"))), Guid.NewGuid())),
                    deliverSession: s => !previous.Contains(s.Id), replayStory: false);
            }
            finally { Console.WriteLine(queue.Describe()); }
            binding = await ReadAsync();
            Assert.True(binding.FollowUpPlanId.HasValue && binding.RemediationTaskIds is { Count: > 0 }, binding.WaitingReason);
            var sprint = await db.WorkSprints.AsNoTracking().SingleAsync(s =>
                s.BoardId == platform.Board && s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Active);
            var tasks = binding.RemediationTaskIds!.ToArray();
            Assert.True(await db.CoreWorkTasks.AnyAsync(t => t.SprintId == sprint.Id && tasks.Contains(t.Id)));
            await VerifySuccessorLeaseAsync(sprint.Id, true, ExecuteCreativeDeliveryAsync);
            await ContinueDesignAsync(sprint.Id);
            await VerifyAggregateDeliveryAsync(platform, this, binding.FollowUpPlanId, remainingCorrections);
            await DeliverChangeAsync(binding.FollowUpPlanId!.Value);
            Assert.Equal("Completed", (await ReadAsync()).Status);
            var resolved = await db.Set<CSweet.Domain.WorkManagement.WorkDeliveryFinding>().AsNoTracking()
                .Where(f => f.PlanId == planId && f.ExecutionId == rejection.ExecutionId).ToArrayAsync();
            Assert.Equal(findings.Length, resolved.Count(f => f.Status == "Resolved" &&
                rejection.FindingIds.Contains(f.Id) && !string.IsNullOrWhiteSpace(f.ResolutionEvidence)));
            Assert.DoesNotContain(resolved, f => f.Status == "Open");
            // Redeliver to a fresh host after the accepted follow-up has been recorded.
            var count = await db.WorkDeliveryPlans.CountAsync(p => p.WorkstreamId == platform.Project);
            await DeliverChangeAsync(binding.FollowUpPlanId.Value);
            var again = await ReadAsync();
            Assert.Equal("Completed", again.Status);
            Assert.Equal(binding.FollowUpPlanId, again.FollowUpPlanId);
            Assert.Equal(tasks.Order(), again.RemediationTaskIds!.Order());
            Assert.Equal(count, await db.WorkDeliveryPlans.CountAsync(p => p.WorkstreamId == platform.Project));
        }

        private FreshTeamPlanningQueue? planningAuthority;

        private async Task DeliverDesignStopAsync(Guid stage)
        {
            var db = platform.Db;
            var now = DateTimeOffset.UtcNow;
            var prior = await db.WorkstreamDecisions.AsNoTracking().Select(d => d.Id).ToListAsync();
            var director = platform.SavedParticipants.Single(p => p.Role == "game-director");
            var notice = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Recovered)
                { TriggerCategory = "work.stage-stopped", CorrelationId = stage };
            await StartHostsAsync();
            await DeliverStaffingAttentionAsync(notice);
            // The manager profile schedules recovery as a separate personal commitment.
            // Advance one ordinary review timer, never a blocked or dependency-bound wait.
            if (!await db.WorkstreamDecisions.AnyAsync(d => !prior.Contains(d.Id) && d.WorkstreamId == platform.Project) &&
                queue.NextUnblockedWake(c => c.WorkContext?.BoardId == platform.Board &&
                    c.CorrelationId?.StartsWith("producer-workflow-recovery:", StringComparison.Ordinal) == true) is { } wake)
            {
                await StartHostsAsync();
                var recovery = await hosts[platform.Gabriel.OrganizationUserId]
                    .DeliverEventAsync(W.PersonalTodoEvents.Available, wake, Guid.NewGuid());
                Assert.True(recovery.Succeeded, recovery.Error);
                Console.WriteLine($"Delivered workflow recovery for stopped stage {stage}.");
            }
            // Governance decisions are broadcast to subscribed installations. A hold, an
            // owner referral or an unanswered request is never a successful retry.
            var request = await db.WorkstreamDecisions.AsNoTracking().SingleOrDefaultAsync(d =>
                !prior.Contains(d.Id) && d.WorkstreamId == platform.Project &&
                d.RequestedByOrganizationUserId == platform.Gabriel.OrganizationUserId &&
                d.TypeKey == "video-game.management-direction.v1");
            if (request is null)
            {
                Console.WriteLine("No new planning decision after stage stop. " + queue.Describe());
                return;
            }
            Console.WriteLine($"Review request {request.Id} {request.AuthorityRuleKey} {request.Summary}");
            if (request.Status == "Pending" && request.AuthorityRuleKey == "work-planning")
            {
                await DeliverAsync(W.WorkstreamEventNames.DecisionRequestedV1, request.Revision, director);
                // DecisionRequested can queue a follow-through instead of deciding inline.
                // Only advance that authority's own ready card for this exact decision.
                if (planningAuthority?.NextUnblockedWake(c => c.Status == W.PersonalTodoStatuses.Ready &&
                    c.WorkContext?.DecisionId == request.Id && c.WorkContext.WorkstreamId == platform.Project) is { } follow)
                {
                    await StartHostsAsync();
                    var handled = await hosts[director.OrganizationUserId]
                        .DeliverEventAsync(W.PersonalTodoEvents.Available, follow, Guid.NewGuid());
                    Assert.True(handled.Succeeded, handled.Error);
                    Console.WriteLine("Planning authority follow-through " + planningAuthority.Describe());
                }
            }
            var answer = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => d.Id == request.Id);
            Console.WriteLine($"Review decision {answer.Status} {answer.SelectedOptionId} {answer.Rationale}");
            if (answer.Status == "Decided")
                await DeliverAsync(W.WorkstreamEventNames.DecisionDecidedV1, answer.Revision, platform.Gabriel);

            async Task DeliverAsync(string eventType, long revision, AgentCoordinationParticipant recipient)
            {
                var key = $"{eventType}:{request.Id:N}:{revision}";
                var outgoing = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(e =>
                    e.OrganizationId == platform.Organization && e.EventType == eventType && e.IdempotencyKey == key &&
                    (e.TargetInstallationId == null || e.TargetInstallationId == recipient.AgentInstallationId));
                var manifest = await db.AgentInstallations.AsNoTracking().Where(a => a.Id == recipient.AgentInstallationId)
                    .Select(a => a.PackageVersion!.ManifestJson).SingleAsync();
                using var package = JsonDocument.Parse(manifest);
                Assert.Contains(eventType, package.RootElement.GetProperty("events").GetProperty("subscribes")
                    .EnumerateArray().Select(e => e.GetString()));
                var data = JsonSerializer.Deserialize<W.GenericResourceEvent>(outgoing.DataJson, JsonSerializerOptions.Web)!;
                Assert.Equal(request.Id, data.AggregateId);
                await StartHostsAsync();
                var result = await hosts[recipient.OrganizationUserId].DeliverEventAsync(outgoing.EventType, data, data.EventId);
                Assert.True(result.Succeeded, result.Error);
            }
        }

        public async Task ContinueDesignAsync(Guid sprint)
        {
            var db = platform.Db;
            var run = await db.WorkSprintExecutions.SingleAsync(x => x.SprintId == sprint);
            var total = await db.WorkItemExecutions.CountAsync(e => e.SprintExecutionId == run.Id);
            var raised = new HashSet<Guid>();
            for (var i = 0; i < total * 3; i++)
            {
                await platform.PulseCloseoutAsync();
                var pending = await db.WorkItemExecutions.AsNoTracking().Include(e => e.Stages).ThenInclude(s => s.Attempts)
                    .Where(e => e.SprintExecutionId == run.Id && e.Status != CSweet.Domain.WorkManagement.WorkItemExecutionStatus.Completed)
                    .ToListAsync();
                if (pending.Count == 0) break;
                var ready = pending.SelectMany(e => e.Stages.Where(s => s.StageKey == e.CurrentStageKey && s.Attempts.Count > 0))
                    .Where(s => s.AgentInstallationId.HasValue).Select(s => s.AgentInstallationId).Distinct().ToArray();
                var handled = false;
                foreach (var id in ready)
                {
                    var actor = platform.SavedParticipants.Single(a => a.AgentInstallationId == id);
                    if (await platform.ClaimAsync(actor, true) is not { } work) continue;
                    await ExecuteCreativeDeliveryAsync(actor, work);
                    handled = true;
                    break;
                }
                if (!handled)
                {
                    var stopped = pending.SelectMany(e => e.Stages.Where(s => s.StageKey == e.CurrentStageKey &&
                        s.Traversal == e.Traversal && s.Status == CSweet.Domain.WorkManagement.WorkStageExecutionStatus.Blocked))
                        .FirstOrDefault(s => !raised.Contains(s.Id));
                    if (stopped is not null && raised.Add(stopped.Id))
                    {
                        Console.WriteLine($"Escalating stopped design stage {stopped.Id}: {stopped.LastError}");
                        await DeliverDesignStopAsync(stopped.Id);
                        continue;
                    }
                }
                Assert.True(handled, string.Join(" | ", pending.Select(e => $"{e.ItemIdentifier} {e.Status} {e.BlockedReason} " +
                    string.Join(", ", e.Stages.Select(s => $"{s.StageKey} {s.Status} {s.LastSummary}")))));
            }
            Assert.Equal(total, await db.WorkItemExecutions.CountAsync(e => e.SprintExecutionId == run.Id &&
                e.Status == CSweet.Domain.WorkManagement.WorkItemExecutionStatus.Completed));
        }

        public async Task ExecuteCreativeDeliveryAsync(AgentCoordinationParticipant worker, CSweet.Infrastructure.Setup.ClaimedAgentWork lease)
        {
            Assert.Contains(worker.Role, new[] { "creative-director", "game-designer", "game-ui-ux-accessibility-designer" });
            var assignment = lease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            await platform.PulseCloseoutAsync();
            await platform.VerifyAssignedInputsAsync(worker, assignment);
            var result = await ExecuteSavedAsync(worker, lease);
            Assert.True(result.Succeeded, result.Error);
            var outcome = result.Value!.Value.Deserialize<W.WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Console.WriteLine($"Design delivery by {worker.Role} {outcome.Disposition} {outcome.Summary} {string.Join(", ", outcome.Diagnostics)}");
            await platform.ReportExecutionAsync(lease, result);
            Assert.Equal("completed", outcome.OutcomeCode);
            var revision = outcome.Output.GetProperty("revisionId").GetGuid();
            Assert.True(await platform.Db.ArtifactRevisions.AnyAsync(r => r.Id == revision));
            var review = await platform.Db.WorkItemStageAssignments.AsNoTracking().SingleAsync(a =>
                a.WorkItemId == assignment.TaskItemId && a.StageKey == "quality");
            var reviewer = platform.SavedParticipants.Single(a => a.AgentInstallationId == review.AgentInstallationId);
            Assert.NotEqual(worker.AgentInstallationId, reviewer.AgentInstallationId);
            var execution = await platform.Db.WorkItemExecutions.AsNoTracking().SingleAsync(e =>
                e.Stages.Any(s => s.Id == assignment.StageExecutionId));
            Console.WriteLine($"Review by {reviewer.Role}: {execution.CurrentStageKey} {execution.Status} {execution.BlockedReason}");
            var qa = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(reviewer, true));
            var input = qa.Payload.Deserialize<W.WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(assignment.TaskItemId, input.TaskItemId);
            Assert.Contains(input.PriorOutcomes, previous => previous.AttemptId == outcome.AttemptId &&
                previous.Output.GetProperty("revisionId").GetGuid() == revision);
            var verification = await ExecuteSavedAsync(reviewer, qa);
            Assert.True(verification.Succeeded, verification.Error);
            var verdict = verification.Value!.Value.Deserialize<W.WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Console.WriteLine($"Independent review by {reviewer.Role} {verdict.OutcomeCode} {verdict.Summary}");
            await platform.ReportExecutionAsync(qa, verification);
            // Only the platform can send work back to the author. Consume that new lease in the
            // multi-ticket loop and still require every original execution to reach Completed.
            if (verdict.OutcomeCode is "changes_requested" or "failed" &&
                platform.SavedParticipants.Any(p => p.Role == "game-designer"))
            {
                Console.WriteLine($"Returned {execution.ItemIdentifier} for revision: {string.Join(", ", verdict.Diagnostics)}");
                return;
            }
            Assert.Equal("passed", verdict.OutcomeCode);
            await platform.PulseCloseoutAsync();
            var closed = await platform.Db.WorkItemExecutions.AsNoTracking().SingleAsync(i => i.Id == execution.Id);
            Console.WriteLine($"Reviewed {closed.ItemIdentifier} {closed.Status} {closed.CurrentStageKey} {closed.BlockedReason}");
            Assert.Equal("Completed", closed.Status.ToString());
            Assert.Equal("Completed", (await platform.Db.CoreWorkTasks.AsNoTracking()
                .SingleAsync(t => t.Id == assignment.TaskItemId)).Status.ToString());
        }

        public void ConnectStaffingRecords(Guid chat, Guid manager, bool live, JsonElement saved)
        {
            foreach (var row in saved.GetProperty("people").EnumerateArray())
                reportingManagers[row.GetProperty("Id").GetGuid()] = row.GetProperty("ReportsToOrganizationUserId").GetString();
            if (!live)
                SetModel(platform.Gabriel, "scripted", (request, _) =>
                {
                    var messages = request.GetProperty("messages");
                    if (messages[0].GetProperty("text").GetString()!.Contains("Coordinate parallel document authors"))
                    {
                        var sources = JsonSerializer.Deserialize<JsonElement>(messages[1].GetProperty("text").GetString()!);
                        Assert.Contains(sources.EnumerateArray(), s => s.GetProperty("integratesSections").GetBoolean());
                        if (messages.GetArrayLength() == 2)
                        {
                            // Excerpt of the original coordination reply. Referring to another author's
                            // future choice gave the two drafts different starting values.
                            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                                proposal = "Proposed shared boundaries - owning sections set exact numeric values once; other sections reference them by name, never duplicate a different value."
                            }) });
                        }
                        Assert.Contains("Correction 1/1", messages.EnumerateArray().Last().GetProperty("text").GetString());
                        return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                            rules = new[] { new { subject = "Initial speed", value = "420 px/s",
                                behavior = "Use one progression model. Reset to the starting speed at step one." } }
                        }) });
                    }
                    Assert.Contains("canSupportRequest", messages[0].GetProperty("text").GetString());
                    return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                        canSupportRequest = true, rationale = "Retain the current authority and staff the two remaining specialties.",
                        alternatives = new[] { "Sequence specialist work behind the Director's decision." }
                    }) });
                });
            var health = new ProjectHealthService(platform.Db, new(platform.Db, TimeProvider.System), TimeProvider.System);
            var service = new ResourceChangeService(platform.Db, new TestAuditEventWriter());
            foreach (var actor in platform.SavedParticipants)
            {
                var runtime = platforms[actor.OrganizationUserId];
                if (actor.Role == "creative-director") platform.ConnectCreativeDocuments(actor, runtime);
                if (actor == platform.Quality || actor == platform.Gabriel) platform.ConnectEvidence(runtime, actor);
                if (actor == platform.Quality || actor == platform.Gabriel || actor == platform.Victor)
                    runtime.RegisterCapability<W.ReadWorkDeliveryEvidenceRequest, W.WorkDeliveryEvidenceResponse>(
                        W.WorkDeliveryCapabilities.Evidence, (r, ct) => platform.RecoveryService.ReadEvidenceAsync(
                            platform.Organization, actor.OrganizationUserId, r, ct));
                if (actor.OrganizationUserId == manager)
                {
                    platform.ConnectStaffingManager(actor, runtime);
                    planningAuthority = new(manager, ownerName: actor.DisplayName) { AllowBlock = true };
                    planningAuthority.Connect(runtime, manager);
                    planningAuthority.ConnectScheduling(runtime);
                    // Use one operating-state store from capacity review through sprint reporting.
                    // Replacing the store with just the retry receipt loses the signed-in Producer.
                    var directorStates = saved.GetProperty("directorStates");
                    RestoreOperatingStates(directorStates, new OperatingStateFixture(runtime));
                    var preferences = directorStates.EnumerateArray().Single(r =>
                        r.GetProperty("ExternalKey").GetString()!.StartsWith("director-ceo-reporting", StringComparison.Ordinal));
                    var chatId = JsonSerializer.Deserialize<JsonElement>(preferences.GetProperty("PayloadJson").GetString()!)
                        .GetProperty("payload").GetProperty("ConversationId").GetGuid();
                    var messages = new Dictionary<string, CommunicationMessage>();
                    runtime.RegisterCapability<JsonElement, CommunicationMessage>(CommunicationCapabilities.MessageSend, (r, _) =>
                    {
                        // Capture outbound reports in memory. Never contact a real chat in a replay.
                        Assert.Equal(chatId, r.GetProperty("chatId").GetGuid());
                        var key = r.GetProperty("idempotencyKey").GetString()!;
                        var text = r.GetProperty("content").GetString()!;
                        if (!messages.TryGetValue(key, out var report))
                            messages[key] = report = new(Guid.NewGuid(), messages.Count, chatId, actor.OrganizationUserId,
                                actor.DisplayName, "Agent", text, DateTimeOffset.UtcNow);
                        return Task.FromResult(report);
                    });
                    if (!live)
                        SetModel(actor, "scripted", (request, _) =>
                        {
                            var system = request.GetProperty("messages")[0].GetProperty("text").GetString()!;
                            if (system.Contains("Review the actual blocked work"))
                                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                                    action = "Retry", reason = "The package has changed since the original failure. Recheck the authorized estimate once."
                                }) });
                            Assert.Contains("approveAsSubmitted", system);
                            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                                approveAsSubmitted = true, reason = "Only the two specialist coverage gaps remain.", requiredChanges = Array.Empty<string>()
                            }) });
                        });
                    runtime.RegisterCapability<Wire.ResourceChangeDecisionRequest, Wire.ResourceChangeRequestResponse>(
                        PlatformCapabilities.ResourceChangeDecide, (request, ct) =>
                            service.DecideForInstallationAsync(platform.Organization, actor.AgentInstallationId, request, ct));
                }
                runtime.RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                    (request, ct) => health.ReadIncidentsAsync(platform.Organization, actor.OrganizationUserId, request, ct));
                runtime.RegisterCapability<CreateCommunicationChat, object>(CommunicationCapabilities.ChatCreate,
                    (request, _) =>
                    {
                        Assert.Equal(platform.Gabriel.OrganizationUserId, actor.OrganizationUserId);
                        Assert.True(request.IsDirect && request.IsPrivate);
                        Assert.Equal(manager, Assert.Single(request.ParticipantOrganizationUserIds));
                        return Task.FromResult<object>(new { chat = new { id = chat } });
                    });
                runtime.RegisterCapability<Wire.ResourceChangeReadRequest, Wire.ResourceChangeReadResponse>(
                    PlatformCapabilities.ResourceChangeRead, (request, ct) =>
                        service.ReadForInstallationAsync(platform.Organization, actor.AgentInstallationId, request, ct));
                runtime.RegisterCapability<Wire.ResourceChangeProposalRequest, Wire.ResourceChangeRequestResponse>(
                    PlatformCapabilities.ResourceChangePropose, (request, ct) =>
                        service.ProposeAsync(platform.Organization, actor.AgentInstallationId, request, ct));
            }
        }
    }
}

internal sealed partial class FreshTeamSprintPlatform
{
    public async Task RestoreStaffingContextAsync(JsonObject supplement, JsonObject capture, Guid estimate)
    {
        RestoreTables(JsonSerializer.SerializeToElement(new
        {
            ResourceChangeRequests = capture["requests"], ResourceChangeRoles = capture["changes"],
            ProjectIncidents = capture["incidents"],
            WorkBoards = supplement["boardRows"], WorkBoardColumns = supplement["columns"],
            CoreWorkTasks = new[] { supplement["review"], capture["cards"]!.AsArray().Single(c => c!["Id"]!.GetValue<Guid>() == estimate) },
            WorkItemActivities = supplement["failures"], CoreConversations = new[] { supplement["conversation"] },
            ConversationParticipants = supplement["participants"]
        }));
        // Model the package change only in the in-memory test host. Keep the saved authority,
        // failed revision, cards and reporting relationship. The recovery service derives eligibility.
        foreach (var original in supplement["originalBindings"]!.AsArray())
        {
            var installation = await Db.AgentInstallations.Include(i => i.PackageVersion).SingleAsync(i => i.Id == original!["Id"]!.GetValue<Guid>());
            var updated = original!["Version"]!.GetValue<string>() != installation.PackageVersion!.Version;
            installation.RevisionNumber = original["RevisionNumber"]!.GetValue<int>() + (updated ? 1 : 0);
            installation.IsEnabled = true;
            installation.RevisionStatus = CSweet.Domain.Setup.PluginRevisionStatus.Active;
            installation.SetupState = Enum.Parse<CSweet.Domain.Setup.PluginSetupState>(original["SetupState"]!.GetValue<string>());
            installation.PackageVersion.ImportedAt = updated ? DateTimeOffset.UtcNow : original["ImportedAt"]!.GetValue<DateTimeOffset>();
        }
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
    }

    public Task<JsonElement> ReadLeasedItemAsync(AgentCoordinationParticipant actor, W.WorkExecutionAssignment assignment) =>
        InvokeAsync(actor, CSweet.Contracts.WorkManagement.WorkItemActions.Read,
            JsonSerializer.SerializeToElement(new W.WorkItemReference(assignment.BoardId, assignment.TaskItemId), JsonSerializerOptions.Web));

    public async Task VerifySavedBuildFailureAsync(string capture)
    {
        var prefix = Path.ChangeExtension(capture, null);
        using var registration = JsonDocument.Parse(await File.ReadAllTextAsync(prefix + "-build.json"));
        RestoreTables(registration.RootElement);
        using var software = JsonDocument.Parse(await File.ReadAllTextAsync(prefix + "-software.json"));
        RestoreTables(software.RootElement);
        var officeCapture = prefix + "-office.json";
        if (File.Exists(officeCapture))
        {
            using var office = JsonDocument.Parse(await File.ReadAllTextAsync(officeCapture));
            RestoreTables(office.RootElement);
        }
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        var snapshot = await ProjectPipelines.ReadAsync(Db, Organization, Project, default);
        var failed = snapshot.Runs.First();
        var pipeline = await Db.Set<CSweet.Domain.WorkManagement.ProjectPipeline>().SingleAsync(p =>
            p.WorkstreamId == Project && p.RepositoryId == failed.RepositoryId && p.Status == "Active");
        var attempt = await Db.Set<CSweet.Domain.WorkManagement.ProjectBuildAttempt>()
            .Where(a => a.RunId == failed.Id).OrderByDescending(a => a.Retry).FirstAsync();
        var files = RepositoryBuild.Files(await File.ReadAllBytesAsync(prefix + "-input.zip"));
        Assert.Equal(attempt.SourceDigest, RepositoryBuild.Manifest(files));
        // Compute lockfile identities without adding a declaration to the saved commit.
        // Software approval cannot establish a guest, and a guest cannot approve a dependency.
        var dependencies = RepositoryBuild.Inventory(new(1, [], []), files);
        Assert.NotEmpty(dependencies);
        var reviews = new SoftwareReviews(Db, Organization, Project, TimeProvider.System.GetUtcNow());
        Assert.True(await reviews.CoveredAsync(attempt.Id, dependencies, default));
        var guests = await RepositoryPipelineReview.GuestsAsync(Db, pipeline, default);
        if (File.Exists(officeCapture))
        {
            var guest = Assert.Single(guests);
            Assert.Equal(W.RepositoryPipelineRules.OfficeNodeStatic, guest.ManagedBuild);
            Assert.Empty(guest.Software);
            var source = RepositoryBuild.TransferArchive(files);
            var index = (source.Length + OfficeNodeBuild.Chunk - 1) / OfficeNodeBuild.Chunk;
            var job = OfficeNodeBuild.Create(Guid.NewGuid(), attempt.Id, source, index);
            var authorized = await Db.ComputeProjectPackages.AsNoTracking().SingleAsync(x =>
                x.OrganizationId == Organization && x.WorkstreamId == Project);
            var pins = JsonSerializer.Deserialize<CSweet.Compute.Contracts.ComputeNodePackage[]>(
                authorized.PinsJson, CSweet.Compute.Contracts.ComputeProtocol.Json)!;
            Assert.NotEmpty(job.NodeDependencies!.Packages);
            Assert.Empty(job.NodeDependencies.Packages.Except(pins));
            Console.WriteLine($"Restore matches {job.NodeDependencies.Packages.Count} saved package pins.");
        }
        Console.WriteLine($"Confirmed coverage of {dependencies.Length} lockfile identities against retained decisions.");
        var binding = ProjectPipelines.Definition(pipeline).Execution!;
        var check = RepositoryPipelineReview.Validate(files, binding.Path, pipeline.WebRoot!, guests);
        Assert.False(check.Succeeded);
        Assert.Equal(attempt.Diagnostic, check.DiagnosticExcerpt);
        Console.WriteLine($"Reproduced {failed.CommitSha} {attempt.SourceDigest}: {check.DiagnosticExcerpt} Verified guests {guests.Length}.");
    }

    public async Task ReportDeliveryInputsAsync(Guid sprint)
    {
        var tasks = await Db.CoreWorkTasks.AsNoTracking().Where(t => t.BoardId == Board).ToDictionaryAsync(t => t.Id);
        string Describe(Guid id) => tasks.TryGetValue(id, out var t)
            ? $"{t.Identifier} {t.Status} {(t.SprintId == sprint ? "in sprint" : t.SprintId?.ToString() ?? "backlog")}"
            : id.ToString();
        var current = await Db.WorkSprints.AsNoTracking().SingleAsync(s => s.Id == sprint);
        Console.WriteLine($"Delivery sprint {current.Sequence} {current.Status}");
        foreach (var p in await Db.WorkDeliveryPlans.AsNoTracking().Where(p => p.Status == "Active").ToListAsync())
        foreach (var s in WorkDeliveryService.Scopes(p).Where(s => s.TicketWorkflow != null))
            Console.WriteLine($"Delivery {p.Name} {s.Scope} {Describe(s.TicketWorkflow!.TicketId)} needs " +
                string.Join(", ", s.PredecessorItemIds.Select(Describe)));
    }

    public async Task CheckDesignerInputsAsync(AgentCoordinationParticipant firstWorker,
        CSweet.Infrastructure.Setup.ClaimedAgentWork firstLease)
    {
        var author = SavedParticipants.Single(p => p.Role == "game-designer");
        var work = author == firstWorker ? firstLease : await ClaimAsync(author);
        Assert.NotNull(work);
        await PulseCloseoutAsync();
        var assignment = work.Payload.Deserialize<W.WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await VerifyAssignedInputsAsync(author, assignment);
        var note = Assert.Single(assignment.Evidence, e => e.Kind == "delivery.draft-guidance.v1");
        var all = await Db.WorkItemComments.AsNoTracking().Where(c => c.OrganizationId == Organization &&
            c.Kind == note.Kind).ToArrayAsync();
        var own = Assert.Single(all, c => c.WorkItemId == assignment.TaskItemId);
        Assert.Equal(Gabriel.AgentInstallationId, own.AuthorSubjectId);
        Assert.Equal(own.Body, note.Value);
        Assert.Contains("one progression model", note.Value);
        Assert.Contains("420 px/s", note.Value);
        Assert.DoesNotContain("owning sections set exact numeric values", note.Value);
        var authors = await Db.CoreWorkTasks.AsNoTracking().Where(t => t.BoardId == Board &&
            (t.Identifier.EndsWith("-38") || t.Identifier.EndsWith("-47"))).Select(t => t.Id).ToArrayAsync();
        Assert.Equal(2, authors.Length);
        Assert.All(authors, id => Assert.Single(all, c => c.WorkItemId == id));
        Assert.Equal(all.Length, all.Select(c => c.WorkItemId).Distinct().Count());
        Assert.All(all, c => Assert.Equal(own.Body, c.Body));
    }

    private async Task VerifyCorrectionEvidenceAsync(W.WorkExecutionAssignment assignment)
    {
        var parents = await Db.WorkDeliveryPlans.AsNoTracking()
            .Where(p => p.WorkstreamId == Project && p.Status == "Paused").ToArrayAsync();
        var linked = parents.SelectMany(WorkDeliveryService.Corrections).SingleOrDefault(c =>
            c.Status == "Assigned" && c.RemediationTaskIds?.Contains(assignment.TaskItemId) == true);
        if (linked?.SourceItemIds is not { Count: > 0 } sources) return;
        Assert.DoesNotContain(assignment.Evidence, e => e.Kind == "delivery.draft-guidance.v1");
        var execution = await Db.WorkDeliveryExecutions.AsNoTracking().SingleAsync(e => e.Id == linked.ExecutionId);
        var prior = WorkDeliveryService.Candidate(execution)!;
        Assert.Equal(linked.CandidateDigest, prior.Digest);
        var retained = prior.Documents.Select(d => d.ItemId).ToHashSet();
        var ids = linked.RemediationTaskIds!.Concat(sources).ToArray();
        var rows = await Db.CoreWorkTasks.AsNoTracking().Where(t => ids.Contains(t.Id)).ToArrayAsync();
        var dependencies = rows.ToDictionary(t => t.Id, t =>
            WorkDeliveryService.Decode<W.WorkItemDeliverySpecification>(t.DeliverySpecificationJson!).DependencyItemIds);
        var replacements = linked.RemediationTaskIds!.ToDictionary(
            id => Assert.Single(dependencies[id].Intersect(sources)));
        var original = Assert.Single(replacements, pair => pair.Value == assignment.TaskItemId).Key;
        var current = dependencies[original].Where(retained.Contains)
            .Select(id => replacements.GetValueOrDefault(id, id)).ToArray();
        var documents = assignment.Evidence.Where(e => e.Kind == "dependency-document.v1")
            .Select(e => JsonSerializer.Deserialize<JsonElement>(e.Value).GetProperty("sourceWorkItemId").GetGuid()).ToArray();
        Assert.Equal(current.Append(original).Order(), documents.Order());
        foreach (var id in current)
        {
            Assert.Contains(await Db.WorkItemDependencies.AsNoTracking().Where(d => d.WorkItemId == assignment.TaskItemId)
                .ToListAsync(), edge => edge.DependsOnWorkItemId == id);
            await WorkArtifactRepositoryInput.RequireReviewedInputAsync(Db,
                await Db.WorkBoards.SingleAsync(b => b.Id == assignment.BoardId), id, assignment.Evidence, default);
        }
        Console.WriteLine($"Correction {assignment.Identifier} retained its source and {current.Length} reviewed inputs, " +
            $"{current.Count(replacements.ContainsValue)} replacements.");
    }

    public async Task VerifyAssignedInputsAsync(AgentCoordinationParticipant actor, W.WorkExecutionAssignment assignment)
    {
        await VerifyCorrectionEvidenceAsync(assignment);
        if (actor.Role != "game-designer") return;
        var inputs = assignment.Evidence.Where(e => e.Kind is "artifact-revision" or "dependency-document.v1").ToArray();
        Assert.NotEmpty(inputs);
        var receipts = assignment.Evidence.Where(e => e.Kind == "dependency-quality.v1")
            .Select(e => JsonSerializer.Deserialize<JsonElement>(e.Value)).ToArray();
        Assert.Equal(inputs.Count(e => e.Kind == "dependency-document.v1"), receipts.Length);
        foreach (var source in inputs)
        {
            var data = JsonSerializer.Deserialize<JsonElement>(source.Value);
            Assert.True(W.WorkArtifactDelivery.TryRead(data, out var reference));
            if (source.Kind == "dependency-document.v1")
            {
                var receipt = Assert.Single(receipts, x => x.GetProperty("sourceWorkItemId").GetGuid() ==
                    data.GetProperty("sourceWorkItemId").GetGuid());
                Assert.Equal(reference!.ArtifactId, receipt.GetProperty("artifactId").GetGuid());
                Assert.Equal(reference.RevisionId, receipt.GetProperty("revisionId").GetGuid());
                Assert.Equal(reference.Sha256, receipt.GetProperty("sha256").GetString());
                var reviewId = receipt.GetProperty("stageExecutionId").GetGuid();
                var attemptId = receipt.GetProperty("attemptId").GetGuid();
                var review = await Db.WorkExecutionAttempts.AsNoTracking().SingleAsync(a =>
                    a.Id == attemptId && a.StageExecutionId == reviewId);
                var outcome = JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(review.ResultJson!, JsonSerializerOptions.Web)!;
                Assert.Equal("passed", outcome.OutcomeCode);
                Assert.Equal("passed", receipt.GetProperty("outcomeCode").GetString());
                Assert.Equal(reference.RevisionId, outcome.Output.GetProperty("revisionId").GetGuid());
                Console.WriteLine($"Independent review {attemptId} passed for dependency {reference.RevisionId}.");
            }
            Task<Guid?> PinAsync(Guid runtime) => WorkOrchestrator.AssignedPrerequisiteAsync(Db, Organization,
                actor.OrganizationUserId, actor.AgentInstallationId, reference!.ArtifactId, clock.GetUtcNow(), default, runtime);
            Assert.Null(await PinAsync(Guid.NewGuid()));
            Assert.Equal(reference!.RevisionId, await PinAsync(session.RuntimeInstanceId));
            await InvokeAsync(actor, PlatformCapabilities.ArtifactRead, JsonSerializer.SerializeToElement(new { artifactId = reference.ArtifactId }));
            Console.WriteLine($"Verified {source.Kind} {reference.RevisionId} with the leased runtime only.");
        }
    }

    public void ConnectCreativeDocuments(AgentCoordinationParticipant worker, AgentTestRuntime runtime)
    {
        foreach (var action in new[] { PlatformCapabilities.ArtifactCreate, PlatformCapabilities.ArtifactSubmit })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(worker, action, input));
    }

    public void ConnectStaffingManager(AgentCoordinationParticipant manager, AgentTestRuntime runtime)
    {
        foreach (var action in new[] { PlatformCapabilities.TeamRosterReadV2, PlatformCapabilities.WorkstreamRead,
            CSweet.Contracts.WorkManagement.WorkBoardActions.Read, CSweet.Contracts.WorkManagement.WorkFlowMetricActions.Read })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(manager, action, input));
    }
}
