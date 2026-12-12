using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Workflow_coordination_preflight_rejects_missing_approved_source_before_start()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        platform.BeforePreflight = async () =>
        {
            var task = await platform.Db.CoreWorkTasks.FirstAsync(t => t.IsExecutable && t.ProposalItemKey != null);
            var plan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(task.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
            task.PlanningSpecificationJson = JsonSerializer.Serialize(plan with
            {
                ArtifactPackageDigest = JsonSerializer.Deserialize<ArtifactPackageDigest>("{}")! with { PackageId = Guid.NewGuid() }
            }, JsonSerializerOptions.Web);
            await platform.Db.SaveChangesAsync();
        };
        await team.PlanAsync(reachedWait: () => platform.SprintCommands.Count != 0);
        var result = platform.SprintCommands.First().Result.Deserialize<WorkSprintPreflightResult>(JsonSerializerOptions.Web)!;
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Code == "item.prerequisite_evidence");
        Assert.Empty(await platform.Db.WorkSprintExecutions.ToListAsync());
        Assert.Null(await platform.ClaimAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workflow_coordination_changed_prerequisite_holds_one_author_and_recovers_once(bool managerOnline)
    {
        var model = new FirstSprintModel(true) { SplitDelivery = true, SetupTitle = "Clean-Checkout PixiJS Breakout Core Slice",
            StoryCriteria = ["Boot the canvas from a clean checkout.", "Reverse the ball velocity at the wall."], Outcome = "Show one rally on the canvas." };
        await using var platform = new FreshTeamSprintPlatform(secondEngineer: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var db = platform.Db;
        var authors = platform.Engineers.ToArray();
        var item = await db.CoreWorkTasks.Where(t => t.IsExecutable && t.ProposalItemKey != null &&
            t.AccountableOrganizationUserId == authors[0].OrganizationUserId).OrderBy(t => t.ProposalItemKey).FirstAsync();
        var source = new WorkTask { Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = platform.Board,
            Identifier = "INPUT-5", Title = "Source reopened after kickoff" };
        var manager = platform.Gabriel.AgentInstallationId;
        var human = Guid.NewGuid();
        if (!managerOnline)
        {
            (await db.AgentSchedules.SingleAsync(s => s.AgentInstallationId == manager)).IsEnabled = false;
            db.CoreOrganizationUsers.Add(new() { Id = human, OrganizationId = platform.Organization, IsActive = true,
                EmployeeType = EmployeeType.Human, DisplayName = "Project owner", ApplicationUserId = Guid.NewGuid(),
                PermissionLevel = OrganizationPermissionLevel.Owner });
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                SubjectId = human, SubjectKind = CSweet.Domain.Security.GrantSubjectKind.OrganizationUser,
                Action = CSweet.Contracts.WorkManagement.WorkItemActions.Read, ScopeId = platform.Board,
                ScopeKind = CSweet.Domain.Security.GrantScopeKind.Board });
        }
        db.CoreWorkTasks.Add(source);
        db.WorkItemDependencies.Add(new() { WorkItemId = item.Id, DependsOnWorkItemId = source.Id });
        await db.SaveChangesAsync();
        Assert.Null(await platform.ClaimAsync(authors[0]));
        var other = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(authors[1]));
        Assert.NotEqual(item.Id, other.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.missing").ToListAsync());
        var alert = Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "work.owner.alerted").ToListAsync());
        if (managerOnline)
            Assert.Equal("work.prerequisite-missing", (await db.AgentSchedules.AsNoTracking().SingleAsync(s => s.AgentInstallationId == manager)).PendingAttentionTriggerCategory);
        else
            Assert.Contains(item.Id.ToString(), (await db.UserNotifications.SingleAsync(n =>
                n.RecipientOrganizationUserId == human && n.DeduplicationKey == alert.IdempotencyKey)).ActionUri);
        await team.StartHostsAsync();
        Assert.Null(await platform.ClaimAsync(authors[0]));
        (await db.CoreWorkTasks.SingleAsync(t => t.Id == source.Id)).Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(authors[0]));
        Assert.Equal(item.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        Assert.Null(await platform.ClaimAsync(authors[0]));
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.restored").ToListAsync());
        Assert.Equal(2, await db.AgentWorkAttempts.CountAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Workflow_coordination_lease_carries_current_decisions_and_verified_recovery_only()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var db = platform.Db;
        var current = await db.CoreWorkTasks.FirstAsync(t => t.IsExecutable && t.ProposalItemKey != null);
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        var manager = platform.Gabriel.OrganizationUserId;
        WorkstreamDecisionRecord Decision(string summary) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = platform.Organization, WorkstreamId = platform.Project,
            Summary = summary, Status = DecisionStatuses.Decided, SelectedOptionId = "metric", UpdatedAt = now,
            DecidedByOrganizationUserId = manager, IdempotencyKey = summary
        };
        var accepted = Decision("Use metric units");
        var obsolete = Decision("Old decision");
        obsolete.SupersededByDecisionId = accepted.Id;
        var foreign = Decision("Unrelated decision");
        foreign.WorkstreamId = Guid.NewGuid();
        db.WorkstreamDecisions.AddRange(accepted, obsolete, foreign);
        var past = new Workstream { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            AccountableManagerOrganizationUserId = platform.Engineer.OrganizationUserId };
        db.Workstreams.Add(past);
        var previous = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = platform.Organization, TeamId = platform.Team,
            WorkstreamId = past.Id, ManagerOrganizationUserId = manager };
        db.WorkBoards.Add(previous);
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = previous.Id,
            SprintId = Guid.NewGuid(), Status = WorkSprintExecutionStatus.Completed, CompletedAt = now.AddHours(1) };
        db.WorkSprintExecutions.Add(run);
        void History(string guidance, string result)
        {
            var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = previous.Id,
                TypeKey = current.TypeKey, Status = WorkTaskStatus.Completed, Identifier = "PAST-" + result, Title = "Previous delivery" };
            var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "specialist-execution",
                StageType = WorkOrchestrationStageType.AgentExecution, Status = WorkStageExecutionStatus.Completed };
            var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItem = task, SprintExecutionId = run.Id,
                ItemIdentifier = task.Identifier, CurrentStageKey = stage.StageKey, Stages = [stage],
                Status = WorkItemExecutionStatus.Completed, CompletedAt = now.AddMinutes(5) };
            WorkExecutionAttempt Attempt(int n, string disposition)
            {
                var id = Guid.NewGuid();
                return new() { Id = id, Attempt = n, StageExecutionId = stage.Id, Status = WorkExecutionAttemptStatus.Completed,
                    IdempotencyKey = id.ToString(), CreatedAt = now.AddMinutes(2 * n - 2), CompletedAt = now.AddMinutes(2 * n - 1),
                    ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(stage.Id, id, disposition, "result",
                        "Private raw transcript", JsonSerializer.SerializeToElement(new { }), [], []), JsonSerializerOptions.Web) };
            }
            stage.Attempts.Add(Attempt(1, WorkExecutionDispositions.Blocked));
            stage.Attempts.Add(Attempt(2, result));
            db.WorkItemExecutions.Add(item);
            db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                BoardId = previous.Id, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
                EventType = "stage.retry.requested", OccurredAt = now.AddMinutes(2),
                DataJson = JsonSerializer.Serialize(new { id = manager, reason = guidance }) });
        }
        History("Check the unit conversion", WorkExecutionDispositions.Completed);
        History("Unconfirmed retry", WorkExecutionDispositions.Failed);
        await db.SaveChangesAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var history = Assert.Single(assignment.Evidence!, e => e.Value.Contains("project-history")).Value;
        Assert.Contains("Use metric units", history);
        Assert.Contains("Check the unit conversion", history);
        Assert.DoesNotContain("Private raw transcript", history);
        Assert.DoesNotContain("Old decision", history);
        Assert.DoesNotContain("Unrelated decision", history);
        Assert.DoesNotContain("Unconfirmed retry", history);

        var board = await db.WorkBoards.SingleAsync(b => b.Id == platform.Board);
        Task<IReadOnlyList<CSweet.Contracts.WorkManagement.WorkHistoryEntry>> Read() =>
            ProjectWorkflowHistory.ReadAsync(db, board, platform.Engineer.OrganizationUserId,
                platform.Engineer.AgentInstallationId, assignment.StageKey, current.TypeKey, default);
        (await db.Workstreams.SingleAsync(p => p.Id == past.Id)).AccountableManagerOrganizationUserId = manager;
        await db.SaveChangesAsync();
        Assert.Equal("decision", Assert.Single(await Read()).Kind);
        foreach (var grant in await db.ScopedActionGrants.Where(g => g.SubjectId == platform.Engineer.AgentInstallationId &&
                     g.Action == CSweet.Contracts.WorkManagement.WorkOrchestrationActions.Read).ToListAsync())
            grant.RevokedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Empty(await Read());
    }
}
