using System.Runtime.CompilerServices;
using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmCapabilityHandlerTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task StreamingMeasurementsPersistBeforeCompletionWithoutReplacingUsage(bool fail, bool sparse)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var provider = await AddProviderAsync(db);
        var clock = new GenerationClock();
        var client = new GenerationChatClient(db, fail, sparse, clock);
        using var managed = new ProviderResponseContractChatClient(client);
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(managed),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance, clock: clock);
        await ReadAsync(db, handler, provider);
        Assert.Equal(3, client.Observations);
        var completed = await db.AgentRunLogs.AsNoTracking().SingleAsync();
        Assert.Equal(fail ? "Failed" : "Completed", completed.Status);
        Assert.NotNull(completed.CompletedAt);
        Assert.Equal(50, completed.ReportedOutputTokens);
        Assert.Equal(50, completed.TokenOutputCount);
        Assert.Equal(40d, completed.GenerationOutputTokens); // 50 - 10, not the accounting total.
        Assert.False(completed.GenerationIsEstimated);
    }

    private sealed class GenerationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class GenerationChatClient(CSweetDbContext db, bool fail, bool sparse, GenerationClock clock) : IChatClient
    {
        public int Observations { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new(ChatRole.Assistant, [new TextContent("abcdefgh")]);
            var first = await db.AgentRunLogs.AsNoTracking().SingleAsync(cancellationToken);
            Assert.Equal("Running", first.Status);
            Assert.Equal(2d, first.GenerationOutputTokens);
            Assert.True(first.GenerationIsEstimated);
            Assert.Null(first.ReportedOutputTokens);
            Assert.NotNull(first.GenerationStartedAt);
            Assert.Equal(first.GenerationStartedAt, first.GenerationObservedAt);
            Assert.NotEmpty(await db.AuditOutbox.AsNoTracking().Where(x => x.SourceEntityId == first.Id).ToListAsync(cancellationToken));
            Observations++;
            yield return new(ChatRole.Assistant, [new UsageContent(new UsageDetails { OutputTokenCount = 10 })]);
            var second = await db.AgentRunLogs.AsNoTracking().SingleAsync(cancellationToken);
            Assert.Equal(2d, second.GenerationOutputTokens); // Within the two-second sample window.
            Assert.True(second.GenerationIsEstimated);
            Assert.Null(second.ReportedOutputTokens);
            Observations++;
            var interval = TimeSpan.FromSeconds(sparse ? 1 : 2);
            clock.Now += interval;
            yield return new(ChatRole.Assistant, [new UsageContent(new UsageDetails { OutputTokenCount = 50 })]);
            if (sparse)
            {
                clock.Now = clock.Now.AddSeconds(1);
                yield return new(ChatRole.Assistant, [new UsageContent(new UsageDetails { OutputTokenCount = 50 })]);
            }
            var measured = await db.AgentRunLogs.AsNoTracking().SingleAsync(cancellationToken);
            Assert.Equal("Running", measured.Status);
            Assert.False(measured.GenerationIsEstimated);
            Assert.Equal(40d, measured.GenerationOutputTokens);
            Assert.Equal(interval, measured.GenerationObservedAt - measured.GenerationStartedAt);
            Assert.Null(measured.ReportedOutputTokens);
            Observations++;
            if (fail) throw new InvalidOperationException("Provider interrupted after streaming.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }
}
