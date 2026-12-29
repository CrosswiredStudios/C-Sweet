using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Contracts.Compute;
using CSweet.Contracts.Setup;
using CSweet.Domain.Compute;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Office.Contracts.ControlPlane;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

public sealed record OfficeComputeImageApproval(Guid OrganizationId, string ImageDigest, string[] Features);
public sealed class OfficeComputeCatalogOptions
{
    public OfficeComputeImageApproval[] ApprovedImages { get; set; } = [];
    public OfficeComputeImageApproval? CombinedInstallImage { get; set; }
    public Guid? CombinedInstallEnrollmentId { get; set; }

    public IEnumerable<OfficeComputeImageApproval> ForBusiness(Guid business)
    {
        var configured = ApprovedImages.Where(x => x.OrganizationId == business).ToArray();
        if (configured.Length != 0) return configured;
        return CombinedInstallImage is { } installed && installed.OrganizationId == business ? [installed] : [];
    }
}

public static class OfficeComputePlacement
{
    public static readonly Version SharedOfficeMinimumVersion = new(0, 20, 0);
    public const string ProviderId = "office-hyperv";
    public const string AppleProviderId = "office-apple-virtualization";
    internal static readonly string[] OfficeProviders = [ProviderId, AppleProviderId];
    public static readonly TimeSpan MaximumHeartbeatAge = TimeSpan.FromSeconds(30);
    public static bool IsOfficeProvider(string? id) => id is ProviderId or AppleProviderId;
    private const string TemplatePrefix = "office-linux-";
    internal static readonly ComputeResources WorkspaceResources = new(2, 2048, 20480);
    private sealed record Capacity(int Slots, ComputeResources Resources, string[]? WorkloadFeatures = null, Guid? ExclusiveBusiness = null, bool Shared = false, string[]? DistributionLabels = null,
        string? VerifiedImageDigest = null);
    public static bool IsSharedOffer(string? json) => json != null && JsonSerializer.Deserialize<Capacity>(json, ComputeProtocol.Json)?.Shared == true;

    public static OfficeWorkspaceBudget? InstalledBudget(string? offer)
    {
        if (offer is null || JsonSerializer.Deserialize<Capacity>(offer, ComputeProtocol.Json) is not { } capacity) return null;
        return new(capacity.Resources.CpuCount, checked((int)capacity.Resources.MemoryMiB), checked((int)capacity.Resources.DiskMiB));
    }

    public static string TemplateId(string digest) => TemplatePrefix + digest.Substring(7, 48);
    public static bool IsOfficeTemplate(string templateId) =>
        templateId.Length == TemplatePrefix.Length + 48 && templateId.StartsWith(TemplatePrefix, StringComparison.Ordinal) &&
        !templateId.AsSpan(TemplatePrefix.Length).ContainsAnyExcept("0123456789abcdef");

