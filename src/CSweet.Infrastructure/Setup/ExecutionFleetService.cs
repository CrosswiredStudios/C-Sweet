using CSweet.Office.Contracts.ControlPlane;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Contracts.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Compute;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace CSweet.Infrastructure.Setup;

public sealed partial class ExecutionFleetService(
    CSweetDbContext dbContext,
    IAuditEventWriter auditWriter,
    TimeProvider timeProvider,
    IOptions<ExecutionFleetOptions>? fleetOptions = null,
    IExecutionNodeCertificateAuthority? certificateAuthority = null,
    IConfiguration? appConfiguration = null,
    IOptions<AgentRuntimeManagerOptions>? runtimeOptions = null,
    ILocalOfficeCapacityProbe? localCapacityProbe = null,
    OfficeCertificateChallenges? certificateChallenges = null,
    IServiceProvider? services = null) : IExecutionFleetService
{
    private const string CurrentProtocolVersion = "1.0";
    private static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AssistedSetupLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AssistedRecoveryLifetime = TimeSpan.FromMinutes(30);
    internal static readonly Version MinimumNodeVersion = new(0, 1, 0);
    private static readonly TimeSpan HeartbeatFreshness = TimeSpan.FromSeconds(30);
    private bool FleetEnabled => fleetOptions?.Value.PublicLaunchEnabled == true;
    private bool PlacementEnabled => FleetEnabled || dbContext.CombinedOfficeEnrollmentId.HasValue;
    private ExecutionFleetOptions FleetPolicy => fleetOptions?.Value ?? new ExecutionFleetOptions();
    private AgentRuntimeManagerOptions RuntimePolicy => runtimeOptions?.Value ?? new AgentRuntimeManagerOptions();

    public async Task EnsureDefaultPoolAsync(CancellationToken cancellationToken = default)
    {
        var settings = await dbContext.AgentRuntimeGlobalSettings
            .OrderBy(x => x.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        var pools = await dbContext.ExecutionPools.OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        if (pools.Count == 0)
        {
            var now = timeProvider.GetUtcNow();
            var pool = new ExecutionPool
            {
                Id = Guid.NewGuid(),
                Name = "Default",
                IsDefaultBuildPool = true,
                IsDefaultRuntimePool = true,
                IsEnabled = true,
                MaximumActiveWorkloads = 100,
                CreatedAt = now,
                UpdatedAt = now
            };
            dbContext.ExecutionPools.Add(pool);
            pools.Add(pool);
        }

        var enabled = pools.Where(x => x.IsEnabled).ToArray();
        if (enabled.Length == 0)
            throw new InvalidOperationException("At least one enabled execution pool is required.");
        var buildPool = pools.SingleOrDefault(x => x.IsDefaultBuildPool) ??
            pools.FirstOrDefault(x => x.Id == settings?.DefaultBuildExecutionPoolId && x.IsEnabled) ?? enabled[0];
        var runtimePool = pools.SingleOrDefault(x => x.IsDefaultRuntimePool) ??
            pools.FirstOrDefault(x => x.Id == settings?.DefaultRuntimeExecutionPoolId && x.IsEnabled) ?? buildPool;
        buildPool.IsDefaultBuildPool = true;
        runtimePool.IsDefaultRuntimePool = true;
        if (settings is not null)
        {
            settings.DefaultBuildExecutionPoolId = buildPool.Id;
            settings.DefaultRuntimeExecutionPoolId = runtimePool.Id;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<ExecutionCapacityOnboardingResponse> GetOnboardingStatusAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureDefaultPoolAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await ExpireEnrollmentsAsync(now, cancellationToken);
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        var configuration = await dbContext.SystemConfigurations
            .OrderBy(x => x.CreatedAt)
            .FirstAsync(cancellationToken);
        var defaultPools = await DefaultPoolsAsync(cancellationToken);
        var pool = await dbContext.ExecutionPools.AsNoTracking()
            .SingleAsync(x => x.Id == defaultPools.EnrollmentPoolId, cancellationToken);
        var poolIds = new[] { defaultPools.BuildPoolId, defaultPools.RuntimePoolId }.Distinct().ToArray();
        var nodes = await dbContext.ExecutionNodes
            .AsNoTracking()
            .Include(x => x.Providers)
            .Where(x => poolIds.Contains(x.ExecutionPoolId))
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);
        var candidates = nodes;
        if (dbContext.CombinedOfficeEnrollmentId.HasValue)
        {
            var eligibleIds = await dbContext.OfficesForPlacement(now).Select(node => node.Id).ToListAsync(cancellationToken);
            candidates = nodes.Where(node => eligibleIds.Contains(node.Id)).ToList();
        }
        var buildReady = PlacementEnabled && ImagePolicyConfigured() && candidates.Any(node =>
            node.ExecutionPoolId == defaultPools.BuildPoolId && Qualifies(node, now, ExecutionWorkloadKind.Builder));
        var runtimeReady = PlacementEnabled && ImagePolicyConfigured() && candidates.Any(node =>
            node.ExecutionPoolId == defaultPools.RuntimePoolId && Qualifies(node, now, ExecutionWorkloadKind.Runtime));
        var isReady = buildReady && runtimeReady;
        var ready = PlacementEnabled && ImagePolicyConfigured()
            ? candidates.Where(node =>
                node.ExecutionPoolId == defaultPools.BuildPoolId && Qualifies(node, now, ExecutionWorkloadKind.Builder) ||
                node.ExecutionPoolId == defaultPools.RuntimePoolId && Qualifies(node, now, ExecutionWorkloadKind.Runtime)).ToArray()
            : [];
        var enrollmentIds = await dbContext.ExecutionNodeEnrollments.AsNoTracking()
            .Where(e => poolIds.Contains(e.ExecutionPoolId) && e.ExecutionNodeId.HasValue)
            .ToDictionaryAsync(e => e.ExecutionNodeId!.Value, e => (Guid?)e.Id, cancellationToken);
        var readyIds = ready.Select(node => node.Id).ToHashSet();
        var pending = nodes.Count(node => node.Status == ExecutionNodeStatus.PendingApproval);
        var activeEnrollment = await dbContext.ExecutionNodeEnrollments
            .AsNoTracking()
            .Where(x => x.ExecutionPoolId == pool.Id &&
                (x.Status == ExecutionEnrollmentStatus.Available || x.Status == ExecutionEnrollmentStatus.Claimed) &&
                x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        const string mode = "remote";
        var checks = Checks(ExecutionOnboardingMode.Remote, nodes, isReady, ready.Length, activeEnrollment).ToList();
        var pausedCapacity = !isReady && PlacementEnabled && ImagePolicyConfigured() &&
            (buildReady || candidates.Any(x => x.ExecutionPoolId == defaultPools.BuildPoolId &&
                x.Status == ExecutionNodeStatus.Draining && x.ApprovedAt is not null && x.RevokedAt is null && OfficeHealthyForUpdateRecovery(x, now))) &&
            (runtimeReady || candidates.Any(x => x.ExecutionPoolId == defaultPools.RuntimePoolId &&
                x.Status == ExecutionNodeStatus.Draining && x.ApprovedAt is not null && x.RevokedAt is null && OfficeHealthyForUpdateRecovery(x, now)));
        if (pausedCapacity) checks.Add(Passed("work-paused", "Office work is paused", "Healthy Office capacity is paused. Resume work from Offices."));
        checks.Insert(0, FleetEnabled
            ? Passed("launch-gate", "Execution fleet release gate", "Production platform certification gate is enabled.")
            : dbContext.CombinedOfficeEnrollmentId.HasValue
            ? Passed("launch-gate", "Private Windows installation", "Only the certified Office enrolled by the combined installer can receive new work.")
            : Required("launch-gate", "Execution fleet release gate",
                "The execution fleet is not enabled for this release.",
                "Enable the fleet only after Windows, Linux, and macOS builder/runtime certification passes."));
        checks.Insert(1, ImagePolicyConfigured()
            ? Passed("image-policy", "Signed guest image policy", FleetPolicy.AllowUnpinnedDevelopmentImages
                ? "Development AppHost permits dynamically generated certified image variants."
                : "Exact builder and runtime image variants are pinned for this deployment.")
            : Required("image-policy", "Signed guest image policy",
                "Required builder and runtime guest image digests are not configured.",
                "Configure both CSweet:AgentRuntime image digests before enabling production execution."));
        var localCapacity = DetectLocalCapacity();
        IReadOnlyList<ExecutionCapacityCheckResponse> localPrerequisites = localCapacity.IsSupported
            ? [Passed("local-capacity", "Local Office capacity",
                "This host has safe capacity for C-Sweet Office.")]
            : [Required("local-capacity", "Local Office capacity", localCapacity.UnavailableReason ??
                "Assisted local setup is unavailable.", "Choose another machine or free resources and try again.")];
        return new ExecutionCapacityOnboardingResponse(
            mode,
            isReady,
            ready.Length,
            pending,
            localCapacity.IsSupported,
            LocalOperatingSystem(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            !PlacementEnabled
                ? "Distributed execution is gated until every supported platform has production builder/runtime certification."
                : isReady
                ? $"{ready.Length} approved Office{(ready.Length == 1 ? " is" : "s are")} ready for agent builds and runtimes."
                : "Install, connect, and approve at least one certified Office.",
            activeEnrollment is null ? null : Map(activeEnrollment),
            nodes.Select(node => Map(node) with
            {
                EnrollmentId = enrollmentIds.GetValueOrDefault(node.Id),
                IsReadyForPlacement = readyIds.Contains(node.Id)
            }).ToArray(),
            checks,
            localPrerequisites,
            new OfficePackageLinksResponse(
                fleetOptions?.Value.ReleaseManifestUrl ??
                    "https://github.com/CrosswiredStudios/CSweet.Office/releases/latest/download/office-release.json",
                fleetOptions?.Value.WindowsPackageOverrideUrl,
                fleetOptions?.Value.LinuxPackageOverrideUrl,
                fleetOptions?.Value.MacOsPackageOverrideUrl,
                PublicControlPlaneUrl(appConfiguration), DevelopmentLauncherConfigured,
                appConfiguration?["CSweet:ExecutionGateway:PublicCertificateSha256"]),
            null,
            localCapacity,
            null);
    }

    public async Task<ExecutionCapacityActionResponse> SelectOnboardingModeAsync(
        SelectExecutionOnboardingModeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.Mode, "remote", StringComparison.OrdinalIgnoreCase))
            return await FailureAsync("invalid_mode", "Use the Office workflow for this or another machine.", cancellationToken);
        const ExecutionOnboardingMode mode = ExecutionOnboardingMode.Remote;

        var configuration = await dbContext.SystemConfigurations
            .OrderBy(x => x.CreatedAt)
            .FirstAsync(cancellationToken);
        configuration.ExecutionOnboardingMode = mode;
        configuration.UpdatedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "setup.execution.mode.selected",
            nameof(SystemConfiguration),
            configuration.Id,
            $"Selected {mode} execution-node onboarding.",
            cancellationToken: cancellationToken);
        return await SuccessAsync($"Selected {mode.ToString().ToLowerInvariant()} execution-node onboarding.", cancellationToken);
    }

    public async Task<ExecutionCapacityActionResponse> CreateEnrollmentAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureDefaultPoolAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        await ExpireEnrollmentsAsync(now, cancellationToken);
        var pool = await DefaultPoolAsync(cancellationToken);
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var enrollment = new ExecutionNodeEnrollment
        {
            Id = Guid.NewGuid(),
            ExecutionPoolId = pool.Id,
            TokenHash = Hash(token),
            ReceiptHash = Hash(Base64Url(RandomNumberGenerator.GetBytes(32))),
            Status = ExecutionEnrollmentStatus.Available,
            ExpiresAt = now.Add(EnrollmentLifetime),
            CreatedAt = now
        };
        dbContext.ExecutionNodeEnrollments.Add(enrollment);
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "execution-node.enrollment.created",
            nameof(ExecutionNodeEnrollment), enrollment.Id,
            $"Created a one-use execution-node enrollment for pool {pool.Id}.",
            cancellationToken: cancellationToken);
        var status = await GetOnboardingStatusAsync(cancellationToken);
        var response = Map(enrollment) with { EnrollmentToken = token };
        return new ExecutionCapacityActionResponse(
            true, null, "Enrollment created. The token is shown only once.", status, response);
    }

    public async Task<LocalOfficeSetupActionResponse> CreateLocalSetupSessionAsync(
        CreateLocalOfficeSetupSessionRequest request,
        Guid createdByUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var recoverCompute = request.RecoverComputeForBusinessId;
        if (recoverCompute.HasValue && (!request.Repair || request.UpgradeOfficeId is null || request.AutomaticUpdate))
            return await LocalFailureAsync("invalid_compute_recovery", "Choose an enrolled Office for compute reassignment.", cancellationToken);
        if (request.AutomaticUpdate && (request.UpgradeOfficeId is null || request.Repair))
            return await LocalFailureAsync("invalid_update", "Select an existing Office for an automatic update.", cancellationToken);
        if (request.UseLocalSource)
            return await LocalFailureAsync("published_update_required",
                "A published Office package is required for unattended maintenance.", cancellationToken);
        if (request.UpgradeOfficeId is null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
            return await LocalFailureAsync("manual_setup_required",
                "Office setup on this platform uses the signed package and an explicit administrator command.", cancellationToken);
        if (request.UpgradeOfficeId is null && !OperatingSystem.IsWindows())
            return await LocalFailureAsync("assisted_setup_unavailable",
                "Assisted local Office setup is unavailable on this platform.", cancellationToken);
        ExecutionNode? upgradeOffice = null;
        if (request.UpgradeOfficeId is { } upgradeId)
        {
            if (recoverCompute is Guid destination)
            {
                var recovery = await FindRetiredComputeReservationAsync(upgradeId, destination, createdByUserId, cancellationToken);
                if (recovery is null)
                    return await LocalFailureAsync("compute_reassignment_unavailable", "This Office has no retired compute reservation you can reassign to this business.", cancellationToken);
                var existingNode = await dbContext.ExecutionNodes.AsNoTracking().SingleAsync(n => n.Id == upgradeId, cancellationToken);
                if (!Version.TryParse(existingNode.NodeVersion, out var installedVersion) || installedVersion < ComputeReassignmentMinimumVersion)
                    return await LocalFailureAsync("office_update_required", $"Update the Office to {ComputeReassignmentMinimumVersion} or later to reassign compute.", cancellationToken);
            }
            if (request.AutomaticUpdate && await HasPoweredWorkspaceAsync(upgradeId, cancellationToken))
                return await LocalFailureAsync("compute_workspace_requires_stop", WorkspacePowerMessage, cancellationToken);
            if (!(request.AutomaticUpdate ? await CanStartAutomaticUpdateAsync(upgradeId, request, cancellationToken)
                : request.Repair ? await CanRepairOfficeAsync(upgradeId, cancellationToken)
                : await CanUpgradeOfficeAsync(upgradeId, cancellationToken)))
                return await LocalFailureAsync("upgrade_unavailable",
                    "This Office cannot be repaired yet. Check that access is approved and its work has finished.", cancellationToken);
            if (await dbContext.LocalOfficeSetupSessions.AnyAsync(x => x.UpgradeOfficeId == upgradeId &&
                x.CreatedByUserId != createdByUserId &&
                (x.Status == LocalOfficeSetupSessionStatus.Created || x.Status == LocalOfficeSetupSessionStatus.Redeemed) &&
                x.ExpiresAt > timeProvider.GetUtcNow(), cancellationToken))
                return await LocalFailureAsync("upgrade_in_progress", "Another administrator is already upgrading this Office.", cancellationToken);
            upgradeOffice = await dbContext.ExecutionNodes.SingleAsync(x => x.Id == upgradeId, cancellationToken);
            if (Version.TryParse(upgradeOffice.NodeVersion, out var installed) && installed < new Version(0, 5, 0))
                return await LocalFailureAsync("office_maintenance_unavailable",
                    "This Office version predates unattended maintenance. Install a supported Office package on that machine before requesting maintenance.", cancellationToken);
            request = new("custom", upgradeOffice.AllocatableCpuCount, upgradeOffice.AllocatableMemoryMb,
                upgradeOffice.AllocatableDiskMb, upgradeId, request.Repair, request.AutomaticUpdate, request.TargetVersion, request.UseLocalSource);
        }
        var now = timeProvider.GetUtcNow();
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        var existing = await dbContext.LocalOfficeSetupSessions
            .Include(x => x.ExecutionNode)
            .Where(x => x.CreatedByUserId == createdByUserId &&
                (x.Status == LocalOfficeSetupSessionStatus.Created ||
                 x.Status == LocalOfficeSetupSessionStatus.Redeemed ||
                 x.Status == LocalOfficeSetupSessionStatus.Connected ||
                 x.Status == LocalOfficeSetupSessionStatus.RecoveryRequired ||
                 x.Status == LocalOfficeSetupSessionStatus.RemovalInProgress ||
                 x.Status == LocalOfficeSetupSessionStatus.Ready))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null && upgradeOffice is not null &&
            (existing.Status == LocalOfficeSetupSessionStatus.Ready ||
             // Enrollment is finished once it has produced this approved Office. A stale
             // workload connection must not turn that old onboarding session into a lock.
             existing.Status == LocalOfficeSetupSessionStatus.Connected && existing.ExecutionNodeId == upgradeOffice.Id &&
                 existing.RecoveryAction is not ("repair" or "upgrade") ||
             existing.Status == LocalOfficeSetupSessionStatus.Connected && existing.UpgradeOfficeId == upgradeOffice.Id && Map(existing, null, null).State == "ready" ||
             // A handoff that has never been launched can safely be replaced by repair.
             existing.Status == LocalOfficeSetupSessionStatus.Created && existing.UpgradeOfficeId == upgradeOffice.Id &&
                 existing.RecoveryAction == "upgrade" && request.Repair && existing.AdministratorApprovalRequestedAt is null))
        {
            // Completed compute setup is the Office's image approval. Keep it usable while
            // a replacement downloads and if the new release cannot be verified.
            if (existing.ComputeReservationImageDigest == null || existing.Status == LocalOfficeSetupSessionStatus.Created)
                existing.Status = LocalOfficeSetupSessionStatus.Revoked;
            else if (existing.Status == LocalOfficeSetupSessionStatus.Connected)
                // Connected still holds the owner's unique active setup slot. Ready retains
                // the completed enrollment's image approval and frees that slot for maintenance.
                existing.Status = LocalOfficeSetupSessionStatus.Ready;
            existing.SetupReceiptHash = null;
            existing.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            existing = null;
        }
        if (existing is not null && upgradeOffice is not null &&
            existing.UpgradeOfficeId != upgradeOffice.Id)
            return await LocalFailureAsync("local_setup_in_progress", "Finish the existing local setup before upgrading this Office.", cancellationToken);
        if (existing is not null)
        {
            if (recoverCompute != existing.ComputeReservationBusinessId &&
                (recoverCompute.HasValue || existing.RecoveryAction == "repair" && existing.ComputeReservationBusinessId.HasValue))
                return await LocalFailureAsync("local_setup_in_progress", "Finish the existing Office operation before reassigning compute.", cancellationToken);
            var existingResponse = Map(existing, fleetOptions?.Value.WindowsPackageOverrideUrl, null,
                LocalSetupLaunchMethod(existing));
            if (existingResponse.State != "failed")
                return new LocalOfficeSetupActionResponse(true, "local_setup_in_progress",
                    existingResponse.State == "ready"
                        ? "The local Office is already ready."
                        : "Local Office setup is already in progress.",
                    existingResponse, await GetOnboardingStatusAsync(cancellationToken));

            existing.Status = LocalOfficeSetupSessionStatus.Failed;
            existing.ErrorCode ??= existingResponse.ErrorCode ?? "setup_failed";
            existing.ErrorMessage ??= existingResponse.ErrorMessage ?? existingResponse.Message;
            existing.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var capacity = DetectLocalCapacity(request.StorageVolumeId, refresh: true);
        if (upgradeOffice is null && !LocalOfficeCapacityCalculator.Contains(capacity, request.AllocatableCpuCount,
                request.AllocatableMemoryMb, request.AllocatableDiskMb))
            return await LocalFailureAsync("invalid_capacity",
                "The selected allocation is outside this machine's current safe limits.", cancellationToken);

        var workspaceBudget = upgradeOffice == null ? request.WorkspaceBudget ?? OfficeWorkspaceBudget.Suggested(
            request.AllocatableCpuCount, request.AllocatableMemoryMb, request.AllocatableDiskMb) : null;
        if (workspaceBudget != null && !workspaceBudget.Fits(request.AllocatableCpuCount - 1,
                request.AllocatableMemoryMb - 128, request.AllocatableDiskMb - 64))
            return await LocalFailureAsync("invalid_workspace_budget", "The workspace budget must fit the Office allocation and leave capacity for agent runtimes.", cancellationToken);

        var presetKey = request.PresetKey.Trim().ToLowerInvariant();
        if (presetKey is not ("small" or "balanced" or "performance" or "custom"))
            return await LocalFailureAsync("invalid_preset", "Choose a valid Office capacity profile.", cancellationToken);
        if (presetKey != "custom")
        {
            var preset = capacity.Presets.Single(x => x.Key == presetKey);
            if (preset.CpuCount != request.AllocatableCpuCount || preset.MemoryMb != request.AllocatableMemoryMb ||
                preset.DiskMb != request.AllocatableDiskMb)
                return await LocalFailureAsync("stale_capacity",
                    "This machine's capacity changed. Review the refreshed recommendation and try again.", cancellationToken);
        }

        var controlPlaneOrigin = PublicControlPlaneUrl(appConfiguration);
        var windowsPackageUrl = fleetOptions?.Value.WindowsPackageOverrideUrl;
        if (controlPlaneOrigin is null)
            return await LocalFailureAsync("control_plane_url_unavailable",
                "Assisted setup requires a public HTTPS Office control-plane URL.", cancellationToken);
        var controlPlaneCertificateSha256 = NormalizeOptionalSha256(
            appConfiguration?["CSweet:ExecutionGateway:PublicCertificateSha256"]);
        if (controlPlaneCertificateSha256 is null && DevelopmentLauncherConfigured)
        {
            var controlPlaneUri = new Uri(controlPlaneOrigin, UriKind.Absolute);
            if (!controlPlaneUri.IsLoopback)
                return await LocalFailureAsync("control_plane_certificate_unavailable",
                    "Assisted setup requires an explicitly configured certificate fingerprint for a non-loopback control plane.",
                    cancellationToken);
            try
            {
                controlPlaneCertificateSha256 = await ProbeServerCertificateSha256Async(
                    controlPlaneUri, cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return await LocalFailureAsync("control_plane_certificate_unavailable",
                    "C-Sweet could not inspect the local control-plane certificate. Try again after the execution gateway is ready.",
                    cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or SocketException or AuthenticationException)
            {
                return await LocalFailureAsync("control_plane_certificate_unavailable",
                    "C-Sweet could not inspect the local control-plane certificate. Try again after the execution gateway is ready.",
                    cancellationToken);
            }
        }
        var packageUri = Uri.TryCreate(windowsPackageUrl, UriKind.Absolute, out var configuredPackageUri) &&
            configuredPackageUri.Scheme == Uri.UriSchemeHttps
                ? configuredPackageUri
                : null;
        var priorUpdate = request.AutomaticUpdate && upgradeOffice is not null
            ? await dbContext.LocalOfficeSetupSessions.Include(x => x.UpdateJobs).Where(x => x.UpgradeOfficeId == upgradeOffice.Id &&
                x.AutomaticUpdate && x.WorkRestoredAt == null && x.UpdatePhase != "superseded" &&
                (x.Status == LocalOfficeSetupSessionStatus.Failed || x.Status == LocalOfficeSetupSessionStatus.Expired))
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken) : null;
        var handoff = Base64Url(RandomNumberGenerator.GetBytes(32));
        var session = new LocalOfficeSetupSession
        {
            Id = Guid.NewGuid(),
            CreatedByUserId = createdByUserId,
            HandoffSecretHash = Hash(handoff),
            MachineBindingHash = MachineBindingHash(upgradeOffice?.MachineName ?? Environment.MachineName, "windows",
                upgradeOffice?.Architecture ?? System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()),
            OperatingSystem = "windows",
            Architecture = upgradeOffice?.Architecture ?? System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            ControlPlaneOrigin = controlPlaneOrigin,
            ControlPlaneCertificateSha256 = controlPlaneCertificateSha256,
            UpgradeOfficeId = upgradeOffice?.Id,
            RecoveryAction = upgradeOffice is null ? "none" : request.Repair ? "repair" : "upgrade",
            ComputeReservationBusinessId = recoverCompute,
            AutomaticUpdate = request.AutomaticUpdate,
            TargetVersion = request.AutomaticUpdate ? request.TargetVersion : null,
            ResumeAfterUpdate = (request.AutomaticUpdate || recoverCompute.HasValue) && upgradeOffice?.WorkPauseReason != OfficeWorkPauseReason.User &&
                (upgradeOffice?.WorkPauseReason == OfficeWorkPauseReason.Maintenance ||
                 (priorUpdate?.ResumeAfterUpdate ?? (upgradeOffice?.DrainingAt is null && upgradeOffice?.Status == ExecutionNodeStatus.Ready))),
            UseLocalUpdateSource = request.UseLocalSource,
            UpdatePhase = request.AutomaticUpdate ? "preparing" : null,
            StorageVolumeId = upgradeOffice is null ? capacity.SelectedVolumeId : null,
            InstallRoot = upgradeOffice is null ? capacity.Volumes?.FirstOrDefault(x => x.Id == capacity.SelectedVolumeId)?.InstallRoot : null,
            DataRoot = upgradeOffice is null ? capacity.Volumes?.FirstOrDefault(x => x.Id == capacity.SelectedVolumeId)?.DataRoot : null,
            PresetKey = presetKey,
            AllocatableCpuCount = request.AllocatableCpuCount,
            AllocatableMemoryMb = request.AllocatableMemoryMb,
            AllocatableDiskMb = request.AllocatableDiskMb,
            WorkspaceBudgetJson = workspaceBudget == null ? null : JsonSerializer.Serialize(workspaceBudget),
            MaximumConcurrentWorkloads = upgradeOffice?.MaximumConcurrentWorkloads ?? (workspaceBudget?.CpuCount ?? 0) +
                LocalOfficeCapacityCalculator.MaximumConcurrentWorkloads(request.AllocatableCpuCount - (workspaceBudget?.CpuCount ?? 0)),
            ExpiresAt = now.Add(AssistedSetupLifetime),
            CreatedAt = now,
            UpdatedAt = now
        };
        if (upgradeOffice != null && session.AutomaticUpdate && fleetOptions?.Value.AllowUnpinnedDevelopmentImages == true &&
            Version.TryParse(session.TargetVersion, out var target) && target >= OfficeComputePlacement.SharedOfficeMinimumVersion &&
            await dbContext.LocalOfficeSetupSessions.AnyAsync(s => s.ExecutionNodeId == upgradeOffice.Id &&
                s.ComputeReservationImageDigest != null, cancellationToken))
        {
            // The tagged release independently identifies the new disk before an update drains work.
            // Its approval takes effect only after this Office completes the matching upgrade.
            DevelopmentImage? image;
            try { image = await ReadHostedComputeImageAsync(session.TargetVersion!, cancellationToken); }
            catch (HttpRequestException) { image = null; }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { image = null; }
            if (image == null) return await LocalFailureAsync("office_compute_release_unavailable",
                "Headquarters could not verify the compute image for this Office update. Retry when its release manifest is available.", cancellationToken);
            session.ComputeReservationImageDigest = image.ImageDigest;
            session.ComputeReservationFeaturesJson = JsonSerializer.Serialize(image.Features);
        }
        if (upgradeOffice is not null && request.Repair)
        {
            // Stop dispatch before handing control to the independent local safety check.
            if (upgradeOffice.DrainingAt is null) upgradeOffice.WorkPauseReason = OfficeWorkPauseReason.Maintenance;
            upgradeOffice.DrainingAt ??= now;
            upgradeOffice.Status = ExecutionNodeStatus.Draining;
            upgradeOffice.UpdatedAt = now;
        }
        dbContext.LocalOfficeSetupSessions.Add(session);
        if (priorUpdate is not null)
        {
            // Preserve the interruption interval across retries, including a retry
            // whose download fails before it reaches its own preparation gate.
            session.StopStartedAt = priorUpdate.StopStartedAt;
            foreach (var job in priorUpdate.UpdateJobs.Where(x => x.NeedsRecovery && x.RecoveredAt == null))
                session.UpdateJobs.Add(new() { SessionId = session.Id, AssignmentId = job.AssignmentId, Name = job.Name, Kind = job.Kind,
                    AgentBuildJobId = job.AgentBuildJobId, AgentRuntimeInstanceId = job.AgentRuntimeInstanceId,
                    DeliveryBuildId = job.DeliveryBuildId, NeedsRecovery = true });
            UpdateChanged(priorUpdate, "superseded");
        }
        if (session.AutomaticUpdate) UpdateChanged(session, "preparing");
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            dbContext.Entry(session).State = EntityState.Detached;
            var concurrent = await dbContext.LocalOfficeSetupSessions.AsNoTracking()
                .Where(x => x.CreatedByUserId == createdByUserId &&
                    (x.Status == LocalOfficeSetupSessionStatus.Created ||
                     x.Status == LocalOfficeSetupSessionStatus.Redeemed ||
                     x.Status == LocalOfficeSetupSessionStatus.Connected ||
                     x.Status == LocalOfficeSetupSessionStatus.RecoveryRequired ||
                     x.Status == LocalOfficeSetupSessionStatus.RemovalInProgress))
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (concurrent is null && request.UpgradeOfficeId is not null)
                return await LocalFailureAsync("upgrade_in_progress", "Another upgrade was started for this Office. Refresh its status before trying again.", cancellationToken);
            if (concurrent is null) throw;
            return new LocalOfficeSetupActionResponse(true, "local_setup_in_progress",
                "Local Office setup is already in progress.",
                Map(concurrent, fleetOptions?.Value.WindowsPackageOverrideUrl, null,
                    LocalSetupLaunchMethod(concurrent)),
                await GetOnboardingStatusAsync(cancellationToken));
        }
        await auditWriter.WriteAsync("office.local-setup.created", nameof(LocalOfficeSetupSession), session.Id,
            $"Created an assisted Windows Office setup session using the {presetKey} profile.",
            cancellationToken: cancellationToken);

        var launchUri = LocalSetupLaunchUri(session, handoff);
        var launchMethod = LocalSetupLaunchMethod(session);
        return new LocalOfficeSetupActionResponse(true, null, "Local Office setup is ready.",
            Map(session, packageUri?.AbsoluteUri, launchUri, launchMethod),
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> CancelLocalSetupSessionAsync(
        Guid sessionId, Guid createdByUserId, CancellationToken cancellationToken = default)
    {
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.Id == sessionId && x.CreatedByUserId == createdByUserId, cancellationToken);
        if (session is null)
            return await LocalFailureAsync("session_not_found", "The local setup session was not found.", cancellationToken);
        if (session.Status == LocalOfficeSetupSessionStatus.Revoked)
            return new(true, null, "Choose the Office drive and capacity again.", null,
                await GetOnboardingStatusAsync(cancellationToken));
        if (session.Status != LocalOfficeSetupSessionStatus.Created ||
            session.AdministratorApprovalRequestedAt is not null || session.UpgradeOfficeId is not null ||
            session.AutomaticUpdate || session.RecoveryAction != "none")
            return await LocalFailureAsync("setup_cannot_cancel",
                "Windows setup has already started. Finish or recover the current installation before changing its drive.", cancellationToken);

        var now = timeProvider.GetUtcNow();
        var invalidatedHandoff = Hash(Base64Url(RandomNumberGenerator.GetBytes(32)));
        if (dbContext.Database.IsRelational())
        {
            // Compete with the durable launch claim so a drive change cannot race an installer.
            var cancelled = await dbContext.LocalOfficeSetupSessions.Where(x => x.Id == session.Id &&
                x.Status == LocalOfficeSetupSessionStatus.Created && x.AdministratorApprovalRequestedAt == null &&
                x.HandoffSecretHash == session.HandoffSecretHash)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, LocalOfficeSetupSessionStatus.Revoked)
                    .SetProperty(x => x.HandoffSecretHash, invalidatedHandoff)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            await dbContext.Entry(session).ReloadAsync(cancellationToken);
            if (cancelled == 0 && session.Status != LocalOfficeSetupSessionStatus.Revoked)
                return await LocalFailureAsync("setup_cannot_cancel",
                    "Office setup changed. Refresh its status before changing the drive.", cancellationToken);
        }
        else
        {
            session.Status = LocalOfficeSetupSessionStatus.Revoked;
            session.HandoffSecretHash = invalidatedHandoff;
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        await auditWriter.WriteAsync("office.local-setup.cancelled", nameof(LocalOfficeSetupSession), session.Id,
            "Cancelled an unlaunched Office setup request to revise the installation choices.", cancellationToken: cancellationToken);
        return new(true, null, "Choose the Office drive and capacity again.", null,
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> LaunchLocalSetupSessionAsync(
        Guid sessionId,
        Guid createdByUserId,
        LaunchLocalOfficeSetupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.Id == sessionId && x.CreatedByUserId == createdByUserId, cancellationToken);
        if (session is null)
            return await LocalFailureAsync("session_not_found", "The local setup session was not found.", cancellationToken);
        if (session.AdministratorApprovalRequestedAt is not null &&
            session.Status is LocalOfficeSetupSessionStatus.Created or LocalOfficeSetupSessionStatus.Redeemed or LocalOfficeSetupSessionStatus.Connected or LocalOfficeSetupSessionStatus.Ready)
            return new LocalOfficeSetupActionResponse(true, null, "This Office operation is already in progress.",
                Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, null, LocalSetupLaunchMethod(session)),
                await GetOnboardingStatusAsync(cancellationToken));
        if (session.Status != LocalOfficeSetupSessionStatus.Created || session.ExpiresAt <= now)
            return await LocalFailureAsync("session_not_launchable",
                "This setup session can no longer request administrator approval.", cancellationToken);
        if ((session.RecoveryAction is "upgrade" or "repair") && !session.AutomaticUpdate && !await MaintenanceReadyAsync(session, cancellationToken))
            return await LocalFailureAsync("upgrade_not_safe", "Drain the selected Office and wait for active work to finish before upgrading.", cancellationToken);
        if (!TryReadLaunchHandoff(request.LaunchUri, session, out var handoff))
            return await LocalFailureAsync("invalid_handoff", "The secure setup handoff is invalid.", cancellationToken);

        var certificateParameter = string.IsNullOrWhiteSpace(session.ControlPlaneCertificateSha256)
            ? string.Empty
            : $"&certificate={session.ControlPlaneCertificateSha256}";
        var launchUri = LocalSetupLaunchUri(session, handoff);
        var launchMethod = LocalSetupLaunchMethod(session);
        // Claim the launch durably before starting an elevated process. Concurrent clicks
        // (including requests to another API instance) cannot launch the handoff twice.
        if (dbContext.Database.IsRelational())
        {
            var claimed = await dbContext.LocalOfficeSetupSessions
                .Where(x => x.Id == session.Id && x.Status == LocalOfficeSetupSessionStatus.Created &&
                    x.AdministratorApprovalRequestedAt == null && x.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.AdministratorApprovalRequestedAt, now)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            if (claimed == 0)
            {
                await dbContext.Entry(session).ReloadAsync(cancellationToken);
                return new LocalOfficeSetupActionResponse(true, null, "This Office operation has already been launched.",
                    Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, null, LocalSetupLaunchMethod(session)),
                    await GetOnboardingStatusAsync(cancellationToken));
            }
        }
        session.AdministratorApprovalRequestedAt = now;
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        if (launchMethod == "server")
        {
            // The launcher resolves a verified prebuilt release first and falls back to the
            // configured source checkout only when release discovery is unavailable. Do not
            // force source builds merely because this development machine has a sibling checkout.
            var launch = TryStartWindowsDevelopmentSetup(session.Id, launchUri);
            if (!launch.Started)
            {
                session.AdministratorApprovalRequestedAt = null;
                await dbContext.SaveChangesAsync(cancellationToken);
                return new LocalOfficeSetupActionResponse(false, launch.ErrorCode,
                    launch.ErrorMessage ?? "Windows setup could not be started.",
                    Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, launchUri, launchMethod),
                    await GetOnboardingStatusAsync(cancellationToken));
            }
        }
        session.AdministratorApprovalRequestedAt = now;
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        var message = launchMethod == "agent" ? "Waiting for the installed Office maintenance service." :
            "Windows administrator approval requested.";
        await auditWriter.WriteAsync("office.local-setup.launched", nameof(LocalOfficeSetupSession), session.Id,
            message,
            cancellationToken: cancellationToken);
        return new LocalOfficeSetupActionResponse(true, null, message,
            Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, launchUri, launchMethod),
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> GetLocalSetupSessionAsync(
        Guid sessionId,
        Guid createdByUserId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        await ReconcileClaimedLocalSetupSessionsAsync(createdByUserId, cancellationToken);
        var session = await dbContext.LocalOfficeSetupSessions.AsNoTracking()
            .Include(x => x.ExecutionNode)
            .SingleOrDefaultAsync(x => x.Id == sessionId && x.CreatedByUserId == createdByUserId, cancellationToken);
        if (session is null)
            return await LocalFailureAsync("session_not_found", "The local setup session was not found.", cancellationToken);
        var display = Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, null, LocalSetupLaunchMethod(session));
        if (display.State == "failed" && session.UpgradeOfficeId is not null &&
            session.Status is LocalOfficeSetupSessionStatus.Redeemed or LocalOfficeSetupSessionStatus.Connected)
        {
            var tracked = await dbContext.LocalOfficeSetupSessions.SingleAsync(x => x.Id == sessionId, cancellationToken);
            tracked.Status = LocalOfficeSetupSessionStatus.Failed;
            tracked.SetupReceiptHash = null;
            tracked.ErrorCode = display.ErrorCode ?? "office_setup_failed";
            tracked.ErrorMessage = display.ErrorMessage ?? display.Message;
            tracked.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        if (display.State == "ready" && session.UpgradeOfficeId is not null)
        {
            var tracked = await dbContext.LocalOfficeSetupSessions.SingleAsync(x => x.Id == sessionId, cancellationToken);
            if (tracked.Status != LocalOfficeSetupSessionStatus.Ready)
            {
                tracked.Status = LocalOfficeSetupSessionStatus.Ready;
                tracked.UpdatedAt = now;
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }
        return new LocalOfficeSetupActionResponse(true, null, "Local Office setup status loaded.",
            display,
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> GetActiveLocalSetupSessionAsync(
        Guid createdByUserId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        await ReconcileClaimedLocalSetupSessionsAsync(createdByUserId, cancellationToken);
        var session = await dbContext.LocalOfficeSetupSessions
            .Include(x => x.ExecutionNode)
            .Where(x => x.CreatedByUserId == createdByUserId &&
                (x.Status == LocalOfficeSetupSessionStatus.Created ||
                 x.Status == LocalOfficeSetupSessionStatus.Redeemed ||
                  x.Status == LocalOfficeSetupSessionStatus.Connected ||
                  x.Status == LocalOfficeSetupSessionStatus.RecoveryRequired ||
                  x.Status == LocalOfficeSetupSessionStatus.RemovalInProgress ||
                  x.Status == LocalOfficeSetupSessionStatus.Ready ||
                  x.Status == LocalOfficeSetupSessionStatus.Failed))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (session is { Status: LocalOfficeSetupSessionStatus.Failed, ErrorCode: "office_removal_failed" })
        {
            // Older launchers persisted removal failures as terminal. Rehydrate those sessions so an
            // administrator can safely retry the idempotent removal without clearing Headquarters again.
            session.Status = LocalOfficeSetupSessionStatus.RecoveryRequired;
            session.RecoveryAction = "none";
            session.RecoveryCanReconnect = false;
            session.ExpiresAt = now.Add(AssistedRecoveryLifetime);
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        var mapped = session is null ? null : Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, null,
            LocalSetupLaunchMethod(session));
        if (session is not null && mapped?.State == "recoveryrequired" &&
            session.Status != LocalOfficeSetupSessionStatus.RecoveryRequired)
        {
            // The local progress file can reach Headquarters even when its result callback cannot.
            // Persist the recovery state before returning it so the recovery action endpoint agrees with the UI.
            session.Status = LocalOfficeSetupSessionStatus.RecoveryRequired;
            session.RecoveryAction = "none";
            session.RecoveryCanReconnect = mapped.RecoveryCanReconnect;
            session.SetupReceiptHash = null;
            session.ExecutionNodeEnrollmentId = null;
            session.ErrorCode = mapped.ErrorCode;
            session.ErrorMessage = mapped.ErrorMessage ?? mapped.Message;
            session.ExpiresAt = now.Add(AssistedRecoveryLifetime);
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            mapped = Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl, null,
                LocalSetupLaunchMethod(session));
        }
        if (session is not null && mapped?.State == "failed" &&
            (session.Status != LocalOfficeSetupSessionStatus.Failed ||
             session.ErrorCode != mapped.ErrorCode || session.ErrorMessage != (mapped.ErrorMessage ?? mapped.Message)))
        {
            session.Status = LocalOfficeSetupSessionStatus.Failed;
            session.ErrorCode = mapped.ErrorCode ?? "setup_failed";
            session.ErrorMessage = mapped.ErrorMessage ?? mapped.Message;
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        return new LocalOfficeSetupActionResponse(true, null, "Local Office setup status loaded.",
            mapped,
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> RefreshLocalSetupSessionHandoffAsync(
        Guid sessionId,
        Guid createdByUserId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await ExpireLocalSetupSessionsAsync(now, cancellationToken);
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.Id == sessionId && x.CreatedByUserId == createdByUserId, cancellationToken);
        if (session is null)
            return await LocalFailureAsync("session_not_found", "The local setup session was not found.", cancellationToken);
        if (session.Status != LocalOfficeSetupSessionStatus.Created)
            return await LocalFailureAsync("session_not_refreshable",
                "Administrator approval can only be requested while local setup is waiting to begin.", cancellationToken);

        var handoff = Base64Url(RandomNumberGenerator.GetBytes(32));
        session.HandoffSecretHash = Hash(handoff);
        session.AdministratorApprovalRequestedAt = null;
        session.ExpiresAt = now.Add(AssistedSetupLifetime);
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync("office.local-setup.handoff-refreshed",
            nameof(LocalOfficeSetupSession), session.Id,
            "Refreshed the one-use handoff for an existing local Office setup session.",
            cancellationToken: cancellationToken);
        return new LocalOfficeSetupActionResponse(true, null, "Local Office setup is ready to continue.",
            Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl,
                LocalSetupLaunchUri(session, handoff),
                LocalSetupLaunchMethod(session)),
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<LocalOfficeSetupActionResponse> SelectLocalSetupRecoveryAsync(
        Guid sessionId,
        Guid createdByUserId,
        SelectLocalOfficeRecoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var action = request.Action.Trim().ToLowerInvariant();
        if (action is not ("reconnect" or "remove"))
            return await LocalFailureAsync("invalid_recovery_action", "Choose reconnect or remove.", cancellationToken);

        var now = timeProvider.GetUtcNow();
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.Id == sessionId && x.CreatedByUserId == createdByUserId, cancellationToken);
        if (session is null)
            return await LocalFailureAsync("session_not_found", "The local setup session was not found.", cancellationToken);
        if (action == "remove" && session.UpgradeOfficeId is not null &&
            session.RecoveryAction is "repair" or "upgrade" && session.Status == LocalOfficeSetupSessionStatus.Failed)
        {
            session.Status = LocalOfficeSetupSessionStatus.RecoveryRequired;
            session.RecoveryAction = "none";
            session.RecoveryCanReconnect = false;
        }
        if (session.RecoveryAction is "upgrade" or "repair" || session.Status != LocalOfficeSetupSessionStatus.RecoveryRequired)
            return await LocalFailureAsync("recovery_not_available", "This Office does not currently require recovery.", cancellationToken);
        if (action == "reconnect" && !session.RecoveryCanReconnect)
            return await LocalFailureAsync("reconnect_not_safe",
                "Reconnect is unavailable while the existing Office has active or untrusted local state.", cancellationToken);
        var handoff = Base64Url(RandomNumberGenerator.GetBytes(32));
        session.HandoffSecretHash = Hash(handoff);
        session.RecoveryAction = action;
        session.Status = LocalOfficeSetupSessionStatus.Created;
        session.ErrorCode = null;
        session.ErrorMessage = null;
        session.AdministratorApprovalRequestedAt = null;
        session.ExpiresAt = now.Add(action == "remove" ? AssistedRecoveryLifetime : AssistedSetupLifetime);
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync($"office.local-setup.{action}-authorized",
            nameof(LocalOfficeSetupSession), session.Id,
            action == "reconnect"
                ? "Authorized a fresh identity for an existing local Office installation."
                : "Authorized destructive removal of an existing local Office installation.",
            cancellationToken: cancellationToken);
        return new LocalOfficeSetupActionResponse(true, null,
            action == "reconnect" ? "Office reassignment is ready." : "Office removal is ready.",
            Map(session, fleetOptions?.Value.WindowsPackageOverrideUrl,
                LocalSetupLaunchUri(session, handoff), LocalSetupLaunchMethod(session)),
            await GetOnboardingStatusAsync(cancellationToken));
    }

    public async Task<AssistedOfficePreflightResponse> PreflightLocalSetupSessionAsync(
        AssistedOfficePreflightRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var observed = request.ExistingInstallationState.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(request.HandoffSecret) || request.HandoffSecret.Length > 256 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            !string.Equals(request.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32 ||
            !Version.TryParse(request.OfficeVersion, out _) ||
            observed is not ("none" or "clean" or "active" or "unsafe"))
            return PreflightFailure("invalid_request", "The Office preflight request is invalid.");

        var now = timeProvider.GetUtcNow();
        var hash = Hash(request.HandoffSecret);
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(
            x => x.HandoffSecretHash == hash, cancellationToken);
        if (session is null || session.Status != LocalOfficeSetupSessionStatus.Created || session.ExpiresAt <= now)
            return PreflightFailure("invalid_handoff", "The setup handoff is invalid, expired, or already used.");
        if (!MachineMatches(session, request.MachineName, request.OperatingSystem, request.Architecture))
            return PreflightFailure("machine_mismatch", "The setup handoff was created for a different Windows machine.");

        if (session.StorageVolumeId is not null && Version.Parse(request.OfficeVersion) < new Version(0, 13, 0))
            return PreflightFailure("storage_installer_update_required", "Install Office 0.13.0 or newer to use the selected drive.");

        if (session.RecoveryAction == "reconnect" && request.ExistingStorage is { } existingStorage)
        {
            if (string.IsNullOrWhiteSpace(existingStorage.VolumeId) || string.IsNullOrWhiteSpace(existingStorage.InstallRoot) || string.IsNullOrWhiteSpace(existingStorage.DataRoot) || existingStorage.VolumeId.Length > 256 || existingStorage.InstallRoot.Length > 1024 || existingStorage.DataRoot.Length > 1024)
                return PreflightFailure("invalid_storage", "The installed Office storage location is invalid.");
            session.StorageVolumeId = existingStorage.VolumeId;
            session.InstallRoot = existingStorage.InstallRoot;
            session.DataRoot = existingStorage.DataRoot;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        if (session.RecoveryAction == "repair" &&
            (Version.Parse(request.OfficeVersion) < new Version(0, 5, 0) || observed != "clean"))
        {
            session.Status = LocalOfficeSetupSessionStatus.Failed;
            session.ErrorCode = Version.Parse(request.OfficeVersion) < new Version(0, 5, 0)
                ? "recovery_app_update_required" : "repair_preflight_failed";
            session.ErrorMessage = session.ErrorCode == "recovery_app_update_required"
                ? "Get the current recovery app on the Office computer, then try repair again."
                : "The recovery app could not verify that local work has finished. Nothing has been removed.";
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            return PreflightFailure(session.ErrorCode, session.ErrorMessage);
        }
        if (session.RecoveryAction is "upgrade" or "repair")
        {
            if (session.AutomaticUpdate && request.OfficeVersion != session.TargetVersion)
                return PreflightFailure("update_version_mismatch", "The prepared payload does not match the selected update version.");
            if (observed != "clean" || !await MaintenanceReadyAsync(session, cancellationToken))
                return PreflightFailure("upgrade_not_safe", "The selected Office must be drained with no active work and valid local state.");
            return new(true, null, "Office upgrade preflight completed.", session.Id, session.RecoveryAction, true);
        }

        if (session.RecoveryAction == "remove")
        {
            if (observed == "none")
            {
                session.RecoveryAction = "none";
                session.SetupReceiptHash = null;
                session.UpdatedAt = now;
                session.ExpiresAt = now.Add(AssistedSetupLifetime);
                await dbContext.SaveChangesAsync(cancellationToken);
                return new(true, null, "Office removal is complete. Fresh installation can continue.",
                    session.Id, "none", true, Storage: SessionStorage(session));
            }
            var setupReceipt = Base64Url(RandomNumberGenerator.GetBytes(32));
            session.Status = LocalOfficeSetupSessionStatus.RemovalInProgress;
            session.SetupReceiptHash = Hash(setupReceipt);
            session.CompletedAt = null;
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            return new(true, null, "Office removal is authorized.",
                session.Id, "remove", false, setupReceipt);
        }

        if (observed == "none" || observed == "clean" && session.RecoveryAction == "reconnect")
        {
            var recoveryAction = session.RecoveryAction == "removed" ? "none" : session.RecoveryAction;
            if (session.RecoveryAction == "removed")
            {
                session.RecoveryAction = recoveryAction;
                session.UpdatedAt = now;
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            return new(true, null, "Office preflight completed.", session.Id, recoveryAction, true, Storage: SessionStorage(session));
        }

        var code = observed switch
        {
            "clean" => "existing_office_detected",
            "active" => "existing_office_active",
            _ => "reconnect_unsafe"
        };
        session.Status = LocalOfficeSetupSessionStatus.RecoveryRequired;
        session.RecoveryAction = "none";
        session.RecoveryCanReconnect = observed == "clean";
        session.ErrorCode = code;
        session.ErrorMessage = RecoveryMessage(code);
        session.ExpiresAt = now.Add(AssistedRecoveryLifetime);
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync("office.local-setup.recovery-required",
            nameof(LocalOfficeSetupSession), session.Id,
            $"Existing Windows Office preflight requires recovery ({code}).",
            cancellationToken: cancellationToken);
        return new(true, code, session.ErrorMessage, session.Id, "none", false);
    }

    public async Task<RedeemAssistedOfficeSetupResponse> RedeemLocalSetupSessionAsync(
        RedeemAssistedOfficeSetupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.HandoffSecret) || request.HandoffSecret.Length > 256 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            !string.Equals(request.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32 ||
            !Version.TryParse(request.OfficeVersion, out _))
            return RedeemFailure("invalid_request", "The assisted Office setup request is invalid.");

        var now = timeProvider.GetUtcNow();
        var secretHash = Hash(request.HandoffSecret);
        var session = await dbContext.LocalOfficeSetupSessions
            .SingleOrDefaultAsync(x => x.HandoffSecretHash == secretHash, cancellationToken);
        if (session is null || session.Status != LocalOfficeSetupSessionStatus.Created || session.ExpiresAt <= now)
            return RedeemFailure("invalid_handoff", "The setup handoff is invalid, expired, or already used.");
        var machineBinding = MachineBindingHash(request.MachineName, request.OperatingSystem, request.Architecture);
        if (string.IsNullOrWhiteSpace(session.MachineBindingHash) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(session.MachineBindingHash), Encoding.ASCII.GetBytes(machineBinding)))
            return RedeemFailure("machine_mismatch", "The setup handoff was created for a different Windows machine.");

        if (session.StorageVolumeId is not null && Version.Parse(request.OfficeVersion) < new Version(0, 13, 0))
            return RedeemFailure("storage_installer_update_required", "Install Office 0.13.0 or newer to use the selected drive.");

        if (session.RecoveryAction is "upgrade" or "repair")
        {
            if (session.AutomaticUpdate && request.OfficeVersion != session.TargetVersion)
                return RedeemFailure("update_version_mismatch", "The prepared payload does not match the selected update version.");
            if (!await MaintenanceReadyAsync(session, cancellationToken))
                return RedeemFailure("upgrade_not_safe", "The Office is no longer ready for maintenance.");
            var receipt = Base64Url(RandomNumberGenerator.GetBytes(32));
            session.Status = LocalOfficeSetupSessionStatus.Redeemed;
            session.SetupReceiptHash = Hash(receipt);
            session.RedeemedAt = now;
            session.ExpiresAt = now.AddHours(2);
            session.UpdatedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            await auditWriter.WriteAsync("office.upgrade.started", nameof(LocalOfficeSetupSession), session.Id,
                $"Authorized an identity-preserving upgrade of Office {session.UpgradeOfficeId}.", cancellationToken: cancellationToken);
            return new(true, null, "Office upgrade authorized.", session.Id, null, session.ControlPlaneOrigin,
                session.ControlPlaneCertificateSha256, session.AllocatableCpuCount, session.AllocatableMemoryMb,
                session.AllocatableDiskMb, session.MaximumConcurrentWorkloads, false, session.RecoveryAction, receipt);
        }

        await EnsureDefaultPoolAsync(cancellationToken);
        var pool = await DefaultPoolAsync(cancellationToken);
        if (session.UpgradeOfficeId is { } previousOfficeId)
        {
            var previousPoolId = await dbContext.ExecutionNodes.Where(x => x.Id == previousOfficeId)
                .Select(x => x.ExecutionPoolId).SingleOrDefaultAsync(cancellationToken);
            pool = await dbContext.ExecutionPools.SingleOrDefaultAsync(x => x.Id == previousPoolId && x.IsEnabled, cancellationToken) ?? pool;
        }
        var enrollmentToken = Base64Url(RandomNumberGenerator.GetBytes(32));
        var setupReceipt = Base64Url(RandomNumberGenerator.GetBytes(32));
        var enrollment = new ExecutionNodeEnrollment
        {
            Id = Guid.NewGuid(),
            ExecutionPoolId = pool.Id,
            TokenHash = Hash(enrollmentToken),
            ReceiptHash = Hash(Base64Url(RandomNumberGenerator.GetBytes(32))),
            Status = ExecutionEnrollmentStatus.Available,
            ExpiresAt = now.Add(EnrollmentLifetime),
            CreatedAt = now
        };
        dbContext.ExecutionNodeEnrollments.Add(enrollment);
        session.ExecutionNodeEnrollmentId = enrollment.Id;
        session.Status = LocalOfficeSetupSessionStatus.Redeemed;
        session.SetupReceiptHash = Hash(setupReceipt);
        session.RedeemedAt = now;
        // The handoff is consumed. Its machine-bound receipt authorizes bounded preparation;
        // the enrollment token still has only a fifteen-minute claim window.
        session.ExpiresAt = now.AddHours(2);
        session.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync("office.local-setup.redeemed", nameof(LocalOfficeSetupSession), session.Id,
            "Redeemed a one-use assisted Office setup handoff.", cancellationToken: cancellationToken);
        return new RedeemAssistedOfficeSetupResponse(true, null, "Assisted Office setup redeemed.",
            session.Id, enrollmentToken, session.ControlPlaneOrigin, session.ControlPlaneCertificateSha256,
            session.AllocatableCpuCount, session.AllocatableMemoryMb, session.AllocatableDiskMb,
            session.MaximumConcurrentWorkloads, true, session.RecoveryAction, setupReceipt, SessionStorage(session));
    }

    public async Task<bool> RefreshLocalSetupEnrollmentAsync(RefreshLocalOfficeEnrollmentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.SetupReceipt) || request.SetupReceipt.Length > 256 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            string.IsNullOrWhiteSpace(request.OperatingSystem) || request.OperatingSystem.Length > 32 ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32) return false;
        var now = timeProvider.GetUtcNow();
        var receiptHash = Hash(request.SetupReceipt);
        var machineHash = MachineBindingHash(request.MachineName, request.OperatingSystem, request.Architecture);
        var sessions = dbContext.LocalOfficeSetupSessions.Where(x =>
            x.Id == request.AssistedSetupSessionId && x.SetupReceiptHash == receiptHash &&
            x.MachineBindingHash == machineHash && x.Status == LocalOfficeSetupSessionStatus.Redeemed &&
            x.ExpiresAt > now && x.RedeemedAt > now.AddHours(-2) && x.RecoveryAction != "upgrade" && x.RecoveryAction != "repair");
        var session = await sessions.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (session?.ExecutionNodeEnrollmentId is not { } enrollmentId) return false;
        var expires = now.Add(EnrollmentLifetime) < session.ExpiresAt ? now.Add(EnrollmentLifetime) : session.ExpiresAt;
        var enrollments = dbContext.ExecutionNodeEnrollments.Where(x => x.Id == enrollmentId &&
            (x.Status == ExecutionEnrollmentStatus.Available || x.Status == ExecutionEnrollmentStatus.Expired) &&
            sessions.Any(s => s.ExecutionNodeEnrollmentId == x.Id));
        // Conditional update cannot resurrect a claimed or revoked enrollment.
        if (dbContext.Database.IsRelational())
            return await enrollments.ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, ExecutionEnrollmentStatus.Available)
                .SetProperty(x => x.ExpiresAt, expires), cancellationToken) == 1;
        var enrollment = await enrollments.SingleOrDefaultAsync(cancellationToken);
        if (enrollment is null) return false;
        enrollment.Status = ExecutionEnrollmentStatus.Available;
        enrollment.ExpiresAt = expires;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ReportLocalSetupResultAsync(
        ReportAssistedOfficeSetupResultRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SetupReceipt) || request.SetupReceipt.Length > 256 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            !string.Equals(request.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32) return false;
        var resultCode = request.ResultCode.Trim().ToLowerInvariant();
        if (resultCode is not ("existing_office_detected" or "existing_office_active" or "reconnect_unsafe" or
            "office_removal_failed" or "office_setup_failed" or "office_upgrade_completed")) return false;
        var receiptHash = Hash(request.SetupReceipt);
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.Id == request.AssistedSetupSessionId && x.SetupReceiptHash == receiptHash, cancellationToken);
        if (session is null || session.ExpiresAt <= timeProvider.GetUtcNow() ||
            !MachineMatches(session, request.MachineName, request.OperatingSystem, request.Architecture) ||
            session.Status is not (LocalOfficeSetupSessionStatus.Redeemed or LocalOfficeSetupSessionStatus.RemovalInProgress))
            return false;
        if (session.Status == LocalOfficeSetupSessionStatus.RemovalInProgress && resultCode != "office_removal_failed")
            return false;

        if (resultCode == "office_upgrade_completed")
        {
            if (session.RecoveryAction is not ("upgrade" or "repair") || session.Status != LocalOfficeSetupSessionStatus.Redeemed) return false;
            await using var transaction = session.ComputeReservationBusinessId.HasValue && dbContext.Database.IsRelational()
                ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
            if (session.ComputeReservationBusinessId is Guid destination && session.UpgradeOfficeId is Guid office &&
                !await CompleteComputeReassignmentAsync(session, office, destination, cancellationToken)) return false;
            session.Status = LocalOfficeSetupSessionStatus.Connected;
            session.SetupReceiptHash = null;
            session.CompletedAt = timeProvider.GetUtcNow();
            session.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            await auditWriter.WriteAsync("office.upgrade.completed", nameof(LocalOfficeSetupSession), session.Id,
                $"Installer completed for Office {session.UpgradeOfficeId}; verify health before resuming work.", cancellationToken: cancellationToken);
            return true;
        }
        var now = timeProvider.GetUtcNow();
        if (session.ExecutionNodeEnrollmentId is { } enrollmentId)
        {
            var enrollment = await dbContext.ExecutionNodeEnrollments.SingleOrDefaultAsync(
                x => x.Id == enrollmentId, cancellationToken);
            if (enrollment?.Status == ExecutionEnrollmentStatus.Available)
            {
                enrollment.Status = ExecutionEnrollmentStatus.Revoked;
                enrollment.RevokedAt = now;
            }
        }
        session.SetupReceiptHash = null;
        session.ErrorCode = resultCode;
        session.ErrorMessage = RecoveryMessage(resultCode);
        session.UpdatedAt = now;
        if (session.RecoveryAction is not ("upgrade" or "repair") && resultCode is ("existing_office_detected" or "existing_office_active" or "reconnect_unsafe" or
            "office_removal_failed"))
        {
            session.Status = LocalOfficeSetupSessionStatus.RecoveryRequired;
            session.RecoveryAction = "none";
            session.RecoveryCanReconnect = resultCode == "existing_office_detected";
            session.ExpiresAt = now.Add(AssistedRecoveryLifetime);
            session.ExecutionNodeEnrollmentId = null;
        }
        else
        {
            session.Status = LocalOfficeSetupSessionStatus.Failed;
            var failure = Map(session, null, null);
            session.ErrorCode = failure.ErrorCode;
            session.ErrorMessage = failure.ErrorMessage ?? failure.Message;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> CompleteLocalOfficeRemovalAsync(
        CompleteAssistedOfficeRemovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.HandoffSecret) || request.HandoffSecret.Length > 256 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            !string.Equals(request.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32) return false;
        var session = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(
            x => x.HandoffSecretHash == Hash(request.HandoffSecret), cancellationToken);
        if (session is null ||
            session.Status is not (LocalOfficeSetupSessionStatus.RemovalInProgress or LocalOfficeSetupSessionStatus.Removed or
                LocalOfficeSetupSessionStatus.Created) ||
            !MachineMatches(session, request.MachineName, request.OperatingSystem, request.Architecture)) return false;
        if (session.Status == LocalOfficeSetupSessionStatus.Removed ||
            session.Status == LocalOfficeSetupSessionStatus.Created && session.RecoveryAction == "removed") return true;
        if (session.Status != LocalOfficeSetupSessionStatus.RemovalInProgress) return false;
        var now = timeProvider.GetUtcNow();
        if (session.UpgradeOfficeId is { } previousId)
        {
            var previous = await dbContext.ExecutionNodes.SingleOrDefaultAsync(x => x.Id == previousId, cancellationToken);
            if (previous is not null)
            {
                previous.Status = ExecutionNodeStatus.Revoked;
                previous.RevokedAt = now;
                previous.UpdatedAt = now;
            }
            foreach (var enrollment in await dbContext.ExecutionNodeEnrollments.Where(x => x.ExecutionNodeId == previousId).ToListAsync(cancellationToken))
            {
                enrollment.Status = ExecutionEnrollmentStatus.Revoked;
                enrollment.RevokedAt = now;
            }
        }
        session.Status = LocalOfficeSetupSessionStatus.Created;
        session.RecoveryAction = "removed";
        session.CompletedAt = null;
        session.UpdatedAt = now;
        session.ExpiresAt = now.Add(AssistedSetupLifetime);
        session.SetupReceiptHash = null;
        session.ErrorCode = null;
        session.ErrorMessage = null;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync("office.local-setup.removed", nameof(LocalOfficeSetupSession), session.Id,
            "Removed the existing local Office installation after explicit administrator authorization.",
            cancellationToken: cancellationToken);
        return true;
    }

    public async Task<ExecutionCapacityActionResponse> RevokeEnrollmentAsync(
        Guid enrollmentId,
        CancellationToken cancellationToken = default)
    {
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleOrDefaultAsync(x => x.Id == enrollmentId, cancellationToken);
        if (enrollment is null)
            return await FailureAsync("enrollment_not_found", "The enrollment was not found.", cancellationToken);
        if (enrollment.Status != ExecutionEnrollmentStatus.Available)
            return await FailureAsync("enrollment_not_revocable", "Only an unused enrollment can be revoked.", cancellationToken);
        enrollment.Status = ExecutionEnrollmentStatus.Revoked;
        enrollment.RevokedAt = timeProvider.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "execution-node.enrollment.revoked",
            nameof(ExecutionNodeEnrollment), enrollment.Id,
            "Revoked an unused execution-node enrollment.",
            cancellationToken: cancellationToken);
        return await SuccessAsync("Enrollment revoked.", cancellationToken);
    }

    public async Task<ClaimOfficeResponse> ClaimNodeAsync(
        ClaimOfficeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try { ValidateClaim(request); }
        catch (ArgumentException)
        {
            return new ClaimOfficeResponse(
                false, "invalid_node_claim", "The execution-node enrollment claim is invalid.", null, null);
        }
        var now = timeProvider.GetUtcNow();
        var tokenHash = Hash(request.EnrollmentToken);
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);
        if (enrollment is null || enrollment.ExpiresAt <= now)
            return new(false, "invalid_enrollment", "The enrollment is invalid, expired, or already used.", null, null);
        if (enrollment.OfficeLinkId is { } linkId && request.LinkProof?.Verifies(request, linkId, now) != true)
            return new(false, "office_link_identity", "This claim does not match the approved Office.", null, null);
        if (enrollment.Status != ExecutionEnrollmentStatus.Available)
            return await ResumeLinkedClaimAsync(enrollment, request, cancellationToken);

        // The signed combined installer names exactly one local enrollment, and hands
        // its one-use secret to Office through an administrator-protected file.
        var combined = Guid.TryParse(appConfiguration?["CSweet:CombinedInstallOfficeEnrollmentId"], out var combinedId) &&
            combinedId == enrollment.Id;
        if (combined && (!OperatingSystem.IsWindows() || !request.MachineName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            !request.OperatingSystem.Equals("windows", StringComparison.OrdinalIgnoreCase)))
            return new(false, "combined_machine_mismatch", "This enrollment belongs to the combined Windows installation.", null, null);
        await using var combinedClaim = (combined || enrollment.OfficeLinkId != null) && dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        if (combinedClaim is not null)
        {
            await new CSweet.Infrastructure.Core.ProjectWorkPolicy(dbContext, timeProvider).LockAsync(enrollment.Id, cancellationToken);
            await dbContext.Entry(enrollment).ReloadAsync(cancellationToken);
            if (enrollment.ExpiresAt <= timeProvider.GetUtcNow())
                return new(false, "invalid_enrollment", "The enrollment expired.", null, null);
            if (enrollment.Status != ExecutionEnrollmentStatus.Available)
                return await ResumeLinkedClaimAsync(enrollment, request, cancellationToken);
        }
        var assistedSession = await dbContext.LocalOfficeSetupSessions.SingleOrDefaultAsync(x =>
            x.ExecutionNodeEnrollmentId == enrollment.Id &&
            x.Status == LocalOfficeSetupSessionStatus.Redeemed, cancellationToken);
        if (combined && assistedSession is not null)
            return new(false, "assisted_session_mismatch", "The combined enrollment cannot be used for an assisted session.", null, null);
        if (request.AssistedSetupSessionId is { } assistedSessionId &&
            assistedSession?.Id != assistedSessionId)
            return new ClaimOfficeResponse(false, "assisted_session_mismatch",
                "The assisted setup session does not match this Office.", null, null);
        if (assistedSession is not null)
        {
            var binding = MachineBindingHash(request.MachineName, request.OperatingSystem,
                request.Architecture);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(assistedSession.MachineBindingHash ?? string.Empty),
                    Encoding.ASCII.GetBytes(binding)))
                return new ClaimOfficeResponse(false, "assisted_session_mismatch",
                    "The assisted setup session does not match this Office.", null, null);
            var reserved = assistedSession.ComputeReservationBusinessId.HasValue || assistedSession.ComputeReservationImageDigest != null ? WorkspacePlan(assistedSession, assistedSession.ComputeReservationBusinessId ?? Guid.Empty) : new OfficeComputeSetupPlan(false, null);
            if (request.AllocatableCpuCount != assistedSession.AllocatableCpuCount - reserved.CpuCount ||
                request.AllocatableMemoryMb != assistedSession.AllocatableMemoryMb - reserved.MemoryMiB ||
                request.AllocatableDiskMb != assistedSession.AllocatableDiskMb - reserved.DiskMiB ||
                request.MaximumConcurrentWorkloads != assistedSession.MaximumConcurrentWorkloads - reserved.MaximumEnvironments)
                return new ClaimOfficeResponse(false, "assisted_allocation_mismatch",
                    "The Office did not apply the CPU, memory, and storage selected during setup.", null, null);
        }

        var nodeId = Guid.NewGuid();
        var receipt = enrollment.OfficeLinkId == null ? Base64Url(RandomNumberGenerator.GetBytes(32)) : LinkReceipt(nodeId, request);
        var node = new ExecutionNode
        {
            Id = nodeId,
            ExecutionPoolId = enrollment.ExecutionPoolId,
            Name = request.Name.Trim(),
            MachineName = request.MachineName.Trim(),
            OperatingSystem = request.OperatingSystem.Trim().ToLowerInvariant(),
            Architecture = request.Architecture.Trim().ToLowerInvariant(),
            NodeVersion = request.OfficeVersion.Trim(),
            ProtocolVersion = request.ProtocolVersion.Trim(),
            Status = ExecutionNodeStatus.PendingApproval,
            CertificateThumbprint = NormalizeHex(request.CertificateThumbprint),
            CertificateSerialNumber = NormalizeHex(request.CertificateSerialNumber),
            CertificateExpiresAt = request.CertificateExpiresAt.ToUniversalTime(),
            CertificateSigningRequestPem = request.CertificateSigningRequestPem.Trim(),
            LabelsJson = SecurityPostureLabels(request.SecurityPosture),
            AllocatableCpuCount = request.AllocatableCpuCount,
            AllocatableMemoryMb = request.AllocatableMemoryMb,
            AllocatableDiskMb = request.AllocatableDiskMb,
            MaximumConcurrentWorkloads = request.MaximumConcurrentWorkloads,
            LastHeartbeatAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        foreach (var provider in request.Providers)
            node.Providers.Add(Map(node.Id, provider, now));
        enrollment.ExecutionNodeId = node.Id;
        enrollment.ReceiptHash = Hash(receipt);
        enrollment.Status = ExecutionEnrollmentStatus.Claimed;
        enrollment.ClaimedAt = now;
        dbContext.ExecutionNodes.Add(node);
        if (assistedSession is not null)
        {
            assistedSession.ExecutionNodeId = node.Id;
            assistedSession.Status = LocalOfficeSetupSessionStatus.Connected;
            assistedSession.ConnectedAt = now;
            assistedSession.UpdatedAt = now;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "execution-node.enrollment.claimed",
            nameof(ExecutionNode), node.Id,
            $"Office {node.Name} claimed enrollment {enrollment.Id} and is pending approval.",
            cancellationToken: cancellationToken);
        if (enrollment.OfficeLinkId != null)
        {
            // Keep the normal qualification and certificate-issuance checks. Retain the
            // claimed identity for manual review if the provider could not qualify.
            var approval = await ApproveNodeAsync(node.Id, cancellationToken);
            if (combinedClaim != null) await combinedClaim.CommitAsync(cancellationToken);
            return new(true, null, approval.Succeeded ? "Office approved. Waiting for its authenticated connection."
                : "Office linked. Review its qualification in Headquarters.", node.Id, receipt);
        }
        if (combined)
        {
            var qualification = await ApproveNodeAsync(node.Id, cancellationToken);
            if (!qualification.Succeeded)
                return new(false, qualification.ErrorCode, qualification.Message, null, null);
            if (combinedClaim is not null) await combinedClaim.CommitAsync(cancellationToken);
            return new(true, null, "Combined Office approved. Waiting for its authenticated connection.", node.Id, receipt);
        }
        if (assistedSession is not null)
        {
            var approval = await ApproveNodeAsync(node.Id, cancellationToken);
            if (!approval.Succeeded)
            {
                assistedSession.Status = LocalOfficeSetupSessionStatus.Failed;
                assistedSession.ErrorCode = approval.ErrorCode;
                assistedSession.ErrorMessage = approval.Message;
                assistedSession.UpdatedAt = timeProvider.GetUtcNow();
                await dbContext.SaveChangesAsync(cancellationToken);
                return new ClaimOfficeResponse(false, approval.ErrorCode,
                    "The assisted Office connected but could not be approved automatically.", node.Id, receipt);
            }
            // Approval installs the operational identity and intentionally clears the bootstrap
            // heartbeat. Keep the assisted session in verification until the Office reconnects
            // with that identity and sends its first authenticated heartbeat.
            assistedSession.Status = LocalOfficeSetupSessionStatus.Connected;
            assistedSession.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);
            return new ClaimOfficeResponse(true, null,
                "Office enrolled and approved automatically; waiting for its authenticated control connection.",
                node.Id, receipt);
        }
        return new ClaimOfficeResponse(true, null, "Office enrolled and awaiting administrator approval.", node.Id, receipt);
    }

    private static string LinkReceipt(Guid id, ClaimOfficeRequest claim) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(claim.EnrollmentToken),
            Encoding.UTF8.GetBytes($"csweet-office-link-receipt-v1\n{id:D}\n{claim.CertificateThumbprint}\n{claim.CertificateSerialNumber}")));

    private async Task<ClaimOfficeResponse> ResumeLinkedClaimAsync(ExecutionNodeEnrollment enrollment, ClaimOfficeRequest claim, CancellationToken ct)
    {
        if (enrollment.OfficeLinkId != null && enrollment.ExecutionNodeId is { } id &&
            enrollment.Status is ExecutionEnrollmentStatus.Approved or ExecutionEnrollmentStatus.Claimed)
        {
            var receipt = LinkReceipt(id, claim);
            if (enrollment.ReceiptHash == Hash(receipt) &&
                await dbContext.ExecutionNodes.AnyAsync(n => n.Id == id && n.RevokedAt == null, ct))
                return new(true, null, "Resumed the original Office enrollment.", id, receipt);
        }
        return new(false, "invalid_enrollment", "The enrollment is invalid, expired, or already used.", null, null);
    }

    public async Task<ExecutionCapacityActionResponse> ApproveNodeAsync(
        Guid nodeId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var node = await dbContext.ExecutionNodes
            .Include(x => x.Providers)
            .SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
        if (node is null)
            return await FailureAsync("node_not_found", "The Office was not found.", cancellationToken);
        if (node.Status != ExecutionNodeStatus.PendingApproval)
            return await FailureAsync("node_not_pending", "Only pending Offices can be approved.", cancellationToken);
        if (QualificationFailure(node, now) is { } qualificationFailure)
            return await FailureAsync("node_not_qualified", qualificationFailure, cancellationToken);

        IssuedExecutionNodeCertificate issued;
        try
        {
            issued = certificateAuthority?.Issue(node.CertificateSigningRequestPem, node.Id)
                ?? throw new InvalidOperationException("The execution-node certificate authority is unavailable.");
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or CryptographicException)
        {
            return await FailureAsync(
                "node_certificate_rejected",
                "The node certificate request could not be approved.", cancellationToken);
        }

        node.Status = ExecutionNodeStatus.Ready;
        node.CertificateThumbprint = NormalizeHex(issued.Thumbprint);
        node.CertificateSerialNumber = NormalizeHex(issued.SerialNumber);
        node.CertificateExpiresAt = issued.ExpiresAt.ToUniversalTime();
        node.IssuedCertificateBase64 = issued.CertificateBase64;
        node.LastHeartbeatAt = null;
        node.ApprovedAt = now;
        node.UpdatedAt = now;
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleAsync(x => x.ExecutionNodeId == node.Id, cancellationToken);
        enrollment.Status = ExecutionEnrollmentStatus.Approved;
        enrollment.ApprovedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "execution-node.approved",
            nameof(ExecutionNode), node.Id,
            $"Approved Office {node.Name} for pool {node.ExecutionPoolId}.",
            cancellationToken: cancellationToken);
        return await SuccessAsync("Office approved; waiting for its authenticated control connection.", cancellationToken);
    }

    public async Task<ExecutionCapacityActionResponse> RejectNodeAsync(
        Guid nodeId,
        CancellationToken cancellationToken = default)
    {
        var node = await dbContext.ExecutionNodes
            .SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
        if (node is null)
            return await FailureAsync("node_not_found", "The Office was not found.", cancellationToken);
        if (node.Status != ExecutionNodeStatus.PendingApproval)
            return await FailureAsync("node_not_pending", "Only a pending Office can be rejected.", cancellationToken);
        var now = timeProvider.GetUtcNow();
        node.Status = ExecutionNodeStatus.Revoked;
        node.RevokedAt = now;
        node.UpdatedAt = now;
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleAsync(x => x.ExecutionNodeId == nodeId, cancellationToken);
        enrollment.Status = ExecutionEnrollmentStatus.Revoked;
        enrollment.RevokedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "execution-node.rejected", nameof(ExecutionNode), node.Id,
            $"Rejected pending Office {node.Name}.", cancellationToken: cancellationToken);
        return await SuccessAsync("Office rejected.", cancellationToken);
    }

    public async Task<bool> RecordHeartbeatAsync(
        Guid nodeId,
        OfficeHeartbeatRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();
        var receiptHash = Hash(request.EnrollmentReceipt);
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleOrDefaultAsync(x => x.ExecutionNodeId == nodeId && x.ReceiptHash == receiptHash,
                cancellationToken);
        if (enrollment is null || enrollment.Status != ExecutionEnrollmentStatus.Claimed)
            return false;
        var node = await dbContext.ExecutionNodes.Include(x => x.Providers)
            .SingleAsync(x => x.Id == nodeId, cancellationToken);
        if (node.Status == ExecutionNodeStatus.Revoked || request.SessionEpoch < node.SessionEpoch)
            return false;

        if (request.OfficeVersion is { } reportedVersion && (reportedVersion.Length > 64 || !Version.TryParse(reportedVersion, out _))) return false;
        if (request.OfficeVersion is { } officeVersion) node.NodeVersion = officeVersion;
        node.SessionEpoch = request.SessionEpoch;
        node.AllocatableCpuCount = request.AllocatableCpuCount;
        node.AllocatableMemoryMb = request.AllocatableMemoryMb;
        node.AllocatableDiskMb = request.AllocatableDiskMb;
        node.MaximumConcurrentWorkloads = request.MaximumConcurrentWorkloads;
        node.LabelsJson = SecurityPostureLabels(request.SecurityPosture, node.LabelsJson);
        node.LastHeartbeatAt = now;
        node.UpdatedAt = now;
        SynchronizeProviderInventory(node, request.Providers, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<OfficeCertificateResponse> GetOperationalCertificateAsync(
        Guid nodeId,
        OfficeCertificateRequest request,
        CancellationToken cancellationToken = default)
    {
        var receiptHash = Hash(request.EnrollmentReceipt);
        var enrollment = await dbContext.ExecutionNodeEnrollments
            .SingleOrDefaultAsync(x => x.ExecutionNodeId == nodeId && x.ReceiptHash == receiptHash,
                cancellationToken);
        if (enrollment?.Status != ExecutionEnrollmentStatus.Approved)
            return new(false, "certificate_not_available", "The node is not approved.", null, null, null);
        var node = await dbContext.ExecutionNodes.SingleAsync(x => x.Id == nodeId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (node.Status == ExecutionNodeStatus.Revoked)
            return new(false, "node_revoked", "The node is revoked.", null, null, null);
        if (!TryIssueCertificate(node, now, out var error))
            return error!;
        await dbContext.SaveChangesAsync(cancellationToken);
        return CertificateResponse(node, "Operational certificate issued; bootstrap completes on the first authenticated control heartbeat.");
    }

    public async Task<OfficeCertificateResponse> RotateOperationalCertificateAsync(
        Guid nodeId,
        string certificateThumbprint,
        string certificateSerialNumber,
        CancellationToken cancellationToken = default)
    {
        var node = await dbContext.ExecutionNodes.SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (node is null || node.Status == ExecutionNodeStatus.Revoked || node.ApprovedAt is null ||
            !string.Equals(NormalizeHex(certificateThumbprint), node.CertificateThumbprint, StringComparison.Ordinal) ||
            !string.Equals(NormalizeHex(certificateSerialNumber), node.CertificateSerialNumber, StringComparison.Ordinal) ||
            node.CertificateExpiresAt <= now)
            return new(false, "node_certificate_rejected", "A current operational node certificate is required.", null, null, null);
        if (!TryIssueCertificate(node, now, out var error))
            return error!;
        await dbContext.SaveChangesAsync(cancellationToken);
        return CertificateResponse(node, "Operational certificate is current.");
    }

    public Task<OfficeCertificateChallengeResponse?> CreateCertificateRecoveryChallengeAsync(
        Guid nodeId, CancellationToken cancellationToken = default)
    {
        // Do not disclose approval/enrollment state to anonymous callers.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(certificateChallenges?.Create(nodeId));
    }

    public async Task<OfficeCertificateResponse> RecoverOperationalCertificateAsync(
        Guid nodeId, OfficeCertificateRecoveryRequest request, CancellationToken cancellationToken = default)
    {
        OfficeCertificateResponse rejected = new(false, "node_recovery_rejected",
            "Office identity recovery was rejected.", null, null, null);
        if (certificateChallenges?.Consume(nodeId, request.Challenge) != true ||
            request.SignatureBase64 is null || request.SignatureBase64.Length != 88)
            return rejected;

        // Serialize approval/revocation and issuance in relational deployments. A conflicting
        // administrator change aborts this transaction; the client retries with a new challenge.
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        var node = await dbContext.ExecutionNodes.SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
        if (node is null || node.ApprovedAt is null ||
            node.Status is not (ExecutionNodeStatus.Ready or ExecutionNodeStatus.Offline or ExecutionNodeStatus.Draining) ||
            !await dbContext.ExecutionNodeEnrollments.AnyAsync(x => x.ExecutionNodeId == nodeId &&
                x.Status == ExecutionEnrollmentStatus.Approved, cancellationToken))
            return rejected;
        try
        {
            var csr = CertificateRequest.LoadSigningRequestPem(node.CertificateSigningRequestPem, HashAlgorithmName.SHA256);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(csr.PublicKey.ExportSubjectPublicKeyInfo(), out _);
            if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                !key.VerifyData(OfficeCertificateRecoveryProof.Payload(nodeId, request.Challenge),
                    Convert.FromBase64String(request.SignatureBase64), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return rejected;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return rejected;
        }
        if (!TryIssueCertificate(node, timeProvider.GetUtcNow(), out var error)) return error!;
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        await auditWriter.WriteAsync("execution-node.certificate-recovered", nameof(ExecutionNode), node.Id,
            "Verified the enrolled Office private key and recovered its operational certificate.",
            cancellationToken: cancellationToken);
        return CertificateResponse(node, "Office identity verified; operational certificate recovered.");
    }

    private bool TryIssueCertificate(
        ExecutionNode node,
        DateTimeOffset now,
        out OfficeCertificateResponse? error)
    {
        error = null;
        if (node.Status == ExecutionNodeStatus.Revoked)
        {
            error = new(false, "node_revoked", "The node is revoked.", null, null, null);
            return false;
        }
        if (node.CertificateExpiresAt > now.AddHours(6) && !string.IsNullOrWhiteSpace(node.IssuedCertificateBase64))
            return true;
        try
        {
            var issued = certificateAuthority?.Issue(node.CertificateSigningRequestPem, node.Id)
                ?? throw new InvalidOperationException("The execution-node certificate authority is unavailable.");
            node.CertificateThumbprint = NormalizeHex(issued.Thumbprint);
            node.CertificateSerialNumber = NormalizeHex(issued.SerialNumber);
            node.CertificateExpiresAt = issued.ExpiresAt.ToUniversalTime();
            node.IssuedCertificateBase64 = issued.CertificateBase64;
            node.UpdatedAt = now;
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or CryptographicException)
        {
            error = new(false, "certificate_rotation_failed", "The operational certificate could not be issued.", null, null, null);
            return false;
        }
    }

    private static OfficeCertificateResponse CertificateResponse(ExecutionNode node, string message) =>
        new(true, null, message, node.IssuedCertificateBase64,
            node.CertificateThumbprint, node.CertificateExpiresAt);

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken = default)
    {
        if (!PlacementEnabled || !ImagePolicyConfigured()) return false;
        await EnsureDefaultPoolAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var defaults = await DefaultPoolsAsync(cancellationToken);
        var nodes = await dbContext.OfficesForPlacement(now).AsNoTracking()
            .Include(node => node.Providers)
            .Where(node => node.ExecutionPoolId == defaults.BuildPoolId ||
                node.ExecutionPoolId == defaults.RuntimePoolId)
            .ToListAsync(cancellationToken);
        return nodes.Any(node => node.ExecutionPoolId == defaults.BuildPoolId &&
                Qualifies(node, now, ExecutionWorkloadKind.Builder)) &&
            nodes.Any(node => node.ExecutionPoolId == defaults.RuntimePoolId &&
                Qualifies(node, now, ExecutionWorkloadKind.Runtime));
    }

    private async Task<DefaultPools> DefaultPoolsAsync(CancellationToken cancellationToken)
    {
        var settings = await dbContext.AgentRuntimeGlobalSettings.AsNoTracking()
            .OrderBy(x => x.UpdatedAt).FirstAsync(cancellationToken);
        var buildPoolId = settings.DefaultBuildExecutionPoolId ??
            await dbContext.ExecutionPools.Where(x => x.IsDefaultBuildPool).Select(x => x.Id).SingleAsync(cancellationToken);
        var runtimePoolId = settings.DefaultRuntimeExecutionPoolId ??
            await dbContext.ExecutionPools.Where(x => x.IsDefaultRuntimePool).Select(x => x.Id).SingleAsync(cancellationToken);
        var combined = await dbContext.ExecutionPools.AsNoTracking()
            .Where(x => x.IsDefaultBuildPool && x.IsDefaultRuntimePool && x.IsEnabled)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        return new DefaultPools(buildPoolId, runtimePoolId, combined ?? runtimePoolId);
    }

    private async Task<ExecutionPool> DefaultPoolAsync(CancellationToken cancellationToken)
    {
        var defaults = await DefaultPoolsAsync(cancellationToken);
        return await dbContext.ExecutionPools.SingleAsync(x => x.Id == defaults.EnrollmentPoolId, cancellationToken);
    }

    private async Task ExpireEnrollmentsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var expired = await dbContext.ExecutionNodeEnrollments
            .Where(x => x.ExpiresAt <= now &&
                x.Status == ExecutionEnrollmentStatus.Available)
            .ToListAsync(cancellationToken);
        foreach (var enrollment in expired)
            enrollment.Status = ExecutionEnrollmentStatus.Expired;
        if (expired.Count > 0)
            await dbContext.SaveChangesAsync(cancellationToken);
    }

    private bool Qualifies(ExecutionNode node, DateTimeOffset now, ExecutionWorkloadKind kind) =>
        node.Status == ExecutionNodeStatus.Ready &&
        node.ApprovedAt is not null && node.DrainingAt is null && node.RevokedAt is null &&
        node.LastHeartbeatAt >= now.Subtract(HeartbeatFreshness) &&
        ProviderQualifies(node, now, kind) && CapacityQualifies(node, kind);

    private bool IdentityAndProvidersQualify(ExecutionNode node, DateTimeOffset now) =>
        QualificationFailure(node, now) is null;

    private string? QualificationFailure(ExecutionNode node, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(node.CertificateThumbprint) || node.CertificateExpiresAt <= now)
            return "The Office identity certificate is missing or expired. Office 0.4.0 or later automatically recovers using its enrolled identity key; check Office service logs if recovery fails.";
        if (!string.Equals(node.ProtocolVersion, CurrentProtocolVersion, StringComparison.Ordinal))
            return $"The Office protocol version is not supported. Required: {CurrentProtocolVersion}; reported: {node.ProtocolVersion}.";
        if (!Version.TryParse(node.NodeVersion, out var version) || version < MinimumNodeVersion)
            return $"The Office version is not supported. Install version {MinimumNodeVersion} or later.";
        if (!ImagePolicyConfigured())
            return "Headquarters has no permitted builder/runtime guest-image policy. Configure pinned image digests, or enable certified unpinned images for development.";
        if (node.Providers.Count == 0)
            return "The Office did not report an isolation provider. Check the RuntimeHost service and provider configuration.";
        if (node.Providers.Any(provider =>
                ProviderQualifies(provider, now, ExecutionWorkloadKind.Builder) &&
                ProviderQualifies(provider, now, ExecutionWorkloadKind.Runtime)))
            return null;

        var unavailable = node.Providers.FirstOrDefault(provider => !provider.IsAvailable);
        if (unavailable is not null)
            return $"Provider {unavailable.ProviderId} is unavailable: {ProviderDiagnostic(unavailable.UnavailableReason)}";
        var wrongSuite = node.Providers.FirstOrDefault(provider =>
            !string.Equals(provider.CertificationSuiteVersion, RuntimePolicy.RequiredCertificationSuiteVersion, StringComparison.Ordinal));
        if (wrongSuite is not null)
            return $"Provider {wrongSuite.ProviderId} has certification suite {wrongSuite.CertificationSuiteVersion}; headquarters requires {RuntimePolicy.RequiredCertificationSuiteVersion}.";
        var expired = node.Providers.FirstOrDefault(provider =>
            provider.CertifiedAt > now || provider.CertificationExpiresAt <= now);
        if (expired is not null)
            return $"Provider {expired.ProviderId} certification is not currently valid. Rebuild and recertify the Office payload.";
        var missingCapability = node.Providers.FirstOrDefault(provider =>
            !provider.SupportsBuilderWorkloads || !provider.SupportsRuntimeWorkloads);
        if (missingCapability is not null)
            return $"Provider {missingCapability.ProviderId} does not report both builder and runtime workload support.";
        return "The reported provider does not match the required broker protocol, signed image, or certification evidence policy.";
    }

    private static string ProviderDiagnostic(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "no diagnostic was reported";
        if (value.Contains("#< CLIXML", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("<Objs Version=", StringComparison.OrdinalIgnoreCase))
            return "the runtime readiness check failed; review the Office RuntimeHost event log";
        var normalized = string.Join(' ', value.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return normalized[..Math.Min(512, normalized.Length)];
    }

    private bool ProviderQualifies(ExecutionNode node, DateTimeOffset now, ExecutionWorkloadKind kind) =>
        !string.IsNullOrWhiteSpace(node.CertificateThumbprint) && node.CertificateExpiresAt > now &&
        string.Equals(node.ProtocolVersion, CurrentProtocolVersion, StringComparison.Ordinal) &&
        Version.TryParse(node.NodeVersion, out var version) && version >= MinimumNodeVersion &&
        node.Providers.Any(provider => ProviderQualifies(provider, now, kind));

    private bool ProviderQualifies(ExecutionNodeProvider provider, DateTimeOffset now, ExecutionWorkloadKind kind)
    {
        var development = (RuntimePolicy.DevelopmentImages.Count == 0 && provider.SupportsPublicInternet &&
            provider.CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v15-ipv4" or "csweet-hardware-vm-smoke-v16" or "csweet-hardware-vm-smoke-v16-ipv4" && provider.BrokerProtocolVersion == "1.1") || RuntimePolicy.DevelopmentImages.Any(image => image.ProviderId == provider.ProviderId &&
            image.Digest == provider.GuestImageDigest && image.CertificationSuiteVersion == provider.CertificationSuiteVersion &&
            provider.BrokerProtocolVersion == "1.1");
        var expectedDigest = kind == ExecutionWorkloadKind.Builder
            ? RuntimePolicy.BuilderGuestImageDigest : RuntimePolicy.RuntimeGuestImageDigest;
        return provider.IsAvailable &&
            (kind == ExecutionWorkloadKind.Builder ? provider.SupportsBuilderWorkloads : provider.SupportsRuntimeWorkloads) &&
            provider.BrokerProtocolVersion is "1.0" or "1.1" &&
            (development || string.Equals(provider.CertificationSuiteVersion, RuntimePolicy.RequiredCertificationSuiteVersion, StringComparison.Ordinal)) &&
            provider.CertifiedAt <= now &&
            (provider.CertificationExpiresAt is null || provider.CertificationExpiresAt > now) &&
            IsSha256(provider.GuestImageDigest) && IsSha256(provider.CertificationEvidenceDigest) &&
            (development || FleetPolicy.AllowUnpinnedDevelopmentImages ||
                string.Equals(provider.GuestImageDigest, NormalizeDigest(expectedDigest), StringComparison.Ordinal));
    }

    private bool CapacityQualifies(ExecutionNode node, ExecutionWorkloadKind kind) =>
        node.MaximumConcurrentWorkloads > 0 && (kind == ExecutionWorkloadKind.Builder
            ? node.AllocatableCpuCount >= Math.Max(1, FleetPolicy.MinimumBuilderCpuCount) &&
              node.AllocatableMemoryMb >= Math.Max(128, FleetPolicy.MinimumBuilderMemoryMb) &&
              node.AllocatableDiskMb >= Math.Max(64, FleetPolicy.MinimumBuilderDiskMb)
            : node.AllocatableCpuCount >= Math.Max(1, FleetPolicy.MinimumRuntimeCpuCount) &&
              node.AllocatableMemoryMb >= Math.Max(128, FleetPolicy.MinimumRuntimeMemoryMb) &&
              node.AllocatableDiskMb >= Math.Max(64, FleetPolicy.MinimumRuntimeDiskMb));

    private bool ImagePolicyConfigured() => FleetPolicy.AllowUnpinnedDevelopmentImages ||
        IsSha256(NormalizeDigest(RuntimePolicy.BuilderGuestImageDigest)) &&
        IsSha256(NormalizeDigest(RuntimePolicy.RuntimeGuestImageDigest));

    private static IReadOnlyList<ExecutionCapacityCheckResponse> Checks(
        ExecutionOnboardingMode mode,
        IReadOnlyList<ExecutionNode> nodes,
        bool isReady,
        int readyCount,
        ExecutionNodeEnrollment? enrollment)
    {
        var result = new List<ExecutionCapacityCheckResponse>
        {
            mode == ExecutionOnboardingMode.None
                ? Required("mode", "Execution location", "Choose whether agents run on this machine or another machine.", "Select an execution location to continue.")
                : Passed("mode", "Execution location", $"Selected {mode.ToString().ToLowerInvariant()} execution-node onboarding."),
            nodes.Count == 0
                ? Required("node", "Office", "No Office has enrolled.",
                    enrollment is null ? "Create an enrollment and install C-Sweet Office." : "Use the one-time enrollment on an Office machine.")
                : Passed("node", "Office", $"Detected {nodes.Count} enrolled Office{(nodes.Count == 1 ? string.Empty : "s")}.")
        };
        var pending = nodes.Count(x => x.Status == ExecutionNodeStatus.PendingApproval);
        result.Add(pending > 0
            ? Required("approval", "Administrator approval", $"{pending} Office{(pending == 1 ? " is" : "s are")} awaiting approval.", "Review the Office identity and approve it.")
            : isReady
                ? Passed("approval", "Administrator approval", "A qualifying Office is approved.")
                : Required("approval", "Administrator approval", "No qualifying Office is approved.", "Enroll and approve an Office."));
        result.Add(isReady
            ? Passed("capacity", "Certified execution capacity", $"{readyCount} Office{(readyCount == 1 ? " is" : "s are")} ready for builds and runtimes.")
            : Required("capacity", "Certified execution capacity", "No approved, connected Office currently has certified builder and runtime capacity.",
                "Connect a compatible Office with current certification, images, identity, and allocatable resources."));
        return result;
    }

    private static ExecutionCapacityCheckResponse Passed(string key, string name, string message) =>
        new(key, name, "passed", message);

    private static ExecutionCapacityCheckResponse Required(string key, string name, string message, string remediation) =>
        new(key, name, "action-required", message, remediation);

    private static string? PublicControlPlaneUrl(IConfiguration? configuration)
    {
        var configured = configuration?["CSweet:ExecutionGateway:PublicUrl"]?.Trim().TrimEnd('/');
        return Uri.TryCreate(configured, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri.TrimEnd('/')
            : null;
    }

    internal static async Task<string> ProbeServerCertificateSha256Async(
        Uri endpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("The certificate endpoint must use HTTPS.", nameof(endpoint));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = new TcpClient();
        await client.ConnectAsync(endpoint.DnsSafeHost, endpoint.IsDefaultPort ? 443 : endpoint.Port,
            timeout.Token);
        X509Certificate2? remoteCertificate = null;
        using var tls = new SslStream(client.GetStream(), false, (_, certificate, _, _) =>
        {
            if (certificate is not null)
                remoteCertificate = new X509Certificate2(certificate);
            return true;
        });
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = endpoint.DnsSafeHost,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, timeout.Token);
            if (remoteCertificate is null)
                throw new AuthenticationException("The control plane did not present a TLS certificate.");
            return Convert.ToHexString(SHA256.HashData(remoteCertificate.RawData)).ToLowerInvariant();
        }
        finally
        {
            remoteCertificate?.Dispose();
        }
    }

    private static ExecutionNodeSummaryResponse Map(ExecutionNode node) => new(
        node.Id, node.ExecutionPoolId, node.Name, node.MachineName, node.OperatingSystem,
        node.Architecture, node.NodeVersion, node.ProtocolVersion,
        node.Status.ToString().ToLowerInvariant(), node.CertificateThumbprint,
        node.CertificateExpiresAt, node.AllocatableCpuCount, node.AllocatableMemoryMb,
        node.AllocatableDiskMb, node.MaximumConcurrentWorkloads, node.LastHeartbeatAt,
        node.Providers.Select(provider => new ExecutionNodeProviderResponse(
            provider.ProviderId, provider.ProviderVersion, provider.BrokerProtocolVersion,
            provider.GuestImageDigest, provider.CertificationSuiteVersion,
            provider.CertificationEvidenceDigest, provider.CertifiedAt, provider.CertificationExpiresAt,
            provider.SupportsBuilderWorkloads, provider.SupportsRuntimeWorkloads, provider.SupportsToolchainBuildWorkloads,
            provider.IsAvailable, provider.UnavailableReason) { SupportsPublicInternet = provider.SupportsPublicInternet }).ToArray(),
        DeserializeLabels(node.LabelsJson),
        IsLocalMachine(node.MachineName, node.OperatingSystem, Environment.MachineName, LocalOperatingSystem()),
        node.WorkPauseReason?.ToString().ToLowerInvariant(),
        OfficeComputePlacement.InstalledBudget(node.ComputeCapacityJson),
        node.WorkspaceBudgetJson is null ? null : JsonSerializer.Deserialize<OfficeWorkspaceBudget>(node.WorkspaceBudgetJson));

    internal static bool IsLocalMachine(
        string machineName,
        string operatingSystem,
        string localMachineName,
        string localOperatingSystem) =>
        string.Equals(machineName, localMachineName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(operatingSystem, localOperatingSystem, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string> DeserializeLabels(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return new Dictionary<string, string>(); }
    }

    private static string SecurityPostureLabels(
        OfficeSecurityPostureReport? posture,
        string existingJson = "{}")
    {
        var labels = DeserializeLabels(existingJson).ToDictionary(item => item.Key, item => item.Value,
            StringComparer.Ordinal);
        foreach (var key in labels.Keys.Where(key => key.StartsWith("csweet.security.", StringComparison.Ordinal)).ToArray())
            labels.Remove(key);
        if (posture is null) return JsonSerializer.Serialize(labels);
        var profile = posture.Profile.Trim().ToLowerInvariant();
        if (profile is not ("baseline" or "hardened" or "development") ||
            posture.EvaluatedAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
            posture.EnabledControls.Count > 64 || posture.MissingControls.Count > 64 ||
            profile == "development" && !posture.DevelopmentAssignmentsAllowed ||
            profile == "hardened" && posture.MissingControls.Count != 0)
            throw new ArgumentException("The Office security posture report is invalid.");
        labels["csweet.security.profile"] = profile;
        labels["csweet.security.mixed-use"] = posture.MixedUseHost ? "true" : "false";
        labels["csweet.security.development-assignments"] = posture.DevelopmentAssignmentsAllowed ? "true" : "false";
        labels["csweet.security.missing-controls"] = posture.MissingControls.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(labels);
    }

    private static ExecutionEnrollmentResponse Map(ExecutionNodeEnrollment enrollment) => new(
        enrollment.Id, enrollment.ExecutionPoolId, enrollment.Status.ToString().ToLowerInvariant(),
        enrollment.ExpiresAt);

    private static ExecutionNodeProvider Map(
        Guid nodeId,
        RegisterOfficeProviderRequest provider,
        DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        ExecutionNodeId = nodeId,
        ProviderId = provider.ProviderId.Trim(),
        ProviderVersion = provider.ProviderVersion.Trim(),
        BrokerProtocolVersion = provider.BrokerProtocolVersion.Trim(),
        GuestImageDigest = provider.GuestImageDigest.Trim().ToLowerInvariant(),
        CertificationSuiteVersion = provider.CertificationSuiteVersion.Trim(),
        CertificationEvidenceDigest = provider.CertificationEvidenceDigest.Trim().ToLowerInvariant(),
        CertifiedAt = provider.CertifiedAt.ToUniversalTime(),
        CertificationExpiresAt = provider.CertificationExpiresAt?.ToUniversalTime(),
        SupportsBuilderWorkloads = provider.SupportsBuilderWorkloads,
        SupportsRuntimeWorkloads = provider.SupportsRuntimeWorkloads,
        SupportsToolchainBuildWorkloads = provider.SupportsToolchainBuildWorkloads,
        SupportsPublicInternet = provider.SupportsPublicInternet,
        IsAvailable = provider.IsAvailable,
        UnavailableReason = string.IsNullOrWhiteSpace(provider.UnavailableReason)
            ? null : provider.UnavailableReason.Trim()[..Math.Min(1024, provider.UnavailableReason.Trim().Length)],
        UpdatedAt = now
    };

    private void SynchronizeProviderInventory(
        ExecutionNode node,
        IReadOnlyList<RegisterOfficeProviderRequest> reportedProviders,
        DateTimeOffset now)
    {
        var reportedKeys = reportedProviders
            .Select(ProviderKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var obsolete in node.Providers.Where(provider =>
                     !reportedKeys.Contains(ProviderKey(provider))).ToArray())
        {
            dbContext.ExecutionNodeProviders.Remove(obsolete);
            node.Providers.Remove(obsolete);
        }

        foreach (var reported in reportedProviders)
        {
            var existing = node.Providers.SingleOrDefault(provider =>
                string.Equals(ProviderKey(provider), ProviderKey(reported), StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                node.Providers.Add(Map(node.Id, reported, now));
                continue;
            }

            existing.ProviderVersion = reported.ProviderVersion.Trim();
            existing.BrokerProtocolVersion = reported.BrokerProtocolVersion.Trim();
            existing.CertificationSuiteVersion = reported.CertificationSuiteVersion.Trim();
            existing.CertificationEvidenceDigest = reported.CertificationEvidenceDigest.Trim().ToLowerInvariant();
            existing.CertifiedAt = reported.CertifiedAt.ToUniversalTime();
            existing.CertificationExpiresAt = reported.CertificationExpiresAt?.ToUniversalTime();
            existing.SupportsBuilderWorkloads = reported.SupportsBuilderWorkloads;
            existing.SupportsRuntimeWorkloads = reported.SupportsRuntimeWorkloads;
            existing.SupportsToolchainBuildWorkloads = reported.SupportsToolchainBuildWorkloads;
            existing.SupportsPublicInternet = reported.SupportsPublicInternet && reported.BrokerProtocolVersion == "1.1" &&
                reported.CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v15-ipv4" or "csweet-hardware-vm-smoke-v16" or "csweet-hardware-vm-smoke-v16-ipv4";
            existing.IsAvailable = reported.IsAvailable;
            existing.UnavailableReason = string.IsNullOrWhiteSpace(reported.UnavailableReason)
                ? null : reported.UnavailableReason.Trim()[..Math.Min(1024, reported.UnavailableReason.Trim().Length)];
            existing.UpdatedAt = now;
        }
    }

    private static string ProviderKey(ExecutionNodeProvider provider) =>
        $"{provider.ProviderId}\n{provider.GuestImageDigest}";

    private static string ProviderKey(RegisterOfficeProviderRequest provider) =>
        $"{provider.ProviderId.Trim()}\n{provider.GuestImageDigest.Trim()}";

    private async Task<ExecutionCapacityActionResponse> SuccessAsync(string message, CancellationToken cancellationToken) =>
        new(true, null, message, await GetOnboardingStatusAsync(cancellationToken));

    private async Task<ExecutionCapacityActionResponse> FailureAsync(string code, string message, CancellationToken cancellationToken) =>
        new(false, code, message, await GetOnboardingStatusAsync(cancellationToken));

    private async Task<LocalOfficeSetupActionResponse> LocalFailureAsync(
        string code,
        string message,
        CancellationToken cancellationToken) =>
        new(false, code, message, null, await GetOnboardingStatusAsync(cancellationToken));

    private static OfficeInstallationLocation? SessionStorage(LocalOfficeSetupSession session) =>
        session.StorageVolumeId is { } id && session.InstallRoot is { } install && session.DataRoot is { } data
            ? new(id, install, data, session.AllocatableDiskMb) : null;

    private static RedeemAssistedOfficeSetupResponse RedeemFailure(string code, string message) =>
        new(false, code, message, null, null, null, null, 0, 0, 0, 0, true);

    private static AssistedOfficePreflightResponse PreflightFailure(string code, string message) =>
        new(false, code, message, null, "none", false);

    private static bool MachineMatches(
        LocalOfficeSetupSession session,
        string machineName,
        string operatingSystem,
        string architecture)
    {
        var expected = Encoding.ASCII.GetBytes(session.MachineBindingHash ?? string.Empty);
        var actual = Encoding.ASCII.GetBytes(MachineBindingHash(machineName, operatingSystem, architecture));
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string RecoveryMessage(string code) => code switch
    {
        "existing_office_detected" =>
            "An existing C-Sweet Office is installed, but this Headquarters database does not recognize its old identity. Reassign it to this Headquarters to continue.",
        "existing_office_active" =>
            "The existing Office still has assignment, authorized workload, or virtual-machine state from the previous Headquarters. Safe reassignment is blocked; remove it only if orphaned work may be destroyed.",
        "reconnect_unsafe" =>
            "The existing Office installation could not be validated for safe reassignment. Remove it before installing a fresh Office.",
        "office_removal_failed" => "Windows could not completely remove the existing Office.",
        _ => "The Office setup did not complete."
    };

    public async Task<ExecutionCapacityOnboardingResponse> RefreshOfficeStorageAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows()) LocalOfficeStorageProbe.GetWindowsVolumes(refresh: true);
        return await GetOnboardingStatusAsync(cancellationToken);
    }

    private LocalOfficeCapacityResponse DetectLocalCapacity(string? volumeId = null, bool refresh = false)
    {
        if (localCapacityProbe is not null)
        {
            var probed = localCapacityProbe.GetCapacity();
            return LocalOfficeCapacityCalculator.ForVolume(probed, volumeId ?? probed.SelectedVolumeId);
        }
        var totalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (totalMemory <= 0) totalMemory = 8L * 1024 * 1024 * 1024;
        if (OperatingSystem.IsWindows())
        {
            var volumes = LocalOfficeStorageProbe.GetWindowsVolumes(refresh).Select(v =>
            {
                var limits = LocalOfficeCapacityCalculator.Calculate(Environment.ProcessorCount, totalMemory, v.FreeBytes, true);
                return v with { Capacity = limits, IsEligible = v.IsEligible && limits.SafeDiskMb >= limits.MinimumDiskMb,
                    UnavailableReason = v.UnavailableReason ?? (limits.SafeDiskMb < limits.MinimumDiskMb ? "Not enough safe free space for Office." : null) };
            }).ToArray();
            var eligible = volumes.Where(v => v.IsEligible &&
                LocalOfficeCapacityCalculator.Calculate(Environment.ProcessorCount, totalMemory, v.FreeBytes, true).IsSupported).ToArray();
            var selected = volumeId ?? eligible.FirstOrDefault(v => v.IsSystemVolume)?.Id ??
                (eligible.Length == 1 ? eligible[0].Id : null);
            var capacity = LocalOfficeCapacityCalculator.Calculate(Environment.ProcessorCount, totalMemory, 0, true)
                with { Volumes = volumes };
            return LocalOfficeCapacityCalculator.ForVolume(capacity, selected);
        }
        long freeDisk;
        try
        {
            var root = Path.GetPathRoot(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
            freeDisk = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (IOException)
        {
            freeDisk = 0;
        }
        return LocalOfficeCapacityCalculator.Calculate(
            Environment.ProcessorCount, totalMemory, freeDisk, LocalOperatingSystem());
    }

    private async Task ExpireLocalSetupSessionsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var expired = await dbContext.LocalOfficeSetupSessions.Where(x => x.ExpiresAt <= now &&
            (x.Status == LocalOfficeSetupSessionStatus.Created ||
             x.Status == LocalOfficeSetupSessionStatus.RecoveryRequired ||
             x.Status == LocalOfficeSetupSessionStatus.RemovalInProgress ||
             (x.RecoveryAction == "upgrade" || x.RecoveryAction == "repair") && (x.Status == LocalOfficeSetupSessionStatus.Redeemed || x.Status == LocalOfficeSetupSessionStatus.Connected))).ToListAsync(cancellationToken);
        if (expired.Count == 0) return;
        foreach (var session in expired)
        {
            if (session.Status == LocalOfficeSetupSessionStatus.Created &&
                session.RecoveryAction is "repair" or "upgrade" && session.AdministratorApprovalRequestedAt is not null &&
                session.PreparationStartedAt is null)
            {
                var claimed = await dbContext.AuditEvents.AnyAsync(x => x.EventType == "office.maintenance.dispatched" &&
                    x.EntityType == nameof(LocalOfficeSetupSession) && x.EntityId == session.Id &&
                    x.OccurredAt >= session.AdministratorApprovalRequestedAt, cancellationToken);
                session.ErrorCode = claimed ? "office_maintenance_start_failed" : "office_maintenance_unavailable";
                session.ErrorMessage = claimed
                    ? "Office Maintenance picked up the request, but Windows setup did not confirm startup before it expired. Check the Windows Application log on this Office for configurator errors."
                    : "The Office maintenance service did not pick up the request before it expired. Check its service status and its connection to Headquarters, then retry.";
            }
            session.Status = LocalOfficeSetupSessionStatus.Expired;
            session.UpdatedAt = now;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ReconcileClaimedLocalSetupSessionsAsync(
        Guid createdByUserId,
        CancellationToken cancellationToken)
    {
        var sessions = await dbContext.LocalOfficeSetupSessions
            .Where(x => x.CreatedByUserId == createdByUserId &&
                x.Status == LocalOfficeSetupSessionStatus.Redeemed &&
                x.ExecutionNodeEnrollmentId != null && x.ExecutionNodeId == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            var enrollment = await dbContext.ExecutionNodeEnrollments.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == session.ExecutionNodeEnrollmentId, cancellationToken);
            if (enrollment?.ExecutionNodeId is not { } nodeId) continue;
            var node = await dbContext.ExecutionNodes.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
            if (node is null) continue;

            var binding = MachineBindingHash(node.MachineName, node.OperatingSystem, node.Architecture);
            if (string.IsNullOrWhiteSpace(session.MachineBindingHash) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(session.MachineBindingHash), Encoding.ASCII.GetBytes(binding)))
            {
                session.Status = LocalOfficeSetupSessionStatus.Failed;
                session.ErrorCode = "assisted_session_mismatch";
                session.ErrorMessage = "The connected Office does not match this assisted setup session.";
                session.UpdatedAt = timeProvider.GetUtcNow();
                await dbContext.SaveChangesAsync(cancellationToken);
                continue;
            }

            session.ExecutionNodeId = node.Id;
            session.Status = LocalOfficeSetupSessionStatus.Connected;
            session.ConnectedAt = enrollment.ClaimedAt ?? timeProvider.GetUtcNow();
            session.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);

            ExecutionCapacityActionResponse approval;
            if (node.Status == ExecutionNodeStatus.PendingApproval)
                approval = await ApproveNodeAsync(node.Id, cancellationToken);
            else if (node.Status == ExecutionNodeStatus.Ready)
                approval = new ExecutionCapacityActionResponse(true, null, "Office is already approved.",
                    await GetOnboardingStatusAsync(cancellationToken));
            else
                approval = new ExecutionCapacityActionResponse(false, "node_not_pending",
                    "The connected Office cannot be approved from this setup session.",
                    await GetOnboardingStatusAsync(cancellationToken));

            if (!approval.Succeeded)
            {
                session.Status = LocalOfficeSetupSessionStatus.Failed;
                session.ErrorCode = approval.ErrorCode;
                session.ErrorMessage = approval.Message;
                session.UpdatedAt = timeProvider.GetUtcNow();
                await dbContext.SaveChangesAsync(cancellationToken);
                continue;
            }

            // Approving a recovered claim clears its bootstrap heartbeat. The session becomes
            // effectively ready only after the approved Office reconnects and heartbeats.
            session.Status = LocalOfficeSetupSessionStatus.Connected;
            session.UpdatedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);
            await auditWriter.WriteAsync("office.local-setup.claim-reconciled",
                nameof(LocalOfficeSetupSession), session.Id,
                "Recovered an assisted Office setup after its exact enrollment was claimed.",
                cancellationToken: cancellationToken);
        }
    }

    internal LocalOfficeSetupSessionResponse Map(
        LocalOfficeSetupSession session,
        string? windowsPackageUrl,
        string? launchUri,
        string? launchMethod = null,
        WindowsSetupProgressDocument? windowsProgress = null)
    {
        if (session.AutomaticUpdate) return MapAutomaticUpdate(session, launchMethod) with { LaunchUri = launchUri };
        if (session.RecoveryAction is "repair" or "upgrade" && session.UpgradeOfficeId is { } target && session.Status == LocalOfficeSetupSessionStatus.Connected &&
            session.CompletedAt is { } completed)
        {
            var office = dbContext.ExecutionNodes.AsNoTracking().SingleOrDefault(x => x.Id == target);
            if (office is { RevokedAt: null, ApprovedAt: not null, LastHeartbeatAt: not null } &&
                office.LastHeartbeatAt > completed && office.LastHeartbeatAt >= timeProvider.GetUtcNow().AddSeconds(-30) &&
                office.CertificateExpiresAt > timeProvider.GetUtcNow() &&
                office.Status is ExecutionNodeStatus.Ready or ExecutionNodeStatus.Draining)
                session.Status = LocalOfficeSetupSessionStatus.Ready;
        }
        var connectionTimedOut = session.RecoveryAction is "repair" or "upgrade" &&
            session.Status == LocalOfficeSetupSessionStatus.Connected && session.CompletedAt is { } finished &&
            timeProvider.GetUtcNow() - finished >= TimeSpan.FromSeconds(90);
        var status = connectionTimedOut ? LocalOfficeSetupSessionStatus.Failed :
            session.RecoveryAction is not ("repair" or "upgrade") && session.Status == LocalOfficeSetupSessionStatus.Connected &&
            session.ExecutionNode is { Status: ExecutionNodeStatus.Ready, LastHeartbeatAt: not null }
            ? LocalOfficeSetupSessionStatus.Ready
            : session.Status;
        (string phaseKey, string phaseName, string message, int percent,
            int? minimumSeconds, int? maximumSeconds) = status switch
        {
            LocalOfficeSetupSessionStatus.Created when session.RecoveryAction is "repair" or "upgrade" =>
                ("maintenance", "Office maintenance", session.AdministratorApprovalRequestedAt is null
                    ? "Review the Office maintenance request."
                    : "Waiting for the installed Office maintenance service to connect to Headquarters.", 0, (int?)null, (int?)null),
            LocalOfficeSetupSessionStatus.Created => ("install", "Administrator approval required",
                "Windows will ask for administrator approval so C-Sweet can create the secure VM runtime.", 0, (int?)null, (int?)null),
            LocalOfficeSetupSessionStatus.Redeemed => ("install", "Preparing your Office",
                "C-Sweet is installing the Office services and preparing the secure runtime images.", 25, (int?)120, (int?)480),
            LocalOfficeSetupSessionStatus.Connected => ("verify", "Running health checks",
                "The Office is connected. C-Sweet is verifying its capacity and secure runtime.", 90, (int?)10, (int?)60),
            LocalOfficeSetupSessionStatus.Ready => ("ready", "Your Office is ready",
                "This Office is connected and healthy.", 100, (int?)0, (int?)0),
            LocalOfficeSetupSessionStatus.RecoveryRequired => ("recovery", "Existing Office found",
                session.ErrorMessage ?? "This Office belongs to a Headquarters database that is no longer available.",
                0, (int?)null, (int?)null),
            LocalOfficeSetupSessionStatus.RemovalInProgress => ("remove", "Removing the existing Office",
                "Windows is removing the old Office services, data, and owned virtual machines.",
                25, (int?)5, (int?)120),
            LocalOfficeSetupSessionStatus.Removed => ("removed", "Office removed",
                "The existing Office was removed. You can now install a fresh Office.",
                100, (int?)0, (int?)0),
            LocalOfficeSetupSessionStatus.Expired => ("install", "Setup session expired",
                session.ErrorMessage ?? "Start again to create a fresh secure setup handoff.", 0, (int?)null, (int?)null),
            LocalOfficeSetupSessionStatus.Revoked => ("install", "Setup session replaced",
                "A newer local setup session replaced this one.", 0, (int?)null, (int?)null),
            LocalOfficeSetupSessionStatus.Failed => ("install", "Setup needs attention",
                session.ErrorMessage ?? "The Office setup did not complete.", 0, (int?)null, (int?)null),
            _ => ("install", "Preparing your Office", "C-Sweet is continuing setup.", 0, (int?)null, (int?)null)
        };
        if ((session.RecoveryAction is "upgrade" or "repair") && status == LocalOfficeSetupSessionStatus.Ready)
        {
            phaseName = "Upgrade installed";
            message = "Verify the Office version and connection, then resume work when ready.";
        }
        var effectiveErrorCode = connectionTimedOut ? "office_connection_not_verified" : session.ErrorCode;
        var effectiveErrorMessage = connectionTimedOut
            ? "Office installation finished, but no fresh authenticated heartbeat verified its connection. Identity and work are retained. Retry connection repair to reconcile the verified server address and certificate."
            : session.ErrorMessage;
        var effectiveRecoveryCanReconnect = session.RecoveryCanReconnect;
        windowsProgress ??= ReadWindowsSetupProgress(session.Id, timeProvider.GetUtcNow());
        // The launcher's generic result callback arrives AFTER its detailed failure file.
        // Keep that same-session evidence without letting an old file revive a terminal session.
        if (windowsProgress is { } progress && progress.JobId == session.Id &&
            status is not (LocalOfficeSetupSessionStatus.Ready or LocalOfficeSetupSessionStatus.Revoked or
                LocalOfficeSetupSessionStatus.Expired or LocalOfficeSetupSessionStatus.Removed) &&
            (status != LocalOfficeSetupSessionStatus.Failed || progress.State == "failed") &&
            (progress.ObservedAt >= session.UpdatedAt ||
             status == LocalOfficeSetupSessionStatus.Failed && progress.State == "failed" &&
             (session.ErrorCode == "office_setup_failed" || session.ErrorCode == progress.ErrorCode) &&
             progress.ObservedAt >= (session.RedeemedAt ?? session.CreatedAt)))
        {
            phaseKey = progress.PhaseKey;
            phaseName = progress.PhaseDisplayName;
            message = progress.Message;
            percent = progress.PercentComplete;
            minimumSeconds = progress.EstimatedRemainingMinimumSeconds;
            maximumSeconds = progress.EstimatedRemainingMaximumSeconds;
            if (progress.State == "failed")
            {
                effectiveErrorCode = progress.ErrorCode ?? effectiveErrorCode;
                effectiveErrorMessage = progress.ErrorMessage ?? effectiveErrorMessage;
                if (effectiveErrorCode is "existing_office_detected" or "existing_office_active" or
                    "reconnect_unsafe" or "office_removal_failed")
                    effectiveErrorMessage = RecoveryMessage(effectiveErrorCode);
                if (session.RecoveryAction is not ("upgrade" or "repair") && effectiveErrorCode is ("existing_office_detected" or "existing_office_active" or
                    "reconnect_unsafe" or "office_removal_failed"))
                {
                    status = LocalOfficeSetupSessionStatus.RecoveryRequired;
                    phaseKey = "recovery";
                    phaseName = effectiveErrorCode == "office_removal_failed"
                        ? "Office removal needs attention"
                        : "Existing Office found";
                    effectiveRecoveryCanReconnect = effectiveErrorCode == "existing_office_detected";
                }
                else
                {
                    status = LocalOfficeSetupSessionStatus.Failed;
                    phaseName = progress.PhaseKey == "certify-runtime"
                        ? "Office runtime verification failed"
                        : "Setup needs attention";
                }
                message = progress.PhaseKey == "certify-runtime"
                    ? "The Office runtime did not pass its installation checks. Review the diagnostic details below. Retrying the same package may fail again; a corrected Office package may be needed."
                    : effectiveErrorMessage ?? progress.Message;
                minimumSeconds = null;
                maximumSeconds = null;
            }
            else if (progress.State == "restart-required")
            {
                phaseName = "Windows restart required";
                message = "Restart this computer, then reopen C-Sweet. Office setup will resume automatically.";
            }
            else if (progress.State == "completed" && status == LocalOfficeSetupSessionStatus.Redeemed)
            {
                if (timeProvider.GetUtcNow() - progress.ObservedAt >= TimeSpan.FromSeconds(90))
                {
                    status = LocalOfficeSetupSessionStatus.Failed;
                    phaseKey = "connect";
                    phaseName = "Secure connection did not complete";
                    message = "The Office finished installing but did not complete its secure connection. Start again to retry setup.";
                    percent = 0;
                    minimumSeconds = null;
                    maximumSeconds = null;
                }
                else
                {
                    phaseKey = "connect";
                    phaseName = "Connecting securely";
                    message = "The Office services and runtime images are ready. C-Sweet is waiting for the secure connection.";
                    percent = Math.Max(85, percent);
                    minimumSeconds = 5;
                    maximumSeconds = 60;
                }
            }
        }
        else if (session.RecoveryAction is not ("upgrade" or "repair") && status == LocalOfficeSetupSessionStatus.Redeemed &&
                 session.RedeemedAt is { } redeemedAt &&
                 timeProvider.GetUtcNow() - redeemedAt >= TimeSpan.FromSeconds(45))
        {
            status = LocalOfficeSetupSessionStatus.Failed;
            phaseKey = "install";
            phaseName = "Secure runtime preparation stopped";
            message = "Windows setup did not report progress after administrator approval. Start again to create a fresh setup session.";
            percent = 0;
            minimumSeconds = null;
            maximumSeconds = null;
        }
        return new LocalOfficeSetupSessionResponse(session.Id,
            status.ToString().ToLowerInvariant(), phaseKey, phaseName, message, percent,
            session.ExpiresAt, session.AllocatableCpuCount, session.AllocatableMemoryMb,
            session.AllocatableDiskMb, session.MaximumConcurrentWorkloads,
            windowsPackageUrl, launchUri, effectiveErrorCode, effectiveErrorMessage,
            minimumSeconds, maximumSeconds, launchMethod,
            session.AdministratorApprovalRequestedAt, session.RecoveryAction,
            effectiveRecoveryCanReconnect, session.UpgradeOfficeId, session.ExecutionNodeId,
            StorageVolumeId: session.StorageVolumeId, InstallRoot: session.InstallRoot, DataRoot: session.DataRoot);
    }

    private string LocalSetupLaunchUri(LocalOfficeSetupSession session, string handoff)
    {
        var certificateParameter = string.IsNullOrWhiteSpace(session.ControlPlaneCertificateSha256)
            ? string.Empty
            : $"&certificate={session.ControlPlaneCertificateSha256}";
        var bootstrapOrigin = LocalSetupLaunchMethod(session) == "server" ? LocalSetupBootstrapOrigin(session.ControlPlaneOrigin) : session.ControlPlaneOrigin;
        var automatic = session.AutomaticUpdate
            ? $"&automatic=true&version={Uri.EscapeDataString(session.TargetVersion!)}&localSource={session.UseLocalUpdateSource.ToString().ToLowerInvariant()}" : "";
        var compute = session.RecoveryAction == "repair" && session.ComputeReservationBusinessId != null ? "&reassignCompute=true" : "";
        return $"csweet-office://enroll/v1?session={session.Id:D}&origin={Uri.EscapeDataString(bootstrapOrigin)}{certificateParameter}{(session.UpgradeOfficeId is not null && session.RecoveryAction is "upgrade" or "repair" or "remove" ? $"&office={session.UpgradeOfficeId:D}&operation={session.RecoveryAction}" : "")}{automatic}{compute}#handoff={handoff}";
    }

    private string LocalSetupBootstrapOrigin(string fallback)
    {
        var configured = appConfiguration?["CSweet:ExecutionGateway:BootstrapUrl"]?.Trim().TrimEnd('/');
        return DevelopmentLauncherConfigured &&
            Uri.TryCreate(configured, UriKind.Absolute, out var uri) && uri.IsLoopback &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri.AbsoluteUri.TrimEnd('/')
                : fallback;
    }

    public async Task<string?> ClaimOfficeMaintenanceAsync(Guid officeId, string thumbprint, string serialNumber,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var node = await dbContext.ExecutionNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == officeId, cancellationToken);
        if (node is null || node.ApprovedAt is null || node.RevokedAt is not null || node.Status == ExecutionNodeStatus.Revoked ||
            node.CertificateExpiresAt is null || node.CertificateExpiresAt <= now || string.IsNullOrWhiteSpace(thumbprint) || string.IsNullOrWhiteSpace(serialNumber) ||
            !string.Equals(NormalizeHex(node.CertificateThumbprint), NormalizeHex(thumbprint), StringComparison.Ordinal) ||
            !string.Equals(NormalizeHex(node.CertificateSerialNumber), NormalizeHex(serialNumber), StringComparison.Ordinal)) return null;
        var session = await dbContext.LocalOfficeSetupSessions.Where(x => x.UpgradeOfficeId == officeId &&
            (x.RecoveryAction == "repair" || x.RecoveryAction == "upgrade") && x.Status == LocalOfficeSetupSessionStatus.Created &&
            !x.UseLocalUpdateSource &&
            x.AdministratorApprovalRequestedAt != null && x.ExpiresAt > now).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (session is null) return null;
        if (session.AutomaticUpdate && (session.PreparationStartedAt is not null || session.CancellationRequestedAt is not null ||
            !Version.TryParse(node.NodeVersion, out var installed) || installed < SignedUpdateMinimumVersion)) return null;
        var handoff = Base64Url(RandomNumberGenerator.GetBytes(32));
        session.HandoffSecretHash = Hash(handoff);
        session.UpdatedAt = now;
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return null; }
        await auditWriter.WriteAsync("office.maintenance.dispatched", nameof(LocalOfficeSetupSession), session.Id,
            $"Delivered the authorized maintenance request to Office {officeId}.", cancellationToken: cancellationToken);
        return LocalSetupLaunchUri(session, handoff);
    }

    private string LocalSetupLaunchMethod(LocalOfficeSetupSession session)
    {
        // Maintenance has its own certificate recovery channel, independent of the workload service.
        if (session.RecoveryAction is "repair" or "upgrade") return "agent";
        return DevelopmentLauncherConfigured && MachineMatches(session, Environment.MachineName, "windows",
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()) ? "server" : "protocol";
    }

    private async Task<bool> MaintenanceReadyAsync(LocalOfficeSetupSession session, CancellationToken cancellationToken) =>
        session.AutomaticUpdate
            ? session.UpdatePhase == "installing" && session.PreparationReadyAt is not null && session.CancellationRequestedAt is null &&
                session.UpdatedAt > timeProvider.GetUtcNow().Add(AssistedSetupLifetime.Negate()) &&
                await CanUpgradeOfficeAsync(session.UpgradeOfficeId, cancellationToken)
            : session.RecoveryAction == "repair" ? await CanRepairOfficeAsync(session.UpgradeOfficeId, cancellationToken)
                : await CanUpgradeOfficeAsync(session.UpgradeOfficeId, cancellationToken);

    internal async Task<bool> CanRepairOfficeAsync(Guid? officeId, CancellationToken cancellationToken = default)
    {
        if (officeId is null) return false;
        var node = await dbContext.ExecutionNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == officeId, cancellationToken);
        if (node is null || !string.Equals(node.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            node.ApprovedAt is null || node.RevokedAt is not null ||
            node.Status is not (ExecutionNodeStatus.Ready or ExecutionNodeStatus.Offline or ExecutionNodeStatus.Draining)) return false;
        // A stale heartbeat or expired certificate is precisely what repair must be able to fix.
        // The elevated helper independently checks local work before stopping either service.
        return !await dbContext.ExecutionWorkloadAssignments.AnyAsync(x => x.ExecutionNodeId == officeId &&
            (x.Status == ExecutionAssignmentStatus.Pending || x.Status == ExecutionAssignmentStatus.Assigned ||
             x.Status == ExecutionAssignmentStatus.Starting || x.Status == ExecutionAssignmentStatus.Running ||
             x.Status == ExecutionAssignmentStatus.Stopping), cancellationToken);
    }

    internal async Task<bool> CanUpgradeOfficeAsync(Guid? officeId, CancellationToken cancellationToken = default)
    {
        if (officeId is null) return false;
        var node = await dbContext.ExecutionNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == officeId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (node is null || !string.Equals(node.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase) ||
            node.Status != ExecutionNodeStatus.Draining || node.ApprovedAt is null || node.RevokedAt is not null ||
            node.CertificateExpiresAt is null || node.CertificateExpiresAt <= now || node.LastHeartbeatAt is null || node.LastHeartbeatAt < now.AddSeconds(-30)) return false;
        return !await HasPoweredWorkspaceAsync(officeId, cancellationToken) &&
            !await HasUnsettledOfficeComputeAsync(officeId, cancellationToken) &&
            !await dbContext.ExecutionAssignmentAttempts.AnyAsync(x => x.ExecutionNodeId == officeId && x.StoppedAt == null, cancellationToken) &&
            !await dbContext.ExecutionWorkloadAssignments.AnyAsync(x => x.ExecutionNodeId == officeId &&
            (x.Status == ExecutionAssignmentStatus.Pending || x.Status == ExecutionAssignmentStatus.Assigned ||
             x.Status == ExecutionAssignmentStatus.Starting || x.Status == ExecutionAssignmentStatus.Running ||
             x.Status == ExecutionAssignmentStatus.Stopping), cancellationToken);
    }

    private bool DevelopmentLauncherConfigured => OperatingSystem.IsWindows() &&
        fleetOptions?.Value.WindowsDevelopmentLauncherScript is { Length: > 0 } launcher &&
        Path.IsPathFullyQualified(launcher) && File.Exists(launcher);

    private bool TryReadLaunchHandoff(
        string value,
        LocalOfficeSetupSession session,
        out string handoff)
    {
        handoff = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "csweet-office", StringComparison.Ordinal) ||
            !string.Equals(uri.Host, "enroll", StringComparison.Ordinal) ||
            !string.Equals(uri.AbsolutePath, "/v1", StringComparison.Ordinal) ||
            !Guid.TryParse(QueryValue(uri, "session"), out var requestedSessionId) ||
            requestedSessionId != session.Id ||
            !string.Equals(QueryValue(uri, "origin"), LocalSetupLaunchMethod(session) == "server" ? LocalSetupBootstrapOrigin(session.ControlPlaneOrigin) : session.ControlPlaneOrigin,
                StringComparison.Ordinal) ||
            !uri.Fragment.StartsWith("#handoff=", StringComparison.Ordinal))
            return false;
        handoff = Uri.UnescapeDataString(uri.Fragment["#handoff=".Length..]);
        if (string.IsNullOrWhiteSpace(handoff) || handoff.Length > 256) return false;
        var expected = Encoding.ASCII.GetBytes(session.HandoffSecretHash);
        var actual = Encoding.ASCII.GetBytes(Hash(handoff));
        return expected.Length == actual.Length &&
            CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string? QueryValue(Uri uri, string name)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (string.Equals(Uri.UnescapeDataString(pair[0]), name, StringComparison.Ordinal))
                return pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
        }
        return null;
    }

    private DevelopmentLaunchResult TryStartWindowsDevelopmentSetup(Guid sessionId, string launchUri)
    {
        var launcher = fleetOptions!.Value.WindowsDevelopmentLauncherScript!;
        var bootstrap = fleetOptions.Value.WindowsDevelopmentOfficeBootstrapScript!;
        string? handoffPath = null;
        try
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localData))
                return new(false, "local_setup_storage_unavailable",
                    "C-Sweet could not create the protected Windows setup handoff.");
            var setupRoot = Path.Combine(localData, "CSweet", "Setup");
            Directory.CreateDirectory(setupRoot);
            handoffPath = Path.Combine(setupRoot, $"office-handoff-{sessionId:N}.secret");
            File.WriteAllText(handoffPath, launchUri, new UTF8Encoding(false));
            File.SetAttributes(handoffPath, FileAttributes.Hidden | FileAttributes.Temporary);

            var powerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = powerShell,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            foreach (var argument in new[]
            {
                "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                "-File", launcher, "-HandoffInputPath", handoffPath
            }) startInfo.ArgumentList.Add(argument);
            if (!string.IsNullOrWhiteSpace(bootstrap))
            {
                startInfo.ArgumentList.Add("-OfficeBootstrapScript");
                startInfo.ArgumentList.Add(bootstrap);
            }
            using var process = Process.Start(startInfo);
            if (process is null)
                throw new InvalidOperationException("Windows did not start the elevated Office setup process.");
            return new(true, null, null);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            DeleteTransientHandoff(handoffPath);
            return new(false, "administrator_approval_cancelled",
                "Administrator approval was cancelled. Try again when you are ready.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
                                           UnauthorizedAccessException or InvalidOperationException)
        {
            DeleteTransientHandoff(handoffPath);
            return new(false, "windows_setup_launch_failed",
                $"C-Sweet could not start Windows setup: {exception.Message}");
        }
    }

    private static void DeleteTransientHandoff(string? path)
    {
        try { if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) File.Delete(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private sealed record DevelopmentLaunchResult(bool Started, string? ErrorCode, string? ErrorMessage);

    private static WindowsSetupProgressDocument? ReadWindowsSetupProgress(Guid sessionId, DateTimeOffset now)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(commonData)) return null;
            var setupRoot = Path.GetFullPath(Path.Combine(commonData, "CSweet", "Setup"));
            var path = Path.GetFullPath(Path.Combine(setupRoot,
                $"windows-isolation-{sessionId:N}.json"));
            if (!path.StartsWith(setupRoot + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                return null;
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > 64 * 1024) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var progress = JsonSerializer.Deserialize<WindowsSetupProgressDocument>(stream,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (progress is null || progress.SchemaVersion != 1 || progress.JobId != sessionId ||
                progress.State is not ("running" or "restart-required" or "completed" or "failed") ||
                string.IsNullOrWhiteSpace(progress.PhaseKey) || progress.PhaseKey.Length > 64 ||
                string.IsNullOrWhiteSpace(progress.PhaseDisplayName) || progress.PhaseDisplayName.Length > 160 ||
                string.IsNullOrWhiteSpace(progress.Message) || progress.Message.Length > 512 ||
                progress.PercentComplete is < 0 or > 100 ||
                progress.ErrorCode?.Length > 128 || progress.ErrorMessage?.Length > 2048)
                return null;
            progress.EstimatedRemainingMinimumSeconds = ClampEta(progress.EstimatedRemainingMinimumSeconds);
            progress.EstimatedRemainingMaximumSeconds = ClampEta(progress.EstimatedRemainingMaximumSeconds);
            progress.ObservedAt = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            if (IsInterruptedWindowsSetupProgress(progress.State, progress.ObservedAt, now,
                    IsWindowsSetupOwnerAlive(progress.OwnerProcessId, progress.ObservedAt)))
            {
                progress.State = "failed";
                progress.PhaseKey = "setup-interrupted";
                progress.PhaseDisplayName = "Office setup was interrupted";
                progress.Message = "The Windows setup process stopped before completion. Start the Office setup again.";
                progress.PercentComplete = 0;
                progress.EstimatedRemainingMinimumSeconds = null;
                progress.EstimatedRemainingMaximumSeconds = null;
                progress.ErrorCode = "office_setup_interrupted";
                progress.ErrorMessage = "No live Windows setup process owns this progress record.";
            }
            return progress;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static int? ClampEta(int? value) => value is null ? null : Math.Clamp(value.Value, 0, 86_400);

    internal static bool IsInterruptedWindowsSetupProgress(
        string state,
        DateTimeOffset observedAt,
        DateTimeOffset now,
        bool ownerAlive) =>
        state == "running" && !ownerAlive && now - observedAt >= TimeSpan.FromSeconds(30);

    internal static bool IsWindowsSetupOwnerAlive(int ownerProcessId, DateTimeOffset progressWrittenAt)
    {
        if (ownerProcessId <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(ownerProcessId);
            return IsWindowsSetupOwnerAlive(() => process.HasExited, () => process.StartTime, progressWrittenAt);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    internal static bool IsWindowsSetupOwnerAlive(Func<bool> hasExited, Func<DateTime> startTime,
        DateTimeOffset progressWrittenAt)
    {
        try
        {
            // Recovery can reuse a progress file. Check the current write for PID recycling.
            return !hasExited() && startTime().ToUniversalTime() <= progressWrittenAt.UtcDateTime.AddSeconds(5);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 5)
        {
            // The PID was found. Windows can deny either process query for a SYSTEM-owned installer.
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    internal sealed class WindowsSetupProgressDocument
    {
        public int SchemaVersion { get; set; }
        public Guid JobId { get; set; }
        public string State { get; set; } = string.Empty;
        public string PhaseKey { get; set; } = string.Empty;
        public string PhaseDisplayName { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public int PercentComplete { get; set; }
        public int? EstimatedRemainingMinimumSeconds { get; set; }
        public int? EstimatedRemainingMaximumSeconds { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public int OwnerProcessId { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
        public DateTimeOffset ObservedAt { get; set; }
    }

    private static void ValidateClaim(ClaimOfficeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EnrollmentToken) || request.EnrollmentToken.Length > 256 ||
            string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 160 ||
            string.IsNullOrWhiteSpace(request.MachineName) || request.MachineName.Length > 255 ||
            string.IsNullOrWhiteSpace(request.OperatingSystem) || request.OperatingSystem.Length > 32 ||
            string.IsNullOrWhiteSpace(request.Architecture) || request.Architecture.Length > 32 ||
            !Version.TryParse(request.OfficeVersion, out _) || request.ProtocolVersion != CurrentProtocolVersion ||
            request.AllocatableCpuCount < 1 || request.AllocatableMemoryMb < 128 ||
            request.AllocatableDiskMb < 64 || request.MaximumConcurrentWorkloads < 1 ||
            request.CertificateExpiresAt <= DateTimeOffset.UtcNow ||
            request.CertificateSigningRequestPem.Length is < 100 or > 16 * 1024 ||
            !request.CertificateSigningRequestPem.Contains("BEGIN CERTIFICATE REQUEST", StringComparison.Ordinal) ||
            request.Providers.Count is < 1 or > 16)
            throw new ArgumentException("The execution-node enrollment request is invalid.", nameof(request));
        if (request.Providers.Any(provider =>
                string.IsNullOrWhiteSpace(provider.ProviderId) || provider.ProviderId.Length > 100 ||
                provider.ProviderVersion.Length > 64 || provider.BrokerProtocolVersion.Length > 32 ||
                provider.CertificationSuiteVersion.Length > 128 ||
                provider.UnavailableReason?.Length > 1024 ||
                provider.IsAvailable && (!IsSha256(provider.GuestImageDigest) ||
                    !IsSha256(provider.CertificationEvidenceDigest) ||
                    provider.BrokerProtocolVersion is not ("1.0" or "1.1") ||
                    string.IsNullOrWhiteSpace(provider.CertificationSuiteVersion))))
            throw new ArgumentException("The execution-node provider inventory is invalid.", nameof(request));
    }

    private static bool IsSupportedLocalPlatform() =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private static string LocalOperatingSystem() => OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unsupported";

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string MachineBindingHash(
        string machineName,
        string operatingSystem,
        string architecture) => Hash(string.Join('\n',
            machineName.Trim().ToUpperInvariant(),
            operatingSystem.Trim().ToLowerInvariant(),
            architecture.Trim().ToLowerInvariant()));

    private static string? NormalizeOptionalSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = new string(value.Where(Uri.IsHexDigit).Select(char.ToLowerInvariant).ToArray());
        return normalized.Length == 64 ? normalized : null;
    }

    private static string Base64Url(byte[] value) => Convert.ToBase64String(value)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string NormalizeHex(string value) =>
        new(value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());

    internal static string NormalizeDigest(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var normalized = value.Trim().ToLowerInvariant();
        return normalized.StartsWith("sha256:", StringComparison.Ordinal) ? normalized : $"sha256:{normalized}";
    }

    internal static bool IsSha256(string value) => value.Length == 71 &&
        value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private sealed record DefaultPools(Guid BuildPoolId, Guid RuntimePoolId, Guid EnrollmentPoolId);
}
