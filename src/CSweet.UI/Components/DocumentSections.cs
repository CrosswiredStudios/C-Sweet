using Markdig;
using Markdig.Syntax;

namespace CSweet.UI.Components;

/// <summary>Partition the source at top-level ATX headings. Keep the original text, including front matter,
/// nested headings, fences and line endings, rather than round-tripping a rendered Markdown tree.</summary>
public sealed class DocumentSections
{
    public sealed record Section(string Title, string Body, string Source);
    private readonly string _marker, _newline;
    public string Introduction { get; }
    public IReadOnlyList<Section> Items { get; }

    public DocumentSections(string markdown, int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, 6);
        _marker = new string('#', level);
        _newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var starts = Markdown.Parse(markdown).OfType<HeadingBlock>()
            .Where(h => h.Level == level && h.Column == 0 && markdown.AsSpan(h.Span.Start).StartsWith(_marker, StringComparison.Ordinal))
            .Select(h => h.Span.Start).Append(markdown.Length).ToArray();
        Introduction = markdown[..starts[0]];
        var items = new List<Section>();
        for (int i = 0; i < starts.Length - 1; i++)
        {
            var source = markdown[starts[i]..starts[i + 1]];
            var end = source.IndexOf('\n');
            items.Add(new Section(source[level..(end < 0 ? source.Length : end)].Trim(),
                end < 0 ? "" : source[(end + 1)..], source));
        }
        Items = items;
    }

    public string Move(int index, int to)
    {
        var items = Items.ToList();
        var item = items[index];
        items.RemoveAt(index);
        items.Insert(to, item);
        return Join(items.Select(x => x.Source));
    }

    public string Replace(int index, string title, string body)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Contains('\r') || title.Contains('\n'))
            throw new ArgumentException("Enter a single-line heading.", nameof(title));
        var sources = Items.Select(x => x.Source).ToList();
        var source = $"{_marker} {title.Trim()}{_newline}{body}";
        if (index == Items.Count) sources.Add(source);
        else sources[index] = source;
        return Join(sources);
    }

    public string Remove(int index)
    {
        var items = Items.Select(x => x.Source).ToList();
        items.RemoveAt(index);
        return Join(items);
    }

    private string Join(IEnumerable<string> sources)
    {
        var result = new System.Text.StringBuilder(Introduction);
        foreach (var source in sources)
        {
            if (result.Length != 0 && result[^1] != '\n') result.Append(_newline);
            result.Append(source);
        }
        return result.ToString();
    }
}
