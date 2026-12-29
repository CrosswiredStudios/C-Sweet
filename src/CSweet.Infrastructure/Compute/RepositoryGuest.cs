using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

// Reuse signed, journaled workload operations. The guest receives one bounded command at a time.
// No process, mount, guest path, or project script is executed by Headquarters.
internal static class RepositoryGuest
{
    internal const string Prefix = "project-job:";
    private const int Upload = 16384;
    internal const int Download = 6144;
    private static readonly Lazy<string> Supervisor = new(() =>
    {
        using var reader = new StreamReader(typeof(RepositoryGuest).Assembly.GetManifestResourceStream("CSweet.ProjectJob")!);
        return reader.ReadToEnd();
    });

    internal static ComputeGuestCommand Command(string key, Guid attempt, string[] args) =>
        new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)), "/usr/bin/python3", "/",
            ["-I", "-S", "-c", Supervisor.Value, attempt.ToString("N"), .. args], 30, 8192);

    internal static async Task<bool> ReservedAsync(CSweetDbContext db, ComputeEnvironment env, CancellationToken ct)
    {
        if (env.DesiredEnvironmentKey.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        var bindings = await db.Set<ProjectPipeline>().AsNoTracking().Where(p => p.Engine == ProjectPipelines.RepositoryEngine &&
            p.OrganizationId == env.OrganizationId && p.WorkstreamId == env.WorkstreamId && p.InstallationId == env.InstallationId &&
            p.ApprovedBy != null).ToArrayAsync(ct);
        return bindings.Any(p => ProjectPipelines.Definition(p).Execution?.EnvironmentId == env.Id);
    }

    internal static async Task<bool> AuthorizedAsync(CSweetDbContext db, ComputeEnvironment env,
        ComputeOperation operation, DateTimeOffset now, CancellationToken ct, Action? managed = null)
    {
        var boot = operation.Action is InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart;
        var key = boot ? env.DesiredEnvironmentKey : operation.IdempotencyKey;
        if (key?.StartsWith(Prefix, StringComparison.Ordinal) != true)
            return !await ReservedAsync(db, env, ct);
        var parts = key.Split(':');
        if (parts.Length != (boot ? 2 : 3) || !Guid.TryParseExact(parts[1], "N", out var id)) return false;
        int sequence = 0;
        if (!boot && (operation.Action != InfrastructureActions.Execute || operation.WorkloadJson == null ||
            !int.TryParse(parts[2], out sequence) || sequence < 0 || key != $"{Prefix}{id:N}:{sequence}"))
            return false;
        var current = await (from attempt in db.Set<ProjectBuildAttempt>().AsNoTracking()
            join run in db.Set<PipelineRun>() on attempt.RunId equals run.Id
            join p in db.Set<ProjectPipeline>() on run.PipelineId equals p.Id
            where attempt.Id == id && attempt.CompletedAt == null && run.BuildId == id && run.Status == "Building" &&
                  run.WorkstreamId == env.WorkstreamId && p.OrganizationId == env.OrganizationId && p.WorkstreamId == env.WorkstreamId &&
                  p.InstallationId == env.InstallationId && p.Status == "Active" && p.ApprovedBy != null &&
                  p.Engine == ProjectPipelines.RepositoryEngine && p.RepositoryId == run.RepositoryId &&
                  db.Workstreams.Any(w => w.Id == p.WorkstreamId && w.OrganizationId == p.OrganizationId &&
                     (w.Status == Domain.Core.WorkstreamStatus.Active || w.Status == Domain.Core.WorkstreamStatus.Approved))
            select new { Pipeline = p, attempt.Declaration, attempt.Receipts }).SingleOrDefaultAsync(ct);
        if (current == null || await PipelineAuthority.ActiveGapAsync(db, current.Pipeline, now, ct) != null) return false;
        var binding = ProjectPipelines.Definition(current.Pipeline).Execution;
        if (binding == null || (binding.EnvironmentId.HasValue
                ? binding.EnvironmentId != env.Id
                : env.DesiredEnvironmentKey != Prefix + id.ToString("N")) ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, env.OrganizationId, env.WorkstreamId, current.Pipeline.RepositoryId, ct) ||
            !await ProjectPipelines.GrantedAsync(db, env.InstallationId, env.OrganizationId, ProjectPipelineCapabilities.Propose, ct) ||
            !await ProjectPipelines.GrantedAsync(db, env.InstallationId, env.OrganizationId, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct))
            return false;
        var plan = JsonSerializer.Deserialize<ProjectDeclaration>(current.Declaration, JsonSerializerOptions.Web)!;
        if (plan.ManagedBuild != null)
        {
            if (plan.ManagedBuild != RepositoryPipelineRules.OfficeNodeStatic || binding.EnvironmentId.HasValue ||
                plan.Environment is not { Os: "linux", TemplateId: { } template } target ||
                JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json) is not { } spec ||
                spec.TemplateId != template || spec.Architecture != target.Architecture ||
                !boot && !OfficeNodeBuild.Matches(current.Receipts, env, operation, sequence)) return false;
            managed?.Invoke();
        }
        else if (!boot)
        {
            var job = JsonSerializer.Deserialize<ComputeWorkload>(operation.WorkloadJson!, ComputeProtocol.Json);
            if (job is not { NodeDependencies: null, Command: { Executable: "/usr/bin/python3", WorkingDirectory: "/",
                    Arguments: ["-I", "-S", "-c", var program, var attemptId, _, ..] } cmd } ||
                program != Supervisor.Value || attemptId != parts[1] ||
                cmd.RequestId != new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)))
                return false;
        }
        return await new SoftwareReviews(db, env.OrganizationId, env.WorkstreamId, now).CoveredAsync(id, plan.Software, ct);
    }

    internal static async Task<byte[]?> ExecuteAsync(CSweetDbContext db, ComputeBroker? compute, ProjectPipeline pipeline,
        PipelineRun run, ProjectBuildAttempt attempt, RepositoryExecution binding, ProjectDeclaration plan, byte[] archive, CancellationToken ct)
    {
        if (compute == null) throw new InvalidOperationException("Build compute is unavailable.");
        if (archive.Length > 16777216) throw new InvalidDataException("Guest input exceeds 16 MiB.");
        var environmentId = binding.EnvironmentId;
        if (environmentId == null)
        {
            if (plan.Environment is not { Os: "linux", TemplateId: { } template } requested)
                throw new InvalidDataException("Declare a Linux environment and approved templateId or bind a dedicated guest.");
            var identity = Prefix + attempt.Id.ToString("N");
            var resources = requested.Resources;
            var request = new RequestComputeEnvironment(pipeline.WorkstreamId, identity, identity,
                new(requested.Os, requested.Architecture, template,
                    new(resources.CpuCount, resources.MemoryMiB, resources.DiskMiB), requested.LifetimeSeconds));
            run.Status = attempt.Status = "Building";
            run.Diagnostic = "Preparing project guest";
            // The lease, provision operation and attempt share a transaction. A replay
            // uses the original receipt, including when the guest has since expired.
            var existing = await db.ComputeEnvironments.AsNoTracking().Where(e =>
                e.WorkstreamId == pipeline.WorkstreamId && e.InstallationId == pipeline.InstallationId &&
                e.OrganizationId == pipeline.OrganizationId && e.DesiredEnvironmentKey == identity)
                .Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
            environmentId = existing ?? (await compute.RequestProjectGuestAsync(
                pipeline.OrganizationId, pipeline.InstallationId, request,
                now => PipelineBuildDispatch.WaitForOffice(run, now), ct))?.Id;
            if (environmentId == null) return null;
        }
        var env = await db.ComputeEnvironments.AsNoTracking().SingleOrDefaultAsync(e => e.Id == environmentId &&
            e.WorkstreamId == pipeline.WorkstreamId && e.InstallationId == pipeline.InstallationId && e.OrganizationId == pipeline.OrganizationId, ct)
            ?? throw new UnauthorizedAccessException("The builder needs its own project guest.");
        var spec = JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json)!;
        if (spec.OperatingSystem != "linux" || spec.NetworkPolicy.Mode != ComputeNetworkMode.None ||
            spec.Persistence != ComputePersistence.Ephemeral || env.Generation < binding.Generation ||
            plan.Environment is { } target && (target.TemplateId != null && target.TemplateId != spec.TemplateId ||
            target.Architecture != spec.Architecture || target.Os != spec.OperatingSystem ||
            target.Resources.CpuCount > spec.Resources.CpuCount || target.Resources.MemoryMiB > spec.Resources.MemoryMiB ||
            target.Resources.DiskMiB > spec.Resources.DiskMiB))
            throw new InvalidOperationException("Use a compatible, ephemeral offline Linux build guest.");
        var org = pipeline.OrganizationId;
        var agent = pipeline.InstallationId;
        var key = $"{Prefix}{attempt.Id:N}:";
        var operations = await db.ComputeOperations.AsNoTracking().Where(o => o.OrganizationId == org &&
            o.EnvironmentId == env.Id && o.InstallationId == agent && o.IdempotencyKey != null && o.IdempotencyKey.StartsWith(key))
            .OrderBy(o => o.Generation).Select(o => new { o.Id, o.IdempotencyKey, o.Generation, o.Status, o.ResultJson, o.FailureCode })
            .ToArrayAsync(ct);
        if (await db.ComputeOperations.AnyAsync(o => o.EnvironmentId == env.Id && o.WorkloadJson != null &&
            (o.IdempotencyKey == null || !o.IdempotencyKey.StartsWith(Prefix)), ct))
            throw new InvalidOperationException("Provide a clean guest without prior interactive workloads.");

        var managed = plan.ManagedBuild == RepositoryPipelineRules.OfficeNodeStatic;
        var chunk = managed ? OfficeNodeBuild.Chunk : Upload;
        var parts = (archive.Length + chunk - 1) / chunk;
        int firstStep = managed ? parts : parts + 1, export = firstStep + (managed ? 2 : plan.Steps.Length);
        string Label(int index) => managed ? index == firstStep ? "npm ci" : "npm run build" : plan.Steps[index - firstStep].Id;
        var stdout = new List<byte[]>();
        for (int index = 0; index < operations.Length; index++)
        {
            var op = operations[index];
            if (op.IdempotencyKey != key + index) throw new InvalidOperationException("Guest operation ordering changed.");
            if (op.Status is "Dispatching" or "Reconciling" or "Pending") return null;
            if (op.Status == "Blocked")
            {
                if (op.FailureCode is ComputeSoftware.Missing or ComputeSoftware.Pending)
                {
                    // Keep the exact attempt valid for dispatch when inventory or approval arrives.
                    attempt.Status = run.Status = "Building";
                    attempt.Diagnostic = run.Diagnostic = op.FailureCode == ComputeSoftware.Missing
                        ? "Waiting for the host to register the bound guest image inventory."
                        : "Waiting for software approval on the bound guest.";
                    return null;
                }
                attempt.Status = run.Status = "Blocked";
                attempt.Diagnostic = run.Diagnostic = "Guest execution was blocked. Review access before retrying.";
                return null;
            }
            var result = op.ResultJson == null ? null : JsonSerializer.Deserialize<ComputeWorkloadResult>(op.ResultJson, ComputeProtocol.Json)?.Command;
            var label = index >= firstStep && index < export ? Label(index) : "guest transfer";
            if (index >= firstStep && index < export && op.Status == "Completed" && op.FailureCode == null &&
                result is { TimedOut: false, ExitCode: > 0, ErrorCode: null })
                throw new InvalidDataException(RepositoryBuild.FailedCommand + $"Step {label}, operation {op.Id}, exit {result.ExitCode}.");
            if (op.Status != "Completed" || result is not { TimedOut: false, ExitCode: 0, ErrorCode: null })
                throw new InvalidDataException($"{label} failed. Operation {op.Id}, exit {result?.ExitCode}, {op.FailureCode ?? result?.ErrorCode}.");
            if (index >= export && result.Truncated) throw new InvalidDataException("Truncated guest output.");
            stdout.Add(result.StandardOutput);
        }
        var next = operations.Length;
        string[] args;
        if (managed && next <= export) args = [next < parts ? "upload" : next == export ? "export" : "build"];
        else if (next < parts)
        {
            int offset = next * Upload;
            args = ["upload", offset.ToString(), Convert.ToBase64String(archive, offset, Math.Min(Upload, archive.Length - offset))];
        }
        else if (next == parts) args = ["prepare", attempt.SourceDigest, binding.Path];
        else if (next < export) args = ["step", (next - firstStep).ToString()];
        else if (next == export) args = ["export"];
        else
        {
            var metadata = Encoding.ASCII.GetString(stdout[export]).Trim().Split(' ');
            if (metadata.Length != 2 || !int.TryParse(metadata[0], out var length) || length is < 1 or > 16777216)
                throw new InvalidDataException("Invalid guest archive receipt.");
            var offset = (next - export - 1) * Download;
            if (offset >= length)
            {
                var bytes = stdout.Skip(export + 1).SelectMany(b => b).ToArray();
                if (bytes.Length != length || Convert.ToHexStringLower(SHA256.HashData(bytes)) != metadata[1])
                    throw new InvalidDataException("Output archive digest mismatch.");
                return bytes;
            }
            args = ["read", offset.ToString()];
        }

        run.Status = attempt.Status = "Building";
        run.Diagnostic = next >= firstStep && next < export ? "Running " + Label(next) : "Guest " + args[0];
        if (env.TeardownConfirmedAt != null || env.State is ComputeLifecycleState.Failed or ComputeLifecycleState.Destroyed ||
            env.DesiredState != ComputeDesiredState.Running)
        {
            attempt.Status = run.Status = "Blocked";
            attempt.Diagnostic = run.Diagnostic = "Restore or replace the unavailable build guest.";
            return null;
        }
        if (env.State != ComputeLifecycleState.Ready) return null;
        var operationKey = key + next;
        var workload = managed
            ? OfficeNodeBuild.Create(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(operationKey)).AsSpan(0, 16)), attempt.Id, archive, next)
            : new ComputeWorkload(Command: Command(operationKey, attempt.Id, args));
        // Persist the exact operation terms with the broker's SaveChanges. A restart cannot
        // authorize an arbitrary command by presenting a valid project key or image name.
        if (managed)
            attempt.Receipts = JsonSerializer.Serialize(new OfficeNodeBuild.Reservation(env.Id, next, checked(env.Generation + 1),
                ComputeBroker.Digest(JsonSerializer.Serialize(workload, ComputeBroker.Json))));
        var queued = await compute.SubmitProjectJobAsync(org, agent, new(env.Id, env.Generation, operationKey, workload), ct);
        if (!managed)
            attempt.Receipts = JsonSerializer.Serialize(new { environment = env.Id, sequence = next, operation = queued.Id, queued.Generation });
        return null;
    }
}
