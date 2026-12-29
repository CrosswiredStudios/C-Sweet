using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.AgentHost.Broker;

public sealed partial class DeliveryEvidenceCapabilityHandler
{
    private async Task<W.ProjectPipelineSnapshot> PipelineAsync(Guid org, Guid actor, W.ReadProjectPipeline request, CancellationToken ct)
    {
        if (!await ProjectPipelines.CanReadAsync(db, org, request.WorkstreamId, actor, ct))
            throw new UnauthorizedAccessException("The pipeline is outside this employee's project scope.");
        var snapshot = await ProjectPipelines.ReadAsync(db, org, request.WorkstreamId, ct);
        return request.ReleaseExecutionId is Guid execution
            ? snapshot with { ReleaseBuild = await RepositoryBuild.ReleaseAsync(db, org, request.WorkstreamId, execution, ct) }
            : snapshot;
    }

    private async Task<W.SoftwarePage> SoftwareAsync(Guid org, Guid actor, Guid installation, W.SoftwareRequest input, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
        await RequireWorkstreamAsync(org, actor, input.WorkstreamId, ct);
        if (!await ProjectPipelines.GrantedAsync(db, installation, org, W.ProjectPipelineCapabilities.Software, ct))
            throw new UnauthorizedAccessException("Software access was revoked.");
        var reviews = new SoftwareReviews(db, org, input.WorkstreamId, clock.GetUtcNow());
        if (input.Propose != null && input.Decide != null) throw new ArgumentException("Choose one action.");
        if (input.Propose != null)
        {
            await reviews.RequireAsync(installation, null, input.Propose, ct);
            await db.SaveChangesAsync(ct);
        }
        if (input.Decide != null) await reviews.DecideAsync(actor, installation, input.Decide, ct);
        var result = await reviews.ReadAsync(input.After, ct, input.ItemId);
        if (tx != null) await tx.CommitAsync(ct);
        return result.Reviews;
    }

