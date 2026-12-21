using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed record WorkBoardCardOwner(Guid? EmployeeId, Guid? InstallationId, Guid? WorkerId, string? DisplayName)
{
    // A stage can be revisited. Use the execution cursor even when two visits have the same timestamp.
    public static IQueryable<WorkStageExecution> CurrentStages(CSweetDbContext db, Guid organizationId) =>
        db.WorkStageExecutions.AsNoTracking().Where(s => s.ItemExecution != null &&
            s.ItemExecution.SprintExecution!.OrganizationId == organizationId &&
            (s.ItemExecution.SprintExecution.Status == WorkSprintExecutionStatus.Active ||
             s.ItemExecution.SprintExecution.Status == WorkSprintExecutionStatus.Paused) &&
            s.StageKey == s.ItemExecution.CurrentStageKey && s.Traversal == s.ItemExecution.Traversal);

    public static WorkBoardCardOwner ForStage(Guid? employee, Guid? installation, WorkOrchestrationPrincipalKind kind) =>
        new(employee, installation, null, kind == WorkOrchestrationPrincipalKind.PlatformAction ? "Platform" : null);

    // Resolve only the effective assignments for the caller's readable tickets, in one directory read.
    public static async Task<Dictionary<Guid, WorkBoardCardOwner>> ResolveAsync(CSweetDbContext db, Guid organizationId,
        IReadOnlyDictionary<Guid, WorkBoardCardOwner> assignments, CancellationToken token)
    {
        if (assignments.Count == 0) return [];
        var employeeIds = assignments.Values.Select(x => x.EmployeeId).OfType<Guid>().Distinct().ToArray();
        var installationIds = assignments.Values.Select(x => x.InstallationId).OfType<Guid>().Distinct().ToArray();
        var workerIds = assignments.Values.Select(x => x.WorkerId).OfType<Guid>().Distinct().ToArray();
        var members = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            (employeeIds.Contains(x.Id) || (x.AgentInstallationId.HasValue && installationIds.Contains(x.AgentInstallationId.Value)) ||
             (x.WorkerId.HasValue && workerIds.Contains(x.WorkerId.Value))))
            .Select(x => new { x.Id, x.AgentInstallationId, x.WorkerId, x.DisplayName }).ToListAsync(token);
        return assignments.ToDictionary(pair => pair.Key, pair =>
        {
            var owner = pair.Value;
            var member = members.FirstOrDefault(x =>
                owner.EmployeeId.HasValue ? x.Id == owner.EmployeeId :
                owner.InstallationId.HasValue ? x.AgentInstallationId == owner.InstallationId :
                owner.WorkerId.HasValue && x.WorkerId == owner.WorkerId);
            return member is null ? owner : new WorkBoardCardOwner(member.Id,
                owner.InstallationId ?? member.AgentInstallationId, owner.WorkerId ?? member.WorkerId, member.DisplayName);
        });
    }
}
