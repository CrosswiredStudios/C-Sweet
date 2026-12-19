using System.Text.Json;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class PipelineAuthority
{
    // The previous dispatcher persisted this combined diagnostic for both conditions.
    public const string LegacyCapacityGap = "A certified provider and existing Office build capacity are required.";
    public const string WaitingForOffice = "Waiting for Office build capacity. The pipeline will resume automatically.";
    internal const string Selection = "routine-certified-toolchain-selection";
    private static readonly string[] Required = ["build", "validation", "preview"];

    // Dispatch, inbox enqueue and lease must authorize the same retained QA reservation.
    // An approved project can already be executing a sprint without changing project status.
    internal static IQueryable<WorkBoard> RecoveryBoards(CSweetDbContext db, Guid org, Guid project,
        Guid runId, string commit, string ticket, Guid? stageId = null)
    {
        var activeReviews =
            from stage in db.WorkStageExecutions
            join item in db.WorkItemExecutions on stage.ItemExecutionId equals item.Id
            join execution in db.WorkSprintExecutions on item.SprintExecutionId equals execution.Id
            join sprint in db.WorkSprints on execution.SprintId equals sprint.Id
            where execution.OrganizationId == org && execution.Status == WorkSprintExecutionStatus.Active &&
                sprint.OrganizationId == org && sprint.BoardId == execution.BoardId && sprint.Status == WorkSprintStatus.Active &&
                item.ItemIdentifier == ticket && item.Status == WorkItemExecutionStatus.Pending && item.CurrentStageKey == "quality" &&
                stage.StageKey == item.CurrentStageKey && stage.Traversal == item.Traversal && stage.Status == WorkStageExecutionStatus.Pending
            select new { execution.BoardId, stage.Id, stage.AgentInstallationId };

        return from b in db.WorkBoards
            join w in db.Workstreams on b.WorkstreamId equals w.Id
            where b.OrganizationId == org && b.ArchivedAt == null && w.Id == project && w.OrganizationId == org &&
                w.AccountableManagerOrganizationUserId == b.ManagerOrganizationUserId &&
                db.Set<QualityReservation>().Any(q => q.WorkstreamId == project && q.RunId == runId &&
                    q.Status == "Queued" && q.Digest == commit && (stageId == null || q.StageId == stageId) &&
                    (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved &&
                        activeReviews.Any(s => s.BoardId == b.Id && s.Id == q.StageId && s.AgentInstallationId == q.InstallationId)))
            select b;
    }

    public static async Task EvaluateAsync(CSweetDbContext db, ProjectPipeline pipeline, ProjectEnvironments env,
        WorkDeliveryPlan? plan, DateTimeOffset now, CancellationToken ct)
    {
        var gap = plan == null ? "This proposal is outside the assigned assessment and needs owner review." :
            await DelegationGapAsync(db, pipeline, env, plan, now, ct);
        if (gap == null)
        {
            pipeline.Status = "Active";
            pipeline.ApprovedBy = pipeline.ActorId;
        }
        else
            await NotifyOwnersAsync(db, pipeline.OrganizationId, pipeline.WorkstreamId,
                $"proposal:{pipeline.Revision}", gap, now, ct);
        env.ReadinessStatus = pipeline.Status;
        env.ReadinessAction = gap ?? "The assigned builder activated the pipeline under project authority.";
        env.Revision++;
        await PipelineAssessment.NotifyManagerAsync(db, env, now, ct);
    }

    // Discovery also covers pending first assessments after an upgrade or policy change.
    // A discretionary proposal must never inherit a nearby assessment's authority.
    internal static async Task RevisitAsync(CSweetDbContext db, AgentWorkInbox inbox, WorkDeliveryPlan plan,
        DateTimeOffset now, CancellationToken ct)
    {
        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == plan.OrganizationId && e.WorkstreamId == plan.WorkstreamId &&
            e.AssessmentPlanId == plan.Id && e.ReadinessStatus == "Proposed", ct);
        if (env?.AssessmentId == null) return;
        var p = await db.Set<ProjectPipeline>().AsTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == plan.OrganizationId && x.WorkstreamId == plan.WorkstreamId &&
            x.Status == "Proposed" && x.Revision == 1 && x.Engine == ProjectPipelines.RepositoryEngine, ct);
        if (p == null || p.ApprovedBy != null || p.ReviewedBy != null) return;
        if (p.AssessmentId == null)
        {
            // Older versions only retained the assignment and its protected result.
            if (env.ReadinessAction != "Review the repository declaration, guest and outputs. Software use is approved separately." ||
                env.AssessmentWorkId is not Guid work || !await db.AgentWorkItems.AnyAsync(w =>
                w.Id == work && w.OrganizationId == p.OrganizationId.ToString() &&
                w.Name == ProjectPipelineCapabilities.Assess && w.AgentInstallationId == p.InstallationId &&
                w.Status == AgentWorkStatus.Completed && w.IdempotencyKey == $"pipeline-assess:{env.AssessmentId:N}", ct))
                return;
            var state = await inbox.ReadStateAsync(work, ct);
            if (state.Completion is not { Succeeded: true, Value: { ValueKind: JsonValueKind.Object } value } ||
                value.Deserialize<PipelineDefinition>(JsonSerializerOptions.Web) != ProjectPipelines.Definition(p)) return;
            p.AssessmentId = env.AssessmentId;
        }
        var gap = await DelegationGapAsync(db, p, env, plan, now, ct);
        if (gap == null)
        {
            p.Status = env.ReadinessStatus = "Active";
            p.ApprovedBy = p.ActorId;
            env.ReadinessAction = "The assigned builder activated the pipeline under project authority.";
        }
        else if (env.ReadinessAction != gap) env.ReadinessAction = gap;
        else return;
        env.Revision++;
        await PipelineAssessment.NotifyManagerAsync(db, env, now, ct);
        await db.SaveChangesAsync(ct);
    }

    public static async Task<string?> ActiveGapAsync(CSweetDbContext db, ProjectPipeline p,
        DateTimeOffset now, CancellationToken ct)
    {
        if (p.ApprovedBy == null || p.Status != "Active") return "The pipeline is not approved.";
        if (p.ApprovedBy != p.ActorId) return null; // Explicit owner activation.
        var env = await db.Set<ProjectEnvironments>().AsNoTracking().SingleOrDefaultAsync(e =>
            e.WorkstreamId == p.WorkstreamId && e.OrganizationId == p.OrganizationId, ct);
        var plan = env?.AssessmentPlanId is Guid id ? await db.WorkDeliveryPlans.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == id, ct) : null;
        return plan == null ? "Review the current pipeline delegation." :
            await DelegationGapAsync(db, p, env!, plan, now, ct);
    }

    public static async Task<string?> SprintGapAsync(CSweetDbContext db, Guid org, Guid project,
        Guid repository, DateTimeOffset now, CancellationToken ct)
    {
        var pipeline = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.WorkstreamId == project && p.OrganizationId == org && p.RepositoryId == repository && p.Status == "Active", ct);
        if (pipeline == null)
        {
            var env = await db.Set<ProjectEnvironments>().AsNoTracking().SingleOrDefaultAsync(e =>
                e.WorkstreamId == project && e.OrganizationId == org && e.AssessmentRepositoryId == repository, ct);
            if (env?.ReadinessStatus == "SourceOnly") return null;
            var status = await db.Set<ProjectPipeline>().Where(p => p.WorkstreamId == project &&
                p.OrganizationId == org && p.RepositoryId == repository)
                .OrderByDescending(p => p.Revision).Select(p => p.Status).FirstOrDefaultAsync(ct);
            if (status is "Rejected" or "ChangesRequested") return env?.ReadinessAction ?? "The team must revise the pipeline.";
            return status == null ? env?.ReadinessAction ?? "Awaiting an approved web pipeline." :
                $"The {status} pipeline needs owner review in Project Delivery.";
        }
        if (pipeline.WebRoot == null) return "The pipeline does not provide a QA site.";
        if (await ActiveGapAsync(db, pipeline, now, ct) is { } reason) return reason;
        if (pipeline.Engine == "Recipe" && pipeline.ApprovedBy != pipeline.ActorId &&
            await ProviderGapAsync(db, org, ProjectPipelines.Recipe(pipeline), now, ct) is { } provider)
            return provider;
        if (!await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct) ||
            !await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org, ProjectPipelineCapabilities.Propose, ct) ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, repository, ct))
            return "Review builder grants and project repository access.";
        if (await db.Set<PipelineRun>().AnyAsync(r => r.PipelineId == pipeline.Id &&
            (r.Status == "Blocked" || r.Status == "Failed") && db.Set<QualityReservation>()
                .Any(q => q.RunId == r.Id && q.Status == "Queued"), ct))
            return "Resolve the failed QA build in Project Delivery before scheduling more browser reviews.";
        return null;
    }

    // An assessment is a scoped builder assignment. A discretionary proposal, replacement,
    // owner pause or explicit source-only choice is never an automatic activation request.
    public static async Task<string?> DelegationGapAsync(CSweetDbContext db, ProjectPipeline p,
        ProjectEnvironments env, WorkDeliveryPlan plan, DateTimeOffset now, CancellationToken ct)
    {
        var org = p.OrganizationId;
        var project = p.WorkstreamId;
        if (p.Revision != 1) return "Replacement pipelines need owner review.";
        if (p.Status is not ("Proposed" or "Active") ||
            env.OrganizationId != org || env.WorkstreamId != project || env.ReadinessStatus == "SourceOnly" ||
            plan.WorkstreamId != project || plan.OrganizationId != org || plan.Status is not ("Active" or "Draft") ||
            !await db.Workstreams.AnyAsync(w => w.Id == project && w.OrganizationId == org &&
                (w.Status == WorkstreamStatus.Approved || w.Status == WorkstreamStatus.Active), ct))
            return "Check the project and current delivery plan.";
        var authority = await db.WorkstreamAuthorityEnvelopes.AsNoTracking().SingleOrDefaultAsync(a =>
            a.OrganizationId == org && a.WorkstreamId == project, ct);
        if (authority == null || authority.ExpiresAt <= now) return "Project delegation is missing or expired.";
        var allowed = JsonSerializer.Deserialize<string[]>(authority.AgentAuthorizedActionKeysJson) ?? [];
        var reserved = JsonSerializer.Deserialize<string[]>(authority.HumanRequiredActionKeysJson) ?? [];
        if (reserved.Contains("pipeline-activation") || reserved.Contains(Selection))
            return "Project policy reserves pipeline activation or toolchain selection for human review.";
        if (Required.Except(allowed).Any() || Required.Intersect(reserved).Any())
            return "Build, validation and preview must be delegated without a human approval requirement.";

        var branches = WorkDeliveryService.Branches(plan).Where(b => b.Scope == WorkExecutionScopes.Release).ToArray();
        if (branches.Length != 1 || branches[0].RepositoryId != p.RepositoryId ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, p.RepositoryId, ct) ||
            !await db.SourceControlRepositories.AnyAsync(r => r.OrganizationId == org && r.Id == p.RepositoryId &&
                r.ArchivedAt == null && r.Status == SourceControlRepositoryStatus.Ready && r.Connection != null &&
                r.Connection.Status == SourceControlConnectionStatus.Connected, ct))
            return "The approved project repository must be connected and available.";
        if (!await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == p.ActorId &&
                u.AgentInstallationId == p.InstallationId && u.IsActive && u.ArchivedAt == null &&
                (db.Workstreams.Any(w => w.Id == project && w.AccountableManagerOrganizationUserId == u.Id) ||
                 db.WorkstreamSupervisionAssignments.Any(s => s.WorkstreamId == project &&
                     s.SupervisorOrganizationUserId == u.Id && s.EndsAt == null) ||
                 db.TeamMemberships.Any(m => m.OrganizationId == org && m.OrganizationUserId == u.Id && m.EndedAt == null &&
                     db.WorkstreamTeamAssignments.Any(t => t.WorkstreamId == project && t.TeamId == m.TeamId && t.EndsAt == null))), ct) ||
            !await ProjectPipelines.GrantedAsync(db, p.InstallationId, org, ProjectPipelineCapabilities.Propose, ct) ||
            !await ProjectPipelines.GrantedAsync(db, p.InstallationId, org, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct))
            return "The project builder needs current proposal and build access.";

        var choices = await PipelineAssessment.CurrentDecisionsAsync(db, org, project, ct);
        if (p.Engine == ProjectPipelines.RepositoryEngine)
        {
            // Permission to select a certified toolchain does not authorize repository code.
            if (!allowed.Contains("pipeline-activation"))
                return "The project has not delegated repository pipeline activation.";
            if (p.AssessmentId == null || env.AssessmentId != p.AssessmentId || env.AssessmentPlanId != plan.Id ||
                env.AssessmentRepositoryId != p.RepositoryId || env.AssessmentInstallationId != p.InstallationId ||
                p.Status == "Proposed" && env.ResolverId != p.ActorId || branches[0].Build != null || choices.Length != 0 ||
                p.WebRoot != "." || ProjectPipelines.Definition(p).Execution != new RepositoryExecution() ||
                !await ProjectPipelines.GrantedAsync(db, p.InstallationId, org, ProjectPipelineCapabilities.Read, ct) ||
                !await db.SourceControlRepositories.AnyAsync(r => r.Id == p.RepositoryId && r.OrganizationId == org &&
                    r.IsPrivate && r.Connection!.OrganizationId == org, ct))
                return "Only the assigned builder’s standard repository assessment can activate automatically.";
            return null;
        }
        if (p.Engine != "Recipe") return "Review the pipeline type.";
        var spec = ProjectPipelines.Recipe(p);
        if (branches[0].Build is { } approved)
        {
            if (!PipelineAssessment.SameBuild(approved, spec))
                return "The proposal differs from the approved delivery specification.";
        }
        else if (env.AssessmentId == null || env.AssessmentPlanId != plan.Id ||
            env.AssessmentRepositoryId != p.RepositoryId || env.AssessmentInstallationId != p.InstallationId ||
            !allowed.Contains(Selection))
            return "Only the assigned builder can activate a delegated assessment.";

        if (choices.Length > 1 || choices.Length == 0 && branches[0].Build == null)
            return "A single current project decision must identify the build.";
        if (choices is [var decision])
        {
            if (decision.Status != "Decided" || decision.DecidedByOrganizationUserId == null ||
                !Guid.TryParse(decision.SelectedOptionId, out var provider) || provider != spec.ProviderInstallationId)
                return "A current toolchain decision must select this certified provider.";
            // Retain an active legacy grant or an explicit approved plan. A provider alone cannot select a new build.
            if (decision.TypeDataJson != null || (p.Status != "Active" && branches[0].Build == null))
            {
                var choice = PipelineAssessment.SelectedPipeline(decision);
                if (choice == null || choice.WebRoot != p.WebRoot || !PipelineAssessment.SameBuild(choice.Build, spec))
                    return "Review the exact build and output selected for this project.";
            }
        }

        return await ProviderGapAsync(db, org, spec, now, ct, p.WebRoot != null);
    }

    public static async Task<string?> ProviderGapAsync(CSweetDbContext db, Guid org, WorkDeliveryBuildSpecification spec,
        DateTimeOffset now, CancellationToken ct, bool requiresWeb = false)
    {
        var certified = await (from e in db.ToolchainInstallationEligibilities
            join d in db.ToolchainAdapterDefinitions on e.ToolchainDefinitionId equals d.Id
            join i in db.AgentInstallations on e.ProviderInstallationId equals i.Id
            where e.OrganizationId == org && e.ToolchainDefinitionId == spec.ToolchainDefinitionId &&
                e.ProviderInstallationId == spec.ProviderInstallationId && e.RevokedAt == null && e.ExpiresAt > now &&
                i.BusinessId == org.ToString() && i.IsEnabled && i.RevisionStatus == PluginRevisionStatus.Active &&
                i.SetupState == PluginSetupState.Ready && i.PackageVersion != null &&
                i.PackageVersion.AgentId == d.ProviderPackageId && i.PackageVersion.Version == d.ProviderPackageVersion &&
                i.PackageVersion.ArtifactSignature != null && i.PackageVersion.PackageDigest != null
            select new { d.DefinitionJson,
                Available = db.ExecutionNodeProviders.Any(n => n.IsAvailable && n.SupportsToolchainBuildWorkloads &&
                    n.GuestImageDigest == e.EnvironmentImageDigest && n.ExecutionNode != null &&
                    n.ExecutionNode.Status == ExecutionNodeStatus.Ready && n.ExecutionNode.LastHeartbeatAt >= now.AddMinutes(-2))
            }).FirstOrDefaultAsync(ct);
        if (certified == null) return "An active, certified build provider is required.";
        using var manifest = JsonDocument.Parse(certified.DefinitionJson);
        if (requiresWeb && (!manifest.RootElement.TryGetProperty("previewModes", out var modes) ||
            !modes.EnumerateArray().Any(m => m.GetString() is "live-web" or "web-static")))
            return "The selected provider must support web preview.";
        if (!manifest.RootElement.GetProperty("recipes").EnumerateArray().Any(r =>
                r.GetProperty("key").GetString() == spec.RecipeKey &&
                r.GetProperty("targetKeys").EnumerateArray().Any(t => t.GetString() == spec.TargetKey) &&
                r.GetProperty("operations").EnumerateArray().Any(o => o.GetString() == "build")))
            return "The selected recipe and target are not certified for builds.";
        return certified.Available ? null : WaitingForOffice;
    }

    public static async Task NotifyOwnersAsync(CSweetDbContext db, Guid org, Guid project, string key,
        string reason, DateTimeOffset now, CancellationToken ct)
    {
        var owners = await db.CoreOrganizationUsers.Where(u => u.OrganizationId == org && u.IsActive &&
            u.ArchivedAt == null && u.PermissionLevel == OrganizationPermissionLevel.Owner && u.ApplicationUserId != null)
            .Select(u => u.Id).ToListAsync(ct);
        foreach (var owner in owners)
        {
            var dedupe = $"pipeline-review:{project:N}:{owner:N}:{key}";
            if (await db.UserNotifications.AnyAsync(n => n.OrganizationId == org &&
                n.RecipientOrganizationUserId == owner && n.DeduplicationKey == dedupe, ct)) continue;
            db.UserNotifications.Add(new UserNotification { Id = Guid.NewGuid(), OrganizationId = org,
                RecipientOrganizationUserId = owner, CreatedAt = now, Severity = NotificationSeverity.Important,
                Category = "PipelineReview", Title = "Review the project build pipeline", Body = reason,
                ActionUri = $"/organizations/{org:D}/projects/{project:D}?tab=delivery", DeduplicationKey = dedupe });
        }
    }
}
