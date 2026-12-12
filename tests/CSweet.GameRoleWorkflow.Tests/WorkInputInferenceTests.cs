using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class WorkInputInferenceTests
{
    private sealed class LiveInputTheoryAttribute : TheoryAttribute
    {
        public LiveInputTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_INPUT_MODEL")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_INPUT_URL")))
                Skip = "Set CSWEET_INPUT_MODEL and CSWEET_INPUT_URL to exercise live input selection.";
        }
    }

    [LiveInputTheory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Work_input_document_author_selects_a_missing_input(bool existingTask)
    {
        var json = JsonSerializerOptions.Web;
        var assignment = JsonSerializer.Deserialize<WorkExecutionAssignment>("{}")! with
        {
            Scope = WorkExecutionScopes.Task, SprintId = Guid.NewGuid(), SprintExecutionId = Guid.NewGuid(),
            PolicyRevisionId = Guid.NewGuid(), StageKey = "development", BoardId = Guid.NewGuid(), ItemId = Guid.NewGuid(),
            StageExecutionId = Guid.NewGuid(), AttemptId = Guid.NewGuid(), PriorOutcomes = [], Evidence = [],
            Item = JsonSerializer.SerializeToElement(new { description = "Write the final campaign summary using the approved customer survey. " +
                "The survey is required and is missing. Do not invent its contents. No independent work remains." }),
            Input = JsonSerializer.SerializeToElement(new {})
        };
        var source = JsonSerializer.Deserialize<WorkItem>("{}")! with { Id = Guid.NewGuid(), Identifier = "MKT-2",
            Title = "Deliver the approved customer survey", Status = "InProgress", SprintId = assignment.SprintId,
            ExecutionMode = WorkItemExecutionModes.Executable };
        var runtime = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(WorkItemCapabilities.Read, (_, _) =>
            Task.FromResult(JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<WorkBoardDetail>("{}")! with
                { Items = existingTask ? [source] : [] }, json)));
        _ = new OperatingStateFixture(runtime);
        var host = new AgentTestHost(new CampaignAuthor(), runtime);
        var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        Assert.True(result.Succeeded, result.Error);
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
        Assert.Equal(WorkInputRequest.OutcomeCode, outcome.OutcomeCode);
        var request = outcome.Output.Deserialize<WorkInputRequest>(json)!;
        Assert.Equal(existingTask, request.WaitForCompletion);
        Assert.Equal(existingTask ? source.Id : (Guid?)null, request.SourceItemId);
        Assert.Contains("survey", request.Need, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CampaignAuthor : CSweetAgentBase
    {
        public override string AgentId => "com.example.campaign-author";
        public override string Version => "1.0.0";
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
            AgentRuntimeContext context, CancellationToken ct)
        {
            var assignment = DeserializePayload<WorkExecutionAssignment>(request.Arguments)!;
            using var client = new OpenAI.Chat.ChatClient(Environment.GetEnvironmentVariable("CSWEET_INPUT_MODEL")!,
                new System.ClientModel.ApiKeyCredential("local"),
                new OpenAI.OpenAIClientOptions { Endpoint = new Uri(Environment.GetEnvironmentVariable("CSWEET_INPUT_URL")!) }).AsIChatClient();
            var draft = await DocumentWork.AuthorAsync(assignment, new([], [], []), [], context, client,
                "Deliver a substantive Markdown document satisfying the assigned outcomes and acceptance criteria.", null, ct);
            return draft.PendingInput?.Yield(assignment) ?? AgentWorkResult.Failure(draft.Blocker ?? draft.Content);
        }
    }
}
