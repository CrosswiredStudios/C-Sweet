namespace CSweet.Contracts.Setup;

public sealed record ExecutionCapacityOnboardingResponse(
    string SelectedMode,
    bool IsReady,
    int ReadyNodeCount,
    int PendingNodeCount,
    bool CanInstallLocalNode,
    string LocalOperatingSystem,
    string LocalArchitecture,
    string Summary,
    ExecutionEnrollmentResponse? ActiveEnrollment,
    IReadOnlyList<ExecutionNodeSummaryResponse> Nodes,
    IReadOnlyList<ExecutionCapacityCheckResponse> Checks,
    IReadOnlyList<ExecutionCapacityCheckResponse>? LocalPrerequisites = null,
    OfficePackageLinksResponse? Packages = null,
    LocalExecutionNodeProvisioningProgressResponse? LocalProvisioning = null,
    LocalOfficeCapacityResponse? LocalCapacity = null,
    LocalOfficeSetupSessionResponse? LocalSetupSession = null);

public sealed record LocalOfficeCapacityResponse(
    bool IsSupported,
    string? UnavailableReason,
    int TotalCpuCount,
    int TotalMemoryMb,
    int FreeDiskMb,
    int ReservedCpuCount,
    int ReservedMemoryMb,
    int ReservedDiskMb,
    int SafeCpuCount,
    int SafeMemoryMb,
    int SafeDiskMb,
    int MinimumCpuCount,
    int MinimumMemoryMb,
    int MinimumDiskMb,
    IReadOnlyList<LocalOfficeResourcePresetResponse> Presets,
    IReadOnlyList<LocalOfficeVolumeResponse>? Volumes = null,
    string? SelectedVolumeId = null);

public sealed record LocalOfficeVolumeResponse(
    string Id, string MountPath, string Label, string FileSystem,
    long TotalBytes, long FreeBytes, bool IsSystemVolume, bool IsEligible,
    string? UnavailableReason, string InstallRoot, string DataRoot, LocalOfficeCapacityResponse? Capacity = null);

public sealed record LocalOfficeResourcePresetResponse(
    string Key,
    string DisplayName,
    int PercentOfSafeCapacity,
    int CpuCount,
    int MemoryMb,
    int DiskMb);

public sealed record CreateLocalOfficeSetupSessionRequest(
    string PresetKey,
    int AllocatableCpuCount,
    int AllocatableMemoryMb,
    int AllocatableDiskMb,
    Guid? UpgradeOfficeId = null,
    bool Repair = false,
    bool AutomaticUpdate = false,
    string? TargetVersion = null,
    bool UseLocalSource = false,
    string? StorageVolumeId = null,
    OfficeWorkspaceBudget? WorkspaceBudget = null,
    Guid? RecoverComputeForBusinessId = null);

public sealed record OfficeWorkspaceBudget(int CpuCount, int MemoryMiB, int DiskMiB)
{
    public bool Fits(int cpu, int memory, int disk) => CpuCount >= 2 && MemoryMiB >= 2048 && DiskMiB >= 20480 &&
        CpuCount <= cpu && MemoryMiB <= memory && DiskMiB <= disk;

    public static OfficeWorkspaceBudget? Suggested(int cpu, int memory, int disk)
    {
        // Prefer two whole standard workspaces when there is also room for a separate
        // employee workload partition (at least a Small Office's minimum disk).
        var workspaceDisk = Math.Max(20480, disk / 2);
        if (cpu / 2 >= 4 && memory / 2 >= 4096 && disk - 40960 >= 32768)
            workspaceDisk = Math.Max(workspaceDisk, 40960);
        var budget = new OfficeWorkspaceBudget(Math.Max(2, cpu / 2), Math.Max(2048, memory / 2), workspaceDisk);
        return budget.Fits(cpu - 1, memory - 128, disk - 64) ? budget : null;
    }
}

public sealed record LaunchLocalOfficeSetupRequest(string LaunchUri);

public sealed record SelectLocalOfficeRecoveryRequest(string Action);

public sealed record LocalOfficeSetupSessionResponse(
    Guid Id,
    string State,
    string PhaseKey,
    string PhaseDisplayName,
    string Message,
    int PercentComplete,
    DateTimeOffset ExpiresAt,
    int AllocatableCpuCount,
    int AllocatableMemoryMb,
    int AllocatableDiskMb,
    int MaximumConcurrentWorkloads,
    string? WindowsPackageUrl,
    string? LaunchUri,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    int? EstimatedRemainingMinimumSeconds = null,
    int? EstimatedRemainingMaximumSeconds = null,
    string? LaunchMethod = null,
    DateTimeOffset? AdministratorApprovalRequestedAt = null,
    string RecoveryAction = "none",
    bool RecoveryCanReconnect = false,
    Guid? UpgradeOfficeId = null,
    Guid? ConnectedOfficeId = null,
    bool AutomaticUpdate = false,
    string? TargetVersion = null,
    bool ResumeAfterUpdate = false,
    DateTimeOffset? StopStartedAt = null,
    IReadOnlyList<OfficeUpdateJobResponse>? UpdateJobs = null,
    bool CanCancelUpdate = false,
    string? StorageVolumeId = null,
    string? InstallRoot = null,
    string? DataRoot = null);

