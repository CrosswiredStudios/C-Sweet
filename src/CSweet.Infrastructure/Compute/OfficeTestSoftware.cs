using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Operations for which Office supplies all host tools. Never approve a shell
/// or a package on the strength of a template name, agent role or request key.</summary>
internal static partial class OfficeTestSoftware
{
    internal const string Work = "/var/lib/csweet-compute/work";
    private const int MaxArchive = 16 * 1024 * 1024;
    private const int Chunk = 12000;

    internal sealed record TestCommand(Guid ExecutionId, string Key, int Step, string Script);

    internal static TestCommand? ParseCommand(ComputeOperation op, ComputeWorkload workload)
    {
        if (workload.Command is not { Executable: "/bin/sh", WorkingDirectory: Work, Arguments: ["-c", var script] } ||
            op.IdempotencyKey?.Split(':') is not ["compute-node2", var executionKey, var epoch, "cmd", var step] ||
            !Guid.TryParseExact(executionKey, "N", out var executionId) || !ComputeSoftware.ValidDigest("sha256:" + epoch) ||
            !int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return null;
        return new(executionId, $"compute-node2:{executionKey}:{epoch}", index, script);
    }

    internal static async Task<bool> CoversAsync(CSweetDbContext db, ComputeEnvironment env, ComputeOperation op,
        ComputeSpecification spec, ComputeTemplate template, ComputeWorkload? workload, CancellationToken ct,
        Action<ComputeWorkload>? prepareDispatch = null)
    {
        if (workload == null)
            return op.Action is InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart;
        if (workload.PublishPort.HasValue) return op.Action == InfrastructureActions.PublishPort;
        if (op.Action != InfrastructureActions.Execute) return false;
        if (workload.BrowserTest != null || workload.BuildArchive != null || workload.EvidenceArchive != null)
            return template.Features.Contains(ComputeBrowserTest.Feature);

        if (spec.NetworkPolicy.AllowOutbound || !template.Features.Contains("docker-apps-v1") ||
            ParseCommand(op, workload) is not { } test) return false;

        // The key locates the assignment. The platform owns the project, repository,
        // candidate, reviewer and allowed script. A completed receipt may outlive its stage.
        var current = await (from execution in db.Set<WorkDeliveryExecution>().AsNoTracking()
            join plan in db.Set<WorkDeliveryPlan>() on execution.PlanId equals plan.Id
            where execution.Id == test.ExecutionId && plan.OrganizationId == env.OrganizationId &&
                plan.WorkstreamId == env.WorkstreamId && execution.CandidateJson != null &&
                (op.Status == "Completed" || plan.Status == "Active" && execution.ScopeRevision == plan.ScopeRevision) &&
                (op.Status == "Completed" ? execution.Stages.Any(s => s.AgentInstallationId == env.InstallationId) :
                    execution.Stages.Where(s => s.StageKey == execution.CurrentStageKey)
                        .OrderByDescending(s => s.Traversal).Select(s => s.AgentInstallationId).FirstOrDefault() == env.InstallationId)
            select execution).SingleOrDefaultAsync(ct);
        if (current == null || WorkDeliveryService.Candidate(current) is not { Repositories: [var repo] } candidate ||
            !ComputeSoftware.ValidDigest("sha256:" + candidate.Digest)) return false;
        var root = $"{Work}/review-{repo.RepositoryId:N}-{candidate.Digest[..16]}";
        if (!Upload(test.Script, root, out _, out _))
        {
            try
            {
                var archive = await OfficeTestArchive.ReadAsync(db, env, op, test, repo.CandidateCommitSha, root, ct);
                if (archive is { Assembled: false })
                {
                    if (workload.NodeDependencies != null || !archive.MatchesAssembly(test.Script, root)) return false;
                }
                else
                {
                    var (source, restore) = archive != null ? (archive.Source, archive.Restore) :
                        await ReadUploadAsync(db, env, op, root, test.Key + ":cmd:", ct);
                    if (source == null) return false;
                    var hash = Convert.ToHexStringLower(SHA256.HashData(source));
                    var options = new CSweet.Agent.SDK.Compute.ComputeDefaults("Ready", env.WorkstreamId, template.Id, null)
                    {
                        Features = template.Features.ToArray(), CachedImages = ["csweet/python:3.12", "csweet/node:22"]
                    };
                    var mode = DeliveryComputeTest.TrySelectMode(source, options);
                    if (mode is not ("static" or "node")) return false;
                    if (mode == "node")
                    {
                        if (workload.NodeDependencies != null && restore != null) return false;
                        var install = workload.NodeDependencies == null ? restore : workload;
                        if (!MatchesRestore(install, source, hash, root)) return false;
                    }
                    else if (restore != null || workload.NodeDependencies != null) return false;
                    if (workload.NodeDependencies == null &&
                        test.Script != DeliveryComputeTest.ValidationScript(root, repo, hash, mode, current.PlanId)) return false;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or JsonException or FormatException or InvalidOperationException)
            {
                return false;
            }
        }
        else if (workload.NodeDependencies != null) return false;

        if (prepareDispatch != null)
        {
            // A provider archive transfer never ran the guest tool preflight.
            var first = !await db.ComputeOperations.AsNoTracking().AnyAsync(x => x.EnvironmentId == env.Id &&
                x.Generation < op.Generation && x.Action == InfrastructureActions.Execute &&
                x.WorkloadJson != null && !x.WorkloadJson.Contains("\"buildArchive\"") &&
                (x.Attempts > 0 || x.Status == "Completed"), ct);
            var checkedScript = ComputeReviewTools.Preflight(template.ImageDigest, first) + test.Script;
            prepareDispatch((workload with { Command = workload.Command! with { Arguments = ["-c", checkedScript] } }).Validate("linux"));
        }
        return true;
    }

    internal static bool MatchesRestore(ComputeWorkload? install, byte[] source, string hash, string root)
    {
        if (install is not { NodeDependencies: { } dependencies,
            Command: { Executable: "/bin/sh", WorkingDirectory: Work, Arguments: ["-c", var actual] } }) return false;
        var pins = DeliveryNodeDependencies.Read(source);
        return actual == DeliveryComputeTest.RestoreScript(root, hash, pins.LockfileSha256) &&
            JsonSerializer.Serialize(dependencies, ComputeProtocol.Json) == JsonSerializer.Serialize(pins, ComputeProtocol.Json);
    }

    // Reconstruct only successful, adjacent SDK transfers. This also handles a restarted
    // upload from offset zero. No project-controlled path or shell text is interpolated.
    [GeneratedRegex(@"\Aset -eu\nmkdir -p (?<root>/var/lib/csweet-compute/work/review-[a-f0-9]{32}-[a-f0-9]{16})\nprintf '%s' '(?<data>[a-zA-Z0-9+/]{1,16000}={0,2})' \| base64 -d \| dd of=\k<root>/source\.zip bs=1 seek=(?<offset>\d{1,8}) conv=notrunc status=none\n\z", RegexOptions.CultureInvariant, 500)]
    private static partial Regex UploadPattern();

    private static bool Upload(string script, string root, out int offset, out byte[] data)
    {
        offset = 0;
        data = [];
        var match = UploadPattern().Match(script);
        if (!match.Success || match.Groups["root"].Value != root ||
            !int.TryParse(match.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out offset)) return false;
        try { data = Convert.FromBase64String(match.Groups["data"].Value); }
        catch (FormatException) { return false; }
        return data.Length is > 0 and <= Chunk && offset % Chunk == 0 && offset + data.Length <= MaxArchive;
    }

    private static async Task<(byte[]? Archive, ComputeWorkload? Restore)> ReadUploadAsync(CSweetDbContext db,
        ComputeEnvironment env, ComputeOperation op, string root, string prefix, CancellationToken ct)
    {
        var previous = db.ComputeOperations.AsNoTracking().Where(x => x.EnvironmentId == env.Id &&
            x.OrganizationId == env.OrganizationId && x.InstallationId == env.InstallationId && x.Generation < op.Generation &&
            x.Action == InfrastructureActions.Execute && x.Status == "Completed" && x.IdempotencyKey != null &&
            x.IdempotencyKey.StartsWith(prefix) && x.WorkloadJson != null)
            .OrderByDescending(x => x.Generation).Take(MaxArchive / Chunk + 2)
            .Select(x => new { x.Generation, x.WorkloadJson });
        var generation = op.Generation;
        ComputeWorkload? restore = null;
        byte[]? source = null;
        var end = 0;
        await foreach (var prior in previous.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (prior.Generation != --generation ||
                JsonSerializer.Deserialize<ComputeWorkload>(prior.WorkloadJson!, ComputeProtocol.Json) is not
                    { Command: { Executable: "/bin/sh", WorkingDirectory: Work, Arguments: ["-c", var script] } } payload)
                return default;
            if (payload.NodeDependencies != null && prior.Generation == op.Generation - 1)
            {
                restore = payload;
                continue;
            }
            if (payload.NodeDependencies != null || !Upload(script, root, out var offset, out var bytes)) return default;
            if (source == null)
            {
                end = offset + bytes.Length;
                source = new byte[end];
            }
            if (offset + bytes.Length != end) return default;
            bytes.CopyTo(source, offset);
            if (offset == 0) return (source, restore);
            end = offset;
        }
        return default;
    }
}