    // Called only from the authenticated Office control stream. The business catalog is
    // independently approved in Headquarters. The machine cannot publish its own image there.
    public static async Task ApplyOfferAsync(CSweetDbContext db, ExecutionNode office, OfficeComputeOffer? offer,
        DateTimeOffset now, CancellationToken token, OfficeComputeCatalogOptions? catalog = null)
    {
        office.ComputeTemplateId = null;
        office.ComputeCapacityJson = null;
        if (offer is null || office.ApprovedAt is null || office.RevokedAt is not null || office.CertificateExpiresAt is null || office.CertificateExpiresAt <= now ||
            office.IssuedCertificateBase64 is not { } certificateBase64 ||
            offer.ImageDigest.Length != 71 || !offer.ImageDigest.StartsWith("sha256:", StringComparison.Ordinal) ||
            offer.ImageDigest.AsSpan(7).ContainsAnyExcept("0123456789abcdef") || offer.TemplateId != TemplateId(offer.ImageDigest) ||
            offer.MaximumEnvironments < 1 || offer.CpuCount < 2 || offer.MemoryMib < 2048 || offer.DiskMib < 20480 ||
            offer.Features.Count > 64 || !offer.Features.All(ComputeSpecification.Identifier)) return;
        var apple = office.OperatingSystem == "macos";
        var providerId = apple ? AppleProviderId : ProviderId;
        var architecture = apple ? office.Architecture : "x64";
        if (apple && architecture is not ("arm64" or "x64") ||
            !apple && office.OperatingSystem is not ("windows" or "")) return;
        var pool = await db.ExecutionPools.AsNoTracking().SingleAsync(x => x.Id == office.ExecutionPoolId, token);
        // Older Offices advertise one business. A shared Office omits that field.
        var shared = offer.OrganizationId.Length == 0;
        if (shared && (!Version.TryParse(office.NodeVersion, out var version) || version < SharedOfficeMinimumVersion)) return;
        Guid legacyBusiness = default;
        if (!shared && !Guid.TryParseExact(offer.OrganizationId, "D", out legacyBusiness)) return;
        var businesses = shared ? await db.CoreOrganizations.AsNoTracking()
            .Where(x => x.Status != CSweet.Domain.Core.OrganizationStatus.Deleting && x.Status != CSweet.Domain.Core.OrganizationStatus.DeletionFailed && x.Status != CSweet.Domain.Core.OrganizationStatus.Archived)
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(token) : [legacyBusiness];
        var reservation = shared ? await db.LocalOfficeSetupSessions.AsNoTracking().Where(s => (s.ExecutionNodeId == office.Id ||
            s.UpgradeOfficeId == office.Id && s.AutomaticUpdate && s.TargetVersion == office.NodeVersion) &&
            s.ComputeReservationImageDigest == offer.ImageDigest &&
            (s.Status == LocalOfficeSetupSessionStatus.Ready || s.Status == LocalOfficeSetupSessionStatus.Connected))
            .OrderByDescending(s => s.UpdatedAt).FirstOrDefaultAsync(token) : null;
        var sharedImage = shared && catalog?.CombinedInstallImage is { OrganizationId: var scope } installed && scope == Guid.Empty &&
            catalog.CombinedInstallEnrollmentId is { } enrollment && await db.ExecutionNodeEnrollments.AsNoTracking().AnyAsync(e =>
                e.Id == enrollment && e.ExecutionNodeId == office.Id && e.Status == ExecutionEnrollmentStatus.Approved && e.ApprovedAt != null, token)
            ? installed : null;
        foreach (var business in businesses.Where(b => Allows(pool, b)))
            await RegisterBusinessAsync(db, office, certificateBase64, offer, now, token, catalog, business, shared, reservation, sharedImage, architecture, providerId);
    }

