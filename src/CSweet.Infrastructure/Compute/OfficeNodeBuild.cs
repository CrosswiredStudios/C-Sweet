using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

// Only the trusted repository builder creates these operations. The declaration
// supplies no shell text, mount path, dependency source or transfer operation.
internal static class OfficeNodeBuild
{
    internal const int Chunk = 12000;
    internal sealed record Reservation(Guid Environment, int Sequence, long Generation, string Digest);

    internal static bool Matches(string receipt, ComputeEnvironment env, ComputeOperation operation, int sequence)
    {
        if (operation.WorkloadJson == null || string.IsNullOrEmpty(receipt)) return false;
        var expected = new Reservation(env.Id, sequence, operation.Generation, ComputeBroker.Digest(operation.WorkloadJson));
        try { return JsonSerializer.Deserialize<Reservation>(receipt) == expected; }
        catch (JsonException) { return false; }
    }

    internal static async Task<bool> PrepareAsync(CSweetDbContext db, ComputeEnvironment env, ComputeOperation op,
        ComputeTemplate template, ComputeSpecification spec, ComputeWorkload? workload, Action<ComputeWorkload>? prepare,
        CancellationToken ct)
    {
        if (!OfficeComputePlacement.IsOfficeProvider(env.ProviderId) || env.ProviderNodeId is not Guid node ||
            spec.NetworkPolicy.Mode != ComputeNetworkMode.None || spec.Persistence != ComputePersistence.Ephemeral ||
            !template.Features.Contains("docker-apps-v1") ||
            !(await OfficeComputePlacement.WorkloadFeaturesAsync(db, node, ct)).Contains("office-npm-restore-v1")) return false;
        if (workload == null)
            return op.Action is InfrastructureActions.Provision or InfrastructureActions.Start or InfrastructureActions.Restart;
        if (workload.Command is not { Executable: "/bin/sh", WorkingDirectory: OfficeTestSoftware.Work,
                Arguments: ["-c", var script] } command || op.Action != InfrastructureActions.Execute) return false;
        if (workload.NodeDependencies is { } restore)
        {
            var json = await db.ComputeProjectPackages.AsNoTracking().Where(p => p.OrganizationId == env.OrganizationId &&
                p.WorkstreamId == env.WorkstreamId).Select(p => p.PinsJson).SingleOrDefaultAsync(ct);
            if (json == null || restore.Packages.Except(JsonSerializer.Deserialize<ComputeNodePackage[]>(json, ComputeProtocol.Json)!).Any())
                return false;
        }
        var first = op.IdempotencyKey!.EndsWith(":0", StringComparison.Ordinal);
        var verified = ComputeReviewTools.Preflight(template.ImageDigest, first) + script;
        prepare?.Invoke((workload with { Command = command with { Arguments = ["-c", verified] } }).Validate("linux"));
        return true;
    }

    internal static ComputeWorkload Create(Guid request, Guid attempt, byte[] source, int index)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        var root = $"{OfficeTestSoftware.Work}/review-{attempt:N}-{hash[..16]}";
        int parts = (source.Length + Chunk - 1) / Chunk;
        string script;
        ComputeNodeDependencies? restore = null;
        if (index < parts)
        {
            var offset = checked(index * Chunk);
            var data = Convert.ToBase64String(source, offset, Math.Min(Chunk, source.Length - offset));
            script = $"set -eu\nmkdir -p {root}\nprintf '%s' '{data}' | base64 -d | dd of={root}/source.zip bs=1 seek={offset} conv=notrunc status=none\n";
        }
        else if (index == parts)
        {
            var pins = DeliveryNodeDependencies.Read(source);
            restore = JsonSerializer.Deserialize<ComputeNodeDependencies>(JsonSerializer.Serialize(pins, ComputeProtocol.Json), ComputeProtocol.Json)!;
            script = DeliveryComputeTest.RestoreScript(root, hash, pins.LockfileSha256);
        }
        else
        {
            var step = index - parts;
            script = $"set -eu\ncd {root}\n" + (step switch
            {
                1 => "docker run --rm --pull=never --network=none -v \"$PWD/source:/app\" -w /app csweet/node:22 npm run build\n",
                2 => Export.ReplaceLineEndings("\n"),
                _ => $"/usr/bin/python3 -I -S -c 'import sys; f=open(\"output.zip\",\"rb\"); f.seek({checked((step - 3) * RepositoryGuest.Download)}); sys.stdout.buffer.write(f.read({RepositoryGuest.Download}))'\n"
            });
        }
        return new ComputeWorkload(new(request, "/bin/sh", OfficeTestSoftware.Work, ["-c", script], 30, 8192),
            NodeDependencies: restore).Validate("linux");
    }

    // The project container has exited and never mounted the archive's parent.
    private const string Export = """
        /usr/bin/python3 -I -S - <<'PY'
        import hashlib, pathlib, stat, zipfile
        root = pathlib.Path('source/dist')
        if root.is_symlink() or not root.is_dir(): raise ValueError('missing dist directory')
        total = count = 0
        with zipfile.ZipFile('output.zip','x',zipfile.ZIP_DEFLATED) as z:
            for path in root.rglob('*'):
                info = path.lstat()
                count += 1
                if count > 4096: raise ValueError('site entry limit')
                if stat.S_ISDIR(info.st_mode): continue
                if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1: raise ValueError('unsafe output')
                total += info.st_size
                if total > 16777216: raise ValueError('site byte limit')
                z.write(path, path.relative_to('source').as_posix())
        data = pathlib.Path('output.zip').read_bytes()
        print(len(data), hashlib.sha256(data).hexdigest())
        PY
        """ + "\n";
}
