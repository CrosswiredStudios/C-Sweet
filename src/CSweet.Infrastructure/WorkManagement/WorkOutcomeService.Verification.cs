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
    private sealed partial class Facts
    {
        public WorkRequiredOutcome Evaluate(Scope scope, Requirement row, WorkOutcomeRecord? record,
            string[] predecessors, bool historical, WorkstreamDeliveryCompletion? final)
        {
            var errors = new HashSet<string>();
            var stored = TryRead<Binding>(record?.DataJson);
            var link = stored?.Coverage;
            var evidence = new List<WorkOutcomeEvidence>();
            var status = "Unverified";
            if (historical) errors.Add("historical-view");
            if (scope.Owner == null) errors.Add("no-accountable-owner");
            if (row.FindingId != null) errors.Add("unresolved-finding");
            else if (link is null) errors.Add(row.RemovedAt is null ? "no-coverage" : "change-needs-disposition");
            else if (!historical)
            {
                var binding = Bind(scope, row, link, errors);
                if (Digest(binding) != Digest(stored)) errors.Add("decision-changed");
                ValidateReferences(binding, errors);
                if (errors.Count == 0)
                {
                    var policy = binding.Policy;
                    if (policy?.Rule == WorkOutcomePolicy.Waive) status = "Waived";
                    else if (policy?.Rule == WorkOutcomePolicy.Withdraw) status = "Withdrawn";
                    else if (policy?.Rule == WorkOutcomePolicy.Replace) status = "Replaced";
                    else if (row.RemovedAt != null) errors.Add("change-needs-disposition");
                    else
                    {
                        if ((link.IssueIds ?? []).Any(id => Issues[id] == "Open")) errors.Add("open-issue");
                        if ((link.FindingIds ?? []).Any(id => Findings[id] is "Open" or "Deferred")) errors.Add("open-finding");
                        if ((link.WorkItemIds ?? []).Any(id => Items[id].Status != WorkTaskStatus.Completed)) errors.Add("unfinished-work");
                        if (link.Source == null) errors.Add("missing-approved-source");
                        else if (final != null && final.ApprovedSource != link.Source) errors.Add("different-final-source");
                        CollectProof(row, link, policy, final, errors, evidence);
                        if (evidence.Any(x => x.ReviewerId == scope.Owner)) errors.Add("independent-review-required");
                        if (errors.Count == 0) status = "Verified";
                    }
                }
            }
            return new(row.Key, row.Statement, row.Origin, scope.Owner, row.IntroducedAt, row.RemovedAt, predecessors,
                link, record?.Revision ?? 0, status, errors.Order(StringComparer.Ordinal).ToArray(), evidence,
                stored?.Policy, stored?.Authority, row.ChangeProposalId, row.FindingId);
        }

        private void CollectProof(Requirement row, WorkOutcomeCoverage link, WorkOutcomePolicy? policy,
            WorkstreamDeliveryCompletion? final, HashSet<string> errors, List<WorkOutcomeEvidence> evidence)
        {
            var proofs = link.Proofs ?? [];
            var required = policy?.RequiredStageIds ?? proofs.Select(p => p.StageId).ToArray();
            var needed = policy?.Rule switch
            {
                WorkOutcomePolicy.Any => 1,
                WorkOutcomePolicy.AtLeast => policy.Quorum!.Value,
                _ => Math.Max(1, required.Length)
            };
            var gaps = new HashSet<string>();
            foreach (var stage in required)
            {
                var proof = proofs.SingleOrDefault(p => p.StageId == stage);
                if (proof is null) { gaps.Add("missing-review"); continue; }
                var issue = Inspect(row, link, proof, final, policy?.MaximumAgeHours, out var observation);
                if (issue != null) gaps.Add(issue);
                else if (evidence.Any(e => e.ReviewerId == observation!.ReviewerId)) gaps.Add("same-reviewer");
                else evidence.Add(observation!);
            }
            if (evidence.Count >= needed) return;
            errors.UnionWith(gaps);
            errors.Add("insufficient-independent-proof");
        }

        private string? Inspect(Requirement row, WorkOutcomeCoverage link, WorkOutcomeProof proof,
            WorkstreamDeliveryCompletion? final, int? ageHours, out WorkOutcomeEvidence? observation)
        {
            observation = null;
            var execution = Executions[proof.ExecutionId];
            var plan = execution.Plan!;
            if (plan.Status != "Completed" || execution.Status != "Completed" || execution.ScopeRevision != plan.ScopeRevision ||
                final != null && (plan.Id != final.PlanId || final.ScopeRevision != plan.ScopeRevision))
                return "outdated-execution";
            var candidate = TryRead<WorkDeliveryCandidate>(execution.CandidateJson);
            if (candidate == null || candidate.Digest != proof.CandidateDigest || candidate.ScopeRevision != plan.ScopeRevision ||
                candidate.Repositories == null || candidate.Documents == null ||
                candidate.Repositories.Count + candidate.Documents.Count == 0 ||
                candidate.Digest != Digest(candidate with { Digest = "" })) return "candidate-changed";
            var scope = TryRead<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson)?.FirstOrDefault(x =>
                x?.Scope == execution.Scope && x.ItemId == execution.WorkItemId);
            if (scope?.TicketWorkflow == null || scope.TicketWorkflow.ProjectCompletionSource != link.Source ||
                scope.Planning?.AcceptanceCriteria?.Contains(row.Statement, StringComparer.Ordinal) != true)
                return "criterion-or-source-not-in-scope";
            var stage = execution.Stages.Single(s => s.Id == proof.StageId);
            if (scope.TicketWorkflow.Steps?.FirstOrDefault(x => x?.Key == stage.StageKey)?.Handler
                is not ("review" or "source-review" or "quality") ||
                stage.Status != WorkStageExecutionStatus.Completed || stage.OrganizationUserId is not Guid reviewer ||
                reviewer == Guid.Empty || reviewer == plan.ManagerOrganizationUserId ||
                (link.WorkItemIds ?? []).Any(id => Items[id].Worker == reviewer) ||
                scope.ChildAssignments == null || scope.ChildAssignments.SelectMany(a => a.Stages).Any(s => s.OrganizationUserId == reviewer &&
                    s.StageKey is "development" or "specialist-execution") ||
                execution.Stages.Any(s => s.StageKey == stage.StageKey && s.Traversal > stage.Traversal))
                return "independent-review-required";
            var attempt = stage.Attempts.MaxBy(a => a.Attempt);
            if (attempt?.Id != proof.AttemptId || attempt.Status != WorkExecutionAttemptStatus.Completed ||
                attempt.CompletedAt is not { } reviewed || reviewed > now ||
                TryRead<WorkExecutionOutcomeV1>(attempt.ResultJson) is not { } result ||
                result.StageExecutionId != stage.Id || result.AttemptId != attempt.Id ||
                result.Disposition != WorkExecutionDispositions.Completed || result.Output.ValueKind != JsonValueKind.Object ||
                TryRead<WorkDeliveryReviewResult>(result.Output.GetRawText()) is not { Approved: true } review ||
                review.CandidateDigest != candidate.Digest ||
                review.Criteria?.Any(c => c is { Satisfied: true } && c.Criterion == row.Statement && !string.IsNullOrWhiteSpace(c.Evidence)) != true)
                return "review-unconfirmed";
            if (review.Criteria.Any(c => c is null) || review.Findings == null || review.Validations == null ||
                review.Validations.Any(v => v is null)) return "review-unconfirmed";
            try
            {
                ValidateCriteria(scope.Planning.AcceptanceCriteria, true, review.Summary, review.Criteria, review.Findings);
                if (scope.TicketWorkflow.Steps.Single(x => x.Key == stage.StageKey).Handler == "quality")
                    ValidateQualityEvidence(candidate, review);
            }
            catch (InvalidOperationException) { return "review-unconfirmed"; }
            if (ageHours.HasValue && now - reviewed > TimeSpan.FromHours(ageHours.Value)) return "review-expired";
            foreach (var doc in candidate.Documents)
            {
                if (doc is null) return "document-changed";
                var reference = new WorkApprovedSource(doc.ArtifactId,doc.RevisionId,doc.Sha256);
                if (!Documents.TryGetValue(reference, out var author))
                    return PendingDocuments.Contains(reference) ? "document-approval-required" : "document-changed";
                if (author is null || author == reviewer) return "independent-review-required";
            }
            // A durable review is not a live checkout. Never run promotion/recovery side effects on a read.
            if (Stale.TryGetValue(execution.Id, out var reason)) return reason;
            observation = new(stage.Id, attempt.Id, reviewer, candidate.Digest, row.Statement, reviewed);
            return null;
        }
    }
}
