using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("clarify-saved")]
    [InlineData("clarify-saved-hold")]
    [InlineData("clarify-saved-edited")]
    [InlineData("clarify-saved-reuse")]
    [InlineData("clarify-saved-missed")]
    public Task Saved_hold_requires_two_new_runs_before_acceptance(string scenario) => ReplayCorrectionAsync(scenario, false);

    [RetainedCheckoutLiveFact, Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_hold_reaches_release_acceptance() => ReplayCorrectionAsync("clarify-saved", true);

    // Deterministic fixture: two candidate identities over the same small source tree.
    // Live runs read both original archives and both sets of Compute receipts unmodified.
    private static JsonElement PreviousFixture(JsonElement seed)
    {
        var json = JsonSerializerOptions.Web;
        var current = seed.GetProperty("candidate").Deserialize<WorkDeliveryCandidate>(json)!;
        var repo = current.Repositories.Single();
        var earlier = current with { Digest = "", Repositories = [repo with { CandidateCommitSha = new string('b', 40) }] };
        var digest = WorkDeliveryService.Digest(earlier);
        var operations = seed.GetProperty("ops").EnumerateArray().ToArray();
        var text = seed.GetRawText().Replace(repo.CandidateCommitSha, new string('b', 40))
            .Replace(current.Digest, digest).Replace(current.Digest[..16], digest[..16])
            .Replace(operations[0].GetProperty("key").GetString()!.Split(':')[1], Guid.NewGuid().ToString("N"))
            .Replace(seed.GetProperty("delivery").GetProperty("deliveryPlanId").GetString()!, Guid.NewGuid().ToString());
        var copy = JsonNode.Parse(text)!;
        copy["delivery"]!["dependencyItemIds"] = new JsonArray(JsonValue.Create(Guid.NewGuid()));
        foreach (var op in copy["ops"]!.AsArray())
        {
            op!["id"] = Guid.NewGuid();
            op["generation"] = op["generation"]!.GetValue<int>() - 5;
        }
        return JsonSerializer.SerializeToElement(copy);
    }

    internal sealed partial class PlanningTeam
    {
        private OperatingStateFixture producerState = null!;
        public List<(Guid Id, string Sha, string? Digest)> Runs { get; } = [];
        public bool Reconsidered { get; private set; }

        // Restore the persisted decision in the isolated database. Only local board, user,
        // ticket and brief references change. The decision, stop and inventory IDs stay intact.
        public async Task RestoreDirectionAsync(JsonElement held, Guid director, Guid document, Guid revision,
            string digest, Guid ticket, WorkExecutionOutcomeV1 stop)
        {
            var json = JsonSerializerOptions.Web;
            var original = held.GetProperty("decision");
            var row = JsonNode.Parse(original.GetRawText())!;
            var data = row["TypeDataJson"]!;
            var facts = data["facts"]!;
            Assert.Equal(stop.AttemptId, facts["latestOutcome"]!["attemptId"]!.GetValue<Guid>());
            Assert.Equal(stop.StageExecutionId, facts["stageId"]!.GetValue<Guid>());
            facts["boardId"] = platform.Board;
            facts["workItemId"] = ticket;
            facts["latestOutcome"] = JsonSerializer.SerializeToNode(stop, json);
            row["TypeDataJson"] = data.ToJsonString();
            row["OptionsJson"] = original.GetProperty("OptionsJson").GetRawText();
            var evidence = row["EvidenceJson"]!;
            evidence[0]!["resourceId"] = document;
            evidence[0]!["revisionId"] = revision;
            evidence[0]!["digest"] = digest;
            row["EvidenceJson"] = evidence.ToJsonString();
            var decision = row.Deserialize<WorkstreamDecisionRecord>(json)!;
            decision.OrganizationId = platform.Organization;
            decision.WorkstreamId = platform.Project;
            decision.RequestedByOrganizationUserId = platform.Gabriel.OrganizationUserId;
            decision.RequestedByInstallationId = platform.Gabriel.AgentInstallationId;
            decision.DecidedByOrganizationUserId = director;
            Assert.Equal("choice-0", decision.SelectedOptionId);
            platform.Db.WorkstreamDecisions.Add(decision);
            await platform.Db.SaveChangesAsync();
        }

        public async Task RestoreHoldAsync(JsonElement? held, DecisionRecord decision, Guid ticket, WorkExecutionOutcomeV1 outcome,
            WorkDeliveryCandidate candidate, Guid document, Guid revision, string digest)
        {
            var json = JsonSerializerOptions.Web;
            var record = await platform.Db.WorkItemComments.SingleAsync(c => c.WorkItemId == ticket && c.Kind == RetainedCorrection.Kind);
            var basis = AgentOperatingStateKey.Create("correction-verification", new { decision.Id, decision.Revision,
                stageId = outcome.StageExecutionId, outcome.AttemptId, receiptId = record.Id, CandidateDigest = candidate.Digest });
            var key = $"retained:{record.Id:N}:{decision.Id:N}:{decision.Revision}:2:1";
            var request = held is { } capture ? JsonSerializer.Deserialize<WorkContributionRequest>(
                capture.GetProperty("turns")[0].GetProperty("ArtifactPayloadJson").GetString()!, json)! :
                new WorkContributionRequest(platform.Project, platform.Board, basis, record.Body, []);
            Assert.Equal(basis, request.ScopeKey);
            request = request with { WorkstreamId = platform.Project, BoardId = platform.Board, Sources = [new(document,revision,digest)] };
            var answer = held?.GetProperty("turns")[1];
            var payload = answer is { } raw ? JsonSerializer.Deserialize<JsonElement>(raw.GetProperty("ArtifactPayloadJson").GetString()!) :
                JsonSerializer.SerializeToElement(new WorkContributionAnswer("The current release is verified. The earlier one needs a separate record.", "", ""), json);
            var replyDigest = FreshTeamSprintPlatform.Digest(payload.GetRawText()).ToUpperInvariant();
            var heldKey = basis + ":verify-" + replyDigest;
            var sessionId = held?.GetProperty("session").GetProperty("Id").GetGuid() ?? Guid.NewGuid();
            var target = new { ReviewInstallation = platform.Quality.AgentInstallationId, AssignmentRevision = 2, PlanningRevision = 1,
                Commit = candidate.Repositories.Single().CandidateCommitSha };
            var now = DateTimeOffset.UtcNow;
            if (held is { } snapshot)
            {
                Assert.Equal(key, snapshot.GetProperty("session").GetProperty("IdempotencyKey").GetString());
                Assert.Equal(replyDigest, answer!.Value.GetProperty("ArtifactDigest").GetString());
                var states = snapshot.GetProperty("states");
                Assert.Equal(basis, states[0].GetProperty("key").GetString());
                Assert.Equal(heldKey, states[1].GetProperty("key").GetString());
                var saved = states[0].GetProperty("data").GetProperty("payload");
                Assert.Equal(target.Commit, saved.GetProperty("Commit").GetString());
                Assert.Equal(target.AssignmentRevision, saved.GetProperty("AssignmentRevision").GetInt32());
                Assert.Equal(target.PlanningRevision, saved.GetProperty("PlanningRevision").GetInt32());
                var data = states[1].GetProperty("data");
                Assert.Equal("hold", data.GetProperty("payload").GetProperty("Action").GetString());
                var checkpoint = data.Deserialize<AgentOperatingStateResponse>(json)!;
                producerState.Seed(checkpoint with { Id = Guid.NewGuid(), StateKey = heldKey, Revision = 1,
                    CreatedAt = now, UpdatedAt = now });
                Console.WriteLine($"Restored {decision.Id} revision {decision.Revision}, session {sessionId}, saved hold {heldKey}");
            }
            else producerState.Seed(heldKey, new { Action = "hold" });
            producerState.Seed(basis, target);
            producerState.Seed(key, new { Id = sessionId });
            var message = held?.GetProperty("session").GetProperty("Subject").GetString() ?? "Original investigation";
            var invitation = Store(new(WorkContributions.RequestType, "1.0", key, 1, true, JsonSerializer.SerializeToElement(request)));
            var reply = new AgentCoordinationArtifact(WorkContributions.AnswerType, "1.0", key, 1, true, payload, replyDigest);
            sessions[key] = new(sessionId, Guid.NewGuid(), Guid.Empty, Guid.Empty, Guid.Empty, platform.Gabriel, platform.Victor,
                message, message, [message], "Completed", 3, 3, null, false, message, now, now,
                [new(Guid.NewGuid(), 0, platform.Gabriel.OrganizationUserId, "Continue", message, now, invitation),
                 new(Guid.NewGuid(), 1, platform.Victor.OrganizationUserId, "Completed", payload.GetProperty("assessment").GetString()!, now, reply)])
                { SourceKind = "Board", BoardSource = new(platform.Board), WorkContext = new(platform.Organization, platform.Project,
                    platform.Team, platform.Board, null, null, null, Guid.NewGuid(), null, "video-game-production.v2") };
            await FinalizePeerReportAsync(missed: true, restored: true);
        }
    }
}
