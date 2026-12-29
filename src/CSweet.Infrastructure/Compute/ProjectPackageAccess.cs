using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

// Callers verify the human owner's authority. Keep the project list, decision and
// any grants for already waiting operations in the caller's transaction.
public static class ProjectPackageAccess
{
    public const string ApprovalRequired = "Package restore requires owner approval.";

    internal static ComputeNodePackage? Pin(SoftwareItem item)
    {
        if (item.Kind != "library" || !item.Source.StartsWith("https://registry.npmjs.org/", StringComparison.Ordinal))
            return null;
        var pin = new ComputeNodePackage(item.Source, item.Integrity);
        try
        {
            // Apply the provider's URL and integrity rules even for manually declared software.
            new ComputeNodeDependencies(new string('0', 64), [pin]).Validate();
            var package = ComputeSoftware.Package(pin);
            return package.Name == item.Name && package.Version == item.Version &&
                pin.Url == $"https://{ComputeNodeDependencies.Registry}/{item.Name}/-/{item.Name.Split('/')[^1]}-{item.Version}.tgz"
                ? pin : null;
        }
        catch (ArgumentException) { return null; }
    }

    internal static async Task ApproveAsync(CSweetDbContext db, Guid org, Guid project, Guid owner,
        IEnumerable<SoftwareItem> items, DateTimeOffset now, CancellationToken ct)
    {
        var additions = items.Select(Pin).OfType<ComputeNodePackage>().ToArray();
        if (additions.Length == 0) return;
        var policy = await MergeAsync(db, org, project, owner, additions, now, ct);
        var pins = JsonSerializer.Deserialize<ComputeNodePackage[]>(policy.PinsJson, ComputeProtocol.Json)!.ToHashSet();
        // A review callback denied before dispatch has no operation ID in its reply.
        // The existing grant wake lets it resubmit the same command and recover its receipt.
        var waiting = await (from env in db.ComputeEnvironments.AsNoTracking()
            join op in db.ComputeOperations.AsNoTracking() on env.Id equals op.EnvironmentId
            where env.OrganizationId == org && env.WorkstreamId == project && env.LeaseExpiresAt > now &&
                env.DesiredState == ComputeDesiredState.Running && env.TeardownConfirmedAt == null &&
                op.OrganizationId == org && op.InstallationId == env.InstallationId && op.Generation == env.Generation &&
                op.Action == InfrastructureActions.Execute && op.Status == "Blocked" &&
                op.FailureCode == "dispatch-authority-denied" && op.WorkloadJson != null &&
                !db.ScopedActionGrants.Any(g => g.Id == op.Id)
            select new { env, op }).ToListAsync(ct);
        foreach (var (env, op) in waiting.Select(x => (x.env, x.op)))
        {
            if (!ComputeBroker.WasDeniedBeforeDispatch(op) ||
                JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson!, ComputeProtocol.Json) is not
                    { NodeDependencies.Packages.Count: > 0, Command: not null } workload ||
                workload.NodeDependencies.Packages.Except(pins).Any()) continue;
            var spec = JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json)!;
            if (spec.NetworkPolicy.Mode != ComputeNetworkMode.None || spec.OperatingSystem != "linux" ||
                spec.Persistence == ComputePersistence.Persistent) continue;
            db.ScopedActionGrants.Add(Grant(env, op.Id, spec, workload.Validate("linux"), policy.ApprovedBy, now));
        }
    }

    public static async Task<ComputeProjectPackages> MergeAsync(CSweetDbContext db, Guid org, Guid project,
        Guid owner, IReadOnlyCollection<ComputeNodePackage> additions, DateTimeOffset now, CancellationToken ct)
    {
        var policy = await db.ComputeProjectPackages.AsTracking().SingleOrDefaultAsync(p =>
            p.OrganizationId == org && p.WorkstreamId == project, ct);
        var prior = JsonSerializer.Deserialize<ComputeNodePackage[]>(policy?.PinsJson ?? "[]", ComputeProtocol.Json)!;
        var merged = prior.Union(additions).ToArray();
        if (merged.Length > 2048) throw new InvalidOperationException("Review the project's package approvals.");
        if (policy == null) db.ComputeProjectPackages.Add(policy = new() { OrganizationId = org, WorkstreamId = project });
        if (merged.Length != prior.Length)
        {
            policy.PinsJson = JsonSerializer.Serialize(merged, ComputeProtocol.Json);
            policy.ApprovedBy = owner;
            policy.UpdatedAt = now;
            policy.Revision++;
        }
        return policy;
    }

    internal static ScopedActionGrant Grant(ComputeEnvironment env, Guid operation, ComputeSpecification spec,
        ComputeWorkload workload, Guid owner, DateTimeOffset now)
    {
        var constraints = ComputeGrantConstraints.ForRestore(spec, env.Id, workload);
        if (!constraints.Allows(spec, 0)) throw new UnauthorizedAccessException();
        return new()
        {
            Id = operation, SubjectId = env.InstallationId, OrganizationId = env.OrganizationId,
            SubjectKind = GrantSubjectKind.AgentInstallation, ScopeKind = GrantScopeKind.Workstream, ScopeId = env.WorkstreamId,
            GrantedBySubjectKind = GrantSubjectKind.OrganizationUser, GrantedBySubjectId = owner,
            Action = InfrastructureActions.Outbound, GrantedAt = now, ExpiresAt = env.LeaseExpiresAt,
            ConstraintsJson = JsonSerializer.Serialize(constraints with { FromProjectPackages = true }, ComputeProtocol.Json)
        };
    }
}
