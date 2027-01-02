extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("repair", false)]
    [InlineData("repair", true)]
    [InlineData("pause", false)]
    [InlineData("reassigned", true)]
    [InlineData("superseded", false)]
    [InlineData("exhausted", true)]
    [InlineData("cancel", false)]
    public Task G4_decided_consultation_keeps_repository_work_on_its_assignment(string scenario, bool alternate) =>
        DecidedConsultationAsync(scenario, alternate, false);

    [NeonCascadeLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public async Task Live_G4_distinguishes_repair_from_permission_to_integrate()
    {
        await DecidedConsultationAsync("repair", false, true);
        await DecidedConsultationAsync("pause", true, true);
    }

    private async Task DecidedConsultationAsync(string scenario, bool alternate, bool live)
    {
        const string issue = "The measurements passed, but the observations header contradicts the generated result and the exact runner failed. Hold integration for a same-revision repair or integrate now?";
        var json = JsonSerializerOptions.Web;
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: alternate);
        await platform.OpenAsync(model.Pitch);
        var planning = new PlanningTeam(platform, model, includeQuality: true);
        await planning.StartHostsAsync();
        await planning.PlanAsync();
        var director = await platform.AddProjectDirectorAsync();
        var digest = FreshTeamSprintPlatform.Digest(model.Pitch);
        var brief = await platform.AddProductionBriefAsync(model.Pitch, director);
        var db = platform.Db;
        var plan = await db.CoreArtifacts.SingleAsync(a => a.Id == brief.Document);
        plan.CreatedByOrganizationUserId = platform.Gabriel.OrganizationUserId;
        plan.StewardOrganizationUserId = director.OrganizationUserId;
        await db.SaveChangesAsync();
        var handoff = new Production.ProducerAcceptedHandoff(platform.Project, brief.Document, brief.Revision, digest,
            digest, Guid.NewGuid(), platform.PackageId, 1, DateTimeOffset.UtcNow);
        var team = new PlanningTeam(platform, model, handoff, null, director.OrganizationUserId, includeQuality: true);
        var producer = team.ConnectPlanningDecisions();
        team.ProducerRuntime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(
                PlatformCapabilities.PortfolioRead, (_, _) => Task.FromResult(new PortfolioResponse([])))
            .RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)))
            .RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
                (_, _) => Task.FromResult(new PersonalTodoClaim(null)));
        var worker = platform.Engineer;
        team.SetModel(worker, "scripted", (r, ct) => Task.FromResult<object>(new {
            text = JsonSerializer.Serialize(new { requiresDecision = true, direction = issue }) }));
        await team.StartHostsAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(worker));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        var question = Guid.NewGuid();
        var responses = new TicketAnswers(question, "Can we reproduce the measurement?",
            [new(platform.Victor.DisplayName, Guid.NewGuid(), 1, "Regeneration failed. The exact revision needs repair.")]);
        var discussion = new TicketDiscussionContext([], [
            new(model.Outcome, "Checker", "quality", true, "Generated assertion passed."),
            new(model.Outcome, "Reviewer", "technical-review", false, "Regeneration failed.")]);
        var blocked = await team.RunConsultationAsync(worker, assignment with {
            Evidence = [.. assignment.Evidence.Where(e => e.Kind != TicketDiscussionContext.EvidenceKind),
                new(TicketDiscussionContext.EvidenceKind, "Discussion", JsonSerializer.Serialize(discussion, json)),
                new(TicketDiscussionContext.AnswersKind, "Replies", JsonSerializer.Serialize(responses, json))] });
        Assert.True(blocked.Succeeded, blocked.Error);
        var outcome = blocked.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
        Assert.Equal(question, outcome.Output.GetProperty("questionId").GetGuid());
        await platform.ReportExecutionAsync(lease, blocked);
        var decision = await producer.Platform.RequestDecisionAsync(new(platform.Project, "video-game.management-direction.v1",
            issue, "work-planning", [new("repair", "Repair before integration", "Preserve independent checks."),
                new("pause", "Pause all work", "Wait for permission.")], "repair",
            [new("artifact", brief.Document, brief.Revision, digest, "video-game.production-plan.v1", "Accepted")],
            null, issue, null, "consultation", JsonSerializer.SerializeToElement(new { contract = RequirementDecisions.Contract,
                facts = new { boardId = platform.Board, workItemId = assignment.TaskItemId,
                    stageId = assignment.StageExecutionId, latestOutcome = outcome } }, json)));
        var paused = scenario == "pause";
        var instruction = paused ? "Pause all work including repair until I authorize another attempt." :
            $"Hold integration. {worker.DisplayName} must correct the header and exact runner on one commit now. Keep the original scope and require independent verification on the exact corrected revision.";
        await AnswerPlanningDecisionAsync(platform, director, model, decision, paused ? "pause" : "repair", instruction);
        var notice = new GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow,
            new(platform.Organization, platform.Project, null, null, null, null, null, Guid.NewGuid(), null, null),
            "Decision", decision.Id, decision.Revision + 1, decision.TypeKey, "decided", JsonSerializer.SerializeToElement(new {}));
        var endpoint = live ? await CheckpointModelEndpoint.OpenAsync(db, platform.Gabriel, platform.Organization,
            team.ProviderId, "CSWEET_NEON_CHECKPOINT") : null;
        var judgments = 0;
        team.SetModel(platform.Gabriel, endpoint?.Model ?? "scripted", async (r, ct) =>
        {
            judgments++;
            Assert.Contains(worker.DisplayName, r.GetRawText());
            Assert.Contains(issue, r.GetRawText());
            Assert.False(r.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0);
            if (scenario == "superseded")
            {
                var previous = await db.WorkstreamDecisions.SingleAsync(d => d.Id == decision.Id, ct);
                previous.Status = DecisionStatuses.Superseded;
                previous.Revision++;
                await db.SaveChangesAsync(ct);
            }
            if (scenario == "reassigned")
            {
                (await db.CoreWorkTasks.SingleAsync(t => t.Id == assignment.TaskItemId, ct)).AssignmentRevision++;
                await db.SaveChangesAsync(ct);
            }
            var text = endpoint is null ? JsonSerializer.Serialize(new { action = paused ? "hold" : "repair" }) :
                await endpoint.GenerateTextAsync(r, ct);
            output.WriteLine(text);
            return new { text };
        });
        if (scenario == "exhausted")
        {
            var run = await db.WorkSprintExecutions.SingleAsync();
            (await db.WorkOrchestrationStages.SingleAsync(s =>
                s.PolicyRevisionId == run.PolicyRevisionId && s.Key == assignment.StageKey)).MaximumAttempts = 1;
            await db.SaveChangesAsync();
        }
        if (scenario == "cancel")
        {
            var run = await db.WorkSprintExecutions.SingleAsync();
            await new CSweet.Infrastructure.WorkManagement.WorkOrchestrationService(db, TimeProvider.System)
                .ControlAsync(platform.Organization, platform.Board, run.SprintId, platform.Gabriel.AgentInstallationId,
                    "cancel", new(run.Revision, "cancel", "Operator stop"));
        }
        for (var pass = 0; pass < 2; pass++)
        {
            db.ChangeTracker.Clear();
            await team.StartHostsAsync();
            await team.DeliverReviewDecisionAsync(notice);
        }
        var retry = await platform.ClaimAsync(worker);
        var events = await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.retry.requested").ToListAsync();
        Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
        Assert.Equal(scenario is "cancel" or "exhausted" ? 0 : 1, judgments);
        if (scenario != "repair")
        {
            Assert.Null(retry);
            Assert.Empty(events);
            return;
        }
        Assert.Equal(assignment.StageExecutionId, Assert.Single(events).StageExecutionId);
        var next = Assert.IsType<ClaimedAgentWork>(retry).Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.Equal(assignment.TaskItemId, next.TaskItemId);
        Assert.Equal(assignment.StageExecutionId, next.StageExecutionId);
        Assert.Equal(assignment.AgentInstallationId, next.AgentInstallationId);
        Assert.Equal(assignment.AssignmentRevision, next.AssignmentRevision);
        Assert.Equal(assignment.Attempt + 1, next.Attempt);
        Assert.Contains(instruction, Assert.Single(next.Evidence, e => e.Kind == "manager-direction").Value);
        Assert.Null(await platform.ClaimAsync(worker));
    }
}
