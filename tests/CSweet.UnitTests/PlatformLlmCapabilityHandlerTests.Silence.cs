using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmCapabilityHandlerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Silent_provider_is_cancelled_and_persisted_as_retryable_failure(bool partial) =>
        await ReadSilenceFailureAsync(partial);

    internal static async Task<CapabilityResult> ReadSilenceFailureAsync(bool partial)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var provider = await AddProviderAsync(db);
        var clock = new ManualComputeClock(DateTimeOffset.UtcNow);
        var client = new SilentChatClient(partial);
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(client),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance, clock: clock);
        var reading = ReadAsync(db, handler, provider);
        await client.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(301));
        var results = await reading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(client.Disposed);
        var failure = Assert.Single(results, x => !x.Succeeded);
        Assert.True(failure.Retryable);
        Assert.Equal("llm.provider_unavailable", failure.FailureCode);
        Assert.Contains("stopped sending stream updates", failure.Error);
        var run = await db.AgentRunLogs.SingleAsync();
        Assert.Equal("Failed", run.Status);
        Assert.NotNull(run.CompletedAt);
        Assert.Equal(failure.Error, run.FailureMessage);
        if (partial)
        {
            Assert.NotNull(run.GenerationObservedAt);
            Assert.Contains(results, x => x.Succeeded && x.HasMore);
        }
        return failure;
    }

    internal sealed class SilentChatClient(bool partial) : IChatClient
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                if (partial) yield return new(ChatRole.Assistant, "Retained partial observation.");
                Waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally { Disposed = true; }
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Active_provider_stream_has_no_total_generation_limit_and_excludes_consumer_time()
    {
        var clock = new ManualComputeClock(DateTimeOffset.UtcNow);
        var frames = Channel.CreateUnbounded<ChatResponseUpdate>();
        await using var stream = ProviderStreamLiveness.ReadAsync(token => frames.Reader.ReadAllAsync(token),
            TimeSpan.FromSeconds(300), clock, default).GetAsyncEnumerator();
        for (var i = 0; i < 4; i++)
        {
            var waiting = stream.MoveNextAsync().AsTask();
            clock.Advance(TimeSpan.FromSeconds(299));
            frames.Writer.TryWrite(new(ChatRole.Assistant, "progress"));
            Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
            clock.Advance(TimeSpan.FromHours(1)); // Persistence/consumer work is not network silence.
        }
        frames.Writer.Complete();
        Assert.False(await stream.MoveNextAsync());
    }

    [Fact]
    public async Task Explicitly_disabled_silence_limit_allows_slow_local_models()
    {
        var clock = new ManualComputeClock(DateTimeOffset.UtcNow);
        var frames = Channel.CreateUnbounded<ChatResponseUpdate>();
        await using var stream = ProviderStreamLiveness.ReadAsync(token => frames.Reader.ReadAllAsync(token),
            Timeout.InfiniteTimeSpan, clock, default).GetAsyncEnumerator();
        var waiting = stream.MoveNextAsync().AsTask();
        clock.Advance(TimeSpan.FromDays(1));
        Assert.False(waiting.IsCompleted);
        frames.Writer.TryWrite(new(ChatRole.Assistant, "answer"));
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Explicit_caller_cancellation_is_not_provider_silence()
    {
        var clock = new ManualComputeClock(DateTimeOffset.UtcNow);
        using var caller = new CancellationTokenSource();
        var frames = Channel.CreateUnbounded<ChatResponseUpdate>();
        await using var stream = ProviderStreamLiveness.ReadAsync(token => frames.Reader.ReadAllAsync(token),
            TimeSpan.FromSeconds(300), clock, caller.Token).GetAsyncEnumerator();
        var waiting = stream.MoveNextAsync().AsTask();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }
}
