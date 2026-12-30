extern alias DeveloperTests;

using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Work_input_restarts_once_on_the_correlated_owners_reply()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var incident = new DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.WorkInputIncident();
        var result = await incident.ExecuteAsync(assignment, output);
        await platform.ReportExecutionAsync(first, result);
        var db = platform.Db;
        var stage = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == assignment.StageExecutionId);
        Assert.True(stage.LastOutcomeCode == WorkInputRequest.OutcomeCode, stage.LastError ?? stage.LastSummary);
        var question = await db.WorkItemComments.AsNoTracking().SingleAsync(c => c.WorkItemId == assignment.ItemId && c.Kind == "discussion.request");
        Assert.Contains("Which input format was approved?", question.Body);
        var hint = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(e =>
            e.IdempotencyKey == $"ticket-discussion:{question.Id:N}:1:{platform.Gabriel.AgentInstallationId:N}");
        Assert.True(JsonDocument.Parse(hint.DataJson).RootElement.GetProperty("requiresResponse").GetBoolean());
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        var waiting = await db.WorkStageExecutions.SingleAsync(s => s.Id == stage.Id);
        waiting.UpdatedAt = waiting.UpdatedAt.AddDays(-1);
        await db.SaveChangesAsync();
        await team.StartHostsAsync();
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.StageExecutionId == stage.Id &&
            e.EventType == "work.owner.alerted").ToListAsync());
        await team.AnswerInputAsync(hint.DataJson, hint.Id);
        await team.StartHostsAsync();
        await team.AnswerInputAsync(hint.DataJson, hint.Id);
        Assert.Single(await db.WorkItemComments.Where(c => c.CausationId == $"{question.Id:D}:1" && c.Kind == "discussion.reply").ToListAsync());
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var next = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        Assert.Equal(assignment.AssignmentRevision, next.AssignmentRevision);
        Assert.NotEqual(assignment.AttemptId, next.AttemptId);
        Assert.Contains("CSV", Assert.Single(next.Evidence!, e => e.Kind == WorkInputRequest.EvidenceKind).Value);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "work.input.available").ToListAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Work_input_human_reply_requires_the_original_question()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var db = platform.Db;
        var human = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            DisplayName = "Ticket owner", ApplicationUserId = Guid.NewGuid(), EmployeeType = EmployeeType.Human,
            IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner };
        db.CoreOrganizationUsers.Add(human);
        foreach (var action in new[] { CSweet.Contracts.WorkManagement.WorkItemActions.Read, CSweet.Contracts.WorkManagement.WorkItemActions.Comment })
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                SubjectId = human.Id, SubjectKind = GrantSubjectKind.OrganizationUser, ScopeId = platform.Board,
                ScopeKind = GrantScopeKind.Board, Action = action });
        var ticket = await db.CoreWorkTasks.SingleAsync(t => t.Id == assignment.ItemId);
        var source = await AddSourceAsync(platform, assignment, human.Id);
        var host = new AgentTestHost(new WaitingWorker(source.WorkItemId, false), new AgentTestRuntime());
        await platform.ReportExecutionAsync(first, await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment));
        var question = await db.WorkItemComments.AsNoTracking().SingleAsync(c => c.WorkItemId == assignment.ItemId && c.Kind == "discussion.request");
        Assert.Contains("@Ticket owner", question.Body);
        var comments = new WorkItemCollaborationService(db, new CSweet.Infrastructure.Security.ScopedActionAuthorizationService(db),
            new CSweet.UnitTests.TestAuditEventWriter());
        await comments.AddCommentAsync(platform.Organization, platform.Board, ticket.Id, human.ApplicationUserId.Value,
            new("I will check.", "update"));
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        var waiting = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == assignment.StageExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Backoff, waiting.Status);
        Assert.Equal(WorkInputRequest.OutcomeCode, waiting.LastOutcomeCode);
        Assert.False(await db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "work.input.stopped"));
        db.ChangeTracker.Clear();
        await team.StartHostsAsync();
        var answer = "Use JSON. " + new string('z', 16384) + " End of specification.";
        for (var delivery = 0; delivery < 2; delivery++)
            await comments.AddCommentAsync(platform.Organization, platform.Board, ticket.Id, human.ApplicationUserId.Value,
                new(answer, "answer") { ReplyToCommentId = question.Id, ReplyToCommentRevision = question.Revision });
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var resumed = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
        Assert.Contains(answer, Assert.Single(resumed.Evidence!, e => e.Kind == WorkInputRequest.EvidenceKind).Value);
        Assert.Equal(assignment.AssignmentRevision, resumed.AssignmentRevision);
        Assert.NotEqual(assignment.AttemptId, resumed.AttemptId);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "work.input.available").ToListAsync());
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Work_input_waits_for_completion_and_returns_the_authorized_source()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: true);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var db = platform.Db;
        var source = await AddSourceAsync(platform, assignment, null);
        var task = source.WorkItem!;
        var stage = source.Stages.Single();
        var runtime = new AgentTestRuntime();
        var host = new AgentTestHost(new WaitingWorker(task.Id), runtime);
        var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        await platform.ReportExecutionAsync(first, result);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        source = await db.WorkItemExecutions.Include(i => i.WorkItem).SingleAsync(i => i.Id == source.Id);
        source.Status = WorkItemExecutionStatus.Completed;
        source.WorkItem!.Status = WorkTaskStatus.Completed;
        var done = await db.WorkStageExecutions.SingleAsync(s => s.Id == stage.Id);
        done.StageKey = source.CurrentStageKey = "done";
        done.StageType = WorkOrchestrationStageType.Terminal;
        done.Status = WorkStageExecutionStatus.Completed;
        await db.SaveChangesAsync();
        await team.StartHostsAsync();
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var resumed = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
        Assert.Contains(task.Identifier!, Assert.Single(resumed.Evidence!, e => e.Kind == WorkInputRequest.EvidenceKind).Value);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    private static async Task<WorkItemExecution> AddSourceAsync(FreshTeamSprintPlatform platform, WorkExecutionAssignment assignment, Guid? owner)
    {
        var db = platform.Db;
        var task = new WorkTask { AccountableOrganizationUserId = owner, Id = Guid.NewGuid(), OrganizationId = platform.Organization, BoardId = platform.Board,
            SprintId = assignment.SprintId, Identifier = "BRIEF-2", Title = "Approved customer brief" };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = assignment.StageKey, StageType = WorkOrchestrationStageType.AgentExecution,
            Status = WorkStageExecutionStatus.Backoff };
        var source = new WorkItemExecution { Id = Guid.NewGuid(), WorkItem = task, SprintExecutionId = assignment.SprintExecutionId!.Value,
            ItemIdentifier = task.Identifier, CurrentStageKey = stage.StageKey, Stages = [stage], Status = WorkItemExecutionStatus.Pending };
        db.WorkItemExecutions.Add(source);
        await db.SaveChangesAsync();
        return source;
    }

    private sealed class WaitingWorker(Guid source, bool completion = true) : CSweetAgentBase
    {
        public override string AgentId => "com.example.dependent-worker";
        public override string Version => "1.0.0";
        protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request, AgentRuntimeContext context,
            CancellationToken ct) => Task.FromResult(new WorkInputRequest(source, completion, completion ? "Customer brief" : "Which format should I use?").Yield(
                DeserializePayload<WorkExecutionAssignment>(request.Arguments)!));
    }

    internal sealed partial class PlanningTeam
    {
        public async Task AnswerInputAsync(string data, Guid id)
        {
            var owner = platform.Gabriel.OrganizationUserId;
            platforms[owner].RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead,
                (_, _) => Task.FromResult(new PortfolioResponse([])));
            platforms[owner].RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)));
            platforms[owner].RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (request, _) =>
            {
                Assert.Contains("Which input format was approved?", request.ToString());
                return Task.FromResult<object>(new { text = "Use the approved CSV input format." });
            });
            var answer = await hosts[owner].DeliverEventAsync(WorkItemDiscussion.Changed,
                JsonSerializer.Deserialize<JsonElement>(data), id);
            Assert.True(answer.Succeeded, answer.Error);
        }
    }
}
