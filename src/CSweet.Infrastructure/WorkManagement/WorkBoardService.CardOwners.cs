using CSweet.Contracts.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkBoardService
{
    internal async Task<List<WorkBoardItemResponse>> ResolveCardOwnersAsync(
        Guid organizationId, Guid boardId, IReadOnlyList<WorkBoardItemResponse> items, CancellationToken token)
    {
        var ids = items.Select(x => x.Id).ToList();
        var acceptance = items.Any(i => i.Planning?.Workflow != null)
            ? await SprintAcceptance.ReadAsync(db, organizationId, boardId, token, includeCards: true) : null;
        var stages = await WorkBoardCardOwner.CurrentStages(db, organizationId)
            .Where(s => s.ItemExecution!.SprintExecution!.BoardId == boardId && ids.Contains(s.ItemExecution.WorkItemId))
            .Select(s => new { s.ItemExecution!.WorkItemId, s.OrganizationUserId, s.AgentInstallationId, s.PrincipalKind })
            .ToDictionaryAsync(s => s.WorkItemId,
                s => WorkBoardCardOwner.ForStage(s.OrganizationUserId, s.AgentInstallationId, s.PrincipalKind), token);
        var owners = await WorkBoardCardOwner.ResolveAsync(db, organizationId, items.ToDictionary(i => i.Id, i =>
            stages.GetValueOrDefault(i.Id) ?? new WorkBoardCardOwner(i.AssignedEmployeeId, i.AssignedInstallationId,
                i.AssignedWorkerId, i.AssignedDisplayName)), token);
        return items.Select(item =>
        {
            var owner = owners[item.Id];
            return item with
            {
                SprintId = item.SprintId ?? acceptance?.SprintFor(item.Id),
                WaitingForCompute = acceptance?.ComputeWait(item.Id) != null,
                RestoringDependencies = acceptance?.RestoringDependencies(item.Id) == true,
                InputWaitReason = acceptance?.ComputeWait(item.Id) ?? item.InputWaitReason,
                AssignedEmployeeId = owner.EmployeeId,
                AssignedInstallationId = owner.InstallationId,
                AssignedWorkerId = owner.WorkerId,
                AssignedDisplayName = owner.DisplayName
            };
        }).ToList();
    }
}
