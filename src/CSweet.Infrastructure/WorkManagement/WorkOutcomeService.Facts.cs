using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    // Batch all dependency reads for this page/diff. A historical link is never itself evidence.
    private async Task<Facts> FactsAsync(Workstream project, IReadOnlyCollection<WorkOutcomeCoverage> links, CancellationToken ct)
    {
        var org = project.OrganizationId;
        var result = new Facts(clock.GetUtcNow());
        if (links.Count == 0) return result;
        var decisions = links.Where(x => x.Decision != null).Select(x => x.Decision!.DecisionId).ToArray();
        var executions = links.SelectMany(x => x.Proofs ?? []).Where(x => x != null).Select(x => x.ExecutionId).ToArray();
        var issues = links.SelectMany(x => x.IssueIds ?? []).ToArray();
        var findings = links.SelectMany(x => x.FindingIds ?? []).ToArray();
        var items = links.SelectMany(x => x.WorkItemIds ?? []).ToArray();
        var proposals = links.SelectMany(x => x.ProposalSessionIds ?? []).ToArray();
        if (decisions.Length > 0)
            result.Decisions = await db.WorkstreamDecisions.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.WorkstreamId == project.Id && decisions.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        if (issues.Length > 0)
            result.Issues = await db.WorkIssueCases.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.WorkstreamId == project.Id && issues.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Status, ct);
        if (findings.Length > 0)
            result.Findings = await db.Set<WorkDeliveryFinding>().AsNoTracking().Where(x => x.OrganizationId == org &&
                x.Plan!.OrganizationId == org && x.Plan.WorkstreamId == project.Id && findings.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Status, ct);
        if (items.Length + proposals.Length > 0)
        {
            var work = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org && t.Board!.OrganizationId == org &&
                t.Board.WorkstreamId == project.Id && t.ArchivedAt == null && (items.Contains(t.Id) ||
                t.ProposalCoordinationSessionId.HasValue && proposals.Contains(t.ProposalCoordinationSessionId.Value)))
                .Select(t => new { t.Id, t.ProposalCoordinationSessionId, t.Status, t.AssignedEmployeeId }).ToListAsync(ct);
            foreach (var task in work)
            {
                result.Items[task.Id] = (task.Status, task.AssignedEmployeeId);
                if (task.ProposalCoordinationSessionId is Guid session) result.Proposals.Add(session);
            }
        }
        var revisions = links.Where(x => x.Source != null).Select(x => x.Source!.RevisionId).ToHashSet();
        if (executions.Length > 0)
        {
            result.Executions = await db.WorkDeliveryExecutions.AsNoTracking().AsSplitQuery()
                .Include(x => x.Plan).Include(x => x.Promotions).Include(x => x.Stages).ThenInclude(s => s.Attempts)
                .Where(x => executions.Contains(x.Id) && x.Plan!.OrganizationId == org && x.Plan.WorkstreamId == project.Id)
                .ToDictionaryAsync(x => x.Id, ct);
            foreach (var execution in result.Executions.Values)
                foreach (var doc in TryRead<WorkDeliveryCandidate>(execution.CandidateJson)?.Documents ?? [])
                    if (doc is not null) revisions.Add(doc.RevisionId);
        }
        if (revisions.Count > 0)
        {
            var docs = await db.ArtifactRevisions.AsNoTracking().Where(r => r.OrganizationId == org && revisions.Contains(r.Id) &&
                r.Artifact!.OrganizationId == org && r.Artifact.WorkstreamId == project.Id && r.Artifact.ArchivedAt == null &&
                (r.Artifact.AcceptedRevisionId == r.Id && r.Status == ArtifactRevisionStatus.Accepted ||
                 r.Artifact.SubmittedRevisionId == r.Id && r.Artifact.LatestRevisionId == r.Id &&
                 r.Artifact.DocumentStatus == ArtifactDocumentStatus.InReview && r.Status == ArtifactRevisionStatus.Submitted))
                .Select(r => new { r.Id, r.ArtifactId, r.ContentSha256, r.CreatedByOrganizationUserId, r.Status }).ToArrayAsync(ct);
            foreach (var doc in docs)
            {
                var reference = new WorkApprovedSource(doc.ArtifactId, doc.Id, doc.ContentSha256);
                if (doc.Status == ArtifactRevisionStatus.Accepted)
                    result.Documents[reference] = doc.CreatedByOrganizationUserId;
                else
                    result.PendingDocuments.Add(reference);
            }
        }
        return result;
    }

    private static T? TryRead<T>(string? json) where T : class
    {
        try { return json is null ? null : Decode<T>(json); }
        catch (JsonException) { return null; }
    }

    private sealed partial class Facts(DateTimeOffset now)
    {
        public readonly Dictionary<Guid, string> Stale = [];
        public Dictionary<Guid, WorkstreamDecisionRecord> Decisions = [];
        public Dictionary<Guid, WorkDeliveryExecution> Executions = [];
        public Dictionary<Guid, string> Issues = [], Findings = [];
        public readonly Dictionary<Guid, (WorkTaskStatus Status, Guid? Worker)> Items = [];
        public readonly HashSet<Guid> Proposals = [];
        public readonly Dictionary<WorkApprovedSource, Guid?> Documents = [];
        public readonly HashSet<WorkApprovedSource> PendingDocuments = [];

        public Binding Bind(Scope scope, Requirement row, WorkOutcomeCoverage link, HashSet<string> errors)
        {
            if (link.Decision is not { } reference) return new(link, null, null);
            if (!Decisions.TryGetValue(reference.DecisionId, out var decision) || decision.Revision != reference.Revision ||
                decision.TypeKey != WorkOutcomePolicy.DecisionType || decision.AuthorityRuleKey != WorkOutcomePolicy.Authority ||
                decision.Status != DecisionStatuses.Decided || decision.SupersededByDecisionId != null ||
                decision.DecidedByOrganizationUserId is not Guid authority || string.IsNullOrWhiteSpace(decision.SelectedOptionId) ||
                TryRead<WorkOutcomePolicy>(decision.TypeDataJson) is not { } policy || policy.Key != link.Key ||
                policy.OptionId != decision.SelectedOptionId || policy.BasisDigest != scope.Hash)
            {
                errors.Add("decision-missing-or-stale");
                return new(link, null, null);
            }
            var successors = policy.Successors ?? [];
            var stages = policy.RequiredStageIds ?? [];
            var valid = policy.Rule switch
            {
                WorkOutcomePolicy.Withdraw => row.RemovedAt != null && successors.Length == 0,
                WorkOutcomePolicy.Replace => row.RemovedAt != null && successors.Length is > 0 and <= 50 &&
                    successors.Distinct().Count() == successors.Length &&
                    successors.All(k => scope.Rows.Any(x => x.Key == k && x.RemovedAt == null && x.IntroducedAt >= row.RemovedAt)),
                WorkOutcomePolicy.Waive => row.RemovedAt == null,
                WorkOutcomePolicy.All or WorkOutcomePolicy.Any or WorkOutcomePolicy.AtLeast =>
                    row.RemovedAt == null && stages.Length is > 0 and <= 20 && stages.Distinct().Count() == stages.Length &&
                    !stages.Contains(Guid.Empty) && (policy.Rule != WorkOutcomePolicy.AtLeast ||
                        policy.Quorum is > 0 && policy.Quorum <= stages.Length),
                _ => false
            };
            if (!valid || policy.MaximumAgeHours is <= 0 or > 87600) errors.Add("invalid-decision-policy");
            return new(link, policy, authority);
        }

        public void ValidateReferences(Binding binding, HashSet<string> errors)
        {
            var link = binding.Coverage;
            if (link.Source != null && !Documents.ContainsKey(link.Source)) errors.Add("source-changed-or-revoked");
            void Check(Guid[]? ids, Func<Guid, bool> exists, string error)
            {
                if (ids != null && (ids.Length > 50 || ids.Distinct().Count() != ids.Length || !ids.All(exists))) errors.Add(error);
            }
            Check(link.IssueIds, Issues.ContainsKey, "issue-unavailable");
            Check(link.WorkItemIds, Items.ContainsKey, "work-unavailable");
            Check(link.FindingIds, Findings.ContainsKey, "finding-unavailable");
            Check(link.ProposalSessionIds, Proposals.Contains, "proposal-unavailable");
            var proofs = link.Proofs ?? [];
            if (proofs.Length > 20 || proofs.Any(p => p is null || string.IsNullOrWhiteSpace(p.CandidateDigest) ||
                p.CandidateDigest.Length > 160 || !Executions.TryGetValue(p.ExecutionId, out var execution) ||
                !execution.Stages.Any(s => s.Id == p.StageId && s.Attempts.Any(a => a.Id == p.AttemptId))) ||
                proofs.Select(p => p.StageId).Distinct().Count() != proofs.Length)
                errors.Add("invalid-proof-reference");
        }
    }
}
