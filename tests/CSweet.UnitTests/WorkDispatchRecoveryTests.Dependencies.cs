using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Api.Core;
using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UI.Components.WorkBoards;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("retained")]
    [InlineData("blocked-source")]
    [InlineData("independent-blocker")]
    [InlineData("retained-with-new-blocker")]
    public async Task Sprint_dependency_wait_agrees_on_board_and_project_and_releases_once(string scenario)
    {
        await using var db = CreateDb();
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var user = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            ApplicationUserId = user, EmployeeType = EmployeeType.Human };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = org.ToString(), Grant = ExecutionGrant(),
            PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        var agent = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        var ready = Guid.NewGuid();
        var doing = Guid.NewGuid();
        var done = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Key = "TEST",
            ManagerOrganizationUserId = manager.Id, ProfileKey = Shared.WorkBoardProfileKeys.GeneralWorkV1, Columns =
            [new() { Id = ready, Name = "Ready", Category = WorkBoardColumnCategory.ToDo },
             new() { Id = doing, Name = "Doing", Category = WorkBoardColumnCategory.InProgress, Position = 1 },
             new() { Id = done, Name = "Done", Category = WorkBoardColumnCategory.Done, Position = 2 }] };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id };
        WorkTask TaskFor(int number) => new() { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            BoardColumnId = ready, SprintId = sprint.Id, Identifier = $"TEST-{number}", Kind = WorkItemKind.Task,
            Title = $"Task {number}", Status = WorkTaskStatus.Ready, AccountableOrganizationUserId = agent.Id,
            AssignmentRevision = 1, StageAssignments = [new() { Id = Guid.NewGuid(), StageKey = "execute",
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = installation.Id,
                OrganizationUserId = agent.Id }] };
        var source = TaskFor(16);
        var child = TaskFor(17);
        child.Dependencies.Add(new() { WorkItemId = child.Id, DependsOnWorkItemId = source.Id });
        db.AddRange(manager, installation, agent, process, board, sprint, source, child);
        foreach (var action in new[] { WorkBoardActions.Read, WorkItemActions.Read, WorkSprintActions.Read,
                     WorkSprintActions.ReadReports, WorkOrchestrationActions.Read })
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, SubjectKind = GrantSubjectKind.OrganizationUser,
                SubjectId = manager.Id, ScopeKind = GrantScopeKind.Board, ScopeId = board.Id, Action = action });
        await db.SaveChangesAsync();
        var service = new WorkOrchestrationService(db, clock);
        var policy = await service.SavePolicyRevisionAsync(org, board.Id, user, AssignedTaskPolicy.Create(doing, done, "policy"));
        await service.PublishPolicyRevisionAsync(org, board.Id, user, new(policy.RevisionId, "publish"));
        await service.StartAsync(org, board.Id, sprint.Id, user, new(sprint.Revision, "start"));
        const string separateReason = "Waiting for access approval";
        var independent = scenario is "independent-blocker" or "retained-with-new-blocker";
        var sourceBlocks = scenario == "blocked-source";
        if (scenario is "retained" or "retained-with-new-blocker")
        {
            var stage = await db.WorkStageExecutions.SingleAsync(s => s.ItemExecution!.WorkItemId == child.Id);
            stage.Status = WorkStageExecutionStatus.Backoff;
            stage.LastOutcomeCode = "waiting-for-prerequisites";
            stage.LastSummary = child.BlockReason = "Waiting for TEST-16";
        }
        if (independent) child.BlockReason = separateReason;
        await db.SaveChangesAsync();

        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            AgentInstallationId = installation.Id, RuntimeInstanceId = process.Id, TickId = process.TickId };
        Task Pulse() => new WorkOrchestrator(db, inbox, new AgentAttentionInvalidationService(db, clock),
            new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
        async Task VerifyViews(bool blocked)
        {
            db.ChangeTracker.Clear();
            var reader = new WorkBoardService(db, new ScopedActionAuthorizationService(db), new TestAuditEventWriter());
            var cards = (await reader.GetAsync(org, board.Id, user))!.Items;
            var waiting = Assert.Single(cards, c => c.Id == child.Id);
            Assert.Equal(ready, waiting.ColumnId);
            Assert.Equal("Ready", waiting.Status);
            Assert.Equal(independent ? null : "Waiting for TEST-16", waiting.InputWaitReason);
            Assert.Equal(independent ? separateReason : null, WorkBoardWorkspacePresentation.AttentionReason(waiting, null));
            var states = cards.ToDictionary(c => c.Id, c => new WorkDependencyState(c.Id, c.Title, c.Status, c.DependencyItemIds));
            var summary = new ProjectPortfolioItem(project, "Test", "", "Approved", "active", null, null, manager.Id, null,
                null, null, 0, clock.GetUtcNow(), 0, 1, 2, 0, 0, null);
            var portfolio = Assert.Single(await ProjectPortfolioReader.PopulateAsync(db, manager, [summary], default));
            var active = Assert.Single(portfolio.Sprints);
            var tickets = active.Tickets;
            Assert.Equal(2, tickets.Count);
            Assert.Equal(independent ? WorkTicketHold.Blocked : WorkTicketHold.Dependencies, tickets.Single(t => t.Id == child.Id).Hold);
            Assert.Equal(independent ? child.Id : blocked ? source.Id : (Guid?)null, portfolio.Blocker?.Id);
            Assert.Equal(blocked ? WorkTicketHold.Blocked : WorkTicketHold.None, tickets.Single(t => t.Id == source.Id).Hold);
            foreach (var card in cards)
                Assert.Equal(tickets.Single(t => t.Id == card.Id).Hold, WorkBoardWorkspacePresentation.Hold(card, states));
            var metrics = await WorkFlowMetricsBuilder.BuildAsync(db, org, new(board.Id) { IncludePlanning = true }, default);
            var blockers = blocked || independent ? 1 : 0;
            Assert.Equal(blockers, active.Forecast!.BlockingItemCount);
            Assert.Equal(blockers, metrics.Team.BlockedCount);
            Assert.Equal(blockers, Assert.Single(metrics.Principals).BlockedCount);
            Assert.Equal(blockers, metrics.Planning!.Blocked);
            Assert.Equal(independent ? 0 : 1, metrics.Planning.WaitingOnDependencies);
            Assert.Equal(0, metrics.Planning.QueuedWithoutOpenDependencies);
        }

        await Pulse();
        var lease = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(source.Id, lease.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!.ItemId);
        await VerifyViews(false);
        var revision = (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == child.Id)).Revision;
        var notices = await db.ApplicationRealtimeOutbox.CountAsync();
        await Pulse();
        Assert.Equal(revision, (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == child.Id)).Revision);
        Assert.Equal(notices, await db.ApplicationRealtimeOutbox.CountAsync());
        Assert.Null(await inbox.ClaimAsync(session, default));
        for (var delivery = 0; delivery < 2; delivery++)
        {
            var host = new AgentTestHost(new PrerequisiteWorker(sourceBlocks), new CSweet.Agent.SDK.AgentTestRuntime(),
                businessId: org.ToString(), installationId: installation.Id.ToString());
            var result = await host.ExecuteCapabilityAsync(lease.Name, lease.Payload);
            Assert.True(result.Succeeded, result.Error);
            await inbox.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, result.Value, null), default);
            await Pulse();
        }
        if (sourceBlocks || independent)
        {
            await VerifyViews(sourceBlocks);
            Assert.Null(await inbox.ClaimAsync(session, default));
            Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
            Assert.False(await db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "stage.prerequisites.completed"));
            return;
        }
        var next = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var assigned = next.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(child.Id, assigned.ItemId);
        Assert.Equal(installation.Id, assigned.AgentInstallationId);
        var released = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == child.Id);
        Assert.Null(released.BlockReason);
        Assert.Null(released.WaitingReason);
        Assert.Equal(WorkTaskStatus.Running, released.Status);
        Assert.Null(await inbox.ClaimAsync(session, default));
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisites.completed").ToListAsync());
    }
}
