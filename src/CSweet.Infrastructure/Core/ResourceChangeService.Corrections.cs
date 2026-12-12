using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class ResourceChangeService
{
    private static void RestoreCorrectedVacancy(List<ResourceChangeRoleDelta> deltas, ResourceChangeRole role, int occupied)
    {
        if (role.Headcount <= occupied) return;
        deltas.RemoveAll(x => x.Role.RoleKey == role.RoleKey);
        deltas.Add(occupied == 0 ? new("Add", role, null) :
            new("Increase", role, role with { Headcount = occupied }));
    }

    // Older approvals recorded a retained corrected role as Modify or Unchanged.
    // Project the same opening on event delivery and reconnect, without editing
    // the signed-off proposal, reviving a cancelled hire or creating a new key.
    private async Task RestoreLegacyCorrectedVacanciesAsync(Guid organization,
        List<ResourceChangeRequestResponse> requests, CancellationToken token)
    {
        var ids = requests.Where(x => x.CorrectionId.HasValue && x.Status == "Approved").Select(x => x.Id).ToArray();
        if (ids.Length == 0) return;
        var completed = await db.StaffingCorrections.AsNoTracking().Where(x => x.OrganizationId == organization &&
            x.Status == "Completed" && x.ReplacementRequestId.HasValue && ids.Contains(x.ReplacementRequestId.Value))
            .ToDictionaryAsync(x => x.Id, token);
        var resolver = new ApprovedStaffingLineage(db, organization);
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            if (request.CorrectionId is not Guid id || !completed.TryGetValue(id, out var correction) ||
                correction.ReplacementRequestId != request.Id || correction.SourceRequestId != request.SupersedesRequestId ||
                request.Roles.SingleOrDefault(x => x.RoleKey == correction.RoleKey) is not { } role ||
                request.Deltas.Any(x => x.Role.RoleKey == role.RoleKey && x.ChangeKind is "Add" or "Increase")) continue;
            var lineage = await resolver.ResolveAsync(request.Id, role.RoleKey, token);
            if (lineage is null || lineage.Current.Id != request.Id || !lineage.SourceIds.Contains(correction.SourceRequestId)) continue;
            var ancestors = lineage.SourceIds.Where(x => x != request.Id).ToArray();
            var occupied = await db.WorkforcePlans.Where(x => x.OrganizationId == organization &&
                x.RoleKey == role.RoleKey && x.SourceResourceChangeRequestId.HasValue &&
                ancestors.Contains(x.SourceResourceChangeRequestId.Value)).SumAsync(x => x.FulfilledHeadcount, token);
            var deltas = request.Deltas.ToList();
            RestoreCorrectedVacancy(deltas, role, occupied);
            requests[i] = request with { Deltas = deltas };
        }
    }

    private async Task<StaffingCorrection?> ValidateCorrectionAsync(Guid organization, Guid requester,
        ResourceChangeRequestRecord? previous, Guid? correctionId, CancellationToken token)
    {
        var pending = previous is null ? null : await db.StaffingCorrections.SingleOrDefaultAsync(x =>
            x.OrganizationId == organization && x.SourceRequestId == previous.Id && x.Status == "Pending", token);
        if (pending is null && correctionId is null) return null;
        if (pending is null || pending.Id != correctionId || previous!.RequesterOrganizationUserId != requester ||
            previous.Status != ResourceChangeRequestStatus.Approved)
            throw new InvalidOperationException("Re-read the pending staffing correction and submit a revision bound to its current approved source.");
        if (pending.ReplacementRequestId is { } replacement && await db.ResourceChangeRequests.AnyAsync(x => x.Id == replacement && x.Status == ResourceChangeRequestStatus.Pending, token))
            throw new InvalidOperationException("The correction already has a proposal awaiting manager review.");
        return pending;
    }

    private async Task<IReadOnlyList<StaffingCorrectionResponse>> ReadCorrectionsAsync(Guid organization, Guid actor,
        Guid? sourceId, CancellationToken token)
    {
        var rows = await (from correction in db.StaffingCorrections.AsNoTracking()
            join source in db.ResourceChangeRequests.AsNoTracking() on correction.SourceRequestId equals source.Id
            where correction.OrganizationId == organization && source.OrganizationId == organization && correction.Status == "Pending" &&
                (source.RequesterOrganizationUserId == actor || source.ManagerOrganizationUserId == actor) &&
                (sourceId == null || source.Id == sourceId || correction.ReplacementRequestId == sourceId)
            orderby correction.CreatedAt
            select new { Correction = correction, Source = source }).Take(100).ToListAsync(token);
        return rows.Select(x => StaffingCorrectionService.Map(x.Correction, x.Source)).ToArray();
    }
}
