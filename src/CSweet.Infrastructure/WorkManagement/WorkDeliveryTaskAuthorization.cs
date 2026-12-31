using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class WorkDeliveryTaskAuthorization
{
    // A general create grant or a retained file grant is not a lease to publish a
    // contribution. Leave ordinary documents and legacy tasks on their own grants.
    public static async Task RequireDocumentWriterAsync(CSweetDbContext db, Guid org, Guid? origin,
        Guid employee, Guid installation, string runtime, TimeProvider clock, CancellationToken ct)
    {
        if (origin is not Guid id) return;
        var task = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t =>
            t.OrganizationId == org && t.Id == id,ct);
        if (task?.PlanningSpecificationJson is not { } json || WorkEvidenceOwnership.Parse(json) == null) return;
        if (!Guid.TryParse(runtime,out var instance) || task.ArchivedAt != null ||
            task.Status != WorkTaskStatus.Running)
            throw new UnauthorizedAccessException("This document requires the current assigned writer.");

        // Serialize the effect with lease settlement and cancellation. Check the
        // authoritative clock after acquiring the locks, including after a wait.
        if (db.Database.IsNpgsql())
        {
            if (db.Database.CurrentTransaction == null)
                throw new InvalidOperationException("Task document publication requires a transaction.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT 1 FROM "AgentWorkAttempts" l
                JOIN "AgentWorkItems" w ON w."Id" = l."AgentWorkItemId"
                JOIN "WorkExecutionAttempts" a ON a."AgentWorkItemId" = w."Id"
                JOIN "WorkStageExecutions" s ON s."Id" = a."StageExecutionId"
                JOIN "WorkItemExecutions" i ON i."Id" = s."ItemExecutionId"
                JOIN "WorkSprintExecutions" e ON e."Id" = i."SprintExecutionId"
                JOIN "CoreWorkTasks" t ON t."Id" = i."WorkItemId"
                WHERE l."RuntimeInstanceId" = {instance} AND l."FinishedAt" IS NULL
                  AND t."Id" = {id} AND t."OrganizationId" = {org}
                FOR SHARE
                """,ct);
        }
        var now = await db.LeaseTimeAsync(clock,ct);
        var current = await db.WorkStageExecutions.AsNoTracking().AnyAsync(s =>
            s.ItemExecution!.WorkItemId == id && s.ItemExecution.WorkItem!.ArchivedAt == null &&
            s.ItemExecution.WorkItem.Status == WorkTaskStatus.Running &&
            db.WorkItemStageAssignments.Any(a => a.WorkItemId == id && a.StageKey == s.StageKey &&
                a.OrganizationUserId == employee && a.AgentInstallationId == installation) &&
            s.ItemExecution.WorkItem.AssignmentRevision == task.AssignmentRevision &&
            s.ItemExecution.WorkItem.PlanningRevision == task.PlanningRevision &&
            s.ItemExecution.SprintExecution!.OrganizationId == org &&
            s.ItemExecution.SprintExecution.Status == WorkSprintExecutionStatus.Active &&
            s.ItemExecution.Status == WorkItemExecutionStatus.Running &&
            s.ItemExecution.CurrentStageKey == s.StageKey && s.ItemExecution.Traversal == s.Traversal &&
            s.Status == WorkStageExecutionStatus.Running && s.OrganizationUserId == employee &&
            s.AgentInstallationId == installation && (s.StageKey == "development" || s.StageKey == "specialist-execution") &&
            s.Attempts.Any(a => a.Status == WorkExecutionAttemptStatus.Running &&
                a.AgentWorkItem!.Status == AgentWorkStatus.Leased && a.AgentWorkItem.AgentInstallationId == installation &&
                a.AgentWorkItem.OrganizationId == org.ToString() && a.AgentWorkItem.DeadlineAt > now &&
                a.AgentWorkItem.Attempts.Any(l => l.RuntimeInstanceId == instance && l.FinishedAt == null &&
                    l.Attempt == a.AgentWorkItem.AttemptCount && l.LeaseExpiresAt > now)),ct);
        if (!current) throw new UnauthorizedAccessException("This runtime has no active author lease for the document.");
        await WorkEvidenceOwnership.RequireCompleteAsync(db,task,ct);
    }

    public static async Task PreventManualCompletionAsync(CSweetDbContext db, WorkTask item, CancellationToken ct)
    {
        if (item.TypeKey == WorkItemTypeKeys.WorkflowTicketV1)
            throw new InvalidOperationException("Complete this workflow ticket through its declared steps.");
        var bound = item.DeliverySpecificationJson is { } json &&
            JsonSerializer.Deserialize<WorkItemDeliverySpecification>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.DeliveryPlanId.HasValue == true;
        var board = item.BoardId.HasValue ? await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.BoardId, ct) : null;
        var revised = board?.ProfileKey is WorkBoardProfileKeys.SoftwareDeliveryV2 or WorkBoardProfileKeys.ProjectDeliveryV2 ||
            board is not null && await db.WorkOrchestrationPolicyRevisions.AnyAsync(x => x.BoardId == board.Id && x.IsPublished &&
                x.Stages.Any(s => s.PlatformAction == HierarchicalWorkflows.TaskIntegrationAction), ct);
        if (bound || revised || await db.WorkDeliveryExecutions.AnyAsync(x => x.WorkItemId == item.Id && x.Status != "Superseded" && x.Status != "Cancelled", ct))
            throw new InvalidOperationException("Complete this work through its declared workflow; a direct move to Done cannot replace the recorded execution.");
    }
    public static async Task<(WorkDeliveryPlan Plan, WorkDeliveryBranchBinding? Branch)> RequireAsync(
        CSweetDbContext db, WorkTask item, CancellationToken ct)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(item.DeliverySpecificationJson ?? "null", json)
            ?? throw new InvalidOperationException("Finalize this task's delivery against its activated plan.");
        if (delivery.DeliveryPlanId is not { } planId)
            throw new InvalidOperationException("Bind this deliverable to its declared delivery plan.");
        var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(x => x.Id == planId && x.OrganizationId == item.OrganizationId && x.Status == "Active", ct)
            ?? throw new InvalidOperationException("The task's delivery plan is not active.");
        var inputs = await RequirePinnedInputsAsync(db, plan, item, ct);
        if (delivery.DeliveryKind == "Artifact")
        {
            if (delivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(delivery.BaseBranch))
                throw new ArgumentException("Artifact delivery does not bind a repository branch.");
            return (plan, null);
        }
        var branches = JsonSerializer.Deserialize<WorkDeliveryBranchBinding[]>(plan.BranchesJson, json)!;
        var branch = branches.Where(b => inputs.Any(s => s.Scope == b.Scope && s.ItemId == b.ItemId) && b.RepositoryId == delivery.RepositoryId && b.SourceBranch == delivery.BaseBranch).DistinctBy(b => b.SourceBranch).SingleOrDefault();
        if (delivery.DeliveryKind != "Code" || branch is null || branch.SourceBranch != delivery.BaseBranch)
            throw new UnauthorizedAccessException("The task must implement against its explicitly authorized integration branch.");
        return (plan, branch);
    }

    // Validate a retained delivery without granting execution or repository access under its plan.
    internal static async Task<WorkDeliveryScopeSnapshot[]> RequirePinnedInputsAsync(
        CSweetDbContext db, WorkDeliveryPlan plan, WorkTask item, CancellationToken ct)
    {
        var inputs = WorkDeliveryService.Scopes(plan).Where(s => s.BoardId == item.BoardId && s.ChildIds.Contains(item.Id)).ToArray();
        if (inputs.Length == 0 || inputs.Any(s => !s.ChildPlanningRevisions.TryGetValue(item.Id, out var revision) || revision != item.PlanningRevision))
            throw new UnauthorizedAccessException("The task's planning is outside the declared evidence inputs.");
        var assignments = await db.WorkItemStageAssignments.AsNoTracking().Where(x => x.WorkItemId == item.Id).ToListAsync(ct);
        var current = WorkDeliveryService.TaskDeliveryDigest(item, assignments);
        if (inputs.Any(s => !s.ChildDeliveryDigests.TryGetValue(item.Id, out var digest) || digest != current))
            throw new InvalidOperationException("Task delivery or staffing changed; pause and amend the plan before executing this task.");
        return inputs;
    }
}
