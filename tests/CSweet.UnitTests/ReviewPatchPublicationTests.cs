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
using CSweet.TrustedServices;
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

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("locked")]
    [InlineData("lost-response")]
    [InlineData("after-confirmation")]
    public Task P4_restart_reconciles_a_publication_without_repeating_an_unknown_effect(string fault) =>
        PublishAndReview(null, fault);

    private static async Task PublishAndReview(DbContextOptions<CSweetDbContext>? options, string mode = "normal")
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
        f.Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = author, Action = GitWorkspaceCapabilities.Cleanup,
            ScopeKind = GrantScopeKind.WorkItem, ScopeId = f.Task.Id });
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
        var fault = (PublishedGitHost)git;
        var contention = new WorkspaceOperationException(new("workspace.repository_busy", "Locked", "Wait", "probe"), 409);
        async Task<T> Invoke<T>(Guid actor, string capability, object input, CancellationToken token)
        {
            f.Db.ChangeTracker.Clear();
            var handler = new GitWorkspaceCapabilityHandler(f.Db, git, new ScopedActionAuthorizationService(f.Db), null!, WorkspaceSyncTestOptions.Value);
            var session = new AgentSession("test", "agent", actor.ToString(), f.Org.ToString(), "runtime", "tick",
                new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { capability }, 1));
            var call = new RequestCapability { RequestId = "test", Capability = capability, Payload = JsonPayload.From(input, JsonSerializerOptions.Web) };
            await foreach (var reply in handler.HandleAsync(session, call, token))
            {
                if (!reply.Succeeded) throw new InvalidOperationException(reply.Error);
                return reply.Payload.ToElement().Deserialize<T>(JsonSerializerOptions.Web)!;
            }
            throw new InvalidOperationException("Missing capability response.");
        }

        var request = new PublishGitWorkspaceRequest(workspace.Id, 5, "checkpoint", "Review", "Verified", "same-delivery",
            [new("node probe.js", true, 0)]) { PushedCommitSha = Commit };
        Task<GitWorkspacePublication> Send(CancellationToken ct = default) =>
            Invoke<GitWorkspacePublication>(author, GitWorkspaceCapabilities.Publish, request, ct);
        if (mode == "lost-response")
        {
            fault.PublishFailure = new IOException("provider disconnected");
            await Assert.ThrowsAsync<IOException>(() => Send());
            fault.PublishFailure = null;
            Assert.Contains("unconfirmed", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send())).Message);
            Assert.Equal(1, fault.PublishCalls);
            Assert.Empty(await f.Db.SourceControlPublications.ToListAsync());
            Assert.Equal(1, await CSweet.Infrastructure.SourceControl.WorkspacePublicationJournal.Unconfirmed(f.Db, f.Org, f.Task.Id).CountAsync());
            return;
        }
        if (mode == "locked")
        {
            fault.PublishFailure = contention;
            Assert.Contains("workspace.repository_busy", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send())).Message);
            fault.PublishFailure = null;
            Assert.Equal("intent", (await f.Db.DurableMutationReceipts.SingleAsync()).MutationKey);
        }
        if (mode == "after-confirmation")
        {
            using var interruption = new CancellationTokenSource();
            fault.AfterSend = interruption.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(interruption.Token));
            fault.AfterSend = null;
            Assert.Empty(await f.Db.SourceControlPublications.AsNoTracking().ToListAsync());
            Assert.Equal(3, await f.Db.DurableMutationReceipts.CountAsync());
        }
        Guid? publicationId = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            fault.CleanupFailure = attempt == 0 ? contention : new IOException("Removal failed");
            var runtime = new AgentTestRuntime().RegisterCapability<PublishGitWorkspaceRequest, GitWorkspacePublication>(
                GitWorkspaceCapabilities.Publish, (input, token) => Invoke<GitWorkspacePublication>(author, GitWorkspaceCapabilities.Publish, input, token));
            runtime.RegisterCapability<CleanupGitWorkspaceRequest, GitWorkspaceCleanupResult>(
                GitWorkspaceCapabilities.Cleanup, (input, token) => Invoke<GitWorkspaceCleanupResult>(author, GitWorkspaceCapabilities.Cleanup, input, token));
            var agent = new PublishingAgent();
            var host = new AgentTestHost(agent, runtime, businessId: f.Org.ToString(), installationId: author.ToString());
            var result = await host.DeliverEventAsync("publish-checkpoint", request);
            Assert.True(result.Succeeded, result.Error);
            publicationId ??= agent.Publication!.PublicationId;
            Assert.Equal(publicationId, agent.Publication!.PublicationId);
            Assert.False(agent.Cleanup!.Removed);
            Assert.NotNull(agent.Cleanup.RetainUntil);
            var retained = await f.Db.SourceControlWorkspaces.AsNoTracking().SingleAsync(w => w.Id == workspace.Id);
            Assert.Equal(SourceControlWorkspaceStatus.Published, retained.Status);
            Assert.Equal(Commit, retained.BaseCommitSha);
            Assert.Contains("Cleanup deferred", retained.LastError);
        }
        var repeated = await Invoke<GitWorkspacePublication>(author, GitWorkspaceCapabilities.Publish,
            request with { IdempotencyKey = "replacement-worker" }, default);
        Assert.Equal(publicationId, repeated.PublicationId);
        Assert.Contains("input changed", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Invoke<GitWorkspacePublication>(author, GitWorkspaceCapabilities.Publish, request with { CommitMessage = "other" }, default))).Message);
        Assert.Equal(mode == "locked" ? 2 : 1, fault.PublishCalls);
        Assert.Single(fault.Keys.Distinct());
        Assert.Equal(3, await f.Db.DurableMutationReceipts.CountAsync());
        Assert.Single(await f.Db.SourceControlPublications.AsNoTracking().ToListAsync());
        fault.CleanupFailure = new WorkspaceOperationException(new("workspace.access_denied", "Denied", "Check assignment", "probe"), 403);
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Invoke<GitWorkspaceCleanupResult>(author, GitWorkspaceCapabilities.Cleanup,
                new CleanupGitWorkspaceRequest(workspace.Id, 5), default));
        Assert.Contains("workspace.access_denied", denied.Message);
        fault.CleanupFailure = contention;
        var required = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Invoke<GitWorkspaceCleanupResult>(author, GitWorkspaceCapabilities.Cleanup,
                new CleanupGitWorkspaceRequest(workspace.Id, 5, false), default));
        Assert.Contains("workspace.repository_busy", required.Message);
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
        public GitWorkspaceCleanupResult? Cleanup { get; private set; }
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken token)
        {
            var request = envelope.Data.Deserialize<PublishGitWorkspaceRequest>(JsonSerializerOptions.Web)!;
            Publication = await context.Platform.Git.PublishAsync(request, token);
            Cleanup = await context.Platform.Git.CleanupAsync(new(request.WorkspaceId, request.AssignmentRevision), token);
        }
    }

    public class PublishedGitHost : DispatchProxy
    {
        public Exception? CleanupFailure { get; set; }
        public Exception? PublishFailure { get; set; }
        public Action? AfterSend { get; set; }
        public List<string> Keys { get; } = [];
        public int PublishCalls => Keys.Count;
        private Task<TrustedWorkspacePublication> Send(TrustedWorkspacePublishRequest request)
        {
            Keys.Add(request.Workspace.IdempotencyKey);
            if (PublishFailure != null) throw PublishFailure;
            AfterSend?.Invoke();
            return Task.FromResult(new TrustedWorkspacePublication("InternalGit", "BranchOnly", "work/fixture", Commit, null, ["probe.js"], Patch));
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name switch
            {
                nameof(ITrustedGitHostClient.PublishAsync) => Send((TrustedWorkspacePublishRequest)args![0]!),
                nameof(ITrustedGitHostClient.CleanupAsync) => throw CleanupFailure!,
                _ => throw new NotSupportedException(method?.Name)
            };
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
