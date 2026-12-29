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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    // The fixture supplies observations only. The SDK receives the real lease and the scheduler
    // evaluates the resulting submission. No private validator or synthetic acceptance receipt.
    private sealed class BrickReviewer(string output, string code = "completed", bool? repair = null) : Sdk.CSweetAgentBase
    {
        public int Executions { get; private set; }
        public int Corrections { get; private set; }
        public override string AgentId => "test.brick-review";
        public override string Version => "1.0.0";

        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            Executions++;
            var work = request.Arguments.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            Assert.Equal(work.AgentInstallationId.ToString(), context.InstallationId);
            return Task.FromResult(Sdk.AgentWorkResult.Success(new W.WorkExecutionOutcomeV1(
                work.StageExecutionId, work.AttemptId, W.WorkExecutionDispositions.Completed, code,
                "Review of scoring after a brick hit.", JsonSerializer.Deserialize<JsonElement>(output), [], [])));
        }

        protected override Task<Sdk.AgentWorkResult?> CorrectTaskResultAsync(W.WorkExecutionAssignment assignment,
            Sdk.AgentWorkResult proposed, W.WorkContractError error, Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            if (repair == null) return Task.FromResult<Sdk.AgentWorkResult?>(null);
            Corrections++;
            Assert.Equal("proof.empty", error.Code);
            var first = proposed.Value!.Value.Deserialize<W.WorkExecutionOutcomeV1>(JsonOptions)!;
            return Task.FromResult<Sdk.AgentWorkResult?>(repair.Value ? Sdk.AgentWorkResult.Success(first with
            {
                Output = JsonSerializer.SerializeToElement(new { evidence = new[] { first.Summary } })
            }) : proposed);
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("{}", false)]
    [InlineData("""{"evidence":[42]}""", false)]
    [InlineData("""{"evidence":[]}""", false)]
    [InlineData("""{"evidence":[""]}""", false)]
    [InlineData("""{"evidence":["   "]}""", false)]
    [InlineData("""{"evidence":["One collision changes score from 0 to 10 once."]}""", true)]
    public Task Brick_review_submission_is_reconciled_once_after_host_restart(string output, bool accepted) =>
        RunBrickReview(output, accepted);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true)]
    [InlineData(false)]
    public Task Brick_review_repairs_only_the_result_once_within_the_attempt(bool valid) =>
        RunBrickReview("""{"evidence":[]}""", valid, repair: valid);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("current")]
    [InlineData("archived")]
    [InlineData("wrong-team")]
    [InlineData("wrong-task")]
    [InlineData("changed")]
    [InlineData("other-author")]
    [InlineData("superseded")]
    [InlineData("foreign")]
    public Task Brick_document_requires_current_scoped_proof_before_review(string scenario) =>
        RunBrickReview("", scenario == "current", scenario);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("revoked")]
    [InlineData("malformed")]
    [InlineData("incompatible")]
    public Task Brick_review_rechecks_execution_permission_before_dispatch_and_resumes_once(string gap) =>
        RunBrickReview("""{"evidence":["A brick hit awards ten points."]}""", true, gap: gap);

    private async Task RunBrickReview(string output, bool accepted, string? document = null, bool? repair = null,
        string? gap = null)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var protection = new EphemeralDataProtectionProvider();
        await using var db = new CSweetDbContext(options);
        var state = await Seed(db, 1);
        var org = state.Execution.OrganizationId;
        state.Installation.PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
            ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" };
        state.Policy.Stages.Single().OutputSchemaJson =
            """{"type":"object","required":["evidence"],"properties":{"evidence":{"type":"array","minItems":1,"items":{"type":"string","minLength":1}}}}""";
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = state.Installation.Id };
        state.Stage.OrganizationUserId = reviewer.Id;
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = state.Installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        var sprint = new WorkSprint { Id = state.Execution.SprintId, OrganizationId = org, BoardId = state.Execution.BoardId,
            Sequence = 2, StartedAt = DateTimeOffset.UtcNow, Status = WorkSprintStatus.Active };
        var task = state.Stage.ItemExecution!.WorkItem!;
        var code = document == null ? "completed" : "artifact-delivered";
        if (document != null)
        {
            state.Policy.Stages.Single().OutputSchemaJson = """{"type":"object"}""";
            var id = Guid.NewGuid();
            var revision = Guid.NewGuid();
            const string content = "The score increased once, from zero to ten.";
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
            db.CoreArtifacts.Add(new Artifact { Id = id, OrganizationId = document == "foreign" ? Guid.NewGuid() : org,
                OriginWorkItemId = document == "wrong-task" ? Guid.NewGuid() : task.Id, LatestRevisionId = revision,
                ArchivedAt = document == "archived" ? DateTimeOffset.UtcNow : null, TeamId = document == "wrong-team" ? Guid.NewGuid() : null,
                CreatedByOrganizationUserId = reviewer.Id });
            db.ArtifactRevisions.Add(new ArtifactRevision { Id = revision, ArtifactId = id, OrganizationId = org,
                CreatedByOrganizationUserId = reviewer.Id, CreatedByAgentInstallationId = document == "other-author" ? Guid.NewGuid() : state.Installation.Id,
                Status = document == "superseded" ? ArtifactRevisionStatus.Superseded : ArtifactRevisionStatus.Submitted,
                Content = document == "changed" ? "Changed" : content, ContentSha256 = sha });
            output = new W.WorkArtifactDelivery(id, revision, sha).ToOutput().GetRawText();
        }
        task.Title = "Verify a single brick hit awards points exactly once";
        task.SprintId = sprint.Id;
        db.AddRange(sprint, reviewer, runtime, state.Installation.PackageVersion,
            new WorkOrchestrationStage { Id = Guid.NewGuid(), PolicyRevisionId = state.Policy.Id,
                Key = "review", Name = "Acceptance", Type = WorkOrchestrationStageType.ManagerApproval },
            new WorkOrchestrationTransition { Id = Guid.NewGuid(), PolicyRevisionId = state.Policy.Id,
                FromStageKey = state.Stage.StageKey, ToStageKey = "review", OutcomeCode = code });
        await db.SaveChangesAsync();
        AgentWorkInbox Inbox(CSweetDbContext context) => new(context, protection, TimeProvider.System);
        Task Pulse(CSweetDbContext context) => new WorkOrchestrator(context, Inbox(context), null!,
            new Runtime(context), [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
        if (gap != null)
        {
            var manifest = state.Installation.PackageVersion.ManifestJson;
            if (gap == "incompatible") state.Installation.PackageVersion.ManifestJson = """{"provides":[{"name":"work.execution.run.v99"}]}""";
            else state.Installation.Grant!.ProvidedCapabilitiesJson = gap == "revoked" ? "[]" : "{";
            await db.SaveChangesAsync();
            for (var delivery = 0; delivery < 2; delivery++)
            {
                await using var retry = new CSweetDbContext(options);
                await Pulse(retry);
                Assert.Empty(await retry.WorkExecutionAttempts.ToListAsync());
                Assert.Empty(await retry.AgentWorkItems.Where(w => w.SourceType == "WorkStageExecution").ToListAsync());
                Assert.Single(await retry.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.missing").ToListAsync());
            }
            state.Installation.PackageVersion.ManifestJson = manifest;
            state.Installation.Grant!.ProvidedCapabilitiesJson = ExecutionOffers;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        await Pulse(db);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            AgentInstallationId = state.Installation.Id, RuntimeInstanceId = runtime.Id, TickId = runtime.TickId };
        var claim = await Inbox(db).ClaimAsync(session, default);
        Assert.NotNull(claim);
        var assignment = claim.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.NotNull(assignment.ResultContract);
        Assert.Equal(task.Id, assignment.ItemId);
        Assert.Equal(reviewer.Id, assignment.OrganizationUserId);
        Guid? nextStage = null;
        for (var pass = 0; pass < 2; pass++)
        {
            await using var restart = new CSweetDbContext(options);
            var agent = new BrickReviewer(output, code, repair);
            var host = new AgentTestHost(agent, new Sdk.AgentTestRuntime(),
                businessId: org.ToString(), installationId: state.Installation.Id.ToString());
            var reply = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
            Assert.Equal(1, agent.Executions);
            Assert.Equal(repair.HasValue ? 1 : 0, agent.Corrections);
            Assert.Equal(document != null || accepted, reply.Succeeded);
            string? localError = reply.Error;
            if (!accepted && document == null && repair == null)
            {
                Assert.Equal(W.WorkResultContract.RejectionCode, reply.FailureCode);
                // Replay through a compatibility reader without the optional contract. The
                // broker must reject its actual submission against the protected original.
                reply = await host.ExecuteCapabilityAsync(claim.Name,
                    JsonSerializer.SerializeToElement(assignment with { ResultContract = null }, JsonOptions));
                Assert.True(reply.Succeeded, reply.Error);
            }
            await Inbox(restart).CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken,
                new(reply.Succeeded, reply.Value, reply.Error, reply.FailureCode, reply.Retryable), default);
            var receipt = (await Inbox(restart).ReadStateAsync(claim.WorkId, default)).Completion!;
            // The inbox acknowledges document shape. Current authority and origin are checked at acceptance.
            Assert.Equal(document != null || accepted, receipt.Succeeded);
            Assert.Equal(localError, receipt.Error);
            await Pulse(restart);
            restart.ChangeTracker.Clear();
            var attempt = await restart.WorkExecutionAttempts.SingleAsync(x => x.Id == assignment.AttemptId);
            Assert.Equal(accepted ? WorkExecutionAttemptStatus.Completed : WorkExecutionAttemptStatus.Failed, attempt.Status);
            if (!accepted) Assert.Equal("validation", attempt.ErrorCategory);
            if (!accepted && document != null) Assert.Contains("proof.unavailable", attempt.ErrorMessage);
            Assert.Equal(accepted ? 1 : 0, await restart.WorkOrchestrationEvents.CountAsync(x => x.EventType == "attempt.result.accepted"));
            var review = await restart.WorkStageExecutions.SingleOrDefaultAsync(x => x.StageKey == "review");
            if (!accepted) Assert.Null(review);
            else
            {
                Assert.NotNull(review);
                Assert.Equal(WorkStageExecutionStatus.WaitingForApproval, review.Status);
                nextStage ??= review.Id;
                Assert.Equal(nextStage, review.Id);
                Assert.Single(await restart.WorkExecutionAttempts.ToListAsync());
            }
        }
    }
}