public sealed record OfficeUpdateJobResponse(Guid AssignmentId, string Name, string Kind, string State);

public sealed record LocalOfficeSetupActionResponse(
    bool Succeeded,
    string? ErrorCode,
    string Message,
    LocalOfficeSetupSessionResponse? Session,
    ExecutionCapacityOnboardingResponse Status);

public sealed record LocalExecutionNodeProvisioningProgressResponse(
    Guid JobId,
    string Platform,
    string State,
    string PhaseKey,
    string PhaseDisplayName,
    string Message,
    int PercentComplete,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    bool RequiresRestart,
    string? ErrorCode,
    string? ErrorMessage,
    int? EstimatedRemainingMinimumSeconds = null,
    int? EstimatedRemainingMaximumSeconds = null);

public sealed record OfficePackageLinksResponse(
    string ReleaseManifestUrl,
    string? WindowsPackageOverrideUrl,
    string? LinuxPackageOverrideUrl,
    string? MacOsPackageOverrideUrl,
    string? ControlPlaneUrl,
    bool CanLaunchLocalUpgrade = false,
    string? ControlPlaneCertificateSha256 = null)
{
    public string? InstallerFor(string platform) => platform switch
    {
        "windows" => WindowsPackageOverrideUrl,
        "linux" => LinuxPackageOverrideUrl,
        "macos" => MacOsPackageOverrideUrl,
        _ => null
    };
}

public sealed record SelectExecutionOnboardingModeRequest(string Mode);
public sealed record ExecutionEnrollmentResponse(
    Guid Id,
    Guid ExecutionPoolId,
    string Status,
    DateTimeOffset ExpiresAt,
    string? EnrollmentToken = null,
    string? EnrollmentReceipt = null);

public sealed record ExecutionNodeSummaryResponse(
    Guid Id,
    Guid ExecutionPoolId,
    string Name,
    string MachineName,
    string OperatingSystem,
    string Architecture,
    string NodeVersion,
    string ProtocolVersion,
    string Status,
    string CertificateThumbprint,
    DateTimeOffset? CertificateExpiresAt,
    int AllocatableCpuCount,
    int AllocatableMemoryMb,
    int AllocatableDiskMb,
    int MaximumConcurrentWorkloads,
    DateTimeOffset? LastHeartbeatAt,
    IReadOnlyList<ExecutionNodeProviderResponse> Providers,
    IReadOnlyDictionary<string, string> Labels,
    bool IsLocalMachine = false,
    string? WorkPauseReason = null,
    OfficeWorkspaceBudget? InstalledWorkspaceBudget = null,
    OfficeWorkspaceBudget? WorkspaceBudget = null,
    Guid? EnrollmentId = null,
    bool IsReadyForPlacement = false);

public sealed record ExecutionNodeProviderResponse(
    string ProviderId,
    string ProviderVersion,
    string BrokerProtocolVersion,
    string GuestImageDigest,
    string CertificationSuiteVersion,
    string CertificationEvidenceDigest,
    DateTimeOffset CertifiedAt,
    DateTimeOffset? CertificationExpiresAt,
    bool SupportsBuilderWorkloads,
    bool SupportsRuntimeWorkloads,
    bool SupportsToolchainBuildWorkloads,
    bool IsAvailable,
    string? UnavailableReason)
{
    public bool SupportsPublicInternet { get; init; }
    public bool SupportsPublicInternetIpv6 => SupportsPublicInternet && CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v16";
}

public sealed record ExecutionCapacityCheckResponse(
    string Key,
    string DisplayName,
    string Status,
    string Message,
    string? Remediation = null);

public sealed record ExecutionCapacityActionResponse(
    bool Succeeded,
    string? ErrorCode,
    string Message,
    ExecutionCapacityOnboardingResponse Status,
    ExecutionEnrollmentResponse? Enrollment = null);

public sealed record ExecutionPoolResponse(
    Guid Id,
    string Name,
    bool IsDefaultBuildPool,
    bool IsDefaultRuntimePool,
    bool IsEnabled,
    int MaximumActiveWorkloads,
    int ReadyNodeCount,
    int NodeCount,
    int ActiveAssignmentCount,
    IReadOnlyDictionary<string, string> RequiredLabels,
    IReadOnlyList<string> AllowedBusinessIds);
