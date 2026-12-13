using System.Net.Http.Json;
using CSweet.Contracts.Plugins;
using CSweet.UI.Localization;
using Glyph = MudBlazor.Icons.Material.Outlined;

namespace CSweet.UI.Components;

public sealed record DocumentStarter(string Type, string? LabelKey, string Icon, string Tone, string? ContentKey = null)
{
    public IReadOnlyList<InstalledDocumentView> Views { get; init; } = [];
    public bool Installed => LabelKey is null;
    public string Label(IAppLocalizer localizer) => LabelKey is null ? FriendlyName(Type) : localizer[LabelKey];
    public string Description => string.Join(" · ", Views.Select(x => x.View.Title)
        .Prepend(FriendlyName(Type)).Distinct(StringComparer.OrdinalIgnoreCase));

    public static readonly DocumentStarter Blank = new("document", "Documents.Blank", Glyph.Description, "violet");

    public static IReadOnlyList<DocumentStarter> All { get; } =
    [
        Blank,
        new("meeting-notes", "Documents.MeetingNotes", Glyph.EventNote, "blue", "Documents.NotesContent"),
        new("project-brief", "Documents.ProjectBrief", Glyph.Flag, "mint", "Documents.BriefContent"),
        new("checklist", "Documents.Checklist", Glyph.Checklist, "peach", "Documents.ChecklistContent")
    ];

    public static DocumentStarter? Find(string type) => All.FirstOrDefault(x => x.Type == type);

    public static string ViewIcon(DocumentViewDeclaration view) =>
        view.Layout == "outline" ? Glyph.FormatListNumbered : Glyph.ViewKanban;

    // Views for the same type share one document, even across different providers.
    public static IReadOnlyList<DocumentStarter> ForViews(IEnumerable<InstalledDocumentView> views)
    {
        var byType = views.ToLookup(x => x.View.DocumentType, StringComparer.Ordinal);
        var starters = All.Select(x => byType.Contains(x.Type)
            ? x with { Views = byType[x.Type].ToArray() } : x).ToList();
        var index = 1;
        foreach (var group in byType.Where(x => Find(x.Key) is null))
        {
            var primary = group.First().View;
            var tone = primary.Layout == "outline" ? "indigo" :
                primary.Title.Equals(FriendlyName(group.Key), StringComparison.OrdinalIgnoreCase) ? "rose" : "blue";
            starters.Insert(index++, new(group.Key, null, ViewIcon(primary), tone) { Views = group.ToArray() });
        }
        return starters;
    }

    public static async Task<IReadOnlyList<DocumentStarter>?> LoadAsync(HttpClient http, Guid organizationId)
    {
        try
        {
            var views = await http.GetFromJsonAsync<InstalledDocumentView[]>($"api/organizations/{organizationId:D}/documents/views");
            return ForViews(views ?? []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static string FriendlyName(string type)
    {
        var name = type.Replace('-', ' ').Replace('_', ' ').Replace('.', ' ').Trim();
        return name.Length == 0 ? type : char.ToUpper(name[0]) + name[1..];
    }
}
