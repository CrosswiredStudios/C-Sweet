extern alias Producer;
extern alias Technical;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class PlanningAdviceJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("incident")]
    [InlineData("structured-change")]
    [InlineData("prose")]
    [InlineData("unsupported-excerpt")]
    [InlineData("unreadable-interpretation")]
    public async Task Victor_delivers_advice_to_Gabriel_without_an_owner_decision_after_restart(string scenario)
    {
        await using var studio = new FreshTeamSprintPlatform();
        const string pitch = "Prepare the production brief and identify outstanding evidence.";
        await studio.OpenAsync(pitch);
        var prose = scenario is not ("incident" or "structured-change");
        var original = prose ? "Keep the brief. Verify the named owner before publication." :
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prism-breaker-planning-advice.json"));
        if (scenario == "structured-change")
        {
            var fields = JsonNode.Parse(original)!.AsObject();
            fields["proposedChange"] = new JsonObject { ["recommendation"] = "Keep task 1 on hold.", ["requiresEvidence"] = true };
            original = fields.ToJsonString();
        }
        var runtime = new AgentTestRuntime();
        var receiver = new AgentTestRuntime();
        _ = new OperatingStateFixture(runtime);
        _ = new OperatingStateFixture(receiver);
        studio.Connect(runtime, studio.Victor);
        studio.Connect(receiver, studio.Gabriel);
        int generations = 0;
        runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (_, _) => {
            generations++;
            return Task.FromResult<object>(new { text = original });
        });
        int interpretations = 0;
        receiver.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (_, _) => {
            interpretations++;
            var text = scenario switch {
                "unsupported-excerpt" => """{"proposedChange":"Approve delivery.","evidenceNeeded":"Everything has been verified."}""",
                "unreadable-interpretation" => "I cannot split this into fields.",
                _ => """{"proposedChange":"","evidenceNeeded":"Verify the named owner before publication."}"""
            };
            return Task.FromResult<object>(new { text });
        });
        var session = Guid.NewGuid();
        var request = new WorkContributionRequest(studio.Project, studio.Board, "task-1", pitch,
            [new(studio.PitchId, studio.RevisionId, FreshTeamSprintPlatform.Digest(pitch))]);
        var invitation = new AgentCoordinationTurn(Guid.NewGuid(), 0, studio.Gabriel.OrganizationUserId, "Continue", pitch,
            DateTimeOffset.UtcNow, new(WorkContributions.RequestType, "1.0", "review-action:task-1", 1, true,
                JsonSerializer.SerializeToElement(request), "request-digest"));
        var sent = new Dictionary<string, RespondToAgentCoordinationRequest>();
        var received = new Dictionary<string, RespondToAgentCoordinationRequest>();
        void Capture(AgentTestRuntime agent, Dictionary<string, RespondToAgentCoordinationRequest> effects) =>
            agent.RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond, (r, _) => {
                if (!effects.TryAdd(r.IdempotencyKey, r))
                    Assert.Equal(JsonSerializer.Serialize(effects[r.IdempotencyKey]), JsonSerializer.Serialize(r));
                return Task.FromResult(JsonSerializer.Deserialize<AgentCoordinationSession>("{}")!);
            });
        Capture(runtime, sent);
        Capture(receiver, received);
        var senderRequest = new AgentCoordinationTurnRequest(session, 1, 1, "Scoped contribution", pitch, [],
            studio.Victor, studio.Gabriel, false, [invitation]) { SourceKind = "Board", BoardSource = new(studio.Board),
            WorkContext = new(studio.Organization, studio.Project, studio.Team, studio.Board, null, null, null, studio.Project, null, null) };
        for (int delivery = 0; delivery < 2; delivery++)
        {
            var victor = await Host(new Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent(), runtime, studio.Victor);
            var result = await victor.DeliverCoordinationTurnAsync(senderRequest, session);
            Assert.True(result.Succeeded, result.Error);
            var answer = Assert.Single(sent).Value;
            Assert.Equal("Completed", answer.Disposition);
            var artifact = Assert.IsType<AgentCoordinationArtifactSubmission>(answer.Artifact);
            Assert.Equal(original.TrimEnd(), answer.Content.TrimEnd());
            var turn = new AgentCoordinationTurn(session, 1, studio.Victor.OrganizationUserId, answer.Disposition, answer.Content,
                invitation.CreatedAt, new(artifact.Type, artifact.SchemaVersion, artifact.Key, 1, true, artifact.Payload,
                    FreshTeamSprintPlatform.Digest(artifact.Payload.GetRawText())));
            var gabriel = await Host(new Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent(), receiver, studio.Gabriel);
            result = await gabriel.DeliverCoordinationTurnAsync(senderRequest with { Self = studio.Gabriel, Counterpart = studio.Victor,
                IsFinalization = true, Transcript = [invitation, turn], ExpectedRevision = 2, TurnOrdinal = 2 }, session);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("Completed", Assert.Single(received).Value.Disposition);
            var evidence = await WorkContributions.ReadAnswerAsync([invitation, turn], studio.Gabriel.OrganizationUserId,
                studio.Victor.OrganizationUserId, studio.Project, studio.Board, receiver.CreateContext().Platform);
            Assert.NotNull(evidence);
            if (prose)
            {
                Assert.Equal(original, evidence.Answer.Assessment);
                Assert.Equal(scenario == "prose" ? "Verify the named owner before publication." : "", evidence.Answer.EvidenceNeeded);
                Assert.Empty(evidence.Answer.ProposedChange);
            }
            else
            {
                using var incident = JsonDocument.Parse(original);
                var fields = incident.RootElement;
                Assert.Equal(fields.GetProperty("assessment").GetString(), evidence.Answer.Assessment);
                var change = fields.GetProperty("proposedChange");
                Assert.Equal(change.ValueKind == JsonValueKind.Object ? change.GetRawText() : change.GetString(), evidence.Answer.ProposedChange);
                Assert.Equal(fields.GetProperty("evidenceNeeded").EnumerateArray().Select(e => e.GetString()),
                    evidence.Answer.EvidenceNeeded.Split('\n'));
            }
        }
        Assert.Equal(1, generations);
        Assert.Equal(prose ? 1 : 0, interpretations);
        Assert.Empty(studio.Db.ExecutiveDecisions);

        async Task<AgentTestHost> Host(ICSweetAgent agent, AgentTestRuntime services, AgentCoordinationParticipant actor)
        {
            var host = new AgentTestHost(agent, services, new(actor.OrganizationUserId.ToString(), actor.DisplayName,
                null, actor.Role, null, [], null, null, null), studio.Organization.ToString(), actor.AgentInstallationId.ToString());
            var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(studio.PackageId),
                ["llmModel"] = JsonSerializer.SerializeToElement("fixture") };
            var result = await host.ApplyConfigurationAsync(new(actor.AgentInstallationId, "1", settings, settings.Keys.ToArray(), 1, "fixture"));
            Assert.True(result.Succeeded, result.Error);
            return host;
        }
    }
}
