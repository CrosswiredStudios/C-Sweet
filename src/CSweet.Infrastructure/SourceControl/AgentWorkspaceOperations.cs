using CSweet.Contracts.SourceControl;
using CSweet.Domain.Setup;
using CSweet.TrustedServices;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.SourceControl;

public sealed partial class AgentWorkspaceBroker
{
    public async Task<AgentBrokerWorkspaceOperationResult> ExecuteAsync(AgentBrokerWorkspaceOperationRequest request,
        string publicBaseUrl, CancellationToken cancellationToken = default)
    {
        if (request.Operation is not ("inspect" or "publish" or "refresh" or "cleanup" or "snapshot-pull" or "snapshot-push" or "verify-pushed") ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 160 ||
            request.PushedCommitSha is not null && request.Operation is not ("publish" or "verify-pushed" or "inspect") ||
            request.PushedCommitSha is null && request.Operation == "verify-pushed")
            throw new ArgumentException("Invalid workspace operation.");
        var workspace = await AuthorizeWorkspaceOperationAsync(request, cancellationToken);
        if (request.HistoryOffset is < 0 or > 10000 || request.HistoryLimit is < 1 or > 100 ||
            request.IncludeHistory && request.Operation != "inspect" || !request.IncludeHistory && request.HistoryOffset != 0)
            throw new ArgumentException("Invalid history inspection bounds.");
        var evidence = request.Operation == "publish"
            ? await WorkManagement.WorkEvidenceOwnership.ReadAsync(db, workspace.OrganizationId, workspace.WorkItemId, cancellationToken)
            : null;
        var repository = workspace.Repository!;
        var integration = string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch;
        async Task<ReviewedFileBoundary?> PublicationBoundaryAsync()
        {
            var reserved = await WorkManagement.WorkEvidenceOwnership.ReservedPathsAsync(db,
                workspace.OrganizationId, workspace.WorkItemId, workspace.RepositoryId, integration, cancellationToken);
            var allowed = evidence?.Targets.Concat(evidence.Claims.Where(c => c.Kind == "file" &&
                c.Access == CSweet.Agent.SDK.ResourceAccess.Write && c.ResourceId == workspace.RepositoryId &&
                c.IntegrationTarget == integration).Select(c => c.Slot)).ToArray();
            return allowed == null && reserved.Length == 0 ? null : new(allowed, reserved);
        }
        async Task VerifyAsync(IEnumerable<string> changed)
        {
            var current = await AuthorizeWorkspaceOperationAsync(request, cancellationToken);
            var boundary = await WorkManagement.WorkEvidenceOwnership.ReadAsync(db, workspace.OrganizationId, workspace.WorkItemId, cancellationToken);
            if (boundary?.Constraint() != evidence?.Constraint() || current.BaseCommitSha != workspace.BaseCommitSha ||
                current.IntegrationTargetBranch != workspace.IntegrationTargetBranch)
                throw new InvalidOperationException("The authorized candidate or evidence changed during inspection.");
            boundary?.VerifyChanges(changed, workspace.RepositoryId,
                string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch);
        }
        var lockOwner = await db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == workspace.OrganizationId &&
            u.AgentInstallationId == workspace.AgentInstallationId && u.IsActive).Select(u => u.Id).SingleAsync(cancellationToken);
        var lease = new WorkspaceVolumeLease(workspace.OrganizationId, workspace.AgentInstallationId, workspace.Id,
            workspace.WorkItemId, workspace.AssignmentRevision);
        if (request.Operation == "snapshot-push")
        {
            if (request.Archive is not { Length: > 0 } || request.Archive.Length > _transferLimits.MaximumArchiveBytes)
                throw new InvalidDataException("Snapshot transfer exceeds its configured limit.");
            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(request.Archive), System.IO.Compression.ZipArchiveMode.Read))
                if (zip.Entries.Count > _transferLimits.MaximumFileCount ||
                    zip.Entries.Sum(x => x.Length) > _transferLimits.MaximumExpandedBytes)
                    throw new InvalidDataException("Snapshot content exceeds its configured limit.");
            await using var input = new MemoryStream(request.Archive, writable: false);
            await volumes.ImportAsync(lease, input, cancellationToken: cancellationToken);
            return new("Uploaded", workspace.BaseCommitSha, [], "");
        }
        if (request.PushedCommitSha is { } pushedCommit)
        {
            // Git delivery: the commits are already on the work branch, so no snapshot is read.
            if (repository.Connection!.Provider != SourceControlProvider.InternalGit)
                throw new InvalidOperationException("Publishing a pushed commit is available for internal repositories only.");
            var publicationRequest = new InternalGitPushedPublication(workspace.OrganizationId, workspace.RepositoryId, workspace.Id,
                workspace.BaseCommitSha, workspace.BranchName,
                string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch,
                request.IdempotencyKey, pushedCommit, lockOwner, VerifyOnly: request.Operation != "publish",
                PreviewIntegration: request.Operation == "inspect");
            if (evidence != null)
            {
                var preview = await gitHost.PublishInternalPushedAsync(publicationRequest with { VerifyOnly = true }, cancellationToken);
                await VerifyAsync(preview.ChangedFiles);
            }
            if (request.Operation == "publish")
                publicationRequest = publicationRequest with { FileBoundary = await PublicationBoundaryAsync() };
            var pushed = await gitHost.PublishInternalPushedAsync(publicationRequest, cancellationToken);
            if (request.Operation == "inspect")
                return new(pushed.Status == "IntegrationConflict" ? pushed.Status :
                    pushed.ChangedFiles.Count == 0 ? "Clean" : "Modified", pushed.BaseSha, pushed.ChangedFiles, pushed.DiffSummary,
                    Provider: repository.Connection.Provider.ToString())
                {
                    History = request.IncludeHistory ? await ReadAssignmentHistoryAsync(workspace, request, cancellationToken) : null
                };
            var review = pushed.Status == "Published"
                ? $"{publicBaseUrl.TrimEnd('/')}/organizations/{workspace.OrganizationId:D}/source-control/{repository.Id:D}?reference={Uri.EscapeDataString("refs/heads/" + workspace.BranchName)}"
                : null;
            return await WorkspacePublicationJournal.RecordAsync(db, workspace, request,
                new(pushed.Status, pushed.BaseSha, pushed.ChangedFiles, pushed.DiffSummary, pushed.CommitSha, workspace.BranchName,
                    review, Provider: repository.Connection.Provider.ToString()));
        }
        WorkspaceVolumeExport export;
        try { export = await volumes.ExportAsync(lease, cancellationToken); }
        catch (WorkspaceSnapshotUnavailableException) when (request.Operation == "cleanup")
        {
            // A previous cleanup may have removed the snapshot before its response was delivered.
            await volumes.RemoveAsync(lease, cancellationToken);
            return new("Removed", workspace.BaseCommitSha, [], "", Removed: true);
        }
        if (request.Operation == "snapshot-pull")
        {
            if (export.Archive.Length > _transferLimits.MaximumArchiveBytes ||
                export.Manifest.TotalBytes > _transferLimits.MaximumExpandedBytes ||
                export.Manifest.FileCount > _transferLimits.MaximumFileCount)
                throw new InvalidDataException("Snapshot exceeds its configured transfer limit.");
            return new("Downloaded", workspace.BaseCommitSha, [], "", Archive: export.Archive);
        }
        var operation = request.Operation == "cleanup" ? "inspect" : request.Operation;
        string? githubReviewUrl = null;
        async Task<InternalGitSnapshotResult> ApplyAsync(string verb, string baseSha)
        {
            var snapshot = new InternalGitSnapshotOperation(workspace.OrganizationId, workspace.RepositoryId, workspace.Id, verb, baseSha,
                workspace.BranchName, (string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch), request.IdempotencyKey, export.Archive, export.Manifest.Sha256,
                export.Manifest.FileCount, export.Manifest.TotalBytes, request.CommitMessage, LockOwnerId: lockOwner);
            if (verb == "publish") snapshot = snapshot with { FileBoundary = await PublicationBoundaryAsync() };
            if (repository.Connection!.Provider == SourceControlProvider.InternalGit) return await gitHost.ApplyInternalSnapshotAsync(snapshot, cancellationToken);
            if (repository.Connection.SourceAccessInstallationId is not > 0 || !long.TryParse(repository.ExternalRepositoryId, out var externalId) || externalId <= 0)
                throw new InvalidOperationException("The GitHub source access identity is unavailable.");
            var github = await gitHost.ApplyGitHubSnapshotAsync(new(repository.Connection.SourceAccessInstallationId.Value, externalId, repository.Owner,
                repository.Name, snapshot, request.ProposedChangeTitle, request.ProposedChangeBody), cancellationToken);
            if (github.Snapshot.Status == "Published" && string.IsNullOrWhiteSpace(github.PullRequestUrl))
                throw new InvalidOperationException("GitHub did not confirm a pull request for the published commit.");
            githubReviewUrl = github.PullRequestUrl; return github.Snapshot;
        }
        // Inspect and publish the same immutable export, never a second read of a changing volume.
        if (evidence != null)
            await VerifyAsync((await ApplyAsync("inspect", workspace.BaseCommitSha)).ChangedFiles);
        var result = await ApplyAsync(operation, workspace.BaseCommitSha);
        if (request.Operation == "cleanup")
        {
            if (request.RetainOnFailure && result.ChangedFiles.Count != 0)
                return new("Retained", workspace.BaseCommitSha, result.ChangedFiles, result.DiffSummary, RetainUntil: DateTimeOffset.UtcNow.AddDays(7));
            await volumes.RemoveAsync(lease, cancellationToken);
            return new("Removed", workspace.BaseCommitSha, [], "", Removed: true);
        }
        if (request.Operation == "refresh" && result.LatestTargetSha is { } latest && latest != workspace.BaseCommitSha)
        {
            if (result.ChangedFiles.Count > 0)
            {
                // Import can finish before the caller persists the new base. Recognize that exact snapshot on retry.
                var atLatest = await ApplyAsync("inspect", latest);
                if (atLatest.ChangedFiles.Count == 0) return new("Refreshed", latest, [], "");
                return new("Conflict", workspace.BaseCommitSha, result.ChangedFiles,
                    "The remote branch changed while the workspace has edits. Publish or resolve those edits before refreshing.");
            }
            var snapshot = repository.Connection!.Provider == SourceControlProvider.InternalGit
                ? await gitHost.PrepareInternalWorkspaceAsync(new(workspace.OrganizationId, repository.Id, workspace.Id,
                    (string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch), workspace.BranchName, latest, request.IdempotencyKey), cancellationToken)
                : await gitHost.PrepareWorkspaceAsync(new(repository.Connection.SourceAccessInstallationId!.Value, long.Parse(repository.ExternalRepositoryId!), repository.Owner, repository.Name,
                    (string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? repository.DefaultBranch : workspace.IntegrationTargetBranch), workspace.Id, workspace.BranchName, latest, request.IdempotencyKey), cancellationToken);
            await using var archive = new MemoryStream(snapshot.Archive, writable: false);
            await volumes.ImportAsync(lease, archive, new(snapshot.ArtifactSha256, snapshot.FileCount, snapshot.TotalBytes), cancellationToken);
            return new("Refreshed", latest, [], "");
        }
        var url = request.Operation == "publish" && result.Status == "Published"
            ? $"{publicBaseUrl.TrimEnd('/')}/organizations/{workspace.OrganizationId:D}/source-control/{repository.Id:D}?reference={Uri.EscapeDataString("refs/heads/" + workspace.BranchName)}"
            : null;
        return await WorkspacePublicationJournal.RecordAsync(db, workspace, request, new(result.Status, result.BaseSha, result.ChangedFiles, result.DiffSummary, result.CommitSha, workspace.BranchName, githubReviewUrl ?? url, Provider: repository.Connection!.Provider.ToString())
        {
            History = request.IncludeHistory ? await ReadAssignmentHistoryAsync(workspace, request, cancellationToken) : null
        });
    }

    private async Task<GitHistoryPage> ReadAssignmentHistoryAsync(SourceControlWorkspace workspace,
        AgentBrokerWorkspaceOperationRequest request, CancellationToken token)
    {
        if (!await db.CoreWorkTasks.AsNoTracking().AnyAsync(work => work.Id == workspace.WorkItemId &&
                work.OrganizationId == workspace.OrganizationId && work.AssignmentRevision == workspace.AssignmentRevision &&
                work.ArchivedAt == null && work.Status != CSweet.Domain.Core.WorkTaskStatus.Completed &&
                work.Status != CSweet.Domain.Core.WorkTaskStatus.Cancelled, token))
            throw new UnauthorizedAccessException("History requires the current active ticket assignment.");
        var publication = await (from candidate in db.SourceControlPublications.AsNoTracking()
            join origin in db.SourceControlWorkspaces.AsNoTracking() on candidate.WorkspaceId equals origin.Id
            where candidate.OrganizationId == workspace.OrganizationId && candidate.RepositoryId == workspace.RepositoryId &&
                origin.OrganizationId == workspace.OrganizationId && origin.WorkItemId == workspace.WorkItemId &&
                origin.AssignmentRevision == workspace.AssignmentRevision && candidate.Status != SourceControlPublicationStatus.Superseded
            orderby candidate.CreatedAt descending select candidate).FirstOrDefaultAsync(token);
        if (publication is null)
        {
            var item = await db.CoreWorkTasks.AsNoTracking().SingleAsync(work => work.Id == workspace.WorkItemId &&
                work.OrganizationId == workspace.OrganizationId && work.AssignmentRevision == workspace.AssignmentRevision, token);
            publication = await CSweet.Infrastructure.WorkManagement.IntegratedCandidateResubmission.CurrentPublicationAsync(db, item, token);
        }
        if (publication is null || publication.RepositoryId != workspace.RepositoryId)
            throw new InvalidOperationException("The assigned ticket has no published source history.");
        var repository = workspace.Repository!;
        if (repository.Connection!.Provider == SourceControlProvider.GitHub &&
            (repository.Connection.SourceAccessInstallationId is not > 0 || !long.TryParse(repository.ExternalRepositoryId, out var externalId) || externalId <= 0))
            throw new InvalidOperationException("The GitHub source access identity is unavailable.");
        var read = new GitHistoryReadRequest(workspace.OrganizationId, workspace.RepositoryId, workspace.BaseCommitSha,
            publication.CommitSha, repository.DefaultBranch, request.HistoryOffset, request.HistoryLimit);
        var page = repository.Connection!.Provider == SourceControlProvider.InternalGit
            ? await gitHost.ReadInternalHistoryAsync(read, token)
            : await gitHost.ReadGitHubHistoryAsync(new(repository.Connection.SourceAccessInstallationId!.Value,
                long.Parse(repository.ExternalRepositoryId!), repository.Owner, repository.Name, read), token);
        if (page.RepositoryId != read.RepositoryId || page.AssignedCommitSha != read.AssignedCommitSha ||
            page.PublicationCommitSha != read.PublicationCommitSha || page.DefaultBranch != read.DefaultBranch || page.Commits.Count > read.Limit)
            throw new InvalidDataException("GitHost returned history for a different assignment.");
        return page with { PublicationBranch = publication.TicketBranch };
    }
    private async Task<SourceControlWorkspace> AuthorizeWorkspaceOperationAsync(AgentBrokerWorkspaceOperationRequest request, CancellationToken cancellationToken, string? action = null)
    {
        var workspace = await db.SourceControlWorkspaces.AsNoTracking().Include(w => w.Repository!).ThenInclude(r => r.Connection)
            .SingleOrDefaultAsync(w => w.OrganizationId == request.OrganizationId && w.Id == request.WorkspaceId &&
                w.RepositoryId == request.RepositoryId && w.WorkItemId == request.WorkItemId &&
                w.AssignmentRevision == request.AssignmentRevision && w.WorkspaceKey == request.WorkspaceKey, cancellationToken)
            ?? throw new UnauthorizedAccessException("Workspace operation does not match its persisted assignment.");
        if (workspace.Status is not (SourceControlWorkspaceStatus.Ready or SourceControlWorkspaceStatus.Published))
            throw new InvalidOperationException("Workspace is not available for this operation.");
        var repository = workspace.Repository!;
        if (!repository.IsPrivate || repository.ArchivedAt is not null || repository.Status != SourceControlRepositoryStatus.Ready ||
            repository.Connection?.Provider is not (SourceControlProvider.InternalGit or SourceControlProvider.GitHub) || repository.Connection.Status != SourceControlConnectionStatus.Connected)
            throw new InvalidOperationException("An active supported repository is required for this operation.");
        var qaReview = await db.TaskDeliveryReviews.AsNoTracking().AnyAsync(x => x.OrganizationId == workspace.OrganizationId &&
            x.TaskId == workspace.WorkItemId && x.QaInstallationId == workspace.AgentInstallationId && x.Status == "Testing" &&
            x.CommitSha == workspace.BaseCommitSha && x.RepositoryId == workspace.RepositoryId, cancellationToken);
        if (qaReview && request.Operation is ("publish" or "verify-pushed")) throw new UnauthorizedAccessException("QA cannot publish source changes.");
        var canonical = await new CanonicalWorkspaceAuthorization(db).AuthorizeAsync(workspace, action ?? WorkspaceAction(request.Operation), workspace.BaseCommitSha, cancellationToken);
        if ((!qaReview && !canonical && !await db.CoreWorkTasks.AsNoTracking().AnyAsync(w => w.Id == workspace.WorkItemId && w.OrganizationId == workspace.OrganizationId &&
            w.AssignmentRevision == workspace.AssignmentRevision && w.AssignedAgentInstallationId == workspace.AgentInstallationId, cancellationToken)) ||
            !await db.AgentInstallations.AsNoTracking().AnyAsync(i => i.Id == workspace.AgentInstallationId && i.IsEnabled &&
                i.BusinessId == workspace.OrganizationId.ToString("D"), cancellationToken))
            throw new UnauthorizedAccessException("Workspace assignment is stale.");
        var work = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.OrganizationId == workspace.OrganizationId && x.Id == workspace.WorkItemId, cancellationToken);
        await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System).RequireIfConfiguredAsync(work, cancellationToken);
        await AuthorizeWorkspaceTeamAsync(workspace, cancellationToken);
        return workspace;
    }

    private async Task AuthorizeWorkspaceTeamAsync(SourceControlWorkspace workspace, CancellationToken cancellationToken)
    {
        if (!await db.TeamRepositoryPolicies.AsNoTracking().AnyAsync(p => p.OrganizationId == workspace.OrganizationId &&
            p.TeamId == workspace.TeamId && p.RepositoryId == workspace.RepositoryId && p.DisabledAt == null, cancellationToken))
            throw new UnauthorizedAccessException("Team repository access has been revoked.");
        var employee = await db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == workspace.OrganizationId &&
            u.AgentInstallationId == workspace.AgentInstallationId && u.IsActive).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(cancellationToken);
        if (employee is null || !await db.TeamMemberships.AsNoTracking().AnyAsync(m => m.OrganizationId == workspace.OrganizationId &&
            m.TeamId == workspace.TeamId && m.OrganizationUserId == employee.Value && m.EndedAt == null, cancellationToken) ||
            !await db.OrganizationTeams.AsNoTracking().AnyAsync(t => t.Id == workspace.TeamId && t.OrganizationId == workspace.OrganizationId &&
                t.ArchivedAt == null, cancellationToken))
            throw new UnauthorizedAccessException("Active membership in the repository team is required.");
    }

}
