using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private sealed record Participant(Guid Employee, Guid Installation, string Name, string Responsibility,
        bool CanAnswer, bool PrivateMessages);

    // Bound discovery to the shared board. Never use display names or a model's selection as authority.
    private async Task<Participant[]> ParticipantsAsync(WorkBoard board, WorkTask ticket, Guid worker, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var required = new[] { WorkItemActions.Read, WorkItemActions.ReadComments, WorkItemActions.Comment };
        var accessible = db.ScopedActionGrants.AsNoTracking().Where(g => g.OrganizationId == board.OrganizationId &&
            g.SubjectKind == GrantSubjectKind.AgentInstallation && g.RevokedAt == null &&
            (g.ExpiresAt == null || g.ExpiresAt > now) && required.Contains(g.Action) &&
            (g.ScopeKind == GrantScopeKind.Organization ||
                g.ScopeKind == GrantScopeKind.Team && board.TeamId != null && g.ScopeId == board.TeamId ||
                g.ScopeKind == GrantScopeKind.Board && g.ScopeId == board.Id ||
                g.ScopeKind == GrantScopeKind.WorkItem && g.ScopeId == ticket.Id))
            .GroupBy(g => g.SubjectId).Where(g => g.Select(x => x.Action).Distinct().Count() == 3).Select(g => g.Key);
        var stages = await db.WorkItemStageAssignments.AsNoTracking()
            .Where(a => a.OrganizationId == board.OrganizationId && a.WorkItemId == ticket.Id && a.AgentInstallationId != null)
            .Select(a => new { a.StageKey, Installation = a.AgentInstallationId!.Value }).ToListAsync(ct);
        var assigned = stages.Select(s => s.Installation).ToArray();
        var candidates = await (from u in db.CoreOrganizationUsers.AsNoTracking()
            join i in db.AgentInstallations on u.AgentInstallationId equals i.Id
            join g in db.AgentInstallationGrants on i.Id equals g.AgentInstallationId
            where u.OrganizationId == board.OrganizationId && u.IsActive && u.ArchivedAt == null && i.IsEnabled &&
                i.BusinessId == board.OrganizationId.ToString() && accessible.Contains(i.Id) &&
                (i.Schedule == null || i.Schedule.IsEnabled)
            orderby i.Id == worker descending, u.Id == board.ManagerOrganizationUserId descending,
                assigned.Contains(i.Id) descending, u.Id
            select new { u.Id, u.DisplayName, Role = u.Role == null ? null : u.Role.Name, Installation = i.Id,
                g.RequiredCapabilitiesJson, g.EventSubscriptionsJson, g.ProvidedCapabilitiesJson }).Take(64).ToListAsync(ct);
        var result = new List<Participant>();
        foreach (var person in candidates)
        {
            var capabilities = JsonSerializer.Deserialize<string[]>(person.RequiredCapabilitiesJson) ?? [];
            if (!capabilities.Contains(Wire.WorkManagementCapabilityNames.ItemCommentsRead) ||
                !capabilities.Contains(Wire.WorkManagementCapabilityNames.ItemComment)) continue;
            var events = JsonSerializer.Deserialize<string[]>(person.EventSubscriptionsJson) ?? [];
            var roles = stages.Where(s => s.Installation == person.Installation).Select(s => s.StageKey).ToList();
            if (person.Id == board.ManagerOrganizationUserId) roles.Add("board manager");
            if (person.Id == ticket.AccountableOrganizationUserId) roles.Add("accountable owner");
            if (person.Role != null) roles.Add(person.Role);
            var offered = JsonSerializer.Deserialize<string[]>(person.ProvidedCapabilitiesJson) ?? [];
            roles.AddRange(offered.Where(c => c != Wire.WorkManagementCapabilityNames.ExecutionRun && c.Length <= 120).Take(4));
            result.Add(new(person.Id, person.Installation, person.DisplayName, string.Join(", ", roles),
                events.Contains(WorkItemDiscussion.Changed) && capabilities.Contains(PlatformCapabilities.LlmChatStream) &&
                capabilities.Contains(WorkItemActions.Read),
                capabilities.Contains(CommunicationCapabilities.ChatCreate) && capabilities.Contains(CommunicationCapabilities.MessageSend)));
        }
        return result.ToArray();
    }

    // Compare retained, independently accepted observations. The same words alone across unrelated
    // tasks or traversals cannot trigger consultation. Only the first stage of rework owns the question.
    internal static ReviewObservation[] Disagreements(WorkStageExecution stage, IReadOnlyList<string> criteria,
        IReadOnlyDictionary<Guid, string> authors)
    {
        var item = stage.ItemExecution!;
        if (stage.Traversal < 1 || criteria.Count == 0 ||
            item.Stages.Any(s => s.Id != stage.Id && s.Traversal == stage.Traversal &&
                WorkReworkPolicy.CompletedOutcome(s) != null)) return [];
        var facts = new List<(Guid Author, ReviewObservation Fact)>();
        foreach (var previous in item.Stages.Where(s => s.Traversal == stage.Traversal - 1 &&
                     s.Status == WorkStageExecutionStatus.Completed))
        {
            if (previous.AgentInstallationId is not { } author ||
                WorkReworkPolicy.CompletedOutcome(previous) is not { Output.ValueKind: JsonValueKind.Object } result ||
                !result.Output.TryGetProperty("criteria", out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !(row.TryGetProperty("criterionText", out var criterion) || row.TryGetProperty("criterion", out criterion)) ||
                    criterion.ValueKind != JsonValueKind.String || !criteria.Contains(criterion.GetString()!) ||
                    !row.TryGetProperty("satisfied", out var met) || met.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !row.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String) continue;
                var detail = evidence.GetString()!;
                facts.Add((author, new(criterion.GetString()!, authors.GetValueOrDefault(author, previous.StageKey), previous.StageKey, met.GetBoolean(),
                    detail.Length > 1400 ? detail[..1400] + "…" : detail)));
            }
        }
        return facts.GroupBy(x => x.Fact.Criterion).SelectMany(group =>
        {
            var yes = group.FirstOrDefault(x => x.Fact.Satisfied);
            var no = group.FirstOrDefault(x => !x.Fact.Satisfied && x.Author != yes.Author);
            return yes.Fact != null && no.Fact != null ? new[] { yes.Fact, no.Fact } : [];
        }).Take(8).ToArray();
    }

    private async Task<Wire.WorkExecutionAssignment> WithCollaborationAsync(WorkBoard board, WorkStageExecution stage,
        Wire.WorkExecutionAssignment work, IReadOnlyList<string> criteria, CancellationToken ct)
    {
        if (work.AgentInstallationId is not Guid worker || board.Kind == WorkBoardKind.Personal ||
            board.OwnerOrganizationUserId != null || board.ArchivedAt != null) return work;
        var people = await ParticipantsAsync(board, stage.ItemExecution!.WorkItem!, worker, ct);
        var self = people.SingleOrDefault(p => p.Installation == worker && p.Employee == work.OrganizationUserId);
        if (self == null) return work;
        var peers = people.Where(p => p.Installation != worker && p.CanAnswer)
            .Select(p => new TicketPeer(p.Employee, p.Name, p.Responsibility)).ToArray();
        var facts = work.Evidence.Any(e => e.Kind == "manager-direction") ? [] :
            Disagreements(stage, criteria, people.ToDictionary(p => p.Installation, p => p.Name));
        if (facts.Length == 0 && peers.Length == 0) return work;
        var context = new TicketDiscussionContext(peers, facts, self.PrivateMessages);
        return work with { Evidence = [.. work.Evidence, new(TicketDiscussionContext.EvidenceKind,
            "Authorized ticket collaborators", JsonSerializer.Serialize(context, JsonOptions), "application/json")] };
    }
}
