using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("immediate")]
    [InlineData("queued-conflict")]
    [InlineData("queued-clean")]
    [InlineData("late-conflict")]
    [InlineData("unchanged")]
    [InlineData("inconclusive-inspect")]
    [InlineData("minimal")]
    [InlineData("focused")]
    [InlineData("missing-validation")]
    [InlineData("restricted")]
    public Task Parallel_publications_check_the_current_Story_before_review_and_return_only_the_conflicting_author(string scenario)
        => RunPublicationsAsync(scenario);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("legacy")]
    [InlineData("changed-assignment")]
    [InlineData("malformed")]
    [InlineData("exhausted")]
    public Task Review_response_recovery_preserves_the_checked_publication_and_retry_limit(string scenario)
        => RunPublicationsAsync("response", scenario);

    private async Task RunPublicationsAsync(string scenario, string? responseCase = null, string? direction = null)
    {
        var model = direction != null ? new FirstSprintModel(false) : new FirstSprintModel(true) {
            SplitDelivery = true, SetupTitle = "Clean-Checkout PixiJS Breakout Core Slice",
            StoryCriteria = ["Boot the canvas from a clean checkout.", "Reverse the ball velocity at the wall."], Outcome = "Show one rally on the canvas." };
        await using var platform = new FreshTeamSprintPlatform(secondEngineer: direction == null,
            useSoftwareDeveloper: scenario == "substitute") { IntegrateTasks = true };
        platform.Git.CommitHashLength = 40;
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var db = platform.Db;
        var authors = platform.Engineers;
        var target = new string('a', 40);
        var queuedConflict = scenario is "queued-conflict" or "minimal" or "focused" or "missing-validation" or "restricted";
        string? story = null;
        async Task<Guid> HistoryGrant(WorkExecutionAssignment assignment, Guid installation)
        {
            Assert.Equal(installation, assignment.AgentInstallationId);
            return Assert.Single(await db.ScopedActionGrants.AsNoTracking().Where(g => g.SubjectId == installation &&
                g.ScopeId == assignment.TaskItemId && g.Action == GitWorkspaceCapabilities.History && g.RevokedAt == null)
                .Select(g => g.Id).ToListAsync());
        }

        async Task<(WorkExecutionAssignment Assignment, AgentWorkResult Result, ClaimedAgentWork Lease)> Publish(int author, char revision)
        {
            var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(authors[author]));
            var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            var historyGrant = await HistoryGrant(assignment, authors[author].AgentInstallationId);
            var task = await db.CoreWorkTasks.SingleAsync(t => t.Id == assignment.TaskItemId);
            var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!, JsonSerializerOptions.Web)!;
            var branch = $"csweet/task/{task.Id:N}/r{assignment.AssignmentRevision}";
            story ??= delivery.BaseBranch!;
            Assert.Equal(story, delivery.BaseBranch);
            if (revision == 'b') platform.Git.SetHead(platform.Repository, story, target);
            var sha = new string(revision, 40);
            var workspace = await db.SourceControlWorkspaces.SingleOrDefaultAsync(w =>
                w.WorkItemId == task.Id && w.AssignmentRevision == assignment.AssignmentRevision);
            if (workspace is null)
            {
                Assert.Equal(direction != null && revision == 'd' ? 2 : 1, assignment.AssignmentRevision);
                workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), WorkItemId = task.Id, TeamId = platform.Team,
                    OrganizationId = platform.Organization, AgentInstallationId = authors[author].AgentInstallationId,
                    RepositoryId = platform.Repository, AssignmentRevision = assignment.AssignmentRevision,
                    BranchName = branch, IntegrationTargetBranch = story, WorkspaceKey = branch };
                db.Add(workspace);
            }
            else
            {
                var conflict = Assert.Single(assignment.PriorOutcomes!, o => o.OutcomeCode == "integration_conflicts");
                Assert.Equal(workspace.BaseCommitSha, conflict.Output.GetProperty("reworkCommitSha").GetString());
                Assert.Equal(authors[author].AgentInstallationId, workspace.AgentInstallationId);
            }
            workspace.Status = SourceControlWorkspaceStatus.Published;
            db.SourceControlPublications.Add(new() { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                WorkspaceId = workspace.Id, RepositoryId = platform.Repository, CommitSha = sha, TicketBranch = branch,
                ChangedFilesJson = revision == 'c' ? """["game.js","stable.js","old.js"]""" : """["game.js","stable.js"]""",
                ReviewPatch = $"diff --git a/game.js b/game.js\n@@ -0,0 +1 @@\n+export const revision = '{revision}';\n" +
                    "diff --git a/stable.js b/stable.js\n@@ -0,0 +1 @@\n+export const enabled = true;\n" +
                    (revision == 'c' ? "diff --git a/old.js b/old.js\n@@ -0,0 +1 @@\n+export const old = true;\n" : ""),
                ValidationResultsJson = scenario == "missing-validation" ? "[]" :
                    JsonSerializer.Serialize(new[] { new GitValidationResult("test", true, 0) }, JsonSerializerOptions.Web),
                TargetBranch = story, CreatedAt = DateTimeOffset.UtcNow });
            platform.Git.SetHead(platform.Repository, branch, sha);
            if (scenario == "immediate" && revision == 'c') platform.Git.ConflictingBranch = branch;
            await db.SaveChangesAsync();
            var result = await new AgentTestHost(new BranchWorker(sha), new AgentTestRuntime())
                .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            await platform.ReportExecutionAsync(lease, result);
            Assert.NotNull((await db.ScopedActionGrants.AsNoTracking().SingleAsync(g => g.Id == historyGrant)).RevokedAt);
            return (assignment, result, lease);
        }

        var first = await Publish(0, 'b');
        if (direction != null)
        {
            await VerifyDirectedCorrectionAsync(platform, team, first.Assignment, target, direction,
                async () => (await Publish(0, 'd')).Assignment);
            return;
        }
        if (responseCase != null)
        {
            await CheckResponseRecoveryAsync(platform, team, first.Assignment, target, responseCase);
            return;
        }
        var second = await Publish(1, 'c');
        Assert.NotEqual(first.Assignment.TaskItemId, second.Assignment.TaskItemId);
        var peer = Assert.Single(second.Assignment.Evidence, e => e.Kind == "work.change-scope.v1");
        var related = JsonSerializer.Deserialize<JsonElement>(peer.Value);
        Assert.Contains(related.EnumerateArray(), row => row.GetProperty("identifier").GetString() == first.Assignment.Identifier);
        Assert.Equal(2, platform.Git.PreflightChecks);
        // Replay the original callback and inbox completion with a fresh host over retained state.
        await team.StartHostsAsync();
        db.ChangeTracker.Clear();
        var replay = await new AgentTestHost(new BranchWorker(new string('c', 40)), new AgentTestRuntime())
            .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, second.Assignment);
        Assert.Equal(second.Result.Value!.Value.GetRawText(), replay.Value!.Value.GetRawText());
        await platform.ReportExecutionAsync(second.Lease, replay);
        Assert.Equal(2, platform.Git.PreflightChecks);
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var reviewed = review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(first.Assignment.TaskItemId, reviewed.TaskItemId);
        var reviewGrant = await HistoryGrant(reviewed, platform.Victor.AgentInstallationId);
        if (queuedConflict)
        {
            platform.Git.ConflictingBranch = $"csweet/task/{second.Assignment.TaskItemId:N}/r1";
            platform.Git.Origins = [new("shared.txt", 1, "target", 5, 2, new string('b', 40), "Preserve the first requirement"),
                new("shared.txt", 1, "source", 4, 1, new string('c', 40), "Handle the second requirement")];
            if (scenario is "minimal" or "focused" or "missing-validation")
                platform.Git.Resolution = new("source", scenario != "focused", 1, ["shared.txt"]);
            if (scenario == "restricted")
            {
                var installation = authors[1].AgentInstallationId;
                foreach (var grant in await db.ScopedActionGrants.Where(g => g.SubjectId == installation &&
                    g.Action == CSweet.Contracts.WorkManagement.WorkItemActions.Read &&
                    g.ScopeKind != CSweet.Domain.Security.GrantScopeKind.WorkItem).ToListAsync())
                    grant.RevokedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
            }
        }
        var sameTarget = scenario is "unchanged" or "inconclusive-inspect";
        if (scenario == "inconclusive-inspect")
        {
            platform.Git.AmbiguousInspectionBranch = $"csweet/task/{second.Assignment.TaskItemId:N}/r1";
            platform.Git.ConflictingBranch = platform.Git.AmbiguousInspectionBranch;
        }
        var verdict = await new AgentTestHost(new BranchWorker(null, target, sameTarget), new AgentTestRuntime())
            .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, reviewed);
        await platform.ReportExecutionAsync(review, verdict);
        Assert.NotNull((await db.ScopedActionGrants.AsNoTracking().SingleAsync(g => g.Id == reviewGrant)).RevokedAt);
        if (!sameTarget)
            Assert.Single(await db.WorkTaskIntegrationReceipts.Where(r => r.WorkItemId == reviewed.TaskItemId && r.Status == "Completed").ToListAsync());
        var repair = scenario is "immediate" or "inconclusive-inspect" || queuedConflict;
        Assert.Equal(queuedConflict || scenario is "queued-clean" or "late-conflict" or "inconclusive-inspect" ? 3 : 2, platform.Git.PreflightChecks);
        if (repair)
        {
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            if (scenario == "restricted")
            {
                Assert.Null(await platform.ClaimAsync(authors[1]));
                Assert.Empty(await db.WorkTaskIntegrationReceipts.Where(r => r.WorkItemId == second.Assignment.TaskItemId).ToListAsync());
                Assert.Single(await db.WorkItemComments.Where(c => c.WorkItemId == second.Assignment.TaskItemId &&
                    c.AuthorDisplayName == "C-Sweet integration").ToListAsync());
                return;
            }
            var returned = await Publish(1, 'd');
            Assert.Equal(second.Assignment.TaskItemId, returned.Assignment.TaskItemId);
            Assert.Equal(2, returned.Assignment.AssignmentRevision);
            Assert.Equal(1, returned.Assignment.Traversal);
            var note = Assert.Single(await db.WorkItemComments.Where(c => c.WorkItemId == returned.Assignment.TaskItemId &&
                c.AuthorDisplayName == "C-Sweet integration").ToListAsync());
            Assert.Contains("before technical review", note.Body);
            if (queuedConflict)
            {
                Assert.Contains(first.Assignment.Identifier, note.Body);
                Assert.Contains("Preserve the first requirement", note.Body);
                var context = Assert.Single(returned.Assignment.Evidence, e => e.Name.StartsWith("Git blame"));
                Assert.Equal(WorkInputRequest.EvidenceKind, context.Kind);
                var payload = JsonSerializer.Deserialize<JsonElement>(context.Value);
                Assert.Equal(2, payload.GetProperty("origins").GetArrayLength());
                Assert.Contains(payload.GetProperty("tickets").EnumerateArray(),
                    t => t.GetProperty("id").GetGuid() == first.Assignment.TaskItemId && t.GetProperty("title").GetString()!.Length > 0);
            }
            var cancelled = await db.WorkStageExecutions.Include(s => s.Attempts).SingleAsync(s =>
                s.ItemExecution!.WorkItemId == returned.Assignment.TaskItemId && s.StageKey == "technical-review" && s.Traversal == 0);
            Assert.Equal(WorkStageExecutionStatus.Cancelled, cancelled.Status);
            Assert.Empty(cancelled.Attempts);
        }
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var next = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(second.Assignment.TaskItemId, next.TaskItemId);
        Assert.Equal(repair ? 2 : 1, next.AssignmentRevision);
        if (repair)
        {
            var scope = Assert.Single(next.Evidence, e => e.Name == "Conflict resolution scope");
            var details = JsonSerializer.Deserialize<JsonElement>(scope.Value).GetProperty("resolution");
            Assert.Equal(scenario is "minimal" or "focused" ? scenario : "full", details.GetProperty("level").GetString());
            if (queuedConflict) Assert.Contains(next.Evidence, e => e.Name.StartsWith("Git blame") && e.Value.Contains(first.Assignment.Identifier));
        }
        Assert.Empty(await db.WorkTaskIntegrationReceipts.Where(r => r.WorkItemId == next.TaskItemId).ToListAsync());
        if (scenario == "late-conflict")
        {
            var current = await db.WorkTaskIntegrationReceipts.SingleAsync(r => r.WorkItemId == reviewed.TaskItemId);
            platform.Git.IntegrationConflictOnce = true;
            var approved = await new AgentTestHost(new BranchWorker(null, current.CandidateCommitSha), new AgentTestRuntime())
                .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, next);
            await platform.ReportExecutionAsync(lease, approved);
            await team.StartHostsAsync();
            db.ChangeTracker.Clear();
            var replacement = await Publish(1, 'd');
            Assert.Equal(next.TaskItemId, replacement.Assignment.TaskItemId);
            var fresh = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var retry = fresh.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(2, retry.AssignmentRevision);
            var delta = Assert.Single(retry.Evidence, e => e.Kind == ReviewVerification.HistoryKind && e.Name == "Technical review changes");
            var changes = JsonSerializer.Deserialize<JsonElement>(delta.Value);
            Assert.Equal(new string('c', 40), changes.GetProperty("priorSource").GetString());
            Assert.Equal(new string('d', 40), changes.GetProperty("source").GetString());
            Assert.Equal(current.CandidateCommitSha, changes.GetProperty("target").GetString());
            Assert.Equal("a/game.js b/game.js", Assert.Single(changes.GetProperty("changedPatchEntries").EnumerateArray()).GetString());
            Assert.Equal("a/old.js b/old.js", Assert.Single(changes.GetProperty("absentFromCurrentPatch").EnumerateArray()).GetString());
            Assert.Equal(1, changes.GetProperty("identicalPatchEntries").GetInt32());
            Assert.Empty(await db.WorkTaskIntegrationReceipts.Where(r => r.WorkItemId == next.TaskItemId).ToListAsync());
            var publication = await db.SourceControlPublications.SingleAsync(p => p.Id == changes.GetProperty("publicationId").GetGuid());
            var decision = await team.ReviewReplacementAsync(retry, publication, current.CandidateCommitSha!);
            await platform.ReportExecutionAsync(fresh, decision);
            await platform.ReportExecutionAsync(fresh, decision);
            var integrated = await db.WorkTaskIntegrationReceipts.SingleAsync(r => r.WorkItemId == next.TaskItemId && r.Status == "Completed");
            Assert.Equal(publication.CommitSha, integrated.SourceCommitSha);
            Assert.Equal(current.CandidateCommitSha, integrated.TargetCommitSha);
            Assert.Equal(2, platform.Git.SuccessfulPromotions[platform.Repository]);
        }
        if (queuedConflict)
        {
            var current = await db.WorkTaskIntegrationReceipts.SingleAsync(r => r.WorkItemId == reviewed.TaskItemId);
            var approval = await new AgentTestHost(new BranchWorker(null, current.CandidateCommitSha), new AgentTestRuntime())
                .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, next);
            await platform.ReportExecutionAsync(lease, approval);
            await platform.ReportExecutionAsync(lease, approval);
            var integrated = await db.WorkTaskIntegrationReceipts.SingleAsync(r => r.WorkItemId == next.TaskItemId);
            Assert.Equal("Completed", integrated.Status);
            Assert.Equal(new string('d', 40), integrated.SourceCommitSha);
            Assert.Equal(current.CandidateCommitSha, integrated.TargetCommitSha);
            Assert.Equal(2, platform.Git.SuccessfulPromotions[platform.Repository]);
            var level = scenario is "minimal" or "focused" ? scenario : "full";
            Assert.Single(await db.WorkItemComments.Where(c => c.WorkItemId == next.TaskItemId &&
                c.Body.Contains("Suggested " + level + " review")).ToListAsync());
        }
        Assert.Null(await platform.ClaimAsync(authors[1]));
        Assert.Null(await platform.ClaimAsync(platform.Victor));
    }

    private static async Task CheckResponseRecoveryAsync(FreshTeamSprintPlatform platform, PlanningTeam team,
        WorkExecutionAssignment first, string target, string responseCase)
    {
        var db = platform.Db;
        var initial = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var original = initial.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(first.TaskItemId, original.TaskItemId);
        var publication = await db.SourceControlPublications.SingleAsync();
        var stage = await db.WorkStageExecutions.SingleAsync(s => s.Id == original.StageExecutionId);
        var legacy = responseCase is "legacy" or "changed-assignment";
        if (legacy)
        {
            const string reason = "C-Sweet technical review response invalid at file a/docs/observation-game-over.md b/docs/observation-game-over.md offset 0 after 3 corrections (finish=stop, characters=1729): 'F' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0. No technical review verdict was accepted. Escalate this review-processing issue to management for C-Sweet code correction; retained source evidence remains available.";
            var stopped = AgentWorkResult.Success(new WorkExecutionOutcomeV1(stage.Id, original.AttemptId,
                WorkExecutionDispositions.Blocked, "blocked", reason, JsonSerializer.SerializeToElement(new { reviewProcessingError = reason }), [], [reason]));
            await platform.ReportExecutionAsync(initial, stopped);
            stage = await db.WorkStageExecutions.SingleAsync(s => s.Id == original.StageExecutionId);
            var install = await db.AgentInstallations.Include(i => i.PackageVersion).SingleAsync(i => i.Id == platform.Victor.AgentInstallationId);
            db.AgentRunLogs.Add(new() { Id = Guid.NewGuid(), AgentInstallationId = install.Id, AgentWorkItemId = initial.WorkId,
                AgentPackageVersion = "6.27.1", StartedAt = DateTimeOffset.UtcNow });
            install.UpdatedAt = stage.UpdatedAt.AddSeconds(1);
            install.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Current;
            install.PackageVersion!.Version = "6.27.1";
            await db.SaveChangesAsync();
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            stage = await db.WorkStageExecutions.SingleAsync(s => s.Id == original.StageExecutionId);
            Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
            install = await db.AgentInstallations.Include(i => i.PackageVersion).SingleAsync(i => i.Id == install.Id);
            if (responseCase == "changed-assignment")
                (await db.CoreWorkTasks.SingleAsync(t => t.Id == original.TaskItemId)).AssignmentRevision++;
            install.PackageVersion!.Version = "6.27.2";
            await db.SaveChangesAsync();
        }
        else
        {
            var failed = await team.ReviewReplacementAsync(original, publication, target, invalid: true);
            await platform.ReportExecutionAsync(initial, failed);
            await platform.ReportExecutionAsync(initial, failed);
            stage = await db.WorkStageExecutions.SingleAsync(s => s.Id == original.StageExecutionId);
            Assert.Equal(WorkStageExecutionStatus.Backoff, stage.Status);
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            platform.AdvanceToReviewRetry(stage.RetryAt!.Value);
        }
        Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
        await team.StartHostsAsync();
        db.ChangeTracker.Clear();
        if (responseCase == "changed-assignment")
        {
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            Assert.Empty(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.executor-update.recovery").ToListAsync());
            return;
        }
        var eventType = legacy ? "stage.executor-update.recovery" : "review.response.retry-scheduled";
        var resumedLease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var resumed = resumedLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(original.StageExecutionId, resumed.StageExecutionId);
        Assert.Equal(original.AssignmentRevision, resumed.AssignmentRevision);
        Assert.Equal(original.TaskItemId, resumed.TaskItemId);
        Assert.NotEqual(original.AttemptId, resumed.AttemptId);
        Assert.Contains(resumed.PriorOutcomes!, o => o.AttemptId == first.AttemptId);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.StageExecutionId == stage.Id && e.EventType == eventType).ToListAsync());
        if (responseCase == "exhausted")
        {
            var maximum = await db.WorkOrchestrationStages.Where(s => s.PolicyRevisionId == original.PolicyRevisionId &&
                s.Key == original.StageKey).Select(s => s.MaximumAttempts).SingleAsync();
            for (var attempt = resumed.Attempt; attempt <= maximum; attempt++)
            {
                await platform.ReportExecutionAsync(resumedLease, await team.ReviewReplacementAsync(resumed, publication, target, invalid: true));
                var state = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id);
                if (attempt == maximum) break;
                Assert.Equal(WorkStageExecutionStatus.Backoff, state.Status);
                platform.AdvanceToReviewRetry(state.RetryAt!.Value);
                resumedLease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
                resumed = resumedLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            }
            await team.StartHostsAsync();
            Assert.Null(await platform.ClaimAsync(platform.Victor));
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id)).Status);
            Assert.Equal(maximum, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecutionId == stage.Id));
            Assert.Equal(maximum - 1, await db.WorkOrchestrationEvents.CountAsync(e => e.StageExecutionId == stage.Id && e.EventType == eventType));
            Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
            return;
        }
        var verdictAfterRecovery = await team.ReviewReplacementAsync(resumed, publication, target);
        await platform.ReportExecutionAsync(resumedLease, verdictAfterRecovery);
        await platform.ReportExecutionAsync(resumedLease, verdictAfterRecovery);
        await team.StartHostsAsync();
        Assert.Null(await platform.ClaimAsync(platform.Victor));
        var completed = Assert.Single(await db.WorkTaskIntegrationReceipts.Where(r => r.Status == "Completed").ToListAsync());
        Assert.Equal(publication.CommitSha, completed.SourceCommitSha);
        Assert.Equal(target, completed.TargetCommitSha);
        Assert.Equal(1, platform.Git.SuccessfulPromotions[platform.Repository]);
    }

    internal sealed partial class PlanningTeam
    {
        public async Task<AgentWorkResult> ReviewReplacementAsync(WorkExecutionAssignment assignment,
            SourceControlPublication publication, string target, bool invalid = false)
        {
            var victor = platform.Victor.OrganizationUserId;
            var runtime = platforms[victor];
            var item = Assert.Single((await ReadPublishedBoardAsync()).Items, i => i.Id == assignment.TaskItemId);
            runtime.RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item));
            var patch = publication.ReviewPatch!;
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));
            var files = new Dictionary<string, WebPreviewFile>
            {
                ["a/measurement.MD"] = new(Encoding.UTF8.GetBytes(BrowserScenarios.RecordBegin + new string('~', 94000) + BrowserScenarios.RecordEnd), "text/markdown"),
                ["game.js"] = new("export const revision = 'd';"u8.ToArray(), "text/javascript"),
                ["stable.js"] = new("export const enabled = true;"u8.ToArray(), "text/javascript")
            };
            var source = RepositoryPipelineReview.SourceContext(files, publication, RepositoryBuild.Manifest(files));
            var candidate = new GitMergeReview(publication.Id, platform.Repository, item.Id, item.Title, publication.CommitSha,
                null, "", [], [], "AwaitingValidation")
            {
                ChangedFiles = ["game.js", "stable.js"], SourceBranch = publication.TicketBranch, TargetBranch = publication.TargetBranch,
                TargetCommitSha = target, PatchDigest = hash, ImplementationEvidence = [new("npm ci", true, 0), new("npm run build", true, 0),
                    new(WorkItemVerificationKinds.BrowserSmokeReceiptCommand + " dist --canvas", true, 0, "Visible canvas")]
            };
            runtime.RegisterCapability<ReviewGitMergeRequest, GitMergeReview>(GitMergeCapabilities.Review, (r, _) =>
                Task.FromResult(r.DiffRead != null ? candidate with { DiffPage = new(hash, 0, patch.Length, patch, null) } :
                    candidate with { DiffSummary = r.IncludePatch ? patch : "", SourceContext = r.IncludeSourceContext ? source : null }));
            var decisions = 0;
            runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (request, ct) =>
            {
                if (invalid) return Task.FromResult<object>(new { text = "No JSON was returned." });
                var data = JsonSerializer.Deserialize<JsonElement>(request.GetProperty("messages")[1].GetProperty("text").GetString()!);
                object answer;
                if (data.TryGetProperty("page", out _))
                    answer = new { summary = "Reviewed the replacement.", observations = Array.Empty<string>(),
                        questions = Array.Empty<string>(), blockingFindings = Array.Empty<object>() };
                else
                {
                    decisions++;
                    if (assignment.Traversal > 0)
                    {
                        Assert.Equal(publication.Id, data.GetProperty("reviewChanges").GetProperty("publicationId").GetGuid());
                        var context = data.GetProperty("reference").GetProperty("reviewContext").EnumerateArray();
                        var excerpt = Assert.Single(context, e => e.GetProperty("kind").GetString() == ReviewVerification.SourceKind);
                        var docs = JsonSerializer.Deserialize<JsonElement>(excerpt.GetProperty("value").GetString()!).GetProperty("documents");
                        Assert.Equal("export const revision = 'd';", docs[0].GetProperty("text").GetString());
                        Assert.True(docs[2].GetProperty("truncated").GetBoolean());
                    }
                    answer = new { summary = "Checked the revised game and retained behavior.", additionalFindings = Array.Empty<object>(),
                        resolutions = Array.Empty<object>(), criteria = item.Planning!.AcceptanceCriteria.Select(_ => new {
                            satisfied = true, evidence = "The revised game and canvas receipt support this requirement.", evidenceOffsets = new[] { 0 } }) };
                }
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer) });
            });
            var result = await hosts[victor].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(result.Succeeded, result.Error);
            var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            if (invalid)
            {
                Assert.True(outcome.Output.TryGetProperty("reviewProcessingFailure", out var code), outcome.Summary);
                Assert.Equal("invalid-review-response", code.GetString());
                return result;
            }
            Assert.True(outcome.OutcomeCode == "approved", outcome.Summary);
            Assert.Equal(1, decisions);
            return result;
        }
    }

    private sealed class BranchWorker(string? source, string? target = null, bool reject = false) : CSweetAgentBase
    {
        public override string AgentId => "com.example.branch-worker";
        public override string Version => "1.0.0";
        protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request, AgentRuntimeContext context,
            CancellationToken ct)
        {
            var a = DeserializePayload<WorkExecutionAssignment>(request.Arguments)!;
            var sha = source ?? a.PriorOutcomes!.Last(x => x.OutcomeCode == "code-published").Evidence.Single(e => e.Kind == "commit").Value;
            var code = source is not null ? "code-published" : reject ? "rejected" : "approved";
            return Task.FromResult(AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId, "Completed",
                code, code, JsonSerializer.SerializeToElement(new { commitSha = sha }),
                target is null ? [new("commit", "Source", sha)] : [new("commit", "Source", sha), new("target-commit", "Target", target)], [])));
        }
    }
}
