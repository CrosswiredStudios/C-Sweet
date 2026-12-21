using System.Globalization;
using System.Text.Json;
using CSweet.AgentBroker;
using CSweet.Application.Setup;
using CSweet.Application.SourceControl;
using CSweet.Office.Contracts.Workloads;
using CSweet.ExecutionArtifacts;
using CSweet.Office.Contracts.Guest;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.SourceControl;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CSweet.Infrastructure.Setup;

public sealed class ExecutionBrokerLimitsOptions
{
    public const string SectionName = "CSweet:ExecutionBroker:Limits";
    public int MaximumRequestCount { get; set; } = 100_000;
    public int MaximumRequestBodyBytes { get; set; } = 16 * 1024 * 1024;
    public int MaximumResponseBodyBytes { get; set; } = 16 * 1024 * 1024;
    public int MaximumFrameBytes { get; set; } = 16 * 1024 * 1024;
}

/// <summary>Terminates all guest broker sessions centrally after node tunnel authorization.</summary>
public sealed class ExecutionBrokerSessionRunner(
    CSweetDbContext dbContext,
    IAgentBrokerOperationHandler runtimeOperations,
    IAgentArtifactStore artifacts,
    IBuilderArtifactResultStore builderResults,
    IBuilderArtifactResultPublisher builderPublisher,
    ITrustedSourceControlHostClient sourceControlHost,
    ArtifactStoreOptions artifactOptions,
    ExecutionBrokerLimitsOptions brokerLimits,
    IOptions<WorkspaceSyncTransferOptions> workspaceSyncOptions,
    TimeProvider timeProvider,
    ILogger<ExecutionBrokerSessionRunner> logger) : IExecutionBrokerSessionRunner
{
    public async Task<ExecutionBrokerSessionOutcome> RunAsync(
        Guid assignmentId,
        Stream duplexStream,
        CancellationToken cancellationToken = default)
    {
        var assignment = await dbContext.ExecutionWorkloadAssignments
            .Include(x => x.AgentBuildJob)!.ThenInclude(x => x!.PackageVersion)!.ThenInclude(x => x!.PackageSource)
            .Include(x => x.AgentRuntimeInstance)
            .SingleOrDefaultAsync(x => x.Id == assignmentId, cancellationToken)
            ?? throw new InvalidDataException("The tunnel assignment does not exist.");
        if (assignment.WorkloadKind == ExecutionWorkloadKind.Builder)
            await RunBuilderAsync(assignment, duplexStream, cancellationToken);
        else if (assignment.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild)
            await RunToolchainBuildAsync(assignment, duplexStream, cancellationToken);
        else
            return await RunRuntimeAsync(assignment, duplexStream, cancellationToken);
        return ExecutionBrokerSessionOutcome.Completed;
    }

    private async Task<ExecutionBrokerSessionOutcome> RunRuntimeAsync(
        ExecutionWorkloadAssignment assignment,
        Stream stream,
        CancellationToken cancellationToken)
    {
        var workload = JsonSerializer.Deserialize<RuntimeWorkloadSpecification>(assignment.SpecificationJson)
            ?? throw new InvalidDataException("The runtime workload specification is empty.");
        if (!await RuntimeInternetGrant.IsCurrentAsync(dbContext, assignment.SpecificationJson, cancellationToken))
            throw new UnauthorizedAccessException("The runtime internet grant is no longer current.");
        // The node opens its tunnel before the WorkerHost call that submitted the assignment
        // returns. Do not permit the guest MCP handshake to race the durable runtime transition.
        if (!await WaitForRuntimeStartupAsync(workload.WorkloadId, cancellationToken))
            return ExecutionBrokerSessionOutcome.RuntimeNoLongerStarting;
        var grant = new AgentBrokerGrant(
            workload.WorkloadId,
            workload.BrokerLease.ChannelId,
            workload.Identity.InstallationId,
            workload.GuestImage.Digest,
            workload.Artifact.Digest,
            workload.BrokerLease.ProtocolVersion,
            workload.BrokerLease.BootToken,
            workload.BrokerLease.ExpiresAt,
            new HashSet<string>(StringComparer.Ordinal) { "mcp.runtime", "git.runtime" },
            brokerLimits.MaximumRequestCount,
            brokerLimits.MaximumRequestBodyBytes,
            brokerLimits.MaximumResponseBodyBytes,
            brokerLimits.MaximumFrameBytes);
        var boot = CreateRuntimeBootConfiguration(workload, brokerLimits.MaximumFrameBytes);
        var start = new StartCommand
        {
            WorkloadKind = (int)WorkloadKind.Runtime,
            MaximumLogBytes = workload.ResourceLimits.MaximumLogBytes
        };
        start.Entrypoint.AddRange(workload.Entrypoint);
        start.Environment.Add("CSWEET_WORKSPACE_MAXIMUM_ARCHIVE_BYTES",
            workspaceSyncOptions.Value.MaximumArchiveBytes.ToString(CultureInfo.InvariantCulture));
        start.Environment.Add("CSWEET_WORKSPACE_MAXIMUM_EXPANDED_BYTES",
            workspaceSyncOptions.Value.MaximumExpandedBytes.ToString(CultureInfo.InvariantCulture));
        start.Environment.Add("CSWEET_WORKSPACE_MAXIMUM_FILE_COUNT",
            workspaceSyncOptions.Value.MaximumFileCount.ToString(CultureInfo.InvariantCulture));
        if (workload.EnvironmentProfile == "software-development-polyglot-v1")
        {
            start.Environment.Add("CSWEET_WORKLOAD_MEMORY_MB", workload.ResourceLimits.MemoryMegabytes.ToString(CultureInfo.InvariantCulture));
            start.Environment.Add("CSWEET_WORKLOAD_PROCESS_LIMIT", workload.ResourceLimits.MaximumProcessCount.ToString(CultureInfo.InvariantCulture));
        }
        var diagnostics = new RuntimeDiagnosticBrokerStreamHandler(
            workload.WorkloadId, workload.Identity.InstallationId,
            excerpt => PersistRuntimeDiagnosticsAsync(assignment, workload.WorkloadId, excerpt));
        var session = new GuestBrokerHostSession(
            grant, runtimeOperations, timeProvider, diagnostics, boot, start);
        logger.LogInformation(
            "Starting authenticated runtime broker session for assignment {AssignmentId}, workload {WorkloadId}, installation {InstallationId}.",
            assignment.Id, workload.WorkloadId, workload.Identity.InstallationId);
        try
        {
            await session.RunAsync(stream, stream, cancellationToken);
            logger.LogInformation(
                "Authenticated runtime broker session completed for assignment {AssignmentId}, workload {WorkloadId}.",
                assignment.Id, workload.WorkloadId);
        }
        finally
        {
            if (session.WorkloadExit is { } exit)
            {
                long peak = 0;
                try
                {
                    using var detail = JsonDocument.Parse(exit.Detail ?? "{}");
                    if (detail.RootElement.TryGetProperty("peakMemoryBytes", out var bytes)) bytes.TryGetInt64(out peak);
                }
                catch (JsonException) { /* Legacy guests only send a bounded diagnostic tail. */ }
                try
                {
                    using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await dbContext.AgentRuntimeInstances.Where(x => x.Id == workload.WorkloadId).ExecuteUpdateAsync(updates => updates
                        .SetProperty(x => x.ResourceFailureCode, ResourceFailure(exit.ExitCode, exit.ReasonCode))
                        .SetProperty(x => x.PeakWorkloadMemoryBytes, Math.Max(0, peak)), persist.Token);
                    if (exit.ExitCode == 0) await WorkloadResourceMeasurements.RecordAsync(dbContext, workload.WorkloadId, peak, persist.Token);
                }
                catch (Exception error)
                {
                    logger.LogWarning(error, "Could not retain resource evidence for runtime {RuntimeId}.", workload.WorkloadId);
                }
            }
            diagnostics.CaptureExitDetail(session.WorkloadExit?.Detail);
            await PersistRuntimeDiagnosticsAsync(
                assignment, workload.WorkloadId, diagnostics.Latest);
        }
        return ExecutionBrokerSessionOutcome.Completed;
    }

    // Only the authenticated supervisor can report a resource limit. A process denial
    // is diagnostic only. Memory recovery still requires the kernel OOM kill code.
    internal static string? ResourceFailure(int exitCode, string reason) =>
        exitCode != 0 && reason is "workload-memory-limit-exceeded" or "workload-process-limit-observed" ? reason : null;

    internal async Task<bool> WaitForRuntimeStartupAsync(Guid runtimeId, CancellationToken cancellationToken)
    {
        var startupDeadline = timeProvider.GetUtcNow().AddSeconds(30);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = await dbContext.AgentRuntimeInstances.AsNoTracking()
                .Where(x => x.Id == runtimeId).Select(x => x.Status).SingleAsync(cancellationToken);
            if (status == AgentRuntimeStatus.WaitingForMcpSession) return true;
            if (status != AgentRuntimeStatus.Starting) return false;
            if (timeProvider.GetUtcNow() >= startupDeadline)
                throw new InvalidOperationException("The runtime did not become ready for its guest broker session within the startup window.");
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    internal static GuestBootConfiguration CreateRuntimeBootConfiguration(
        RuntimeWorkloadSpecification workload, int maximumFrameBytes)
    {
        workload.NetworkPolicy?.Validate();
        return new GuestBootConfiguration
        {
            WorkloadId = workload.WorkloadId.ToString("D"),
            ChannelId = workload.BrokerLease.ChannelId.ToString("D"),
            ProtocolVersion = workload.BrokerLease.ProtocolVersion,
            GuestImageDigest = workload.GuestImage.Digest,
            ArtifactDigest = workload.Artifact.Digest,
            BootToken = workload.BrokerLease.BootToken,
            LeaseExpiresAtUnixSeconds = workload.BrokerLease.ExpiresAt.ToUnixTimeSeconds(),
            ArtifactRoot = "/run/csweet/artifact/payload",
            WorkloadKind = (int)WorkloadKind.Runtime,
            InstallationId = workload.Identity.InstallationId.ToString("D"),
            BusinessId = workload.Identity.BusinessId,
            TickId = workload.Identity.TickId.ToString("D"),
            LocalBrokerSocketPath = "/run/csweet/broker.sock",
            WorkloadTokenPath = "/run/csweet/workload-token",
            MaximumFrameBytes = maximumFrameBytes,
            // Address-family restrictions remain enforced by Office's signed policy.
            // Both approved public modes need the guest tunnel and public resolver.
            PublicInternet = workload.NetworkPolicy?.Mode is RuntimeNetworkPolicy.PublicInternet or RuntimeNetworkPolicy.PublicInternetIpv4
        };
    }

    private async Task PersistRuntimeDiagnosticsAsync(
        ExecutionWorkloadAssignment assignment,
        Guid workloadId,
        string? diagnosticExcerpt)
    {
        if (string.IsNullOrWhiteSpace(diagnosticExcerpt)) return;
        try
        {
            // The assignment is intentionally fenced/cancelled concurrently when a runtime
            // startup deadline expires. Persist diagnostics independently of that stale
            // tracked assignment so its concurrency token cannot roll back the runtime log.
            await dbContext.AgentRuntimeInstances
                .Where(x => x.Id == workloadId)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(x => x.LogExcerpt, diagnosticExcerpt),
                    CancellationToken.None);
            await dbContext.ExecutionWorkloadAssignments
                .Where(x => x.Id == assignment.Id)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(x => x.ResultLogExcerpt, diagnosticExcerpt),
                    CancellationToken.None);
        }
        catch (Exception exception)
        {
            // Diagnostics must never obscure the workload result or replace the original failure.
            logger.LogWarning(exception,
                "Could not persist the bounded runtime diagnostic excerpt for assignment {AssignmentId}, workload {WorkloadId}.",
                assignment.Id, workloadId);
        }
    }

    private async Task RunBuilderAsync(
        ExecutionWorkloadAssignment assignment,
        Stream stream,
        CancellationToken cancellationToken)
    {
        var workload = JsonSerializer.Deserialize<BuilderWorkloadSpecification>(assignment.SpecificationJson)
            ?? throw new InvalidDataException("The builder workload specification is empty.");
        logger.LogInformation(
            "Starting authenticated builder broker session for assignment {AssignmentId}, workload {WorkloadId}.",
            assignment.Id, workload.WorkloadId);
        var job = assignment.AgentBuildJob
            ?? throw new InvalidDataException("The builder assignment is not bound to a build job.");
        var package = job.PackageVersion
            ?? throw new InvalidDataException("The builder package was not loaded.");
        var source = package.PackageSource
            ?? throw new InvalidDataException("The builder source was not loaded.");
        var settings = await dbContext.AgentRuntimeGlobalSettings.AsNoTracking().SingleAsync(cancellationToken);
        var request = new AgentBuildExecutionRequest(
            job.Id, package.Id, source.RepositoryUrl, package.CommitSha, package.ProjectPath ?? string.Empty,
            package.TargetFramework, workload.Repository.BuildProfileId,
            (int)workload.ResourceLimits.MaximumDuration.TotalSeconds,
            workload.ResourceLimits.MemoryMegabytes, workload.ResourceLimits.CpuPercent,
            workload.ResourceLimits.MaximumProcessCount, settings.MaximumRepositorySizeMb,
            Math.Max(1, workload.ResourceLimits.MaximumLogBytes / (1024 * 1024)));
        var bundled = PersonalAssistant.BundledPersonalAssistantInstaller.IsBundledSource(package);
        var guestRepository = bundled ? ToolchainTrustedSource.GuestRepository(job.Id) : request.RepositoryUrl;
        if (bundled && (workload.WorkloadId != job.Id || workload.Repository.RepositoryUrl != guestRepository ||
            workload.Repository.CommitSha != request.CommitSha))
            throw new InvalidDataException("The bundled builder assignment does not match its approved source.");
        var embedded = bundled ? PersonalAssistant.BundledPersonalAssistantInstaller.BuilderSource(
            package, checked(request.MaximumRepositorySizeMb * 1024L * 1024L)) : null;
        var progress = new PersistedAgentBuildProgressReporter(dbContext, job);
        var provenance = JsonSerializer.Serialize(new
        {
            request.RepositoryUrl,
            request.CommitSha,
            request.ProjectPath,
            request.BuildProfileId,
            workload.GuestImage.Digest,
            brokerProtocolVersion = workload.BrokerLease.ProtocolVersion
        });
        var artifact = new BuilderArtifactBrokerStreamHandler(
            new BuilderArtifactStreamGrant(
                workload.WorkloadId, request.PackageVersionId, "agent-artifact",
                workload.MaximumArtifactBytes, "1.0", "linux", workload.GuestImage.Architecture, provenance),
            artifacts,
            builderPublisher,
            Path.Combine(artifactOptions.ValidatedRootPath(), ".builder-streams"));
        await using (artifact)
        {
            var operations = new BuilderBrokerOperationHandler(
                workload, request, artifact, progress, logger, embedded);
            var grant = new AgentBrokerGrant(
                workload.WorkloadId,
                workload.BrokerLease.ChannelId,
                request.PackageVersionId,
                workload.GuestImage.Digest,
                null,
                workload.BrokerLease.ProtocolVersion,
                workload.BrokerLease.BootToken,
                workload.BrokerLease.ExpiresAt,
                new HashSet<string>(StringComparer.Ordinal)
                    { "build.fetch", "build.artifact", "build.progress" },
                brokerLimits.MaximumRequestCount,
                brokerLimits.MaximumRequestBodyBytes,
                brokerLimits.MaximumResponseBodyBytes,
                brokerLimits.MaximumFrameBytes);
            var boot = new GuestBootConfiguration
            {
                WorkloadId = workload.WorkloadId.ToString("D"),
                ChannelId = workload.BrokerLease.ChannelId.ToString("D"),
                ProtocolVersion = workload.BrokerLease.ProtocolVersion,
                GuestImageDigest = workload.GuestImage.Digest,
                BootToken = workload.BrokerLease.BootToken,
                LeaseExpiresAtUnixSeconds = workload.BrokerLease.ExpiresAt.ToUnixTimeSeconds(),
                ArtifactRoot = "/usr/lib/csweet/builder",
                WorkloadKind = (int)WorkloadKind.Builder,
                LocalBrokerSocketPath = "/run/csweet/broker.sock",
                WorkloadTokenPath = "/run/csweet/workload-token",
                MaximumFrameBytes = brokerLimits.MaximumFrameBytes
            };
            var start = new StartCommand
            {
                WorkloadKind = (int)WorkloadKind.Builder,
                MaximumLogBytes = workload.ResourceLimits.MaximumLogBytes
            };
            start.Entrypoint.AddRange([
                "/usr/lib/csweet/builder/CSweet.Office.BuilderGuest",
                "--repository", guestRepository,
                "--commit", request.CommitSha,
                "--project", request.ProjectPath,
                "--maximum-repository-bytes", checked(request.MaximumRepositorySizeMb * 1024L * 1024L).ToString(CultureInfo.InvariantCulture),
                "--maximum-artifact-bytes", workload.MaximumArtifactBytes.ToString(CultureInfo.InvariantCulture),
                "--broker-socket", "/run/csweet/broker.sock"
            ]);
            if (!string.IsNullOrWhiteSpace(request.TargetFramework))
                start.Entrypoint.AddRange(["--target-framework", request.TargetFramework]);
            var diagnostics = new RuntimeDiagnosticBrokerStreamHandler(
                workload.WorkloadId,
                request.PackageVersionId);
            var session = new GuestBrokerHostSession(
                grant,
                operations,
                timeProvider,
                streamHandler: diagnostics,
                bootConfiguration: boot,
                startCommand: start);
            var resultTask = builderResults.WaitAsync(workload.WorkloadId, cancellationToken);
            try
            {
                await session.RunAsync(stream, stream, cancellationToken);
            }
            finally
            {
                diagnostics.CaptureExitDetail(session.WorkloadExit?.Detail);
                await PersistBuilderDiagnosticsAsync(assignment.Id, diagnostics.Latest);
            }
            var result = await resultTask;
            assignment.ResultArtifactLocator = result.OpaqueLocator;
            assignment.ResultArtifactDigest = result.Artifact.Digest;
            assignment.ResultArtifactSignature = result.Artifact.Signature;
            assignment.ResultArtifactFormatVersion = result.Artifact.FormatVersion;
            assignment.ResultArtifactOperatingSystem = result.Artifact.OperatingSystem;
            assignment.ResultArtifactArchitecture = result.Artifact.Architecture;
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Authenticated builder broker session completed for assignment {AssignmentId}, workload {WorkloadId}, artifact {ArtifactDigest}.",
                assignment.Id, workload.WorkloadId, result.Artifact.Digest);
        }
    }

    private async Task PersistBuilderDiagnosticsAsync(Guid assignmentId, string? diagnosticExcerpt)
    {
        if (string.IsNullOrWhiteSpace(diagnosticExcerpt)) return;
        try
        {
            await dbContext.ExecutionWorkloadAssignments
                .Where(x => x.Id == assignmentId)
                .ExecuteUpdateAsync(
                    updates => updates.SetProperty(x => x.ResultLogExcerpt, diagnosticExcerpt),
                    CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Could not persist the bounded builder diagnostic excerpt for assignment {AssignmentId}.",
                assignmentId);
        }
    }

    private async Task RunToolchainBuildAsync(
        ExecutionWorkloadAssignment assignment,
        Stream stream,
        CancellationToken cancellationToken)
    {
        var workload = JsonSerializer.Deserialize<ToolchainBuildWorkloadSpecification>(assignment.SpecificationJson)
            ?? throw new InvalidDataException("The toolchain build workload specification is empty.");
        if (assignment.DeliveryBuildId != workload.DeliveryBuildId ||
            assignment.AgentRuntimeInstanceId != workload.WorkloadId)
            throw new InvalidDataException("The toolchain workload is not bound to its exact build and runtime.");
        var runtime = assignment.AgentRuntimeInstance
            ?? throw new InvalidDataException("The toolchain runtime instance was not loaded.");
        var deliveryBuild = await dbContext.DeliveryBuilds.AsNoTracking()
            .SingleAsync(x => x.Id == workload.DeliveryBuildId, cancellationToken);
        if (runtime.DeliveryBuildId != deliveryBuild.Id || runtime.AgentInstallationId != deliveryBuild.ProviderInstallationId)
            throw new UnauthorizedAccessException("The runtime must be bound to this provider's exact managed build.");
        var certification = await ValidateCertificationFixtureAsync(dbContext, deliveryBuild, workload, cancellationToken);
        if (!certification && await Compute.ComputeSoftware.LegacyAsync(dbContext, deliveryBuild,
            workload.GuestImage.Digest, workload.AdapterArtifact.Digest, timeProvider.GetUtcNow(), false, cancellationToken) != null)
            throw new UnauthorizedAccessException("Build software permission changed before execution.");
        var sourceRepository = certification ? null : await dbContext.SourceControlRepositories.AsNoTracking()
            .Include(x => x.Connection)
            .SingleAsync(x => x.Id == deliveryBuild.RepositoryId && x.OrganizationId == deliveryBuild.OrganizationId, cancellationToken);
        var internalSource = sourceRepository?.Connection?.Provider == SourceControlProvider.InternalGit;
        if (sourceRepository != null && (workload.SourceRepository.RepositoryUrl != ToolchainTrustedSource.RepositoryIdentity(sourceRepository) ||
            workload.SourceRepository.CommitSha != deliveryBuild.SourceRevision))
            throw new InvalidDataException("The toolchain descriptor no longer matches the approved repository and commit.");
        var now = timeProvider.GetUtcNow();
        if (runtime.Status == AgentRuntimeStatus.Queued)
            runtime.TransitionTo(AgentRuntimeStatus.Starting, now, "Starting the assigned certified toolchain VM.");
        if (runtime.Status == AgentRuntimeStatus.Starting)
            runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, now,
                "The certified toolchain VM is awaiting its authenticated provider session.");
        runtime.RuntimeDeadlineAt ??= now.Add(workload.ResourceLimits.MaximumDuration);
        await dbContext.SaveChangesAsync(cancellationToken);

        var provenance = JsonSerializer.Serialize(new
        {
            workload.DeliveryBuildId,
            workload.SourceRepository.CommitSha,
            workload.RecipeKey,
            workload.TargetKey,
            guestImageDigest = workload.GuestImage.Digest,
            adapterArtifactDigest = workload.AdapterArtifact.Digest,
            brokerProtocolVersion = workload.BrokerLease.ProtocolVersion
        });
        var artifact = new BuilderArtifactBrokerStreamHandler(
            new BuilderArtifactStreamGrant(
                workload.WorkloadId,
                workload.Identity.InstallationId,
                "toolchain-output",
                workload.MaximumOutputBytes,
                "1.0",
                "linux",
                workload.GuestImage.Architecture,
                provenance),
            artifacts,
            builderPublisher,
            Path.Combine(artifactOptions.ValidatedRootPath(), ".toolchain-streams"));
        await using (artifact)
        {
            var resultTask = builderResults.WaitAsync(workload.WorkloadId, cancellationToken);
            async Task PersistResultAsync(CancellationToken token)
            {
                var result = await resultTask;
                assignment.ResultArtifactLocator = result.OpaqueLocator;
                assignment.ResultArtifactDigest = result.Artifact.Digest;
                assignment.ResultArtifactSignature = result.Artifact.Signature;
                assignment.ResultArtifactFormatVersion = result.Artifact.FormatVersion;
                assignment.ResultArtifactOperatingSystem = result.Artifact.OperatingSystem;
                assignment.ResultArtifactArchitecture = result.Artifact.Architecture;
                await dbContext.SaveChangesAsync(token);
            }
            var operations = new ToolchainBuildBrokerOperationHandler(
                workload, runtimeOperations, artifact, PersistResultAsync,
                sourceRepository?.IsPrivate == true
                    ? token => PrepareTrustedSourceAsync(sourceRepository, deliveryBuild, workload, token)
                    : null,
                logger, sourceRepository?.IsPrivate == true && !certification
                    ? new BuildPackageRestore(deliveryBuild.Id,
                        (pin, ct) => BuildPackageRestore.AuthorizedAsync(dbContext, deliveryBuild, runtime.Id,
                            workload.GuestImage.Digest, pin, ct),
                        CSweet.Infrastructure.Packages.VerifiedPackageService.Shared)
                    : null);
            var grant = new AgentBrokerGrant(
                workload.WorkloadId,
                workload.BrokerLease.ChannelId,
                workload.Identity.InstallationId,
                workload.GuestImage.Digest,
                workload.AdapterArtifact.Digest,
                workload.BrokerLease.ProtocolVersion,
                workload.BrokerLease.BootToken,
                workload.BrokerLease.ExpiresAt,
                new HashSet<string>(StringComparer.Ordinal)
                    { "mcp.runtime", "build.fetch", "build.artifact", "build.progress" },
                brokerLimits.MaximumRequestCount,
                brokerLimits.MaximumRequestBodyBytes,
                brokerLimits.MaximumResponseBodyBytes,
                brokerLimits.MaximumFrameBytes);
            var boot = new GuestBootConfiguration
            {
                WorkloadId = workload.WorkloadId.ToString("D"),
                ChannelId = workload.BrokerLease.ChannelId.ToString("D"),
                ProtocolVersion = workload.BrokerLease.ProtocolVersion,
                GuestImageDigest = workload.GuestImage.Digest,
                ArtifactDigest = workload.AdapterArtifact.Digest,
                BootToken = workload.BrokerLease.BootToken,
                LeaseExpiresAtUnixSeconds = workload.BrokerLease.ExpiresAt.ToUnixTimeSeconds(),
                ArtifactRoot = "/run/csweet/artifact/payload",
                WorkloadKind = (int)WorkloadKind.ToolchainBuild,
                InstallationId = workload.Identity.InstallationId.ToString("D"),
                BusinessId = workload.Identity.BusinessId,
                TickId = workload.Identity.TickId.ToString("D"),
                LocalBrokerSocketPath = "/run/csweet/broker.sock",
                WorkloadTokenPath = "/run/csweet/workload-token",
                MaximumFrameBytes = brokerLimits.MaximumFrameBytes
            };
            var start = new StartCommand
            {
                WorkloadKind = (int)WorkloadKind.ToolchainBuild,
                MaximumLogBytes = workload.ResourceLimits.MaximumLogBytes,
                MaximumOutputBytes = workload.MaximumOutputBytes
            };
            start.Entrypoint.AddRange([
                "/usr/lib/csweet/toolchain/CSweet.Office.ToolchainGuest",
                "--adapter-entrypoint",
                "/run/csweet/artifact/payload/" + workload.Entrypoint[0]
            ]);
            start.Environment.Add("CSWEET_BUILD_ID", workload.DeliveryBuildId.ToString("D"));
            start.Environment.Add("CSWEET_BUILD_EXPECTED_REVISION", workload.ExpectedBuildRevision.ToString(CultureInfo.InvariantCulture));
            start.Environment.Add("CSWEET_BUILD_RECIPE_KEY", workload.RecipeKey);
            start.Environment.Add("CSWEET_BUILD_TARGET_KEY", workload.TargetKey);
            start.Environment.Add("CSWEET_BUILD_CONFIGURATION_JSON", workload.ConfigurationJson);
            start.Environment.Add("CSWEET_BUILD_SOURCE_URL", internalSource
                ? ToolchainTrustedSource.GuestRepository(deliveryBuild.Id) : workload.SourceRepository.RepositoryUrl);
            start.Environment.Add("CSWEET_BUILD_SOURCE_COMMIT", workload.SourceRepository.CommitSha);
            start.Environment.Add("CSWEET_BUILD_INPUT_ROOT", "/run/csweet/workload/source");
            start.Environment.Add("CSWEET_BUILD_OUTPUT_ROOT", "/run/csweet/workload/output");
            start.Environment.Add("CSWEET_BUILD_MAXIMUM_SOURCE_BYTES", workload.MaximumSourceBytes.ToString(CultureInfo.InvariantCulture));
            start.Environment.Add("CSWEET_BUILD_MAXIMUM_OUTPUT_BYTES", workload.MaximumOutputBytes.ToString(CultureInfo.InvariantCulture));
            start.Environment.Add("CSWEET_CERTIFIED_IMAGE_DIGEST", workload.GuestImage.Digest);
            start.Environment.Add("CSWEET_ALLOWED_DEPENDENCY_REGISTRIES", string.Join(',', workload.AllowedDependencyRegistryHosts));
            if (!string.IsNullOrWhiteSpace(deliveryBuild.CertificationFixtureResource))
                start.Environment.Add("CSWEET_CERTIFICATION_FIXTURE_RESOURCE", deliveryBuild.CertificationFixtureResource);
            var diagnostics = new RuntimeDiagnosticBrokerStreamHandler(
                workload.WorkloadId, workload.Identity.InstallationId);
            var session = new GuestBrokerHostSession(
                grant, operations, timeProvider, diagnostics, boot, start);
            try
            {
                await session.RunAsync(stream, stream, cancellationToken);
            }
            finally
            {
                diagnostics.CaptureExitDetail(session.WorkloadExit?.Detail);
                await PersistBuilderDiagnosticsAsync(assignment.Id, diagnostics.Latest);
            }
            var finalStatus = await dbContext.DeliveryBuilds.AsNoTracking().Where(x => x.Id == workload.DeliveryBuildId)
                .Select(x => x.Status).SingleAsync(cancellationToken);
            if (finalStatus is CSweet.WorkManagement.Contracts.DeliveryBuildStatuses.Failed or
                CSweet.WorkManagement.Contracts.DeliveryBuildStatuses.Blocked or CSweet.WorkManagement.Contracts.DeliveryBuildStatuses.Cancelled or
                CSweet.WorkManagement.Contracts.DeliveryBuildStatuses.Exhausted)
                return;
            var result = await resultTask;
            logger.LogInformation(
                "Toolchain broker session completed for assignment {AssignmentId}, build {BuildId}, artifact {ArtifactDigest}.",
                assignment.Id, workload.DeliveryBuildId, result.Artifact.Digest);
        }
    }

    internal static async Task<bool> ValidateCertificationFixtureAsync(
        CSweetDbContext dbContext, CSweet.Domain.Core.DeliveryBuildRecord build, ToolchainBuildWorkloadSpecification workload, CancellationToken token)
    {
        if (!build.CertificationRunId.HasValue)
        {
            if (!string.IsNullOrWhiteSpace(build.CertificationFixtureResource))
                throw new InvalidDataException("An ordinary build cannot substitute packaged certification source.");
            return false;
        }
        var run = await dbContext.ToolchainCertificationRuns.AsNoTracking().SingleAsync(x => x.Id == build.CertificationRunId, token);
        var definition = await dbContext.ToolchainAdapterDefinitions.AsNoTracking().SingleAsync(x => x.Id == build.ToolchainDefinitionId, token);
        using var json = JsonDocument.Parse(definition.DefinitionJson);
        var declared = json.RootElement.GetProperty("recipes").EnumerateArray().Any(recipe =>
            recipe.GetProperty("key").GetString() == build.RecipeKey &&
            recipe.GetProperty("targetKeys").EnumerateArray().Any(target => target.GetString() == build.TargetKey) &&
            recipe.GetProperty("requiredEnvironmentProfileKeys").EnumerateArray().Any(profile => profile.GetString() == run.EnvironmentProfileKey) &&
            recipe.GetProperty("certificationFixtures").EnumerateArray().Any(fixture =>
                fixture.GetProperty("key").GetString() == build.CertificationFixtureKey &&
                fixture.GetProperty("resource").GetString() == build.CertificationFixtureResource));
        if (!declared || build.RepositoryId != Guid.Empty || run.Status != CSweet.WorkManagement.Contracts.ToolchainCertificationStatuses.Running ||
            run.ExpiresAt <= DateTimeOffset.UtcNow || run.OrganizationId != build.OrganizationId || run.ToolchainDefinitionId != build.ToolchainDefinitionId ||
            run.ProviderInstallationId != build.ProviderInstallationId || run.DefinitionDigest != definition.DefinitionDigest ||
            run.EnvironmentImageDigest != workload.GuestImage.Digest || run.ProviderPackageDigest != workload.AdapterArtifact.Digest ||
            build.SourceRevision != workload.SourceRepository.CommitSha || build.DefinitionDigest != definition.DefinitionDigest)
            throw new UnauthorizedAccessException("Certification source must match the current run, exact provider artifact, image and declared fixture.");
        return true;
    }

    private async Task<ToolchainSourceArchive?> PrepareTrustedSourceAsync(
        SourceControlRepository repository,
        CSweet.Domain.Core.DeliveryBuildRecord build,
        ToolchainBuildWorkloadSpecification workload,
        CancellationToken cancellationToken)
    {
        if (build.Id != workload.DeliveryBuildId || build.SourceRevision != workload.SourceRepository.CommitSha)
            throw new InvalidDataException("The workload no longer matches its exact persisted source revision.");
        var current = await dbContext.SourceControlRepositories.AsNoTracking().Include(x => x.Connection)
            .SingleAsync(x => x.Id == repository.Id && x.OrganizationId == build.OrganizationId, cancellationToken);
        var source = await ToolchainTrustedSource.PrepareAsync(sourceControlHost, current, build, workload.MaximumSourceBytes, cancellationToken);
        var pins = BuildPackageRestore.Inventory(source.Archive);
        if (pins != build.SoftwareInventoryJson ||
            await Compute.ComputeSoftware.LegacyAsync(dbContext, build, workload.GuestImage.Digest,
                workload.AdapterArtifact.Digest, timeProvider.GetUtcNow(), false, cancellationToken) != null)
            throw new UnauthorizedAccessException("The build software changed before source transfer.");
        return source;
    }
}
