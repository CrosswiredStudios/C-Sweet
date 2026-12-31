using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

// Focused attribution diagnostic. The coverage pass is scripted to isolate the second
// judgment. This does not count as an independent delivery or full workflow.
public sealed class DocumentAttributionTrialTests
{
    private sealed class AttributionTheoryAttribute : TheoryAttribute
    {
        public AttributionTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL") == null ||
                Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL") == null ||
                (Environment.GetEnvironmentVariable("CSWEET_PHASE1_CAPTURE") == null &&
                 Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY") == null))
                Skip = "Supply an inference endpoint, model and dedicated capture or replay directory.";
        }
    }

    private sealed record Sample(string Id, bool Broker, string Source, string[] Targets,
        string[] Retained, string Submission, bool Expected);
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static readonly Sample[] Cases = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "document-attribution-cases.json")), Json)!;
    public static IEnumerable<object[]> Examples => Cases.Select((x,i) => new object[] { i+1, x.Id });

    [AttributionTheory, MemberData(nameof(Examples)), Trait("Category","LiveModel")]
    public async Task Compare_submitted_claims_to_the_original_evidence(int number, string id)
    {
        var sample = Cases[number-1];
        Assert.Equal(id, sample.Id);
        var capture = new RefinementInferenceCapture($"attribution-{number:D2}");
        var source = Document(sample.Source, "Accepted", null);
        var member = new ArtifactPackageMemberDigest(source.Id, source.LatestRevisionId!.Value, "brief",
            source.Revisions.Single().ContentSha256);
        var package = Guid.NewGuid();
        var plan = new WorkItemPlanningSpecification(["Review the submission."], ["Check factual support."],
            [new EvidenceWriteScope(sample.Targets, [Guid.NewGuid()]) { ReadOnly = sample.Targets.Length == 0 }.Constraint()]) {
                ArtifactPackageDigest = new(package, 1, ArtifactPackageDigestCalculator.Calculate(package,1,[member]),
                    DateTimeOffset.UnixEpoch, [member]) };
        var reviewer = Guid.NewGuid();
        var item = JsonSerializer.Deserialize<WorkItem>("{}")! with { Id=Guid.NewGuid(), PlanningRevision=1, Planning=plan,
            StageAssignments=[new("quality","AgentInstallation",AgentInstallationId:reviewer)] };
        var draft = Document(sample.Submission, "Submitted", item.Id);
        var revision = draft.Revisions.Single();
        var receipt = new WorkArtifactDelivery(draft.Id, revision.Id, revision.ContentSha256);
        var authored = new WorkExecutionOutcomeV1(Guid.NewGuid(), Guid.NewGuid(), WorkExecutionDispositions.Completed,
            "completed", "Retained submission", receipt.ToOutput(), [], []);
        var assignment = JsonSerializer.Deserialize<WorkExecutionAssignment>("{}")! with {
            Scope=WorkExecutionScopes.Task, SprintId=Guid.NewGuid(), SprintExecutionId=Guid.NewGuid(), PolicyRevisionId=Guid.NewGuid(),
            ItemId=item.Id, BoardId=Guid.NewGuid(), StageExecutionId=Guid.NewGuid(), AttemptId=Guid.NewGuid(), StageKey="quality",
            Item=JsonSerializer.SerializeToElement(new { deliverySpecificationJson = JsonSerializer.Serialize(
                new WorkItemDeliverySpecification(Guid.Empty,[],[],[]) { DeliveryKind="Artifact" },Json) }),
            Input=JsonSerializer.SerializeToElement(new WorkExecutionInputV1(Guid.NewGuid(),Guid.NewGuid(),1,plan),Json),
            PriorOutcomes=[authored], Evidence=sample.Retained.Select(DocumentEvidence.Preserved).ToArray()
        };
        var calls = 0;
        var runtime = new AgentTestRuntime()
            .RegisterCapability<WorkItemReference,WorkItem>(WorkItemCapabilities.Read, (_,_) => Task.FromResult(item))
            .RegisterCapability<JsonElement,ArtifactDocument>(PlatformCapabilities.ArtifactRead, (input,_) =>
                Task.FromResult(input.ToString().Contains(source.Id.ToString()) ? source : draft))
            .RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream, async (request,ct) => {
                if (++calls == 1) return new {text = """{"criteria":[{"satisfied":true,"evidence":"Coverage control"}],"summary":"Check the submitted claims independently.","blockingDefects":[]}"""};
                Assert.Equal(2, calls);
                Assert.Equal("source_attribution", request.GetProperty("responseSchemaName").GetString());
                Assert.Equal(0f, request.GetProperty("temperature").GetSingle());
                return await FreshTeamSprintJourneyTests.PlanningTeam.SendDocumentReviewAsync(
                    request, sample.Broker, true, capture, "reviewer", ct);
            });
        var context = runtime.CreateContext(installationId:reviewer.ToString());
        using var client = context.CreateChatClient(new(Guid.NewGuid(), Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")));
        var result = await ArtifactDeliveryReview.ExecuteAsync(assignment, context, client, default);
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        var verdict = outcome.Output.Deserialize<WorkArtifactQualityResult>(Json)!;
        ArtifactDeliveryReview.Validate(verdict, draft.Id, revision.Id, revision.ContentSha256, plan.AcceptanceCriteria);
        Assert.Equal(2,calls);
        capture.CheckReplay();
        Assert.True(verdict.Passed == sample.Expected, $"Expected support={sample.Expected}, received {verdict.Passed}. {verdict.Summary}");
    }

    private static ArtifactDocument Document(string text, string status, Guid? workItem)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var revision = new ArtifactRevision(Guid.NewGuid(),1,null,text,hash,status,DateTimeOffset.UnixEpoch,null,null);
        return new(Guid.NewGuid(),"Source","brief",status,revision.Id,status=="Accepted" ? revision.Id : null,
            null,null,workItem,[revision]);
    }
}
