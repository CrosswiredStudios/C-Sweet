using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class DeliveryArchivePageTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class Reader : ICSweetAgent
    {
        public string AgentId => "test.delivery-archive";
        public string Version => "1.0.0";
        public Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken ct)
            => throw new NotSupportedException();

        public async Task<AgentWorkResult> ExecuteCapabilityAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken ct)
        {
            var input = request.Arguments.Deserialize<ReadWorkDeliveryEvidenceRequest>(Json)!;
            var evidence = await context.Platform.Work.ReadDeliveryEvidenceAsync(input, ct);
            Assert.Null(evidence.ArchiveOffset);
            Assert.Null(evidence.ArchiveLength);
            Assert.Single(evidence.Documents);
            var digest = Convert.ToHexStringLower(SHA256.HashData(evidence.Archive!));
            return AgentWorkResult.Success(new { digest, evidence.CommitSha });
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Release_reader_reassembles_verified_pages_above_16_MiB_after_restart()
    {
        var bytes = new byte[16 * 1024 * 1024 + 71];
        new Random(27).NextBytes(bytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var input = new ReadWorkDeliveryEvidenceRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var snapshot = new WorkDeliveryEvidenceResponse(new(new string('a', 64), 1, [], []),
            [new(Guid.NewGuid(), Guid.NewGuid(), new string('b', 64), "review once")], bytes, hash, new string('c', 40));
        var runtime = new AgentTestRuntime();
        var offset = 0;
        var calls = 0;
        runtime.RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
            WorkDeliveryCapabilities.Evidence, (request, _) =>
            {
                Assert.Equal(input with { ArchiveOffset = offset }, request);
                var page = WorkDeliveryService.ArchivePage(snapshot, offset);
                Assert.Equal(hash, page.ArchiveSha256);
                Assert.Equal(bytes.Length, page.ArchiveLength);
                Assert.Equal(offset == 0 ? 1 : 0, page.Documents.Count);
                offset += page.Archive!.Length;
                calls++;
                return Task.FromResult(page);
            });
        for (var replay = 0; replay < 2; replay++)
        {
            offset = 0;
            var host = new AgentTestHost(new Reader(), runtime);
            var result = await host.ExecuteCapabilityAsync("test.read", input);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(hash, result.Value!.Value.GetProperty("digest").GetString());
            Assert.Equal(snapshot.CommitSha, result.Value.Value.GetProperty("commitSha").GetString());
            Assert.Equal(bytes.Length, offset);
        }
        Assert.Equal(18, calls);
        Assert.Throws<ArgumentException>(() => WorkDeliveryService.ArchivePage(snapshot, -1));
        Assert.Throws<ArgumentException>(() => WorkDeliveryService.ArchivePage(snapshot, bytes.Length));
    }

    [Fact]
    public void Retained_validation_and_restore_require_exact_current_or_previous_script()
    {
        var repo = JsonSerializer.Deserialize<WorkDeliveryRepositoryCandidate>("{}")! with
            { RepositoryId = Guid.NewGuid(), CandidateCommitSha = new string('c', 40) };
        var hash = new string('a', 64);
        const string root = "/var/lib/csweet-compute/work/review-example";
        foreach (var script in new[] { DeliveryComputeTest.ValidationScript(root, repo, hash, "static", Guid.NewGuid()),
                     DeliveryComputeTest.RestoreScript(root, hash, new string('b', 64)) })
        {
            var previous = script.Replace(">__import__('shutil').disk_usage('.').free:", ">16777216:", StringComparison.Ordinal);
            Assert.NotEqual(previous, script);
            Assert.True(WorkDeliveryService.MatchesReadinessScript(["-c", script], script));
            Assert.True(WorkDeliveryService.MatchesReadinessScript(["-c", previous], script));
            Assert.False(WorkDeliveryService.MatchesReadinessScript(["-c", previous + "echo extra"], script));
            Assert.False(WorkDeliveryService.MatchesReadinessScript(["-c", previous, "extra"], script));
        }
    }
}