    private static async Task RegisterBusinessAsync(CSweetDbContext db, ExecutionNode office, string certificateBase64, OfficeComputeOffer offer,
        DateTimeOffset now, CancellationToken token, OfficeComputeCatalogOptions? catalog, Guid business, bool shared,
        LocalOfficeSetupSession? reservation, OfficeComputeImageApproval? sharedImage, string architecture, string providerId)
    {
        if (!shared && await db.LocalOfficeSetupSessions.AsNoTracking().AnyAsync(s => s.ExecutionNodeId == office.Id &&
            s.ComputeReservationBusinessId != null && s.ComputeReservationBusinessId != business, token)) return;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(business.ToByteArray(), 0)})", token);
        var template = await db.ComputeTemplates.SingleOrDefaultAsync(x => x.OrganizationId == business &&
            x.TemplateId == offer.TemplateId, token);
        var imageFeatures = offer.Features.ToHashSet(StringComparer.Ordinal);
        var workloadFeatures = new[] { ComputeBuildArchive.Feature, ComputeEvidenceArchive.Feature, "office-review-link-v1", "office-npm-restore-v1" }
            .Where(imageFeatures.Remove).ToArray();
        if (workloadFeatures.Any(f => f == ComputeBuildArchive.Feature || f == ComputeEvidenceArchive.Feature) && !imageFeatures.Contains(ComputeBrowserTest.Feature)) return;
        if (workloadFeatures.Any(f => f.StartsWith("office-", StringComparison.Ordinal)) && !imageFeatures.Contains("docker-apps-v1")) return;
        var approvals = catalog?.ForBusiness(business).ToArray() ?? [];
        if (approvals.Length == 0 && sharedImage != null) approvals = [sharedImage];
        if (shared && template is null && approvals.Length == 0 && reservation != null &&
            (catalog == null || catalog.ApprovedImages.Length == 0 && catalog.CombinedInstallImage == null))
            approvals = [new(business, offer.ImageDigest, ExecutionFleetService.ReservedComputeFeatures(reservation))];
        if (!shared && template is null && approvals.Length == 0 && await db.LocalOfficeSetupSessions.AsNoTracking().SingleOrDefaultAsync(x =>
                x.ExecutionNodeId == office.Id && x.ComputeReservationBusinessId == business &&
                x.ComputeReservationImageDigest == offer.ImageDigest &&
                (x.Status == LocalOfficeSetupSessionStatus.Ready || x.Status == LocalOfficeSetupSessionStatus.Connected) &&
                db.CoreOrganizationUsers.Any(u => u.OrganizationId == business && u.ApplicationUserId == x.CreatedByUserId &&
                    u.IsActive && u.ArchivedAt == null && u.EmployeeType == CSweet.Domain.Core.EmployeeType.Human &&
                    u.PermissionLevel == CSweet.Domain.Core.OrganizationPermissionLevel.Owner), token) is { } reserved)
            approvals = [new(business, offer.ImageDigest, ExecutionFleetService.ReservedComputeFeatures(reserved))];
        if (template is null && approvals.FirstOrDefault(x =>
            x.ImageDigest == offer.ImageDigest && x.Features is { Length: > 0 and <= 64 } &&
            x.Features.Contains("docker") && x.Features.All(ComputeSpecification.Identifier) &&
            MatchesApprovedImageFeatures(x.Features, imageFeatures)) is { } approval &&
            await db.CoreOrganizations.AnyAsync(x => x.Id == business, token))
        {
            var image = new ComputeTemplate(offer.TemplateId, "linux", architecture, approval.ImageDigest,
                approval.Features.Order(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
            template = new() { Id = Guid.NewGuid(), TemplateId = image.Id, Enabled = true, OrganizationId = business,
                TemplateJson = JsonSerializer.Serialize(image, ComputeProtocol.Json), UpdatedAt = now };
            db.ComputeTemplates.Add(template);
        }
        if (template is not { Enabled: true } || JsonSerializer.Deserialize<ComputeTemplate>(template.TemplateJson, ComputeProtocol.Json) is not
            { OperatingSystem: "linux", Enabled: true } definition ||
            definition.Architecture != architecture || definition.Id != offer.TemplateId || definition.ImageDigest != offer.ImageDigest ||
            !definition.Features.Contains("docker") || !MatchesApprovedImageFeatures(definition.Features, imageFeatures)) return;
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificateBase64));
        using var key = cert.GetECDsaPublicKey();
        if (!cert.Thumbprint.Equals(office.CertificateThumbprint, StringComparison.OrdinalIgnoreCase) ||
            key is null || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value) return;
        var spki = key.ExportSubjectPublicKeyInfo();
        var keyId = "office-" + Convert.ToHexStringLower(SHA256.HashData(spki))[..40];
        var node = await db.ComputeNodes.SingleOrDefaultAsync(x => x.Id == office.Id && x.OrganizationId == business, token);
        if (node is null)
        {
            node = new() { Id = office.Id, OrganizationId = business, Name = office.Name, ProviderId = providerId,
                VerificationPublicKeyBase64 = Convert.ToBase64String(spki), KeyId = keyId, Enabled = true, UpdatedAt = now };
            db.ComputeNodes.Add(node);
        }
        else if (node.OrganizationId != business || node.ProviderId != providerId || !node.Enabled ||
            node.VerificationPublicKeyBase64 != Convert.ToBase64String(spki) || node.KeyId != keyId) return;
        var placement = await db.ComputeTemplatePlacements.SingleOrDefaultAsync(x => x.TemplateRegistrationId == template.Id &&
            x.NodeId == office.Id, token);
        if (placement is null)
            db.ComputeTemplatePlacements.Add(new() { Id = Guid.NewGuid(), OrganizationId = business,
                TemplateRegistrationId = template.Id, NodeId = office.Id, Enabled = true, UpdatedAt = now });
        else if (!placement.Enabled || placement.OrganizationId != business) return;
        office.ComputeTemplateId = template.TemplateId;
        var labels = imageFeatures.Where(f => f.StartsWith("distro-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        office.ComputeCapacityJson = JsonSerializer.Serialize(new Capacity(offer.MaximumEnvironments,
            new(offer.CpuCount, offer.MemoryMib, offer.DiskMib), workloadFeatures.Length == 0 ? null : workloadFeatures, shared ? null : business, shared,
            labels.Length == 0 ? null : labels, offer.ImageDigest), ComputeProtocol.Json);
    }

    // Office verifies the signed disk before offering it. Bind the complete digest to the
    // live authenticated offer, approved business placement and original provision receipt.
    internal static async Task<bool> VerifiedImageAsync(CSweetDbContext db, ComputeEnvironment env,
        ComputeTemplate receipt, DateTimeOffset now, CancellationToken token)
    {
        if (!env.ProviderNodeId.HasValue || receipt.OperatingSystem != "linux" || !receipt.Enabled || !receipt.Features.Contains("docker") ||
            receipt.Id != TemplateId(receipt.ImageDigest) || !IsOfficeProvider(env.ProviderId)) return false;
        var placement = await FindAsync(db, env.OrganizationId, now, token, receipt.Id, env.ProviderNodeId);
        if (placement is not { } live || live.Node.ProviderId != env.ProviderId ||
            JsonSerializer.Deserialize<ComputeTemplate>(live.Template.TemplateJson, ComputeProtocol.Json) is not { Enabled: true } approved ||
            approved.Id != receipt.Id || approved.ImageDigest != receipt.ImageDigest ||
            approved.Architecture != receipt.Architecture || approved.OperatingSystem != receipt.OperatingSystem ||
            !approved.Features.ToHashSet(StringComparer.Ordinal).SetEquals(receipt.Features)) return false;
        var json = await db.ExecutionNodes.AsNoTracking().Where(n => n.Id == env.ProviderNodeId && n.ComputeTemplateId == receipt.Id)
            .Select(n => n.ComputeCapacityJson).SingleOrDefaultAsync(token);
        return json != null && JsonSerializer.Deserialize<Capacity>(json, ComputeProtocol.Json)?.VerifiedImageDigest == receipt.ImageDigest;
    }

    // Older approvals identify the same image bytes without distribution metadata.
    // Only the independently approved features are stored and used for OS selection.
    private static bool MatchesApprovedImageFeatures(IEnumerable<string> approved, HashSet<string> offered)
    {
        var expected = approved.ToHashSet(StringComparer.Ordinal);
        if (expected.Any(feature => feature.StartsWith("distro-", StringComparison.Ordinal)))
            return expected.SetEquals(offered);
        return expected.SetEquals(offered.Where(feature => !feature.StartsWith("distro-", StringComparison.Ordinal)));
    }

    // Older approvals pin the same disk without distro labels. Placement and grants use the
    // approved template. The receiving Office checks its full local feature set on the wire.
    internal static async Task<ComputeTemplate> ForDispatchAsync(CSweetDbContext db, Guid officeId, ComputeTemplate approved, CancellationToken token)
    {
        if (approved.Features.Any(f => f.StartsWith("distro-", StringComparison.Ordinal))) return approved;
        var json = await db.ExecutionNodes.AsNoTracking().Where(n => n.Id == officeId && n.ComputeTemplateId == approved.Id)
            .Select(n => n.ComputeCapacityJson).SingleOrDefaultAsync(token);
        if (json is null || JsonSerializer.Deserialize<Capacity>(json, ComputeProtocol.Json)?.DistributionLabels is not { Length: > 0 } labels)
            return approved;
        return approved with { Features = approved.Features.Concat(labels).Order(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal) };
    }

    public static async Task WakeWaitingAsync(CSweetDbContext db, Guid business, Guid office, long epoch,
        string template, DateTimeOffset now, CancellationToken token)
    {
        var released = await db.ComputeEnvironments.Where(x => x.ProviderNodeId == office)
            .MaxAsync(x => x.TeardownConfirmedAt, token);
        var stopped = await db.ComputeOperations.Where(x => x.Action == InfrastructureActions.Stop &&
            db.ComputeEnvironments.Any(e => e.Id == x.EnvironmentId && e.ProviderNodeId == office && e.State == ComputeLifecycleState.Stopped))
            .MaxAsync(x => x.CompletedAt, token);
        var node = db.ExecutionNodes.Local.FirstOrDefault(x => x.Id == office) ??
            await db.ExecutionNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == office, token);
        var budgetStamp = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{node?.ComputeCapacityJson}|{node?.WorkspaceBudgetJson}")))[..16];
        var cycle = $"{office:N}:{epoch}:{template}:{budgetStamp}:{released?.UtcTicks ?? 0}:{stopped?.UtcTicks ?? 0}";
        var wake = "office-compute:" + ComputeProtocol.Digest(cycle) + ":";
        var waiting = await db.Set<OfficeComputeCapacityRequest>().AsNoTracking()
            .Where(x => x.OrganizationId == business && x.ProjectId != Guid.Empty &&
                !db.AgentPlatformEventOutbox.Any(sent => sent.OrganizationId == business &&
                    sent.TargetInstallationId == x.InstallationId && sent.IdempotencyKey == wake + x.RequestId.ToString()))
            .OrderBy(x => x.InstallationId).ThenBy(x => x.ProjectId).Take(64).ToListAsync(token);
        if (waiting.Count == 0) return;
        await PipelineBuildDispatch.WakeOfficeBuildsAsync(db, business, waiting.Select(x => x.RequestId).ToArray(), now, token);
        foreach (var request in waiting)
        {
            var installation = request.InstallationId;
            var key = wake + request.RequestId.ToString();
            var id = new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            db.AgentPlatformEventOutbox.Add(new() { Id = id, OrganizationId = business, TargetInstallationId = installation,
                EventType = "com.csweet.compute.available.v1", DataJson = JsonSerializer.Serialize(new { officeId = office, templateId = template, workstreamId = request.ProjectId }),
                IdempotencyKey = key, OccurredAt = now, NextAttemptAt = now });
        }
    }

    internal static async Task<(ComputeTemplateRegistration Template, ComputeNodeRegistration Node)?> FindProjectPlacementAsync(
        CSweetDbContext db, Guid business, Guid installation, Guid project, DateTimeOffset now, CancellationToken token,
        string? requiredOs = null, string? preferredOs = null)
    {
        var held = await db.ComputeEnvironments.AsNoTracking().Where(x => x.OrganizationId == business &&
                x.InstallationId == installation && x.WorkstreamId == project && x.TeardownConfirmedAt == null &&
                OfficeProviders.Contains(x.ProviderId))
            .OrderBy(x => x.CreatedAt).Select(x => new { x.ProviderNodeId, x.SpecificationJson }).FirstOrDefaultAsync(token);
        var heldTemplate = held is null ? null : JsonSerializer.Deserialize<ComputeSpecification>(held.SpecificationJson, ComputeProtocol.Json)?.TemplateId;
        if (heldTemplate != null && await FindAsync(db, business, now, token, heldTemplate, held!.ProviderNodeId,
            requiredOs: requiredOs) is { } retained && (preferredOs == null || MatchesOs(retained.Template, preferredOs)))
            return retained;
        preferredOs ??= "alpine";
        return await FindAsync(db, business, now, token, requiredOs: requiredOs, preferredOs: preferredOs)
            ?? await FindAsync(db, business, now, token, requiredOs: requiredOs);
    }

    internal static bool MatchesOs(ComputeTemplateRegistration registration, string os)
    {
        var definition = JsonSerializer.Deserialize<ComputeTemplate>(registration.TemplateJson, ComputeProtocol.Json);
        return definition != null && (definition.OperatingSystem == os ||
            definition.OperatingSystem == "linux" && definition.Features.Contains("distro-" + os));
    }

    // Discovery describes a registered image. Placement still requires a fresh heartbeat,
    // capacity and an eligible Office, and dispatch must verify the actual provision receipt.
    internal static async Task<bool> OffersNodeBuildAsync(CSweetDbContext db, Guid business, ComputeTemplate image, CancellationToken ct)
    {
        if (!image.Enabled || image.OperatingSystem != "linux" || image.Id != TemplateId(image.ImageDigest) ||
            !image.Features.Contains("docker") || !image.Features.Contains("docker-apps-v1")) return false;
        var offers = from office in db.ExecutionNodes.AsNoTracking()
                     join node in db.ComputeNodes on office.Id equals node.Id
                     join place in db.ComputeTemplatePlacements on node.Id equals place.NodeId
                     join template in db.ComputeTemplates on place.TemplateRegistrationId equals template.Id
                     join pool in db.ExecutionPools on office.ExecutionPoolId equals pool.Id
                     where OfficeProviders.Contains(node.ProviderId) && node.OrganizationId == business && node.Enabled &&
                         place.OrganizationId == business && place.Enabled && template.OrganizationId == business &&
                         template.Enabled && template.TemplateId == image.Id && office.ComputeTemplateId == image.Id &&
                         office.ApprovedAt != null && office.RevokedAt == null && office.DrainingAt == null &&
                         office.WorkPauseReason == null && pool.IsEnabled && office.ComputeCapacityJson != null
                     orderby node.Id
                     select new { pool, office.ComputeCapacityJson };
        foreach (var offer in await offers.Take(32).ToListAsync(ct))
            if (Allows(offer.pool, business) &&
                JsonSerializer.Deserialize<Capacity>(offer.ComputeCapacityJson!, ComputeProtocol.Json) is { } capacity &&
                (capacity.ExclusiveBusiness == null || capacity.ExclusiveBusiness == business) &&
                capacity.VerifiedImageDigest == image.ImageDigest &&
                capacity.WorkloadFeatures?.Contains("office-npm-restore-v1") == true) return true;
        return false;
    }

    internal static async Task<IReadOnlyList<string>> WorkloadFeaturesAsync(CSweetDbContext db, Guid officeId, CancellationToken token)
    {
        var capacity = await db.ExecutionNodes.AsNoTracking().Where(node => node.Id == officeId)
            .Select(node => node.ComputeCapacityJson).SingleOrDefaultAsync(token);
        return capacity is null ? [] :
            JsonSerializer.Deserialize<Capacity>(capacity, ComputeProtocol.Json)?.WorkloadFeatures ?? [];
    }

    public static async Task<(ComputeTemplateRegistration Template, ComputeNodeRegistration Node)?> FindAsync(
        CSweetDbContext db, Guid business, DateTimeOffset now, CancellationToken token, string? templateId = null,
        Guid? officeId = null, ComputeResources? requested = null, Guid? activatingEnvironment = null,
        string? requiredOs = null, string? preferredOs = null)
    {
        var earliest = now - MaximumHeartbeatAge;
        var query = from office in db.OfficesForPlacement(now).AsNoTracking()
                    join node in db.ComputeNodes on office.Id equals node.Id
                    join place in db.ComputeTemplatePlacements on node.Id equals place.NodeId
                    join template in db.ComputeTemplates on place.TemplateRegistrationId equals template.Id
                    join pool in db.ExecutionPools on office.ExecutionPoolId equals pool.Id
                    where OfficeProviders.Contains(node.ProviderId) && node.OrganizationId == business && node.Enabled &&
                        place.Enabled && place.OrganizationId == business && template.Enabled && template.OrganizationId == business &&
                        office.ComputeTemplateId == template.TemplateId && (templateId == null || template.TemplateId == templateId) &&
                        (officeId == null || office.Id == officeId) && office.Status == ExecutionNodeStatus.Ready &&
                        office.ApprovedAt != null && office.RevokedAt == null && office.DrainingAt == null &&
                        office.WorkPauseReason == null && office.CertificateExpiresAt > now && office.LastHeartbeatAt >= earliest && pool.IsEnabled
                    select new { template, node, pool, office.ComputeCapacityJson, office.WorkspaceBudgetJson };
        Guid? after = null;
        do
        {
            var candidates = await query.Where(x => after == null || x.node.Id.CompareTo(after.Value) > 0)
                .OrderBy(x => x.node.Id).Take(32).ToListAsync(token);
            foreach (var row in candidates)
            {
                if (!IsOfficeTemplate(row.template.TemplateId) || !Allows(row.pool, business) || row.ComputeCapacityJson == null ||
                    JsonSerializer.Deserialize<Capacity>(row.ComputeCapacityJson, ComputeProtocol.Json)?.ExclusiveBusiness is Guid exclusive && exclusive != business) continue;
                if (requiredOs != null && !MatchesOs(row.template, requiredOs) ||
                    preferredOs != null && !MatchesOs(row.template, preferredOs)) continue;
                if ((officeId.HasValue && activatingEnvironment is null) ||
                    await HasRoomAsync(db, row.node.Id, row.ComputeCapacityJson, row.WorkspaceBudgetJson, requested ?? WorkspaceResources, activatingEnvironment, token))
                    return (row.template, row.node);
            }
            after = candidates.Count == 32 ? candidates[^1].node.Id : null;
        } while (after.HasValue);
        return null;
    }

    private static async Task<bool> HasRoomAsync(CSweetDbContext db, Guid node, string? json, string? budgetJson, ComputeResources requested, Guid? activatingEnvironment, CancellationToken token)
    {
        var capacity = await ReadWorkspaceCapacityAsync(db, node, json, budgetJson, token, activatingEnvironment);
        return capacity is { Free: { } free } && free.Slots > 0 && requested.CpuCount <= free.CpuCount &&
            requested.MemoryMiB <= free.MemoryMiB && requested.DiskMiB <= free.DiskMiB && requested.GpuCount == 0;
    }

    public static async Task<(ComputeWorkspaceCapacity Total, ComputeWorkspaceCapacity Free)?> ReadWorkspaceCapacityAsync(
        CSweetDbContext db, Guid node, string? json, string? budgetJson, CancellationToken token, Guid? activatingEnvironment = null)
    {
        if (json is null || JsonSerializer.Deserialize<Capacity>(json, ComputeProtocol.Json) is not { } capacity) return null;
        var budget = budgetJson is null ? null : JsonSerializer.Deserialize<OfficeWorkspaceBudget>(budgetJson);
        var total = new ComputeWorkspaceCapacity(capacity.Slots, Math.Min(capacity.Resources.CpuCount, budget?.CpuCount ?? int.MaxValue),
            Math.Min(capacity.Resources.MemoryMiB, (long?)budget?.MemoryMiB ?? long.MaxValue),
            Math.Min(capacity.Resources.DiskMiB, (long?)budget?.DiskMiB ?? long.MaxValue));
        long cpu = 0, memory = 0, disk = 0;
        var count = 0;
        var held = db.ComputeEnvironments.AsNoTracking().Where(x => x.ProviderNodeId == node && x.TeardownConfirmedAt == null && (activatingEnvironment == null || x.Id != activatingEnvironment));
        await foreach (var spec in held.Select(x => new { x.State, x.DesiredState, x.SpecificationJson }).AsAsyncEnumerable().WithCancellation(token))
        {
            if (JsonSerializer.Deserialize<ComputeSpecification>(spec.SpecificationJson, ComputeProtocol.Json)?.Resources is not { } used) return null;
            disk = checked(disk + used.DiskMiB);
            if (spec.State == ComputeLifecycleState.Stopped && spec.DesiredState != ComputeDesiredState.Running) continue;
            count++;
            cpu += used.CpuCount;
            memory = checked(memory + used.MemoryMiB);
        }
        return (total, new(Math.Max(0, total.Slots - count), (int)Math.Max(0, total.CpuCount - cpu),
            Math.Max(0, total.MemoryMiB - memory), Math.Max(0, total.DiskMiB - disk)));
    }

    internal static async Task TrackDemandAsync(CSweetDbContext db, Guid organization, Guid installation, Guid project,
        DateTimeOffset now, CancellationToken token)
    {
        if (await db.Set<OfficeComputeCapacityRequest>().FindAsync([installation, project], token) is null)
            db.Add(new OfficeComputeCapacityRequest { OrganizationId = organization, InstallationId = installation, ProjectId = project, RequestedAt = now });
    }

    internal static async Task ClearDemandAsync(CSweetDbContext db, Guid installation, Guid project, CancellationToken token)
    {
        if (await db.Set<OfficeComputeCapacityRequest>().FindAsync([installation, project], token) is { } demand)
            db.Remove(demand);
    }

    public static bool Allows(ExecutionPool pool, Guid? business)
    {
        if (!pool.IsEnabled) return false;
        try
        {
            var ids = JsonSerializer.Deserialize<string[]>(pool.AllowedBusinessIdsJson);
            return ids is { Length: 0 } || business is { } id && ids?.Contains(id.ToString("D"), StringComparer.Ordinal) == true;
        }
        catch (JsonException) { return false; }
    }
}
