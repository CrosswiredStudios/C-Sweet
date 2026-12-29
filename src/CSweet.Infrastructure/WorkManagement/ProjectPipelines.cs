using System.IO.Compression;
using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class ProjectPipelines
{
    // Subscribing to a change is a read. Neither operation requires a plan or delegates delivery authority.
    public static Task<bool> CanReadAsync(CSweetDbContext db, Guid org, Guid project, Guid employee, CancellationToken ct) =>
        db.Workstreams.AnyAsync(w => w.OrganizationId == org && w.Id == project &&
            db.CoreOrganizationUsers.Any(u => u.OrganizationId == org && u.Id == employee && u.IsActive && u.ArchivedAt == null) &&
            (w.AccountableManagerOrganizationUserId == employee ||
             db.WorkstreamSupervisionAssignments.Any(s => s.OrganizationId == org && s.WorkstreamId == project &&
                 s.SupervisorOrganizationUserId == employee && s.EndsAt == null) ||
             db.ProjectParticipants.Any(p => p.OrganizationId == org && p.WorkstreamId == project &&
                 p.OrganizationUserId == employee && p.RemovedAt == null) ||
             db.WorkstreamTeamAssignments.Any(a => a.OrganizationId == org && a.WorkstreamId == project && a.EndsAt == null &&
                 db.OrganizationTeams.Any(t => t.OrganizationId == org && t.Id == a.TeamId && t.ArchivedAt == null) &&
                 db.TeamMemberships.Any(m => m.OrganizationId == org && m.TeamId == a.TeamId &&
                     m.OrganizationUserId == employee && m.EndedAt == null))), ct);

    public static bool RequiresSource(IReadOnlyList<string>? constraints) =>
        constraints?.Contains("QA requires source inspection.", StringComparer.Ordinal) == true;

    // Only the task can opt out this way. Story/release gates have a separate delivery contract.
    // Null is a legacy plan with unknown requirements and keeps the existing build policy.
    public static bool IndependentTask(WorkItemPlanningSpecification? planning) =>
        planning?.Verifications is { Count: 0 } || SourceReview(planning) || LegacyInteractionTask(planning);

    // Interaction indexes require browser observations. Even a single indexed criterion
    // can also require repository tests. When the plan leaves surfaces unspecified,
    // the integrated checkout supports both observations without guessing from prose.
    internal static bool LegacyInteractionTask(WorkItemPlanningSpecification? planning) =>
        planning?.Verifications is { Count: > 0 } checks &&
        !checks.Any(v => v.RequiredSurfaces is { Count: > 0 }) &&
        WorkItemVerifications.InteractionCriteria(planning).Count > 0;

    public static bool SourceReview(WorkItemPlanningSpecification? planning) =>
        RequiresSource(planning?.Constraints) || planning?.Verifications?.Any(v =>
            v.RequiredSurfaces?.Contains("source") == true) == true;

    public static bool BrowserReview(WorkItemPlanningSpecification? planning) =>
        WorkItemVerifications.BrowserSmoke(planning) != null ||
        WorkItemVerifications.BrowserInteraction(planning) != null ||
        planning?.Verifications?.Any(v => v.RequiredSurfaces?.Contains("packaged-site") == true) == true;

    // Source inspection governs QA inputs. It does not waive an approved integrated build.
    // Pick one author for a missing declaration, including when all browser tickets
    // require source review. Selection is stable across retries and host restarts.
    internal static async Task<bool> RequiresDeclarationAsync(CSweetDbContext db, ProjectPipeline pipeline,
        WorkSprintExecution sprint, Guid task, CancellationToken ct)
    {
        if (pipeline.Engine != RepositoryEngine || pipeline.Status != "Active" || pipeline.ApprovedBy == null ||
            pipeline.OrganizationId != sprint.OrganizationId || pipeline.WebRoot == null) return false;
        var run = await db.Set<PipelineRun>().AsNoTracking()
            .Where(r => r.PipelineId == pipeline.Id && r.RepositoryId == pipeline.RepositoryId &&
                r.WorkstreamId == pipeline.WorkstreamId)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (run != null && (run.Trigger is not ("Story" or "Release") || run.Status != "Failed" ||
            run.Diagnostic != RepositoryBuild.MissingDeclaration(Definition(pipeline).Execution!.Path))) return false;
        var failedAt = run?.CreatedAt;
        var items = await (from execution in db.WorkItemExecutions.AsNoTracking()
            join t in db.CoreWorkTasks.AsNoTracking() on execution.WorkItemId equals t.Id
            where execution.SprintExecutionId == sprint.Id && t.BoardId == sprint.BoardId &&
                execution.Status != WorkItemExecutionStatus.Cancelled && execution.Status != WorkItemExecutionStatus.Failed &&
                (failedAt == null || execution.CompletedAt == null || execution.CompletedAt > failedAt) &&
                t.OrganizationId == sprint.OrganizationId && t.DeliverySpecificationJson != null && t.PlanningSpecificationJson != null
            orderby t.IdentifierSequence, t.Id
            select new { t.Id, t.DeliverySpecificationJson, t.PlanningSpecificationJson }).ToListAsync(ct);
        var candidates = new List<Guid>();
        foreach (var row in items)
        {
            if (JsonSerializer.Deserialize<WorkItemDeliverySpecification>(row.DeliverySpecificationJson!, JsonSerializerOptions.Web)
                is not { DeliveryKind: "Code", DeliveryPlanId: not null } delivery || delivery.RepositoryId != pipeline.RepositoryId) continue;
            var plan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(row.PlanningSpecificationJson!, JsonSerializerOptions.Web);
            if (!BrowserReview(plan) || WorkItemVerifications.VerificationGap(plan) != null) continue;
            // Existing package owners retain their normal path.
            if (!IndependentTask(plan)) return false;
            candidates.Add(row.Id);
        }
        return candidates.FirstOrDefault() == task;
    }

    public const string RepositoryEngine = "RepositoryV1";

    public static PipelineDefinition Definition(ProjectPipeline p) => p.Engine switch
    {
        "Recipe" => new(p.RepositoryId, p.Revision, p.Status,
            JsonSerializer.Deserialize<WorkDeliveryBuildSpecification>(p.Specification, JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("Missing recipe binding."), p.WebRoot),
        RepositoryEngine => new(p.RepositoryId, p.Revision, p.Status, null, p.WebRoot)
        {
            Execution = JsonSerializer.Deserialize<RepositoryExecution>(p.Specification, JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("Missing project binding.")
        },
        _ => throw new InvalidDataException("Unknown pipeline engine.")
    };

    public static WorkDeliveryBuildSpecification Recipe(ProjectPipeline p) =>
        Definition(p).Build ?? throw new InvalidOperationException("This pipeline uses a repository declaration.");

    // The run is also the transactional dispatch outbox. Never submit an Office job inside a Git transaction.
    public static Task QueueMergeAsync(CSweetDbContext db, WorkDeliveryPlan plan, Guid repo, string commit,
        Guid receipt, string trigger, bool shared, DateTimeOffset now, CancellationToken ct) =>
        QueueMergeAsync(db, plan.OrganizationId, plan.WorkstreamId, repo, commit, receipt, trigger, shared, now, ct);

    public static async Task QueueMergeAsync(CSweetDbContext db, Guid org, Guid project, Guid repo, string commit,
        Guid receipt, string trigger, bool shared, DateTimeOffset now, CancellationToken ct)
    {
        var pipeline = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.WorkstreamId == project && p.OrganizationId == org &&
            p.RepositoryId == repo && p.Status == "Active", ct);
        if (pipeline == null || db.Set<PipelineRun>().Local.Any(r => r.PipelineId == pipeline.Id &&
            r.TriggerId == receipt && r.CommitSha == commit) || await db.Set<PipelineRun>().AnyAsync(r => r.PipelineId == pipeline.Id &&
            r.TriggerId == receipt && r.CommitSha == commit, ct)) return;
        Enqueue(db, pipeline, commit, receipt, trigger, shared, now);
    }

    private static PipelineRun Enqueue(CSweetDbContext db, ProjectPipeline pipeline, string sha, Guid triggerId,
        string trigger, bool promote, DateTimeOffset now)
    {
        var run = new PipelineRun { Id = Guid.CreateVersion7(), PipelineId = pipeline.Id, RepositoryId = pipeline.RepositoryId,
            WorkstreamId = pipeline.WorkstreamId, CommitSha = sha, TriggerId = triggerId, Trigger = trigger,
            DeployDevelopment = promote, CreatedAt = now, DueAt = now };
        db.Add(run);
        return run;
    }

    public static async Task<ProjectPipelineSnapshot> ReadAsync(CSweetDbContext db, Guid org, Guid project, CancellationToken ct)
    {
        var scoped = db.Set<ProjectPipeline>().AsNoTracking().Where(p => p.OrganizationId == org && p.WorkstreamId == project);
        var definitions = await scoped.Where(p => p.Status == "Active" || p.Status == "Proposed" || p.Status == "Paused" ||
            (p.Status == "Rejected" || p.Status == "ChangesRequested") && !scoped.Any(x => x.Revision > p.Revision))
            .OrderByDescending(p => p.Revision).ToListAsync(ct);
        var env = await db.Set<ProjectEnvironments>().AsNoTracking().SingleOrDefaultAsync(e =>
            e.WorkstreamId == project && e.OrganizationId == org, ct);
        WorkDeliveryBuildSpecification? planned = null;
        if (definitions.Count == 0)
        {
            var decisions = await PipelineAssessment.CurrentDecisionsAsync(db, org, project, ct);
            if (decisions.Length == 1) planned = PipelineAssessment.SelectedPipeline(decisions[0])?.Build;
        }
        if (env is null) return new(project, definitions.Select(Definition).ToArray(), [], null, null, null, 0)
            { PlannedBuild = planned };
        var runs = await db.Set<PipelineRun>().AsNoTracking().Where(r => r.WorkstreamId == project)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(40)
            .Select(r => new PipelineRunSummary(r.Id,r.RepositoryId,r.CommitSha,r.Trigger,r.Status,r.BuildId,r.Diagnostic,r.CreatedAt)).ToListAsync(ct);
        var queue = db.Set<QualityReservation>().Where(q => q.WorkstreamId == project);
        var setup = definitions.FirstOrDefault(d => d.Status == "Active" && d.Engine == RepositoryEngine);
        return new(project, definitions.Select(Definition).ToArray(), runs,
            await DeploymentAsync(db, env, env.DevelopmentRunId, env.DevelopmentGeneration, ct),
            await DeploymentAsync(db, env, env.QualityRunId, env.QualityGeneration, ct),
            await queue.Where(q => q.Id == env.ReservationId).Select(q => (Guid?)q.StageId).SingleOrDefaultAsync(ct),
            await queue.CountAsync(q => q.Status == "Queued", ct))
        {
            PlannedBuild = planned,
            Readiness = definitions.FirstOrDefault() is { Status: "Rejected" or "ChangesRequested" } returned
                ? new(returned.RepositoryId, returned.Status, returned.ReviewNote ?? "", returned.ReviewedBy, null, env.Revision)
                : definitions.Count == 0 && env.AssessmentRepositoryId is Guid repo && env.ReadinessStatus is string status
                ? new(repo, status, env.ReadinessAction ?? "", env.ResolverId, env.AssessmentId, env.Revision)
                : setup == null ? null : await RepositoryReadinessAsync(db, setup, env.Revision, ct)
        };
    }

    // Approval applies to a path. Only a completed run of this revision proves a baseline.
    private static async Task<PipelineReadiness> RepositoryReadinessAsync(CSweetDbContext db, ProjectPipeline pipeline,
        long revision, CancellationToken ct)
    {
        var path = Definition(pipeline).Execution!.Path;
        var run = await db.Set<PipelineRun>().AsNoTracking()
            .Where(r => r.PipelineId == pipeline.Id && r.WorkstreamId == pipeline.WorkstreamId &&
                r.RepositoryId == pipeline.RepositoryId)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        var (state, action) = run switch
        {
            null => ("AwaitingImplementation", $"Approved path {path}. Verify or implement the declaration with the first runnable change and validate a baseline build."),
            { Status: "Succeeded", BuildId: Guid id } when pipeline.WebRoot == null ||
                await db.Set<PipelineSite>().AnyAsync(s => s.BuildId == id, ct)
                => ("Ready", $"Baseline build succeeded at {run.CommitSha}. QA still verifies each candidate independently."),
            { Status: "Succeeded" } => ("NeedsRepair", $"The build did not produce the required site. Check {path}."),
            { Status: "Failed" } when run.Diagnostic == RepositoryBuild.MissingDeclaration(path)
                => ("AwaitingImplementation", $"The build at {run.CommitSha} is missing {path}. The builder must coordinate setup with the first runnable change."),
            { Status: "Failed" or "Blocked" } => ("NeedsRepair", run.Diagnostic ?? $"The builder must check {path}."),
            { Status: "WaitingApproval" } => ("WaitingApproval", run.Diagnostic ?? "Waiting for software approval."),
            _ => ("Validating", $"Validating {path} at {run.CommitSha}.")
        };
        return new(pipeline.RepositoryId, state, action, state == "Ready" ? null : pipeline.ActorId, null, revision);
    }

    private static Task<EnvironmentDeployment?> DeploymentAsync(CSweetDbContext db, ProjectEnvironments env,
        Guid? id, long generation, CancellationToken ct) =>
        (from r in db.Set<PipelineRun>() join site in db.Set<PipelineSite>() on r.BuildId equals site.BuildId
         where r.Id == id && r.WorkstreamId == env.WorkstreamId && r.Status == "Succeeded"
         select new EnvironmentDeployment(r.RepositoryId, site.BuildId, r.CommitSha, site.Sha256, generation,
             $"/organizations/{env.OrganizationId}/projects/{env.WorkstreamId}/demos/{site.BuildId}")).SingleOrDefaultAsync(ct);

    public static Task<bool> RepositoryAllowedAsync(CSweetDbContext db, Guid org, Guid project, Guid repository, CancellationToken ct) =>
        db.TeamRepositoryPolicies.AnyAsync(p => p.OrganizationId == org && p.RepositoryId == repository && p.DisabledAt == null &&
            db.WorkstreamTeamAssignments.Any(a => a.OrganizationId == org && a.WorkstreamId == project && a.TeamId == p.TeamId && a.EndsAt == null), ct);

    public static async Task<bool> GrantedAsync(CSweetDbContext db, Guid installation, Guid org, string capability, CancellationToken ct)
    {
        var json = await db.AgentInstallations.Where(a => a.Id == installation && a.BusinessId == org.ToString() &&
            a.IsEnabled && a.RevisionStatus == Domain.Setup.PluginRevisionStatus.Active && a.SetupState == Domain.Setup.PluginSetupState.Ready &&
            a.Grant != null).Select(a => a.Grant!.RequiredCapabilitiesJson).SingleOrDefaultAsync(ct);
        return (JsonSerializer.Deserialize<string[]>(json ?? "[]") ?? []).Contains(capability);
    }

    // Assign the oldest eligible review. The generation remains stable across reviewer restarts.
    public static async Task<(QaDeployment? Deployment, string? Wait)> ReserveAsync(CSweetDbContext db, Guid org,
        Guid project, Guid repo, string sha, string digest, WorkStageExecution stage, Guid installation,
        DateTimeOffset now, CancellationToken ct, bool browserRequired = true)
    {
        var pipeline = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p => p.OrganizationId == org &&
            p.WorkstreamId == project && p.RepositoryId == repo && p.Status == "Active" && p.WebRoot != null, ct);
        if (pipeline is null)
        {
            if (!browserRequired) return default;
            var decision = await db.Set<ProjectEnvironments>().AsNoTracking().SingleOrDefaultAsync(e =>
                e.OrganizationId == org && e.WorkstreamId == project && e.AssessmentRepositoryId == repo, ct);
            if (decision?.ReadinessStatus == "SourceOnly") return default;
            var state = await db.Set<ProjectPipeline>().Where(p => p.OrganizationId == org && p.WorkstreamId == project &&
                p.RepositoryId == repo).OrderByDescending(p => p.Revision).Select(p => p.Status).FirstOrDefaultAsync(ct);
            if (state is "Proposed" or "Paused")
                return (null, $"Project owner must review the {state} pipeline before exact QA.");
            if (decision?.ReadinessStatus != null)
                return (null, decision.ReadinessAction ?? "Project owner must review pipeline readiness.");
            if (await db.WorkDeliveryPlans.AnyAsync(p => p.WorkstreamId == project && p.OrganizationId == org &&
                    p.Status == "Active", ct))
                return (null, "Project owner must confirm a compatible pipeline or independent source verification.");
            return default;
        }
        if (!await GrantedAsync(db, installation, org, ProjectPipelineCapabilities.QaArtifact, ct))
            return (null, "The assigned QA installation needs reviewed pipeline artifact access.");
        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleAsync(e => e.WorkstreamId == project && e.OrganizationId == org, ct);
        var reservations = db.Set<QualityReservation>().AsTracking().Where(q => q.WorkstreamId == project);
        var q = await reservations.SingleOrDefaultAsync(x => x.StageId == stage.Id && x.InstallationId == installation && x.Digest == digest, ct);
        if (q is null)
        {
            var run = await db.Set<PipelineRun>().AsNoTracking().Where(r => r.PipelineId == pipeline.Id && r.CommitSha == sha)
                .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct)
                ?? Enqueue(db, pipeline, sha, stage.Id, "Candidate", false, now);
            q = new() { Id = Guid.CreateVersion7(), WorkstreamId = project, StageId = stage.Id, RunId = run.Id,
                Digest = digest, InstallationId = installation, CreatedAt = now };
            db.Add(q);
            return (null, "Queued for the exact QA build.");
        }
        if (q.Status == "Released")
        {
            q.Status = "Queued";
            q.CreatedAt = now;
            q.DownloadedByAttempt = null;
            q.TransferAttempt = null;
            q.Transferred = 0;
            return (null, "Requeued the resumed review.");
        }
        var candidate = await db.Set<PipelineRun>().AsTracking().SingleAsync(r => r.Id == q.RunId && r.CommitSha == sha, ct);
        if (candidate.PipelineId != pipeline.Id)
        {
            q.RunId = await db.Set<PipelineRun>().Where(r => r.PipelineId == pipeline.Id && r.CommitSha == sha)
                .OrderByDescending(r => r.CreatedAt).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct)
                ?? Enqueue(db, pipeline, sha, stage.Id, "Candidate", false, now).Id;
            return (null, "Waiting for a build under the newly approved configuration.");
        }
        if (q.Status == "Queued" && candidate.Status == "Failed" && candidate.Retry is 0 or 1 or 2 &&
            (candidate.Trigger == "Candidate" || candidate.Trigger == "Task") &&
            candidate.WorkstreamId == project && candidate.RepositoryId == repo &&
            candidate.BuildId is Guid build && await LegacySubmissionAsync(db, pipeline, build, sha, candidate.Retry, ct))
        {
            // Keep the original reservation and failed build for audit. The retry has a fresh
            // submission key and still goes through all ordinary dispatch and signature checks.
            candidate.Retry++;
            candidate.Revision++;
            candidate.BuildId = null;
            candidate.Failures = 0;
            candidate.Status = "Queued";
            candidate.Diagnostic = null;
            candidate.DueAt = now;
            await PipelineAssessment.InvalidateAsync(db, org, project, null,
                new { projectId = project, change = "pipeline.run" }, now, ct);
            return (null, "Requeued the exact QA build after correcting Office submission or private source delivery.");
        }
        if (candidate.Status != "Succeeded") return (null, candidate.Diagnostic ?? "Waiting for the exact QA build.");
        if (pipeline.Engine == RepositoryEngine && (candidate.BuildId is not Guid ready ||
            !await db.Set<PipelineSite>().AnyAsync(s => s.BuildId == ready, ct) ||
            !await RepositoryBuild.CanAccessAsync(db, org, project, ready, ct)))
            return (null, "Review the exact site output and its current software permissions.");
        if (env.ReservationId != q.Id)
        {
            if (env.ReservationId.HasValue || await reservations.Where(x => x.Status == "Queued" &&
                db.Set<PipelineRun>().Any(r => r.Id == x.RunId && r.Status == "Succeeded"))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => x.Id).FirstOrDefaultAsync(ct) != q.Id)
                return (null, "QA is reserved by an earlier review.");
            env.ReservationId = q.Id;
            env.QualityRunId = q.RunId;
            env.Revision++;
            q.Generation = ++env.QualityGeneration;
            q.Status = "Reviewing";
        }
        var deployment = await DeploymentAsync(db, env, q.RunId, q.Generation, ct)
            ?? throw new InvalidOperationException("QA deployment lost its verified package.");
        var size = await db.Set<PipelineSite>().Where(s => s.BuildId == deployment.BuildId).Select(s => s.Content.Length).SingleAsync(ct);
        return (new(q.Id, stage.Id, digest, deployment, size), null);
    }

    private static async Task<bool> LegacySubmissionAsync(CSweetDbContext db, ProjectPipeline pipeline,
        Guid build, string sha, int retry, CancellationToken ct)
    {
        const string failure = "invalid-workload-authorization";
        const string rejected = "headquarters-broker-rejected";
        const string sourceFetchFailure = """{"peakMemoryBytes":0,"log":"Response status code does not indicate success: 502 (Bad Gateway)."}""";
        var rows = await (from b in db.DeliveryBuilds
            join a in db.ExecutionWorkloadAssignments on b.Id equals a.DeliveryBuildId
            where b.Id == build && b.OrganizationId == pipeline.OrganizationId && b.WorkstreamId == pipeline.WorkstreamId &&
                b.RepositoryId == pipeline.RepositoryId && b.SourceRevision == sha && b.Status == "Exhausted" &&
                a.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild && b.FailureCode == a.FailureCode &&
                ((retry == 0 && b.FailureCode == failure) ||
                 (b.Attempt == 0 && a.ResultArtifactDigest == null &&
                    ((retry < 2 && b.FailureCode == "office-error" && a.StartedAt == null) ||
                     (b.FailureCode == rejected && a.StartedAt != null &&
                        a.ResultLogExcerpt == sourceFetchFailure)) &&
                    a.Status == ExecutionAssignmentStatus.Failed && db.SourceControlRepositories.Any(r =>
                        r.Id == b.RepositoryId && r.OrganizationId == b.OrganizationId && r.IsPrivate &&
                        r.Connection != null && r.Connection.Provider == SourceControlProvider.InternalGit)))
            select new { a.AgentRuntimeInstanceId, a.SpecificationJson, a.FailureCode }).ToListAsync(ct);
        foreach (var row in rows)
        {
            using var document = JsonDocument.Parse(row.SpecificationJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) continue;
            if (row.FailureCode is "office-error" or rejected)
            {
                // The guest can start and fail during fetch before the adapter ever claims
                // the build. Fresh merges can see this on their very first run. A prior
                // broker rejection for this pipeline and revision consumes the recovery.
                if (row.FailureCode == rejected && retry > 0)
                {
                    var prefix = $"pipeline:{pipeline.Id:N}:{sha}:";
                    if (await db.DeliveryBuilds.AnyAsync(b => b.Id != build && b.OrganizationId == pipeline.OrganizationId &&
                        b.WorkstreamId == pipeline.WorkstreamId && b.RepositoryId == pipeline.RepositoryId &&
                        b.SourceRevision == sha && b.IdempotencyKey.StartsWith(prefix) && b.FailureCode == rejected, ct))
                        continue;
                }
                var expectedUrl = row.FailureCode == rejected
                    ? $"https://internal-git.csweet.invalid/{pipeline.RepositoryId:N}.git" : "";
                if (root.TryGetProperty("SourceRepository", out var source) && source.ValueKind == JsonValueKind.Object &&
                    source.TryGetProperty("RepositoryUrl", out var url) && url.ValueKind == JsonValueKind.String && url.GetString() == expectedUrl &&
                    source.TryGetProperty("CommitSha", out var commit) && commit.ValueKind == JsonValueKind.String && commit.GetString() == sha &&
                    root.TryGetProperty("WorkloadId", out var workload) && workload.ValueKind == JsonValueKind.String &&
                    workload.TryGetGuid(out var instance) && instance != Guid.Empty && instance == row.AgentRuntimeInstanceId &&
                    root.TryGetProperty("DeliveryBuildId", out var delivery) && delivery.ValueKind == JsonValueKind.String &&
                    delivery.TryGetGuid(out var retainedId) && retainedId == build) return true;
                continue;
            }
            if (!root.TryGetProperty("WorkloadId", out _) &&
                root.TryGetProperty("workloadId", out var id) && id.ValueKind == JsonValueKind.String &&
                id.TryGetGuid(out var runtime) && runtime != Guid.Empty && runtime == row.AgentRuntimeInstanceId &&
                root.TryGetProperty("deliveryBuildId", out var key) && key.ValueKind == JsonValueKind.String &&
                key.TryGetGuid(out var retained) && retained == build) return true;
        }
        return false;
    }

    public static async Task<bool> ValidReceiptAsync(CSweetDbContext db, Guid stage, Guid attempt, string digest, CancellationToken ct)
    {
        var reservation = await db.Set<QualityReservation>().AsNoTracking().SingleOrDefaultAsync(q =>
            q.StageId == stage && q.Status == "Reviewing", ct);
        if (reservation == null)
            return !await db.Set<QualityReservation>().AnyAsync(q => q.StageId == stage && q.Digest == digest && q.Status != "Released", ct);
        if (reservation.Digest != digest || reservation.DownloadedByAttempt != attempt) return false;
        var run = await (from r in db.Set<PipelineRun>() join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
                         where r.Id == reservation.RunId && r.Status == "Succeeded" && p.Status == "Active"
                         select new { p.OrganizationId, p.RepositoryId, p.Engine, r.BuildId }).SingleOrDefaultAsync(ct);
        if (run?.Engine == RepositoryEngine && (run.BuildId is not Guid build ||
            !await RepositoryBuild.CanAccessAsync(db, run.OrganizationId, reservation.WorkstreamId, build, ct))) return false;
        return run != null && await GrantedAsync(db, reservation.InstallationId, run.OrganizationId, ProjectPipelineCapabilities.QaArtifact, ct) &&
            await RepositoryAllowedAsync(db, run.OrganizationId, reservation.WorkstreamId, run.RepositoryId, ct) &&
            await db.Set<ProjectEnvironments>().AnyAsync(e => e.WorkstreamId == reservation.WorkstreamId &&
                e.ReservationId == reservation.Id && e.QualityGeneration == reservation.Generation && e.QualityRunId == reservation.RunId, ct);
    }

    public static byte[] Package(WebPreviewBundle bundle, string webRoot)
    {
        if (webRoot != "." && !WebPreviewBundle.ValidPath(webRoot)) throw new InvalidDataException("Invalid site directory.");
        var prefix = webRoot == "." ? "" : webRoot + "/";
        if (!bundle.Files.TryGetValue(prefix + "index.html", out var index) || index.Content.Length == 0 ||
            !index.ContentType.Split(';')[0].Trim().Equals("text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected site directory has no HTML entry point.");
        using var buffer = new MemoryStream();
        long size = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        foreach (var (name, file) in bundle.Files.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if ((size += file.Content.Length) > 67108864) throw new InvalidDataException("Site exceeds the QA workspace budget.");
            var entry = zip.CreateEntry(name[prefix.Length..], CompressionLevel.Fastest);
            entry.LastWriteTime = DateTimeOffset.UnixEpoch.AddYears(10);
            using var stream = entry.Open();
            stream.Write(file.Content);
        }
        if (buffer.Length > 16777216) throw new InvalidDataException("Site exceeds the browser transfer budget.");
        return buffer.ToArray();
    }
}
