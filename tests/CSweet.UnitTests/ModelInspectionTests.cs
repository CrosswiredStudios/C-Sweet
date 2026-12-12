using System.Security.Cryptography;
using System.Security.Claims;
using System.IO.Pipelines;
using CSweet.Api.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CSweet.UI.Components;
using CSweet.UI.Localization;
using CSweet.UI.Services;
using Xunit.Abstractions;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Api.Chat;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task InspectionDeliveryCommitsOneResponseBeforeTheWorkerCompletes()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var worker = Installation(clock.GetUtcNow());
        var runtime = Runtime(worker, clock.GetUtcNow());
        db.AddRange(worker, runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var session = Session(worker, runtime);
        var item = await inbox.EnqueueAsync(worker.BusinessId, worker.Id, CSweet.Domain.Setup.AgentWorkKind.Event,
            "test.inference", Json("{}"), "inspection-work", clock.GetUtcNow().AddMinutes(10), sourceId: Guid.NewGuid().ToString());
        var lease = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        Assert.Equal(item.Id, lease.WorkId);
        var provider = await PlatformLlmCapabilityHandlerTests.AddProviderAsync(db);
        var platform = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
            (_, _) => PlatformLlmCapabilityHandlerTests.DeliverProviderAsync(db, provider));
        var host = new AgentTestHost(new BudgetWorker(provider), platform, businessId: worker.BusinessId, installationId: worker.Id.ToString());
        Assert.True((await host.DeliverEventAsync(lease.Name, lease.Payload, item.Id)).Succeeded);
        var run = await db.AgentRunLogs.AsNoTracking().SingleAsync();
        var payload = ModelEvidenceCodec.Open(db, await db.ModelRunEvidence.AsNoTracking().SingleAsync(), run.EvidenceDigest!);
        Assert.Equal("done", payload.Parts.Last().Text);
        Assert.Contains("r9999,", payload.Parts.First().Text);
        await inbox.CompleteAsync(session, item.Id, lease.Attempt, lease.LeaseToken, new(true, Json("{}"), null), default);
        Assert.Equal(AgentWorkStatus.Completed, (await inbox.ReadStateAsync(item.Id, default)).Status);
        Assert.Null(await inbox.ClaimAsync(session, default));
    }
}

