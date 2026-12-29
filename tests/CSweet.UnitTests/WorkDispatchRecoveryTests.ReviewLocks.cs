using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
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
    private sealed class InterruptedReviewer(string capability, string error) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.independent-reviewer";
        public override string Version => "1.0.0";
        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            var a = request.Arguments.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            var summary = capability == "inference" || error == "The review read was interrupted." ? error : $"Technical review could not invoke {capability} (Conflict): " +
                JsonSerializer.Serialize(new { code = "Conflict", error });
            return Task.FromResult(Sdk.AgentWorkResult.Success(new W.WorkExecutionOutcomeV1(a.StageExecutionId,
                a.AttemptId, "Blocked", "blocked", summary, JsonSerializer.SerializeToElement(new { reviewProcessingError = summary }),
                [], [summary])));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("history")]
    [InlineData("retained")]
    [InlineData("permanent-conflict")]
    [InlineData("unverified")]
    [InlineData("wrong-ticket")]
    [InlineData("changed-publication")]
    [InlineData("superseded-direction")]
    [InlineData("manual-hold")]
    [InlineData("structured")]
    [InlineData("wrong-lease")]
    [InlineData("not-retryable")]
    public Task Review_lock_retry_preserves_direction_and_budget(string scenario) =>
        RunStoppedAssignmentAsync("mixed-review", scenario);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("inference-restored")]
    [InlineData("inference-other-provider")]
    [InlineData("inference-other-model")]
    [InlineData("inference-other-tenant")]
    [InlineData("inference-wrong-lease")]
    [InlineData("inference-changed-publication")]
    [InlineData("inference-superseded")]
    public Task Review_resumes_on_provider_recovery_with_original_direction(string scenario) =>
        RunStoppedAssignmentAsync("linked-backlog", scenario);

    private static async Task VerifyInterruptedReviewAsync(string scenario, CSweetDbContext db, IDataProtectionProvider protection,
        McpAgentSession session, ClaimedAgentWork work, W.WorkExecutionAssignment review)
    {
        var clock = new McpAgentSessionServiceTests.MutableTimeProvider(DateTimeOffset.UtcNow);
        AgentWorkInbox Inbox() => new(db, protection, clock);
        async Task Pulse()
        {
            db.ChangeTracker.Clear();
            await new WorkOrchestrator(db, Inbox(), new AgentAttentionInvalidationService(db, clock),
                new Runtime(db), [], clock, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
        }
        var capability = scenario == "history" ? Sdk.GitWorkspaceCapabilities.History : Sdk.GitMergeCapabilities.Review;
        var error = scenario == "permanent-conflict" ? "workspace.changed_tip: updated (HTTP 409)." :
            "workspace.repository_busy: Another trusted integration is using this repository; retry after it completes. (HTTP 409).";
        var scope = new { workItemId = scenario == "wrong-ticket" ? Guid.NewGuid() : review.ItemId, review.AssignmentRevision };
        var audit = new AuditEvent { Id = Guid.NewGuid(), OrganizationId = review.OrganizationId, IdentityVerified = scenario != "unverified",
            ActorInstallationId = session.AgentInstallationId, ActorRuntimeInstanceId = session.RuntimeInstanceId,
            OccurredAt = clock.GetUtcNow(), EventType = "agent.capability.executed", Outcome = "Failed", ErrorMessage = error,
            MetadataJson = JsonSerializer.Serialize(new { capability }),
            PayloadPreview = JsonSerializer.Serialize(new { arguments = scenario == "history" ? (object)new { assignment = scope } : scope }, JsonOptions) };
        if (scenario is "structured" or "wrong-lease" or "not-retryable")
        {
            var claimed = await db.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == work.WorkId);
            audit.ParentEventId = Guid.NewGuid();
            audit.CorrelationId = Guid.NewGuid().ToString();
            db.Add(new AuditEvent { Id = audit.ParentEventId.Value, OrganizationId = review.OrganizationId, IdentityVerified = true,
                ActorInstallationId = session.AgentInstallationId, ActorRuntimeInstanceId = session.RuntimeInstanceId,
                OccurredAt = audit.OccurredAt, EventType = "agent.capability.started", CorrelationId = audit.CorrelationId,
                EntityId = scenario == "wrong-lease" ? Guid.NewGuid() : claimed.Id });
            audit.MetadataJson = JsonSerializer.Serialize(new { capability, recoverySchema = 1,
                failureCode = "workspace.repository_busy", retryable = scenario != "not-retryable" });
            if (scenario == "structured") error = "The review read was interrupted.";
        }
        var publication = await db.SourceControlPublications.AsTracking().SingleAsync();
        db.Add(new WorkOrchestrationEvent { Id = Guid.NewGuid(), OrganizationId = review.OrganizationId,
            BoardId = review.BoardId, SprintExecutionId = review.SprintExecutionId!.Value, ItemExecutionId = review.ExecutionId,
            StageExecutionId = review.StageExecutionId, EventType = "stage.integration.checked", OccurredAt = clock.GetUtcNow(),
            DataJson = JsonSerializer.Serialize(new { publicationId = publication.Id, source = publication.CommitSha, target = new string('b', 40) }) });
        var inference = scenario.StartsWith("inference-", StringComparison.Ordinal);
        var provider = Guid.NewGuid();
        var retained = scenario is "retained" or "changed-publication" or "manual-hold";
        if (inference)
        {
            capability = "inference";
            error = "The review inference provider remained unavailable after three attempts. The provider operator should restore service and retry this review. Completed file reviews are retained.";
            var lease = await db.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == work.WorkId);
            for (var i = 0; i < 4; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
                db.Add(new AgentRunLog { Id = Guid.NewGuid(), AgentInstallationId = session.AgentInstallationId,
                    OrganizationId = review.OrganizationId, WorkItemId = review.ItemId, AgentWorkItemId = work.WorkId,
                    AgentWorkAttemptId = scenario == "inference-wrong-lease" ? Guid.NewGuid() : lease.Id,
                    ProviderProfileId = provider, StartedAt = clock.GetUtcNow(), CompletedAt = clock.GetUtcNow(),
                    InvocationKind = i == 0 ? "agent-inference" : "llm-queue", Model = i == 0 ? "model" : null,
                    Status = i == 0 ? "Completed" : "Failed" });
            }
        }
        else if (!retained) db.Add(audit);
        await db.SaveChangesAsync();
        var host = new AgentTestHost(new InterruptedReviewer(capability, error), new Sdk.AgentTestRuntime(),
            businessId: review.OrganizationId.ToString(), installationId: session.AgentInstallationId.ToString());
        var interrupted = await host.ExecuteCapabilityAsync(work.Name, work.Payload);
        Assert.True(interrupted.Succeeded, interrupted.Error);
        await Inbox().CompleteAsync(session, work.WorkId, work.Attempt, work.LeaseToken, new(true, interrupted.Value, null), default);
        await Pulse();
        var stage = await db.WorkStageExecutions.SingleAsync();
        if (inference)
        {
            Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
            clock.Advance(TimeSpan.FromMinutes(2));
            await Pulse();
            Assert.Null(await Inbox().ClaimAsync(session, default));
            if (scenario == "inference-changed-publication")
                (await db.SourceControlPublications.AsTracking().SingleAsync()).CommitSha = new string('c', 40);
            if (scenario == "inference-superseded")
                (await db.WorkstreamDecisions.AsTracking().SingleAsync()).SupersededByDecisionId = Guid.NewGuid();
            db.Add(new AgentRunLog { Id = Guid.NewGuid(), AgentInstallationId = Guid.NewGuid(),
                OrganizationId = scenario == "inference-other-tenant" ? Guid.NewGuid() : review.OrganizationId,
                ProviderProfileId = scenario == "inference-other-provider" ? Guid.NewGuid() : provider,
                StartedAt = clock.GetUtcNow(), CompletedAt = clock.GetUtcNow(), Status = "Completed",
                Model = scenario == "inference-other-model" ? "other" : "model" });
            await db.SaveChangesAsync();
        }
        else if (retained)
        {
            // The older scheduler already recorded the stop. Supply the matching
            // retained audit only after the stop to exercise upgrade reconciliation.
            Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
            db.Add(audit);
            if (scenario == "changed-publication")
                (await db.SourceControlPublications.AsTracking().SingleAsync()).CommitSha = new string('c', 40);
            if (scenario == "manual-hold")
                (await db.CoreWorkTasks.AsTracking().SingleAsync(t => t.Id == review.ItemId)).BlockReason = "Operator hold";
            await db.SaveChangesAsync();
        }
        else if (scenario is "fresh" or "history" or "structured" or "superseded-direction")
        {
            Assert.Equal(WorkStageExecutionStatus.Backoff, stage.Status);
            Assert.InRange((stage.RetryAt!.Value - clock.GetUtcNow()).TotalSeconds, 60, 72);
            clock.Advance(stage.RetryAt.Value - clock.GetUtcNow() - TimeSpan.FromMilliseconds(1));
            await Pulse();
            Assert.Null(await Inbox().ClaimAsync(session, default));
            if (scenario == "superseded-direction")
            {
                (await db.WorkstreamDecisions.AsTracking().SingleAsync()).SupersededByDecisionId = Guid.NewGuid();
                await db.SaveChangesAsync();
            }
            clock.Advance(TimeSpan.FromMilliseconds(1));
        }
        var original = await db.WorkExecutionAttempts.SingleAsync(a => a.Id == review.AttemptId);
        Assert.Equal(work.WorkId, (await Inbox().EnqueueAssignmentAsync(review, original.IdempotencyKey, default)).Id);
        await Pulse();
        await Pulse();
        var retry = await Inbox().ClaimAsync(session, default);
        if (scenario is not ("fresh" or "structured" or "retained" or "history" or "inference-restored"))
        {
            Assert.Null(retry);
            Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync());
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
            return;
        }
        Assert.NotNull(retry);
        var assignment = retry.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Equal(3, assignment.Attempt);
        Assert.Equal(review.StageExecutionId, assignment.StageExecutionId);
        Assert.Equal(review.AssignmentRevision, assignment.AssignmentRevision);
        Assert.Equal(review.AgentInstallationId, assignment.AgentInstallationId);
        Assert.Equal(review.Evidence.Single(e => e.Kind == "manager-direction"), assignment.Evidence.Single(e => e.Kind == "manager-direction"));
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.review.inference-recovered" || e.EventType == "stage.review.lock-recovered" ||
            e.EventType == "stage.repository-busy.retry-scheduled").ToListAsync());
        if (scenario != "fresh")
        {
            var available = new AgentTestHost(new AssignedWorker(review.OrganizationUserId), new Sdk.AgentTestRuntime(),
                businessId: review.OrganizationId.ToString(), installationId: session.AgentInstallationId.ToString());
            var accepted = await available.ExecuteCapabilityAsync(retry.Name, retry.Payload);
            Assert.Equal(assignment.AttemptId, accepted.Value!.Value.GetProperty("attemptId").GetGuid());
            await Pulse();
            Assert.Equal(WorkStageExecutionStatus.Running, (await db.WorkStageExecutions.SingleAsync()).Status);
            Assert.Equal(3, await db.WorkExecutionAttempts.CountAsync());
            Assert.Null(await Inbox().ClaimAsync(session, default));
            return;
        }
        // A persistent lock on the final attempt cannot restart the retry budget.
        var fresh = new AgentTestHost(new InterruptedReviewer(capability, error), new Sdk.AgentTestRuntime(),
            businessId: review.OrganizationId.ToString(), installationId: session.AgentInstallationId.ToString());
        var stillBusy = await fresh.ExecuteCapabilityAsync(retry.Name, retry.Payload);
        db.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = audit.OrganizationId, IdentityVerified = true,
            ActorInstallationId = audit.ActorInstallationId, ActorRuntimeInstanceId = audit.ActorRuntimeInstanceId,
            OccurredAt = clock.GetUtcNow(), EventType = audit.EventType, Outcome = audit.Outcome, ErrorMessage = error,
            MetadataJson = audit.MetadataJson, PayloadPreview = audit.PayloadPreview });
        await db.SaveChangesAsync();
        await Inbox().CompleteAsync(session, retry.WorkId, retry.Attempt, retry.LeaseToken, new(true, stillBusy.Value, null), default);
        await Pulse();
        await Pulse();
        Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
        Assert.Equal(3, await db.WorkExecutionAttempts.CountAsync());
        Assert.Null(await Inbox().ClaimAsync(session, default));
    }
}
