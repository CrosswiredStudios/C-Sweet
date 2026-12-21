using System.Text;
using CSweet.Contracts.SourceControl;

namespace CSweet.TrustedServices;

public sealed partial class InternalGitRepositoryStore
{
    private async Task<DeliveryResolutionComparison?> CompareResolutionAsync(string repository, string? basis,
        string source, string target, CancellationToken ct)
    {
        if (basis is null) return null;
        ValidateSha(basis);
        var parents = (await RunAsync(repository, ["show", "-s", "--format=%P", basis], ct)).Trim().Split(' ');
        if (parents.Length != 2 || parents[0] != target ||
            (await RunAsync(repository, ["merge-base", basis, source], ct)).Trim() != basis) return null;

        // Check the entire replacement across all checkpoints. Mode changes, renames,
        // unrelated edits and ambiguous markers cannot qualify for a lighter review.
        var paths = (await RunAsync(repository,
            ["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--name-only", "-z", basis, source, "--"], ct))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length is 0 or > 32) return null;
        string? side = null;
        var retainsBoth = true;
        var count = 0;
        foreach (var path in paths)
        {
            var original = await ReadResolutionTextAsync(repository, basis, path, ct);
            var resolved = await ReadResolutionTextAsync(repository, source, path, ct);
            if (original is null || resolved is null ||
                CompareHunks(original, resolved, parents[0], parents[1]) is not { } comparison) return null;
            if (side is not null && side != comparison.Side) return null;
            side = comparison.Side;
            retainsBoth &= comparison.RetainsBoth;
            count += comparison.Count;
        }
        return new(side!, retainsBoth, count, paths);
    }

    // Reconstruct both possible whole-file choices, retaining every byte outside the
    // conflict regions. A mix of sides, even across different hunks, needs full review.
    private static (string Side, bool RetainsBoth, int Count)? CompareHunks(
        string original, string resolved, string target, string source)
    {
        var left = new StringBuilder();
        var right = new StringBuilder();
        var targetKeepsSource = true;
        var sourceKeepsTarget = true;
        var count = 0;
        var hunks = ConflictHunks(original, target, source);
        if (hunks is null || HasMarkers(resolved)) return null;
        var position = 0;
        foreach (var (start, next, a, b) in hunks)
        {
            left.Append(original, position, start - position).Append(a);
            right.Append(original, position, start - position).Append(b);
            // An empty alternative can be an intentional deletion. Never ignore whitespace,
            // normalize syntax or consider a substring of a line to be a retained change.
            targetKeepsSource &= !string.IsNullOrWhiteSpace(b) && ("\n" + a).Contains("\n" + b, StringComparison.Ordinal);
            sourceKeepsTarget &= !string.IsNullOrWhiteSpace(a) && ("\n" + b).Contains("\n" + a, StringComparison.Ordinal);
            position = next;
            count++;
        }
        var matchesTarget = left.Append(original.AsSpan(position)).Equals(resolved.AsSpan());
        var matchesSource = right.Append(original.AsSpan(position)).Equals(resolved.AsSpan());
        if (matchesTarget == matchesSource) return null;
        return matchesTarget ? ("target", targetKeepsSource, count) : ("source", sourceKeepsTarget, count);
    }

    private sealed record ConflictHunk(int Start, int Next, string Target, string Source);

    private static bool HasMarkers(string value) => value.Contains("<<<<<<<") || value.Contains(">>>>>>>") ||
        value.Contains("|||||||") || value.Contains("=======");

    private static List<ConflictHunk>? ConflictHunks(string original, string target, string source)
    {
        var hunks = new List<ConflictHunk>();
        var position = 0;
        while (position < original.Length)
        {
            var start = original.IndexOf("<<<<<<<", position, StringComparison.Ordinal);
            if (start < 0) break;
            if (start > 0 && original[start - 1] != '\n') return null;
            var open = "<<<<<<< " + target + "\n";
            const string middle = "\n=======\n";
            var close = "\n>>>>>>> " + source + "\n";
            if (!original.AsSpan(start).StartsWith(open, StringComparison.Ordinal)) return null;
            var first = start + open.Length;
            var split = original.IndexOf(middle, first - 1, StringComparison.Ordinal);
            if (split < 0) return null;
            var second = split + middle.Length;
            var end = original.IndexOf(close, second - 1, StringComparison.Ordinal);
            if (end < 0) return null;
            var a = original[first..(split + 1)];
            var b = original[second..(end + 1)];
            if (HasMarkers(a) || HasMarkers(b)) return null;
            position = end + close.Length;
            hunks.Add(new(start, position, a, b));
        }
        return hunks.Count > 0 ? hunks : null;
    }

    private async Task<string?> ReadResolutionTextAsync(string repository, string tree, string path, CancellationToken ct)
    {
        var entry = await RunAsync(repository, ["ls-tree", "-l", "-z", tree, "--", ":(literal)" + path], ct);
        var fields = entry.Split('\t', 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is not ["100644", "blob", var id, var size] || !int.TryParse(size, out var length) ||
            length > Math.Min(1048576, _options.MaximumOutputBytes)) return null;
        var text = await RunAsync(repository, ["cat-file", "blob", id], ct);
        return Encoding.UTF8.GetByteCount(text) == length && !text.Contains('\0') && !text.Contains('\uFFFD') ? text : null;
    }
}
