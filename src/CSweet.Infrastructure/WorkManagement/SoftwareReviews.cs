using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Approval is independent of repository access, compute and pipeline activation.</summary>
public sealed class SoftwareReviews(CSweetDbContext db, Guid org, Guid project, DateTimeOffset now)
{
    private IQueryable<ProjectSoftware> Rows => db.Set<ProjectSoftware>().AsTracking()
        .Where(x => x.OrganizationId == org && x.WorkstreamId == project);
    private IQueryable<ProjectSoftwarePolicy> Policies => db.Set<ProjectSoftwarePolicy>().AsTracking()
        .Where(p => p.OrganizationId == org && p.WorkstreamId == project);

    public static string Identity(SoftwareItem item) => RepositoryPipelineRules.Identity(item);

    private static SoftwareItem Item(ProjectSoftware x) => JsonSerializer.Deserialize<SoftwareItem>(x.ItemJson)!;
    private static SoftwareDelegation Policy(ProjectSoftwarePolicy? p) => p == null
        ? new(0, null, false, false, false, null)
        : new(p.Revision, p.InstallationId, p.Tools, p.Libraries, p.OwnRequests, p.ExpiresAt);

    private async Task<SoftwareReviewer[]> CandidatesAsync(CancellationToken ct)
    {
        var people = await (from u in db.CoreOrganizationUsers
            where u.OrganizationId == org && u.IsActive && u.ArchivedAt == null &&
                u.EmployeeType == EmployeeType.Agent && u.AgentInstallationId != null &&
                (db.Workstreams.Any(w => w.OrganizationId == org && w.Id == project && w.AccountableManagerOrganizationUserId == u.Id) ||
                db.WorkstreamSupervisionAssignments.Any(s => s.OrganizationId == org && s.WorkstreamId == project &&
                    s.SupervisorOrganizationUserId == u.Id && s.EndsAt == null) ||
                db.TeamMemberships.Any(m => m.OrganizationId == org && m.OrganizationUserId == u.Id && m.EndedAt == null &&
                    db.WorkstreamTeamAssignments.Any(t => t.OrganizationId == org && t.WorkstreamId == project &&
                        t.TeamId == m.TeamId && t.EndsAt == null)))
            select new SoftwareReviewer(u.AgentInstallationId!.Value, u.DisplayName)).ToArrayAsync(ct);
        var eligible = new List<SoftwareReviewer>();
        foreach (var u in people)
            if (await ProjectPipelines.GrantedAsync(db, u.InstallationId, org, ProjectPipelineCapabilities.Software, ct))
                eligible.Add(u);
        return eligible.ToArray();
    }

    private async Task<SoftwareReviewAuthority> AuthorityAsync(CancellationToken ct)
    {
        var policy = Policy(await Policies.AsNoTracking().SingleOrDefaultAsync(ct));
        return new(policy, policy.InstallationId.HasValue ? await CandidatesAsync(ct) : [], now);
    }

    private void Audit(Guid actor, Guid subject, long revision, object value) =>
        db.Add(new SoftwareAudit { Id = Guid.CreateVersion7(), OrganizationId = org, WorkstreamId = project,
            ActorId = actor, SubjectId = subject, Revision = revision, At = now, Snapshot = JsonSerializer.Serialize(value) });

