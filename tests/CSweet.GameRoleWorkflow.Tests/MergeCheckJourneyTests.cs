using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("immediate")]
    [InlineData("queued-conflict")]
    [InlineData("queued-clean")]
    [InlineData("unchanged")]
    [InlineData("inconclusive-inspect")]
    [InlineData("minimal")]
    [InlineData("focused")]
    [InlineData("missing-validation")]
    [InlineData("restricted")]
    public async Task Parallel_publications_check_the_current_Story_before_review_and_return_only_the_conflicting_author(string scenario)
    {
        var model = new FirstSprintModel(true) { SplitDelivery = true, SetupTitle = "Clean-Checkout PixiJS Breakout Core Slice",
            StoryCriteria = ["Boot the canvas from a clean checkout.", "Reverse the ball velocity at the wall."], Outcome = "Show one rally on the canvas." };
        await using var platform = new FreshTeamSprintPlatform(secondEngineer: true) { IntegrateTasks = true };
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
                Assert.Equal(1, assignment.AssignmentRevision);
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
        var second = await Publish(1, 'c');
        Assert.NotEqual(first.Assignment.TaskItemId, second.Assignment.TaskItemId);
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
        Assert.Equal(queuedConflict || scenario is "queued-clean" or "inconclusive-inspect" ? 3 : 2, platform.Git.PreflightChecks);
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
                Assert.True(payload.GetProperty("tickets").EnumerateArray()
                    .Any(t => t.GetProperty("id").GetGuid() == first.Assignment.TaskItemId && t.GetProperty("title").GetString()!.Length > 0));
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
