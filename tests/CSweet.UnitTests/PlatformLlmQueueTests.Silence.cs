using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmQueueTests
{
    [Theory]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    [InlineData("Completed")]
    public async Task Restart_does_not_override_an_existing_terminal_disposition(string status)
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = await fixture.StartAsync(fixture.First);
        await fixture.Executor.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        fixture.Executor.ReleaseFirst.TrySetResult();
        await fixture.WaitCompletedAsync(fixture.First, id);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var row = await db.AgentRunLogs.SingleAsync(x => x.Id == id);
        row.Status = status; row.FailureMessage = status == "Failed" ? "Permission denied." : null;
        await db.SaveChangesAsync();
        using var restarted = new PlatformLlmJobService(fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            new(), fixture.Clock, NullLogger<PlatformLlmJobService>.Instance);
        await restarted.CloseOrphanedJobsAsync(default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restarted.ReadAsync(fixture.First.Session, id, 0, default));
        await db.Entry(row).ReloadAsync();
        Assert.Equal(status, row.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shutdown_is_retryable_but_preserves_explicit_caller_cancellation(bool callerCancelled)
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = await fixture.StartAsync(fixture.First);
        await fixture.Executor.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (callerCancelled) fixture.Service.Cancel(fixture.First.Session, id);
        await fixture.Service.StopAsync(default);
        var result = await fixture.WaitCompletedAsync(fixture.First, id);
        Assert.Equal(callerCancelled ? "Cancelled" : "Interrupted", result.GetProperty("state").GetString());
        Assert.Equal(!callerCancelled, result.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task Restarted_queue_returns_retryable_interruption_only_to_the_exact_live_owner() =>
        await ReadRestartFailureAsync();

    internal static async Task<CapabilityResult> ReadRestartFailureAsync()
    {
        await using var fixture = await Fixture.CreateAsync();
        var id = await fixture.StartAsync(fixture.First);
        await fixture.Executor.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        fixture.Executor.ReleaseFirst.TrySetResult();
        await fixture.WaitCompletedAsync(fixture.First, id);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        // Retain the last write from a process that crashed while the provider was silent.
        var retained = await db.AgentRunLogs.SingleAsync(x => x.Id == id);
        retained.Status = "Generating"; retained.CompletedAt = null;
        await db.SaveChangesAsync();
        using var restarted = new PlatformLlmJobService(fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            new(), fixture.Clock, NullLogger<PlatformLlmJobService>.Instance);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restarted.ReadAsync(fixture.First.Session, id, 0, default));
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await restarted.CloseOrphanedJobsAsync(default);
        var first = System.Text.Json.JsonSerializer.SerializeToElement(
            await restarted.ReadAsync(fixture.First.Session, id, 7, default));
        var replay = System.Text.Json.JsonSerializer.SerializeToElement(
            await restarted.ReadAsync(fixture.First.Session, id, 7, default));
        Assert.Equal(first.GetRawText(), replay.GetRawText());
        Assert.Equal("Failed", first.GetProperty("state").GetString());
        Assert.True(first.GetProperty("completed").GetBoolean());
        Assert.Equal(7, first.GetProperty("next").GetInt32());
        Assert.Empty(first.GetProperty("chunks").EnumerateArray());
        Assert.Equal(fixture.First.WorkId, first.GetProperty("workId").GetGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restarted.ReadAsync(fixture.Second.Session, id, 0, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restarted.ReadAsync(fixture.First.Session, Guid.NewGuid(), 0, default));
        db.ChangeTracker.Clear();
        var attempt = await db.AgentWorkAttempts.SingleAsync(x => x.AgentWorkItemId == fixture.First.WorkId);
        attempt.FinishedAt = fixture.Clock.GetUtcNow();
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restarted.ReadAsync(fixture.First.Session, id, 0, default));
        return new() { RequestId = "restarted", Succeeded = false, Error = first.GetProperty("error").GetString(),
            FailureCode = first.GetProperty("failureCode").GetString(), Retryable = first.GetProperty("retryable").GetBoolean() };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Silent_handler_releases_capacity_only_after_transport_disposal_and_next_job_completes(bool partial)
    {
        var clock = new ManualComputeClock(DateTimeOffset.UtcNow);
        var client = new PlatformLlmCapabilityHandlerTests.SilentChatClient(partial);
        var calls = 0;
        await using var fixture = await Fixture.CreateAsync(executorFactory: services =>
        {
            var db = services.GetRequiredService<CSweetDbContext>();
            var first = Interlocked.Increment(ref calls) == 1;
            // The next provider can only start once the old stream has actually disposed.
            if (!first) Assert.True(client.Disposed);
            var factory = first ? new PlatformLlmCapabilityHandlerTests.StreamingProviderFactory(client)
                : new PlatformLlmCapabilityHandlerTests.StreamingProviderFactory();
            return new PlatformLlmJobExecutor(new PlatformLlmCapabilityHandler(db, factory,
                new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
                [], new PlatformLlmCapabilityHandlerTests.TestMediaAssetService(),
                NullLogger<PlatformLlmCapabilityHandler>.Instance, clock: clock));
        });
        var first = await fixture.StartAsync(fixture.First);
        await client.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await fixture.StartAsync(fixture.Second);
        Assert.Equal("Queued", (await fixture.ReadAsync(fixture.Second, second)).GetProperty("state").GetString());
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromSeconds(301));
        var failure = await fixture.WaitCompletedAsync(fixture.First, first);
        Assert.Equal("Failed", failure.GetProperty("state").GetString());
        Assert.Equal("llm.provider_unavailable", failure.GetProperty("failureCode").GetString());
        Assert.True(failure.GetProperty("retryable").GetBoolean());
        Assert.Equal("Completed", (await fixture.WaitCompletedAsync(fixture.Second, second)).GetProperty("state").GetString());
        Assert.Equal(2, calls);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var runs = await db.AgentRunLogs.Where(x => x.CompletedAt != null).ToListAsync();
        Assert.Equal(4, runs.Count); // One queue and one provider record per request.
        Assert.Equal(2, runs.Count(x => x.Status == "Failed"));
        Assert.Equal(2, runs.Count(x => x.Status == "Completed"));
    }
}