public sealed partial class CurrentActivityTests
{
    [Fact]
    public async Task ModelInspectionSubscriptionRequiresHostGrantAndRevokesAnIdleViewer()
    {
        await using var f = new Fixture();
        await f.SeedAsync();
        var run = new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = f.Org, EmployeeId = f.Agent.Id,
            AgentInstallationId = f.Agent.AgentInstallationId, WorkItemId = f.Ticket.Id, InspectionHostId = ModelStreamRegistry.HostId,
            StartedAt = DateTimeOffset.UtcNow, Status = "Running", OmitMemoryAuditContent = true };
        f.Db.Add(run);
        await f.Db.SaveChangesAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var registry = new ModelStreamRegistry(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<ModelStreamRegistry>.Instance);
        var live = registry.Start(run, "private input");
        live.Append(new("text", "private output"));
        var denied = new DefaultHttpContext();
        await registry.ServeAsync(denied, f.protection, stop.Token);
        Assert.Equal(403, denied.Response.StatusCode);
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, f.User.ToString())], "test"));
        var access = new ModelInspectionAuthorization(f.Db, f.Service, new SecurityAuditService(f.Db, f.protection));
        var pipe = new Pipe();
        http.Response.Body = pipe.Writer.AsStream();
        using var reader = new StreamReader(pipe.Reader.AsStream());
        using var transport = new HostTransport(registry, f.protection);
        var subscription = ModelInspectionEndpoints.SubscribeAsync(f.Org, run.Id, http, access, f.Writer, f.protection,
            transport, stop.Token);
        async Task<ModelStreamEvent> ReadFrameAsync()
        {
            while (await reader.ReadLineAsync(stop.Token) is { } line)
                if (line.StartsWith("data:", StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<ModelStreamEvent>(line[5..])!;
            throw new EndOfStreamException();
        }
        var initial = await ReadFrameAsync();
        Assert.Equal("private input", initial.Snapshot!.Input);
        Assert.Equal("private output", initial.Snapshot.Parts.Single().Text);
        f.Grants.Allow = false;
        var revoked = await ReadFrameAsync();
        Assert.Equal("Revoked", revoked.Status);
        Assert.True(revoked.Terminal);
        await subscription;
        live.End("Completed");
        await transport.Serving!;
        var receipt = await f.Db.AuditEvents.SingleAsync(x => x.EventType == "security.model-inspection.subscribe");
        Assert.DoesNotContain("private", receipt.PayloadPreview ?? "");
    }

    private sealed class HostTransport(ModelStreamRegistry registry, IDataProtectionProvider protection)
        : HttpMessageHandler, IHttpClientFactory
    {
        public Task? Serving { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("/internal/model-stream", request.RequestUri!.AbsolutePath);
            var http = new DefaultHttpContext();
            var pipe = new Pipe();
            http.Request.Headers["X-Inspection"] = request.Headers.GetValues("X-Inspection").Single();
            http.Response.Body = pipe.Writer.AsStream();
            Serving = registry.ServeAsync(http, protection, token);
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)http.Response.StatusCode)
                { Content = new StreamContent(pipe.Reader.AsStream()) });
        }
    }

    [Fact]
    public async Task ModelInspectionVerifiesTerminalDigestAndReauthorizesEveryRead()
    {
        await using var f = new Fixture();
        await f.SeedAsync();
        var run = new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = f.Org, EmployeeId = f.Agent.Id,
            AgentInstallationId = f.Agent.AgentInstallationId, WorkItemId = f.Ticket.Id,
            StartedAt = DateTimeOffset.UtcNow, Status = "Running", InspectionHostId = Guid.NewGuid(), OmitMemoryAuditContent = true };
        f.Db.Add(run);
        await f.Db.SaveChangesAsync();
        var access = new ModelInspectionAuthorization(f.Db, f.Service, new SecurityAuditService(f.Db, f.protection));
        Assert.Single(await access.DiscoverAsync(f.Org, f.User, f.Agent.Id, null, f.Ticket.Id, default));
        run.Status = "Completed"; run.CompletedAt = DateTimeOffset.UtcNow;
        var row = ModelEvidenceCodec.Seal(f.Db, run, new(run.Id, run.Status, "test", run.ProviderProfileId, run.StartedAt,
            run.CompletedAt, 25, 6, 2, "stop", null, "private source", [new("text","private result")], false));
        f.Db.Add(row);
        await f.Db.SaveChangesAsync();
        Assert.Equal("private source", (await access.ReadAsync(await access.RequireAsync(f.Org, f.User, run.Id, default), default)).Input);
        await new AuditOutboxDispatcher(f.Db, f.Writer, TimeProvider.System).DispatchAsync(default);
        var receipt = await f.Db.AuditEvents.SingleAsync(x => x.EntityId == run.Id && x.EventType == "model.call.completed");
        Assert.Contains(run.EvidenceDigest!, receipt.PayloadPreview);
        Assert.DoesNotContain("private", receipt.PayloadPreview);
        Assert.Equal("private result", (await access.ReadAsync(run, default)).Parts.Single().Text);
        f.Grants.Allow = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.RequireAsync(f.Org, f.User, run.Id, default));
        f.Grants.Allow = true;
        f.Owner.EmployeeType = EmployeeType.Agent;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.RequireAsync(f.Org, f.User, run.Id, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => access.RequireAsync(Guid.NewGuid(), f.User, run.Id, default));
        row.ProtectedPayload[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => ModelEvidenceCodec.Open(f.Db, row, run.EvidenceDigest!));
    }
}

public sealed class ModelStreamTests(ITestOutputHelper output)
{
    private sealed class Viewer(ModelStreamRegistry.Stream stream) : IModelInspectionClient
    {
        public Task<ModelRunSummary[]> DiscoverAsync(Guid org, Guid employee, Guid? attempt, Guid? item, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<ModelRunEvidenceResponse?> ReadAsync(Guid org, Guid id, CancellationToken token) =>
            throw new NotSupportedException();
        public IAsyncEnumerable<ModelStreamEvent> WatchAsync(Guid org, Guid id, CancellationToken token) => stream.Watch(token);
    }

