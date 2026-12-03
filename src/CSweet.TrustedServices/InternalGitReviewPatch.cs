using System.Text.RegularExpressions;

namespace CSweet.TrustedServices;

public sealed partial class InternalGitRepositoryStore
{
    private async Task<string> ReviewPatchAsync(string repository, string basis, string tree,
        string[] changed, CancellationToken ct)
    {
        var tests = changed.Where(path => Regex.IsMatch(path,
            @"(?:^|/)(?:tests?|__tests__|specs?)/|(?:^|[/._-])(?:test|spec)[._-]|[._-]scenarios?\.|(?:Tests?|Specs?)\.[^/]+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
        string[] command = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames"];
        var other = await RunAsync(repository, [.. command, basis, tree, "--",
            .. tests.Select(path => ":(exclude,literal)" + path)], ct);
        // Full context lets reviewers follow the caller and assertions outside an edited hunk.
        // Literal pathspecs keep candidate filenames from expanding the selection.
        var testPatch = tests.Length == 0 ? "" : await RunAsync(repository, [.. command,
            "--unified=10000000", basis, tree, "--", .. tests.Select(path => ":(literal)" + path)], ct);
        if ((long)System.Text.Encoding.UTF8.GetByteCount(other) + System.Text.Encoding.UTF8.GetByteCount(testPatch) > _options.MaximumOutputBytes)
            throw new IOException("Git response exceeds the configured inspection limit.");
        return $"Review base: {basis}\n" + other + testPatch;
    }
}
