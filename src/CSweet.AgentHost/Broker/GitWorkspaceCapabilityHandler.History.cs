using CSweet.Agent.SDK;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed partial class GitWorkspaceCapabilityHandler
{
    private async Task<GitHistoryResult> ReadGitHistoryAsync(Guid org, Guid installation, AuthorizedAgentGrant grant,
        GitHistoryQuery query, CancellationToken ct)
    {
        query.Validate();
        var scope = query.Assignment;
        var readAction = scope.PublicationId.HasValue ? GitMergeCapabilities.Review : GitWorkspaceCapabilities.Inspect;
        if (!grant.RequestedCapabilities.Contains(readAction))
            throw new UnauthorizedAccessException("Git history also requires the applicable source read capability.");
        if (deliveryHost is null) throw new InvalidOperationException("The trusted history reader is unavailable.");
        var item = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.OrganizationId == org &&
            t.Id == scope.WorkItemId && t.ArchivedAt == null && t.AssignmentRevision == scope.AssignmentRevision &&
            t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled, ct);
        if (item?.BoardId is not { } boardId) throw new UnauthorizedAccessException("The ticket assignment is no longer active.");

        var current = await (from stage in db.WorkStageExecutions.AsNoTracking()
            join execution in db.WorkItemExecutions on stage.ItemExecutionId equals execution.Id
            join sprint in db.WorkSprintExecutions on execution.SprintExecutionId equals sprint.Id
            join board in db.WorkBoards on sprint.BoardId equals board.Id
            join employee in db.CoreOrganizationUsers on stage.OrganizationUserId equals employee.Id
            where sprint.OrganizationId == org && sprint.BoardId == boardId && sprint.Status == WorkSprintExecutionStatus.Active &&
                board.OrganizationId == org && board.ArchivedAt == null &&
                employee.OrganizationId == org && employee.IsActive && employee.ArchivedAt == null && employee.AgentInstallationId == installation &&
                execution.WorkItemId == item.Id && execution.Status == WorkItemExecutionStatus.Running &&
                stage.StageKey == execution.CurrentStageKey && stage.Traversal == execution.Traversal &&
                stage.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation && stage.AgentInstallationId == installation &&
                (stage.StageType == WorkOrchestrationStageType.AgentExecution || stage.StageType == WorkOrchestrationStageType.MemberExecution) &&
                stage.Status == WorkStageExecutionStatus.Running &&
                stage.Attempts.Any(a => a.AgentWorkItemId != null &&
                    (a.Status == WorkExecutionAttemptStatus.Running || a.Status == WorkExecutionAttemptStatus.Pending))
            select new { stage.StageKey, SprintId = sprint.Id, EmployeeId = employee.Id, board.WorkstreamId }).SingleOrDefaultAsync(ct);
        var active = current?.StageKey;
        var planned = !string.IsNullOrWhiteSpace(item.DeliverySpecificationJson) &&
            System.Text.Json.JsonSerializer.Deserialize<WorkItemDeliverySpecification>(item.DeliverySpecificationJson, JsonOptions)?.DeliveryPlanId != null;
        if (planned || active is not null || await db.WorkItemExecutions.AnyAsync(x => x.WorkItemId == item.Id, ct))
        {
            if (current is null) throw new UnauthorizedAccessException("Assigned history requires the current active stage.");
            var now = DateTimeOffset.UtcNow;
            if (!await db.ScopedActionGrants.AnyAsync(g => g.OrganizationId == org && g.SubjectId == installation &&
                g.SubjectKind == GrantSubjectKind.AgentInstallation && g.ScopeKind == GrantScopeKind.WorkItem && g.ScopeId == item.Id &&
                g.Action == GitWorkspaceCapabilities.History && g.GrantedBySubjectKind == GrantSubjectKind.AutomationIdentity &&
                g.GrantedBySubjectId == current.SprintId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now), ct))
                throw new UnauthorizedAccessException("The current sprint has no active history grant for this assignment.");
            if (current.WorkstreamId.HasValue)
                await new ProjectWorkPolicy(db, TimeProvider.System).RequireAsync(org, current.EmployeeId, boardId, ct);
        }

        SourceControlRepository repository;
        string? assigned;
        if (scope.PublicationId is { } publicationId)
        {
            if (active is not ("technical-review" or "quality"))
                throw new UnauthorizedAccessException("Only the active reviewer may inspect this candidate.");
            var reviewer = await RequireMergeReviewerAsync(org, installation, item.Id, scope.AssignmentRevision, readAction, ct);
            var publication = await LatestPublicationAsync(org, item.Id, scope.AssignmentRevision, ct);
            if (publication.Id != publicationId || publication.CommitSha != scope.ExpectedCommitSha)
                throw new UnauthorizedAccessException("The reviewed publication has changed.");
            repository = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection)
                .SingleAsync(r => r.Id == publication.RepositoryId && r.OrganizationId == org, ct);
            if (!await db.TeamRepositoryPolicies.AnyAsync(p => p.OrganizationId == org && p.TeamId == reviewer.TeamId &&
                p.RepositoryId == repository.Id && p.DisabledAt == null, ct))
                throw new UnauthorizedAccessException("The team repository grant is no longer active.");
            if (planned)
            {
                var (plan, story) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
                if (story?.RepositoryId != repository.Id || story.SourceBranch != publication.TargetBranch)
                    throw new UnauthorizedAccessException("The publication is outside its authorized target.");
                var binding = new WorkDeliveryBranchBinding(repository.Id, WorkExecutionScopes.Task, item.Id,
                    publication.TicketBranch, publication.TargetBranch);
                var heads = await deliveryHost.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding,
                    "inspect", $"history:{publication.Id:N}"), ct);
                if (heads.Error is not null || heads.SourceCommitSha != publication.CommitSha || heads.TargetCommitSha != scope.ExpectedTargetSha)
                    throw new UnauthorizedAccessException("The review inputs changed. Refresh the review.");
            }
            assigned = publication.CommitSha;
        }
        else if (scope.WorkspaceId is { } workspaceId)
        {
            var context = await RequireWorkspaceContextAsync(org, installation, workspaceId, scope.AssignmentRevision, readAction, ct);
            if (context.Workspace.WorkItemId != item.Id || context.Workspace.Status is not
                (SourceControlWorkspaceStatus.Ready or SourceControlWorkspaceStatus.Published) ||
                active is not (null or "development" or "specialist-execution" or "quality" or ReviewVerification.Stage))
                throw new UnauthorizedAccessException("The workspace is outside the current assignment.");
            repository = context.Repository;
            assigned = context.Workspace.BaseCommitSha;
        }
        else
        {
            if (active != "quality" || !planned)
                throw new UnauthorizedAccessException("Workspace-free reads require active QA of an integrated commit.");
            var context = await RequireAssignmentContextAsync(org, installation, item.Id, scope.AssignmentRevision, readAction, ct);
            if (!context.IsQualityReview || context.ExpectedCommitSha != item.MergeCommitSha)
                throw new UnauthorizedAccessException("The QA revision changed.");
            repository = context.Repository;
            assigned = context.ExpectedCommitSha;
        }
        if (assigned != scope.ExpectedCommitSha || repository.ArchivedAt != null || repository.Status != SourceControlRepositoryStatus.Ready ||
            repository.Connection is not { Status: SourceControlConnectionStatus.Connected } connection)
            throw new UnauthorizedAccessException("The assigned snapshot is no longer available.");
        var request = new GitHistoryReadRequest(org, repository.Id, assigned, assigned, repository.DefaultBranch)
        {
            Query = new(query.Operation, query.Path, query.StartLine, query.LineCount, query.CommitSha, query.Offset)
        };
        var page = connection.Provider switch
        {
            SourceControlProvider.InternalGit => await deliveryHost.ReadInternalHistoryAsync(request, ct),
            SourceControlProvider.GitHub when connection.SourceAccessInstallationId is > 0 &&
                long.TryParse(repository.ExternalRepositoryId, out var external) && external > 0 =>
                await deliveryHost.ReadGitHubHistoryAsync(new(connection.SourceAccessInstallationId.Value, external,
                    repository.Owner, repository.Name, request), ct),
            _ => throw new InvalidOperationException("Assigned history is unavailable for this repository.")
        };
        if (page.RepositoryId != repository.Id || page.AssignedCommitSha != assigned || page.PublicationCommitSha != assigned ||
            page.Details is not { } details || details.Path != query.Path ||
            !string.Equals(details.CommitSha, query.CommitSha ?? assigned, StringComparison.OrdinalIgnoreCase) ||
            details.Lines.Count > query.LineCount || details.Patch?.Length > 12000)
            throw new InvalidOperationException("The history response does not match the assigned request.");
        var commits = (query.Operation == "show" ? [details.CommitSha] : details.Lines.Select(l => l.CommitSha).Distinct().ToArray());
        var tickets = await WorkOrchestrator.LinkedTicketsAsync(db, org, boardId, installation, repository.Id, commits, ct);
        return new(assigned, details.CommitSha, details.Path,
            details.Lines.Select(l => new GitBlameLine(l.Line, l.OriginalLine, l.CommitSha, l.Subject, l.Text, l.Truncated)).ToArray(),
            details.Message, details.Parents, details.Patch, details.NextOffset, details.MessageTruncated, tickets);
    }
}
