extern alias Producer;
extern alias Director;
using GameDirector = Director::CSweet.Agent.Director.VideoGame.VideoGameDirectorAgent;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using ProducerAgent = Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class ProposalBillingRecoveryTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task ResumedProposalAndLateOriginalDeliveryShareOneApproval() => RunProposalAsync(null);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public Task Producer_selects_only_applicable_director_milestones_after_restart(bool publicRelease) =>
        RunProposalAsync(publicRelease);

    private static async Task RunProposalAsync(bool? publicRelease)
    {
        var org = Guid.NewGuid();
        var session = Guid.NewGuid();
        var producer = new AgentCoordinationParticipant(Guid.NewGuid(), Guid.NewGuid(), "Producer", "Producer");
        var manager = new AgentCoordinationParticipant(Guid.NewGuid(), Guid.NewGuid(), "Director", "Director");
        var template = new WorkstreamPlanProposalV2Request("Game", "Playable game", ["Playable"], "Concept",
            producer.OrganizationUserId, null, [], [], null, null, null, null, "Deliver", "template",
            "video-game-production.v2", 8, JsonSerializer.SerializeToElement(new { }),
            new(null, 14, [], ["launch"], [], null), [],
            [new("artifact", Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), "video-game.vision.v1", "Accepted")]);
        if (publicRelease.HasValue)
        {
            var offer = GameDirector.OfferMilestones(DateTimeOffset.UtcNow);
            template = template with { LifecycleStage = "concept", InitialMilestones = offer.Candidates,
                AuthorityEnvelope = template.AuthorityEnvelope with { AgentAuthorizedActionKeys = offer.GateActions } };
        }
        var evidence = template.InitialEvidence.Single();
        var now = DateTimeOffset.UtcNow;
        var original = new AgentCoordinationTurnRequest(session, 1, 1, "Create project", "Review", [],
            producer, manager, false, [new(Guid.NewGuid(), 0, manager.OrganizationUserId, "Continue",
                "Prepare proposal", now, new("video-game.project-foundation.request.v1", "1.0", "vision", 1,
                    true, JsonSerializer.SerializeToElement(template, JsonSerializerOptions.Web), "digest"))]);
        var cache = new Dictionary<string, AgentOperatingStateResponse>();
        var approvals = new Dictionary<string, Guid>();
        var replies = new List<RespondToAgentCoordinationRequest>();
        var models = 0;
        var originalEvent = Guid.NewGuid();
        var resumedEvent = Guid.NewGuid();
        foreach (var (request, delivery) in new[] { (original with { ExpectedRevision = 3 }, resumedEvent),
                     (original with { ExpectedRevision = 3 }, resumedEvent), (original, originalEvent) })
        {
            var runtime = new AgentTestRuntime()
                .RegisterCapability<JsonElement, ArtifactDocument>(PlatformCapabilities.ArtifactRead, (_, _) =>
                    Task.FromResult(new ArtifactDocument(evidence.ResourceId, "Pitch", evidence.TypeKey, "Approved",
                        evidence.RevisionId, null, evidence.RevisionId, null, null,
                        [new(evidence.RevisionId!.Value, 1, null, "Approved scope", evidence.Digest!, "Accepted", now, null, null)])))
                .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                    (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(cache.GetValueOrDefault(r.StateKey))))
                .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                    (r, _) => Task.FromResult(cache[r.StateKey] = new AgentOperatingStateResponse(Guid.NewGuid(), r.StateKey,
                        "test", 1, "Active", new Dictionary<string, string>(), [], r.StateKey, [], Guid.NewGuid(), r.Payload, 1, now, now)))
                .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (_, _) =>
                {
                    models++;
                    return Task.FromResult(JsonSerializer.SerializeToElement(new {
                        text = publicRelease is bool launch ? JsonSerializer.Serialize(new {
                            outcome = "Playable game", rationale = "Keep checkpoints for the approved scope.",
                            successCriteria = new[] { "Verify the playable loop" },
                            gateScope = new { preProduction = false, prototype = true, verticalSlice = false, production = false,
                                alpha = false, beta = false, releaseCandidate = launch, launch, stabilization = false },
                            profileData = new { }, authorityEnvelope = new { agentAuthorizedActionKeys = new[] { "*" } }
                        }) : JsonSerializer.Serialize(template, JsonSerializerOptions.Web), role = "assistant" }));
                })
                .RegisterCapability<WorkstreamPlanProposalV2Request, MutationResponse>("platform.workstream.plan.propose.v2", (plan, _) =>
                {
                    if (publicRelease is bool launch)
                    {
                        string[] expected = launch ? ["vision-approved", "prototype-validated", "release-candidate-approved", "launch-approved"]
                            : ["vision-approved", "prototype-validated"];
                        Assert.Equal(expected, plan.InitialMilestones.Select(m => m.Key));
                        var actions = plan.AuthorityEnvelope.AgentAuthorizedActionKeys;
                        Assert.DoesNotContain("*", actions);
                        Assert.Contains("gate:prototype-validated:decide", actions);
                        Assert.DoesNotContain("gate:beta-exit:decide", actions);
                        Assert.DoesNotContain("gate:launch-approved:decide", actions);
                        Assert.All(plan.InitialMilestones, m =>
                            Assert.Equal(template.InitialMilestones.Single(c => c.Key == m.Key).RequiredEvidenceTypeKeys, m.RequiredEvidenceTypeKeys));
                    }
                    approvals.TryAdd(plan.IdempotencyKey, Guid.NewGuid());
                    return Task.FromResult(new MutationResponse(false, 0, approvals[plan.IdempotencyKey], "Pending"));
                })
                .RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond, (reply, _) =>
                {
                    replies.Add(reply);
                    return Task.FromResult(new AgentCoordinationSession(session, Guid.NewGuid(), default, default, default,
                        manager, producer, "Create project", "Review", [], "Active", 4, 2, manager.OrganizationUserId, false, null, now, now, []));
                });
            var agent = new ProducerAgent();
            var context = runtime.CreateContext(identity: new(producer.OrganizationUserId.ToString(), "Producer", null,
                "Producer", null, [], null, manager.OrganizationUserId.ToString(), "Director"));
            await agent.ExecuteCapabilityAsync(new(Guid.NewGuid(), AgentConfigurationCapabilities.Update,
                JsonSerializer.SerializeToElement(new UpdateAgentConfigurationRequest(new Dictionary<string, JsonElement> {
                    ["llmProviderId"] = JsonSerializer.SerializeToElement(org), ["llmModel"] = JsonSerializer.SerializeToElement("test")
                }))), context, default);
            var host = new AgentTestHost(agent, runtime, context.Identity, org.ToString(), producer.AgentInstallationId.ToString());
            var result = await host.DeliverCoordinationTurnAsync(request, delivery);
            Assert.True(result.Succeeded, result.Error);
        }
        var approval = Assert.Single(approvals);
        Assert.Equal($"producer-project-foundation:{session:N}:1", approval.Key);
        Assert.Equal(1, models);
        Assert.Equal(3, replies.Count);
        Assert.Single(replies.Select(r => r.IdempotencyKey).Distinct());
        Assert.All(replies, r => Assert.Equal(approval.Value, r.Artifact!.Payload.GetProperty("proposalId").GetGuid()));
    }
}
