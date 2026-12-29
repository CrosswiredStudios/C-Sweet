using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("busy", "retained")]
    [InlineData("alternate-author", "retained")]
    [InlineData("busy", "live")]
    [InlineData("alternate-author", "git")]
    [InlineData("busy", "different-tip")]
    [InlineData("busy", "revoked")]
    [InlineData("busy", "exhausted")]
    [InlineData("busy", "wrong-runtime")]
    [InlineData("busy", "wrong-revision")]
    [InlineData("busy", "newer")]
    [InlineData("busy", "published")]
    [InlineData("busy", "different-stop")]
    [InlineData("busy", "changed-tip")]
    [InlineData("busy", "manual-hold")]
    [InlineData("busy", "missing")]
    public Task Busy_inspection_resumes_the_saved_workspace_once(string author, string scenario) =>
        RunStoppedAssignmentAsync(author, inspection: scenario);

    private static async Task VerifyInspectionRecoveryAsync(string scenario, CSweetDbContext db, IDataProtectionProvider protection,
        McpAgentSession session, ClaimedAgentWork claim, W.WorkExecutionAssignment original, SourceControlWorkspace workspace, Guid worker)
    {
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        AgentWorkInbox Inbox() => new(db, protection, clock);
        async Task Pulse()
        {
            db.ChangeTracker.Clear();
            await new WorkOrchestrator(db, Inbox(), new AgentAttentionInvalidationService(db, clock),
                new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
        }
        var git = scenario is "git" or "different-tip";
        var digest = new string('a', git ? 40 : 64);
        var summary = JsonSerializer.Serialize(new { sourceFingerprint = new string('c', 64), validations = new[] {
            new { command = "node --test", succeeded = true } } });
        workspace.CheckpointDigest = scenario == "missing" ? null : digest;
        workspace.CheckpointRuntimeId = scenario == "wrong-runtime" ? Guid.NewGuid() : session.RuntimeInstanceId;
        workspace.CheckpointAt = clock.GetUtcNow();
        workspace.CheckpointSummaryJson = summary;
        clock.Advance(TimeSpan.FromSeconds(11));
        var result = new { code = "Conflict", error = scenario == "changed-tip" ? "workspace.changed_tip: conflict (HTTP 409)." :
            "workspace.repository_busy: Another trusted integration is using this repository; retry after it completes. Next step: Retry this operation after a short delay. The competing operation holds the repository lock. Diagnostic: f7b7d9e93fdd4ffc90e2680d01a8d37b (HTTP 409)." };
        var arguments = new Sdk.InspectGitWorkspaceRequest(workspace.Id, workspace.AssignmentRevision + (scenario == "wrong-revision" ? 1 : 0))
            { PushedCommitSha = scenario == "different-tip" ? new string('b', 40) : git ? digest : null };
        var audit = new AuditEvent { Id = Guid.NewGuid(), OrganizationId = workspace.OrganizationId, IdentityVerified = true,
            ActorInstallationId = session.AgentInstallationId, ActorRuntimeInstanceId = session.RuntimeInstanceId,
            OccurredAt = clock.GetUtcNow(), EventType = "agent.capability.executed", Outcome = "Failed", ErrorMessage = result.error,
            MetadataJson = JsonSerializer.Serialize(new { capability = Sdk.GitWorkspaceCapabilities.Inspect }),
            PayloadPreview = JsonSerializer.Serialize(new { arguments, result }, JsonOptions) };
        var fresh = scenario is "live" or "git" or "changed-tip" or "different-tip" or "exhausted";
        if (fresh) db.Add(audit);
        await db.SaveChangesAsync();
        var host = new AgentTestHost(new StoppedWorker(digest, false, scenario == "different-stop" ? "Owner decision" : JsonSerializer.Serialize(result)),
            new Sdk.AgentTestRuntime(), businessId: session.OrganizationId, installationId: session.AgentInstallationId.ToString());
        var blocked = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
        Assert.True(blocked.Succeeded, blocked.Error);
        await Inbox().CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, blocked.Value, null), default);
        await Pulse();
        var stage = await db.WorkStageExecutions.SingleAsync();
        if (scenario is "live" or "git")
        {
            Assert.Equal(WorkStageExecutionStatus.Backoff, stage.Status);
            Assert.False(await db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == "work.owner.alerted"));
            Assert.Null(await Inbox().ClaimAsync(session, default));
            clock.Advance(stage.RetryAt!.Value - clock.GetUtcNow());
        }
        else
        {
            Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
            // Reconcile the already stopped assignment with its original, authenticated call.
            if (!fresh) db.Add(audit);
            if (scenario == "newer") (await db.SourceControlWorkspaces.AsTracking().SingleAsync()).CheckpointAt = audit.OccurredAt.AddSeconds(1);
            if (scenario == "manual-hold") (await db.CoreWorkTasks.AsTracking().SingleAsync()).BlockReason = "Manual hold";
            if (scenario == "published") db.Add(new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = workspace.OrganizationId,
                WorkspaceId = workspace.Id, RepositoryId = workspace.RepositoryId, CommitSha = new string('e', 40) });
            await db.SaveChangesAsync();
        }
        var first = await db.WorkExecutionAttempts.SingleAsync();
        await Pulse();
        Assert.Equal(claim.WorkId, (await Inbox().EnqueueAssignmentAsync(original, first.IdempotencyKey, default)).Id);
        await Pulse();
        var next = await Inbox().ClaimAsync(session, default);
        if (scenario is not ("live" or "git" or "retained"))
        {
            Assert.Null(next);
            Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
            return;
        }
        Assert.NotNull(next);
        var resumed = next.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(original.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(original.AssignmentRevision, resumed.AssignmentRevision);
        Assert.Equal(2, resumed.Attempt);
        var receiver = new AgentTestHost(new AssignedWorker(worker), new Sdk.AgentTestRuntime(),
            businessId: session.OrganizationId, installationId: session.AgentInstallationId.ToString());
        var accepted = await receiver.ExecuteCapabilityAsync(next.Name, next.Payload);
        Assert.Equal(resumed.AttemptId, accepted.Value!.Value.GetProperty("attemptId").GetGuid());
        await Pulse();
        var saved = await db.SourceControlWorkspaces.SingleAsync();
        Assert.Equal(workspace.Id, saved.Id);
        Assert.Equal(digest, saved.CheckpointDigest);
        Assert.Equal(summary, saved.CheckpointSummaryJson);
        Assert.Empty(await db.SourceControlPublications.ToListAsync());
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
        var recovery = await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == "stage.checkpoint.recovered" ||
            e.EventType == "stage.repository-busy.retry-scheduled");
        Assert.Equal(original.AttemptId, recovery.AttemptId);
        Assert.Contains(fresh ? Sdk.GitWorkspaceCapabilities.Inspect : digest, recovery.DataJson);
        Assert.Null(await Inbox().ClaimAsync(session, default));
    }
}
