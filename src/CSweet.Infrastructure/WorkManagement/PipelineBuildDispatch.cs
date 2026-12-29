using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class PipelineBuildDispatch
{
    // Older dispatchers persisted the broker exception as a terminal block.
    internal const string LegacyOfficeWait = "Waiting for available Office compute capacity.";

    internal static void WaitForOffice(PipelineRun run, DateTimeOffset now)
    {
        run.Status = "Building";
        run.Diagnostic = PipelineAuthority.WaitingForOffice;
        run.DueAt = now.AddSeconds(30);
    }

    internal static async Task WakeOfficeBuildsAsync(CSweetDbContext db, Guid org, Guid[] requests,
        DateTimeOffset now, CancellationToken ct)
    {
        // Availability is a hint. Only advance the schedule, never grant a workspace.
        var waiting = from run in db.Set<PipelineRun>().AsTracking()
                      join pipeline in db.Set<ProjectPipeline>() on run.PipelineId equals pipeline.Id
                      join demand in db.Set<OfficeComputeCapacityRequest>()
                          on new { pipeline.InstallationId, ProjectId = pipeline.WorkstreamId }
                          equals new { demand.InstallationId, demand.ProjectId }
                      where demand.OrganizationId == org && requests.Contains(demand.RequestId) &&
                          pipeline.OrganizationId == org && run.WorkstreamId == pipeline.WorkstreamId &&
                          pipeline.Engine == ProjectPipelines.RepositoryEngine && pipeline.Status == "Active" &&
                          run.Status == "Building" && run.Diagnostic == PipelineAuthority.WaitingForOffice &&
                          run.DueAt > now
                      orderby run.DueAt, run.Id
                      select run;
        foreach (var run in await waiting.Take(16).ToListAsync(ct))
            run.DueAt = now;
    }

    public static IQueryable<PipelineRun> Due(CSweetDbContext db, DateTimeOffset now) =>
        db.Set<PipelineRun>().Where(r => r.DueAt <= now && (r.Status == "Queued" || r.Status == "Building" ||
            r.Status == "Blocked" && (r.Diagnostic == PipelineAuthority.LegacyCapacityGap ||
                r.Diagnostic == LegacyOfficeWait &&
                db.Set<ProjectPipeline>().Any(p => p.Id == r.PipelineId && p.WorkstreamId == r.WorkstreamId &&
                    p.RepositoryId == r.RepositoryId && p.Engine == ProjectPipelines.RepositoryEngine && p.Status == "Active") &&
                db.Set<ProjectBuildAttempt>().Any(a => a.RunId == r.Id && a.Id == r.BuildId && a.Retry == r.Retry &&
                    a.Status == "Building" && a.CompletedAt == null && a.Receipts == "[]") ||
                r.Diagnostic == ProjectPackageAccess.ApprovalRequired && r.Retry < 3 &&
                db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.WorkstreamId == r.WorkstreamId &&
                    q.Digest == r.CommitSha && q.Status == "Queued"))));

    public static string Key(PipelineRun run) => $"pipeline:{run.PipelineId:N}:{run.CommitSha}:{run.Retry}";

    private static bool Matches(ProjectPipeline pipeline, PipelineRun run, DeliveryBuildRecord build)
    {
        var spec = ProjectPipelines.Recipe(pipeline);
        return run.PipelineId == pipeline.Id && run.BuildId == build.Id &&
            build.OrganizationId == pipeline.OrganizationId && build.WorkstreamId == pipeline.WorkstreamId &&
            run.WorkstreamId == pipeline.WorkstreamId && run.RepositoryId == pipeline.RepositoryId &&
            build.RepositoryId == pipeline.RepositoryId && run.CommitSha == build.SourceRevision &&
            build.IdempotencyKey == Key(run) && build.RequestedByInstallationId == pipeline.InstallationId &&
            build.RequestedByOrganizationUserId == pipeline.ActorId && build.CertificationRunId == null &&
            build.CancelRequestedAt == null && build.ToolchainDefinitionId == spec.ToolchainDefinitionId &&
            build.ProviderInstallationId == spec.ProviderInstallationId && build.RecipeKey == spec.RecipeKey &&
            build.TargetKey == spec.TargetKey &&
            JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(build.ConfigurationJson), spec.Configuration);
    }

    // Assignment and claim are separate transactions. Re-read the binding at both boundaries.
    public static async Task<bool> CanStartAsync(CSweetDbContext db, DeliveryBuildRecord build,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!build.IdempotencyKey.StartsWith("pipeline:", StringComparison.Ordinal)) return true;
        if (build.Status != "Queued" || build.CancelRequestedAt != null) return false;
        var binding = await (from run in db.Set<PipelineRun>().AsNoTracking()
            join p in db.Set<ProjectPipeline>().AsNoTracking() on run.PipelineId equals p.Id
            where run.BuildId == build.Id && run.Status == "Building" && p.Status == "Active" &&
                p.ApprovedBy != null && p.OrganizationId == build.OrganizationId && p.WorkstreamId == build.WorkstreamId
            select new { Run = run, Pipeline = p }).FirstOrDefaultAsync(ct);
        if (binding == null || !Matches(binding.Pipeline, binding.Run, build)) return false;
        var pipeline = binding.Pipeline;
        var org = pipeline.OrganizationId;
        return await db.Workstreams.AnyAsync(w => w.Id == pipeline.WorkstreamId && w.OrganizationId == org &&
                (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved), ct) &&
            await ProjectPipelines.RepositoryAllowedAsync(db, org, pipeline.WorkstreamId, pipeline.RepositoryId, ct) &&
            await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org, ProjectPipelineCapabilities.Propose, ct) &&
            await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct) &&
            await PipelineAuthority.ActiveGapAsync(db, pipeline, now, ct) == null &&
            (pipeline.ApprovedBy == pipeline.ActorId || await PipelineAuthority.ProviderGapAsync(db, org,
                ProjectPipelines.Recipe(pipeline), now, ct, pipeline.WebRoot != null) == null);
    }

    // Only the old startup race needs a new build key. A nonterminal build keeps its
    // original key. Never change the approval, the provider or the prior build receipt.
    public static async Task RecoverLegacyAsync(CSweetDbContext db, ITrustedSourceControlHostClient host,
        ProjectPipeline pipeline, PipelineRun run, DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != "Blocked" || run.Diagnostic != PipelineAuthority.LegacyCapacityGap)
            throw new InvalidOperationException("The pipeline no longer needs startup recovery.");
        var resume = "Queued";
        if (run.BuildId is Guid id)
        {
            var build = await db.DeliveryBuilds.AsNoTracking().SingleAsync(b => b.Id == id, ct);
            if (!Matches(pipeline, run, build))
                throw new InvalidOperationException("Review the interrupted build binding and cancellation status.");
            resume = build.Status switch
            {
                "Queued" or "Claimed" or "Running" => "Building",
                "Succeeded" => "Queued", // Reconcile the saved receipt under the same key.
                _ => "Failed"
            };
            if (build.Status == "Failed" && build.FailureCode == "npm-approval-required" &&
                build.Attempt < build.MaximumAttempts && run.Retry < build.MaximumAttempts - 1 &&
                await db.Set<QualityReservation>().AnyAsync(q => q.WorkstreamId == pipeline.WorkstreamId &&
                    q.RunId == run.Id && q.Status == "Queued" && q.Digest == run.CommitSha, ct))
            {
                var grants = await db.ComputeProjectPackages.AsNoTracking().SingleOrDefaultAsync(g =>
                    g.OrganizationId == pipeline.OrganizationId && g.WorkstreamId == pipeline.WorkstreamId, ct);
                if (grants != null)
                {
                    var repo = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection)
                        .SingleAsync(r => r.Id == pipeline.RepositoryId && r.OrganizationId == pipeline.OrganizationId, ct);
                    var source = await ToolchainTrustedSource.PrepareAsync(host, repo, build, 512L * 1024 * 1024, ct);
                    var locked = BuildPackageRestore.ReadLock(source.Archive);
                    var pins = JsonSerializer.Deserialize<ComputeNodePackage[]>(grants.PinsJson, ComputeProtocol.Json)!;
                    if (!locked.Packages.Except(pins).Any())
                    {
                        run.BuildId = null;
                        run.Retry++;
                        resume = "Queued";
                    }
                }
            }
        }
        run.Status = resume;
        run.Diagnostic = resume == "Failed" ? "Review the failed build and its remaining prerequisites." : null;
        run.DueAt = now;
        run.Revision++;
        await PipelineAssessment.InvalidateAsync(db, pipeline.OrganizationId, pipeline.WorkstreamId, null,
            new { projectId = pipeline.WorkstreamId, change = "pipeline.run" }, now, ct);
        await db.SaveChangesAsync(ct);
    }
}
