using System.Text.Json;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class PipelineAuthority
{
    private const string Selection = "routine-certified-toolchain-selection";
    private static readonly string[] Required = ["build", "validation", "preview"];

    public static async Task EvaluateAsync(CSweetDbContext db, ProjectPipeline pipeline, ProjectEnvironments env,
        WorkDeliveryPlan? plan, DateTimeOffset now, CancellationToken ct)
    {
        var gap = plan == null ? "Review this pipeline outside the assigned assessment." :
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
        env.ReadinessAction = gap ?? "The assigned builder activated the certified pipeline under project authority.";
        env.Revision++;
        await PipelineAssessment.NotifyManagerAsync(db, env, now, ct);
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
            return status == null ? env?.ReadinessAction ?? "Awaiting an approved web pipeline." :
                $"The {status} pipeline needs owner review in Project Delivery.";
        }
        if (pipeline.WebRoot == null) return "The pipeline does not provide a QA site.";
        if (await ActiveGapAsync(db, pipeline, now, ct) is { } reason) return reason;
        if (pipeline.ApprovedBy != pipeline.ActorId &&
            await ProviderGapAsync(db, org, ProjectPipelines.Definition(pipeline).Build, now, ct) is { } provider)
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
        if (p.Revision != 1 || p.Status is not ("Proposed" or "Active") ||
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
        if (Required.Except(allowed).Any() || Required.Intersect(reserved).Any() ||
            reserved.Contains("pipeline-activation") || reserved.Contains(Selection))
            return "Build, validation and preview must be delegated without a human approval requirement.";

        var spec = ProjectPipelines.Definition(p).Build;
        var branches = WorkDeliveryService.Branches(plan).Where(b => b.Scope == WorkExecutionScopes.Release).ToArray();
        if (branches.Length != 1 || branches[0].RepositoryId != p.RepositoryId ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, p.RepositoryId, ct) ||
            !await db.SourceControlRepositories.AnyAsync(r => r.OrganizationId == org && r.Id == p.RepositoryId &&
                r.ArchivedAt == null && r.Status == SourceControlRepositoryStatus.Ready && r.Connection != null &&
                r.Connection.Status == SourceControlConnectionStatus.Connected, ct))
            return "The approved project repository must be connected and available.";
        if (branches[0].Build is { } approved)
        {
            if (approved.ToolchainDefinitionId != spec.ToolchainDefinitionId ||
                approved.ProviderInstallationId != spec.ProviderInstallationId || approved.RecipeKey != spec.RecipeKey ||
                approved.TargetKey != spec.TargetKey || !JsonElement.DeepEquals(approved.Configuration, spec.Configuration))
                return "The proposal differs from the approved delivery specification.";
        }
        else if (env.AssessmentId == null || env.AssessmentPlanId != plan.Id ||
            env.AssessmentRepositoryId != p.RepositoryId || env.AssessmentInstallationId != p.InstallationId ||
            !allowed.Contains(Selection) || spec.TargetKey != "web" || p.WebRoot != "dist" ||
            spec.Configuration.ValueKind != JsonValueKind.Object || spec.Configuration.EnumerateObject().Any() ||
            (await PipelineAssessment.MatchTermsAsync(db, plan, [spec.RecipeKey.Split('.')[0]], ct)).Length != 1)
            return "Only the assigned builder's standard web assessment can activate automatically.";

        var choices = await db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == org &&
            d.WorkstreamId == project && d.AuthorityRuleKey == Selection && d.SupersededByDecisionId == null)
            .Select(d => new { d.Status, d.SelectedOptionId, d.DecidedByOrganizationUserId }).ToListAsync(ct);
        if (choices.Count == 0 && branches[0].Build == null || choices.Any(d => d.Status != "Decided" ||
            d.DecidedByOrganizationUserId == null || !Guid.TryParse(d.SelectedOptionId, out var selected) ||
            selected != spec.ProviderInstallationId))
            return "A current toolchain decision must select this certified provider.";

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
        return await ProviderGapAsync(db, org, spec, now, ct, branches[0].Build == null);
    }

    internal static async Task<string?> ProviderGapAsync(CSweetDbContext db, Guid org, WorkDeliveryBuildSpecification spec,
        DateTimeOffset now, CancellationToken ct, bool requiresLiveWeb = false)
    {
        var certified = await (from e in db.ToolchainInstallationEligibilities
            join d in db.ToolchainAdapterDefinitions on e.ToolchainDefinitionId equals d.Id
            join i in db.AgentInstallations on e.ProviderInstallationId equals i.Id
            where e.OrganizationId == org && e.ToolchainDefinitionId == spec.ToolchainDefinitionId &&
                e.ProviderInstallationId == spec.ProviderInstallationId && e.RevokedAt == null && e.ExpiresAt > now &&
                i.BusinessId == org.ToString() && i.IsEnabled && i.RevisionStatus == PluginRevisionStatus.Active &&
                i.SetupState == PluginSetupState.Ready && i.PackageVersion != null &&
                i.PackageVersion.AgentId == d.ProviderPackageId && i.PackageVersion.Version == d.ProviderPackageVersion &&
                i.PackageVersion.ArtifactSignature != null && i.PackageVersion.PackageDigest != null &&
                db.ExecutionNodeProviders.Any(n => n.IsAvailable && n.SupportsToolchainBuildWorkloads &&
                    n.GuestImageDigest == e.EnvironmentImageDigest && n.ExecutionNode != null &&
                    n.ExecutionNode.Status == ExecutionNodeStatus.Ready && n.ExecutionNode.LastHeartbeatAt >= now.AddMinutes(-2))
            select d.DefinitionJson).FirstOrDefaultAsync(ct);
        if (certified == null) return "A certified provider and existing Office build capacity are required.";
        using var manifest = JsonDocument.Parse(certified);
        if (requiresLiveWeb && (!manifest.RootElement.TryGetProperty("previewModes", out var modes) ||
            !modes.EnumerateArray().Any(m => m.GetString() == "live-web")))
            return "The selected provider must support live web preview.";
        if (!manifest.RootElement.GetProperty("recipes").EnumerateArray().Any(r =>
                r.GetProperty("key").GetString() == spec.RecipeKey &&
                r.GetProperty("targetKeys").EnumerateArray().Any(t => t.GetString() == spec.TargetKey) &&
                r.GetProperty("operations").EnumerateArray().Any(o => o.GetString() == "build")))
            return "The selected recipe and target are not certified for builds.";
        return null;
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
