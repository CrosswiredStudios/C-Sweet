using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.AI;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    private sealed class BudgetWorker(Guid provider) : CSweetAgentBase
    {
        public override string AgentId => "test.budget-worker";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken ct)
        {
            using var chat = context.CreateChatClient(new(provider, InferenceBudgetTests.Model));
            await chat.GetResponseAsync("Review the project.", cancellationToken: ct);
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public Task FundingApprovalResumesOriginalWorkOnOneFreshLease(bool projectFirst, bool cancelWhileWaiting) =>
        ExerciseBudgetRecoveryAsync(projectFirst, cancelWhileWaiting, false);

    [Fact, Trait("Category", "AgentHarness")]
    public Task LateReceiptResumesOriginalWorkOnOneFreshLease() => ExerciseBudgetRecoveryAsync(false, false, true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task ProviderLimitIncreaseWakesOriginalAssignmentOnFreshLease() => ExerciseBudgetRecoveryAsync(false, false, false, true);

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Refused_model_connection_retries_the_original_event_on_a_fresh_lease()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var worker = Installation(clock.GetUtcNow());
        var runtime = Runtime(worker, clock.GetUtcNow());
        db.AddRange(worker, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = Session(worker, runtime);
        var eventId = Guid.NewGuid();
        var work = await inbox.EnqueueAsync(worker.BusinessId, worker.Id, CSweet.Domain.Setup.AgentWorkKind.Event,
            "test.inference", Json("{}"), "retry-provider", clock.GetUtcNow().AddMinutes(10), sourceId: eventId.ToString("D"));
        var first = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var provider = Guid.NewGuid();
        var unavailable = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
            async (_, _) =>
            {
                var failure = await PlatformLlmCapabilityHandlerTests.ReadProviderFailureAsync(refused: true);
                throw new PlatformCapabilityException(PlatformCapabilities.LlmChatStream, PlatformCapabilityErrorCode.Unavailable,
                    failure.Error!, failureCode: failure.FailureCode, retryable: failure.Retryable);
            });
        var host = new AgentTestHost(new BudgetWorker(provider), unavailable);
        var error = await Assert.ThrowsAsync<PlatformCapabilityException>(() => host.DeliverEventAsync(first.Name, first.Payload, eventId));
        var report = $"agent-failure:v1;code={error.FailureCode};retryable={error.Retryable?.ToString().ToLowerInvariant()}";
        await inbox.FailAsync(session, work.Id, first.Attempt, first.LeaseToken, report, default);
        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.Null(await inbox.ClaimAsync(session, default));

        clock.Advance(work.AvailableAt - clock.GetUtcNow());
        var retry = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(first.WorkId, retry.WorkId);
        Assert.NotEqual(first.LeaseToken, retry.LeaseToken);
        var available = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
            (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(new { text = "Reviewed.", role = "assistant" })));
        var restarted = new AgentTestHost(new BudgetWorker(provider), available);
        var result = await restarted.DeliverEventAsync(retry.Name, retry.Payload, eventId);
        Assert.True(result.Succeeded);
        await inbox.CompleteAsync(session, retry.WorkId, retry.Attempt, retry.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await inbox.ReadStateAsync(work.Id, default)).Status);
        Assert.Null(await inbox.ClaimAsync(session, default));
    }

    private async Task ExerciseBudgetRecoveryAsync(bool projectFirst, bool cancelWhileWaiting, bool lateReceipt, bool providerLimited = false)
    {
        var root = new InMemoryDatabaseRoot(); var name = Guid.NewGuid().ToString();
        await using var db = CreateDb(name, root);
        var now = DateTimeOffset.UtcNow;
        var protection = new EphemeralDataProtectionProvider();
        var org = new Organization { Id = Guid.NewGuid(), Name = "Business", InferenceBudgetRevision = 1 };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, Name = "Project", InferenceBudgetRevision = 1 };
        var worker = Installation(now); worker.BusinessId = org.Id.ToString();
        var runtime = Runtime(worker, now); var session = Session(worker, runtime);
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "CEO" };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "CFO", EmployeeType = EmployeeType.Agent };
        var price = InferenceBudgetTests.Price(); var provider = InferenceBudgetTests.Provider();
        var hold = Guid.NewGuid();
        if (providerLimited)
        {
            org.InferenceBudgetUsd = project.InferenceBudgetUsd = 1;
            db.ProviderInferenceLimits.Add(new() { OrganizationId = org.Id, ProviderId = provider.Id, MonthlyUsd = 0, Revision = 1 });
        }
        if (lateReceipt)
        {
            org.InferenceBudgetUsd = project.InferenceBudgetUsd = 1m;
            var original = InferenceBudgetTests.Log(org.Id, project.Id, provider.Id);
            original.Status = "Failed"; original.CompletedAt = now;
            db.AddRange(original, new InferenceSpend { Id = hold, RunLogId = original.Id, OrganizationId = org.Id, ProjectId = project.Id,
                PriceVersionId = price.Id, Attempt = 1, ReservedAt = now, MaximumUsd = 1, ContractMatchesTariff = true });
        }
        db.AddRange(worker, runtime, org, project, ceo, cfo, price, provider, new LeadershipAssignment {
            Id = Guid.NewGuid(), OrganizationId = org.Id, OrganizationUserId = ceo.Id,
            PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = now.AddMinutes(-1) });
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var eventId = Guid.NewGuid();
        var item = await inbox.EnqueueAsync(worker.BusinessId, worker.Id, CSweet.Domain.Setup.AgentWorkKind.Event,
            "test.inference", Json("{}"), "original-work", now.AddMinutes(10), maximumAttempts: 1, sourceId: eventId.ToString());
        var first = (await inbox.ClaimAsync(session, default))!;
        using var wire = new InferenceBudgetTests.Wire();

        async Task<bool> DeliverAsync(ClaimedAgentWork lease)
        {
            var platform = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
                async (_, ct) =>
                {
                    await using var send = CreateDb(name, root);
                    var call = InferenceBudgetTests.Log(org.Id, project.Id, provider.Id);
                    call.AgentInstallationId = worker.Id; call.AgentWorkItemId = lease.WorkId;
                    call.AgentWorkAttemptId = await send.AgentWorkAttempts.Where(x => x.AgentWorkItemId == lease.WorkId &&
                        x.Attempt == lease.Attempt).Select(x => x.Id).SingleAsync(ct);
                    send.Add(call); await send.SaveChangesAsync(ct);
                    var answer = await InferenceBudgetTests.SendAsync(send, call, provider, price.Id, wire, lateReceipt ? .8m : 1m);
                    return JsonSerializer.SerializeToElement(new { text = answer, role = "assistant" });
                });
            var host = new AgentTestHost(new BudgetWorker(provider.Id), platform, businessId: worker.BusinessId, installationId: worker.Id.ToString());
            var result = await host.DeliverEventAsync(lease.Name, lease.Payload, eventId);
            return result.Succeeded;
        }

        await Assert.ThrowsAsync<InferenceBudgetException>(() => DeliverAsync(first));
        Assert.Equal(0, wire.Calls); db.ChangeTracker.Clear();
        Assert.Equal(AgentWorkStatus.WaitingForBudget, (await db.AgentWorkItems.SingleAsync()).Status);
        Assert.Null(await inbox.ClaimAsync(session, default));
        // No CFO existed at first spend. Appointment must discover the durable wait on restart.
        await using var restarted = CreateDb(name, root);
        var finance = new InferenceBudgetService(restarted);
        if (providerLimited)
        {
            var change = new FinanceScopeUpdate("Provider", provider.Id, 1, 1);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.SetFinanceScopeAsync(org.Id, cfo.Id, change, default));
            await finance.SetFinanceScopeAsync(org.Id, ceo.Id, change, default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => finance.SetFinanceScopeAsync(org.Id, ceo.Id, change, default));
        }
        else if (lateReceipt)
        {
            var evidence = new SupplierUsageReceipt("supplier-final", InferenceBudgetTests.Model, 100000, 50000);
            for (var delivery = 0; delivery < 2; delivery++)
            {
                await using var fresh = CreateDb(name, root);
                Assert.Equal(.2m, await new InferenceBudgetService(fresh).AcceptSupplierReceiptAsync(org.Id, provider.Id, hold, evidence, default));
            }
            Assert.Equal(0, wire.Calls);
        }
        else
        {
            await finance.AppointCfoAsync(org.Id, ceo.Id, cfo.Id, default);
            var overview = await finance.ReadAsync(org.Id, ceo.Id, default);
            Assert.All(overview.Scopes, s => Assert.Equal(0, s.CeilingUsd));
            Assert.Equal(2, overview.Proposals.Count);
            var ordered = overview.Proposals.OrderByDescending(x => x.ProjectId.HasValue == projectFirst).ToArray();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.DecideAsync(org.Id, cfo.Id, ordered[0].Id, true, default));
            await finance.DecideAsync(org.Id, ceo.Id, ordered[0].Id, true, default);
            Assert.Null(await inbox.ClaimAsync(session, default));
            if (cancelWhileWaiting) await inbox.CancelAsync(item.Id, "Cancelled by owner.", default);
            await finance.DecideAsync(org.Id, ceo.Id, ordered[1].Id, true, default);
            await finance.DecideAsync(org.Id, ceo.Id, ordered[1].Id, true, default);
        }
        if (cancelWhileWaiting)
        {
            Assert.Null(await inbox.ClaimAsync(session, default));
            Assert.Equal(AgentWorkStatus.Cancelled, (await inbox.ReadStateAsync(item.Id, default)).Status);
            Assert.Equal(0, wire.Calls);
            Assert.False(await restarted.AgentPlatformEventOutbox.AnyAsync(x => x.EventType == "finance.inference-budget.changed"));
            return;
        }
        Assert.Single(await restarted.AgentPlatformEventOutbox.Where(x => x.EventType == "finance.inference-budget.changed").ToListAsync());
        var freshInbox = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        var resumed = Assert.IsType<ClaimedAgentWork>(await freshInbox.ClaimAsync(session, default));
        Assert.Equal(item.Id, resumed.WorkId); Assert.Equal(first.Attempt + 1, resumed.Attempt);
        Assert.NotEqual(first.LeaseToken, resumed.LeaseToken);
        await Assert.ThrowsAsync<InferenceBudgetException>(() => DeliverAsync(first));
        Assert.True(await DeliverAsync(resumed));
        await freshInbox.CompleteAsync(session, resumed.WorkId, resumed.Attempt, resumed.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Null(await freshInbox.ClaimAsync(session, default));
        Assert.Equal(1, wire.Calls);
        Assert.Equal(resumed.WorkId, (await restarted.AgentWorkItems.SingleAsync(x => x.Status == AgentWorkStatus.Completed)).Id);
        Assert.Single(await restarted.InferenceSpends.Where(x => x.Id != hold).ToListAsync());
    }
}
