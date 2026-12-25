using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Reconstruct the archive only from adjacent, acknowledged transfers for this candidate.</summary>
internal sealed record OfficeTestArchive(byte[] Source, string[] Segments, bool Assembled, ComputeWorkload? Restore)
{
    internal static async Task<OfficeTestArchive?> ReadAsync(CSweetDbContext db, ComputeEnvironment env,
        ComputeOperation op, OfficeTestSoftware.TestCommand test, string commit, string root, CancellationToken ct)
    {
        // At most one assembly and one managed restore can separate the transfer from validation.
        // The SDK uses a byte[] for the whole ZIP and a separate provider operation per segment.
        var step = test.Step;
        var limit = Math.Min(step, Array.MaxLength / ComputeBuildArchive.MaximumBytes + 3);
        var rows = await db.ComputeOperations.AsNoTracking().Where(x => x.EnvironmentId == env.Id &&
            x.OrganizationId == env.OrganizationId && x.InstallationId == env.InstallationId &&
            x.Generation < op.Generation && x.Generation >= op.Generation - limit &&
            x.Action == InfrastructureActions.Execute && x.Status == "Completed" && x.CompletedAt != null &&
            x.FailureCode == null && x.WorkloadJson != null && x.ResultJson != null)
            .OrderByDescending(x => x.Generation)
            .Select(x => new { x.Generation, x.IdempotencyKey, x.WorkloadJson, x.ResultJson }).ToListAsync(ct);

        var parts = new List<ComputeBuildArchive>();
        string? assembly = null;
        ComputeWorkload? restore = null;
        var generation = op.Generation;
        var restarted = false;
        foreach (var row in rows)
        {
            if (row.Generation != --generation ||
                JsonSerializer.Deserialize<ComputeWorkload>(row.WorkloadJson!, ComputeProtocol.Json) is not { } request) return null;
            var result = JsonSerializer.Deserialize<ComputeWorkloadResult>(row.ResultJson!, ComputeProtocol.Json);
            step--;
            if (request.BuildArchive is { } part)
            {
                if (row.IdempotencyKey != $"{test.Key}:source:{step}" || part.SourceCommitSha != commit ||
                    result is not { ErrorCode: null, BuildArchive: { } receipt } ||
                    receipt != new ComputeBuildArchiveReceipt(commit, part.BuildSha256, part.Length) ||
                    parts.Count > 0 && part.Length != ComputeBuildArchive.MaximumBytes) return null;
                parts.Add(part.Validate());
                continue;
            }
            if (row.IdempotencyKey != $"{test.Key}:cmd:{step}" ||
                request.Command is not { Executable: "/bin/sh", WorkingDirectory: OfficeTestSoftware.Work,
                    Arguments: ["-c", var script] } command ||
                result is not { ErrorCode: null, Command: { ExitCode: 0, ErrorCode: null, TimedOut: false } success } ||
                success.RequestId != command.RequestId) return null;
            if (parts.Count != 0)
            {
                // A restarted upload follows an earlier complete assembly in the same execution.
                restarted = request.NodeDependencies == null;
                break;
            }
            if (assembly != null) return null;
            if (request.NodeDependencies == null) assembly = script;
            else if (restore == null) restore = request;
            else return null;
        }
        if (parts.Count == 0 || step != 0 && !restarted || assembly == null && restore != null) return null;
        parts.Reverse();
        var size = parts.Sum(p => (long)p.Length);
        if (size > Array.MaxLength) return null;
        var bytes = new byte[size];
        var position = 0;
        foreach (var part in parts)
        {
            var start = position;
            for (var offset = 0; offset < part.Length; offset += ComputeBuildArchive.PartBytes)
            {
                var chunk = await ComputeBuildInputStore.ReadAsync(db, env.OrganizationId, env.InstallationId, part, offset, ct);
                chunk.CopyTo(bytes, position);
                position += chunk.Length;
            }
            if (Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(start, part.Length))) != part.BuildSha256) return null;
        }
        var archive = new OfficeTestArchive(bytes, parts.Select(p => p.BuildSha256).ToArray(), assembly != null, restore);
        return assembly == null || archive.MatchesAssembly(assembly, root) ? archive : null;
    }

    // Pin the complete guest program independently of the agent package. Only the platform's
    // review path, verified segment hashes, byte count and full digest may vary. The SDK
    // callback regression checks this allowlist against DeliveryComputeTest.AssembleSource.
    internal bool MatchesAssembly(string script, string root)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Source));
        return script == ($"""
set -eu
/usr/bin/python3 - <<'PY'
import hashlib,os,stat,tempfile
work='/var/lib/csweet-compute/work'
target='{root}'
os.makedirs(target,mode=0o700,exist_ok=True)
if os.path.realpath(target)!=target: raise ValueError('invalid source directory')
digest=hashlib.sha256()
with tempfile.TemporaryDirectory(dir=target) as tmp:
 path=os.path.join(tmp,'source.zip')
 with open(path,'xb') as dest:
  for key in '{string.Join(" ", Segments)}'.split():
   src=os.path.join(work,'browser-'+key,'build.zip')
   if os.path.realpath(src)!=src: raise ValueError('invalid input path')
   with os.fdopen(os.open(src,os.O_RDONLY|os.O_NOFOLLOW|os.O_NONBLOCK),'rb') as f:
    if not stat.S_ISREG(os.fstat(f.fileno()).st_mode): raise ValueError('invalid input')
    part=hashlib.sha256()
    while data:=f.read(65536):
     part.update(data)
     digest.update(data)
     dest.write(data)
    if part.hexdigest()!=key: raise ValueError('input segment changed')
  if dest.tell()!={Source.Length} or digest.hexdigest()!='{digest}': raise ValueError('source archive mismatch')
 os.replace(path,os.path.join(target,'source.zip'))
PY
""").ReplaceLineEndings("\n");
    }
}
