using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    // Stackfall #16, traversal 1. Preserve both parties' words, including the distinction
    // between checking the contents of a staged directory and checking a clean checkout.
    private const string Checkout = "PASS only if a clean checkout contains exactly index.html, styles.css and game.js with no package manifest, lockfile, npm install or build step, and opening it via a static server in Chromium renders a 10x20 grid with one four-block piece and no console errors on initial load.";
    private const string Review = "Clean-checkout candidate inventory contains exactly the three deliverables after excluding tracked platform helpers .csweet/pipeline.json and .gitignore; build/* and test-results/* are absent from the current patch and ignored. Inventory exited 0 with negative controls detecting broken-build and broken-test-results states. Opening the staged copy of the root three files in Chromium rendered a 10x20 grid with one four-block piece, 300x600 canvas, painted pixels, and errors=0. This establishes candidate obligations only; integrated-revision verification and independent QA remain downstream.";
    private const string Inspection = "Rendering half passes (combined exactly-three-file-directory run: 10x20, one four-block piece, all pixels painted, console errors []). Inventory half fails: the assigned-commit patch adds .gitignore and .csweet/pipeline.json beyond the three files, the snapshot has no .git for a clean-checkout/git ls-files proof, and the harness rejected '.' so no root-checkout browser launch was possible.";

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ticket_consultation_interrupted_lease_settles_without_another_claim_from_the_worker(bool software)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: software);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var first = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var work = first.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        await team.StartHostsAsync();
        Assert.Null(await platform.ClaimAsync(platform.Victor));
        var db = platform.Db;
        Assert.Null((await db.AgentWorkAttempts.AsNoTracking().SingleAsync(a => a.AgentWorkItemId == first.WorkId)).FinishedAt);
        var deadline = (await db.AgentWorkItems.AsNoTracking().SingleAsync(w => w.Id == first.WorkId)).DeadlineAt;
        platform.AdvanceToReviewRetry(deadline);
        Assert.Null(await platform.ClaimAsync(platform.Victor));
        var lost = await db.AgentWorkAttempts.AsNoTracking().SingleAsync(a => a.AgentWorkItemId == first.WorkId);
        Assert.NotNull(lost.FinishedAt);
        Assert.Equal("lease_expired", lost.Error);
        var stage = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == work.StageExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Backoff, stage.Status);
        platform.AdvanceToReviewRetry(stage.RetryAt!.Value);
        await team.StartHostsAsync();
        var retry = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(work.StageExecutionId, retry.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.StageExecutionId);
        Assert.NotEqual(first.WorkId, retry.WorkId);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stage.Id));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task Ticket_consultation_replays_16_with_independent_participants(bool software, bool revoke) =>
        ReplayConsultationAsync(software, revoke, false);

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Ticket_consultation_can_ask_a_peer_without_parking_the_current_lease()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model, includeQuality: true);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var work = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var peer = platform.Gabriel;
        var calls = 0;
        team.SetModel(peer, "scripted", (request, _) =>
        {
            calls++;
            Assert.Contains("Which sample?", request.ToString());
            return Task.FromResult<object>(new { text = "Use the approved field sample and verify it independently." });
        });
        await team.AskWithoutWaitingAsync(work, peer);
        await team.StartHostsAsync();
        await team.AskWithoutWaitingAsync(work, peer);
        var db = platform.Db;
        var question = await db.WorkItemComments.AsNoTracking().SingleAsync(c => c.WorkItemId == work.ItemId && c.Kind == "discussion.request");
        var hints = await db.AgentPlatformEventOutbox.AsNoTracking().Where(e => e.EventType == WorkItemDiscussion.Changed &&
            e.IdempotencyKey.StartsWith($"ticket-discussion:{question.Id:N}:")).ToListAsync();
        var hint = Assert.Single(hints, h => JsonDocument.Parse(h.DataJson).RootElement.GetProperty("requiresResponse").GetBoolean());
        Assert.Equal(peer.AgentInstallationId, hint.TargetInstallationId);
        await team.DeliverConsultationAsync(peer, hint.DataJson, hint.Id);
        await team.StartHostsAsync();
        await team.DeliverConsultationAsync(peer, hint.DataJson, hint.Id);
        Assert.Equal(1, calls);
        Assert.Single(await db.WorkItemComments.Where(c => c.Kind == "discussion.reply" && c.CausationId == $"{question.Id:D}:1").ToListAsync());
        Assert.Null((await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == work.ItemId)).WaitingDependencyJson);
        Assert.Null((await db.AgentWorkAttempts.AsNoTracking().SingleAsync(a => a.AgentWorkItemId == lease.WorkId)).FinishedAt);
    }

    private sealed class FieldWorker(Guid colleague) : CSweetAgentBase
    {
        public override string AgentId => "example.field-worker";
        public override string Version => "1.0.0";
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
            AgentRuntimeContext context, CancellationToken ct)
        {
            var discussion = Assert.IsType<TicketCollaboration>(context.Collaboration);
            // A quoted name in the body must never redirect the response.
            var comment = await discussion.AskAsync(colleague, "Which sample? The earlier note quoted @Victor: for background.", ct);
            var work = DeserializePayload<WorkExecutionAssignment>(request.Arguments)!;
            return AgentWorkResult.Success(new WorkExecutionOutcomeV1(work.StageExecutionId, work.AttemptId,
                WorkExecutionDispositions.Blocked, "blocked", "Field observations incomplete.",
                JsonSerializer.SerializeToElement(new { comment.Id }), [], []));
        }
    }

    [WorkInputInferenceTests.LiveInputTheory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    public Task Ticket_consultation_live_16(bool software) => ReplayConsultationAsync(software, false, true);

    private async Task ReplayConsultationAsync(bool software, bool revoke, bool live)
    {
        var json = JsonSerializerOptions.Web;
        var model = new FirstSprintModel(false) {
            Pitch = "Build Stackfall as a static browser game with a falling four-block piece.",
            Outcome = Checkout, SetupTitle = "Render the opening board from a clean checkout" };
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: software);
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model, includeQuality: true);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var db = platform.Db;
        db.ChangeTracker.Clear();
        var item = await db.WorkItemExecutions.Include(i => i.Stages).Include(i => i.WorkItem).SingleAsync();
        var current = item.Stages.Single();
        current.Traversal = item.Traversal = 2;
        item.ItemIdentifier = item.WorkItem!.Identifier = "#16";
        void Retain(string stageKey, AgentCoordinationParticipant actor, object row)
        {
            var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = stageKey, Traversal = 1,
                Status = WorkStageExecutionStatus.Completed, ItemExecutionId = item.Id,
                OrganizationUserId = actor.OrganizationUserId, AgentInstallationId = actor.AgentInstallationId };
            var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Attempt = 1,
                IdempotencyKey = stageKey, Status = WorkExecutionAttemptStatus.Completed };
            attempt.ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(stage.Id, attempt.Id,
                WorkExecutionDispositions.Completed, "completed", "Retained assessment",
                JsonSerializer.SerializeToElement(new { criteria = new[] { row } }), [], []), json);
            stage.Attempts.Add(attempt);
            db.WorkStageExecutions.Add(stage);
        }
        Retain("technical-review", platform.Victor, new { criterionText = Checkout, satisfied = true, evidence = Review });
        Retain("quality", platform.Quality, new { criterion = Checkout, satisfied = false, evidence = Inspection });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        var actors = new[] { platform.Engineer, platform.Victor, platform.Quality, platform.Gabriel };
        int judgments = 0;
        var incident = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "stackfall-16-disagreement.json")));
        var compatibilityChecked = false;
        foreach (var actor in actors)
            team.SetModel(actor, live ? Environment.GetEnvironmentVariable("CSWEET_INPUT_MODEL")! : "scripted", async (r, ct) =>
            {
                judgments++;
                var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                    role = m.GetProperty("role").GetString(), content = m.GetProperty("text").GetString()! }).ToList();
                if (r.TryGetProperty("instructions", out var instruction) && instruction.ValueKind == JsonValueKind.String)
                    messages.Insert(0, new { role = (string?)"system", content = instruction.GetString()! });
                var prompt = string.Join("\n", messages.Select(m => m.content));
                string text;
                if (live)
                {
                    var body = new Dictionary<string, object?> {
                        ["messages"] = messages, ["model"] = Environment.GetEnvironmentVariable("CSWEET_INPUT_MODEL"),
                        ["temperature"] = 0.1, ["max_tokens"] = 4096, ["chat_template_kwargs"] = new { enable_thinking = false } };
                    if (r.TryGetProperty("responseSchema", out var schema) && schema.ValueKind == JsonValueKind.Object)
                        body["response_format"] = new { type = "json_schema", json_schema = new { name = "ticket", schema } };
                    using var response = await http.PostAsJsonAsync(Environment.GetEnvironmentVariable("CSWEET_INPUT_URL")!.TrimEnd('/') + "/chat/completions", body, ct);
                    response.EnsureSuccessStatusCode();
                    var value = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    text = value.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;
                }
                else if (prompt.Contains("consult (array"))
                {
                    Assert.Contains(Review, prompt);
                    Assert.Contains(JsonSerializer.Serialize(Inspection, json), prompt);
                    text = !software && judgments == 1 ? incident.GetProperty("fenced").GetString()! :
                        JsonSerializer.Serialize(new { consult = new[] { platform.Victor.DisplayName, platform.Quality.DisplayName },
                        question = "Can we retain .csweet/pipeline.json and .gitignore when the entire checkout must have exactly three files? What is the verified remedy?" });
                }
                else if (prompt.Contains("compatible (boolean)"))
                {
                    Assert.Contains("plus the prerequisite-listed", prompt);
                    Assert.Contains(Checkout, prompt);
                    Assert.DoesNotContain(Inspection, prompt);
                    compatibilityChecked = true;
                    text = JsonSerializer.Serialize(new { compatible = false, reason = "Three files plus the mandatory pipeline declaration is four. A change to the pipeline or the approved scope is needed." });
                }
                else if (prompt.Contains("requiresDecision"))
                {
                    Assert.Contains("Five tracked files", prompt);
                    Assert.Contains("The pipeline is required", prompt);
                    text = !software ? incident.GetProperty("proposal").GetRawText() :
                        incident.GetProperty("decision").GetRawText();
                }
                else
                {
                    Assert.Contains("Can we retain", prompt);
                    text = actor == platform.Victor ? "The pipeline is required. Escalate a change to the pipeline owner." :
                        "Five tracked files violate the literal three. Verify a clean checkout without exclusions.";
                }
                output.WriteLine(actor.DisplayName + " — " + text);
                return new { text };
            });
        await team.StartHostsAsync();
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var work = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        var directory = JsonSerializer.Deserialize<TicketDiscussionContext>(
            Assert.Single(work.Evidence, e => e.Kind == TicketDiscussionContext.EvidenceKind).Value, json)!;
        Assert.Equal(2, directory.Observations.Length);
        Assert.Contains(directory.Peers, p => p.EmployeeId == platform.Quality.OrganizationUserId);
        Assert.DoesNotContain(directory.Peers, p => p.EmployeeId == platform.Engineer.OrganizationUserId);
        async Task<AgentWorkResult> Run(WorkExecutionAssignment assignment)
        {
            // The starter sprint has no source binding. Replay the approved root pipeline evidence from #16.
            var result = await team.RunConsultationAsync(platform.Engineer, assignment with
            { Evidence = [.. assignment.Evidence, new("repository-pipeline", ".csweet/pipeline.json", ".")] });
            Assert.True(result.Succeeded, result.Error);
            return result;
        }
        var request = await Run(work);
        await platform.ReportExecutionAsync(lease, request);
        var question = await db.WorkItemComments.AsNoTracking().SingleAsync(c => c.WorkItemId == work.ItemId && c.Kind == "discussion.request");
        var hints = await db.AgentPlatformEventOutbox.AsNoTracking().Where(e => e.EventType == WorkItemDiscussion.Changed &&
            e.IdempotencyKey.StartsWith($"ticket-discussion:{question.Id:N}:")).ToListAsync();
        var directed = hints.Where(e => JsonDocument.Parse(e.DataJson).RootElement.GetProperty("consultation").GetBoolean()).ToArray();
        Assert.InRange(directed.Length, 1, 3);
        if (!live) Assert.Equal(2, directed.Length);
        Assert.All(hints, hint => Assert.Equal(directed.Contains(hint),
            JsonDocument.Parse(hint.DataJson).RootElement.GetProperty("requiresResponse").GetBoolean()));
        foreach (var hint in directed)
        {
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            var peer = actors.Single(a => a.AgentInstallationId == hint.TargetInstallationId);
            await team.DeliverConsultationAsync(peer, hint.DataJson, hint.Id);
            await team.StartHostsAsync();
            var before = judgments;
            await team.DeliverConsultationAsync(peer, hint.DataJson, hint.Id);
            Assert.Equal(before, judgments);
        }
        var replies = await db.WorkItemComments.AsNoTracking().Where(c => c.WorkItemId == work.ItemId &&
            c.Kind == "discussion.reply" && c.CausationId == $"{question.Id:D}:1").ToListAsync();
        Assert.Equal(directed.Select(h => h.TargetInstallationId!.Value).Order(), replies.Select(r => r.AuthorSubjectId).Order());
        if (revoke)
        {
            var id = directed.First().TargetInstallationId;
            foreach (var grant in await db.ScopedActionGrants.Where(g => g.SubjectId == id &&
                         g.Action == CSweet.Contracts.WorkManagement.WorkItemActions.Comment).ToListAsync())
                grant.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "work.input.stopped").ToListAsync());
            return;
        }
        var resume = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var next = resume.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.Equal(work.StageExecutionId, next.StageExecutionId);
        Assert.Equal(work.AssignmentRevision, next.AssignmentRevision);
        Assert.NotEqual(work.AttemptId, next.AttemptId);
        var answers = JsonSerializer.Deserialize<TicketAnswers>(Assert.Single(next.Evidence,
            e => e.Kind == TicketDiscussionContext.AnswersKind).Value, json)!;
        Assert.Equal(replies.Select(r => r.Id).Order(), answers.Replies.Select(r => r.CommentId).Order());
        if (software)
        {
            // The worker disappeared after the answers were dispatched and before reporting a decision.
            platform.AdvanceToReviewRetry((await db.AgentWorkItems.AsNoTracking().SingleAsync(w => w.Id == resume.WorkId)).DeadlineAt);
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            var interrupted = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == work.StageExecutionId);
            platform.AdvanceToReviewRetry(interrupted.RetryAt!.Value);
            await team.StartHostsAsync();
            resume = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
            next = resume.Payload.Deserialize<WorkExecutionAssignment>(json)!;
            var recovered = JsonSerializer.Deserialize<TicketAnswers>(Assert.Single(next.Evidence,
                e => e.Kind == TicketDiscussionContext.AnswersKind).Value, json)!;
            Assert.Equal(question.Id, recovered.QuestionId);
            Assert.Equal(answers.Replies, recovered.Replies);
        }
        var outcome = await Run(next);
        if (!live && !software) Assert.True(compatibilityChecked);
        var decision = outcome.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
        Assert.Contains(WorkExecutionDiagnostics.DecisionRequired, decision.Diagnostics!);
        Assert.Contains("pipeline", decision.Summary, StringComparison.OrdinalIgnoreCase);
        await platform.ReportExecutionAsync(resume, outcome);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == work.StageExecutionId)).Status);
        Assert.Single(await db.UserNotifications.Where(n => n.Category == "AgentTicketDecisionRequired" &&
            n.RecipientOrganizationUserId == platform.Gabriel.OrganizationUserId).ToListAsync());
        var escalation = Assert.Single(await db.AgentPlatformEventOutbox.AsNoTracking().Where(e =>
            e.EventType == CommunicationEvents.MessageMentioned &&
            e.TargetInstallationId == platform.Gabriel.AgentInstallationId && e.DataJson.Contains(work.TaskItemId.ToString())).ToListAsync());
        var message = JsonSerializer.Deserialize<CommunicationMessageMentionedEvent>(escalation.DataJson, json)!;
        Assert.Equal(platform.Engineer.OrganizationUserId, message.SenderOrganizationUserId);
        Assert.Contains("pipeline", message.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "work.input.available").ToListAsync());
        Assert.Single(await db.WorkItemComments.Where(c => c.Kind == "discussion.request").ToListAsync());
        Assert.Equal(software ? 3 : 2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == work.StageExecutionId));
    }

    internal sealed partial class PlanningTeam
    {
        public async Task AskWithoutWaitingAsync(WorkExecutionAssignment work, AgentCoordinationParticipant colleague)
        {
            var actor = platform.Engineer;
            var host = new CSweet.Agent.Testing.AgentTestHost(new FieldWorker(colleague.OrganizationUserId),
                platforms[actor.OrganizationUserId], new AgentIdentity(actor.OrganizationUserId.ToString(), actor.DisplayName,
                    null, actor.Role, null, [], null, null, null), platform.Organization.ToString(), actor.AgentInstallationId.ToString());
            var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, work);
            Assert.True(result.Succeeded, result.Error);
        }

        public Task<AgentWorkResult> RunConsultationAsync(AgentCoordinationParticipant actor, WorkExecutionAssignment work) =>
            hosts[actor.OrganizationUserId].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, work);

        public async Task DeliverConsultationAsync(AgentCoordinationParticipant actor, string data, Guid id)
        {
            var answer = await hosts[actor.OrganizationUserId].DeliverEventAsync(WorkItemDiscussion.Changed,
                JsonSerializer.Deserialize<JsonElement>(data), id);
            Assert.True(answer.Succeeded, answer.Error);
        }
    }
}
