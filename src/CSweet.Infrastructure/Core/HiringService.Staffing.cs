using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class HiringService
{
    public async Task<IReadOnlyList<StaffingMatch>> ListStaffingMatchesAsync(Guid org, Guid applicationUser, CancellationToken ct)
    {
        var actor = await RequireStaffingReviewerAsync(org, applicationUser, ct);
        return await new StaffingMatches(db, org).ReadAsync(actor, null, ct);
    }

    private async Task<OrganizationUser> RequireStaffingReviewerAsync(Guid org, Guid applicationUser, CancellationToken ct) =>
        await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org &&
            x.ApplicationUserId == applicationUser && x.IsActive && x.ArchivedAt == null &&
            x.PermissionLevel >= OrganizationPermissionLevel.Manager, ct) ?? throw new UnauthorizedAccessException();

    public async Task DecideMatchAsync(Guid org, Guid applicationUser, DecideStaffingMatch choice, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockHiringOrganizationAsync(org, ct);
        var actor = await RequireStaffingReviewerAsync(org, applicationUser, ct);
        var key = StaffingMatches.Key(choice.RoleId, choice.EmployeeId);
        var status = choice.Approve ? "Accepted" : "Dismissed";
        var prior = await db.BusinessSuggestions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == org && x.Kind == StaffingMatches.Kind && x.Key == key, ct);
        if (prior is not null)
        {
            if (prior.Status != status) throw new InvalidOperationException("This staffing suggestion was already decided.");
            return;
        }
        await new ProjectWorkPolicy(db, TimeProvider.System).LockAsync(org, ct);
        // Serialize the final eligibility check with manual team changes and hires.
        await TeamService.LockAgentAssignmentAsync(db, choice.EmployeeId, ct);
        var match = (await new StaffingMatches(db, org).ReadAsync(actor, [choice.RequestId], ct))
            .SingleOrDefault(x => x.RoleId == choice.RoleId && x.TeamId == choice.TeamId && x.TeamRevision == choice.TeamRevision &&
                x.EmployeeId == choice.EmployeeId && x.InstallationId == choice.InstallationId && x.ProjectId == choice.ProjectId)
            ?? throw new InvalidOperationException("Staffing changed. Refresh to see current availability.");
        var now = DateTimeOffset.UtcNow;
        if (choice.Approve)
        {
            var service = teams ?? throw new InvalidOperationException("Team management is unavailable.");
            var source = await db.ResourceChangeRequests.AsNoTracking().SingleAsync(x => x.Id == match.RequestId && x.OrganizationId == org, ct);
            var plan = await db.WorkforcePlans.Where(x => x.OrganizationId == org && x.TeamId == match.TeamId &&
                x.SourceResourceChangeRequestId == source.Id && x.RoleKey == match.RoleKey &&
                x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount)
                .OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            // The original hire may have been standalone. Account for this existing
            // employee against the approved vacancy without reopening the old hire.
            if (plan is null)
            {
                plan = new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = org, TeamId = match.TeamId,
                    WorkstreamId = match.ProjectId, RequestingInstallationId = source.RequesterInstallationId,
                    SourceResourceChangeRequestId = source.Id, RoleKey = match.RoleKey, Title = match.Title,
                    Objective = source.ProductGoal, Headcount = 1, IdempotencyKey = key, CreatedAt = now, Status = ProposalStatus.Pending };
                db.WorkforcePlans.Add(plan);
            }
            var employee = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(x => x.Id == match.EmployeeId && x.OrganizationId == org, ct);
            await service.AssignFromWorkflowAsync(org, match.TeamId, match.EmployeeId, employee.RoleId, StaffingMatches.Kind, source.Id, ct);
            if (match.ProjectId is Guid project && !await db.ProjectParticipants.AnyAsync(x => x.WorkstreamId == project &&
                    x.OrganizationUserId == match.EmployeeId && x.RemovedAt == null, ct))
                throw new InvalidOperationException("Project membership changed. Refresh staffing before assigning this employee.");
            await RecordRecommendationFulfillmentAsync(plan, match.EmployeeId, null, StaffingMatches.Kind, key, now, ct);
            db.AgentPlatformEventOutbox.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = org, EventType = WorkforceEvents.Changed,
                TargetInstallationId = source.RequesterInstallationId, IdempotencyKey = key,
                DataJson = JsonSerializer.Serialize(new WorkforceChangedEvent(org, employee.Id, "TeamMembershipChanged",
                    [match.TeamId], employee.ReportsToOrganizationUserId, employee.ReportsToOrganizationUserId, now), JsonOptions),
                Status = AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
            });
        }
        db.BusinessSuggestions.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, Kind = StaffingMatches.Kind,
            Key = key, Status = status, CreatedAt = now, UpdatedAt = now,
            DismissedAt = choice.Approve ? null : now, DismissedByOrganizationUserId = choice.Approve ? null : actor.Id });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("staffing.match.decided", nameof(ResourceChangeRequestRecord), match.RequestId,
            $"{actor.Id:D} {status} employee {match.EmployeeId:D} for {match.RoleKey} on team {match.TeamId:D}.", cancellationToken: ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private async Task<bool> HasStaffingMatchAsync(WorkforcePlan plan, CancellationToken ct) =>
        plan.TeamId != null && plan.SourceResourceChangeRequestId is Guid source &&
        (await new StaffingMatches(db, plan.OrganizationId).ReadAsync(null, [source], ct))
            .Any(x => x.RoleKey == plan.RoleKey && x.TeamId == plan.TeamId);

    private async Task<UpsertHiringRecommendationRequest> BindStaffingRequestAsync(Guid org, Guid installation,
        UpsertHiringRecommendationRequest request, WorkforcePlan? existing, CancellationToken token)
    {
        // A new candidate search must not detach a previously reviewed position.
        if (existing is { SourceResourceChangeRequestId: not null } or { TeamId: not null })
        {
            if (request.SourceResourceChangeRequestId.HasValue && request.SourceResourceChangeRequestId != existing.SourceResourceChangeRequestId ||
                request.TeamId.HasValue && request.TeamId != existing.TeamId ||
                request.RoleKey is not null && request.RoleKey != existing.RoleKey ||
                request.WorkstreamId.HasValue && existing.WorkstreamId.HasValue && request.WorkstreamId != existing.WorkstreamId)
                throw new InvalidOperationException("This recommendation already belongs to a different staffing position.");
            return request with
            {
                SourceResourceChangeRequestId = existing.SourceResourceChangeRequestId,
                TeamId = existing.TeamId, RoleKey = existing.RoleKey, WorkstreamId = existing.WorkstreamId ?? request.WorkstreamId,
                Headcount = existing.Headcount, AssignAsProjectManager = existing.AssignAsProjectManager
            };
        }
        if (request.AssignAsProjectManager || request.WorkstreamId is null && request.SourceResourceChangeRequestId is null && request.TeamId is null)
            return request;

        // Recover only via the explicit correction, its original recommender and its approved
        // successor. A similar title in another project never confers staffing authority.
        var matches = await (from correction in db.StaffingCorrections.AsNoTracking()
            join original in db.WorkforcePlans on correction.RecommendationId equals original.Id
            join approved in db.ResourceChangeRequests on correction.ReplacementRequestId equals approved.Id
            where correction.OrganizationId == org && original.OrganizationId == org &&
                original.RequestingInstallationId == installation && original.RoleKey == correction.RoleKey &&
                approved.OrganizationId == org && approved.TeamId != null && approved.TeamId == original.TeamId &&
                approved.CorrectionId == correction.Id && approved.SupersedesRequestId == correction.SourceRequestId &&
                correction.Status == "Completed" && approved.Status == ResourceChangeRequestStatus.Approved &&
                (request.RoleKey == null || correction.RoleKey == request.RoleKey) &&
                (request.SourceResourceChangeRequestId != null ? approved.Id == request.SourceResourceChangeRequestId :
                    request.WorkstreamId == null ? approved.TeamId == request.TeamId :
                    (approved.WorkstreamId == request.WorkstreamId || approved.WorkstreamId == null &&
                        db.WorkstreamTeamAssignments.Any(a => a.OrganizationId == org && a.TeamId == approved.TeamId &&
                            a.WorkstreamId == request.WorkstreamId && a.EndsAt == null)))
            select new { approved.Id, approved.TeamId, approved.WorkstreamId, correction.RoleKey }).Take(2).ToListAsync(token);
        if (matches.Count == 0) return request;
        if (matches is not [var match] || request.TeamId.HasValue && request.TeamId != match.TeamId ||
            match.WorkstreamId.HasValue && request.WorkstreamId.HasValue && request.WorkstreamId != match.WorkstreamId ||
            request.RoleKey is null && !string.Equals(request.Title.Trim(), match.RoleKey, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Read the corrected staffing request and supply its approved role key, team and request ID.");
        var lineage = await new ApprovedStaffingLineage(db, org).ResolveAsync(match.Id, match.RoleKey, token);
        if (lineage is null)
        {
            if (await db.WorkforcePlans.AnyAsync(x => x.OrganizationId == org && x.RequestingInstallationId == installation &&
                    x.SourceResourceChangeRequestId == match.Id && x.RoleKey == match.RoleKey && x.Status == ProposalStatus.Approved, token))
                return request with { SourceResourceChangeRequestId = match.Id, TeamId = match.TeamId, RoleKey = match.RoleKey };
            throw new InvalidOperationException(UnavailableHiringRole);
        }
        var role = lineage.Current.Roles.Single(x => x.IsDesired && x.RoleKey == match.RoleKey);
        return request with { SourceResourceChangeRequestId = match.Id, TeamId = match.TeamId, RoleKey = match.RoleKey,
            WorkstreamId = match.WorkstreamId ?? request.WorkstreamId, Headcount = lineage.Remaining, Title = role.Title, Objective = role.Purpose };
    }
}
