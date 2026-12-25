extern alias Quality;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Q = Quality::CSweet.Agent.QA.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    // Live only. The container receives read-only inputs, no credentials,
    // network, project mounts or writable host paths. The QA agent validates
    // the returned report and screenshot against its own fresh request.
    private static async Task<Q.LocalBrowserResult> RunCheckoutAsync(Q.LocalBrowserRun run, string folder, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("retained-checkout-");
        try
        {
            using (var archive = new ZipArchive(new MemoryStream(run.Build, false)))
                archive.ExtractToDirectory(Path.Combine(dir.FullName, "candidate"));
            foreach (var file in new[] { "qa-vite-launch.cjs", "qa-local-browser.cjs", "qa-request-policy.cjs" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "RetainedRunner", file), Path.Combine(dir.FullName, file));
            await File.WriteAllTextAsync(Path.Combine(dir.FullName,"request.json"), JsonSerializer.Serialize(new {
                requestId = run.RequestId, sourceCommitSha = run.Commit, buildSha256 = run.BuildHash, scaffold = run.Scaffold,
                candidateDigest = run.CandidateDigest, verifySetup = run.VerifySetup }), ct);
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "run","--rm","--network","none","--cap-drop","ALL","--security-opt","no-new-privileges",
                "--cpus","3","--memory","3g","--pids-limit","384","--entrypoint","sh",
                "--mount",$"type=bind,src={dir.FullName},target=/input,readonly",
                "--mount",$"type=bind,src={Path.Combine(folder,"cache26")},target=/cache,readonly",
                "csweet/ticket-replay-qa:office-24.15.0","-c","""
                    set -eu
                    mkdir /tmp/csweet-developer /tmp/replay
                    cd /tmp/replay
                    mkdir evidence
                    cp -R /input/* .
                    cp -R /usr/lib/csweet/toolchains/node-typescript/npm-cache /tmp/csweet-developer/.npm
                    cp -R /cache/_cacache /tmp/csweet-developer/.npm/
                    export NODE_PATH=/opt/browser/node_modules
                    timeout 150 node qa-vite-launch.cjs "$(cat request.json)" >&2
                    node -e "for(const f of ['result.json','dev.png']) console.log(require('fs').readFileSync('evidence/'+f).toString('base64'))"
                    """.ReplaceLineEndings("\n") }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) Console.WriteLine($"Isolated checkout failed ({process.ExitCode}): {await errors}");
            Assert.True(process.ExitCode == 0, await errors);
            var files = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, files.Length);
            using var report = JsonDocument.Parse(Convert.FromBase64String(files[0]));
            var data = report.RootElement;
            Assert.True(data.GetProperty("browserWebAudioAvailable").GetBoolean(), "Chromium did not expose the required Web Audio API.");
            if (run.VerifySetup) Console.WriteLine(data.GetProperty("setupCheck").GetString());
            var typeCheck = data.GetProperty("typeScriptBrowserCheck").GetString();
            Console.WriteLine(typeCheck);
            Assert.StartsWith("Project tsc --noEmit passed", typeCheck);
            Assert.Equal(run.RequestId, data.GetProperty("requestId").GetGuid());
            Assert.True(data.GetProperty("previewRendered").GetBoolean());
            Console.WriteLine($"Checkout {run.RequestId} on {run.Commit}, steps {data.GetProperty("steps")}.");
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                using (var file = zip.CreateEntry("result.json").Open()) file.Write(Convert.FromBase64String(files[0]));
                using var image = zip.CreateEntry("dev.png").Open();
                image.Write(Convert.FromBase64String(files[1]));
            }
            return new(bytes.ToArray());
        }
        finally { dir.Delete(true); }
    }
}
