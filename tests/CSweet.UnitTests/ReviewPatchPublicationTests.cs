using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CSweet.UnitTests;

public sealed class ReviewPatchPublicationTests
{
    private const string Patch = "Review base: abc\ndiff --git a/probe.js b/probe.js\n+before\\0\0after\0🎮\r\n";
    private static readonly string Commit = new('b', 40);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Checkpoint_retry_publishes_once_and_preserves_review_evidence() => PublishAndReview(null);

    [PostgresFact, Trait("Category", "AgentHarness")]
    public async Task Postgres_checkpoint_retry_round_trips_NUL_through_publish_and_paged_review()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE"));
        Assert.Contains(connection.Host, new[] { "localhost", "127.0.0.1", "::1" });
        connection.Database = "review_patch_test_" + Guid.NewGuid().ToString("N");
        connection.Pooling = false;
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new CSweetDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            await PublishAndReview(options);
            // Exercise the failing PostgreSQL parameter type before checking the legacy representation.
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"SourceControlPublications\" SET \"ReviewPatch\" = {Patch}"));
            Assert.Equal(PostgresErrorCodes.CharacterNotInRepertoire, error.SqlState);
            const string legacy = "Review base: abc\ndiff --git a/probe.js b/probe.js\n+literal \\0 and 🎮\n";
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"SourceControlPublications\" SET \"ReviewPatch\" = {legacy}");
            Assert.Equal(legacy, (await db.SourceControlPublications.AsNoTracking().SingleAsync()).ReviewPatch);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static async Task PublishAndReview(DbContextOptions<CSweetDbContext>? options)
    {
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        var repository = Assert.Single(f.Repositories);
        var team = f.Board.TeamId!.Value;
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), PackageSource = new() { Id = Guid.NewGuid(), RepositoryUrl = "https://example.invalid/test-agent" } };
        Guid Install(string capability)
        {
            var id = Guid.NewGuid();
            f.Db.AgentInstallations.Add(new() { Id = id, InstallationKey = Guid.NewGuid(), BusinessId = f.Org.ToString("D"), PackageVersion = package });
            f.Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = id, Action = capability,
                ScopeKind = GrantScopeKind.WorkItem, ScopeId = f.Task.Id });
            return id;
        }
        var author = Install(GitWorkspaceCapabilities.Publish);
        var reviewer = Install(GitMergeCapabilities.Review);
        f.Author.AgentInstallationId = f.Task.AssignedAgentInstallationId = author;
        f.Manager.AgentInstallationId = reviewer;
        f.Task.AssignmentRevision = 5;
        f.Task.DevelopmentBriefJson = JsonSerializer.Serialize(new CSweet.WorkManagement.Contracts.SoftwareDevelopmentBrief(repository, "node", ["fixture"], []));
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = f.Org, TeamId = team,
            WorkItemId = f.Task.Id, RepositoryId = repository, AgentInstallationId = author, AssignmentRevision = 5,
            WorkspaceKey = "saved", BranchName = "work/fixture", CheckpointDigest = Commit, Status = SourceControlWorkspaceStatus.Ready };
        f.Db.Add(workspace);
        await f.Db.SaveChangesAsync();
        var git = DispatchProxy.Create<ITrustedGitHostClient, PublishedGitHost>();
        async Task<T> Invoke<T>(Guid actor, string capability, object input, CancellationToken token)
        {
            f.Db.ChangeTracker.Clear();
            var handler = new GitWorkspaceCapabilityHandler(f.Db, git, new ScopedActionAuthorizationService(f.Db), null!, WorkspaceSyncTestOptions.Value);
            var session = new AgentSession("test", "agent", actor.ToString(), f.Org.ToString(), "runtime", "tick",
                new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { capability }, 1));
            var call = new RequestCapability { RequestId = "test", Capability = capability, Payload = JsonPayload.From(input, JsonSerializerOptions.Web) };
            await foreach (var reply in handler.HandleAsync(session, call, token))
            {
                Assert.True(reply.Succeeded, reply.Error);
                return reply.Payload.ToElement().Deserialize<T>(JsonSerializerOptions.Web)!;
            }
            throw new InvalidOperationException("Missing capability response.");
        }

        var request = new PublishGitWorkspaceRequest(workspace.Id, 5, "checkpoint", "Review", "Verified", "same-delivery",
            [new("node probe.js", true, 0)]) { PushedCommitSha = Commit };
        Guid? publicationId = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var runtime = new AgentTestRuntime().RegisterCapability<PublishGitWorkspaceRequest, GitWorkspacePublication>(
                GitWorkspaceCapabilities.Publish, (input, token) => Invoke<GitWorkspacePublication>(author, GitWorkspaceCapabilities.Publish, input, token));
            var agent = new PublishingAgent();
            var host = new AgentTestHost(agent, runtime, businessId: f.Org.ToString(), installationId: author.ToString());
            var result = await host.DeliverEventAsync("publish-checkpoint", request);
            Assert.True(result.Succeeded, result.Error);
            publicationId ??= agent.Publication!.PublicationId;
            Assert.Equal(publicationId, agent.Publication!.PublicationId);
        }
        Assert.Single(await f.Db.SourceControlPublications.AsNoTracking().ToListAsync());
        var reference = new ReviewGitMergeRequest(f.Task.Id, 5, "read") { IncludePatch = false };
        var review = await Invoke<GitMergeReview>(reviewer, GitMergeCapabilities.Review, reference, default);
        Assert.Equal(publicationId, review.PublicationId);
        Assert.Equal(Commit, review.CandidateCommitSha);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Patch))), review.PatchDigest);
        var page = await Invoke<GitMergeReview>(reviewer, GitMergeCapabilities.Review, reference with
        { DiffRead = new(review.PublicationId, Commit, review.TargetCommitSha, review.PatchDigest!, 0, Patch.Length) }, default);
        Assert.Equal(Patch, page.DiffPage!.Text);
    }

    private sealed class PublishingAgent : CSweetAgentBase
    {
        public override string AgentId => "publisher";
        public override string Version => "1.0.0";
        public GitWorkspacePublication? Publication { get; private set; }
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken token) =>
            Publication = await context.Platform.Git.PublishAsync(envelope.Data.Deserialize<PublishGitWorkspaceRequest>(JsonSerializerOptions.Web)!, token);
    }

    public class PublishedGitHost : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(ITrustedGitHostClient.PublishAsync)
                ? Task.FromResult(new TrustedWorkspacePublication("InternalGit", "BranchOnly", "work/fixture", Commit, null, ["probe.js"], Patch))
                : throw new NotSupportedException(method?.Name);
    }

    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE")))
                Skip = "Set CSWEET_COMPUTE_TEST_DATABASE to a loopback PostgreSQL test server.";
        }
    }
}
