using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Analytics;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

internal static class ProjectPortfolioReader
{
    // An open ticket can still be blocked after its sprint ends. Keep it separate from current
    // activity so a running review on another ticket cannot displace the explanation.
    internal static async Task<Dictionary<Guid, ProjectBoardActivity>> ReadBlockersAsync(
        CSweetDbContext db, Guid org, Guid[] readableBoards, CancellationToken token, Guid? viewer = null)
    {
        if (readableBoards.Length == 0) return [];
        var blockers = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org &&
                t.BoardId.HasValue && readableBoards.Contains(t.BoardId.Value) && t.ArchivedAt == null &&
                t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled &&
                (t.Status == WorkTaskStatus.Blocked || !string.IsNullOrWhiteSpace(t.BlockReason)))
            .GroupBy(t => t.Board!.WorkstreamId!.Value)
            .Select(g => g.OrderByDescending(t => t.Status == WorkTaskStatus.Blocked)
                .ThenByDescending(t => t.UpdatedAt).ThenBy(t => t.Id)
                .Select(t => new { Project = t.Board!.WorkstreamId!.Value, t.Id, t.BoardId, t.Identifier, t.Title, t.Status, t.UpdatedAt,
                    Assignee = t.AssignedEmployee!.OrganizationId == org ? t.AssignedEmployee.DisplayName : null,
                    Reason = !string.IsNullOrWhiteSpace(t.BlockReason) ? t.BlockReason :
                        t.TypeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1 ? null : t.WaitingReason
                }).First())
            .ToDictionaryAsync(t => t.Project, t => new ProjectBoardActivity(t.Id, t.BoardId!.Value,
                t.Title, t.Status.ToString(), t.Assignee, Preview(t.Reason), t.UpdatedAt) { Identifier = t.Identifier }, token);
        if (viewer.HasValue)
        {
            var reviews = blockers.Values.Where(t => t.Status == "Blocked").ToDictionary(t => t.Id, t => t.BoardId);
            var progress = await WorkCorrectionProgressReader.ReadAsync(db, org, viewer.Value, reviews, token);
            foreach (var (project, item) in blockers)
                if (progress.TryGetValue(item.Id, out var correction)) blockers[project] = item with { Correction = correction };
        }
        return blockers;
    }

    private static string? Preview(string? reason)
    {
        if (reason is not { Length: > 400 }) return reason;
        var boundary = reason.LastIndexOf(' ', 399);
        return reason[..(boundary >= 300 ? boundary : char.IsHighSurrogate(reason[399]) ? 399 : 400)] + "…";
    }

    internal static async Task<IReadOnlyList<ProjectPortfolioItem>> PopulateAsync(CSweetDbContext db,
        OrganizationUser actor, IReadOnlyList<ProjectPortfolioItem> projects, CancellationToken token)
    {
        if (projects.Count == 0) return [];
        var org = actor.OrganizationId;
        var ids = projects.Select(p => p.Id).ToArray();
        var now = DateTimeOffset.UtcNow;
        var admin = actor.EmployeeType == EmployeeType.Human && actor.ArchivedAt == null &&
            actor.PermissionLevel >= OrganizationPermissionLevel.Manager;
        var provider = await db.GenAiProviderProfiles.AnyAsync(x => x.IsEnabled, token);
        var members = await (from a in db.WorkstreamTeamAssignments.AsNoTracking()
            join m in db.TeamMemberships on a.TeamId equals m.TeamId
            join u in db.CoreOrganizationUsers on m.OrganizationUserId equals u.Id
            where a.OrganizationId == org && ids.Contains(a.WorkstreamId) && a.EndsAt == null &&
                  m.OrganizationId == org && m.EndedAt == null && m.Team!.ArchivedAt == null &&
                  u.OrganizationId == org && u.IsActive && u.ArchivedAt == null
            orderby u.DisplayName, u.Id
            select new { a.WorkstreamId, a.TeamId, u.Id, u.DisplayName, Role = m.TeamRole!.Name ?? u.Role!.Name }).ToListAsync(token);

        var allowed = await ProjectBoardAccess.ReadBoardPermissionsAsync(db, actor, token);
        var boards = await db.WorkBoards.AsNoTracking().Where(b => b.OrganizationId == org &&
            b.Kind == WorkBoardKind.Standard && b.ArchivedAt == null && b.WorkstreamId.HasValue && ids.Contains(b.WorkstreamId.Value))
            .Select(b => new { b.Id, Project = b.WorkstreamId!.Value }).ToListAsync(token);
        var readable = boards.Where(b => allowed(b.Id, WorkBoardActions.Read) && allowed(b.Id, WorkSprintActions.Read) &&
            allowed(b.Id, WorkItemActions.Read)).ToDictionary(b => b.Id, b => b.Project);
        var boardIds = readable.Keys.ToArray();
        var blockers = await ReadBlockersAsync(db, org, boardIds, token, actor.Id);
        var sprints = await db.WorkSprints.AsNoTracking().Where(s => s.OrganizationId == org && boardIds.Contains(s.BoardId) &&
            (s.Status == WorkSprintStatus.Active || s.Status == WorkSprintStatus.Paused || s.Status == WorkSprintStatus.AwaitingAcceptance))
            .OrderByDescending(s => s.Status == WorkSprintStatus.Active).ThenByDescending(s => s.StartedAt).ThenBy(s => s.Id)
            .ToListAsync(token);
        var sprintIds = sprints.Select(s => s.Id).ToArray();
        var currentBoards = sprints.Select(s => s.BoardId).Distinct().ToArray();
        var acceptance = await SprintAcceptance.ReadBoardsAsync(db, org, currentBoards, token, includeCards: true);
        var linked = sprints.SelectMany(s => acceptance[s.BoardId].TicketsFor(s.Id)).ToArray();
        var executionBoards = currentBoards.Where(id => allowed(id, WorkOrchestrationActions.Read)).ToArray();
        var scope = db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org && t.BoardId.HasValue &&
            currentBoards.Contains(t.BoardId.Value) && t.ArchivedAt == null && t.Status != WorkTaskStatus.Cancelled &&
            (t.IsExecutable || t.TypeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1) &&
            (t.SprintId != null && sprintIds.Contains(t.SprintId.Value) && t.BoardId == t.Sprint!.BoardId ||
             t.SprintId == null && !t.IsExecutable && linked.Contains(t.Id)));
        // Read placement and stage assignment together. A queued review can already occupy its
        // review column while the underlying task is still Ready and assigned to the author.
        var items = await (from t in scope
            join c in db.WorkBoardColumns on new { t.BoardId, t.BoardColumnId }
                equals new { BoardId = (Guid?)c.BoardId, BoardColumnId = (Guid?)c.Id } into columns
            from column in columns.DefaultIfEmpty()
            join s in WorkBoardCardOwner.CurrentStages(db, org) on new { t.BoardId, t.SprintId, t.Id }
                equals new { BoardId = (Guid?)s.ItemExecution!.SprintExecution!.BoardId,
                    SprintId = (Guid?)s.ItemExecution.SprintExecution.SprintId, Id = s.ItemExecution.WorkItemId } into stages
            from stage in stages.DefaultIfEmpty()
            orderby column == null ? int.MaxValue : column.Position, t.BoardRank, t.Id
            select new
            {
                t.Id, t.Identifier, t.Title, t.Status, t.BlockReason, t.SprintId, BoardId = t.BoardId!.Value,
                Points = t.IsExecutable ? t.EstimatePoints : null,
                Unmet = t.Dependencies.Any(d => d.DependsOnWorkItem == null ||
                    d.DependsOnWorkItem.OrganizationId != org || d.DependsOnWorkItem.BoardId != t.BoardId ||
                    d.DependsOnWorkItem.ArchivedAt != null || d.DependsOnWorkItem.Status != WorkTaskStatus.Completed),
                ExecutionBlocked = executionBoards.Contains(t.BoardId!.Value) && db.WorkItemExecutions.Any(e =>
                    e.WorkItemId == t.Id && e.Status == WorkItemExecutionStatus.Blocked &&
                    e.SprintExecution!.OrganizationId == org && e.SprintExecution.BoardId == t.BoardId &&
                    e.SprintExecution.SprintId == t.SprintId && (e.SprintExecution.Status == WorkSprintExecutionStatus.Active ||
                        e.SprintExecution.Status == WorkSprintExecutionStatus.Paused)),
                Description = t.Description.Length > 240 ? t.Description.Substring(0, 240) + "…" : t.Description,
                Column = column == null ? null : new ProjectTicketColumn(column.Id, column.Name, column.Category.ToString()),
                Owner = stage == null
                    ? new WorkBoardCardOwner(t.AssignedEmployeeId, t.AssignedAgentInstallationId, t.AssignedWorkerId, null)
                    : WorkBoardCardOwner.ForStage(stage.OrganizationUserId, stage.AgentInstallationId, stage.PrincipalKind)
            }).ToListAsync(token);
        var owners = await WorkBoardCardOwner.ResolveAsync(db, org, items.ToDictionary(t => t.Id, t => t.Owner), token);

        // Group in SQL. Each call contributes once to the project and at most once to a current sprint.
        // Plan/overhead calls outside the current ticket window stay in the project total.
        var usage = new Dictionary<(Guid Project, Guid? Ticket), ProjectUsage>();
        if (admin)
        {
            var windows = scope.Where(t => t.IsExecutable).Select(t => new { t.Id, t.Sprint!.StartedAt, t.Board!.WorkstreamId });
            var measures = await (from c in db.AgentRunLogs.ProviderCalls()
                where c.OrganizationId == org && c.WorkstreamId != null && ids.Contains(c.WorkstreamId.Value) &&
                    c.InvocationKind != "benchmark-evaluation"
                join ticket in windows on c.WorkItemId equals ticket.Id into matches
                from m in matches.DefaultIfEmpty()
                group c by new { Project = c.WorkstreamId!.Value,
                    Ticket = m.WorkstreamId == c.WorkstreamId && m.StartedAt != null &&
                        (c.ProviderStartedAt ?? c.StartedAt) >= m.StartedAt ? c.WorkItemId : null } into calls
                select new
                {
                    calls.Key.Project, calls.Key.Ticket,
                    Calls = calls.LongCount(),
                    Input = calls.Sum(x => x.ReportedInputTokens ?? x.TokenInputCount ?? 0L),
                    Output = calls.Sum(x => x.ReportedOutputTokens ?? x.TokenOutputCount ?? 0L),
                    Missing = calls.LongCount(x => (x.ReportedInputTokens == null && x.TokenInputCount == null) ||
                        (x.ReportedOutputTokens == null && x.TokenOutputCount == null)),
                    Unpriced = calls.LongCount(x => x.EstimatedCostLowUsd == null || x.EstimatedCostHighUsd == null),
                    Low = calls.Sum(x => x.EstimatedCostHighUsd == null ? 0m : x.EstimatedCostLowUsd ?? 0m),
                    High = calls.Sum(x => x.EstimatedCostLowUsd == null ? 0m : x.EstimatedCostHighUsd ?? 0m)
                }).ToListAsync(token);
            foreach (var m in measures)
                usage[(m.Project, m.Ticket)] = new(m.Calls, m.Input, m.Output, m.Missing, m.Unpriced, m.Low, m.High);
        }
        var byProject = usage.ToLookup(x => x.Key.Project, x => x.Value);
        var bySprint = items.ToLookup(x => (x.BoardId, x.SprintId ?? acceptance[x.BoardId].SprintFor(x.Id)));
        var current = new Dictionary<Guid, List<ProjectSprint>>();
        foreach (var sprint in sprints)
        {
            var project = readable[sprint.BoardId];
            var tickets = bySprint[(sprint.BoardId, sprint.Id)].Select(t => new ProjectTicket(t.Id, t.Identifier, t.Title,
                t.Description, t.Status.ToString(), owners[t.Id].DisplayName, t.Points,
                t.Status == WorkTaskStatus.Completed ? null : t.BlockReason, usage.GetValueOrDefault((project, t.Id)))
            {
                Column = t.Column,
                Hold = WorkDependencyStatus.Hold(t.Status.ToString(), t.BlockReason, t.Unmet, t.ExecutionBlocked)
            }).ToList();
            WorkSprintForecastResponse? forecast = null;
            if (sprint.Status == WorkSprintStatus.Active && tickets.Count != 0 && allowed(sprint.BoardId, WorkSprintActions.ReadReports))
            {
                var report = await WorkSprintReportBuilder.BuildAsync(db, org, sprint.BoardId, token);
                if (report.ActiveForecast?.SprintId == sprint.Id) forecast = report.ActiveForecast;
            }
            if (!current.TryGetValue(project, out var list)) current[project] = list = [];
            list.Add(new(sprint.Id, sprint.BoardId, sprint.Name, sprint.Status.ToString(), sprint.Goal, tickets,
                forecast, admin && sprint.StartedAt.HasValue ? Total(tickets.Select(t => t.Usage).OfType<ProjectUsage>()) : null));
        }

        var betweenBoards = readable.Where(b => !current.ContainsKey(b.Value)).Select(b => b.Key).ToArray();
        var transitions = betweenBoards.Length == 0 ? [] : await ReadTransitionsAsync(db, org, betweenBoards, token);
        var reviews = admin && actor.IsActive && actor.PermissionLevel == OrganizationPermissionLevel.Owner
            ? await ReadSoftwareReviewsAsync(db, org, ids, token) : new Dictionary<Guid, ProjectSoftwareReview>();

        var documents = await db.CoreArtifacts.AsNoTracking().Where(a => a.OrganizationId == org && a.WorkstreamId != null &&
            ids.Contains(a.WorkstreamId.Value) && a.ArchivedAt == null && a.AcceptedRevisionId != null &&
            a.DocumentType != ArtifactDocumentTypes.ProjectIcon && (admin || db.ScopedActionGrants.Any(g =>
                g.OrganizationId == org && g.SubjectKind == GrantSubjectKind.OrganizationUser && g.SubjectId == actor.Id &&
                g.ScopeKind == GrantScopeKind.Artifact && g.ScopeId == a.Id && g.Action == ArtifactActions.Read &&
                g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now))))
            .GroupBy(a => a.WorkstreamId).Select(g => g.OrderByDescending(a => a.UpdatedAt).ThenBy(a => a.Id)
                .Select(a => new { a.WorkstreamId, a.Id, a.Title }).First()).ToListAsync(token);
        var buildProjects = await db.Set<PipelineRun>().Where(r => ids.Contains(r.WorkstreamId) && r.Status == "Succeeded" &&
            r.BuildId != null).Select(r => r.WorkstreamId).Distinct().ToListAsync(token);
        var receipts = await db.WorkOutcomeRecords.AsNoTracking().Where(r => r.OrganizationId == org &&
            ids.Contains(r.WorkstreamId) && (r.Key == WorkOutcomeService.AcceptanceKey || r.Key == WorkOutcomeService.ReviewKey))
            .Select(r => new { r.WorkstreamId, r.Revision, r.Key, r.CreatedAt }).ToListAsync(token);
        var result = new List<ProjectPortfolioItem>();
        foreach (var p in projects)
        {
            var doc = documents.FirstOrDefault(d => d.WorkstreamId == p.Id);
            var build = p.LatestBuildStatus != null || buildProjects.Contains(p.Id)
                ? (await ProjectBuildCatalog.ReadAsync(db, org, p.Id, token, latestOnly: true)).FirstOrDefault() : null;
            result.Add(p with
            {
                VerifiedDeliveryAt = receipts.FirstOrDefault(r => r.WorkstreamId == p.Id &&
                    r.Revision == p.Revision && r.Key == WorkOutcomeService.AcceptanceKey)?.CreatedAt,
                DeliveryNeedsReview = receipts.Any(r => r.WorkstreamId == p.Id &&
                    r.Revision == p.Revision && r.Key == WorkOutcomeService.ReviewKey),
                CanChangeIcon = actor.EmployeeType == EmployeeType.Human && actor.ArchivedAt == null &&
                    (admin || actor.Id == p.AccountableManagerOrganizationUserId),
                HasGenAiProvider = provider, Usage = admin ? Total(byProject[p.Id]) : null,
                HasRestrictedBoards = boards.Any(b => b.Project == p.Id && !readable.ContainsKey(b.Id)),
                Sprints = current.GetValueOrDefault(p.Id) ?? [], LatestBuild = build,
                Blocker = blockers.GetValueOrDefault(p.Id),
                BetweenSprints = transitions.GetValueOrDefault(p.Id), SoftwareReview = reviews.GetValueOrDefault(p.Id),
                LatestDocumentId = doc?.Id, LatestDocumentTitle = doc?.Title,
                Members = members.Where(m => m.WorkstreamId == p.Id).GroupBy(m => m.Id)
                    .Select(group => new ProjectMember(group.Key, group.First().DisplayName, group.First().Role)
                    {
                        TeamIds = group.Select(m => m.TeamId).Distinct().ToArray()
                    }).ToList()
            });
        }
        return result;
    }

    internal static async Task<Dictionary<Guid, ProjectSprintTransition>> ReadTransitionsAsync(
        CSweetDbContext db, Guid org, Guid[] boardIds, CancellationToken token)
    {
        // Return only the nearest milestones and one current ticket per project, even across multiple boards.
        var sprints = db.WorkSprints.AsNoTracking().Where(s => s.OrganizationId == org && boardIds.Contains(s.BoardId));
        var last = await sprints.Where(s => s.Status == WorkSprintStatus.Completed)
            .GroupBy(s => s.Board!.WorkstreamId!.Value)
            .Select(g => g.OrderByDescending(s => s.CompletedAt ?? s.UpdatedAt).ThenBy(s => s.Id)
                .Select(s => new { Project = s.Board!.WorkstreamId!.Value, s.Id, s.BoardId, s.Name, s.CompletedAt }).First())
            .ToDictionaryAsync(s => s.Project, s => new ProjectCompletedSprint(s.Id, s.BoardId, s.Name, s.CompletedAt), token);
        var next = await sprints.Where(s => s.Status == WorkSprintStatus.Planned)
            .GroupBy(s => s.Board!.WorkstreamId!.Value)
            .Select(g => g.OrderBy(s => s.StartsAt == null).ThenBy(s => s.StartsAt)
                .ThenBy(s => s.Sequence ?? int.MaxValue).ThenBy(s => s.CreatedAt).ThenBy(s => s.Id)
                .Select(s => new { Project = s.Board!.WorkstreamId!.Value, s.Id, s.BoardId, s.Name,
                    Tickets = db.CoreWorkTasks.Count(t => t.OrganizationId == org && t.BoardId == s.BoardId &&
                        t.SprintId == s.Id && t.ArchivedAt == null && t.IsExecutable && t.Status != WorkTaskStatus.Cancelled) }).First())
            .ToDictionaryAsync(s => s.Project, s => new ProjectPlannedSprint(s.Id, s.BoardId, s.Name, s.Tickets), token);

        // Acceptance and review tickets can be non-executable containers outside sprint scope.
        // Ready/backlog alone is not evidence that someone is working.
        var activity = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org &&
                t.BoardId.HasValue && boardIds.Contains(t.BoardId.Value) && t.ArchivedAt == null &&
                (t.SprintId == null || t.Sprint!.BoardId == t.BoardId && t.Sprint.OrganizationId == org &&
                    t.Sprint.Status == WorkSprintStatus.Planned) &&
                (t.Status == WorkTaskStatus.Running || t.Status == WorkTaskStatus.WaitingForApproval ||
                 t.Status == WorkTaskStatus.Blocked || t.Status == WorkTaskStatus.Failed || t.Status == WorkTaskStatus.Assigned))
            .GroupBy(t => t.Board!.WorkstreamId!.Value)
            .Select(g => g.OrderByDescending(t => t.Status == WorkTaskStatus.Running)
                .ThenByDescending(t => t.Status == WorkTaskStatus.WaitingForApproval)
                .ThenByDescending(t => t.UpdatedAt).ThenBy(t => t.Id)
                .Select(t => new { Project = t.Board!.WorkstreamId!.Value, t.Id, t.BoardId, t.Title, t.Status, t.UpdatedAt,
                    Assignee = t.AssignedEmployee!.OrganizationId == org ? t.AssignedEmployee.DisplayName : null,
                    Reason = t.Status == WorkTaskStatus.Running || t.Status == WorkTaskStatus.Assigned ? null :
                        t.BlockReason ?? (t.TypeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1
                            ? null : t.WaitingReason) }).First())
            .ToDictionaryAsync(t => t.Project, t => new ProjectBoardActivity(t.Id, t.BoardId!.Value, t.Title,
                t.Status.ToString(), t.Assignee, Preview(t.Reason), t.UpdatedAt), token);
        return last.Keys.Union(next.Keys).Union(activity.Keys).ToDictionary(id => id, id =>
            new ProjectSprintTransition(last.GetValueOrDefault(id), next.GetValueOrDefault(id), activity.GetValueOrDefault(id)));
    }

    private static async Task<Dictionary<Guid, ProjectSoftwareReview>> ReadSoftwareReviewsAsync(
        CSweetDbContext db, Guid org, Guid[] ids, CancellationToken token)
    {
        // A request alone doesn't prove compute is blocked. Match the operation and current environment generation.
        var pending = await db.Set<ProjectSoftware>().AsNoTracking()
            .Where(r => r.OrganizationId == org && ids.Contains(r.WorkstreamId) && r.State == "Pending")
            .Select(r => new { r.WorkstreamId, r.Requester,
                Name = db.CoreOrganizationUsers.Where(u => u.OrganizationId == org && u.AgentInstallationId == r.Requester)
                    .Select(u => u.DisplayName).FirstOrDefault(),
                Blocked = db.ComputeOperations.Any(o => o.OrganizationId == org && o.Id == r.OperationId &&
                    o.Status == "Blocked" && o.FailureCode == "software-approval-required" &&
                    db.ComputeEnvironments.Any(e => e.OrganizationId == org && e.Id == o.EnvironmentId &&
                        e.WorkstreamId == r.WorkstreamId && e.Generation == o.Generation && e.TeardownConfirmedAt == null))
            }).ToListAsync(token);
        return pending.GroupBy(r => r.WorkstreamId).ToDictionary(g => g.Key, g => new ProjectSoftwareReview(
            g.Count(), g.Select(r => r.Requester).Distinct().Count() == 1 ? g.First().Name : null, g.Any(r => r.Blocked)));
    }

    private static ProjectUsage Total(IEnumerable<ProjectUsage> rows) => rows.Aggregate(
        new ProjectUsage(0, 0, 0, 0, 0, 0, 0), (a, b) => new(a.Calls + b.Calls, a.Input + b.Input,
            a.Output + b.Output, a.MissingTokens + b.MissingTokens, a.MissingPrices + b.MissingPrices,
            a.LowUsd + b.LowUsd, a.HighUsd + b.HighUsd));
}
