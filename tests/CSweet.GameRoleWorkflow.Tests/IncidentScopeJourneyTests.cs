extern alias Director;
extern alias Producer;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Communications;
using Microsoft.EntityFrameworkCore;
using Marcus = Director::CSweet.Agent.Director.VideoGame.VideoGameDirectorAgent;
using Gabriel = Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task P3_manager_binds_only_the_reserved_direction_and_replays_once(bool alternate) =>
        ExerciseDirectionAsync(alternate, false);

    [SavedReviewFact, Trait("Category","AgentHarness"), Trait("Category","LiveModel")]
    public Task Live_producer_separates_reminders_from_the_release_decision() => ExerciseDirectionAsync(false, true);

    [SavedReviewFact, Trait("Category","AgentHarness"), Trait("Category","LiveModel")]
    public Task Live_director_separates_reminders_from_the_release_decision() => ExerciseDirectionAsync(true, true);

    private static async Task ExerciseDirectionAsync(bool alternate, bool live)
    {
        await using var studio = new FreshTeamSprintPlatform();
        await studio.OpenAsync("Prism Break");
        var director = await studio.AddProjectDirectorAsync();
        var actor = alternate ? director : studio.Gabriel;
        var db = studio.Db;
        var org = studio.Organization;
        var human = await db.CoreOrganizationUsers.SingleAsync(x => x.DisplayName == "Business owner");
        var grant = await db.AgentInstallationGrants.SingleAsync(g => g.AgentInstallationId == actor.AgentInstallationId);
        grant.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectHealthCapabilities.Incidents,
            ProjectHealthCapabilities.Diagnostics, ProjectHealthCapabilities.Presentation, ProjectHealthCapabilities.Resolution });
        var personal = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, OwnerOrganizationUserId = actor.OrganizationUserId,
            Kind = WorkBoardKind.Personal, Key = "personal-checks" };
        db.Add(personal);
        var health = new ProjectHealthService(db, new(db, TimeProvider.System), TimeProvider.System);
        const string requirement = "Only the business owner can choose whether to keep the existing sound effects or reserve an additional $350 for the release. The team has no authority to decide this budget.";
        WorkTask TaskFor(int number, string title, bool reminder) => new() { Id = Guid.NewGuid(), OrganizationId = org,
            Identifier = "BRICK-" + number, Title = title, AssignedEmployeeId = actor.OrganizationUserId,
            BoardId = reminder ? personal.Id : studio.Board, Status = WorkTaskStatus.Failed, UpdatedAt = DateTimeOffset.UtcNow,
            PersonalWorkContextJson = reminder ? JsonSerializer.Serialize(new { workstreamId = studio.Project }) : null,
            WaitingOnOrganizationUserId = reminder ? null : human.Id, WaitingReason = reminder ? null : requirement,
            BlockReason = reminder ? "The team has not located a matching record for this reminder." : requirement };
        var original = TaskFor(11, "Keyboard input", false);
        original.Status = WorkTaskStatus.Completed;
        original.WaitingOnOrganizationUserId = null;
        original.BlockReason = original.WaitingReason = null;
        db.Add(original);
        var release = TaskFor(20, "Release sound budget", false);
        db.Add(release);
        db.Add(new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = studio.Project,
            Summary = "Unrelated soundtrack license", Status = "Decided", Rationale = "Unrelated contractor",
            RequestedByOrganizationUserId = actor.OrganizationUserId });
        var provider = Guid.NewGuid();
        var model = live ? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "fixture";
        var calls = 0;
        var accepted = 0;
        var transportFailures = new List<Exception>();
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        string? actualOutcome = null;
        async Task Deliver(ProjectHealthHint? hint, Guid eventId, bool needsInput, CommunicationMessageReceivedEvent? answer = null)
        {
            var runtime = new AgentTestRuntime();
            // This manager is authorized to record direction, not to spend money.
            if (answer is null) studio.Connect(runtime, actor);
            runtime.RegisterCapability<ReadIncidentResolution, IncidentResolutionContext>(ProjectHealthCapabilities.Resolution,
                (r, ct) => health.ReadResolutionAsync(org, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (r, ct) => health.ReadIncidentsAsync(org, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<ReadProjectDiagnostics, ProjectDiagnosticsPage>(ProjectHealthCapabilities.Diagnostics,
                (r, ct) => health.ReadDiagnosticsAsync(org, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<UpdateManagementIncidentPresentation, ManagementIncident>(ProjectHealthCapabilities.Presentation,
                async (r, ct) => {
                    var saved = await health.UpdatePresentationAsync(org, actor.OrganizationUserId, r, ct);
                    accepted++;
                    return saved;
                });
            runtime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, async (input, ct) =>
            {
                try
                {
                    Assert.DoesNotContain("Unrelated soundtrack license", input.GetRawText());
                    if (!needsInput) Assert.DoesNotContain("$350", input.GetRawText());
                    string text;
                    if (answer is not null) Assert.Contains("Keep the current sound budget.", input.GetRawText());
                    if (live)
                    {
                        var messages = input.GetProperty("messages").EnumerateArray().Select(m => new {
                            role = m.GetProperty("role").GetString(), content = m.GetProperty("text").GetString() }).ToArray();
                        using var response = await client.PostAsJsonAsync(Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL")!.TrimEnd('/') + "/chat/completions",
                            new { model, messages, response_format = new { type = answer is null ? "json_object" : "text" }, temperature = 0.1,
                                max_tokens = 8192, chat_template_kwargs = new { enable_thinking = false } }, ct);
                        response.EnsureSuccessStatusCode();
                        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                        text = result.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;
                        if (answer is null)
                        {
                            var judgment = ManagerIncidentCoordinator.ParseReport(text, new string('a', 64));
                            Assert.Equal(needsInput, judgment.RequiresOwnerInput);
                        }
                    }
                    else if (answer is not null) text = "The existing sound budget stands. I have recorded the direction for review.";
                    else
                    {
                        // Replay the original incorrect judgment on unrelated work as well.
                        text = JsonSerializer.Serialize(new IncidentOwnerReport("Release sound budget",
                            "The owner must choose the release sound budget.", "Existing sounds remain available.",
                            "Choose whether to expand the budget.",
                            [new("retain","Keep existing sounds","Use existing sounds.","Keep existing sounds."),
                             new("reserve","Reserve budget","Reserve the additional budget.","Request the additional budget.")],
                            "retain","") { RequiresOwnerInput = true, OwnerInputReason = "Which sound budget should the release use?" });
                    }
                    if (answer is not null) actualOutcome = text;
                    calls++;
                    return JsonSerializer.SerializeToElement(new { text });
                }
                catch (Exception ex) { transportFailures.Add(ex); throw; }
            });
            var host = new AgentTestHost(alternate ? new Marcus() : new Gabriel(), runtime,
                new(actor.OrganizationUserId.ToString(), actor.DisplayName, null, actor.Role, null, [], null, null, null),
                org.ToString(), actor.AgentInstallationId.ToString());
            var configured = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, new UpdateAgentConfigurationRequest(
                new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(provider),
                    ["llmModel"] = JsonSerializer.SerializeToElement(model) }));
            Assert.True(configured.Succeeded, configured.Error);
            var result = answer is null
                ? await host.DeliverEventAsync(ProjectHealthEvents.OwnerReportRequested, hint!, eventId)
                : await host.DeliverEventAsync(CommunicationEvents.MessageReceived, answer, eventId);
            Assert.True(transportFailures.Count == 0, string.Join("\n", transportFailures));
            Assert.True(result.Succeeded, result.Error);
        }
        foreach (var item in new[] { TaskFor(101, "Check keyboard QA for #11", true),
                     TaskFor(117, "Verify the cleanup evidence for #17", true), release })
        {
            var needed = item == release;
            if (!needed) db.Add(item);
            var incident = new ProjectIncident { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = studio.Project,
                AffectedWorkItemId = item.Id, ProducerEmployeeId = studio.Gabriel.OrganizationUserId,
                ReporterOrganizationUserId = actor.OrganizationUserId, CurrentRecipientId = human.Id,
                Fingerprint = $"ticket:{item.Id:N}", Reason = "Ticket failed", DetectedAt = DateTimeOffset.UtcNow };
            db.Add(incident);
            await db.SaveChangesAsync();
            var hint = new ProjectHealthHint(studio.Project, incident.Id, incident.Revision);
            var eventId = Guid.NewGuid();
            var before = calls;
            await Deliver(hint, eventId, needed);
            db.ChangeTracker.Clear();
            await Deliver(hint, eventId, needed);
            await health.DeliverAsync(default);
            Assert.Equal(before + 1, calls);
            if (!needed)
            {
                Assert.Empty(await db.ExecutiveDecisions.ToArrayAsync());
                Assert.DoesNotContain(await health.ReadAttentionAsync(org, human.Id, default), x => x.HasUserAction);
                Assert.Equal(WorkTaskStatus.Failed, (await db.CoreWorkTasks.SingleAsync(t => t.Id == item.Id)).Status);
            }
        }
        Assert.Equal(3, accepted);
        Assert.Equal(WorkTaskStatus.Completed, (await db.CoreWorkTasks.SingleAsync(t => t.Id == original.Id)).Status);
        var card = Assert.Single(await health.ReadAttentionAsync(org, human.Id, default), x => x.HasPendingDecision);
        var choice = Assert.Single(await db.ExecutiveDecisions.ToArrayAsync());
        Assert.Equal(choice.Id, card.ResolutionDecision!.Id);
        var decisions = new ExecutiveDecisionService(db, new ChatTurnService(db));
        var reply = await decisions.AnswerAsync(org, choice.ConversationId, choice.Id, human.Id,
            new(null, "Keep the current sound budget.", "direction"));
        Assert.True(reply.Succeeded, reply.Message);
        db.ChangeTracker.Clear();
        var routed = await health.ReadResolutionAsync(org, actor.OrganizationUserId, new(choice.Id, reply.Turn!.Id), default);
        Assert.Equal(release.Id, routed.Incident.AffectedWorkItemId);
        Assert.Equal(actor.OrganizationUserId, Assert.Single(db.ChatTurns).TargetAgentOrganizationUserId);
        Assert.Equal("Keep the current sound budget.", routed.IntendedOutcome);

        var message = await db.CoreConversationMessages.SingleAsync(m => m.Id == routed.SourceMessageId);
        var incoming = new CommunicationMessageReceivedEvent(Guid.NewGuid(), routed.ConversationId.ToString(), human.Id.ToString(),
            message.Content, new Dictionary<string, string> { [ManagerIncidentCoordinator.DecisionContextKey] = choice.Id.ToString() },
            routed.TurnId, 1, routed.SourceMessageId);
        await Deliver(null, message.Id, true, incoming);
        db.ChangeTracker.Clear();
        await Deliver(null, message.Id, true, incoming);
        Assert.Equal(4, calls);
        Assert.Equal(4, accepted);
        Assert.False(string.IsNullOrWhiteSpace(actualOutcome));
        var consumed = await health.ReadResolutionAsync(org, actor.OrganizationUserId, new(choice.Id, reply.Turn.Id), default);
        Assert.True(consumed.AlreadyHandled);
        Assert.Equal(actualOutcome!.Trim(), consumed.RecordedOutcome);
        Assert.Single(await db.ChatTurns.ToArrayAsync());
        Assert.Equal(ExecutiveDecisionStatus.Answered, Assert.Single(await db.ExecutiveDecisions.ToArrayAsync()).Status);
        Assert.DoesNotContain(await health.ReadAttentionAsync(org, human.Id, default), x => x.HasUserAction);
        Assert.Equal(WorkTaskStatus.Completed, (await db.CoreWorkTasks.SingleAsync(t => t.Id == original.Id)).Status);
    }
}
