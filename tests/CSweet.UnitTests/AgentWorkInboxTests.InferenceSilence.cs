using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("first-frame")]
    [InlineData("midstream")]
    [InlineData("host-restart")]
    public async Task Silent_inference_recovers_retained_work_once_after_restart(string scenario)
    {
        var database = Guid.NewGuid().ToString();
        var root = new InMemoryDatabaseRoot();
        var protection = new EphemeralDataProtectionProvider();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var db = CreateDb(database, root);
        var worker = Installation(clock.GetUtcNow());
        var runtime = Runtime(worker, clock.GetUtcNow());
        db.AddRange(worker, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, protection, clock);
        var session = Session(worker, runtime);
        var eventId = Guid.NewGuid();
        var payload = Json("""{"ticket":32,"revision":1,"acceptedInputs":["gdd-rev-2","design-rev-3"]}""");
        var work = await inbox.EnqueueAsync(worker.BusinessId, worker.Id, CSweet.Domain.Setup.AgentWorkKind.Event,
            "test.inference", payload, "retained-inference", clock.GetUtcNow().AddMinutes(10),
            sourceId: eventId.ToString("D"), maximumAttempts: 3);
        var first = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var checkpoint = Json("""{"phase":"inputs-read","draft":"retained draft","artifactRevision":3}""");
        await inbox.AppendProgressAsync(session, work.Id, first.Attempt, first.LeaseToken, 1, checkpoint, default);
        var unavailable = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
            async (_, _) =>
            {
                // Use the production handler's actual terminal result, including its retry disposition.
                var failure = scenario == "host-restart" ? await PlatformLlmQueueTests.ReadRestartFailureAsync()
                    : await PlatformLlmCapabilityHandlerTests.ReadSilenceFailureAsync(scenario == "midstream");
                throw new PlatformCapabilityException(PlatformCapabilities.LlmChatStream, PlatformCapabilityErrorCode.Unavailable,
                    failure.Error!, failureCode: failure.FailureCode, retryable: failure.Retryable);
            });
        var host = new AgentTestHost(new BudgetWorker(Guid.NewGuid()), unavailable);
        var error = await Assert.ThrowsAsync<PlatformCapabilityException>(() => host.DeliverEventAsync(first.Name, first.Payload, eventId));
        await inbox.FailAsync(session, work.Id, first.Attempt, first.LeaseToken,
            $"agent-failure:v1;code={error.FailureCode};retryable={error.Retryable?.ToString().ToLowerInvariant()}", default);
        Assert.Equal(AgentWorkStatus.Pending, work.Status);
        Assert.Null(await inbox.ClaimAsync(session, default)); // Existing cooldown applies.
        clock.Advance(work.AvailableAt - clock.GetUtcNow());

        await using var restartedDb = CreateDb(database, root);
        var restartedInbox = new AgentWorkInbox(restartedDb, protection, clock);
        var retry = Assert.IsType<ClaimedAgentWork>(await restartedInbox.ClaimAsync(session, default));
        Assert.Equal(first.WorkId, retry.WorkId);
        Assert.Equal(first.Payload.GetRawText(), retry.Payload.GetRawText());
        Assert.Equal(2, retry.Attempt);
        Assert.NotEqual(first.LeaseToken, retry.LeaseToken);
        var receipts = await restartedDb.AgentWorkAttempts.OrderBy(x => x.Attempt).ToListAsync();
        Assert.Equal(2, receipts.Count);
        Assert.All(receipts, x => Assert.Equal(runtime.Id, x.RuntimeInstanceId));
        Assert.NotNull(receipts[0].FinishedAt);
        Assert.Null(receipts[1].FinishedAt);
        var retained = Assert.Single(await restartedInbox.ReadProgressAfterAsync(work.Id, 0, default));
        Assert.Equal(checkpoint.GetRawText(), retained.Value.GetRawText());
        var available = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
            (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(new { text = "Reviewed.", role = "assistant" })));
        var fresh = new AgentTestHost(new BudgetWorker(Guid.NewGuid()), available);
        var result = await fresh.DeliverEventAsync(retry.Name, retry.Payload, eventId);
        Assert.True(result.Succeeded);
        var completion = new AgentWorkCompletion(true, result.Value, null);
        await restartedInbox.CompleteAsync(session, retry.WorkId, retry.Attempt, retry.LeaseToken, completion, default);

        // Replaying the original delivery on a fresh host cannot commit under its fenced lease.
        var replay = new AgentTestHost(new BudgetWorker(Guid.NewGuid()), available);
        var replayed = await replay.DeliverEventAsync(first.Name, first.Payload, eventId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => restartedInbox.CompleteAsync(session,
            first.WorkId, first.Attempt, first.LeaseToken, new(true, replayed.Value, null), default));
        await restartedInbox.CompleteAsync(session, retry.WorkId, retry.Attempt, retry.LeaseToken, completion, default);
        Assert.Null(await restartedInbox.ClaimAsync(session, default));
        var stored = await restartedDb.AgentWorkItems.SingleAsync();
        Assert.Equal(AgentWorkStatus.Completed, stored.Status);
        Assert.Equal(2, stored.AttemptCount);
        Assert.Equal(3, stored.MaximumAttempts);
        Assert.Single(await restartedDb.AgentWorkAttempts.Where(x => x.WorkSucceeded == true).ToListAsync());
        Assert.Equal(checkpoint.GetRawText(), Assert.Single(await restartedInbox.ReadProgressAfterAsync(work.Id, 0, default)).Value.GetRawText());
    }
}
