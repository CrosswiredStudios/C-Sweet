using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Analytics;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Core = CSweet.Domain.Core;
using Setup = CSweet.Domain.Setup;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class SprintStaffingRecoveryJourneyTests
{
    private static async Task<ClaimedAgentWork> RecoverManagerDeliveryAsync(
        ResourceChangeDecisionEvent hint, Guid eventId, Guid installation)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var protection = new EphemeralDataProtectionProvider();
        var org = hint.OrganizationId;
        var name = ManagementEvents.ResourceChangeRequested;
        var key = $"resource-change-requested:{hint.RequestId:N}";
        var payload = JsonSerializer.SerializeToElement(hint, Web);
        var worker = new Setup.McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            AgentInstallationId = installation, RuntimeInstanceId = Guid.NewGuid(), TickId = Guid.NewGuid() };
        Guid original;
        await using (var db = new CSweetDbContext(options))
        {
            db.AddRange(new Core.Organization { Id = org, Status = Core.OrganizationStatus.Active },
                new Core.Workstream { Id = hint.WorkstreamId!.Value, OrganizationId = org, Status = Core.WorkstreamStatus.Approved },
                new Core.OrganizationUser { Id = hint.ManagerOrganizationUserId, OrganizationId = org,
                    AgentInstallationId = installation, EmployeeType = Core.EmployeeType.Agent, IsActive = true },
                new Setup.AgentInstallation { Id = installation, BusinessId = org.ToString(), IsEnabled = true,
                    RevisionStatus = Setup.PluginRevisionStatus.Active, SetupState = Setup.PluginSetupState.Ready,
                    Grant = new() { Id = Guid.NewGuid(), AgentInstallationId = installation,
                        EventSubscriptionsJson = JsonSerializer.Serialize(new[] { name }) } },
                new Setup.AgentRuntimeInstance { Id = worker.RuntimeInstanceId, AgentInstallationId = installation },
                new Core.ResourceChangeRequestRecord { Id = hint.RequestId, OrganizationId = org,
                    WorkstreamId = hint.WorkstreamId, ManagerOrganizationUserId = hint.ManagerOrganizationUserId,
                    RequesterOrganizationUserId = hint.RequesterOrganizationUserId, Status = Core.ResourceChangeRequestStatus.Pending },
                new Core.AgentPlatformEventOutboxItem { Id = eventId, OrganizationId = org, EventType = name,
                    TargetInstallationId = installation, IdempotencyKey = key, DataJson = payload.GetRawText(),
                    Status = Core.AgentPlatformEventOutboxStatus.Published, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
            var router = new AgentWorkRouter(db, inbox, TimeProvider.System);
            Assert.Equal(1, await router.EnqueueEventAsync(org.ToString(), name, payload, eventId, key, installation));
            var lease = (await inbox.ClaimAsync(worker, default))!;
            original = lease.WorkId;
            var attempt = await db.AgentWorkAttempts.SingleAsync();
            db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation,
                AgentWorkItemId = original, AgentWorkAttemptId = attempt.Id, StartedAt = DateTimeOffset.UtcNow,
                Status = "Denied", FailureMessage = "This request needs current work and billing attribution." });
            await db.SaveChangesAsync();
            await inbox.FailAsync(worker, original, lease.Attempt, lease.LeaseToken,
                "agent-failure:v1;code=llm.budget_denied;retryable=false;capability=platform.llm.chat-stream.v1;diagnosticId=test", default);
        }

        await using var restarted = new CSweetDbContext(options);
        var resumed = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        var recovery = new AgentWorkRouter(restarted, resumed, TimeProvider.System);
        Assert.Equal(installation, Assert.Single(await recovery.RecoverStaffingDeliveriesAsync(default)));
        Assert.Empty(await recovery.RecoverStaffingDeliveriesAsync(default));
        var second = (await resumed.ClaimAsync(worker, default))!;
        Assert.Equal(original, second.WorkId);
        Assert.Equal(eventId, second.EventId);
        Assert.Equal(2, second.Attempt);
        var provider = new Setup.LlmProviderProfile { Id = Guid.NewGuid(), BaseUrl = "https://api.deepseek.com" };
        var call = new Setup.AgentRunLog { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation,
            StartedAt = DateTimeOffset.UtcNow, ProviderProfileId = provider.Id };
        await InferenceAttribution.CaptureAsync(restarted, call, original, attemptNumber: second.Attempt);
        Assert.Equal(hint.WorkstreamId, call.WorkstreamId);
        Assert.Equal("Staffing", call.AttributionKind);
        restarted.AddRange(provider, call);
        await restarted.SaveChangesAsync();
        await new InferenceBudgetService(restarted).ReserveAsync(call.Id, provider, "staffing-review", null, default);
        return second;
    }
}
