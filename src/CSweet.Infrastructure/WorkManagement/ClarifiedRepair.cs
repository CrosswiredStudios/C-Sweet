using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// The old publication remains rejected. A request to measure its parent
// must be traceable to the exact unanswered question and peer response.
internal static class ClarifiedRepair
{
    internal const string Waiting = "discussion.response-requested:v1";
    internal sealed record Question(Guid BoardId, Guid ItemId, Guid CommentId, long CommentRevision,
        Guid RespondingInstallationId, bool RequiresRevision);

    internal static async Task<bool> MatchesAsync(CSweetDbContext db, WorkTask task, WorkStageExecution author,
        WorkExecutionOutcomeV1 outcome, Guid reviewer, JsonElement facts, Guid inventory, CancellationToken ct)
    {
        if (author.Traversal <= 0 || outcome.Diagnostics?.Contains(Waiting) != true ||
            outcome.Output.ValueKind != JsonValueKind.Object ||
            outcome.Output.Deserialize<Question>(JsonSerializerOptions.Web) is not { RequiresRevision: true } q ||
            q.BoardId != task.BoardId || q.ItemId != task.Id || q.RespondingInstallationId != reviewer ||
            !facts.TryGetProperty("replyId", out var id) || !id.TryGetGuid(out var replyId) ||
            !facts.TryGetProperty("replyRevision", out var rev) || !rev.TryGetInt64(out var revision) ||
            !facts.TryGetProperty("inventoryId", out var record) || !record.TryGetGuid(out var bound) || bound != inventory)
            return false;
        var prior = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts)
            .Where(s => s.ItemExecutionId == author.ItemExecutionId && s.Traversal == author.Traversal - 1 &&
                s.Status == WorkStageExecutionStatus.Completed).ToListAsync(ct);
        var published = prior.SingleOrDefault(s => s.StageKey == author.StageKey && s.AgentInstallationId == author.AgentInstallationId);
        var review = prior.SingleOrDefault(s => s.StageKey == "technical-review" && s.AgentInstallationId == reviewer);
        if (published == null || review == null ||
            WorkOrchestrationService.ReadCompletedOutcome(published) is not { OutcomeCode: "code-published" } submission ||
            WorkOrchestrationService.ReadCompletedOutcome(review) is not { OutcomeCode: "rejected" } rejection ||
            submission.Evidence.Where(e => e.Kind == "commit").ToArray() is not [var commit] ||
            string.IsNullOrWhiteSpace(commit.Value) ||
            rejection.Evidence.Where(e => e.Kind == "commit").ToArray() is not [var found] || found.Value != commit.Value)
            return false;
        var repository = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!).RepositoryId;
        var publications = await (from w in db.SourceControlWorkspaces.AsNoTracking()
                                  join p in db.SourceControlPublications.AsNoTracking() on w.Id equals p.WorkspaceId
                                  where w.WorkItemId == task.Id && w.OrganizationId == task.OrganizationId
                                  select new { w.AssignmentRevision, w.AgentInstallationId, w.RepositoryId,
                                      p.CommitSha, p.Status, p.OrganizationId, PublishedRepository = p.RepositoryId }).ToListAsync(ct);
        if (publications is not [var change] || change.CommitSha != commit.Value ||
            change.OrganizationId != task.OrganizationId || change.RepositoryId != repository || change.PublishedRepository != repository ||
            change.AgentInstallationId != author.AgentInstallationId || change.AssignmentRevision + 1 != task.AssignmentRevision ||
            change.Status != SourceControlPublicationStatus.AwaitingValidation) return false;
        var comments = db.WorkItemComments.AsNoTracking().Where(c => c.WorkItemId == task.Id && c.OrganizationId == task.OrganizationId &&
            c.AuthorKind == GrantSubjectKind.AgentInstallation && c.DeletedAt == null);
        var correlation = $"{q.CommentId:D}:{q.CommentRevision}";
        var replies = await comments.Where(c => c.Kind == "discussion.reply" && c.AuthorSubjectId == reviewer &&
            c.CausationId == correlation).ToListAsync(ct);
        return replies is [var reply] && reply.Id == replyId && reply.Revision == revision &&
            facts.TryGetProperty("clarification", out var body) && reply.Body == body.GetString() &&
            facts.TryGetProperty("question", out var question) &&
            await comments.AnyAsync(c => c.Id == q.CommentId && c.Revision == q.CommentRevision &&
                c.AuthorSubjectId == author.AgentInstallationId && c.Kind == "discussion.request" &&
                c.Body == question.GetString(), ct);
    }
}
