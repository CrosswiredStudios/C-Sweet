using System.Net.Http.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.TaxEngine.Forms;

namespace CSweet.UI.Components.Finance;

// A read-only projection. Never create a conversation, mark it read, copy personal
// data into a company artifact or associate a filing event with an unproven draft.
public sealed record TaxCaseHistory(Guid Organization, Guid Member, Guid? Preparer, bool Personal, int Year, string Alias)
{
    internal string Scope => Personal ? "personal" : "business";
    internal string Title => $"{Scope} {Year}" + (Alias == "" ? "" : " " + Alias);
    private string Hub => $"api/organizations/{Organization}/communications/hub";
    public sealed record Snapshot(Guid Id, long Sequence, DateTimeOffset Created, string Kind, string Status,
        string Body, bool Exportable);

    public async Task<Snapshot[]> ReadAsync(HttpClient http, CancellationToken token)
    {
        if (Preparer is not Guid agent || agent == Guid.Empty || Member == Guid.Empty || agent == Member) return [];
        var hub = await http.GetFromJsonAsync<CommunicationHubResponse>(Hub, token);
        if (hub == null || hub.CurrentOrganizationUserId != Member || hub.ViewedOrganizationUserId != Member ||
            hub.IsReadOnlyPerspective) throw new InvalidDataException();

        var chats = hub.Chats.Where(c => c is { IsPrivate: true, IsDirect: true, Participants.Count: 2 } &&
            c.Participants.Any(p => p.OrganizationUserId == Member && p.EmployeeType == "Human") &&
            c.Participants.Any(p => p.OrganizationUserId == agent && p.EmployeeType == "Agent")).ToArray();
        if (chats.Length == 0) return [];
        if (chats.Length != 1 || chats[0].Id == Guid.Empty) throw new InvalidDataException();

        var chat = chats[0].Id;
        var replies = await http.GetFromJsonAsync<CommunicationHubMessageResponse[]>($"{Hub}/chats/{chat}/messages", token)
            ?? throw new InvalidDataException();
        return replies.Where(m => m.ChatId == chat && m.Id != Guid.Empty && m.SenderOrganizationUserId == agent &&
                m.SenderEmployeeType == "Agent" && m.Content is { Length: > 0 and <= 256000 })
            .OrderByDescending(m => m.Sequence).DistinctBy(m => m.Id)
            .Select(Identify).OfType<Snapshot>().ToArray();
    }

    private Snapshot? Identify(CommunicationHubMessageResponse message)
    {
        string text = message.Content.ReplaceLineEndings("\n");
        string heading = text.Split('\n', 2)[0];
        Snapshot Item(string kind, string status, bool export = false) =>
            new(message.Id, message.Sequence, message.CreatedAt, kind, status, message.Content, export);
        if (ReturnForms2026.Matches(Title, text))
        {
            bool valid = ReturnForms2026.CanRecreateDraft(Title, text);
            return Item("Return forms", valid ? "Review draft" : "Text only · regenerate forms", valid);
        }
        if (heading == $"# Filing review · {Title}") return Item("Filing packet", "Review only");
        if (heading == $"## {Title} · preparation draft · USD")
            return Item("Workpapers", text.Contains("\nEstimate withheld") ? "Needs review" : "Estimate");
        if (heading == $"## {Title} · return checks") return Item("Return checks", "Checklist");
        return null;
    }

    public async Task<FilingEntry[]> FilingsAsync(HttpClient http, CancellationToken token)
    {
        var book = await http.GetFromJsonAsync<BookView>($"api/organizations/{Organization}/finance/{Scope}/books/USD", token);
        if (book?.Currency != "USD") throw new InvalidDataException();
        return book.Data.FilingHistory.Where(e => e.Report.Year == Year && (e.Report.Entity ?? "") == Alias)
            .Reverse().ToArray();
    }
}
