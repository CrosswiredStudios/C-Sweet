using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.SDK.Compute;
using CSweet.Agent.Testing;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(true, true), Trait("Category", "AgentHarness")]
    public async Task Victor_waits_for_real_Office_capacity_then_claims_one_review_after_restart(bool historicalTimeout, bool alreadyClaimed)
    {
        var options = new DbContextOptionsBuilder<CSweet.Infrastructure.Persistence.CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        var (installation, inbox, clock, service, session) = await SetUpVictorReviewAsync(f);
        var first = await inbox.ClaimAsync(session, default);
        Assert.NotNull(first);
        var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        Assert.Equal("build-readiness", assignment.StageKey);
        var runtime = StateRuntime()
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
                async (_, _) => [await f.Read()])
            .RegisterCapability<JsonElement, CSweet.Agent.SDK.Compute.ComputeDefaults>(ComputeCapabilities.Read, async (input, ct) =>
            {
                Assert.Equal(f.Project, input.GetProperty("workstreamId").GetGuid());
                Assert.True(input.GetProperty("requestWorkspace").GetBoolean());
                if (!await f.Db.Set<OfficeComputeCapacityRequest>().AnyAsync(ct))
                {
                    f.Db.Add(new OfficeComputeCapacityRequest { OrganizationId = f.Org, InstallationId = installation.Id, ProjectId = f.Project, RequestedAt = clock.Now });
                    await f.Db.SaveChangesAsync(ct);
                }
                return new("Pending", f.Project, null, OfficeComputeCapacityRequest.WaitingReason);
            });
        async Task<JsonElement> RunReviewer(bool stale = false)
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, businessId: f.Org.ToString(), installationId: installation.Id.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(reply.Succeeded, reply.Error);
            var outcome = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.True(outcome.OutcomeCode == (stale ? "blocked" : "awaiting-compute"), outcome.Summary);
            return reply.Value.Value;
        }
        var originalReply = await RunReviewer();
        await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, originalReply, null), default);
        await service.PulseAsync();
        clock.Now = clock.Now.AddMinutes(10);
        await service.PulseAsync();
        Assert.Equal("WaitingForEvidence", (await f.Read()).Executions.Single(e => e.Id == assignment.ExecutionId).Status);
        Assert.Null(await inbox.ClaimAsync(session, default));

        if (historicalTimeout)
        {
            // Reconstruct the pre-fix timed dispatch while capacity was still missing.
            var demand = await f.Db.Set<OfficeComputeCapacityRequest>().SingleAsync();
            f.Db.Remove(demand);
            await f.Db.SaveChangesAsync();
            await service.PulseAsync();
            if (alreadyClaimed) Assert.NotNull(await inbox.ClaimAsync(session, default));
            var expired = await f.Db.WorkExecutionAttempts.SingleAsync(a => a.AgentWorkItemId != null && a.Id != assignment.AttemptId);
            expired.CreatedAt = clock.Now.AddHours(-2);
            f.Db.Add(demand);
            await f.Db.SaveChangesAsync();
            await service.PulseAsync();
            Assert.Equal("Blocked", (await f.Read()).Executions.Single(e => e.Id == assignment.ExecutionId).Status);
        }

        var owner = Guid.NewGuid();
        f.Db.CoreOrganizationUsers.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, ApplicationUserId = owner,
            IsActive = true, EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner });
        await f.Db.SaveChangesAsync();
        var office = await DeliveryWorkflowBridge.SeedRetiredOfficeAsync(f.Db, owner);
        await DeliveryWorkflowBridge.RecoverRetiredOfficeAsync(f.Db, office, f.Org, owner, "sha256:" + new string('d', 64));
        (await f.Db.ExecutionNodes.SingleAsync(n => n.Id == office)).LastHeartbeatAt = clock.Now;
        await f.Db.SaveChangesAsync();
        // Redeliver the original transport receipt. A restarted agent may suggest a different next-check time.
        var replay = (await RunReviewer(stale: historicalTimeout)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        Assert.Equal(assignment.AttemptId, replay.AttemptId);
        await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, originalReply, null), default);
        var before = (await f.Read()).Revision;
        await service.PulseAsync();
        await service.PulseAsync();
        var resumed = await inbox.ClaimAsync(session, default);
        if (alreadyClaimed)
        {
            Assert.Null(resumed);
            Assert.Equal("Blocked", (await f.Read()).Executions.Single(e => e.Id == assignment.ExecutionId).Status);
            return;
        }
        Assert.NotNull(resumed);
        var after = (await f.Read()).Revision;
        Assert.True(after > before);
        var wakeKey = $"delivery:{f.PlanId:N}:{after}:execution.changed";
        Assert.Single(await f.Db.AgentPlatformEventOutbox.Where(w => w.IdempotencyKey == wakeKey).ToListAsync());
        var next = resumed.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        Assert.Equal(assignment.Candidate!.Digest, next.Candidate!.Digest);
        Assert.Equal(assignment.AgentInstallationId, next.AgentInstallationId);
        Assert.Equal(assignment.ExecutionId, next.ExecutionId);
        Assert.NotEqual(assignment.AttemptId, next.AttemptId);
        Assert.Equal(historicalTimeout ? 3 : 2, await f.Db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
    }

    private static async Task<(AgentInstallation, AgentWorkInbox, ReviewClock, WorkDeliveryService, McpAgentSession)>
        SetUpVictorReviewAsync(HierarchicalDeliveryServiceTests.Fixture f, IDataProtectionProvider? protection = null)
    {
        var installation = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = f.Org.ToString(),
            SetupState = PluginSetupState.Ready, PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
                ManifestJson = """{"manifestVersion":"2.0","protocol":{"minVersion":"2.0","maxVersion":"2.x"},"rolePolicy":{"requiresProject":true},"provides":[{"name":"work.execution.run"},{"name":"work.execution.build-readiness.v1"}]}""" } };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Org, AgentInstallationId = installation.Id,
            EmployeeType = EmployeeType.Agent, DisplayName = "Victor Lin", IsActive = true };
        f.Db.AddRange(installation, reviewer,
            new ProjectParticipant { OrganizationId = f.Org, WorkstreamId = f.Project, OrganizationUserId = reviewer.Id, AddedByOrganizationUserId = f.Manager.Id },
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = f.Org, TeamId = f.Board.TeamId!.Value, OrganizationUserId = reviewer.Id });
        f.Db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project, TeamId = f.Board.TeamId!.Value });
        f.Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation.Id, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id, Action = CSweet.Contracts.WorkManagement.WorkItemActions.Read });
        await f.Db.SaveChangesAsync();

        var request = f.Request();
        request = request with {
            Branches = request.Branches.Select(b => b.Scope == "Release" ? b with { ReadinessMode = "compute-test" } : b).ToArray(),
            TicketWorkflows = request.TicketWorkflows.Select(w => w.Scope == "Release" ? w with {
                Steps = [new("build-readiness", "build-readiness", new("build-readiness", "AgentInstallation", reviewer.Id, installation.Id)), ..w.Steps] } : w).ToArray() };
        await f.Activate(await f.Configure(request));
        await f.CompleteTasks();
        var inbox = new AgentWorkInbox(f.Db, protection ?? new EphemeralDataProtectionProvider(), TimeProvider.System);
        var clock = new ReviewClock();
        var service = new WorkDeliveryService(f.Db, new ScopedActionAuthorizationService(f.Db), f.Client, clock, inbox);
        for (var pass = 0; pass < 20; pass++)
        {
            await service.PulseAsync();
            var snapshot = await f.Read();
            if (snapshot.Executions.Any(e => e.Scope == "Release" && e.Status == "Running")) break;
            if (snapshot.Executions.FirstOrDefault(e => e.Status == "WaitingForHuman") is { } review) await f.Approve(review);
            if (snapshot.Executions.FirstOrDefault(e => e.Status == "WaitingForApproval") is { } acceptance) await f.Accept(acceptance);
        }
        var instance = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installation.Id,
            QueuedAt = clock.Now, RuntimeDeadlineAt = clock.Now.AddHours(1) };
        f.Db.Add(instance);
        await f.Db.SaveChangesAsync();
        var session = new McpAgentSession { Id = Guid.NewGuid(), AgentInstallationId = installation.Id, OrganizationId = installation.BusinessId,
            RuntimeInstanceId = instance.Id, TickId = instance.TickId };
        return (installation, inbox, clock, service, session);
    }

    private sealed class ReviewClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
