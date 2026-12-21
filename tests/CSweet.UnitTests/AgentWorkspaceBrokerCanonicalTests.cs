using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Security;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.SourceControl;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkspaceBrokerTests
{
    [Theory]
    [InlineData("prepare", "valid")]
    [InlineData("snapshot", "valid")]
    [InlineData("snapshot", "revoked-grant")]
    [InlineData("inspect", "valid")]
    [InlineData("publish", "valid")]
    [InlineData("prepare", "wrong-agent")]
    [InlineData("prepare", "stale-traversal")]
    [InlineData("prepare", "cancelled")]
    [InlineData("prepare", "archived-ticket")]
    [InlineData("prepare", "no-attempt")]
    [InlineData("prepare", "wrong-repository")]
    [InlineData("publish", "revoked-grant")]
    [InlineData("publish", "quality")]
    [InlineData("inspect", "missing-participant")]
    [InlineData("history", "valid")]
    [InlineData("history", "revoked-grant")]
    [InlineData("history", "wrong-agent")]
    [InlineData("history", "stale-traversal")]
    [InlineData("history", "wrong-repository")]
    [InlineData("history", "wrong-commit")]
    [InlineData("history", "archived-ticket")]
    [InlineData("history", "missing-participant")]
    [InlineData("provenance", "development")]
    [InlineData("provenance", "quality")]
    [InlineData("provenance", "technical-review")]
    [InlineData("provenance", "no-attempt")]
    [InlineData("provenance", "stale-traversal")]
    [InlineData("provenance", "wrong-commit")]
    [InlineData("provenance", "revoked-grant")]
    [InlineData("provenance", "missing-participant")]
    [InlineData("provenance", "old-sprint-grant")]
    [InlineData("provenance", "wrong-employee")]
    public async Task Canonical_stage_workspace_requires_current_attempt_repository_and_action(string operation, string scenario)
    {
        await using var db = CreateDb(); var seed = await SeedAsync(db); var request = seed.Request;
        var employee = await db.CoreOrganizationUsers.SingleAsync();
        var human = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId,
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner };
        db.Add(human); await db.SaveChangesAsync();
        var project = await new ProjectSetupService(db, TimeProvider.System, new ProjectWorkPolicy(db, TimeProvider.System))
            .CreateAsync(human, new("Game", "Build", human.Id, null, [employee.Id], null, null, null, "canonical-test"), default);
        var board = await db.WorkBoards.SingleAsync(x => x.Id == project.BoardId);
        var workspace = await db.SourceControlWorkspaces.SingleAsync(); workspace.TeamId = board.TeamId!.Value;
        (await db.TeamRepositoryPolicies.SingleAsync()).TeamId = workspace.TeamId;
        var ticket = await db.CoreWorkTasks.SingleAsync(x => x.Id == request.WorkItemId);
        ticket.BoardId = board.Id; ticket.AssignedAgentInstallationId = null;
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(new { repositoryId = scenario == "wrong-repository" ? Guid.NewGuid() : request.RepositoryId });
        var sprint = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId, BoardId = board.Id,
            Status = scenario == "cancelled" ? WorkSprintExecutionStatus.Cancelled : WorkSprintExecutionStatus.Active };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = ticket.Id, SprintExecutionId = sprint.Id,
            CurrentStageKey = scenario == "quality" || operation == "history" ? "quality" :
                scenario is "technical-review" or "development" ? scenario : "specialist-execution", Status = WorkItemExecutionStatus.Running };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
            Status = WorkStageExecutionStatus.Running, StageType = WorkOrchestrationStageType.AgentExecution,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, OrganizationUserId = employee.Id,
            AgentInstallationId = scenario == "wrong-agent" ? Guid.NewGuid() : employee.AgentInstallationId,
            Traversal = scenario == "stale-traversal" ? 1 : 0 };
        if (scenario != "no-attempt") stage.Attempts.Add(new() { Id = Guid.NewGuid(), StageExecutionId = stage.Id,
            AgentWorkItemId = Guid.NewGuid(), Status = WorkExecutionAttemptStatus.Running });
        item.Stages.Add(stage); sprint.Items.Add(item); db.Add(sprint);
        var action = operation switch { "prepare" or "snapshot" => GitWorkspaceCapabilities.Prepare, "publish" => GitWorkspaceCapabilities.Publish,
            "provenance" when scenario == "technical-review" => GitMergeCapabilities.Review, _ => GitWorkspaceCapabilities.Inspect };
        db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = request.AgentInstallationId,
            ScopeKind = GrantScopeKind.WorkItem, ScopeId = ticket.Id, Action = action,
            GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity, GrantedBySubjectId = sprint.Id,
            RevokedAt = scenario == "revoked-grant" ? DateTimeOffset.UtcNow : null });
        if (scenario == "archived-ticket") ticket.ArchivedAt = DateTimeOffset.UtcNow;
        if (scenario == "missing-participant") (await db.ProjectParticipants.SingleAsync(x => x.OrganizationUserId == employee.Id)).RemovedAt = DateTimeOffset.UtcNow;
        if (operation is not ("prepare" or "snapshot")) { workspace.Status = SourceControlWorkspaceStatus.Ready; workspace.WorkspaceKey = "opaque"; workspace.BaseCommitSha = new string('a',40); }
        if (operation == "history") db.SourceControlPublications.Add(new() { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId,
            RepositoryId = request.RepositoryId, WorkspaceId = workspace.Id, TicketBranch = "work/assigned", CommitSha = new string(scenario == "wrong-commit" ? 'c' : 'a', 40) });
        if (operation == "provenance")
        {
            if (scenario == "wrong-employee") stage.OrganizationUserId = human.Id;
            var publication = Guid.NewGuid();
            if (scenario is "technical-review" or "quality")
                db.SourceControlPublications.Add(new() { Id = publication, OrganizationId = request.OrganizationId,
                    RepositoryId = request.RepositoryId, WorkspaceId = workspace.Id, TicketBranch = "work/assigned", CommitSha = workspace.BaseCommitSha });
            var grant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = request.AgentInstallationId,
                ScopeKind = GrantScopeKind.WorkItem, ScopeId = ticket.Id, Action = GitWorkspaceCapabilities.History,
                GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity, GrantedBySubjectId = sprint.Id };
            if (scenario == "old-sprint-grant") grant.GrantedBySubjectId = Guid.NewGuid();
            db.Add(grant);
            await db.SaveChangesAsync();
            var reader = new FakeHost();
            var handler = new GitWorkspaceCapabilityHandler(db, new UnavailableTrustedGitHostClient(),
                new ScopedActionAuthorizationService(db), null!, WorkspaceSyncTestOptions.Value, reader);
            var session = new AgentSession("history", "reader", request.AgentInstallationId.ToString(), request.OrganizationId.ToString(),
                "runtime", "tick", new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(),
                    new HashSet<string> { action, GitWorkspaceCapabilities.History }, 1));
            var assignment = new GitHistoryAssignment(ticket.Id, 1, new string(scenario == "wrong-commit" ? 'd' : 'a', 40),
                scenario == "technical-review" ? null : workspace.Id, scenario == "technical-review" ? publication : null);
            var read = new RequestCapability { RequestId = "query", Capability = GitWorkspaceCapabilities.History,
                Payload = JsonPayload.From(new GitHistoryQuery(assignment, "show"), JsonSerializerOptions.Web) };
            async Task<CapabilityResult> Read()
            {
                var results = new List<CapabilityResult>();
                await foreach (var response in handler.HandleAsync(session, read, default)) results.Add(response);
                return Assert.Single(results);
            }
            var result = await Read();
            if (scenario is "development" or "technical-review" or "quality")
            {
                Assert.True(result.Succeeded, result.Error);
                Assert.Equal("Assigned change", result.Payload.ToElement().Deserialize<GitHistoryResult>(JsonSerializerOptions.Web)!.Message);
                Assert.Equal(request.RepositoryId, reader.HistoryRequest!.RepositoryId);
                Assert.Equal(workspace.BaseCommitSha, reader.HistoryRequest.AssignedCommitSha);
                grant.RevokedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
                Assert.False((await Read()).Succeeded);
            }
            else { Assert.False(result.Succeeded); Assert.Null(reader.HistoryRequest); }
            return;
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        if (operation == "snapshot")
        {
            var root = Path.Combine(Path.GetTempPath(), "canonical-snapshot-" + Guid.NewGuid().ToString("N"));
            try
            {
                var bridge = new WorkspaceVolumeBridge(db, new CSweet.TrustedServices.WorkspaceArtifactValidator(),
                    Microsoft.Extensions.Options.Options.Create(new CSweet.Infrastructure.Setup.AgentRuntimeManagerOptions { WorkspaceSnapshotStorePath = root }));
                using var bytes = new MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, true))
                { using var writer = new StreamWriter(zip.CreateEntry("README.md").Open()); writer.Write("Stage-authored source"); }
                bytes.Position = 0;
                var lease = new WorkspaceVolumeLease(request.OrganizationId, request.AgentInstallationId, request.WorkspaceId, request.WorkItemId, request.AssignmentRevision);
                if (scenario == "valid")
                {
                    await bridge.ImportAsync(lease, bytes);
                    var current = await db.SourceControlWorkspaces.SingleAsync(); current.Status = SourceControlWorkspaceStatus.Ready;
                    (await db.ScopedActionGrants.SingleAsync(x => x.ScopeId == ticket.Id)).Action = GitWorkspaceCapabilities.Inspect;
                    await db.SaveChangesAsync();
                    Assert.Equal(1, (await bridge.ExportAsync(lease)).Manifest.FileCount);
                    (await db.WorkStageExecutions.SingleAsync()).Status = WorkStageExecutionStatus.Completed; await db.SaveChangesAsync();
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bridge.ExportAsync(lease));
                }
                else { await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bridge.ImportAsync(lease, bytes)); Assert.False(Directory.Exists(root)); }
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            return;
        }
        var host = new FakeHost(); var volumes = new FakeVolumes(); var broker = new AgentWorkspaceBroker(db, host, volumes, WorkspaceSyncTestOptions.Value);
        Func<Task> act = operation == "prepare" ? async () => { await broker.PrepareAsync(request); }
            : async () => { await broker.ExecuteAsync(new(request.OrganizationId, request.RepositoryId, request.WorkspaceId,
                request.WorkItemId, request.AssignmentRevision, "opaque", "op", operation == "history" ? "inspect" : operation) { IncludeHistory = operation == "history", HistoryOffset = 0, HistoryLimit = 5 }, "http://localhost"); };
        if (scenario == "valid") {
            await act(); Assert.True(host.Request is not null || host.GitHubOperation is not null);
            if (operation == "history") {
                Assert.Equal(request.RepositoryId, host.HistoryRequest!.RepositoryId);
                Assert.Equal(new string('a', 40), host.HistoryRequest.AssignedCommitSha);
                Assert.Equal(new string('a', 40), host.HistoryRequest.PublicationCommitSha);
                Assert.Equal("main", host.HistoryRequest.DefaultBranch); Assert.Equal(5, host.HistoryRequest.Limit);
            }
        }
        else { await Assert.ThrowsAnyAsync<Exception>(act); Assert.Null(host.Request); Assert.Null(host.GitHubOperation); Assert.Null(host.HistoryRequest); Assert.Null(volumes.Lease); }
    }
}
