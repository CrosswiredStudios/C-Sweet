using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // The failed run and original return remain immutable. Use the same key as a new return
    // so a rolling upgrade can safely replay reconciliation without attributing a QA verdict.
    private async Task RestoreBuildDiscussionAsync(WorkSprintExecution execution, DateTimeOffset now, CancellationToken ct)
    {
        var stages = execution.Items.SelectMany(i => i.Stages)
            .Where(s => s.LastOutcomeCode == "build-repair" && s.Status == WorkStageExecutionStatus.Cancelled)
            .ToDictionary(s => s.Id);
        if (stages.Count == 0) return;
        var ids = stages.Keys.ToArray();
        var history = await (from q in db.Set<QualityReservation>()
            join r in db.Set<PipelineRun>() on q.RunId equals r.Id
            join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
            where ids.Contains(q.StageId) && q.Status == "Released" && r.Status == "Failed" &&
                r.WorkstreamId == q.WorkstreamId && p.OrganizationId == execution.OrganizationId &&
                p.WorkstreamId == q.WorkstreamId && r.CommitSha == q.Digest &&
                !db.WorkItemComments.Any(c => c.OrganizationId == execution.OrganizationId &&
                    c.AuthorSubjectId == q.StageId && c.Kind == "build.recovery" && c.IdempotencyKey.EndsWith(":repair"))
            select new { q.StageId, Run = r, Pipeline = p }).AsNoTracking().ToListAsync(ct);
        foreach (var row in history)
            await BuildCommentAsync(execution, stages[row.StageId], row.Run, row.Pipeline, "repair",
                "The build recovery workflow returned this ticket to its author before testing could start.", now, ct);
    }

    internal static string DeclarationFailure(string path, string? diagnostic)
    {
        // Match only the fixed inventory error, never quote arbitrary command text or log output.
        var missing = System.Text.RegularExpressions.Regex.Match(diagnostic ?? "",
            @"\ADeclare ([a-zA-Z0-9._-]{1,64}) with its exact software identity before running ([a-zA-Z0-9_-]{1,64})\.\z");
        if (missing.Success)
            return $"Step `{missing.Groups[2].Value}` in `{path}` calls `{missing.Groups[1].Value}` without a declared tool identity. " +
                "Use verified software for required commands or publish the runnable source directly when no build is needed.";
        return $"Check the declaration and outputs for `{path}` in Project Delivery.";
    }

    private async Task BuildCommentAsync(WorkSprintExecution execution, WorkStageExecution stage, PipelineRun run,
        ProjectPipeline pipeline, string action, string next, DateTimeOffset now, CancellationToken ct)
    {
        var item = stage.ItemExecution!.WorkItemId;
        var key = $"build:{stage.Id:N}:{run.Id:N}:{action}";
        if (db.WorkItemComments.Local.Any(c => c.WorkItemId == item && c.IdempotencyKey == key) ||
            await db.WorkItemComments.AnyAsync(c => c.WorkItemId == item && c.IdempotencyKey == key, ct)) return;
        // Do not copy arbitrary build output, credentials or mentions into the discussion.
        var detail = pipeline.Engine == ProjectPipelines.RepositoryEngine &&
            ProjectPipelines.Definition(pipeline).Execution is { } binding
            ? (run.Diagnostic == RepositoryBuild.MissingDeclaration(binding.Path)
                ? $"The approved declaration `{binding.Path}` was missing from this commit."
                : run.Diagnostic == "The selected site directory has no HTML entry point."
                    ? $"The site declared in `{binding.Path}` has no usable index.html."
                    : run.Diagnostic?.StartsWith(RepositoryBuild.FailedCommand, StringComparison.Ordinal) == true
                        ? $"A command in `{binding.Path}` exited unsuccessfully. Review its exit code in Project Delivery."
                        : DeclarationFailure(binding.Path, run.Diagnostic))
            : "Check the selected recipe and failure details in Project Delivery.";
        await PublishDiscussionAsync(execution, new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId, WorkItemId = item,
            AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = stage.Id,
            AuthorDisplayName = "C-Sweet build service", Kind = "build.recovery",
            Body = $"Build failed before QA on `{run.CommitSha}`. QA did not issue a verdict.\n\n{detail}\n\n{next}\n\nBuild `{run.BuildId}`.",
            CausationId = run.Id.ToString("D"), IdempotencyKey = key, CreatedAt = now
        }, null, ct);
    }

    private async Task RestoreIndependentQaAsync(WorkSprintExecution execution, WorkStageExecution stage,
        Guid project, Guid installation, string sha, DateTimeOffset now, CancellationToken ct)
    {
        // Only release an obsolete queue entry for this exact assignment. Never interrupt a running reviewer.
        var q = await db.Set<QualityReservation>().AsTracking().SingleOrDefaultAsync(x =>
            x.WorkstreamId == project && x.StageId == stage.Id && x.InstallationId == installation &&
            x.Digest == sha && x.Status == "Queued", ct);
        if (q == null) return;
        q.Status = "Released";
        var failed = await (from r in db.Set<PipelineRun>() join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
            where r.Id == q.RunId && r.WorkstreamId == project && r.CommitSha == sha && r.Status == "Failed" &&
                p.WorkstreamId == project && p.OrganizationId == execution.OrganizationId
            select new { Run = r, Pipeline = p }).SingleOrDefaultAsync(ct);
        if (failed != null)
            await BuildCommentAsync(execution, stage, failed.Run, failed.Pipeline, "independent",
                "The ticket calls for independent verification of the integrated source. QA will run the ticket checks without waiting for a deployment.", now, ct);
        AddEvent(execution, stage.ItemExecutionId, stage.Id, null, "stage.build.reservation-released", new { q.RunId, sha });
        await PipelineAssessment.InvalidateAsync(db, execution.OrganizationId, project, null,
            new { projectId = project, change = "pipeline.run" }, now, ct);
    }
}
