using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.TechnicalDirector.VideoGame;
using CSweet.Agent.TechnicalDirector.VideoGame.Tests;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.TicketReplay.Tests;

public sealed class TechnicalReviewReplayTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    [TicketReplayFact, Trait("Category", "AgentHarness")]
    public Task Victor_reviews_the_gated_publication() => ReviewAsync(Environment.GetEnvironmentVariable("CSWEET_REVIEW_FIXTURE")!, scripted: false);

    private sealed class PublicationFactAttribute : FactAttribute
    {
        public PublicationFactAttribute()
        {
            if (!File.Exists(Environment.GetEnvironmentVariable("CSWEET_REVIEW_FIXTURE")))
                Skip = "Requires the retained submission harness's published review fixture.";
        }
    }

    [PublicationFact, Trait("Category", "AgentHarness")]
    public Task Victor_receives_the_publication_receipt_in_his_decision() => ReviewAsync(Environment.GetEnvironmentVariable("CSWEET_REVIEW_FIXTURE")!, scripted: true);

    internal static async Task ReviewAsync(string fixturePath, bool scripted)
    {
        var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(fixturePath)).RootElement;
        var planning = fixture.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(Json)!;
        var publication = fixture.GetProperty("outcome").Deserialize<WorkExecutionOutcomeV1>(Json)!;
        var source = fixture.GetProperty("source").GetString()!;
        var target = fixture.GetProperty("target").GetString()!;
        Assert.Equal("code-published", publication.OutcomeCode);
        Assert.Contains(publication.Evidence, e => e.Kind == "commit" && e.Value == source);
        var repository = fixture.GetProperty("repositoryId").GetGuid();
        var installation = Guid.NewGuid();
        var deliveryPlan = Guid.NewGuid();
        var item = JsonSerializer.Deserialize<WorkItem>("{}", Json)! with
        {
            Id = fixture.GetProperty("itemId").GetGuid(), Title = fixture.GetProperty("title").GetString()!,
            Planning = planning, PlanningRevision = 1,
            Delivery = new(repository, planning.Requirements, planning.AcceptanceCriteria, planning.Constraints)
                { DeliveryPlanId = deliveryPlan, BaseBranch = "story" },
            StageAssignments = [new("technical-review", "AgentInstallation", AgentInstallationId: installation)]
        };
        var digest = planning.ArtifactPackageDigest!.Sha256;
        var input = new WorkExecutionInputV1(Guid.NewGuid(), Guid.NewGuid(), 1, planning)
        {
            AssignmentRequirements = new("game-technical-director", [], [], ["work.execution.run"]),
            AssignmentSelection = new(installation, 1, digest, [], digest, DateTimeOffset.UtcNow),
            AllowedOutcomeCodes = ["approved", "rejected", "blocked"]
        };
        var prior = fixture.GetProperty("priorOutcomes").Deserialize<WorkExecutionOutcomeV1[]>(Json)!;
        var assignment = JsonSerializer.Deserialize<WorkExecutionAssignment>("{}", Json)! with
        {
            Scope = "Task", PolicyRevisionId = Guid.NewGuid(), SprintExecutionId = Guid.NewGuid(), ExecutionId = Guid.NewGuid(),
            StageExecutionId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), BoardId = Guid.NewGuid(),
            SprintId = Guid.NewGuid(), ItemId = item.Id, AssignmentRevision = 1, PlanningRevision = 1, Attempt = prior.Length + 1,
            Deadline = DateTimeOffset.UtcNow.AddHours(2), StageKey = "technical-review", DeliveryPlanId = deliveryPlan,
            AgentInstallationId = installation, Item = JsonSerializer.SerializeToElement(item, Json), Evidence = [],
            PermittedOutcomes = input.AllowedOutcomeCodes, PriorOutcomes = [.. prior, publication], Input = JsonSerializer.SerializeToElement(input, Json)
        };
        var patch = fixture.GetProperty("patch").GetString()!;
        var reference = new GitMergeReview(Guid.NewGuid(), repository, item.Id, item.Title, source, null, "", [], [], "AwaitingValidation")
        {
            ChangedFiles = fixture.GetProperty("files").Deserialize<string[]>()!,
            SourceBranch = publication.Output.GetProperty("SourceBranch").GetString(), TargetBranch = "story", TargetCommitSha = target,
            PatchDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch))),
            ImplementationEvidence = fixture.GetProperty("validations").Deserialize<GitValidationResult[]>(Json)!
        };
        using var model = new LocalReviewModel();
        var delivered = false;
        Task<JsonElement> ReviewTurn(JsonElement request, CancellationToken token)
        {
            if (!scripted) return model.ReplyAsync(request, token);
            var payload = JsonDocument.Parse(request.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
            object reply;
            if (payload.TryGetProperty("page", out _))
                reply = new { summary = "Inspected this file.", blockingFindings = Array.Empty<object>(), observations = Array.Empty<string>(), questions = Array.Empty<string>() };
            else
            {
                var receipts = payload.GetProperty("reference").GetProperty("implementationEvidence").Deserialize<GitValidationResult[]>(Json)!;
                Assert.Equal(Assert.Single(reference.ImplementationEvidence, r => r.Command == "node .csweet/pre-review-scenario.mjs"),
                    Assert.Single(receipts, r => r.Command == "node .csweet/pre-review-scenario.mjs"));
                delivered = true;
                reply = new { summary = "Reviewed the supplied publication.", additionalFindings = Array.Empty<object>(), resolutions = Array.Empty<object>(),
                    criteria = planning.AcceptanceCriteria.Select(_ => new { satisfied = true, evidence = "Inspected the candidate and its measured checks.", evidenceOffsets = new[] { 0 } }) };
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(new { text = JsonSerializer.Serialize(reply) }));
        }
        var runtime = new AgentTestRuntime()
            .RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item))
            .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, ReviewTurn)
            .RegisterCapability<ReviewGitMergeRequest, GitMergeReview>(GitMergeCapabilities.Review, (r, _) =>
            {
                if (r.DiffRead is not { } read) return Task.FromResult(r.IncludePatch ? reference with { DiffSummary = patch } : reference);
                Assert.Equal(reference.PatchDigest, read.PatchDigest);
                Assert.Equal(source, read.CandidateCommitSha);
                Assert.Equal(target, read.TargetCommitSha);
                var text = patch.Substring(read.Offset, Math.Min(12000, patch.Length - read.Offset));
                var end = read.Offset + text.Length;
                return Task.FromResult(reference with { DiffPage = new(read.PatchDigest, read.Offset, patch.Length, text, end < patch.Length ? end : null) });
            });
        _ = new OperatingStateFixture(runtime);
        var host = new AgentTestHost(new SpecialistAgent(), runtime, installationId: installation.ToString());
        Assert.True((await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, new { settings = new {
            llmProviderId = Guid.NewGuid(), llmModel = scripted ? "receipt-test" : Environment.GetEnvironmentVariable("CSWEET_REVIEW_MODEL") } })).Succeeded);
        var work = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        Assert.True(work.Succeeded, work.Error);
        var outcome = work.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(fixturePath)!, scripted ? "review-scripted.json" : "review.json"), JsonSerializer.Serialize(outcome, Json));
        Assert.Contains(outcome.OutcomeCode, new[] { "approved", "rejected" });
        Assert.Contains(outcome.Evidence, e => e.Kind == "commit" && e.Value == source);
        Assert.Equal(patch.Length, outcome.Output.GetProperty("coveredCharacters").GetInt32());
        if (scripted) Assert.True(delivered);
        else Assert.True(model.Calls > 0);
    }
}
