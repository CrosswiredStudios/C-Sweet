using System.Reflection;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.SourceControl;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Fixture = CSweet.UnitTests.HierarchicalDeliveryServiceTests.Fixture;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    // The journey uses human completion to advance the orchestrator. Run the real QA callback
    // against the broker with either a retained workspace or a fresh materialization.
    private static async Task<WorkExecutionOutcomeV1> RunWithQaWorkspaceAsync(Fixture f,
        AgentTestRuntime runtime, Guid workspace, SourceControlPublication publication, string commit,
        WorkExecutionAssignment assignment, Func<Task<WorkExecutionOutcomeV1>> execute,
        Func<TrustedWorkspacePrepareRequest, CancellationToken, Task<TrustedWorkspaceMaterialization>>? prepare = null)
    {
        var installation = Guid.Parse("00000000-0000-0000-0000-000000000001");
        // Orchestrator pulses clear tracked entities. Bind the actual current employee
        // for this callback instead of changing the detached fixture object.
        var qa = await f.Db.CoreOrganizationUsers.AsTracking().SingleAsync(u => u.Id == f.Qa.Id && u.OrganizationId == f.Org);
        var stage = await f.Db.WorkStageExecutions.AsTracking().SingleAsync(s => s.ItemExecution!.WorkItemId == assignment.TaskItemId &&
            s.StageKey == "quality" && s.Status == WorkStageExecutionStatus.WaitingForHuman);
        var qaWorkspace = new SourceControlWorkspace { Id = workspace, OrganizationId = f.Org, TeamId = f.Board.TeamId!.Value,
            WorkItemId = assignment.TaskItemId, AssignmentRevision = assignment.AssignmentRevision, RepositoryId = publication.RepositoryId,
            AgentInstallationId = installation, Status = SourceControlWorkspaceStatus.Ready, BaseCommitSha = commit,
            BranchName = publication.TicketBranch, IntegrationTargetBranch = publication.TargetBranch, WorkspaceKey = workspace.ToString("N") };
        var actions = new HashSet<string> { GitWorkspaceCapabilities.Prepare, GitWorkspaceCapabilities.Inspect };
        var grants = actions.Select(action => new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = installation, Action = action,
            ScopeKind = GrantScopeKind.WorkItem, ScopeId = assignment.TaskItemId }).ToArray();
        // The production incident left another ticket's failed row owning the empty key.
        if (prepare is not null)
        {
            qaWorkspace.WorkItemId = f.Story.Id;
            qaWorkspace.Status = SourceControlWorkspaceStatus.Failed;
            qaWorkspace.WorkspaceKey = "";
        }
        f.Db.Add(qaWorkspace);
        f.Db.AddRange(grants);
        var previousInstallation = qa.AgentInstallationId;
        var previousExecutor = stage.AgentInstallationId;
        qa.AgentInstallationId = stage.AgentInstallationId = installation;
        stage.Status = WorkStageExecutionStatus.Running;
        await f.Db.SaveChangesAsync();
        try
        {
            ITrustedGitHostClient git = new UnavailableTrustedGitHostClient();
            if (prepare is not null)
            {
                git = DispatchProxy.Create<ITrustedGitHostClient, PrepareHost>();
                ((PrepareHost)git).Prepare = async (request, ct) =>
                {
                    var reservations = await f.Db.SourceControlWorkspaces.AsNoTracking()
                        .Where(w => w.Id == request.WorkspaceId || w.Id == qaWorkspace.Id)
                        .Select(w => w.WorkspaceKey).ToListAsync(ct);
                    Assert.Equal(2, reservations.Distinct().Count());
                    return await prepare(request, ct);
                };
            }
            var handler = new GitWorkspaceCapabilityHandler(f.Db, git,
                new ScopedActionAuthorizationService(f.Db), null!, Options.Create(new WorkspaceSyncTransferOptions { AgentGitDelivery = true }));
            var session = new AgentSession("fixture", "qa", installation.ToString(), f.Org.ToString(), "runtime", "tick",
                new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), actions, 1));
            async Task<CapabilityResult> Invoke(string capability, object payload, CancellationToken ct)
            {
                var input = new RequestCapability { RequestId = "review", Capability = capability, Payload = JsonPayload.From(payload, Json) };
                var replies = new List<CapabilityResult>();
                await foreach (var response in handler.HandleAsync(session, input, ct)) replies.Add(response);
                return Assert.Single(replies);
            }
            if (prepare is null)
            {
                var stale = await Invoke(GitWorkspaceCapabilities.Inspect, new InspectGitWorkspaceRequest(workspace, assignment.AssignmentRevision)
                    { PushedCommitSha = publication.CommitSha }, default);
                Assert.False(stale.Succeeded);
                Assert.Contains("differs from the assigned QA commit", stale.Error);
            }
            runtime.RegisterCapability<PrepareGitWorkspaceRequest,GitWorkspaceResult>(GitWorkspaceCapabilities.Prepare, async (request, ct) =>
            {
                var response = await Invoke(GitWorkspaceCapabilities.Prepare, request, ct);
                Assert.True(response.Succeeded, response.Error);
                var prepared = response.Payload.ToElement().Deserialize<GitWorkspaceResult>(Json)!;
                if (prepare is null) Assert.True(prepared.Resumed);
                Assert.True(await f.Db.SourceControlWorkspaces.AnyAsync(w => w.Id == prepared.WorkspaceId &&
                    w.Status == SourceControlWorkspaceStatus.Ready && w.BaseCommitSha == commit, ct));
                Assert.Equal(commit, prepared.BaseCommitSha);
                Assert.Null(prepared.BranchName);
                return prepared;
            });
            return await execute();
        }
        finally
        {
            qa.AgentInstallationId = previousInstallation;
            stage.AgentInstallationId = previousExecutor;
            stage.Status = WorkStageExecutionStatus.WaitingForHuman;
            f.Db.RemoveRange(grants);
            f.Db.Remove(qaWorkspace);
            await f.Db.SaveChangesAsync();
        }
    }

    public class PrepareHost : DispatchProxy
    {
        public Func<TrustedWorkspacePrepareRequest, CancellationToken, Task<TrustedWorkspaceMaterialization>> Prepare = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(ITrustedGitHostClient.PrepareAsync)
                ? Prepare((TrustedWorkspacePrepareRequest)args![0]!, (CancellationToken)args[1]!)
                : throw new NotSupportedException(method?.Name);
    }
}
