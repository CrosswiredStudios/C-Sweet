using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Resolve software from the actual provision receipt, never the current catalog alias or an agent's claim.</summary>
public static class ComputeSoftware
{
    internal const string Pending = "software-approval-required";
    internal const string Missing = "software-inventory-required";

    internal static bool WaitingForSoftware(ComputeOperation operation) => operation is
        { Status: "Blocked", FailureCode: Pending or Missing, Attempts: 0, DispatchLeaseId: null,
          DispatchLeaseExpiresAt: null, CompletedAt: null, ResultJson: null, LastResultSequence: 0, LastResultDigest: null };

    internal static bool ValidDigest([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? digest) => digest is { Length: 71 } &&
        digest.StartsWith("sha256:", StringComparison.Ordinal) &&
        !digest.AsSpan(7).ContainsAnyExcept("0123456789abcdef".AsSpan());

    internal static SoftwareItem Image(string name, string digest) =>
        new("tool", name, digest, "image:" + digest, digest[7..], "Run project software on this image");

    internal static SoftwareItem Package(ComputeNodePackage pin)
    {
        var uri = new Uri(pin.Url);
        var path = uri.AbsolutePath.TrimStart('/');
        var separator = path.IndexOf("/-/", StringComparison.Ordinal);
        var name = separator > 0 ? path[..separator] : Path.GetFileName(path);
        var filename = Path.GetFileName(path);
        var prefix = name.Split('/')[^1] + "-";
        var version = filename.StartsWith(prefix, StringComparison.Ordinal) && filename.EndsWith(".tgz", StringComparison.Ordinal)
            && filename.Length > prefix.Length + 4 ? filename[prefix.Length..^4] : pin.Integrity;
        return new("library", name, version, pin.Url, pin.Integrity, "Project build");
    }

    internal static async Task<SoftwareItem[]?> InventoryAsync(CSweetDbContext db, Guid org,
        string digest, CancellationToken ct)
    {
        var json = await db.Set<ComputeImageInventory>().AsNoTracking()
            .Where(x => x.OrganizationId == org && x.ImageDigest == digest)
            .Select(x => x.ItemsJson).SingleOrDefaultAsync(ct);
        return json == null ? null : JsonSerializer.Deserialize<SoftwareItem[]>(json, ComputeProtocol.Json);
    }

    // Ask only on admission or at a dispatch boundary. Transfers and re-reads never create new approvals.
    internal static async Task<string?> CheckAsync(CSweetDbContext db, ComputeEnvironment env, ComputeOperation op,
        DateTimeOffset now, bool request, CancellationToken ct, Action<ComputeWorkload>? prepareDispatch = null)
    {
        if (op.OrganizationId != env.OrganizationId || op.InstallationId != env.InstallationId || op.EnvironmentId != env.Id)
            return Missing;
        if (op.Action is InfrastructureActions.Destroy or InfrastructureActions.Stop) return null;
        var dedicated = env.DesiredEnvironmentKey.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal);
        var supervised = op.WorkloadJson != null &&
            op.IdempotencyKey?.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal) == true;
        var managed = false;
        if (dedicated || supervised)
        {
            if (!await RepositoryGuest.AuthorizedAsync(db, env, op, now, ct, () => managed = true)) return Pending;
            // Only dedicated jobs hide the base image behind the signed supervisor.
            // Existing, explicitly bound guests must keep their own image permissions too.
            if (dedicated && !managed) return null;
        }
        var org = env.OrganizationId;
        var json = op.Action == InfrastructureActions.Provision ? op.TemplateJson :
            await db.ComputeOperations.AsNoTracking().Where(x => x.EnvironmentId == env.Id && x.OrganizationId == org &&
                x.InstallationId == env.InstallationId && x.Action == InfrastructureActions.Provision && x.Status == "Completed")
                .Select(x => x.TemplateJson).SingleOrDefaultAsync(ct);
        if (json == null) return Missing;
        var template = JsonSerializer.Deserialize<ComputeTemplate>(json, ComputeProtocol.Json);
        var spec = JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json);
        if (spec == null || template?.Matches(spec) != true || !ValidDigest(template.ImageDigest)) return Missing;
        var reviews = new SoftwareReviews(db, org, env.WorkstreamId, now);
        var image = Image(template.Id, template.ImageDigest);
        var office = OfficeComputePlacement.IsOfficeProvider(env.ProviderId);
        if (office)
        {
            if (!await OfficeComputePlacement.VerifiedImageAsync(db, env, template, now, ct)) return Missing;
            if (!await reviews.CheckPlatformImageAsync(image, op.Id, env.InstallationId, request, ct)) return Pending;
        }
        if (managed)
        {
            var job = op.WorkloadJson == null ? null :
                JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson, ComputeProtocol.Json)?.Validate(spec.OperatingSystem);
            return office && await OfficeNodeBuild.PrepareAsync(db, env, op, template, spec, job, prepareDispatch, ct)
                ? null : Missing;
        }
        var inventory = await InventoryAsync(db, org, template.ImageDigest, ct);
        var items = new List<SoftwareItem>();
        if (!office) items.Add(image);
        if (inventory != null) items.AddRange(inventory);
        var workload = op.WorkloadJson == null ? null :
            JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson, ComputeProtocol.Json)?.Validate(spec.OperatingSystem);
        if (workload?.NodeDependencies is { } pins)
            items.AddRange(pins.Packages.Select(Package));
        // A retained guest can reuse a previous restore without mentioning it in a new command.
        // Include attempted restores too, since a partial install can leave accessible files behind.
        if (op.Action != InfrastructureActions.Provision)
        {
            var prior = await db.ComputeOperations.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.EnvironmentId == env.Id && x.Generation < op.Generation && x.Action == InfrastructureActions.Execute &&
                (x.Attempts > 0 || x.Status == "Completed") && x.WorkloadJson != null &&
                x.WorkloadJson.Contains("\"nodeDependencies\""))
                .Select(x => x.WorkloadJson!).ToArrayAsync(ct);
            foreach (var jsonWorkload in prior)
                if (JsonSerializer.Deserialize<ComputeWorkload>(jsonWorkload, ComputeProtocol.Json)?.NodeDependencies is { } restored)
                    items.AddRange(restored.Packages.Select(Package));
        }
        var distinct = items.DistinctBy(SoftwareReviews.Identity).Take(2049).ToArray();
        if (distinct.Length > 2048) return Missing;
        var approved = request
            ? await reviews.RequireAsync(env.InstallationId, op.Id, distinct, ct) == null
            : await reviews.CoveredAsync(op.Id, distinct, ct);
        if (!approved) return Pending;
        // A verified base image covers only the built-in operations. General commands
        // still require a registered, enforced inventory. Never infer it from a filename.
        if (inventory == null)
            return office && await OfficeTestSoftware.CoversAsync(db, env, op, spec, template, workload, ct, prepareDispatch)
                ? null : Missing;
        if (!supervised && workload?.EffectiveCommand is { } command && !inventory.Any(x =>
            x.Kind == "tool" && x.Source == "guest:" + command.Executable)) return Missing;
        return null;
    }

    // A retained provider has a second immutable artifact in addition to its guest image.
    // It must not inherit permission from certification, a compute grant, or a previous project.
    public static async Task<string?> LegacyAsync(CSweetDbContext db, Domain.Core.DeliveryBuildRecord build,
        string image, string? artifact, DateTimeOffset now, bool request, CancellationToken ct,
        SoftwareItem[]? dependencies = null)
    {
        if (build.CertificationRunId != null && build.RepositoryId == Guid.Empty) return null;
        if (build.WorkstreamId == Guid.Empty || !ValidDigest(image) || !ValidDigest(artifact)) return Missing;
        var inventory = await InventoryAsync(db, build.OrganizationId, image, ct);
        var retained = build.SoftwareInventoryJson == null ? [] :
            JsonSerializer.Deserialize<ComputeNodePackage[]>(build.SoftwareInventoryJson, ComputeProtocol.Json)!;
        SoftwareItem[] items = [
            Image("Build image", image),
            new("tool", build.RecipeKey, artifact, "provider:" + build.ProviderInstallationId.ToString("D"),
                artifact[7..], "Run retained build provider"),
            .. inventory ?? [], .. retained.Select(Package), .. dependencies ?? []
        ];
        var reviews = new SoftwareReviews(db, build.OrganizationId, build.WorkstreamId, now);
        var approved = request ? await reviews.RequireAsync(build.RequestedByInstallationId ?? build.ProviderInstallationId,
            build.Id, items, ct) == null : await reviews.CoveredAsync(build.Id, items, ct);
        if (!approved) return Pending;
        return inventory == null ? Missing : null;
    }

    internal static async Task<bool> LeaseAllowedAsync(CSweetDbContext db, Domain.Setup.ExecutionWorkloadAssignment assignment,
        DateTimeOffset now, CancellationToken ct)
    {
        if (assignment.WorkloadKind != Domain.Setup.ExecutionWorkloadKind.ToolchainBuild) return true;
        var build = await db.DeliveryBuilds.AsNoTracking().SingleOrDefaultAsync(x => x.Id == assignment.DeliveryBuildId, ct);
        return build != null && await LegacyAsync(db, build, assignment.GuestImageDigest,
            assignment.ArtifactDigest, now, false, ct) == null;
    }

    internal static async Task HoldAsync(CSweetDbContext db, ComputeEnvironment env, ComputeOperation op,
        DateTimeOffset now, CancellationToken ct)
    {
        if (await CheckAsync(db, env, op, now, true, ct) is not string reason) return;
        op.Status = "Blocked";
        env.LastFailureCode = op.FailureCode = reason;
    }

    // Decisions are wake hints. The authorizer must still check all grants and inventory before signing.
    internal static async Task WakeAsync(CSweetDbContext db, Guid org, Guid? project, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var build in await db.DeliveryBuilds.AsTracking().Where(b => b.OrganizationId == org &&
            (project == null || b.WorkstreamId == project) && b.Status == "Queued" &&
            (b.FailureCode == Pending || b.FailureCode == Missing)).ToArrayAsync(ct))
        {
            build.FailureCode = build.FailureSummary = null;
            build.Revision++;
            build.UpdatedAt = now;
        }
        var rows = await Held(db).Where(x => x.Environment.OrganizationId == org &&
            (project == null || x.Environment.WorkstreamId == project)).ToArrayAsync(ct);
        foreach (var row in rows)
        {
            // A partial decision must not queue a restore just to block it again.
            // The decision and the wake commit together, so include tracked changes.
            if (row.Operation.FailureCode == Pending && row.Operation.WorkloadJson is { } json &&
                JsonSerializer.Deserialize<ComputeWorkload>(json, ComputeProtocol.Json)?.NodeDependencies is { } pins)
            {
                var reviews = new SoftwareReviews(db, org, row.Environment.WorkstreamId, now);
                if (!await reviews.CoveredAfterDecisionAsync(row.Operation.Id,
                    pins.Packages.Select(Package).ToArray(), ct)) continue;
            }
            Resume(row, now);
        }
    }

    // Called in the authenticated heartbeat transaction after the new offer is visible.
    // Older installations can be waiting for the image decision or for its inventory.
    public static async Task RecoverOfficeAsync(CSweetDbContext db, Guid office, DateTimeOffset now, CancellationToken ct)
    {
        const int limit = 32;
        var rows = await Held(db).Where(x => x.Environment.ProviderNodeId == office &&
            OfficeComputePlacement.OfficeProviders.Contains(x.Environment.ProviderId) && x.Environment.LeaseExpiresAt > now &&
            x.Environment.DesiredState == ComputeDesiredState.Running &&
            (x.Operation.Action == InfrastructureActions.Provision || x.Operation.Action == InfrastructureActions.Start ||
                x.Operation.Action == InfrastructureActions.Restart || x.Operation.FailureCode == Missing))
            .OrderBy(x => x.Operation.NextAttemptAt).ThenBy(x => x.Operation.Id).Take(limit + 1).ToListAsync(ct);
        foreach (var row in rows.Take(limit))
        {
            if (await CheckAsync(db, row.Environment, row.Operation, now, true, ct) == null)
                Resume(row, now);
            else if (rows.Count > limit && row.Operation.NextAttemptAt < now)
            {
                // A batch of permanent refusals must not starve later holds. Leave the
                // operation blocked and its wake untouched while rotating the next batch.
                row.Operation.NextAttemptAt = now;
                row.Operation.Revision++;
            }
        }
        if (rows.Count > 0) await db.SaveChangesAsync(ct);
    }

    private sealed class HeldOperation
    {
        public required ComputeOperation Operation { get; init; }
        public required ComputeEnvironment Environment { get; init; }
        public required ComputeProviderWake Wake { get; init; }
    }

    private static IQueryable<HeldOperation> Held(CSweetDbContext db) =>
            from op in db.ComputeOperations.AsTracking()
            join env in db.ComputeEnvironments.AsTracking() on op.EnvironmentId equals env.Id
            join wake in db.ComputeProviderWakes.AsTracking() on op.Id equals wake.Id
            where op.OrganizationId == env.OrganizationId && op.InstallationId == env.InstallationId
                && op.Generation == env.Generation && env.TeardownConfirmedAt == null && op.Status == "Blocked" &&
                op.Attempts == 0 && op.DispatchLeaseId == null && op.DispatchLeaseExpiresAt == null &&
                op.CompletedAt == null && op.ResultJson == null && op.LastResultSequence == 0 && op.LastResultDigest == null &&
                (op.FailureCode == Pending || op.FailureCode == Missing)
            select new HeldOperation { Operation = op, Environment = env, Wake = wake };

    private static void Resume(HeldOperation row, DateTimeOffset now)
    {
        row.Operation.Status = "Pending";
        row.Environment.LastFailureCode = row.Operation.FailureCode = null;
        row.Operation.NextAttemptAt = row.Environment.UpdatedAt = row.Wake.NextAttemptAt = now;
        row.Wake.PublishedAt = null;
        row.Wake.Revision++;
        row.Operation.Revision++;
    }
}
