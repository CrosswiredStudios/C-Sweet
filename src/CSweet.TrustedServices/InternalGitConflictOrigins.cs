using CSweet.Contracts.SourceControl;

namespace CSweet.TrustedServices;

public sealed partial class InternalGitRepositoryStore
{
    // Blame the actual parent lines, never the synthetic markers. Ambiguous matches
    // are omitted. Optional history must not prevent delivery of a valid repair base.
    private async Task<IReadOnlyList<DeliveryConflictOrigin>> ConflictOriginsAsync(string repository, string basis,
        IReadOnlyList<string> paths, string target, string source, CancellationToken ct)
    {
        var origins = new List<DeliveryConflictOrigin>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var remaining = 8;
            foreach (var path in paths.Take(6))
            {
                var original = await ReadResolutionTextAsync(repository, basis, path, budget.Token);
                if (original is null || ConflictHunks(original, target, source) is not { } hunks) continue;
                var left = await ReadResolutionTextAsync(repository, target, path, budget.Token);
                var right = await ReadResolutionTextAsync(repository, source, path, budget.Token);
                for (var i = 0; i < hunks.Count && remaining > 0; i++, remaining--)
                {
                    await ReadSideAsync(left, hunks[i].Target, "target", target, i + 1);
                    await ReadSideAsync(right, hunks[i].Source, "source", source, i + 1);
                }
                if (remaining == 0 || origins.Count >= 24) break;

                async Task ReadSideAsync(string? parent, string text, string side, string sha, int hunk)
                {
                    if (parent is null || text.Length == 0 || origins.Count >= 24) return;
                    var lines = "\n" + parent;
                    var needle = "\n" + text;
                    var offset = lines.IndexOf(needle, StringComparison.Ordinal);
                    if (offset < 0 || lines.LastIndexOf(needle, StringComparison.Ordinal) != offset) return;
                    var start = parent.AsSpan(0, offset).Count('\n') + 1;
                    var count = Math.Min(128, text.AsSpan().Count('\n'));
                    if (count == 0) return;
                    var output = await RunAsync(repository,
                        ["blame", "--no-textconv", "--incremental", "-L", $"{start},+{count}", sha, "--", path], budget.Token);
                    var subjects = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var block in output.Split('\n'))
                    {
                        if (block.StartsWith("summary ", StringComparison.Ordinal) && origins.Count > 0)
                        {
                            var last = origins[^1];
                            var subject = string.Concat(block[8..].EnumerateRunes().Take(160));
                            subjects[last.CommitSha] = subject;
                            origins[^1] = last with { Subject = subject };
                        }
                        else if (block.Length > 40 && block[40] == ' ' && block.Split(' ') is [var commit, _, var line, var size] &&
                            commit.All(Uri.IsHexDigit) && int.TryParse(line, out var first) && int.TryParse(size, out var length) &&
                            first >= start && length > 0 && length <= start + count - first)
                        {
                            if (origins.Count >= 24) break;
                            origins.Add(new(path, hunk, side, first, length, commit, subjects.GetValueOrDefault(commit, "")));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
        ct.ThrowIfCancellationRequested();
        return origins;
    }
}
