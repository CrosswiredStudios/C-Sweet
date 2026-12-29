using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class PersonalTodoServiceTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task SharedManagerRecoveryResumesRetainedNativeWorkWithoutRecreatingItOrHoldingUnrelatedWork()
        => RunManagerRecoveryAsync(null);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Ready")]
    [InlineData("Running")]
    [InlineData("Completed")]
    public Task EscalatedReviewClosesAfterSourceRecoversWithoutAnotherSourceRetry(string status)
        => RunManagerRecoveryAsync(status);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("ChangedManager")]
    [InlineData("RepeatedFailure")]
    [InlineData("DifferentTarget")]
    public Task EscalationCleanupRespectsOwnershipFailureStopsAndSourceBinding(string guard)
        => RunManagerRecoveryAsync("Ready", guard);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(null)]
    [InlineData("DifferentCommit")]
    [InlineData("Unfinished")]
    [InlineData("DifferentDecision")]
    public Task Only_a_verified_retest_retires_the_obsolete_routing_question_once(string? guard) =>
        RunManagerRecoveryAsync("Cancelled", guard);

    private static async Task RetainRetestAsync(CSweetDbContext db, Setup setup, CSweet.Domain.Core.WorkTask task, string? guard)
    {
        var org = setup.Organization.Id;
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = Guid.NewGuid(),
            ManagerOrganizationUserId = setup.Agent.Id, TeamId = Guid.NewGuid(), Key = "TEST", Name = "QA" };
        var commit = new string('a', 40);
        var ticket = new CSweet.Domain.Core.WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Status = guard == "Unfinished" ? WorkTaskStatus.Running : WorkTaskStatus.Completed, MergeCommitSha = commit };
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = run.Id, WorkItemId = ticket.Id,
            Status = WorkItemExecutionStatus.Completed };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = "quality",
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "passed" };
        var now = DateTimeOffset.UtcNow;
        var blocked = new Wire.WorkExecutionOutcomeV1(stage.Id, Guid.NewGuid(), "Blocked", "blocked", "Missing observation",
            JsonSerializer.SerializeToElement(new { }), [new("commit", "Tested", commit)], [AgentTicketFeedback.DecisionRequiredDiagnostic]);
        var passed = new Wire.WorkExecutionOutcomeV1(stage.Id, Guid.NewGuid(), "Completed", "passed", "Verified",
            JsonSerializer.SerializeToElement(new Wire.WorkDeliveryReviewResult(commit, true, "Verified", [], [])),
            [new("commit", "Tested", guard == "DifferentCommit" ? new string('b', 40) : commit)], []);
        stage.Attempts.Add(new() { Id = blocked.AttemptId, Attempt = 1, Status = WorkExecutionAttemptStatus.Completed,
            CompletedAt = now.AddMinutes(-5), ResultJson = JsonSerializer.Serialize(blocked) });
        stage.Attempts.Add(new() { Id = passed.AttemptId, Attempt = 3, Status = WorkExecutionAttemptStatus.Completed,
            CompletedAt = now, ResultJson = JsonSerializer.Serialize(passed) });
        var decision = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = org,
            WorkstreamId = board.WorkstreamId!.Value, RequestedByInstallationId = setup.Agent.AgentInstallationId,
            RequestedByOrganizationUserId = setup.Agent.Id, DecidedByOrganizationUserId = setup.FirstManager.Id,
            Status = "Decided", UpdatedAt = now.AddMinutes(-4), TypeDataJson = JsonSerializer.Serialize(new
            {
                contract = RequirementDecisions.Contract,
                facts = new { boardId = board.Id, workItemId = guard == "DifferentDecision" ? Guid.NewGuid() : ticket.Id,
                    stageId = stage.Id, latestOutcome = blocked }
            }) };
        task.PersonalWorkContextJson = JsonSerializer.Serialize(new Wire.PersonalTodoWorkContext(board.WorkstreamId,
            null, board.Id, ticket.Id, DecisionId: decision.Id));
        task.CreatedByOrganizationUserId = setup.Agent.Id;
        task.CreationIdempotencyKey = $"requirement-action:v1:{task.Id:N}";
        task.CorrelationId = null;
        task.BlockReason = "This Producer personal commitment has no supported authoritative correlation.";
        task.CreatedAt = now.AddMinutes(-3);
        task.UpdatedAt = now.AddMinutes(-2);
        db.AddRange(board, ticket, run, item, stage, decision);
        await db.SaveChangesAsync();
    }

    private static async Task RunManagerRecoveryAsync(string? recoveredStatus, string? guard = null)
    {
        await using var db = CreateDb(); var setup = Seed(db);
        setup.FirstManager.EmployeeType = EmployeeType.Agent;
        setup.FirstManager.AgentInstallationId = Guid.NewGuid();
        await db.SaveChangesAsync();
        var service = new PersonalTodoService(db, TimeProvider.System);
        var actor = new PersonalTodoActor(setup.FirstManager.Id, setup.FirstManager.AgentInstallationId);
        var retained = await service.AddAsync(setup.Organization.Id, actor, Add("Retained project planning", "retained", setup.Agent.Id));
        var independent = await service.AddAsync(setup.Organization.Id, actor, Add("Independent work", "independent", setup.Agent.Id));
        var task = await db.CoreWorkTasks.SingleAsync(x => x.Id == retained.Id);
        task.Status = WorkTaskStatus.Running;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await AgentTicketFeedback.RecordFailureAsync(db, task, setup.Agent.AgentInstallationId!.Value,
                $"old-attempt-{attempt}", "agent-failure:v1;code=agent.invalid_operation", true, DateTimeOffset.UtcNow.AddSeconds(attempt), default);
            await db.SaveChangesAsync();
        }
        var states = new Dictionary<string, AgentOperatingStateResponse>();
        // EF InMemory cannot ExecuteUpdate. Script only the atomic lease acquisition.
        // Use the service's real retained-claim read, transitions, grants and outboxes.
        async Task<Wire.PersonalTodoClaim> Claim(PersonalTodoActor claimant, Wire.ClaimPersonalTodoItemRequest r, CancellationToken ct)
        {
            var ready = await db.CoreWorkTasks.SingleOrDefaultAsync(t => t.AssignedEmployeeId == claimant.OrganizationUserId &&
                t.Status == WorkTaskStatus.Ready && (r.ItemId == null || r.ItemId == t.Id) &&
                (r.ExpectedRevision == null || r.ExpectedRevision == t.Revision), ct);
            if (ready is null) return new(null);
            ready.Status = WorkTaskStatus.Running;
            ready.ClaimEventId = r.EventId;
            ready.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
            ready.Revision++;
            await db.SaveChangesAsync(ct);
            return await service.ClaimAsync(setup.Organization.Id, claimant, r, ct);
        }
        var completions = new List<Guid>();
        var auth = new ScopedActionAuthorizationService(db);
        var cases = new WorkIssueService(db, auth, TimeProvider.System);
        var runtime = new AgentTestRuntime()
            .RegisterCapability<Wire.ReadWorkRecoveryRequest, Wire.WorkRecoveryFacts>(Wire.WorkRecoveryCapabilities.Read,
                (r, ct) => new WorkRecoveryService(db, service, auth, cases).ReadAsync(setup.Organization.Id, actor, r, ct))
            .RegisterCapability<Wire.ClaimPersonalTodoItemRequest, Wire.PersonalTodoClaim>(Wire.PersonalTodoCapabilities.Claim,
                (r, ct) => Claim(actor, r, ct))
            .RegisterCapability<Wire.BlockPersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Block,
                (r, ct) => service.BlockAsync(setup.Organization.Id, actor, r, ct))
            .RegisterCapability<Wire.CompletePersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Complete,
                async (r, ct) => {
                    var result = await service.CompleteAsync(setup.Organization.Id, actor, r, ct);
                    completions.Add(result.Id);
                    return result;
                })
            .RegisterCapability<object, Wire.PersonalTodoDirectory>(Wire.PersonalTodoCapabilities.Read,
                (_, ct) => service.ListAsync(setup.Organization.Id, actor, cancellationToken: ct))
            .RegisterCapability<Wire.AddPersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Add,
                (r, ct) => service.AddAsync(setup.Organization.Id, actor, r, ct))
            .RegisterCapability<Wire.RequeuePersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Requeue,
                (r, ct) => service.RequeueAsync(setup.Organization.Id, actor, r, ct))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite, (r, _) => {
                var now = DateTimeOffset.UtcNow;
                var saved = new AgentOperatingStateResponse(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion, r.Status,
                    r.SourceRevisions, r.ConditionCodes, r.DecisionFingerprint, r.OpenCommitmentCorrelations, r.AttentionReviewId,
                    r.Payload, (states.GetValueOrDefault(r.StateKey)?.Revision ?? 0) + 1, now, now);
                states[r.StateKey] = saved; return Task.FromResult(saved);
            });
        var context = runtime.CreateContext(setup.Organization.Id.ToString(), setup.FirstManager.AgentInstallationId.ToString()!,
            new(setup.FirstManager.Id.ToString(), "Manager", null, null, null, [], null, null, null));
        var manager = new NativeRecoveryManager { Escalate = recoveredStatus is not null };
        AgentTestHost Host() => new(manager, runtime, context.Identity, setup.Organization.Id.ToString(), setup.FirstManager.AgentInstallationId.ToString()!);
        var delivery = Guid.NewGuid();
        await Host().DeliverEventAsync(Wire.WorkRecoveryEvents.Changed, new { itemId = retained.Id }, delivery);
        await Host().DeliverEventAsync(Wire.WorkRecoveryEvents.Changed, new { itemId = retained.Id }, delivery);
        var directory = await service.ListAsync(setup.Organization.Id, actor);
        var recovery = Assert.Single(directory.Boards.Single(b => b.OwnerOrganizationUserId == setup.FirstManager.Id).Items);
        Assert.Equal(retained.Id, recovery.WorkContext!.WorkItemId);
        Assert.Null(recovery.WorkContext.BoardId); // A native task is not a standard project board.
        var overview = new OverviewIssueReader(db, service, new(db, service, TimeProvider.System, new(db, service, auth, cases)),
            new ExecutiveDecisionService(db, new ChatTurnService(db)), new(db, new(db, TimeProvider.System), TimeProvider.System), cases);
        var cards = await overview.ReadAsync(setup.Organization.Id, actor, false, default);
        Assert.Empty(cards.UserActions);
        var blocker = Assert.Single(cards.Team);
        Assert.Equal("work:" + retained.Id.ToString("N"), blocker.Key);
        Assert.Equal(new[] { retained.Id, recovery.Id }.Order(), blocker.AffectedWork.Select(w => w.ItemId).Order());
        Assert.False(Assert.Single(blocker.Work).CanRetry);
        if (recoveredStatus is not null)
        {
            var org = setup.Organization.Id;
            var wake = new Wire.PersonalTodoAvailableEvent(actor.OrganizationUserId, recovery.BoardId, recovery.Id);
            async Task Deliver(Guid eventId)
            {
                var result = await Host().DeliverEventAsync(Wire.PersonalTodoEvents.Available, wake, eventId);
                Assert.True(result.Succeeded, result.Error);
            }
            await Deliver(Guid.NewGuid());
            var tracker = await db.CoreWorkTasks.SingleAsync(x => x.Id == recovery.Id);
            Assert.Equal(WorkTaskStatus.Blocked, tracker.Status);
            var blockedRevision = tracker.Revision;
            await service.ReconcileAsync();
            Assert.Equal(blockedRevision, tracker.Revision);
            Assert.Equal(WorkTaskStatus.Blocked, task.Status);
            Assert.NotEmpty((await overview.ReadAsync(org, actor, false, default)).Team);

            if (recoveredStatus == "Cancelled")
                await RetainRetestAsync(db, setup, task, guard);
            else
                await service.RequeueAsync(org, actor, new(retained.Id, task.Revision, "independent-recovery"));
            if (recoveredStatus is "Running" or "Completed")
            {
                var employee = new PersonalTodoActor(setup.Agent.Id, setup.Agent.AgentInstallationId);
                var claimId = Guid.NewGuid();
                var claim = await Claim(employee, new(claimId, "claim-original") { ItemId = retained.Id, ExpectedRevision = task.Revision }, default);
                Assert.Equal(retained.Id, claim.Item?.Id);
                if (recoveredStatus == "Completed")
                    await service.CompleteAsync(org, employee, new(retained.Id, claimId, claim.Item!.Revision, "Staffing reconciled", "done"));
            }
            if (guard == "ChangedManager") setup.Agent.ReportsToOrganizationUserId = setup.SecondManager.Id;
            if (guard == "RepeatedFailure") tracker.BlockReason = AgentTicketFeedback.RepeatedIssuePrefix + "Review delivery failed";
            if (guard == "DifferentTarget") tracker.PersonalWorkContextJson = System.Text.Json.JsonSerializer.Serialize(
                recovery.WorkContext with { WorkItemId = independent.Id }, System.Text.Json.JsonSerializerOptions.Web);
            await db.SaveChangesAsync();
            var originalRevision = task.Revision;
            db.ChangeTracker.Clear();
            service = new PersonalTodoService(db, TimeProvider.System);
            tracker = await db.CoreWorkTasks.SingleAsync(x => x.Id == recovery.Id);
            var prefix = $"personal-todo-available:{tracker.Id:N}:dependency-";
            await service.ReconcileAsync();
            await service.ReconcileAsync();
            if (guard != null)
            {
                Assert.Equal(WorkTaskStatus.Blocked, tracker.Status);
                Assert.Equal(blockedRevision, tracker.Revision);
                Assert.False(await db.AgentPlatformEventOutbox.AnyAsync(x => x.IdempotencyKey.StartsWith(prefix)));
                return;
            }
            Assert.Equal(WorkTaskStatus.Ready, tracker.Status);
            var notice = Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.IdempotencyKey.StartsWith(prefix)).ToListAsync());
            Assert.Equal(setup.FirstManager.AgentInstallationId, notice.TargetInstallationId);
            Assert.Empty((await overview.ReadAsync(org, actor, false, default)).Team);
            Assert.Equal(wake, System.Text.Json.JsonSerializer.Deserialize<Wire.PersonalTodoAvailableEvent>(notice.DataJson));
            await Deliver(notice.Id);
            await Deliver(notice.Id);
            await service.ReconcileAsync();
            Assert.Equal(WorkTaskStatus.Completed, tracker.Status);
            Assert.Equal(recovery.Id, Assert.Single(completions));
            task = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == retained.Id);
            Assert.Equal(recoveredStatus, task.Status.ToString());
            Assert.Equal(originalRevision + (recoveredStatus == "Cancelled" ? 1 : 0), task.Revision);
            if (recoveredStatus == "Cancelled")
                Assert.Single(await db.WorkItemActivities.Where(a => a.WorkItemId == task.Id && a.EventType == "work.investigation.superseded").ToListAsync());
            Assert.Equal(1, manager.Assessments);
            Assert.Equal(recoveredStatus == "Cancelled" ? 4 : 3, await db.CoreWorkTasks.CountAsync());
            var cleared = await overview.ReadAsync(org, actor, false, default);
            Assert.Empty(cleared.UserActions);
            Assert.Empty(cleared.Team);
            return;
        }
        await ManagerWorkRecovery.HandleAsync(manager, recovery, context, default);
        Assert.NotNull(await ManagerWorkRecovery.HandleAsync(manager, recovery, context, default));
        Assert.Equal(1, manager.Assessments);
        directory = await service.ListAsync(setup.Organization.Id, actor);
        var source = directory.Boards.Single(b => b.OwnerOrganizationUserId == setup.Agent.Id).Items;
        Assert.Equal(Wire.PersonalTodoStatuses.Ready, source.Single(w => w.Id == retained.Id).Status);
        Assert.Equal(Wire.PersonalTodoStatuses.Ready, source.Single(w => w.Id == independent.Id).Status);
        Assert.Equal(3, await db.CoreWorkTasks.CountAsync());
    }

    private sealed class NativeRecoveryManager : CSweetManagerAgentBase
    {
        public bool Escalate { get; init; }
        public int Assessments;
        public override string AgentId => "example.manager";
        public override string Version => "1.0.0";
        protected override string ManagementResponsibility => "Assigned project delivery";
        public override Task<WorkRecoveryAssessment> AssessWorkRecoveryAsync(ManagerWorkRecoveryContext recovery, AgentRuntimeContext context, CancellationToken token)
        {
            Assessments++;
            return Task.FromResult(new WorkRecoveryAssessment(Escalate ? "Escalate" : "Retry", "Reviewed the retained failure and the published permission correction."));
        }
    }
}
