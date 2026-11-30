using System.Diagnostics;
using CSweet.Compute.Contracts;

namespace CSweet.Compute.Guest;

internal sealed class OpenRcComputeGuestProcess(ComputeGuestCommand input) : IComputeGuestProcess
{
    internal const string GroupRoot = "/sys/fs/cgroup/csweet-compute";
    internal const string Supervisor = "/opt/csweet/compute-guest/supervise-command.py";
    private readonly ComputeGuestCommand command = input.ValidateAndSnapshot("linux");
    private readonly string group = Guid.NewGuid().ToString("N");
    private Process? process;
    public Stream StandardOutput => process?.StandardOutput.BaseStream ?? Stream.Null;
    public Stream StandardError => process?.StandardError.BaseStream ?? Stream.Null;

    public Task StartAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (process != null) throw new InvalidOperationException("Guest command already started.");
        var start = new ProcessStartInfo("/usr/bin/python3") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment.Clear();
        foreach (var arg in new[] { "-I", Supervisor, group, command.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            command.WorkingDirectory, command.Executable }.Concat(command.Arguments))
            start.ArgumentList.Add(arg);
        process = Process.Start(start) ?? throw new IOException("Guest supervisor failed to start.");
        return Task.CompletedTask;
    }

    public async Task<int> WaitForExitAsync(CancellationToken token)
    {
        if (process == null) throw new InvalidOperationException("Guest command has not started.");
        await process.WaitForExitAsync(token);
        return process.ExitCode;
    }

    public async Task StopAsync(CancellationToken token)
    {
        if (process == null) return;
        // EOF also occurs if the guest service dies. The supervisor owns admission and cleanup.
        process.StandardInput.Close();
        await process.WaitForExitAsync(token);
        if (Directory.Exists(Path.Combine(GroupRoot, group)))
            throw new IOException("Guest command cgroup cleanup could not be confirmed.");
    }

    public void Dispose() => process?.Dispose();
}