    private async Task<W.PipelineDefinition> ProposeAsync(Guid org, Guid actor, Guid installation, W.ProposeProjectPipeline request, CancellationToken ct)
    {
        var project = await RequireWorkstreamAsync(org, actor, request.WorkstreamId, ct);
        if (!await ProjectPipelines.GrantedAsync(db, installation, org, W.DeliveryEvidenceCapabilityNames.BuildRequestV2, ct) ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project.Id, request.RepositoryId, ct))
            throw new UnauthorizedAccessException("An approved builder and project repository are required.");
        if (request.WebRoot is not (null or ".") && !WebPreviewBundle.ValidPath(request.WebRoot))
            throw new ArgumentException("Invalid site root.");
        if ((request.Build == null) == (request.Execution == null))
            throw new ArgumentException("Choose exactly one pipeline binding.");
        if (request.Execution != null) RepositoryBuild.ValidateBinding(request.Execution);
        else if (request.Build != null)
        {
            var adapter = (await ReadToolchainsAsync(org, new(RequiredOperations: ["build"]), ct))
                .FirstOrDefault(a => a.Definition.Id == request.Build.ToolchainDefinitionId &&
                    a.Eligibility.ProviderInstallationId == request.Build.ProviderInstallationId)
                ?? throw new ArgumentException("Select a currently certified build provider.");
            var recipe = adapter.Definition.Recipes.SingleOrDefault(r => r.Key == request.Build.RecipeKey &&
                r.Operations.Contains("build") && r.TargetKeys.Contains(request.Build.TargetKey)) ?? throw new ArgumentException("Select a supported recipe and target.");
            JsonSchemaValidator.ValidateSchema(recipe.ConfigurationSchema);
            JsonSchemaValidator.Validate(request.Build.Configuration, recipe.ConfigurationSchema);
            if (request.WebRoot != null && !adapter.Definition.PreviewModes.Any(mode => mode is "web-static" or "live-web"))
                throw new ArgumentException("This provider does not support static site previews.");
        }
        var latest = await db.Set<ProjectPipeline>().Where(p => p.WorkstreamId == project.Id).OrderByDescending(p => p.Revision).FirstOrDefaultAsync(ct);
        var engine = request.Execution != null ? ProjectPipelines.RepositoryEngine : "Recipe";
        var specification = request.Execution != null ? JsonSerializer.Serialize(request.Execution, JsonOptions)
            : JsonSerializer.Serialize(request.Build, JsonOptions);
        if (latest != null && latest.InstallationId == installation && latest.RepositoryId == request.RepositoryId &&
            latest.Engine == engine && latest.Specification == specification && latest.WebRoot == request.WebRoot && latest.Status is "Proposed" or "Active")
            return ProjectPipelines.Definition(latest);
        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
            e.WorkstreamId == project.Id && e.OrganizationId == org, ct);
        if (env?.ReadinessStatus == "SourceOnly")
            throw new InvalidOperationException("The owner selected source verification.");
        if (request.AssessmentId is Guid id && (latest != null || env?.AssessmentId != id ||
            env.ReadinessStatus != "Assessing" || env.AssessmentInstallationId != installation ||
            env.AssessmentRepositoryId != request.RepositoryId ||
            !await db.WorkDeliveryPlans.AnyAsync(p => p.Id == env.AssessmentPlanId &&
                (p.Status == "Active" || p.Status == "Draft"), ct)))
            throw new InvalidOperationException("This pipeline assessment is no longer current.");
        if ((latest?.Revision ?? 0) != request.ExpectedRevision) throw new InvalidOperationException("Refresh the pipeline revision.");
        if (latest?.Status == "Rejected" && latest.RepositoryId == request.RepositoryId &&
            latest.Engine == engine && latest.Specification == specification && latest.WebRoot == request.WebRoot)
            throw new InvalidOperationException("The owner rejected this configuration. Propose a different pipeline.");
        if (latest?.Status == "Proposed") { latest.Status = "Superseded"; db.Update(latest); }
        var p = new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project.Id,
            RepositoryId = request.RepositoryId, InstallationId = installation, ActorId = actor, WebRoot = request.WebRoot,
            Engine = engine, Specification = specification, AssessmentId = request.AssessmentId,
            Revision = request.ExpectedRevision + 1, CreatedAt = clock.GetUtcNow() };
        if (env == null)
        {
            env = new ProjectEnvironments { OrganizationId = org, WorkstreamId = project.Id };
            db.Add(env);
        }
        var plan = request.AssessmentId != null ? await db.WorkDeliveryPlans.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == env.AssessmentPlanId && d.OrganizationId == org && d.WorkstreamId == project.Id, ct) : null;
        await PipelineAuthority.EvaluateAsync(db, p, env, plan, p.CreatedAt, ct);
        db.Add(p);
        AddEvent(W.ProjectPipelineCapabilities.Changed, project, p.Id, p.Revision, "pipeline",
            p.Status == "Active" ? "active" : "proposed", new { p.Id }, installation);
        await db.SaveChangesAsync(ct);
        return ProjectPipelines.Definition(p);
    }

    private async Task<W.QaArtifactPage> QaPageAsync(Guid org, Guid actor, Guid installation, W.ReadQaArtifact request, CancellationToken ct)
    {
        var q = await db.Set<QualityReservation>().AsTracking().SingleOrDefaultAsync(x => x.Id == request.ReservationId &&
            x.Status == "Reviewing" && x.InstallationId == installation && x.Generation == request.Generation, ct)
            ?? throw new UnauthorizedAccessException("The QA reservation is no longer current.");
        await RequireWorkstreamAsync(org, actor, q.WorkstreamId, ct);
        if (!await db.WorkExecutionAttempts.AnyAsync(a => a.Id == request.AttemptId && a.StageExecutionId == q.StageId &&
            a.StageExecution!.AgentInstallationId == installation && (a.Status == WorkExecutionAttemptStatus.Running ||
            a.Status == WorkExecutionAttemptStatus.Pending), ct)) throw new UnauthorizedAccessException("The QA attempt changed.");
        if (!await ProjectPipelines.GrantedAsync(db, installation, org, W.ProjectPipelineCapabilities.QaArtifact, ct))
            throw new UnauthorizedAccessException("QA package access was revoked.");
        var payload = await (from env in db.Set<ProjectEnvironments>() join r in db.Set<PipelineRun>() on env.QualityRunId equals r.Id
            join site in db.Set<PipelineSite>() on r.BuildId equals site.BuildId
            where db.Set<ProjectPipeline>().Any(p => p.Id == r.PipelineId && p.Status == "Active") &&
                env.OrganizationId == org && env.WorkstreamId == q.WorkstreamId && env.ReservationId == q.Id &&
                env.QualityGeneration == q.Generation && r.Id == q.RunId
            select new { site.Content, r.RepositoryId, site.BuildId, r.PipelineId }).SingleAsync(ct);
        if (await db.Set<ProjectPipeline>().AnyAsync(x => x.Id == payload.PipelineId && x.Engine == ProjectPipelines.RepositoryEngine, ct) &&
            !await RepositoryBuild.CanAccessAsync(db, org, q.WorkstreamId, payload.BuildId, ct))
            throw new UnauthorizedAccessException("Software access was revoked.");
        if (!await ProjectPipelines.RepositoryAllowedAsync(db, org, q.WorkstreamId, payload.RepositoryId, ct))
            throw new UnauthorizedAccessException("Project repository access was revoked.");
        if (request.Offset < 0 || request.Offset >= payload.Content.Length || request.Offset % 65536 != 0)
            throw new ArgumentException("Invalid QA page offset.");
        var page = payload.Content.AsSpan((int)request.Offset, Math.Min(65536, payload.Content.Length - (int)request.Offset)).ToArray();
        if (q.TransferAttempt != request.AttemptId)
        {
            q.TransferAttempt = request.AttemptId;
            q.Transferred = 0;
            q.DownloadedByAttempt = null;
        }
        if (request.Offset > q.Transferred) throw new ArgumentException("Read the missing QA pages first.");
        if (request.Offset == q.Transferred)
        {
            q.Transferred += page.Length;
            if (q.Transferred == payload.Content.Length) q.DownloadedByAttempt = request.AttemptId;
            await db.SaveChangesAsync(ct);
        }
        return new(request.Offset, page);
    }

    internal async Task AdvancePipelineAsync(Guid id, CancellationToken ct, ITrustedSourceControlHostClient? host = null,
        CSweet.Infrastructure.Compute.ComputeBroker? compute = null)
    {
        var now = clock.GetUtcNow();
        var run = await PipelineBuildDispatch.Due(db, now).AsTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (run == null) return;
        var p = await db.Set<ProjectPipeline>().AsNoTracking().SingleAsync(x => x.Id == run.PipelineId, ct);
        var project = await db.Workstreams.AsNoTracking().SingleAsync(x => x.Id == p.WorkstreamId && x.OrganizationId == p.OrganizationId, ct);
        run.Revision++;
        run.DueAt = now.AddSeconds(30);
        await db.SaveChangesAsync(ct);
        try
        {
            if (project.Status is not (WorkstreamStatus.Active or WorkstreamStatus.Approved) ||
                p.Status != "Active" || p.ApprovedBy == null ||
                !await ProjectPipelines.GrantedAsync(db, p.InstallationId, p.OrganizationId, W.DeliveryEvidenceCapabilityNames.BuildRequestV2, ct) ||
                !await ProjectPipelines.GrantedAsync(db, p.InstallationId, p.OrganizationId, W.ProjectPipelineCapabilities.Propose, ct) ||
                !await ProjectPipelines.RepositoryAllowedAsync(db, p.OrganizationId, p.WorkstreamId, p.RepositoryId, ct) ||
                !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == p.ActorId && x.AgentInstallationId == p.InstallationId && x.IsActive && x.OrganizationId == p.OrganizationId, ct))
                throw new UnauthorizedAccessException("Pipeline authority changed. Review the project, repository and installation grants.");
            await RequireWorkstreamAsync(p.OrganizationId, p.ActorId, p.WorkstreamId, ct);
            var gap = await PipelineAuthority.ActiveGapAsync(db, p, now, ct);
            if (run.Status == "Blocked" && run.Diagnostic == CSweet.Infrastructure.Compute.ProjectPackageAccess.ApprovalRequired)
            {
                if (gap != null) throw new UnauthorizedAccessException(gap);
                await RepositoryBuild.RecoverRestoreAsync(db, p, run, now, ct);
                return;
            }
            if (p.Engine == ProjectPipelines.RepositoryEngine)
            {
                if (gap != null) throw new UnauthorizedAccessException(gap);
                var wasBlocked = run.Status == "Blocked";
                var wasWaitingForOffice = run.Diagnostic == PipelineAuthority.WaitingForOffice;
                await RepositoryBuild.AdvanceAsync(db, host ?? throw new InvalidOperationException("Trusted source unavailable."),
                    p, run, now, ct, compute);
                await FinishPipelineAsync(project, p, run, now, ct,
                    wasBlocked || wasWaitingForOffice != (run.Diagnostic == PipelineAuthority.WaitingForOffice));
                return;
            }
            var spec = ProjectPipelines.Recipe(p);
            var key = PipelineBuildDispatch.Key(run);
            // Owner-approved pipelines have no delegated assessment. Existing terminal
            // receipts can still be read when Office is offline.
            if (gap == null && p.ApprovedBy != p.ActorId && (run.Status == "Blocked" ||
                !await db.DeliveryBuilds.AnyAsync(b => b.OrganizationId == p.OrganizationId &&
                    b.RequestedByInstallationId == p.InstallationId && b.IdempotencyKey == key &&
                    (b.Status == "Succeeded" || b.Status == "Failed"), ct)))
                gap = await PipelineAuthority.ProviderGapAsync(db, p.OrganizationId, spec, now, ct, p.WebRoot != null);
            if (gap == PipelineAuthority.WaitingForOffice)
            {
                // A restart can precede the first Office heartbeat. Keep the binding and
                // retry budget intact. The persisted DueAt already schedules another check.
                if (run.Status != "Blocked" && run.Diagnostic != gap)
                {
                    run.Diagnostic = gap;
                    run.Revision++;
                    await PipelineAssessment.InvalidateAsync(db, p.OrganizationId, p.WorkstreamId, null,
                        new { projectId = p.WorkstreamId, change = "pipeline.run" }, now, ct);
                    await db.SaveChangesAsync(ct);
                }
                return;
            }
            if (gap != null) throw new UnauthorizedAccessException(gap);
            if (run.Status == "Blocked")
            {
                await PipelineBuildDispatch.RecoverLegacyAsync(db, host ?? throw new InvalidOperationException(
                    "The trusted source service is unavailable."), p, run, now, ct);
                return;
            }
            var wasWaiting = run.Diagnostic == PipelineAuthority.WaitingForOffice;
            run.Diagnostic = null;
            // A previous release review can already have produced this exact certified candidate.
            var reusable = run.Retry != 0 || run.BuildId != null ? null : (await db.DeliveryBuilds.AsNoTracking()
                .Where(b => b.WorkstreamId == p.WorkstreamId && b.OrganizationId == p.OrganizationId &&
                    b.RepositoryId == p.RepositoryId && b.SourceRevision == run.CommitSha && b.Status == "Succeeded" &&
                    b.CertificationRunId == null && b.ToolchainDefinitionId == spec.ToolchainDefinitionId &&
                    b.ProviderInstallationId == spec.ProviderInstallationId && b.RecipeKey == spec.RecipeKey && b.TargetKey == spec.TargetKey &&
                    db.ToolchainInstallationEligibilities.Any(e => e.OrganizationId == p.OrganizationId &&
                        e.ToolchainDefinitionId == b.ToolchainDefinitionId && e.ProviderInstallationId == b.ProviderInstallationId &&
                        e.RevokedAt == null && e.ExpiresAt > now))
                .OrderByDescending(b => b.CreatedAt).Take(10).ToListAsync(ct))
                .FirstOrDefault(b => JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(b.ConfigurationJson), spec.Configuration));
            // Publish the build, workload, outbox and runnable pipeline binding together.
            W.DeliveryBuildV2 build;
            await using (var submission = reusable == null && db.Database.IsRelational() && db.Database.CurrentTransaction == null
                ? await db.Database.BeginTransactionAsync(ct) : null)
            {
                build = reusable == null ? await RequestBuildAsync(p.OrganizationId, p.InstallationId, p.ActorId, new(p.WorkstreamId, null,
                    spec.ToolchainDefinitionId, spec.ProviderInstallationId, p.RepositoryId, run.CommitSha, spec.RecipeKey,
                    spec.TargetKey, spec.Configuration, 3, key), ct) : MapBuild(reusable);
                run.BuildId = build.Id;
                if (build.Status is "Queued" or "Claimed" or "Running")
                {
                    run.Status = "Building";
                    run.Diagnostic = build.FailureCode switch
                    {
                        "software-inventory-required" => "Waiting for the host to register the build image inventory.",
                        "software-approval-required" => "Waiting for project tool and library approval.",
                        _ => null
                    };
                    run.DueAt = now.AddSeconds(10);
                    run.Revision++;
                    if (wasWaiting)
                        await PipelineAssessment.InvalidateAsync(db, p.OrganizationId, p.WorkstreamId, null,
                            new { projectId = p.WorkstreamId, change = "pipeline.run" }, now, ct);
                    await db.SaveChangesAsync(ct);
                    if (submission != null) await submission.CommitAsync(ct);
                    return;
                }
                if (submission != null) await submission.CommitAsync(ct);
            }
            if (build.Status != "Succeeded" || build.Provenance?.SourceRevision != run.CommitSha ||
                await db.DeliveryValidations.AnyAsync(v => v.BuildId == build.Id && v.Status != "Passed", ct))
            {
                run.Status = "Failed";
                run.Diagnostic = build.FailureCode switch
                {
                    "software-source-unavailable" => "Check repository access and the pinned dependency lockfiles before retrying.",
                    "npm-approval-required" => "Review the locked npm packages to resume this build.",
                    "build-authorization-interrupted" => "Build authorization was interrupted. Check pipeline access and retry the build.",
                    _ => $"Build {build.Id} ended with {build.Status}. Review its validations and diagnostics."
                };
            }
            else
            {
                if (p.WebRoot != null)
                {
                    if (await (from prior in db.Set<PipelineRun>() join priorPipeline in db.Set<ProjectPipeline>()
                               on prior.PipelineId equals priorPipeline.Id
                               where prior.BuildId == build.Id && prior.Status == "Succeeded" && priorPipeline.WebRoot != null &&
                                   priorPipeline.WebRoot != p.WebRoot select prior.Id).AnyAsync(ct))
                        throw new InvalidOperationException("This build is already pinned to a different site directory. Retry with a fresh build.");
                    if (!await db.Set<PipelineSite>().AnyAsync(s => s.BuildId == build.Id, ct))
                    {
                        var artifact = await db.ExecutionWorkloadAssignments.Where(a => a.DeliveryBuildId == build.Id &&
                            a.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild && a.ResultArtifactDigest != null)
                            .Select(a => a.ResultArtifactDigest).Distinct().SingleAsync(ct);
                        await using var archive = await artifactStore!.OpenReadAsync(artifact!, ct);
                        var bundle = await WebPreviewBundle.ReadAsync(archive, build.Outputs, ct, false);
                        var bytes = ProjectPipelines.Package(bundle, p.WebRoot);
                        db.Add(new PipelineSite { BuildId = build.Id, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), Content = bytes });
                    }
                    if (run.DeployDevelopment)
                    {
                        if (!await db.Set<ProjectPipeline>().AnyAsync(x => x.Id == p.Id && x.Status == "Active", ct))
                            throw new InvalidOperationException("The pipeline was paused during the build.");
                        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleAsync(e => e.WorkstreamId == p.WorkstreamId, ct);
                        var active = await db.Set<PipelineRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == env.DevelopmentRunId, ct);
                        if (active == null || active.CreatedAt < run.CreatedAt || active.CreatedAt == run.CreatedAt && active.Id.CompareTo(run.Id) < 0)
                        { env.DevelopmentRunId = run.Id; env.DevelopmentGeneration++; env.Revision++; }
                    }
                }
                run.Status = "Succeeded";
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            if (p.Engine == ProjectPipelines.RepositoryEngine && run.BuildId is Guid build &&
                !await db.Set<ProjectBuildAttempt>().AnyAsync(x => x.Id == build && x.RunId == run.Id, ct))
                run.BuildId = null;
            db.ChangeTracker.Clear();
            db.Attach(run);
            db.Entry(run).Property(r => r.BuildId).IsModified = true;
            run.Status = "Blocked";
            run.Diagnostic = e.Message[..Math.Min(e.Message.Length, 512)];
        }
        await FinishPipelineAsync(project, p, run, now, ct);
    }

    private async Task FinishPipelineAsync(Workstream project, ProjectPipeline p, PipelineRun run, DateTimeOffset now,
        CancellationToken ct, bool refreshBuilding = false)
    {
        run.Revision++;
        if (run.Status != "Building")
            await QueuePipelineNotificationsAsync(project, p, run, ct);
        if (run.Status != "Building" || refreshBuilding)
            await PipelineAssessment.InvalidateAsync(db, p.OrganizationId, p.WorkstreamId, null,
                new { projectId = p.WorkstreamId, change = "pipeline.run" }, now, ct);
        await db.SaveChangesAsync(ct);
    }

    internal async Task QueuePipelineNotificationsAsync(Workstream project, ProjectPipeline pipeline, PipelineRun run,
        CancellationToken ct)
    {
        var metadata = new { run.Id, run.BuildId };
        AddEvent(W.ProjectPipelineCapabilities.Changed, project, run.Id, run.Revision, "pipeline", run.Status,
            metadata, pipeline.InstallationId);

        // Integrated runs also change delivery readiness. Notify just the authorized project manager.
        // Keep the original builder's durable event identity even when that person manages the project.
        if (run.Trigger is not ("Release" or "Story") || run.Status is not ("Succeeded" or "Failed") ||
            project.AccountableManagerOrganizationUserId is not Guid manager ||
            !await ProjectPipelines.CanReadAsync(db, project.OrganizationId, project.Id, manager, ct)) return;
        var installation = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(u => u.Id == manager && u.OrganizationId == project.OrganizationId && u.IsActive && u.ArchivedAt == null)
            .Select(u => u.AgentInstallationId).SingleOrDefaultAsync(ct);
        if (installation is not Guid recipient || recipient == pipeline.InstallationId ||
            !await ProjectPipelines.GrantedAsync(db, recipient, project.OrganizationId, W.ProjectPipelineCapabilities.Read, ct)) return;
        AddEvent(W.ProjectPipelineCapabilities.Changed, project, run.Id, run.Revision, "pipeline", run.Status,
            metadata, recipient, $":manager:{recipient:N}");
    }
}
