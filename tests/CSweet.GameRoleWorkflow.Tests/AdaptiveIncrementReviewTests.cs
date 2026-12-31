using System.Security.Cryptography;
using System.Text;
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
    // Fault injection at the source provider. The worker published a placeholder on an allowed
    // path. Its receipt must reach the independent reviewer and never satisfy a finding.
    private async Task ReviewIncompleteIncrementAsync(FreshTeamSprintPlatform platform, PlanningTeam team,
        ClaimedAgentWork lease, WorkExecutionAssignment assignment, bool live)
    {
        var db = platform.Db;
        var item = Assert.Single((await team.ReadPublishedBoardAsync()).Items, t => t.Id == assignment.TaskItemId);
        var scope = Assert.IsType<EvidenceWriteScope>(EvidenceWriteScope.Read(item.Planning!.Constraints));
        var path = scope.Targets.First();
        var target = item.Delivery!.BaseBranch!;
        var branch = $"csweet/task/{item.Id:N}/r{assignment.AssignmentRevision}";
        var head = new string('a',40);
        var sha = new string('c',40);
        var patch = $"diff --git a/{path} b/{path}\n@@ -0,0 +1 @@\n+// TODO: implementation missing\n";
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), WorkItemId = item.Id, TeamId = platform.Team,
            OrganizationId = platform.Organization, AgentInstallationId = assignment.AgentInstallationId!.Value,
            RepositoryId = platform.Repository, AssignmentRevision = assignment.AssignmentRevision,
            BranchName = branch, IntegrationTargetBranch = target, WorkspaceKey = branch, Status = SourceControlWorkspaceStatus.Published };
        db.SourceControlWorkspaces.Add(workspace);
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            WorkspaceId = workspace.Id, RepositoryId = platform.Repository, CommitSha = sha, TicketBranch = branch,
            ChangedFilesJson = JsonSerializer.Serialize(new[] { path }), ReviewPatch = patch,
            ValidationResultsJson = JsonSerializer.Serialize(new[] { new GitValidationResult("test", true, 0) }),
            TargetBranch = target, CreatedAt = DateTimeOffset.UtcNow };
        db.SourceControlPublications.Add(publication);
        platform.Git.SetHead(platform.Repository, branch, sha);
        platform.Git.SetHead(platform.Repository, target, head);
        await db.SaveChangesAsync();
        var submission = await new AgentTestHost(new BranchWorker(sha), new AgentTestRuntime())
            .ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        await platform.ReportExecutionAsync(lease, submission);
        await team.StartHostsAsync();
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var request = review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(item.Id,request.TaskItemId);
        Assert.Contains(request.PriorOutcomes!, o => o.AttemptId == assignment.AttemptId &&
            o.Evidence.Any(e => e.Kind == "commit" && e.Value == sha));
        var result = await team.CheckIncompleteAsync(request, item, publication, path, head, live);
        var verdict = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Assert.True(verdict.OutcomeCode == "rejected", verdict.OutcomeCode + " " + verdict.Summary);
        await platform.ReportExecutionAsync(review,result);
        await team.StartHostsAsync();
        var repair = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var next = repair.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(assignment.TaskItemId,next.TaskItemId);
        Assert.NotEqual(assignment.AttemptId,next.AttemptId);
        Assert.Contains(next.PriorOutcomes!, o => o.AttemptId == verdict.AttemptId);
        Assert.Single(await db.SourceControlPublications.Where(p => p.WorkspaceId == workspace.Id).ToListAsync());
        output.WriteLine($"Independent technical review returned the incomplete candidate. Repair leased on the same item, traversal {next.Traversal}.");
    }

    internal sealed partial class PlanningTeam
    {
        // Local inference servers can close idle HTTP connections between decisions.
        // Open a new connection for each POST without replaying uncertain completions.
        internal static readonly HttpClient RevisionInference = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            AllowAutoRedirect = false
        }) { Timeout = TimeSpan.FromMinutes(6) };

        public async Task<AgentWorkResult> CheckIncompleteAsync(WorkExecutionAssignment request, WorkItem item,
            SourceControlPublication publication, string path, string head, bool live)
        {
            var victor = platform.Victor.OrganizationUserId;
            var runtime = platforms[victor];
            runtime.RegisterCapability<WorkItemReference, WorkItem>(WorkManagementCapabilityNames.ItemRead, (_, _) => Task.FromResult(item));
            var patch = publication.ReviewPatch!;
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));
            var candidate = new GitMergeReview(publication.Id, platform.Repository, item.Id, item.Title, publication.CommitSha,
                null, "", [], [], "AwaitingValidation")
            {
                ChangedFiles = [path], SourceBranch = publication.TicketBranch, TargetBranch = publication.TargetBranch,
                TargetCommitSha = head, PatchDigest = hash, ImplementationEvidence = [new("test", true, 0)]
            };
            runtime.RegisterCapability<ReviewGitMergeRequest, GitMergeReview>(GitMergeCapabilities.Review, (r, _) =>
                Task.FromResult(r.DiffRead != null ? candidate with { DiffPage = new(hash, 0, patch.Length, patch, null) } :
                    candidate with { DiffSummary = r.IncludePatch ? patch : "" }));
            if (!live)
                runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (input, ct) =>
                {
                    var data = JsonSerializer.Deserialize<JsonElement>(input.GetProperty("messages")[1].GetProperty("text").GetString()!);
                    object answer = data.TryGetProperty("page",out _)
                        ? new { summary = "Only a TODO.", observations = new[] { "No executable change." },
                            blockingFindings = Array.Empty<object>(), questions = Array.Empty<string>() }
                        : new { summary = "No implementation.", additionalFindings = Array.Empty<object>(),
                            resolutions = Array.Empty<object>(), criteria = item.Planning!.AcceptanceCriteria.Select(_ => new {
                                satisfied = false, evidence = "The patch only adds a TODO comment.", evidenceOffsets = new[] { 0 } }) };
                    return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer) });
                });
            var result = await hosts[victor].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun,request);
            Assert.True(result.Succeeded,result.Error);
            return result;
        }
    }
}