    [Fact]
    public async Task ModelInspectionRendersWithoutDashboardRefreshAndClearsOnRevocation()
    {
        var id = Guid.NewGuid();
        var stream = new ModelStreamRegistry.Stream(new(id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null), "private input", TimeProvider.System);
        var registrations = new ServiceCollection().AddLogging().AddSingleton<IModelInspectionClient>(new Viewer(stream));
        registrations.AddSingleton(TimeProvider.System);
        registrations.AddCSweetLocalization();
        await using var services = registrations.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var updates = new List<StreamUpdate>();
        var component = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<ModelInspector>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ModelInspector.OrganizationId)] = Guid.NewGuid(),
                [nameof(ModelInspector.RunId)] = id,
                [nameof(ModelInspector.Live)] = true,
                [nameof(ModelInspector.Changed)] = EventCallback.Factory.Create<StreamUpdate>(this, updates.Add)
            })));
        async Task<string> WaitForAsync(string value)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var html = await renderer.Dispatcher.InvokeAsync(component.ToHtmlString);
                if (html.Contains(value, StringComparison.Ordinal)) return html;
                await Task.Delay(5, stop.Token);
            }
        }
        Assert.Contains("private input", await WaitForAsync("Provider reasoning"));
        var elapsed = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var timer = Stopwatch.StartNew();
            stream.Append(new(i % 2 == 0 ? "text" : "reasoning", $"<private-{i}>"));
            var html = await WaitForAsync($"&lt;private-{i}&gt;");
            elapsed.Add(timer.Elapsed.TotalMilliseconds);
            Assert.DoesNotContain("<private-", html);
        }
        output.WriteLine($"Stream registry to Blazor HTML, 20 samples, p95 {elapsed.Order().ElementAt(18):F1} ms");
        stream.End("Revoked");
        Assert.DoesNotContain("private", await WaitForAsync("Revoked"));
        Assert.Equal([StreamStatus.Live, StreamStatus.Restricted],
            updates.Where(x => x.Status != StreamStatus.Waiting).Select(x => x.Status));
        Assert.All(updates, update => Assert.Equal(id, update.RunId));
    }

    [Fact]
    public async Task ModelInspectionExcludesProtectedReasoningAndCredentialsAcrossFragments()
    {
        var run = new AgentRunLog { Id = Guid.NewGuid() };
        var stream = new ModelStreamRegistry.Stream(ModelStreamKey.From(run), "safe input", TimeProvider.System);
        var capture = new ModelOutputCapture("input") { Live = stream };
        capture.Observe(new(null, [new Microsoft.Extensions.AI.TextReasoningContent("hidden") { ProtectedData = "encrypted" }]));
        foreach (var piece in new[] { "pass", "word=", "sensitive", "-value", " safe" })
            capture.Observe(new(null, piece));
        stream.End("Completed");
        await using var viewer = stream.Watch(default).GetAsyncEnumerator();
        Assert.True(await viewer.MoveNextAsync());
        var live = string.Concat(viewer.Current.Snapshot!.Parts.Select(p => p.Text));
        Assert.Equal("password=[REDACTED] safe", live);
        Assert.Equal(live, Assert.Single(capture.Build(run).Parts).Text);
        Assert.DoesNotContain("hidden", ModelOutputCapture.SanitizeInput(
            """{"request":{"messages":[{"contents":[{"kind":"reasoning","text":"hidden","protectedData":"opaque"}]}]}}"""));
    }

    [Fact]
    public async Task IndependentViewersReceiveOrderedSnapshotsAndSlowReaderGetsGap()
    {
        var id = Guid.NewGuid();
        var stream = new ModelStreamRegistry.Stream(new(id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null), "input", TimeProvider.System);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var a = stream.Watch(stop.Token).GetAsyncEnumerator();
        await using var b = stream.Watch(stop.Token).GetAsyncEnumerator();
        Assert.True(await a.MoveNextAsync()); Assert.True(await b.MoveNextAsync());
        stream.Append(new("reasoning", "first"));
        Assert.True(await a.MoveNextAsync()); Assert.True(await b.MoveNextAsync());
        Assert.Equal("first", a.Current.Changes.Single().Text);
        Assert.Equal(a.Current.Changes, b.Current.Changes);
        await using var late = stream.Watch(stop.Token).GetAsyncEnumerator();
        Assert.True(await late.MoveNextAsync());
        Assert.Equal("first", late.Current.Snapshot!.Parts.Single().Text);
        for (var i = 0; i < 300; i++) stream.Append(new("text", new string('x', 1024)));
        stream.End("Completed");
        Assert.True(await a.MoveNextAsync());
        Assert.True(a.Current.Terminal);
        Assert.True(a.Current.Snapshot!.EarlierOmitted);
        Assert.True(a.Current.Snapshot.Parts.Sum(p => p.Text.Length) <= 256 * 1024);
        stream.End("Erased");
        Assert.True(await b.MoveNextAsync());
        Assert.Empty(b.Current.Snapshot!.Parts);
        Assert.Empty(b.Current.Snapshot.Input);
    }

    [Fact]
    public async Task ChatSubscribersDoNotCompete()
    {
        var router = new ChatTurnEventRouter();
        var turn = Guid.NewGuid();
        var a = router.Subscribe(turn); var b = router.Subscribe(turn);
        for (var i = 0; i < 100; i++)
        {
            router.Publish(new(Guid.NewGuid(), turn, i, "output", "chat.text", "running", "Response", null, null, "Internal", null, DateTimeOffset.UtcNow));
            Assert.Equal(i, (await a.ReadAsync()).Sequence);
            if (i == 0) Assert.Equal(i, (await b.ReadAsync()).Sequence);
        }
        router.Complete(turn);
        Assert.False(await a.WaitToReadAsync());
        Assert.Equal(32, b.Count);
    }
}
