using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// Discovery is independent of release readiness. Only the project environment and the
// durable inbox are written here. An assessment never mutates a delivery plan or a ticket.
public static class PipelineAssessment
{
    public static async Task<ProjectEnvironments?> PlanAsync(CSweetDbContext db, WorkDeliveryPlan plan, CancellationToken ct)
    {
        var branches = WorkDeliveryService.Branches(plan).Where(b => b.Scope == WorkExecutionScopes.Release).ToArray();
        if (branches.Length != 1 || branches[0].Build != null ||
            await db.Set<ProjectPipeline>().AnyAsync(p => p.WorkstreamId == plan.WorkstreamId, ct)) return null;
        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
            e.WorkstreamId == plan.WorkstreamId && e.OrganizationId == plan.OrganizationId, ct);
        if (env?.ReadinessStatus == "SourceOnly") return null;
        if (env?.AssessmentPlanId == plan.Id && env.AssessmentRepositoryId == branches[0].RepositoryId) return env;
        // Multiple drafts may coexist. Keep the selected draft stable until an active plan takes precedence.
        if (env?.AssessmentPlanId is Guid other && other != plan.Id &&
            await db.WorkDeliveryPlans.AnyAsync(p => p.Id == other &&
                (p.Status == "Active" || (plan.Status == "Draft" && p.Status == "Draft")), ct)) return null;
        if (env == null)
        {
            env = new() { WorkstreamId = plan.WorkstreamId, OrganizationId = plan.OrganizationId };
            db.Add(env);
        }
        env.AssessmentPlanId = plan.Id;
        env.AssessmentRepositoryId = branches[0].RepositoryId;
        env.AssessmentFingerprint = null;
        env.AssessmentId = null;
        env.AssessmentWorkId = null;
        env.ResolverId = plan.ManagerOrganizationUserId;
        env.ReadinessStatus = "Pending";
        env.ReadinessAction = "Checking project build access and verification requirements.";
        env.Revision++;
        return env;
    }

    public static async Task ReconcileAsync(CSweetDbContext db, AgentWorkInbox inbox, Guid planId,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId &&
            (p.Status == "Active" || p.Status == "Draft") && db.Workstreams.Any(w => w.Id == p.WorkstreamId &&
                w.OrganizationId == p.OrganizationId && (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved)), ct);
        if (plan == null) return;
        if (await PlanAsync(db, plan, ct) is not { } env)
        {
            await PipelineAuthority.RevisitAsync(db, inbox, plan, now, ct);
            if (tx != null) await tx.CommitAsync(ct);
            return;
        }
        var org = plan.OrganizationId;
        var project = plan.WorkstreamId;
        var repo = env.AssessmentRepositoryId!.Value;
        var builder = await FindBuilderAsync(db, org, project, ct);
        var allowed = await ProjectPipelines.RepositoryAllowedAsync(db, org, project, repo, ct);
        var decisions = await CurrentDecisionsAsync(db, org, project, ct);
        var catalog = decisions.Length == 0 ? [] : await db.ToolchainInstallationEligibilities.Where(e => e.OrganizationId == org &&
            e.RevokedAt == null && e.ExpiresAt > now && db.AgentInstallations.Any(a => a.Id == e.ProviderInstallationId &&
                a.IsEnabled && a.SetupState == PluginSetupState.Ready && a.RevisionStatus == PluginRevisionStatus.Active))
            .OrderBy(e => e.ProviderInstallationId).ThenBy(e => e.ToolchainDefinitionId).ThenBy(e => e.CertificationRunId)
            .Select(e => new { e.ProviderInstallationId, e.ToolchainDefinitionId, e.CertificationRunId,
                Online = db.ExecutionNodeProviders.Any(n => n.IsAvailable && n.SupportsToolchainBuildWorkloads &&
                    n.GuestImageDigest == e.EnvironmentImageDigest && n.ExecutionNode != null &&
                    n.ExecutionNode.Status == ExecutionNodeStatus.Ready && n.ExecutionNode.LastHeartbeatAt >= now.AddMinutes(-2)) })
            .ToArrayAsync(ct);
        var selection = decisions.Length == 1 ? SelectedPipeline(decisions[0]) : null;
        var fingerprint = WorkDeliveryService.Digest(new { plan.Id, plan.ScopeRevision, repo, allowed,
            builder.Actor, builder.Installation, builder.Package, catalog, selection, decisions = decisions.Select(d => new { d.Id, d.Revision }) });
        if (env.AssessmentFingerprint != fingerprint)
        {
            env.Revision++;
            env.AssessmentFingerprint = fingerprint;
            env.AssessmentId = Guid.NewGuid();
            env.AssessmentInstallationId = builder.Installation;
            env.AssessmentWorkId = null;
            env.ResolverId = plan.ManagerOrganizationUserId;
            env.ReadinessStatus = "NeedsOwner";
            if (!allowed) env.ReadinessAction = "Project owner must authorize the repository for the assigned team.";
            else if (builder.Installation == null)
                env.ReadinessAction = "Project owner must assign a builder with pipeline assessment, proposal and build grants.";
            else if (decisions.Length != 0 && catalog.Length == 0)
                env.ReadinessAction = "Build owner must certify a compatible provider with available compute.";
            else
            {
                env.ReadinessStatus = "Assessing";
                env.ResolverId = builder.Actor;
                env.ReadinessAction = decisions.Length == 0 ? "Assigned builder is preparing a repository pipeline." : "Assigned builder is checking the approved recipe.";
                var request = new AssessProjectPipeline(project, repo, env.AssessmentId.Value) { Selection = selection, Execution = decisions.Length == 0 ? new() : null };
                // Project policy verifies the durable assessment on both enqueue and lease.
                // The outer transaction commits the environment and the work together.
                await db.SaveChangesAsync(ct);
                var work = await inbox.EnqueueAsync(org.ToString(), builder.Installation.Value, AgentWorkKind.Capability,
                    ProjectPipelineCapabilities.Assess, JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
                    $"pipeline-assess:{env.AssessmentId:N}", now.AddHours(1), project.ToString("N"),
                    plan.Id.ToString("N"), "ProjectPipeline", project.ToString("D"), 3, ct);
                env.AssessmentWorkId = work.Id;
            }
        }
        else if (env.ReadinessStatus == "Assessing" && env.AssessmentWorkId is Guid workId)
        {
            var result = await inbox.ReadStateAsync(workId, ct);
            if (result.Status is AgentWorkStatus.Leased or AgentWorkStatus.WaitingForBudget ||
                result.Status == AgentWorkStatus.Pending && await db.AgentWorkItems.AnyAsync(w =>
                    w.Id == workId && w.DeadlineAt > now, ct)) return;
            env.ReadinessStatus = "NeedsOwner";
            env.Revision++;
            env.ResolverId = plan.ManagerOrganizationUserId;
            env.ReadinessAction = result.Completion?.Value is { ValueKind: JsonValueKind.Object } value &&
                value.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String &&
                action.GetString() is { Length: > 0 and <= 512 } reason ? reason :
                "Project owner must check the assigned builder's access and retry the assessment.";
        }
        else return;
        if (env.ReadinessStatus == "NeedsOwner")
        {
            await PipelineAuthority.NotifyOwnersAsync(db, org, project, $"assessment:{env.Revision}",
                env.ReadinessAction!, now, ct);
            await NotifyManagerAsync(db, env, now, ct);
        }
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }

    internal static Task<WorkstreamDecisionRecord[]> CurrentDecisionsAsync(CSweetDbContext db, Guid org,
        Guid project, CancellationToken ct) =>
        db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == org && d.WorkstreamId == project &&
            d.AuthorityRuleKey == PipelineAuthority.Selection && d.SupersededByDecisionId == null)
            .OrderBy(d => d.Id).ToArrayAsync(ct);

    // Only the selected option can supply the build. Never infer a recipe from prose or a provider alone.
    internal static PipelineSelection? SelectedPipeline(WorkstreamDecisionRecord d)
    {
        if (d.Status != "Decided" || d.DecidedByOrganizationUserId == null || d.TypeDataJson == null ||
            !Guid.TryParse(d.SelectedOptionId, out var provider)) return null;
        try
        {
            var data = JsonSerializer.Deserialize<PipelineSelectionOptions>(d.TypeDataJson, JsonSerializerOptions.Web);
            if (data?.PipelineChoices == null || !data.PipelineChoices.TryGetValue(d.SelectedOptionId!, out var choice) ||
                choice?.Build is not { } build || build.ProviderInstallationId != provider ||
                build.ToolchainDefinitionId == Guid.Empty || string.IsNullOrWhiteSpace(build.RecipeKey) ||
                string.IsNullOrWhiteSpace(build.TargetKey) || build.Configuration.ValueKind != JsonValueKind.Object ||
                (choice.WebRoot is not (null or ".") && !WebPreviewBundle.ValidPath(choice.WebRoot)))
                return null;
            return choice;
        }
        catch (JsonException) { return null; }
    }

    internal static bool SameBuild(WorkDeliveryBuildSpecification a, WorkDeliveryBuildSpecification b) =>
        a.ToolchainDefinitionId == b.ToolchainDefinitionId && a.ProviderInstallationId == b.ProviderInstallationId &&
        a.RecipeKey == b.RecipeKey && a.TargetKey == b.TargetKey && JsonElement.DeepEquals(a.Configuration, b.Configuration);

    public static async Task NotifyManagerAsync(CSweetDbContext db, ProjectEnvironments env, DateTimeOffset now, CancellationToken ct)
    {
        var recipient = await (from plan in db.WorkDeliveryPlans
            join manager in db.CoreOrganizationUsers on plan.ManagerOrganizationUserId equals manager.Id
            where plan.Id == env.AssessmentPlanId && plan.WorkstreamId == env.WorkstreamId &&
                plan.OrganizationId == env.OrganizationId && manager.OrganizationId == env.OrganizationId &&
                manager.IsActive && manager.ArchivedAt == null
            select new { manager.Id, manager.AgentInstallationId }).SingleOrDefaultAsync(ct);
        var info = new { projectId = env.WorkstreamId, planId = env.AssessmentPlanId, change = "pipeline.readiness",
            status = env.ReadinessStatus, revision = env.Revision };
        if (recipient?.AgentInstallationId is Guid installation)
        {
            var wake = new GenericResourceEvent(Guid.NewGuid(), now, new(env.OrganizationId, env.WorkstreamId,
                null, null, null, null, null, env.WorkstreamId, null, null),
                "ProjectEnvironments", env.WorkstreamId, env.Revision, "pipeline", info.change,
                JsonSerializer.SerializeToElement(info, JsonSerializerOptions.Web));
            db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = env.OrganizationId,
                TargetInstallationId = installation, EventType = WorkDeliveryCapabilities.Changed,
                DataJson = WorkDeliveryService.Encode(wake), IdempotencyKey = $"pipeline-readiness:{env.WorkstreamId:N}:{env.Revision}",
                OccurredAt = now, NextAttemptAt = now });
        }
        await InvalidateAsync(db, env.OrganizationId, env.WorkstreamId, recipient?.Id, info, now, ct);
    }

    public static async Task InvalidateAsync(CSweetDbContext db, Guid org, Guid project, Guid? manager,
        object info, DateTimeOffset now, CancellationToken ct)
    {
        var recipients = await db.CoreOrganizationUsers.Where(u => u.OrganizationId == org && u.IsActive &&
            u.ArchivedAt == null && (u.Id == manager || u.PermissionLevel == OrganizationPermissionLevel.Owner &&
                u.EmployeeType == EmployeeType.Human && u.ApplicationUserId != null)).Select(u => u.Id).ToListAsync(ct);
        if (recipients.Count == 0) return;
        db.ApplicationRealtimeOutbox.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = org,
            RecipientOrganizationUserIdsJson = WorkDeliveryService.Encode(recipients),
            EventType = CSweet.Contracts.Realtime.AppRealtimeEvents.WorkDeliveryChanged,
            Subject = $"organizations/{org:D}/projects/{project:D}/delivery",
            DataJson = WorkDeliveryService.Encode(info),
            Status = CSweet.Domain.Notifications.ApplicationRealtimeOutboxStatus.Pending, OccurredAt = now, NextAttemptAt = now
        });
    }

    private static async Task<(Guid? Actor, Guid? Installation, Guid? Package)> FindBuilderAsync(CSweetDbContext db, Guid org,
        Guid project, CancellationToken ct)
    {
        var candidates = await (from u in db.CoreOrganizationUsers
            join a in db.AgentInstallations on u.AgentInstallationId equals a.Id
            where u.OrganizationId == org && u.IsActive && u.EmployeeType == EmployeeType.Agent && u.ArchivedAt == null && a.IsEnabled && a.BusinessId == org.ToString() &&
                a.SetupState == PluginSetupState.Ready && a.RevisionStatus == PluginRevisionStatus.Active && a.Grant != null &&
                (db.Workstreams.Any(w => w.Id == project && w.AccountableManagerOrganizationUserId == u.Id) ||
                 db.WorkstreamSupervisionAssignments.Any(s => s.WorkstreamId == project &&
                     s.SupervisorOrganizationUserId == u.Id && s.EndsAt == null) ||
                 db.TeamMemberships.Any(m => m.OrganizationId == org && m.OrganizationUserId == u.Id && m.EndedAt == null &&
                    db.WorkstreamTeamAssignments.Any(t => t.WorkstreamId == project && t.TeamId == m.TeamId && t.EndsAt == null)))
            orderby u.Id
            select new { Actor = u.Id, Installation = a.Id, a.PackageVersionId, a.PackageVersion!.ManifestJson, a.Grant!.RequiredCapabilitiesJson }).ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            using var manifest = JsonDocument.Parse(candidate.ManifestJson);
            var grants = JsonSerializer.Deserialize<string[]>(candidate.RequiredCapabilitiesJson) ?? [];
            if (manifest.RootElement.TryGetProperty("provides", out var provides) && provides.ValueKind == JsonValueKind.Array &&
                provides.EnumerateArray().Any(p => p.TryGetProperty("name", out var name) &&
                    name.GetString() == ProjectPipelineCapabilities.Assess) &&
                grants.Contains(ProjectPipelineCapabilities.Read) && grants.Contains(ProjectPipelineCapabilities.Propose) &&
                grants.Contains(DeliveryEvidenceCapabilityNames.BuildRequestV2)) return (candidate.Actor, candidate.Installation, candidate.PackageVersionId);
        }
        return default;
    }
}
