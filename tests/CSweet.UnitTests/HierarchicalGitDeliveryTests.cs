using CSweet.Contracts.SourceControl;
using CSweet.Infrastructure.WorkManagement;
using CSweet.TrustedServices;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed class HierarchicalGitDeliveryTests : IDisposable
{
    [Theory]
    [InlineData("inspect")]
    [InlineData("ensure")]
    public async Task Review_inspection_waits_for_a_checkout_and_honors_cancellation(string operation)
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        const string source = "csweet/task/review";
        await Ensure(source, "main");
        var request = Operation(source, "main", operation, "review-refs");
        var expected = await store.DeliveryBranchAsync(request);
        Task<DeliveryBranchResult> read;
        using (File.Open(Path.Combine(root, org.ToString("N"), repository.ToString("N") + ".git.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            using var cancel = new CancellationTokenSource();
            var interrupted = store.DeliveryBranchAsync(request, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);
            read = store.DeliveryBranchAsync(request);
            await Task.Delay(TimeSpan.FromSeconds(3.3));
            Assert.False(read.IsCompleted);
        }
        Assert.Equal(expected, await read);
    }

    [Fact]
    public async Task History_follows_blame_to_the_exact_ancestor_and_denies_other_branches()
    {
        const string story = "csweet/story/provenance", path = "my [file].txt";
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure(story, "main");
        var basis = await Head(story);
        var first = await Publish("csweet/task/first", story, path, "first\nold\n");
        await Promote("csweet/task/first", story, "one");
        var second = await Publish("csweet/task/second", story, path, "first\nnew\n");
        var sibling = await Publish("csweet/task/private", story, path, "unrelated\n");
        var assigned = Assert.IsType<string>(second.CommitSha);
        var request = new GitHistoryReadRequest(org, repository, assigned, assigned, "main");
        async Task<GitProvenance> Read(GitProvenanceQuery query) =>
            Assert.IsType<GitProvenance>((await store.ReadHistoryAsync(request with { Query = query })).Details);
        var blame = await Read(new("blame", path, 1, 100, null, 0));
        Assert.Collection(blame.Lines,
            line => { Assert.Equal(first.CommitSha, line.CommitSha); Assert.Equal("first", line.Text); },
            line => { Assert.Equal(second.CommitSha, line.CommitSha); Assert.Equal("new", line.Text); });
        var original = await Read(new("show", path, 1, 20, blame.Lines[0].CommitSha, 0));
        Assert.Equal("Task implementation", original.Message);
        Assert.Contains("+old", original.Patch);
        Assert.Equal([basis], original.Parents);
        var current = await Read(new("show", null, 1, 20, null, 0));
        Assert.Contains("-old", current.Patch);
        Assert.Contains("+new", current.Patch);
        var merge = await Read(new("show", null, 1, 20, current.Parents.Single(), 0));
        Assert.Equal(2, merge.Parents.Count);
        Assert.Contains("+old", merge.Patch);
        Assert.Empty((await Read(new("show", null, 1, 20, basis, 0))).Parents);
        foreach (var sha in new[] { sibling.CommitSha, new string('f', 40) })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(new("show", null, 1, 20, sha, 0)));
        foreach (var value in new[] { "../escape", "/abs", ".git/config", ":(glob)*", "a\\b" })
            await Assert.ThrowsAsync<ArgumentException>(() => Read(new("blame", value, 1, 2, null, 0)));
        await Assert.ThrowsAsync<ArgumentException>(() => Read(new("show", null, 1, 20, "HEAD", 0)));
        await Assert.ThrowsAsync<ArgumentException>(() => Read(new("blame", path, 1, 101, null, 0)));
        Assert.Equal(second.CommitSha, await Head("csweet/task/second"));
    }

    [Fact]
    public async Task History_show_pages_large_patches_without_splitting_unicode_or_accepting_out_of_range_offsets()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        var published = await Publish("csweet/task/pages", "main", "data.txt", string.Concat(Enumerable.Repeat("text🪴", 3000)) + "\n");
        var assigned = Assert.IsType<string>(published.CommitSha);
        var request = new GitHistoryReadRequest(org, repository, assigned, assigned, "main");
        async Task<GitProvenance> Page(int offset) => (await store.ReadHistoryAsync(request with
            { Query = new("show", "data.txt", 1, 20, null, offset) })).Details!;
        var first = await Page(0);
        Assert.InRange(first.Patch!.Length, 11999, 12000);
        var second = await Page(first.NextOffset!.Value);
        Assert.Null(second.NextOffset);
        Assert.EndsWith("+" + string.Concat(Enumerable.Repeat("text🪴", 3000)) + "\n", first.Patch + second.Patch);
        await Assert.ThrowsAsync<ArgumentException>(() => Page(4000000));
    }

    [Fact]
    public async Task CorrectiveReportAndReviewOpenTheSameMergeWithoutPromotingIt()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        const string source = "csweet/release/repaired";
        await Ensure(source, "main");
        await Publish("csweet/task/change", source, "change.txt", "updated");
        await Promote("csweet/task/change", source, "prepare");
        var refs = await store.DeliveryBranchAsync(Operation(source, "main", "inspect", "read"));
        var id = Guid.NewGuid();
        var key = WorkDeliveryService.CandidateKey(id, refs.SourceCommitSha, refs.TargetCommitSha);
        var request = Operation(source, "main", "candidate", key) with
            { ExpectedSourceSha = refs.SourceCommitSha, ExpectedTargetSha = refs.TargetCommitSha };
        var prepared = await store.DeliveryBranchAsync(request);
        var commit = Assert.IsType<string>(prepared.CandidateCommitSha);
        Assert.NotEqual(refs.SourceCommitSha, commit);
        var branch = WorkDeliveryService.CandidateBranch(id, new(repository, source, "main", refs.SourceCommitSha, refs.TargetCommitSha, commit));
        var report = await store.PrepareAsync(new(org, repository, Guid.NewGuid(), "main", branch, commit, "report"), artifacts);
        Assert.Equal(commit, report.BaseCommitSha);
        Assert.Equal(commit, (await store.DeliveryBranchAsync(request)).CandidateCommitSha);
        Assert.Equal("updated", await Content(branch, "change.txt"));
        Assert.Equal(refs.TargetCommitSha, await Head("main"));
        Assert.Equal(refs.SourceCommitSha, await Head(source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapProtectsOnlyItsNewBranchAndRetainsAnyExistingBaselineProtection(bool baseAlreadyManaged)
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Publish("seed", "main", "seed.txt", "seed");
        if (baseAlreadyManaged) await Ensure("release-existing", "main");
        var baseline = await Head("main");
        await store.DeliveryBranchAsync(Operation("isolated", "main", "bootstrap", "isolated-base"));
        await Ensure("isolated", "isolated");
        Assert.Equal(baseline, await Head("isolated"));
        var writeBase = new InternalGitRepositoryRequest(org, repository, "update-ref", Ref: "refs/heads/main", TargetSha: baseline, ExpectedSha: baseline);
        if (baseAlreadyManaged)
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ExecuteAsync(writeBase));
        else await store.ExecuteAsync(writeBase);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ExecuteAsync(new(org, repository,
            "update-ref", Ref: "refs/heads/isolated", TargetSha: baseline, ExpectedSha: baseline)));
        await Publish("implementation", "isolated", "delivered.txt", "reviewed work");
        await Promote("implementation", "isolated", "integrate");
        var integrated = await Head("isolated");
        await store.DeliveryBranchAsync(Operation("isolated", "main", "bootstrap", "isolated-base"));
        Assert.Equal(integrated, await Head("isolated")); Assert.Equal(baseline, await Head("main"));
    }

    [Fact]
    public async Task SuccessorIncrementInheritsAcceptedScaffoldWhileDefaultBranchStaysUnpromoted()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        var integration = "csweet/integration/" + Guid.NewGuid().ToString("N");
        await Ensure(integration, "main"); var main = await Head("main");
        await Ensure("csweet/release/scaffold", integration);
        await Ensure("csweet/story/scaffold", "csweet/release/scaffold");
        await Publish("csweet/task/scaffold", "csweet/story/scaffold", "scaffold.txt", "accepted scaffold");
        await Promote("csweet/task/scaffold", "csweet/story/scaffold", "task-scaffold");
        await Promote("csweet/story/scaffold", "csweet/release/scaffold", "story-scaffold");
        await Promote("csweet/release/scaffold", integration, "increment-scaffold");
        // Host provisioning on reconnect must keep the accepted integration head.
        var accepted = await Head(integration); await Ensure(integration, "main"); Assert.Equal(accepted, await Head(integration));
        await Ensure("csweet/release/gameplay", integration);
        await Ensure("csweet/story/gameplay", "csweet/release/gameplay");
        Assert.Equal("accepted scaffold", await Content("csweet/story/gameplay", "scaffold.txt"));
        await Publish("csweet/task/gameplay", "csweet/story/gameplay", "gameplay.txt", "next increment");
        await Promote("csweet/task/gameplay", "csweet/story/gameplay", "task-gameplay");
        await Promote("csweet/story/gameplay", "csweet/release/gameplay", "story-gameplay");
        await Promote("csweet/release/gameplay", integration, "increment-gameplay");
        Assert.Equal("accepted scaffold", await Content(integration, "scaffold.txt"));
        Assert.Equal("next increment", await Content(integration, "gameplay.txt"));
        Assert.Equal(main, await Head("main"));
    }

    private readonly string root = Path.Combine(Path.GetTempPath(), "csweet-hierarchical-git", Guid.NewGuid().ToString("N"));
    private readonly Guid org = Guid.NewGuid(), repository = Guid.NewGuid();
    private readonly WorkspaceArtifactValidator artifacts = new();
    private readonly InternalGitRepositoryStore store;
    public HierarchicalGitDeliveryTests()
    {
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, ".csweet-git-store"), "delivery-tests");
        store = new(Options.Create(new InternalGitStorageOptions { RepositoryRoot = root, ExpectedStoreId = "delivery-tests", TemporaryRoot = Path.Combine(root, "operations") }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshRepositoryPromotesThroughConfiguredHierarchyAndReplaysExactly(bool epicIsolation)
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure("csweet/release/initial", "main");
        Assert.Equal("chore(repo): initialize delivery repository",
            (await store.ExecuteAsync(new(org, repository, "inspect", Ref: "refs/heads/main"))).Commits[0].Subject);
        var target = epicIsolation ? "csweet/epic/one" : "csweet/release/initial";
        if (epicIsolation) await Ensure(target, "csweet/release/initial");
        await Ensure("csweet/story/one", target);
        var initial = await Head("main");
        var task = await Publish("csweet/task/one/r1", "csweet/story/one", "first.txt", "first task");
        var integrated = await Promote("csweet/task/one/r1", "csweet/story/one", "task-one");
        Assert.StartsWith("chore(delivery): create candidate ",
            (await store.ExecuteAsync(new(org, repository, "inspect", Ref: "refs/heads/csweet/story/one"))).Commits[0].Subject);
        Assert.NotEqual(task.CommitSha, integrated.CandidateCommitSha); Assert.Equal(initial, await Head("main"));
        Assert.Equal("first task", await Content("csweet/story/one", "first.txt"));
        // A QA failure is repaired through a NEW branch based on the integrated story.
        await Publish("csweet/task/one/r2", "csweet/story/one", "first.txt", "reviewed fix");
        await Promote("csweet/task/one/r2", "csweet/story/one", "task-one-fix");
        Assert.Equal("reviewed fix", await Content("csweet/story/one", "first.txt"));
        await Promote("csweet/story/one", target, "story-one");
        if (epicIsolation) await Promote(target, "csweet/release/initial", "epic-one");
        var release = await Promote("csweet/release/initial", "main", "release-one");
        Assert.Equal(release.CandidateCommitSha, await Head("main"));
        Assert.Equal("reviewed fix", await Content("main", "first.txt"));
        var replay = await store.DeliveryBranchAsync(Operation("csweet/release/initial", "main", "promote", "release-one") with
            { ExpectedSourceSha = release.SourceCommitSha, ExpectedTargetSha = release.TargetCommitSha, CandidateCommitSha = release.CandidateCommitSha });
        Assert.True(replay.Promoted); Assert.Equal(release.CandidateCommitSha, replay.CandidateCommitSha);
        var recovered = await store.DeliveryBranchAsync(Operation("csweet/release/initial", "main", "receipt", "release-one") with
            { ExpectedSourceSha = release.SourceCommitSha, ExpectedTargetSha = release.TargetCommitSha, CandidateCommitSha = release.CandidateCommitSha });
        Assert.True(recovered.Promoted); Assert.Equal(release.CandidateCommitSha, recovered.CandidateCommitSha);
    }

    [Fact]
    public async Task PreIntegrationReworkPreservesRejectedCodeAndPublishesAnIncrementalFix()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure("csweet/story/one", "main");
        var first = await Publish("csweet/task/one/r1", "csweet/story/one", "implementation.txt", "existing implementation");
        await Assert.ThrowsAsync<ArgumentException>(() => Content("csweet/story/one", "implementation.txt"));
        var workspace = Guid.NewGuid();
        var snapshot = await store.PrepareAsync(new(org, repository, workspace, "csweet/story/one",
            "csweet/task/one/r2", first.CommitSha, "rework"), artifacts);
        Assert.Equal(first.CommitSha, snapshot.BaseCommitSha);
        var input = Path.Combine(root, "rework");
        await artifacts.ExtractZipAsync(new MemoryStream(snapshot.Archive), input);
        Assert.Equal("existing implementation", await File.ReadAllTextAsync(Path.Combine(input, "implementation.txt")));
        await File.WriteAllTextAsync(Path.Combine(input, "review-fix.txt"), "addressed review finding");
        using var output = new MemoryStream(); var manifest = await artifacts.CreateZipAsync(input, output);
        await store.ApplySnapshotAsync(new(org, repository, workspace, "publish", snapshot.BaseCommitSha,
            "csweet/task/one/r2", "csweet/story/one", "rework-publish", output.ToArray(), manifest.Sha256,
            manifest.FileCount, manifest.TotalBytes, "Address review feedback"), artifacts);
        Assert.Equal("existing implementation", await Content("csweet/task/one/r2", "implementation.txt"));
        Assert.Equal("addressed review finding", await Content("csweet/task/one/r2", "review-fix.txt"));
        await Promote("csweet/task/one/r2", "csweet/story/one", "rework-integrate");
        Assert.Equal("existing implementation", await Content("csweet/story/one", "implementation.txt"));
    }

    [Fact]
    public async Task ConflictedReworkPreservesBothHistoriesAndRequiresResolutionBeforePublication()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure("csweet/story/one", "main");
        await Publish("csweet/task/base", "csweet/story/one", "shared.txt", "base\n");
        await Promote("csweet/task/base", "csweet/story/one", "base");
        var task = await Publish("csweet/task/one/r1", "csweet/story/one", "shared.txt", "task feature\n");
        var pending = Guid.NewGuid();
        var initial = await store.PrepareAsync(new(org, repository, pending, "csweet/story/one", "csweet/task/snapshot",
            null, "prepare"), artifacts);
        await Publish("csweet/task/two", "csweet/story/one", "shared.txt", "story feature\n");
        await Promote("csweet/task/two", "csweet/story/one", "two");
        var target = await Head("csweet/story/one");
        var request = Operation("csweet/task/one/r1", "csweet/story/one", "candidate", "conflicted") with
            { ExpectedSourceSha = task.CommitSha, ExpectedTargetSha = target };
        var inspection = new InternalGitPushedPublication(org, repository, Guid.NewGuid(), task.BaseSha,
            "csweet/task/one/r1", "csweet/story/one", "preview", task.CommitSha!, VerifyOnly: true);
        Assert.Equal("Verified", (await store.PublishPushedAsync(inspection)).Status);
        var preview = await store.PublishPushedAsync(inspection with { PreviewIntegration = true });
        Assert.Equal("IntegrationConflict", preview.Status);
        Assert.Contains("shared.txt", preview.DiffSummary);
        var temp = Path.Combine(root, "inspect-only");
        await artifacts.ExtractZipAsync(new MemoryStream(initial.Archive), temp);
        async Task<InternalGitSnapshotResult> InspectSnapshot()
        {
            using var bytes = new MemoryStream();
            var manifest = await artifacts.CreateZipAsync(temp, bytes);
            return await store.ApplySnapshotAsync(new(org, repository, pending, "inspect", initial.BaseCommitSha,
                "csweet/task/snapshot", "csweet/story/one", "inspect", bytes.ToArray(), manifest.Sha256,
                manifest.FileCount, manifest.TotalBytes), artifacts);
        }
        await File.WriteAllTextAsync(Path.Combine(temp, "additional.txt"), "independent");
        Assert.Equal("Modified", (await InspectSnapshot()).Status);
        await File.WriteAllTextAsync(Path.Combine(temp, "shared.txt"), "task feature\n");
        var snapshotPreview = await InspectSnapshot();
        Assert.Equal("IntegrationConflict", snapshotPreview.Status);
        Assert.Null(snapshotPreview.CommitSha);
        Assert.Contains("shared.txt", snapshotPreview.DiffSummary);
        Assert.Equal(task.CommitSha, await Head("csweet/task/one/r1"));
        Assert.Equal(target, await Head("csweet/story/one"));
        var stopped = await store.DeliveryBranchAsync(request);
        Assert.Equal("integration_conflicts", stopped.ErrorCode);
        Assert.Equal("shared.txt", Assert.Single(stopped.ConflictPaths));
        Assert.Null(stopped.CandidateCommitSha);
        var rework = await store.DeliveryBranchAsync(request with { Operation = "rework" });
        Assert.Equal(rework.ReworkCommitSha, (await store.DeliveryBranchAsync(request with { Operation = "rework" })).ReworkCommitSha);
        Assert.Null(rework.CandidateCommitSha); Assert.False(rework.Promoted);
        Assert.Equal(target, await Head("csweet/story/one"));
        Assert.Equal(task.CommitSha, await Head("csweet/task/one/r1"));
        var workspace = Guid.NewGuid();
        var snapshot = await store.PrepareAsync(new(org, repository, workspace, "csweet/story/one",
            "csweet/task/one/r2", rework.ReworkCommitSha, "rework"), artifacts);
        var directory = Path.Combine(root, "conflict-resolution");
        await artifacts.ExtractZipAsync(new MemoryStream(snapshot.Archive), directory);
        var content = await File.ReadAllTextAsync(Path.Combine(directory, "shared.txt"));
        Assert.Contains("<<<<<<<", content); Assert.Contains("task feature", content); Assert.Contains("story feature", content);
        async Task<InternalGitSnapshotResult> PublishResolved()
        {
            using var archive = new MemoryStream(); var manifest = await artifacts.CreateZipAsync(directory, archive);
            return await store.ApplySnapshotAsync(new(org, repository, workspace, "publish", snapshot.BaseCommitSha,
                "csweet/task/one/r2", "csweet/story/one", "resolved", archive.ToArray(), manifest.Sha256,
                manifest.FileCount, manifest.TotalBytes, "Resolve integration conflicts"), artifacts);
        }
        Assert.Contains("conflict marker", (await Assert.ThrowsAsync<InvalidOperationException>(PublishResolved)).Message);
        await File.WriteAllTextAsync(Path.Combine(directory, "shared.txt"), "story feature\ntask feature\n");
        await PublishResolved();
        var integrated = await Promote("csweet/task/one/r2", "csweet/story/one", "resolved");
        Assert.True(integrated.Promoted);
        Assert.Equal("story feature\ntask feature\n", await Content("csweet/story/one", "shared.txt"));
        var stale = await store.DeliveryBranchAsync(request with { Operation = "rework" });
        Assert.Null(stale.ReworkCommitSha); Assert.Contains("changed", stale.Error);
    }

    [Fact]
    public async Task BinaryConflictStopsWithoutDiscardingEitherBranch()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure("csweet/story/one", "main");
        await Publish("csweet/task/base", "csweet/story/one", "shared.bin", "\0base");
        await Promote("csweet/task/base", "csweet/story/one", "base");
        var task = await Publish("csweet/task/one", "csweet/story/one", "shared.bin", "\0task");
        await Publish("csweet/task/two", "csweet/story/one", "shared.bin", "\0story");
        await Promote("csweet/task/two", "csweet/story/one", "two");
        var target = await Head("csweet/story/one");
        var result = await store.DeliveryBranchAsync(Operation("csweet/task/one", "csweet/story/one", "rework", "binary") with
            { ExpectedSourceSha = task.CommitSha, ExpectedTargetSha = target });
        Assert.Equal("unsupported_integration_conflict", result.ErrorCode); Assert.Null(result.ReworkCommitSha);
        Assert.Equal(task.CommitSha, await Head("csweet/task/one")); Assert.Equal(target, await Head("csweet/story/one"));
    }

    [Theory]
    [InlineData("retained-source")]
    [InlineData("retained-target")]
    [InlineData("discarded")]
    [InlineData("one-side")]
    [InlineData("empty-side")]
    [InlineData("splice")]
    [InlineData("outside")]
    [InlineData("mixed")]
    [InlineData("unrelated-code")]
    [InlineData("target-advanced")]
    public async Task Preflight_checks_both_heads_and_classifies_the_actual_resolution(string scenario)
    {
        const string story = "csweet/story/one", task = "csweet/task/one/r1", replacement = "csweet/task/one/r2";
        const string path = "shared.txt";
        const string common = "common\n";
        const string extended = "additional\ncommon\nmore\n";
        var taskText = scenario is "retained-target" or "discarded" ? common :
            scenario == "empty-side" ? "common\nextra\n" : extended;
        var storyText = scenario == "one-side" ? "different\n" : taskText == common ? extended : common;
        string Record(string content) => $"before\n{content}after\n" +
            (scenario == "mixed" ? $"a\nb\nc\nd\ne\nf\ng\n{content}" : "");
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure(story, "main");
        await Publish("csweet/task/base", story, path, Record("baseline\n"));
        await Promote("csweet/task/base", story, "base");
        var source = (await Publish(task, story, path, Record(taskText))).CommitSha;
        var request = Operation(task, story, "preflight", "check") with { ExpectedSourceSha = source };
        var clean = await store.DeliveryBranchAsync(request);
        Assert.True(clean.Mergeable);
        Assert.Null(clean.CandidateCommitSha);
        Assert.False(clean.Promoted);
        var other = await Publish("csweet/task/two", story, path, Record(storyText));
        await Promote("csweet/task/two", story, "two");
        var target = await Head(story);
        var stale = await store.DeliveryBranchAsync(request with { ExpectedSourceSha = target });
        Assert.False(stale.Mergeable);
        Assert.Null(stale.ReworkCommitSha);
        var conflict = await store.DeliveryBranchAsync(request);
        Assert.Equal("integration_conflicts", conflict.ErrorCode);
        Assert.Equal(conflict.ReworkCommitSha, (await store.DeliveryBranchAsync(request)).ReworkCommitSha);
        Assert.Equal([path], conflict.ConflictPaths);
        if (scenario == "one-side")
        {
            var taskOrigin = Assert.Single(conflict.ConflictOrigins, x => x.Side == "source");
            Assert.Equal(source, taskOrigin.CommitSha);
            Assert.Equal("Task implementation", taskOrigin.Subject);
            Assert.Equal(2, taskOrigin.StartLine);
            Assert.Equal(3, taskOrigin.LineCount);
            var storyOrigin = Assert.Single(conflict.ConflictOrigins, x => x.Side == "target");
            Assert.Equal(other.CommitSha, storyOrigin.CommitSha);
            Assert.NotEqual(target, storyOrigin.CommitSha);
        }
        if (scenario == "mixed") Assert.Empty(conflict.ConflictOrigins); // identical text at two locations
        Assert.Equal(target, await Head(story));
        Assert.Equal(source, await Head(task));

        var workspace = Guid.NewGuid();
        var snapshot = await store.PrepareAsync(new(org, repository, workspace, story, replacement, conflict.ReworkCommitSha, "restore"), artifacts);
        var directory = Path.Combine(root, "rework");
        await artifacts.ExtractZipAsync(new MemoryStream(snapshot.Archive), directory);
        var resolved = Record(scenario == "retained-target" ? storyText : taskText);
        if (scenario == "outside") resolved += "new content\n";
        if (scenario == "splice") resolved = Record("common\nrewritten\nadditional\n");
        if (scenario == "mixed") resolved = resolved[..^taskText.Length] + storyText;
        if (scenario == "unrelated-code") await File.WriteAllTextAsync(Path.Combine(directory, "app.js"), "run();");
        await File.WriteAllTextAsync(Path.Combine(directory, path), resolved);
        using var archive = new MemoryStream();
        var manifest = await artifacts.CreateZipAsync(directory, archive);
        var published = await store.ApplySnapshotAsync(new(org, repository, workspace, "publish", snapshot.BaseCommitSha,
            replacement, story, "resolve", archive.ToArray(), manifest.Sha256, manifest.FileCount, manifest.TotalBytes, "Resolve"), artifacts);
        if (scenario == "target-advanced")
        {
            await Publish("csweet/task/three", story, "other.txt", "independent");
            await Promote("csweet/task/three", story, "three");
        }
        var check = await store.DeliveryBranchAsync(Operation(replacement, story, "preflight", "recheck") with
            { ExpectedSourceSha = published.CommitSha, ReworkBaseSha = conflict.ReworkCommitSha });
        Assert.True(check.Mergeable);
        if (scenario is "retained-source" or "retained-target" or "discarded" or "one-side" or "empty-side")
        {
            var comparison = Assert.IsType<DeliveryResolutionComparison>(check.Resolution);
            Assert.Equal(scenario == "retained-target" ? "target" : "source", comparison.SelectedSide);
            Assert.Equal(scenario is "retained-source" or "retained-target", comparison.RetainsBothAlternatives);
            Assert.Equal(1, comparison.HunkCount);
            Assert.Equal([path], comparison.Paths);
        }
        else Assert.Null(check.Resolution);
        Assert.Null(check.CandidateCommitSha);
        Assert.False(check.Promoted);
        Assert.Equal(check.TargetCommitSha, await Head(story));
    }

    [Fact]
    public async Task ConcurrentTargetChangeRejectsStaleCandidateAndAuthorBypassesAreDenied()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main"));
        await Ensure("csweet/release/initial", "main"); await Ensure("csweet/story/one", "csweet/release/initial");
        await Publish("csweet/task/one", "csweet/story/one", "one.txt", "one");
        await Publish("csweet/task/two", "csweet/story/one", "two.txt", "two");
        var refs = await store.DeliveryBranchAsync(Operation("csweet/task/one", "csweet/story/one", "inspect", "read"));
        var candidate = await store.DeliveryBranchAsync(Operation("csweet/task/one", "csweet/story/one", "candidate", "stale") with
            { ExpectedSourceSha = refs.SourceCommitSha, ExpectedTargetSha = refs.TargetCommitSha });
        await Promote("csweet/task/two", "csweet/story/one", "two");
        var stopped = await store.DeliveryBranchAsync(Operation("csweet/task/one", "csweet/story/one", "promote", "stale") with
            { ExpectedSourceSha = refs.SourceCommitSha, ExpectedTargetSha = refs.TargetCommitSha, CandidateCommitSha = candidate.CandidateCommitSha });
        Assert.False(stopped.Promoted); Assert.Contains("changed", stopped.Error);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Publish("csweet/story/one", "main", "bypass.txt", "bypass"));
        var current = await Head("csweet/story/one");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ExecuteAsync(new(org, repository, "update-ref", Ref: "refs/heads/csweet/story/one", TargetSha: current, ExpectedSha: current)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ExecuteAsync(new(org, repository, "delete-ref", Ref: "refs/heads/csweet/story/one", ExpectedSha: current)));
    }

    [Fact]
    public async Task MultipleStoriesShareOneReleaseWithoutPromotingTasksToMain()
    {
        await store.ExecuteAsync(new(org, repository, "create", "main")); await Ensure("csweet/release/shared", "main");
        var initial = await Head("main");
        foreach (var name in new[] { "one", "two" })
        {
            await Ensure("csweet/story/" + name, "csweet/release/shared");
            await Publish("csweet/task/" + name, "csweet/story/" + name, name + ".txt", name);
            await Promote("csweet/task/" + name, "csweet/story/" + name, "task-" + name);
            await Promote("csweet/story/" + name, "csweet/release/shared", "story-" + name);
            Assert.Equal(initial, await Head("main"));
        }
        await Promote("csweet/release/shared", "main", "release");
        Assert.Equal("one", await Content("main", "one.txt")); Assert.Equal("two", await Content("main", "two.txt"));
    }

    private DeliveryBranchOperation Operation(string source, string target, string operation, string key) => new(org, repository, "InternalGit", null, "", "", operation, source, target, key);
    private Task<DeliveryBranchResult> Ensure(string source, string target) => store.DeliveryBranchAsync(Operation(source, target, "ensure", "ensure:" + source));
    private async Task<DeliveryBranchResult> Promote(string source, string target, string key)
    {
        var refs = await store.DeliveryBranchAsync(Operation(source, target, "inspect", key));
        var request = Operation(source, target, "candidate", key) with { ExpectedSourceSha = refs.SourceCommitSha, ExpectedTargetSha = refs.TargetCommitSha };
        var candidate = await store.DeliveryBranchAsync(request); Assert.NotNull(candidate.CandidateCommitSha);
        var result = await store.DeliveryBranchAsync(request with { Operation = "promote", CandidateCommitSha = candidate.CandidateCommitSha });
        Assert.True(result.Promoted, result.Error); return result;
    }
    private async Task<InternalGitSnapshotResult> Publish(string branch, string target, string file, string content)
    {
        var workspace = Guid.NewGuid();
        var snapshot = await store.PrepareAsync(new(org, repository, workspace, target, branch, null, "prepare"), artifacts);
        var input = Path.Combine(root, Guid.NewGuid().ToString("N"));
        await artifacts.ExtractZipAsync(new MemoryStream(snapshot.Archive), input);
        await File.WriteAllTextAsync(Path.Combine(input, file), content);
        using var output = new MemoryStream(); var manifest = await artifacts.CreateZipAsync(input, output);
        return await store.ApplySnapshotAsync(new(org, repository, workspace, "publish", snapshot.BaseCommitSha, branch, target,
            "publish", output.ToArray(), manifest.Sha256, manifest.FileCount, manifest.TotalBytes, "Task implementation"), artifacts);
    }
    private async Task<string> Head(string branch) => (await store.ExecuteAsync(new(org, repository, "inspect"))).Refs.Single(x => x.Name == "refs/heads/" + branch).Sha;
    private async Task<string?> Content(string branch, string path) => (await store.ExecuteAsync(new(org, repository, "inspect", Ref: "refs/heads/" + branch, Path: path))).Content;
    public void Dispose()
    {
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, true);
    }
}
