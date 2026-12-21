using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sdk = CSweet.Agent.SDK;

namespace CSweet.UnitTests;

public sealed class UpdatedReviewerRecoveryTests
{
    private const string Failure = "agent-failure:v1;code=agent.invalid_operation;exceptionType=InvalidOperationException;diagnosticId=74574b17-8d34-44d2-b055-b0952008ae43";
    private sealed class Reviewer(string? failure) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "test.source-reviewer";
        public override string Version => failure is null ? "1.0.1" : "1.0.0";
        protected override Task<Sdk.AgentWorkResult> ExecuteDeliveryScopeAsync(WorkExecutionAssignment a,
            Sdk.AgentRuntimeContext context, CancellationToken ct)
        {
            Assert.Equal("source-review", a.Handler);
            if (failure != null) return Task.FromResult(new Sdk.AgentWorkResult(false, Error: failure));
            var review = new WorkDeliveryReviewResult(a.Candidate!.Digest, true, "Reviewed complete release",
                [new("Requirement works", true, "All source batches inspected")], []);
            return Task.FromResult(Sdk.AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId,
                a.AttemptId, WorkExecutionDispositions.Completed, "approved", review.Summary,
                JsonSerializer.SerializeToElement(review, JsonSerializerOptions.Web), [], [])));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("upgrade")]
    [InlineData("staged")]
    [InlineData("same-package")]
    [InlineData("other-error")]
    [InlineData("repeated")]
    [InlineData("paused")]
    [InlineData("different-candidate")]
    [InlineData("interrupted")]
    [InlineData("repeated-interruption")]
    [InlineData("cancelled")]
    [InlineData("reported-expiry")]
    public async Task Updated_reviewer_claims_one_fresh_release_lease_across_restart(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        var db = f.Db;
        static AgentPackageVersion Package(string version, DateTimeOffset at) => new()
        {
            Id = Guid.NewGuid(), Version = version, AgentId = "test.source-reviewer", PackageDigest = "digest",
            Status = AgentPackageVersionStatus.Built, ArtifactSignature = "signed", ImportedAt = at, BuiltAt = at,
            ManifestJson = """{"manifestVersion":"2.0","protocol":{"minVersion":"2.0","maxVersion":"2.x"},"rolePolicy":{"requiresProject":true},"provides":[{"name":"work.execution.run"}]}"""
        };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = f.Org.ToString(),
            PackageVersion = Package("1.0.0", DateTimeOffset.UtcNow.AddDays(-1)), SetupState = PluginSetupState.Ready };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Org, DisplayName = "Reviewer",
            AgentInstallationId = installation.Id, EmployeeType = EmployeeType.Agent, IsActive = true };
        db.AddRange(installation, reviewer,
            new ProjectParticipant { OrganizationId = f.Org, WorkstreamId = f.Project, OrganizationUserId = reviewer.Id, AddedByOrganizationUserId = f.Manager.Id },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project, TeamId = f.Board.TeamId!.Value },
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = f.Org, TeamId = f.Board.TeamId.Value, OrganizationUserId = reviewer.Id });
        db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation.Id, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id, Action = CSweet.Contracts.WorkManagement.WorkItemActions.Read });
        await db.SaveChangesAsync();
        var request = f.Request();
        request = request with { TicketWorkflows = request.TicketWorkflows.Select(s => s.Scope != "Release" ? s : s with
        {
            Steps = [new("technical-review", "source-review", new("technical-review", "AgentInstallation", reviewer.Id, installation.Id)),
                ..s.Steps.Where(step => step.Key != "technical-review")]
        }).ToArray() };
        await f.Activate(await f.Configure(request));
        await f.CompleteTasks();
        await f.Service.PulseAsync();
        await f.Approve((await f.Read()).Executions.Single(x => x.Scope == "Story"));
        await f.Service.PulseAsync();
        await f.Approve((await f.Read()).Executions.Single(x => x.Scope == "Epic"));
        await f.Accept((await f.Read()).Executions.Single(x => x.Scope == "Epic"));

        var protection = new EphemeralDataProtectionProvider();
        async Task Pulse()
        {
            db.ChangeTracker.Clear();
            await using var fresh = new CSweetDbContext(options);
            await new WorkDeliveryService(fresh, new ScopedActionAuthorizationService(fresh), f.Client, TimeProvider.System,
                new AgentWorkInbox(fresh, protection, TimeProvider.System)).PulseAsync();
        }
        async Task<McpAgentSession> Session()
        {
            var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installation.Id,
                QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(30) };
            db.Add(runtime);
            await db.SaveChangesAsync();
            return new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = runtime.Id, TickId = runtime.TickId,
                AgentInstallationId = installation.Id, OrganizationId = installation.BusinessId };
        }
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        async Task<WorkExecutionAssignment> Deliver(McpAgentSession session, string? error)
        {
            var claim = await inbox.ClaimAsync(session, default);
            Assert.NotNull(claim);
            var assignment = claim.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(session.AgentInstallationId, assignment.AgentInstallationId);
            var host = new AgentTestHost(new Reviewer(error), new Sdk.AgentTestRuntime(), installationId: installation.Id.ToString());
            var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            if (error != null)
            {
                Assert.Equal(error, result.Error);
                await inbox.FailAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, result.Error!, default);
            }
            else
            {
                Assert.True(result.Succeeded, result.Error);
                await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, result.Value, null), default);
            }
            return assignment;
        }
        await Pulse();
        var initial = await Deliver(await Session(), scenario switch
        {
            "other-error" => "Human decision required",
            "reported-expiry" => "The prior runtime lease expired.",
            _ => Failure
        });
        await Pulse();
        await Pulse();
        var stopped = await db.WorkDeliveryExecutions.SingleAsync(e => e.Id == initial.ExecutionId);
        Assert.Equal("Blocked", stopped.Status);
        Assert.Single(await db.AgentWorkItems.ToListAsync());
        var active = await db.AgentInstallations.SingleAsync(i => i.Id == installation.Id);
        var replacement = Package("1.0.1", DateTimeOffset.UtcNow);
        db.AgentPackageVersions.Add(replacement);
        active.UpdatedAt = DateTimeOffset.UtcNow;
        if (scenario is not ("same-package" or "staged")) active.PackageVersionId = replacement.Id;
        if (scenario == "paused") (await db.WorkDeliveryPlans.SingleAsync(x => x.Id == initial.DeliveryPlanId)).Status = "Paused";
        if (scenario == "different-candidate")
            stopped.CandidateJson = JsonSerializer.Serialize(initial.Candidate! with { Digest = new string('b', 64) }, JsonSerializerOptions.Web);
        await db.SaveChangesAsync();
        await Pulse();
        await Pulse();
        var updated = await Session();
        var interrupted = scenario is "interrupted" or "repeated-interruption" or "cancelled";
        if (!interrupted && scenario is not ("upgrade" or "repeated"))
        {
            Assert.Null(await inbox.ClaimAsync(updated, default));
            Assert.Single(await db.AgentWorkItems.ToListAsync());
            return;
        }
        // A host restart after an upgrade can interrupt the read-only inspection.
        // The next runtime settles the lost lease through the ordinary inbox claim.
        async Task<McpAgentSession> Interrupt(McpAgentSession owner, int traversal)
        {
            var lease = await inbox.ClaimAsync(owner, default);
            Assert.NotNull(lease);
            var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(initial.Candidate!.Digest, assignment.Candidate!.Digest);
            Assert.Equal(traversal, assignment.Traversal);
            var old = await db.AgentRuntimeInstances.SingleAsync(r => r.Id == owner.RuntimeInstanceId);
            old.TransitionTo(AgentRuntimeStatus.Stopping, DateTimeOffset.UtcNow);
            old.TransitionTo(scenario == "cancelled" ? AgentRuntimeStatus.Cancelled : AgentRuntimeStatus.Failed,
                DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            var replacementSession = await Session();
            Assert.Null(await inbox.ClaimAsync(replacementSession, default));
            var lost = await db.AgentWorkAttempts.SingleAsync(a => a.AgentWorkItemId == lease.WorkId);
            Assert.Equal("lease_expired", lost.Error);
            await Pulse();
            await Pulse();
            await Pulse();
            Assert.Equal(WorkExecutionAttemptStatus.Failed,
                (await db.WorkExecutionAttempts.SingleAsync(a => a.Id == assignment.AttemptId)).Status);
            return replacementSession;
        }
        if (interrupted)
        {
            updated = await Interrupt(updated, initial.Traversal + 1);
            if (scenario == "repeated-interruption")
                updated = await Interrupt(updated, initial.Traversal + 2);
            if (scenario != "interrupted")
            {
                Assert.Null(await inbox.ClaimAsync(updated, default));
                Assert.Equal(scenario == "cancelled" ? 2 : 3, await db.AgentWorkItems.CountAsync());
                Assert.Equal("Blocked", (await f.Read()).Executions.Single(e => e.Id == initial.ExecutionId).Status);
                return;
            }
        }
        var retry = await Deliver(updated, scenario == "repeated" ? Failure : null);
        Assert.Equal(initial.ExecutionId, retry.ExecutionId);
        Assert.Equal(initial.Candidate!.Digest, retry.Candidate!.Digest);
        Assert.Equal(initial.Traversal + (interrupted ? 2 : 1), retry.Traversal);
        Assert.NotEqual(initial.AttemptId, retry.AttemptId);
        await Pulse();
        await Pulse();
        Assert.Null(await inbox.ClaimAsync(updated, default));
        Assert.Equal(interrupted ? 3 : 2, await db.AgentWorkItems.CountAsync());
        Assert.Equal(interrupted ? 3 : 2, await db.AgentWorkAttempts.CountAsync());
        Assert.Equal(WorkExecutionAttemptStatus.Failed, (await db.WorkExecutionAttempts.SingleAsync(a => a.Id == initial.AttemptId)).Status);
        var release = (await f.Read()).Executions.Single(e => e.Id == retry.ExecutionId);
        Assert.Equal(scenario == "repeated" ? "Blocked" : "WaitingForHuman", release.Status);
        if (scenario == "repeated") return;
        Assert.Equal("quality", release.CurrentStageKey);
        await f.Approve(release);
        await f.Accept((await f.Read()).Executions.Single(e => e.Id == retry.ExecutionId));
        await Pulse();
        Assert.Equal("Completed", (await f.Read()).Status);
    }
}
