using System.Text.Json;
using CSweet.Contracts.SourceControl;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private async Task<Shared.WorkExecutionAssignment> IncludeConflictContextAsync(WorkStageExecution stage,
        WorkStageExecution conflict, Shared.WorkExecutionAssignment assignment,
        TaskIntegrationWorkActionExecutor.CheckedPair? check, CancellationToken ct)
    {
        var item = stage.ItemExecution!.WorkItem!;
        if (stage.StageKey == "quality" && item.MergeCommitSha is { } merged &&
            stage.ItemExecution.Stages.SingleOrDefault(s => s.Traversal == stage.Traversal &&
                s.StageKey == "technical-review" && s.LastOutcomeCode == "approved") is { } review &&
            await LastMergeCheckAsync(review, ct) is { Resolution: not null } prior &&
            await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.OrganizationId == item.OrganizationId &&
                r.WorkItemId == item.Id && r.PublicationId == prior.PublicationId && r.SourceCommitSha == prior.Source &&
                r.TargetCommitSha == prior.Target && r.Status == "Completed" && r.CandidateCommitSha == merged, ct))
            check = prior;

        var evidence = assignment.Evidence.ToList();
        if (check?.Resolution is not null)
            evidence.Add(new(Shared.ReviewVerification.HistoryKind, "Conflict resolution scope",
                JsonSerializer.Serialize(check, JsonOptions), "application/json"));

        // Never trust an author-supplied outcome to select ticket data. Resolve exact
        // publication identities in the current board, and check this recipient's grants.
        if (assignment.AgentInstallationId is { } recipient &&
            WorkReworkPolicy.CompletedOutcome(conflict) is { OutcomeCode: "integration_conflicts", Output: var output } &&
            output.ValueKind == JsonValueKind.Object &&
            output.TryGetProperty("repositoryId", out var repo) && repo.ValueKind == JsonValueKind.String && repo.TryGetGuid(out var repositoryId) &&
            output.TryGetProperty("origins", out var blame) && blame.Deserialize<DeliveryConflictOrigin[]>(JsonOptions) is { Length: > 0 } origins)
        {
            var tickets = await LinkedTicketsAsync(db, item.OrganizationId, assignment.BoardId, recipient, repositoryId,
                origins.Select(o => o.CommitSha).Distinct().ToArray(), ct);
            var kind = stage.StageKey == "technical-review" ? Shared.ReviewVerification.HistoryKind : CSweet.Agent.SDK.WorkInputRequest.EvidenceKind;
            evidence.Add(new(kind, "Git blame and linked tickets (historical context only)",
                JsonSerializer.Serialize(new { origins, tickets }, JsonOptions), "application/json"));
        }
        return assignment with { Evidence = evidence };
    }

    public static async Task<IReadOnlyList<CSweet.Agent.SDK.GitHistoryTicket>> LinkedTicketsAsync(
        CSweet.Infrastructure.Persistence.CSweetDbContext db, Guid organizationId, Guid boardId, Guid recipient, Guid repositoryId,
        string[] commits, CancellationToken ct)
    {
        var links = await (from p in db.SourceControlPublications.AsNoTracking()
            join w in db.SourceControlWorkspaces on p.WorkspaceId equals w.Id
            join t in db.CoreWorkTasks on w.WorkItemId equals t.Id
            where p.OrganizationId == organizationId && p.RepositoryId == repositoryId &&
                w.OrganizationId == organizationId && w.RepositoryId == repositoryId &&
                t.OrganizationId == organizationId && t.BoardId == boardId &&
                t.ArchivedAt == null && commits.Contains(p.CommitSha)
            select new { p.CommitSha, t.Id }).Distinct().ToListAsync(ct);
        var authorization = new ScopedActionAuthorizationService(db);
        var board = await WorkResourceAuthorization.AuthorizeBoardAsync(db, authorization, organizationId,
            GrantSubjectKind.AgentInstallation, recipient, WorkItemActions.Read, boardId, ct);
        var tickets = new List<CSweet.Agent.SDK.GitHistoryTicket>();
        foreach (var group in links.GroupBy(x => x.CommitSha).Where(g => g.Count() == 1).Take(8))
        {
            var link = group.Single();
            if (!board.Allowed && !(await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.AgentInstallation,
                recipient, WorkItemActions.Read, GrantScopeKind.WorkItem, link.Id, ct)).Allowed) continue;
            var ticket = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == organizationId &&
                t.BoardId == boardId && t.Id == link.Id && t.ArchivedAt == null)
                .Select(t => new { t.Id, t.Identifier, t.Title, t.Description }).SingleOrDefaultAsync(ct);
            if (ticket is null) continue;
            tickets.Add(new(link.CommitSha, ticket.Id, ticket.Identifier, ticket.Title,
                string.Concat((ticket.Description ?? "").EnumerateRunes().Take(400))));
        }
        return tickets;
    }
}
