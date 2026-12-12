using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.ExecutionGateway;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Office.Contracts.ControlPlane;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class ExecutionWorkloadOrchestratorTests
{
    [Theory]
    [InlineData("cancelled", StatusCode.PermissionDenied)]
    [InlineData("stopping", StatusCode.PermissionDenied)]
    [InlineData("expired", StatusCode.PermissionDenied)]
    [InlineData("superseded", StatusCode.PermissionDenied)]
    [InlineData("consumed", StatusCode.FailedPrecondition)]
    [InlineData("protocol-error", StatusCode.FailedPrecondition)]
    [InlineData("grpc-error", StatusCode.Unavailable)]
    [InlineData("fenced-midstream", StatusCode.PermissionDenied)]
    [InlineData("teardown-eof", StatusCode.PermissionDenied)]
    [InlineData("active-eof", StatusCode.FailedPrecondition)]
    [InlineData("cancel-during-handshake", StatusCode.Cancelled)]
    public async Task StaleTunnelReturnsStatusWithoutCompletingAndReplacementCanConnect(string scenario, StatusCode expected)
    {
        await using var db = CreateDb();
        using var key = ECDsa.Create();
        using var cert = new CertificateRequest("CN=tunnel-test", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(Now.AddDays(-1), Now.AddYears(1));
        var pool = Pool();
        var node = Node(pool, Guid.NewGuid());
        node.CertificateThumbprint = cert.Thumbprint;
        node.CertificateSerialNumber = cert.SerialNumber;
        var old = Assignment(pool.Id, node.Id, 1, 512);
        if (scenario == "cancelled") old.Status = ExecutionAssignmentStatus.Cancelled;
        if (scenario == "stopping") old.Status = ExecutionAssignmentStatus.Stopping;
        if (scenario == "expired") old.LeaseExpiresAt = Now;
        var fresh = Assignment(pool.Id, node.Id, 1, 512);
        using var callLifetime = new CancellationTokenSource();
        db.AddRange(pool, node, old, fresh);
        await db.SaveChangesAsync();
        var broker = new TunnelTestBroker(async (id, stream, token) =>
        {
            if (id == fresh.Id) return ExecutionBrokerSessionOutcome.Completed;
            if (scenario == "cancel-during-handshake")
            {
                callLifetime.Cancel();
                token.ThrowIfCancellationRequested();
            }
            if (scenario is "fenced-midstream" or "teardown-eof")
            {
                old.Status = ExecutionAssignmentStatus.Cancelled;
                await db.SaveChangesAsync(token);
                if (scenario == "fenced-midstream") await stream.ReadExactlyAsync(new byte[1], token);
            }
            return scenario switch
            {
                "consumed" => ExecutionBrokerSessionOutcome.RuntimeNoLongerStarting,
                "protocol-error" => throw new InvalidDataException("Invalid broker frame."),
                "grpc-error" => throw new RpcException(new Status(StatusCode.Unavailable, "offline"), new Metadata { { "retry-info", "later" } }),
                "active-eof" or "teardown-eof" => throw new EndOfStreamException(),
                _ => throw new Xunit.Sdk.XunitException("A stale opening or frame reached the broker.")
            };
        });
        var gateway = new OfficeGatewayService(db, null!, broker, null!, null!, null!,
            new MutableTimeProvider(Now), NullLogger<OfficeGatewayService>.Instance);
        async Task<(StopCallContext Context, TunnelReplies Replies)> Open(ExecutionWorkloadAssignment assignment, long sessionEpoch)
        {
            var http = new DefaultHttpContext();
            http.Connection.ClientCertificate = cert;
            var context = new StopCallContext(http, assignment.Id == old.Id ? callLifetime.Token : CancellationToken.None);
            var replies = new TunnelReplies();
            var first = new WorkloadTunnelFrame {
                OfficeId = node.Id.ToString("D"), AssignmentId = assignment.Id.ToString("D"),
                FencingEpoch = assignment.FencingEpoch, SessionEpoch = sessionEpoch };
            var next = first.Clone();
            next.Sequence = 1;
            next.Content = Google.Protobuf.ByteString.CopyFromUtf8("x");
            await gateway.OpenWorkloadTunnel(new TunnelFrames(first, next), replies, context);
            return (context, replies);
        }
        var rejected = await Open(old, scenario == "superseded" ? node.SessionEpoch - 1 : node.SessionEpoch);
        Assert.Equal(expected, rejected.Context.Status.StatusCode);
        Assert.Empty(rejected.Replies.Frames);
        if (scenario == "grpc-error") Assert.Equal("later", Assert.Single(rejected.Context.ResponseTrailers).Value);
        var replacement = await Open(fresh, node.SessionEpoch);
        Assert.Equal(StatusCode.OK, replacement.Context.Status.StatusCode);
        Assert.True(Assert.Single(replacement.Replies.Frames).Completed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartCancellationAndOfficeStopPreserveTheFirstTerminalResult(bool officeFirst)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseSqlite(connection).Options;
        await using var cleanupDb = new CSweetDbContext(options);
        foreach (var sql in cleanupDb.Database.GenerateCreateScript().Split(';').Where(s =>
            s.Contains("CREATE TABLE \"ExecutionWorkloadAssignments\"") || s.Contains("CREATE TABLE \"ExecutionAssignmentAttempts\"")))
            await cleanupDb.Database.ExecuteSqlRawAsync(sql);
        var node = Guid.NewGuid();
        var assignment = Assignment(Guid.NewGuid(), node, 1, 512);
        assignment.WorkloadKind = ExecutionWorkloadKind.Runtime;
        assignment.AgentBuildJobId = null;
        assignment.AgentRuntimeInstanceId = Guid.NewGuid();
        var epoch = assignment.FencingEpoch;
        cleanupDb.AddRange(assignment, new ExecutionAssignmentAttempt { AssignmentId = assignment.Id,
            FencingEpoch = epoch, ExecutionNodeId = node, ProviderId = assignment.ProviderId, AssignedAt = Now });
        await cleanupDb.SaveChangesAsync();
        await using var officeDb = new CSweetDbContext(options);
        var clock = new MutableTimeProvider(Now);
        var office = new ExecutionWorkloadOrchestrator(officeDb, clock);
        var cleanup = new ExecutionWorkloadOrchestrator(cleanupDb, clock);
        Task<bool> Stop() => office.ReportStoppedAsync(node, assignment.Id, epoch, assignment.ProviderId, "old-vm", false);
        if (officeFirst) Assert.True(await Stop());
        Assert.Equal(!officeFirst, await cleanup.CancelAsync(assignment.Id, "Runtime destroy requested."));
        Assert.True(await Stop());
        Assert.False(await cleanup.CancelAsync(assignment.Id, "duplicate"));
        var saved = await officeDb.ExecutionWorkloadAssignments.AsNoTracking().SingleAsync();
        Assert.Equal(epoch + 1, saved.FencingEpoch);
        Assert.Equal(officeFirst ? "office-workload-stopped" : "control-plane-cancelled", saved.FailureCode);
        Assert.NotNull((await officeDb.ExecutionAssignmentAttempts.SingleAsync()).StoppedAt);
    }

    private sealed class TunnelTestBroker(Func<Guid, Stream, CancellationToken, Task<ExecutionBrokerSessionOutcome>> run) : IExecutionBrokerSessionRunner
    {
        public Task<ExecutionBrokerSessionOutcome> RunAsync(Guid id, Stream stream, CancellationToken token) => run(id, stream, token);
    }

    private sealed class TunnelFrames(params WorkloadTunnelFrame[] frames) : IAsyncStreamReader<WorkloadTunnelFrame>
    {
        private int index = -1;
        public WorkloadTunnelFrame Current => frames[index];
        public Task<bool> MoveNext(CancellationToken token) => Task.FromResult(++index < frames.Length);
    }

    private sealed class TunnelReplies : IServerStreamWriter<WorkloadTunnelFrame>
    {
        public List<WorkloadTunnelFrame> Frames { get; } = [];
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(WorkloadTunnelFrame frame) { Frames.Add(frame.Clone()); return Task.CompletedTask; }
    }
}
