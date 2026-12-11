using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private static async Task<Shared.WorkExecutionEvidence?> CodeDependencyEvidenceAsync(
        CSweetDbContext db, WorkTask dependency, WorkItemExecution execution, Guid planId, CancellationToken token)
    {
        var qa = execution.Stages.SingleOrDefault(s => s.StageKey == "quality" && s.Traversal == execution.Traversal &&
            s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "passed");
        var attempt = qa?.Attempts.OrderByDescending(a => a.Attempt).FirstOrDefault();
        if (qa?.AgentInstallationId is not { } validator || attempt is not
            { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } result }) return null;
        var outcome = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(result, JsonOptions);
        if (outcome is not { Disposition: Shared.WorkExecutionDispositions.Completed, OutcomeCode: "passed" } ||
            outcome.StageExecutionId != qa.Id || outcome.AttemptId != attempt.Id) return null;

        var binding = await (from receipt in db.WorkTaskIntegrationReceipts.AsNoTracking()
            join publication in db.SourceControlPublications.AsNoTracking()
                on new { receipt.OrganizationId, Id = receipt.PublicationId } equals new { publication.OrganizationId, publication.Id }
            join validation in db.SourceControlValidations.AsNoTracking() on publication.Id equals validation.PublicationId
            where receipt.OrganizationId == dependency.OrganizationId && receipt.WorkItemId == dependency.Id &&
                receipt.PlanId == planId && receipt.Status == "Completed" && receipt.CandidateCommitSha == dependency.MergeCommitSha &&
                publication.RepositoryId == receipt.RepositoryId && publication.CommitSha == receipt.SourceCommitSha &&
                publication.Status == SourceControlPublicationStatus.Merged &&
                validation.OrganizationId == dependency.OrganizationId && validation.ValidatorAgentInstallationId == validator &&
                validation.Status == SourceControlValidationStatus.Passed && validation.CommitSha == receipt.CandidateCommitSha
            orderby receipt.CompletedAt descending, receipt.Id
            select new { Receipt = receipt, Publication = publication, Validation = validation }).FirstOrDefaultAsync(token);
        if (binding is null ||
            !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(binding.Validation.ResultsJson), outcome.Output)) return null;

        return new("dependency-code.v1", dependency.Identifier ?? dependency.Title, JsonSerializer.Serialize(new
        {
            sourceWorkItemId = dependency.Id,
            dependency.ProposalItemKey,
            binding.Receipt.RepositoryId,
            publicationId = binding.Publication.Id,
            binding.Publication.TicketBranch,
            storyBranch = binding.Publication.TargetBranch,
            publishedCommit = binding.Receipt.SourceCommitSha,
            reviewedStoryCommit = binding.Receipt.TargetCommitSha,
            integratedCommit = binding.Receipt.CandidateCommitSha,
            changedFiles = JsonSerializer.Deserialize<JsonElement>(binding.Publication.ChangedFilesJson),
            implementationValidation = JsonSerializer.Deserialize<JsonElement>(binding.Publication.ValidationResultsJson),
            qa = new { stageId = qa.Id, attemptId = attempt.Id, outcome.Summary, outcome.Output, outcome.Evidence }
        }, JsonOptions), "application/json");
    }
}
