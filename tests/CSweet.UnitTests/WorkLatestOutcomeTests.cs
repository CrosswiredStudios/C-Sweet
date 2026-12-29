using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Domain.WorkManagement;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class WorkLatestOutcomeTests
{
    [Theory]
    [InlineData("quality", "failed")]
    [InlineData("technical-review", "rejected")]
    [InlineData("quality", "changes_requested")]
    public void Policy_stop_preserves_the_exact_completed_negative_review(string key, string code)
    {
        var stage = new Wire.WorkStageExecutionResponse(Guid.NewGuid(), key, "AgentExecution", 5,
            "Blocked", "AgentInstallation", Guid.NewGuid(), Guid.NewGuid(), null, 1,
            code, "Review returned", "Awaiting manager direction", null, DateTimeOffset.UtcNow);
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Status = WorkExecutionAttemptStatus.Completed };
        var result = new Wire.WorkExecutionOutcomeV1(stage.Id, attempt.Id, "Completed", code, "Review returned",
            JsonSerializer.SerializeToElement(new { approved = false }), [], []);
        attempt.ResultJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        Assert.Equal(attempt.Id, WorkManagementCapabilityHandler.ReadLatestOutcome(stage, attempt)?.AttemptId);
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { Status = "Pending" }, attempt));
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { StageKey = "development" }, attempt));
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { LastOutcomeCode = "approved" }, attempt));
        attempt.ResultJson = JsonSerializer.Serialize(result with { OutcomeCode = "approved" }, JsonSerializerOptions.Web);
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { LastOutcomeCode = "approved" }, attempt));
        attempt.ResultJson = JsonSerializer.Serialize(result with { AttemptId = Guid.NewGuid() }, JsonSerializerOptions.Web);
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage, attempt));
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("Blocked")]
    [InlineData("Failed")]
    public void ReadReturnsExactValidatedAttemptForTerminalDisposition(string disposition)
    {
        var stage = new Wire.WorkStageExecutionResponse(Guid.NewGuid(), "specialist-execution", "AgentExecution", 0,
            disposition, "AgentInstallation", Guid.NewGuid(), Guid.NewGuid(), null, 2,
            "result", "Current result", "Stale error", null, DateTimeOffset.UtcNow);
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Status = WorkExecutionAttemptStatus.Completed };
        var outcome = new Wire.WorkExecutionOutcomeV1(stage.Id, attempt.Id, disposition, "result", "Current result",
            JsonSerializer.SerializeToElement(new {}), [], []);
        attempt.ResultJson = JsonSerializer.Serialize(outcome, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(outcome.Summary, WorkManagementCapabilityHandler.ReadLatestOutcome(stage, attempt)?.Summary);
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { Id = Guid.NewGuid() }, attempt));
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { Status = "Running" }, attempt));
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage with { LastOutcomeCode = "other" }, attempt));
        attempt.Status = WorkExecutionAttemptStatus.Failed;
        Assert.Null(WorkManagementCapabilityHandler.ReadLatestOutcome(stage, attempt));
    }
}
