using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    // Used by the real QA callback journey as well as the negative and budget controls below.
    internal static async Task VerifyQaRetryAsync(Func<Guid, Guid, Task<Shared.WorkExecutionOutcomeV1>> run, bool retry,
        Func<Guid, Guid, Task>? onRetry = null)
    {
        await using var db = CreateDb();
        var state = await Seed(db, 1, "quality");
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        var definition = Assert.Single(state.Policy.Stages);
        definition.MaximumAttempts = 2;
        definition.InitialRetryDelaySeconds = 30;
        definition.MaximumRetryDelaySeconds = 60;
        var installation = state.Installation;
        installation.PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" };
        var org = state.Execution.OrganizationId;
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id };
        state.Stage.OrganizationUserId = reviewer.Id;
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = clock.GetUtcNow(), RuntimeDeadlineAt = clock.GetUtcNow().AddMinutes(10) };
        db.AddRange(installation.PackageVersion, reviewer, process);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        WorkOrchestrator Restart() => new(db, inbox, new AgentAttentionInvalidationService(db, clock),
            new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = installation.Id,
            RuntimeInstanceId = process.Id, TickId = process.TickId };
        var worker = Restart();
        await worker.PulseAsync();
        var claim = await inbox.ClaimAsync(session, default);
        Assert.NotNull(claim);
        var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
        var result = await run(assignment.StageExecutionId, assignment.AttemptId);
        await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, JsonSerializer.SerializeToElement(result, JsonOptions), null), default);
        await worker.PulseAsync();
        if (retry)
        {
            state = await RereadAsync(db, state);
            Assert.True(state.Stage.Status == WorkStageExecutionStatus.Backoff, $"{state.Stage.Status}: {result.Summary}");
            var due = state.Stage.RetryAt!.Value;
            Assert.InRange((due - clock.GetUtcNow()).TotalSeconds, 30, 36);
            worker = Restart();
            clock.Advance(due - clock.GetUtcNow() - TimeSpan.FromMilliseconds(1));
            await worker.PulseAsync();
            Assert.Null(await inbox.ClaimAsync(session, default));
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await worker.PulseAsync();
            await worker.PulseAsync();
            var next = await inbox.ClaimAsync(session, default);
            Assert.NotNull(next);
            var nextAssignment = next.Payload.Deserialize<Shared.WorkExecutionAssignment>(JsonOptions)!;
            Assert.Equal(assignment.StageExecutionId, nextAssignment.StageExecutionId);
            Assert.NotEqual(assignment.AttemptId, nextAssignment.AttemptId);
            Assert.Equal(assignment.ItemId, nextAssignment.ItemId);
            Assert.Single(db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.repository-busy.retry-scheduled"));
            if (onRetry != null)
            {
                await onRetry(nextAssignment.StageExecutionId, nextAssignment.AttemptId);
                return;
            }
            // A repository that stays busy must reach the normal manager path at the limit.
            await inbox.CompleteAsync(session, next.WorkId, next.Attempt, next.LeaseToken, new(true,
                JsonSerializer.SerializeToElement(result with { AttemptId = nextAssignment.AttemptId }, JsonOptions), null), default);
            await worker.PulseAsync();
        }
        state = await RereadAsync(db, state);
        Assert.Equal(WorkStageExecutionStatus.Blocked, state.Stage.Status);
        Assert.Null(state.Stage.RetryAt);
        Assert.Equal(retry ? 2 : 1, state.Stage.Attempts.Count);
        Assert.Empty(db.WorkQualityRuns);
    }

    [Theory]
    [InlineData("workspace.repository_busy", true)]
    [InlineData("workspace.assignment_stale", false)]
    [InlineData("workspace.storage_failed", false)]
    [InlineData("workspace.operation_failed", false)]
    public Task Only_a_busy_QA_repository_inspection_spends_a_retry(string code, bool retry) =>
        VerifyQaRetryAsync((stage, attempt) =>
        {
            string reason = "QA could not invoke git.workspace.inspect.v2 (Conflict): " +
                JsonSerializer.Serialize(new {code = "Conflict", error = code + ": detail"});
            return Task.FromResult(new Shared.WorkExecutionOutcomeV1(stage, attempt, "Blocked", "blocked",
                reason, JsonSerializer.SerializeToElement(new { qaProcessingError = reason }), [], [reason]));
        }, retry);
}