    private void Notify(Guid installation, Guid subject, long revision)
    {
        var data = new { projectId = project, change = "pipeline.software", subject, revision };
        var wake = new GenericResourceEvent(Guid.NewGuid(), now, new(org, project, null, null, null, null, null, project, null, null),
            "ProjectSoftware", subject, revision, "pipeline", data.change, JsonSerializer.SerializeToElement(data));
        db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, TargetInstallationId = installation,
            EventType = ProjectPipelineCapabilities.Changed, DataJson = WorkDeliveryService.Encode(wake),
            IdempotencyKey = $"software:{subject:N}:{revision}", OccurredAt = now, NextAttemptAt = now });
    }

    private Task InvalidateAsync(CancellationToken ct) => PipelineAssessment.InvalidateAsync(db, org, project, null,
        new { projectId = project, change = "pipeline.software" }, now, ct);

    private async Task RequireOwnerAsync(Guid owner, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(x => x.Id == owner && x.OrganizationId == org &&
            x.ApplicationUserId != null && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Human &&
            x.PermissionLevel == OrganizationPermissionLevel.Owner, ct))
            throw new UnauthorizedAccessException("Only a current human owner can manage software policy.");
    }

    public async Task SetPolicyAsync(Guid owner, SoftwareDelegation request, CancellationToken ct)
    {
        await RequireOwnerAsync(owner, ct);
        var p = await Policies.SingleOrDefaultAsync(ct);
        if ((p?.Revision ?? 0) != request.Revision) throw new InvalidOperationException("Refresh approval settings.");
        if (request.InstallationId is Guid target &&
            (!request.Tools && !request.Libraries || request.ExpiresAt == null || request.ExpiresAt <= now ||
            !(await CandidatesAsync(ct)).Any(x => x.InstallationId == target)))
            throw new ArgumentException("Choose a current project reviewer, scope and future expiry.");
        if (p == null) db.Add(p = new ProjectSoftwarePolicy { WorkstreamId = project, OrganizationId = org });
        p.Revision++;
        p.InstallationId = request.InstallationId;
        p.Tools = p.InstallationId != null && request.Tools;
        p.Libraries = p.InstallationId != null && request.Libraries;
        p.OwnRequests = p.InstallationId != null && request.OwnRequests;
        p.ExpiresAt = p.InstallationId != null ? request.ExpiresAt : null;
        Audit(owner, project, p.Revision, Policy(p));
        // Never transfer an outstanding human decision by changing future policy.
        foreach (var row in await Rows.Where(x => x.State == "Pending" && x.Reviewer != null).ToListAsync(ct))
        {
            row.Reviewer = null;
            row.Revision++;
            row.UpdatedAt = now;
            Audit(owner, row.Id, row.Revision, row);
        }
        await PipelineAssessment.InvalidateAsync(db, org, project, owner, new { projectId = project, change = "software.policy" }, now, ct);
        await db.SaveChangesAsync(ct);
    }

    internal async Task<IQueryable<ProjectSoftware>> OwnerPendingAsync(CancellationToken ct)
    {
        var pending = Rows.AsNoTracking().Where(x => x.State == "Pending");
        var authority = await AuthorityAsync(ct);
        return authority.Resolve(pending).Where(x => x.Reviewer == null).Select(x => x.Request);
    }

    public async Task<SoftwareQueue> ReadAsync(Guid? after, CancellationToken ct, Guid? itemId = null)
    {
        var policy = Policy(await Policies.AsNoTracking().SingleOrDefaultAsync(ct));
        var candidates = await CandidatesAsync(ct);
        var authority = new SoftwareReviewAuthority(policy, candidates, now);
        var query = Rows.AsNoTracking();
        if (itemId.HasValue) query = query.Where(x => x.Id == itemId);
        // Keep outstanding decisions ahead of history even on projects with many dependencies.
        if (after is Guid cursor)
        {
            var pending = await query.AnyAsync(x => x.Id == cursor && x.State == "Pending", ct);
            query = pending ? query.Where(x => x.State != "Pending" || x.Id.CompareTo(cursor) > 0)
                : query.Where(x => x.State != "Pending" && x.Id.CompareTo(cursor) > 0);
        }
        var rows = await authority.Resolve(query.OrderByDescending(x => x.State == "Pending").ThenBy(x => x.Id).Take(101))
            .ToArrayAsync(ct);
        return new(policy, candidates, new(rows.Take(100).Select(assignment =>
        {
            var x = assignment.Request;
            return new SoftwareReview(x.Id, Item(x), x.State, x.Revision, x.Requester, assignment.Reviewer,
                x.DecidedBy, x.Reason, x.UpdatedAt, x.OperationId, x.PolicyRevision);
        }).ToArray(), rows.Length > 100 ? rows[99].Request.Id : null));
    }

    public async Task<bool> CoveredAsync(Guid operation, SoftwareItem[] items, CancellationToken ct)
    {
        if (items.Length == 0) return true;
        var keys = items.Select(Identity).Distinct().ToArray();
        var grants = await Rows.AsNoTracking().Where(x => keys.Contains(x.Identity) &&
            (x.State == "Approved" || x.State == "Once" && x.OperationId == operation))
            .Select(x => x.Identity).Distinct().CountAsync(ct);
        return grants == keys.Length;
    }

    // Wake checks run before the decision commits. Resolve tracked states in memory
    // without submitting new review requests for other held operations.
    internal async Task<bool> CoveredAfterDecisionAsync(Guid operation, SoftwareItem[] items, CancellationToken ct)
    {
        var keys = items.Select(Identity).Distinct().ToArray();
        var rows = await Rows.Where(x => keys.Contains(x.Identity)).ToListAsync(ct);
        return rows.Where(x => x.State == "Approved" || x.State == "Once" && x.OperationId == operation)
            .Select(x => x.Identity).Distinct().Count() == keys.Length;
    }

    // Platform verification is evidence about the base computer, never a project grant.
    // Only an untouched request for this operation can be retired during upgrade.
    internal async Task<bool> CheckPlatformImageAsync(SoftwareItem image, Guid operation, Guid requester,
        bool reconcile, CancellationToken ct)
    {
        var key = Identity(image);
        var row = await Rows.Where(x => x.Identity == key && x.State != "Once")
            .OrderByDescending(x => x.UpdatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (row == null || row.State is "Approved" or "Superseded") return true;
        if (row.State != "Pending" || row.DecidedBy != null || row.Reason != null) return false;
        if (reconcile && row.OperationId == operation && row.Requester == requester)
        {
            row.State = "Superseded";
            row.Reason = "C-Sweet verified the built-in test computer. No project software permission was granted.";
            row.Reviewer = null;
            row.UpdatedAt = now;
            row.Revision++;
            Audit(Guid.Empty, row.Id, row.Revision, row);
            await InvalidateAsync(ct);
        }
        return true;
    }

    // Caller commits requests, wait state and outbox together.
    public async Task<string?> RequireAsync(Guid requester, Guid? operation, SoftwareItem[] items, CancellationToken ct)
    {
        if (items.Length == 0) return null;
        if (items.Length > 2048) throw new ArgumentException("Review at most 2048 items.");
        var inventory = items.DistinctBy(Identity).ToDictionary(Identity);
        var keys = inventory.Keys.ToArray();
        var previous = await Rows.Where(x => keys.Contains(x.Identity)).OrderByDescending(x => x.UpdatedAt)
            .ThenByDescending(x => x.Id).ToListAsync(ct);
        previous.InsertRange(0, db.ChangeTracker.Entries<ProjectSoftware>()
            .Where(e => e.State == EntityState.Added && e.Entity.OrganizationId == org && e.Entity.WorkstreamId == project)
            .Select(e => e.Entity));
        // A replacement may need the exact same libraries. An unanswered choice
        // for a superseded operation cannot authorize the new operation even once.
        var earlier = previous.Where(x => operation.HasValue && x.OperationId.HasValue && x.OperationId != operation &&
            x.Requester == requester && x.State == "Pending" && x.DecidedBy == null && x.Reason == null)
            .Select(x => x.OperationId!.Value).Distinct().ToArray();
        HashSet<Guid> superseded = earlier.Length == 0 ? [] : await (
            from op in db.ComputeOperations
            join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
            where earlier.Contains(op.Id) && op.OrganizationId == org && op.InstallationId == requester &&
                env.OrganizationId == org && env.WorkstreamId == project && env.InstallationId == requester &&
                op.Status == "Superseded" && op.Attempts == 0 && op.ResultJson == null
            select op.Id).ToHashSetAsync(ct);
        var authority = await AuthorityAsync(ct);
        bool changed = false;
        string? hold = null;
        foreach (var (key, item) in inventory)
        {
            if (previous.Any(x => x.Identity == key && (x.State == "Approved" ||
                x.State == "Once" && x.OperationId == operation))) continue;
            var last = previous.FirstOrDefault(x => x.Identity == key && x.State != "Once");
            if (last?.State is "Declined" or "Revoked" or "Alternatives")
            {
                hold = $"Software {last.State}: {item.Name}. {last.Reason}";
                continue;
            }
            hold ??= "Waiting for tool and library approval.";
            if (last?.State == "Pending")
            {
                if (last.OperationId is Guid prior && superseded.Contains(prior) && last.Requester == requester &&
                    last.DecidedBy == null && last.Reason == null)
                {
                    last.OperationId = operation;
                    last.UpdatedAt = now;
                    last.Revision++;
                    Audit(requester, last.Id, last.Revision, last);
                    Notify(last.Reviewer ?? requester, last.Id, last.Revision);
                    changed = true;
                }
                continue;
            }
            var row = new ProjectSoftware { Id = Guid.CreateVersion7(), OrganizationId = org, WorkstreamId = project,
                Requester = requester, Identity = key, OperationId = operation, ItemJson = JsonSerializer.Serialize(item),
                PolicyRevision = authority.Revision, UpdatedAt = now, Reviewer = authority.Assign(item, requester) };
            db.Add(row);
            Audit(requester, row.Id, row.Revision, row);
            Notify(row.Reviewer ?? requester, row.Id, row.Revision);
            changed = true;
        }
        if (changed) await InvalidateAsync(ct);
        return hold;
    }

    public async Task DecideAsync(Guid actor, Guid? installation, SoftwareDecision decision, CancellationToken ct)
    {
        if (installation == null) await RequireOwnerAsync(actor, ct);
        else if (!await db.CoreOrganizationUsers.AnyAsync(x => x.Id == actor && x.OrganizationId == org &&
            x.AgentInstallationId == installation && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Agent, ct))
            throw new UnauthorizedAccessException("Invalid software reviewer.");
        if (decision.Items is not { Length: > 0 and <= 2048 } || decision.Items.Any(x => x == null) ||
            decision.Action is not ("Approved" or "Once" or "Declined" or "Alternatives" or "Revoked" or "Refer" or "Reopen") ||
            string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Length > 512)
            throw new ArgumentException("Select items, decision and reason.");
        var ids = decision.Items.Select(x => x.Id).ToArray();
        var authority = await AuthorityAsync(ct);
        var assignments = await authority.Resolve(Rows.Where(x => ids.Contains(x.Id))).ToArrayAsync(ct);
        if (assignments.Length != ids.Length || assignments.Any(x => !decision.Items.Contains(new(x.Request.Id, x.Request.Revision))))
            throw new InvalidOperationException("The software review has changed.");
        foreach (var assignment in assignments)
        {
            var row = assignment.Request;
            if (installation is Guid reviewer && !authority.CanDecide(assignment, reviewer, Item(row), decision.Action))
                throw new UnauthorizedAccessException("Only the current authorized reviewer can decide.");
            var allowed = decision.Action switch
            {
                "Revoked" => row.State is "Approved" or "Once",
                "Reopen" => row.State is "Declined" or "Alternatives" or "Revoked" &&
                    !await Rows.AnyAsync(x => x.Identity == row.Identity && x.Id != row.Id && x.State == "Pending", ct),
                "Once" => row.State == "Pending" && row.OperationId != null,
                _ => row.State == "Pending"
            };
            if (!allowed) throw new InvalidOperationException("Refresh the outstanding software decisions.");
        }
        foreach (var assignment in assignments)
        {
            var row = assignment.Request;
            row.State = decision.Action is "Refer" or "Reopen" ? "Pending" : decision.Action;
            row.Reviewer = null;
            row.DecidedBy = actor;
            row.Reason = decision.Reason;
            row.UpdatedAt = now;
            row.Revision++;
            Audit(actor, row.Id, row.Revision, row);
            Notify(row.Requester, row.Id, row.Revision);
        }
        if (installation == null && decision.Action == "Approved")
            await Compute.ProjectPackageAccess.ApproveAsync(db, org, project, actor,
                assignments.Select(a => Item(a.Request)), now, ct);
        await InvalidateAsync(ct);
        if (decision.Action is "Approved" or "Once")
            await Compute.ComputeSoftware.WakeAsync(db, org, project, now, ct);
        foreach (var run in await db.Set<PipelineRun>().AsTracking().Where(r => r.WorkstreamId == project &&
            r.Status == "WaitingApproval").ToArrayAsync(ct))
        {
            run.Status = "Queued";
            run.DueAt = now;
            run.Revision++;
        }
        await db.SaveChangesAsync(ct);
    }
}
