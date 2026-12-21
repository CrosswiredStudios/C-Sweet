using CSweet.Contracts.SourceControl;

namespace CSweet.TrustedServices;

public sealed partial class InternalGitRepositoryStore
{
    private async Task<GitHistoryPage> ReadProvenanceAsync(string repository, GitHistoryReadRequest request, CancellationToken ct)
    {
        var query = request.Query!;
        if (request.PublicationCommitSha != request.AssignedCommitSha || request.Offset != 0)
            throw new ArgumentException("Use the pinned assignment for provenance reads.");
        if (query.Path is { } path)
        {
            ValidateLockPath(path);
            if (path.Length > 512) throw new ArgumentException("File path exceeds the history limit.");
        }
        var basis = request.AssignedCommitSha;
        GitProvenance details;
        if (query is { Operation: "blame", Path: not null, StartLine: >= 1 and <= 10000000,
            LineCount: >= 1 and <= 100, Offset: 0, CommitSha: null })
        {
            var text = await ReadResolutionTextAsync(repository, basis, query.Path, ct)
                ?? throw new ArgumentException("Blame requires a regular UTF-8 file up to 1 MiB in the assigned snapshot.");
            var last = text.AsSpan().Count('\n') + (text.Length > 0 && !text.EndsWith('\n') ? 1 : 0);
            if (query.StartLine > last) throw new ArgumentException("The start line is beyond the end of the assigned file.");
            var count = Math.Min(query.LineCount, last - query.StartLine + 1);
            var output = await RunAsync(repository, ["blame", "--no-textconv", "--line-porcelain",
                "-L", $"{query.StartLine},+{count}", basis, "--", query.Path], ct);
            var lines = ParseBlame(output, query.StartLine, count);
            details = new(basis, query.Path, lines, null, [], null, null, false);
        }
        else if (query is { Operation: "show", Offset: >= 0 and <= 4000000, StartLine: 1, LineCount: 20 })
        {
            var commit = query.CommitSha?.ToLowerInvariant() ?? basis;
            ValidateSha(commit);
            if (commit != basis)
            {
                // Check before inspecting any metadata. Missing and unrelated objects have the same response.
                string common;
                try { common = (await RunAsync(repository, ["merge-base", basis, commit], ct, allowNoMatch: true)).Trim(); }
                catch (InvalidOperationException) { common = ""; }
                if (common != commit) throw new UnauthorizedAccessException("The commit is outside the assigned history.");
            }
            var metadata = (await RunAsync(repository, ["show", "-s", "--no-notes", "--format=%P%x00%B", commit, "--"], ct)).Split('\0', 2);
            if (metadata.Length != 2) throw new InvalidDataException("Git commit metadata is unavailable.");
            var parents = metadata[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parents.Length > 64) throw new InvalidDataException("Too many commit parents.");
            foreach (var parent in parents) ValidateSha(parent);
            var message = metadata[1].TrimEnd();
            var args = new List<string> { "show", "--format=", "--no-notes", "--no-textconv", "--no-ext-diff",
                "--no-renames", "--diff-merges=first-parent", "--root", "--patch", commit, "--" };
            if (query.Path is not null) args.Add(":(literal)" + query.Path);
            var patch = await RunAsync(repository, [.. args], ct);
            if (patch.Length > 4000000) throw new InvalidOperationException("Limit this commit to one file.");
            if (query.Offset > patch.Length || query.Offset < patch.Length && char.IsLowSurrogate(patch[query.Offset]))
                throw new ArgumentException("Use a patch offset returned by git_show.");
            var end = Math.Min(patch.Length, query.Offset + 12000);
            if (end < patch.Length && char.IsHighSurrogate(patch[end - 1])) end--;
            details = new(commit, query.Path, [], ClipHistory(message, 2048), parents,
                patch[query.Offset..end], end < patch.Length ? end : null, message.Length > 2048);
        }
        else throw new ArgumentException("Invalid Git history request.");
        return new(request.RepositoryId, basis, basis, basis, "", request.DefaultBranch, null, false, [], null) { Details = details };
    }

    private static string ClipHistory(string text, int length) => text.Length <= length ? text :
        text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private static IReadOnlyList<GitLineOrigin> ParseBlame(string output, int start, int count)
    {
        using var reader = new StringReader(output);
        var lines = new List<GitLineOrigin>();
        while (reader.ReadLine() is { } header)
        {
            var parts = header.Split(' ');
            if (parts.Length is not (3 or 4) || !int.TryParse(parts[1], out var original) ||
                !int.TryParse(parts[2], out var line) || line != start + lines.Count)
                throw new InvalidDataException("Unexpected blame attribution.");
            ValidateSha(parts[0]);
            var subject = "";
            string? field;
            while ((field = reader.ReadLine()) is not null && !field.StartsWith('\t'))
                if (field.StartsWith("summary ", StringComparison.Ordinal)) subject = field[8..];
            if (field is null) throw new InvalidDataException("Incomplete blame attribution.");
            lines.Add(new(line, original, parts[0], ClipHistory(subject, 160), ClipHistory(field[1..], 256),
                subject.Length > 160 || field.Length > 257));
        }
        if (lines.Count != count) throw new InvalidDataException("Incomplete blame response.");
        return lines;
    }
}
