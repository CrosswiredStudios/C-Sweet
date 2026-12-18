using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class PipelineBuildDispatch
{
    public static IQueryable<PipelineRun> Due(CSweetDbContext db, DateTimeOffset now) =>
        db.Set<PipelineRun>().Where(r => r.DueAt <= now && (r.Status == "Queued" || r.Status == "Building" ||
            r.Status == "Blocked" && r.Diagnostic == PipelineAuthority.LegacyCapacityGap));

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
