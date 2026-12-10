using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("recorded-scope")]
    [InlineData("clarify-scope")]
    [InlineData("ask-implementer")]
    [InlineData("neon-implicit-lookup")]
    public async Task Shatterpoint_planning_review_reads_the_ticket_and_routes_only_the_missing_fact(string scenario)
    {
        bool implicitLookup = scenario == "neon-implicit-lookup";
        if (implicitLookup) scenario = "clarify-scope";
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        const string description = "Ship one playable Chromium layout from a clean checkout.";
        const string requirement = "Support mouse and keyboard paddle input.";
        const string sharedConstraint = "Keep input deterministic across Chromium sessions.";
        const string legacyConstraint = "Support the recorded pointer-capture behavior.";
        const string unrelatedRequirement = "Unrelated full scope for the storefront launch.";
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shatterpoint-ticket.json")));
        var recorded = fixture.RootElement;
        var criteria = recorded.GetProperty("acceptanceCriteriaAtSprintStart").Deserialize<string[]>()!;
        Assert.Equal(19, criteria.Length);
        if (scenario == "clarify-scope") criteria = [.. criteria, "Include the full review package in this increment."];
        var item = new WorkTask { Id = recorded.GetProperty("id").GetGuid(), BoardId = platform.Board, OrganizationId = platform.Organization,
            BoardColumnId = await platform.Db.WorkBoardColumns.Where(c => c.BoardId == platform.Board).Select(c => c.Id).FirstAsync(),
            Title = recorded.GetProperty("title").GetString()!, Description = description,
            Status = scenario == "clarify-scope" ? WorkTaskStatus.Ready : WorkTaskStatus.Running,
            AssignedEmployeeId = platform.Engineer.OrganizationUserId, AssignedAgentInstallationId = platform.Engineer.AgentInstallationId,
            PlanningSpecificationJson = JsonSerializer.Serialize(new WorkItemPlanningSpecification([requirement], criteria, [sharedConstraint]), JsonSerializerOptions.Web),
            DevelopmentBriefJson = JsonSerializer.Serialize(new SoftwareDevelopmentBrief(Guid.NewGuid(), "Chromium", [requirement], criteria, [sharedConstraint]), JsonSerializerOptions.Web),
            DeliverySpecificationJson = JsonSerializer.Serialize(new WorkItemDeliverySpecification(Guid.NewGuid(), [requirement], criteria,
                [sharedConstraint, legacyConstraint]), JsonSerializerOptions.Web) };
        if (scenario == "recorded-scope")
        {
            item.ProposalCoordinationSessionId = Guid.NewGuid();
            item.ProposalArtifactDigest = FreshTeamSprintPlatform.Digest(item.Title);
            item.ProposalItemKey = "roadmap-epic-1.story-1.task-1";
        }
        if (scenario == "ask-implementer")
        {
            // The current assignee can be a reviewer. The implementation observation belongs to the author.
            item.AssignedEmployeeId = platform.Victor.OrganizationUserId;
            item.AssignedAgentInstallationId = platform.Victor.AgentInstallationId;
            item.StageAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                BoardId = platform.Board, WorkItemId = item.Id, StageKey = "specialist-execution",
                PrincipalKind = CSweet.Domain.WorkManagement.WorkOrchestrationPrincipalKind.AgentInstallation,
                OrganizationUserId = platform.Engineer.OrganizationUserId, AgentInstallationId = platform.Engineer.AgentInstallationId });
        }
        var unrelatedEpic = new WorkTask { Id = Guid.NewGuid(), BoardId = platform.Board, OrganizationId = platform.Organization,
            BoardColumnId = item.BoardColumnId, Title = "Storefront launch", Description = "Prepare the store presence.",
            Kind = WorkItemKind.Epic, IsExecutable = false, Status = WorkTaskStatus.Backlog };
        var unrelatedStory = new WorkTask { Id = Guid.NewGuid(), BoardId = platform.Board, OrganizationId = platform.Organization,
            BoardColumnId = item.BoardColumnId, ParentWorkTaskId = unrelatedEpic.Id, Title = "Storefront assets", Description = "Prepare store art.",
            Kind = WorkItemKind.Story, IsExecutable = false, Status = WorkTaskStatus.Backlog };
        var unrelatedScope = JsonSerializer.Serialize(new WorkItemPlanningSpecification(
            [unrelatedRequirement + new string('x', 20_000)], ["Verify the storefront asset pack."]), JsonSerializerOptions.Web);
        platform.Db.CoreWorkTasks.AddRange(unrelatedEpic, unrelatedStory);
        platform.Db.CoreWorkTasks.AddRange(Enumerable.Range(1, 25).Select(number => new WorkTask {
            Id = Guid.NewGuid(), BoardId = platform.Board, OrganizationId = platform.Organization, BoardColumnId = item.BoardColumnId,
            ParentWorkTaskId = unrelatedStory.Id, Title = $"Store art variant {number}", Description = "Create a store image.",
            Status = WorkTaskStatus.Backlog, PlanningSpecificationJson = unrelatedScope }));
        platform.Db.CoreWorkTasks.Add(item);
        await platform.Db.SaveChangesAsync();
        var team = new PlanningTeam(platform, model);
        var recipient = scenario == "clarify-scope" ? platform.Victor : platform.Engineer;
        var question = scenario == "clarify-scope" ? "Which review-package criterion governs this increment?"
            : "Which input event did you observe being dropped on your local Chromium run?";
        const string response = "The observed result is documented here for Gabriel.";
        var reviews = 0;
        var comparisonRequests = 0;
        bool readReply = false;
        team.SetModel(platform.Gabriel, "ticket-review", (request, cancellationToken) => {
            var messages = request.GetProperty("messages");
            if (!messages[0].GetProperty("text").GetString()!.Contains("nextCandidate"))
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(model.Answer(platform.Gabriel, request), JsonSerializerOptions.Web) });
            var data = JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement;
            var evidence = data.GetProperty("evidence").EnumerateArray().ToArray();
            int index = Array.FindIndex(evidence, e => e.GetProperty("Id").GetGuid() == item.Id && e.GetProperty("Kind").GetString() == "item");
            Assert.True(index >= 0, "The review omitted the existing ticket.");
            Assert.DoesNotContain(unrelatedRequirement, data.GetRawText());
            Assert.Contains(evidence, e => e.GetProperty("Id").GetGuid() == unrelatedStory.Id &&
                e.GetProperty("BoardEntry").GetProperty("ParentItemId").GetGuid() == unrelatedEpic.Id);
            if (data.GetProperty("ticketComparisonsAvailable").GetBoolean())
            {
                Assert.Equal(25, evidence.Count(e => e.TryGetProperty("BoardEntry", out var entry) &&
                    entry.GetProperty("ParentItemId").ValueKind == JsonValueKind.String &&
                    entry.GetProperty("ParentItemId").GetGuid() == unrelatedStory.Id));
                Assert.DoesNotContain(evidence, e => e.TryGetProperty("Ticket", out _));
                Assert.DoesNotContain(requirement, data.GetRawText());
                comparisonRequests++;
                if (implicitLookup)
                    return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new { disposition = "wait", nextGoal = "Review ticket evidence.",
                        draftAhead = false, keepDraft = true, revisitWhen = "After review.", feelSummary = "Clarification needed.",
                        actions = new[] { new { kind = "clarify-scope", rationale = "Which criterion applies?", evidenceIndexes = new[] { index } } } }) });
                if (scenario == "recorded-scope" && comparisonRequests == 1)
                    return Task.FromResult<object>(new { text = "{\"compareTicketIndexes\":[-1]}" });
                if (scenario == "recorded-scope" && comparisonRequests == 2)
                    Assert.Contains(messages.EnumerateArray(), m => m.GetProperty("text").GetString()!.Contains("distinct zero-based indexes"));
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new { compareTicketIndexes = new[] { index } }) });
            }
            Assert.Single(evidence, e => e.TryGetProperty("Ticket", out _));
            var ticket = evidence[index].GetProperty("Ticket");
            Assert.Equal(description, ticket.GetProperty("Description").GetString());
            var scopes = ticket.GetProperty("Scope").EnumerateArray().ToArray();
            Assert.Equal(["Planning", "Delivery"], scopes.Select(scope => scope.GetProperty("Source").GetString()));
            var planning = scopes[0];
            Assert.Equal([requirement], planning.GetProperty("Requirements").Deserialize<string[]>()!);
            Assert.Equal(criteria, planning.GetProperty("AcceptanceCriteria").Deserialize<string[]>());
            Assert.Equal([sharedConstraint], planning.GetProperty("Constraints").Deserialize<string[]>()!);
            Assert.Empty(scopes[1].GetProperty("Requirements").EnumerateArray());
            Assert.Empty(scopes[1].GetProperty("AcceptanceCriteria").EnumerateArray());
            Assert.Equal([legacyConstraint], scopes[1].GetProperty("Constraints").Deserialize<string[]>()!);
            readReply = data.GetRawText().Contains(response);
            reviews++;
            var replayBadRequest = scenario == "recorded-scope" && reviews == 1;
            if (scenario == "recorded-scope" && reviews == 2)
                Assert.Contains(messages.EnumerateArray(), m => m.GetProperty("text").GetString()!.Contains("Use clarify-scope for conflicting intent"));
            var pending = Array.FindIndex(evidence, e => e.GetProperty("Kind").GetString() == "planning-question" && e.GetProperty("AwaitingResult").GetBoolean());
            bool waitingForVictor = scenario == "clarify-scope" && pending >= 0;
            var kind = replayBadRequest ? "consult" : scenario == "recorded-scope" || readReply || waitingForVictor ? "proceed" : scenario;
            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new { disposition = readReply ? "select" : "wait", nextCandidate = readReply ? 0 : (int?)null,
                nextGoal = "Hold for the current core slice.", draftAhead = false, keepDraft = true, revisitWhen = "When the core slice reports.",
                feelSummary = "The implementation is running.", actions = new[] { new { kind, capability = replayBadRequest ? "Engineer" : null,
                    rationale = replayBadRequest ? recorded.GetProperty("recordedPlanningQuestion").GetString() : kind == "proceed" ?
                    "Use the ticket and any requested answer." : question, evidenceIndexes = new[] { waitingForVictor ? pending : index } } } }) });
        });
        team.SetModel(recipient, "ticket-answer", (request, _) => {
            var messages = request.GetProperty("messages");
            if (messages[0].GetProperty("text").GetString()!.Contains("Answer the ticket question"))
            {
                Assert.Contains("two or three short sentences", messages[0].GetProperty("text").GetString());
                var data = JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement;
                Assert.Equal(item.Id, data.GetProperty("item").GetProperty("id").GetGuid());
                Assert.Contains(question, data.GetProperty("question").GetProperty("body").GetString());
                return Task.FromResult<object>(new { text = response });
            }
            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(model.Answer(recipient, request), JsonSerializerOptions.Web) });
        });
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => reviews > 0);
        Assert.True(comparisonRequests > 0);
        if (scenario == "recorded-scope")
        {
            Assert.Equal(2, reviews);
            Assert.Empty(await platform.Db.WorkItemComments.Where(c => c.WorkItemId == item.Id).ToListAsync());
            return;
        }
        var sent = Assert.Single(await platform.Db.WorkItemComments.Where(c => c.WorkItemId == item.Id).ToListAsync());
        Assert.StartsWith($"@{recipient.DisplayName}:", sent.Body);
        var reviewsBeforeRestart = reviews;
        await team.StartHostsAsync();
        await team.PlanAsync(reachedWait: () => reviews > reviewsBeforeRestart);
        Assert.Equal(sent.Id, (await platform.Db.WorkItemComments.SingleAsync(c => c.WorkItemId == item.Id)).Id);
        var notifications = await platform.Db.AgentPlatformEventOutbox.Where(e => e.EventType == "com.csweet.work.item.discussion.changed.v1").ToListAsync();
        var wake = Assert.Single(notifications, e => JsonDocument.Parse(e.DataJson).RootElement.GetProperty("requiresResponse").GetBoolean());
        Assert.Equal(recipient.AgentInstallationId, wake.TargetInstallationId);
        await team.DeliverTicketQuestionAsync(recipient, wake.Id, wake.DataJson);
        await team.StartHostsAsync();
        await team.DeliverTicketQuestionAsync(recipient, wake.Id, wake.DataJson);
        var reply = Assert.Single(await platform.Db.WorkItemComments.Where(c => c.WorkItemId == item.Id && c.Kind == "discussion.reply").ToListAsync());
        Assert.Equal(recipient.AgentInstallationId, reply.AuthorSubjectId);
        Assert.Equal($"{sent.Id:D}:{sent.Revision}", reply.CausationId);
        await team.ReviewPlanningCardAsync();
        Assert.True(readReply);
        Assert.Equal(2, await platform.Db.WorkItemComments.CountAsync(c => c.WorkItemId == item.Id));
    }

    internal sealed partial class PlanningTeam
    {
        public async Task ReviewPlanningCardAsync()
        {
            var wake = queue.NextWake(c => c.CorrelationId?.StartsWith("producer-planning:") == true);
            var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, wake, Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task DeliverTicketQuestionAsync(AgentCoordinationParticipant actor, Guid id, string data)
        {
            var result = await hosts[actor.OrganizationUserId].DeliverEventAsync("com.csweet.work.item.discussion.changed.v1",
                JsonDocument.Parse(data).RootElement, id);
            Assert.True(result.Succeeded, result.Error);
        }
    }
}
