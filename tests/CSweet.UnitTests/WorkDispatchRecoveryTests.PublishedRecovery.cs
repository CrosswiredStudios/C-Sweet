using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("busy", "published")]
    [InlineData("alternate-author", "published")]
    [InlineData("busy", "stale")]
    [InlineData("busy", "wrong-attempt")]
    [InlineData("busy", "failed-check")]
    [InlineData("busy", "different-stop")]
    [InlineData("busy", "different-validation")]
    [InlineData("busy", "no-retention")]
    [InlineData("revoked", "no-grant")]
    public Task Cleanup_after_publication_restores_only_the_verified_submission_once(string author, string scenario) =>
        RunStoppedAssignmentAsync(author, cleanupCase: scenario);

    private static McpAgentSession AddSuccessor(CSweetDbContext db, WorkOrchestrationPolicyRevision policy,
        WorkItemStageAssignment author, Guid team, List<WorkItemStageAssignment> assignments, string nextStage, string outcome)
    {
        var org = author.OrganizationId;
        var reviewer = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = org.ToString(),
            PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        var user = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = reviewer.Id };
        var assignment = new WorkItemStageAssignment { Id = Guid.NewGuid(), StageKey = nextStage,
            WorkItemId = author.WorkItemId, OrganizationId = org, BoardId = author.BoardId, PrincipalKind = author.PrincipalKind,
            OrganizationUserId = user.Id, AgentInstallationId = reviewer.Id };
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = reviewer.Id,
            TickId = Guid.NewGuid(), QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        assignments.Add(assignment);
        policy.Stages.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, Key = assignment.StageKey,
            Name = nextStage, Type = WorkOrchestrationStageType.AgentExecution, MaximumAttempts = 3, TimeoutSeconds = 300 });
        policy.Transitions.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id,
            FromStageKey = author.StageKey, ToStageKey = assignment.StageKey, OutcomeCode = outcome,
            MaximumTraversals = outcome == "rejected" ? 3 : null });
        db.AddRange(policy.Stages.Single(s => s.Key == assignment.StageKey), policy.Transitions.Single(),
            reviewer, user, runtime, assignment,
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, OrganizationUserId = user.Id },
            new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = reviewer.Id, ProvidedCapabilitiesJson = ExecutionOffers,
                RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { Sdk.GitMergeCapabilities.Review,
                    Sdk.GitWorkspaceCapabilities.Publish, Sdk.GitWorkspaceCapabilities.Prepare, Sdk.GitWorkspaceCapabilities.Sync }) });
        return new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = reviewer.Id,
            RuntimeInstanceId = runtime.Id, TickId = runtime.TickId };
    }

    private static async Task<string> RecordCleanupAsync(CSweetDbContext db, SourceControlWorkspace workspace,
        W.WorkExecutionAssignment assignment, Guid runtime, string sha, string scenario)
    {
        var org = workspace.OrganizationId;
        var installation = workspace.AgentInstallationId;
        workspace.Status = SourceControlWorkspaceStatus.Published;
        workspace.BranchName = "task";
        workspace.BaseCommitSha = sha;
        var validations = new[] { new { command = "test", succeeded = scenario != "failed-check", exitCode = 0 } };
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org, WorkspaceId = workspace.Id,
            RepositoryId = workspace.RepositoryId, CommitSha = scenario == "stale" ? new string('f', 40) : sha,
            TargetBranch = "story", TicketBranch = "task", Status = SourceControlPublicationStatus.AwaitingValidation,
            ValidationResultsJson = scenario == "different-validation" ? "[]" : JsonSerializer.Serialize(validations),
            CreatedAt = DateTimeOffset.UtcNow };
        var state = new PluginOperationalState { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation,
            ExternalKey = $"development/candidate/{workspace.WorkItemId:N}/{workspace.AssignmentRevision}",
            Kind = "agent-operating-state", UpdatedAt = DateTimeOffset.UtcNow, PayloadJson = JsonSerializer.Serialize(new {
                status = "Active", schemaId = "software-development.published-candidate.v1", schemaVersion = 1,
                attentionReviewId = scenario == "wrong-attempt" ? Guid.NewGuid() : assignment.AttemptId, decisionFingerprint = sha,
                sourceRevisions = new { commit = sha }, payload = new { workspace.RepositoryId, commitSha = sha, sourceBranch = "task",
                    summary = "Verified the implementation", validations, changedFiles = new[] { "probe.js" } }
            }, JsonOptions) };
        var result = new { code = "Conflict", error = "workspace.repository_busy: locked (HTTP 409)." };
        db.AddRange(publication, state, new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org, IdentityVerified = true,
            ActorInstallationId = installation, ActorRuntimeInstanceId = runtime, OccurredAt = DateTimeOffset.UtcNow,
            EventType = "agent.capability.executed", Outcome = "Failed", ErrorMessage = result.error,
            MetadataJson = JsonSerializer.Serialize(new { capability = Sdk.GitWorkspaceCapabilities.Cleanup }),
            PayloadPreview = JsonSerializer.Serialize(new { arguments = new Sdk.CleanupGitWorkspaceRequest(
                workspace.Id, workspace.AssignmentRevision, scenario != "no-retention"), result }, JsonOptions) });
        await db.SaveChangesAsync();
        return scenario == "different-stop" ? "An owner must decide" : JsonSerializer.Serialize(result);
    }
}
