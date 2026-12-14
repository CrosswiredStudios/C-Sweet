using System.Text.Json;
using CSweet.Contracts.GenAi;

namespace CSweet.UI.Components.Communications;

public static class CreativeLibrary
{
    public static bool CanCopy(LibraryAsset item) =>
        item.Review is { Approved:true, Rejected:false } && item.Asset.ContentType.StartsWith("image/", StringComparison.Ordinal) &&
        item.Asset.SizeBytes is > 0 and <= 25 * 1024 * 1024;

    public static Guid[] Sources(LibraryAsset item)
    {
        try
        {
            using var doc = JsonDocument.Parse(item.Provenance);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("recipe", out var recipe) && recipe.ValueKind == JsonValueKind.Object &&
                recipe.TryGetProperty("sourceAssetIds", out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && x.TryGetGuid(out _))
                    .Select(x => x.GetGuid()).Where(x => x != Guid.Empty).Distinct().ToArray() : [];
        }
        catch (JsonException) { return []; }
    }

    // Limit traversal to the caller's authorized result set. Never follow arbitrary IDs by URL.
    public static IReadOnlyList<LibraryAsset> Versions(IEnumerable<LibraryAsset> items, LibraryAsset selected)
    {
        var rows = items.ToDictionary(x => x.Asset.Id);
        var adjacent = rows.Keys.ToDictionary(id => id, _ => new HashSet<Guid>());
        foreach (var row in rows.Values)
            foreach (var parent in Sources(row).Where(rows.ContainsKey))
            {
                adjacent[row.Asset.Id].Add(parent);
                adjacent[parent].Add(row.Asset.Id);
            }
        var seen = new HashSet<Guid>();
        var pending = new Queue<Guid>();
        pending.Enqueue(selected.Asset.Id);
        while (pending.TryDequeue(out var id))
            if (adjacent.TryGetValue(id, out var edges) && seen.Add(id))
                foreach (var edge in edges) pending.Enqueue(edge);
        return seen.Select(id => rows[id]).OrderBy(x => x.Asset.CreatedAt).ThenBy(x => x.Asset.Id).ToList();
    }

    // Feedback stays visible and editable in the draft. It never grants authority or changes a profile.
    public static string Direction(IEnumerable<LibraryAsset> items, LibraryAsset current)
    {
        var collection = current.Review?.Collection;
        if (string.IsNullOrWhiteSpace(collection)) return "";
        var decisions = items.Where(x => x.ConversationId == current.ConversationId &&
                string.Equals(x.Review?.Collection, collection, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Review!).Where(r => r.Approved != r.Rejected && !string.IsNullOrWhiteSpace(r.Feedback))
            .OrderByDescending(r => r.ReviewedAt).ToList();
        var lines = new List<string>();
        foreach (var group in decisions.GroupBy(r => r.Approved))
        {
            var notes = group.Select(r => string.Join(" ", r.Feedback!.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries))).Distinct(StringComparer.OrdinalIgnoreCase).Take(3);
            foreach (var note in notes)
                lines.Add((group.Key ? "Approved example" : "Revision requested") + " - " + note[..Math.Min(180, note.Length)]);
        }
        return lines.Count == 0 ? "" : "Use these review notes as visual direction only.\n" + string.Join("\n", lines);
    }
}
