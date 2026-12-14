using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.BusinessAffairs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace CSweet.UI.Components.BusinessAffairs;

public partial class AffairsDesk : IDisposable
{
    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Parameter] public Guid OrganizationId { get; set; }
    [Parameter] public string Section { get; set; } = "overview";
    private static readonly (string Key, string Name)[] Pages =
    [
        ("overview","Overview"), ("company","Company"), ("ein","EIN & tax IDs"),
        ("filings","Filings"), ("documents","Documents"), ("dates","Dates & notices"), ("ip","IP records")
    ];
    private readonly CancellationTokenSource _life = new();
    private string Root => $"/organizations/{OrganizationId}";
    private string Api => $"api/organizations/{OrganizationId}/business-affairs";
    private string Link(string key) => Root + "/business-affairs" + (key == "overview" ? "" : "/" + key);
    private AffairsWorkspace? _workspace;
    private AffairsCompany _company = new();
    private AffairsRecord? _draft;
    private Guid? _selectedId, _deleting;
    private Guid? _retentionId;
    private DateOnly? _reviewOn;
    private bool _keep;
    private string? _error, _notice, _revealed, _previous;
    private bool _busy, _editing, _removeNumber;
    private string _einStage = "", _number = "", _destination = "company", _einRoute = "new";
    private IBrowserFile? _upload;
    private int _fileKey, _lead = 7;
    private string _filter = "";
    private string? _nextDestination;
    private Guid? _nextSelection;
    private string PanelKey => $"{_workspace!.ActorId}:" + string.Join(",", _workspace.Assistants.Select(a => a.EmployeeId));
    private (string Title, string Detail, string Section, string Button) Next
    {
        get
        {
            var saved = _workspace!;
            if (saved.Company.Structure == "" || saved.Company.State == "")
                return ("Complete your company profile", "Start a business or bring in your existing records.", "company", "Set up company");
            if (saved.Records.FirstOrDefault(x => x.Stage == "Returned") is { } returned)
                return ("Review a returned filing", returned.Title,
                    AffairsOptions.IntellectualProperty.Contains(returned.Topic) ? "ip" : "filings", "Review record");
            if (saved.Company.Structure is "llc" or "corporation" && saved.Company.Formed == null &&
                !saved.Records.Any(x => x.Topic == "formation" && x.Stage == "Accepted"))
                return ("Confirm formation", "Prepare a formation packet or add the formation date for an existing company.", "filings", "Review filings");
            if (saved.EinStage != "Issued")
                return ("Review your EIN options", "Check for an existing number before applying.", "ein", "Open EIN guide");
            if (saved.Protection?.CanStoreOriginal != false && !saved.Documents.Any(d => d.Category == "ein"))
                return ("Store the IRS confirmation", "Keep the original in the restricted register.", "documents", "Open documents");
            if (Upcoming.FirstOrDefault(i => i.ReminderId == null) is { } due)
                return ("Review a follow-up date", $"{due.Title} · {Date(due.Due)}", "dates", "Manage alerts");
            return ("Keep your records current", "Review applications, receipts and responses from issuing offices.", "filings", "Review records");
        }
    }
    private bool IsIp => Section == "ip";
    private string[] Topics => IsIp ? AffairsOptions.IntellectualProperty : AffairsOptions.Filings;
    private IEnumerable<AffairsRecord> Items => _workspace?.Records.Where(x => Topics.Contains(x.Topic)) ?? [];
    private IEnumerable<AffairsRecord> Upcoming => (_workspace?.Records ?? []).Where(x => x.Due != null && x.Stage != "Closed").OrderBy(x => x.Due);
    private AffairsRecord? Selected => _workspace?.Records.FirstOrDefault(x => x.Id == _selectedId);
    private AffairsRecord? AssistantRecord => ContextRecord is { Topic: "follow-up" } ? null : ContextRecord;
    private AffairsRecord? ContextRecord => Section == "documents"
        ? _workspace?.Records.FirstOrDefault(x => x.Id.ToString() == _destination)
        : _editing ? null : Selected;

    private void ShowDocuments(string destination)
    {
        _nextDestination = destination;
        Navigation.NavigateTo(Link("documents"));
    }

    private void ShowRecord(AffairsRecord record, string section)
    {
        _nextSelection = record.Id;
        Navigation.NavigateTo(Link(section));
    }

    private void ShowNext()
    {
        var next = Next;
        if (next.Section == "documents") ShowDocuments("ein");
        else if (next.Section is "filings" or "ip" && _workspace!.Records.FirstOrDefault(x => x.Stage == "Returned") is { } item)
            ShowRecord(item, next.Section);
        else Navigation.NavigateTo(Link(next.Section));
    }
    private IEnumerable<AffairsDocument> FilteredDocuments => _workspace?.Documents.Where(x =>
        _filter.Length == 0 || x.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
        Destination(x).Contains(_filter, StringComparison.OrdinalIgnoreCase)) ?? [];
    private string Destination(AffairsDocument doc) => doc.Category switch
    {
        "ein" => "EIN confirmation",
        "company" => "Company",
        _ => _workspace?.Records.FirstOrDefault(x => x.Id == doc.RecordId)?.Title ?? "Record"
    };
    private static string Date(DateOnly? date) => date?.ToString("MMM d, yyyy") ?? "No date";
    private static string Mask(string? digits) => digits == null ? "No number saved" : $"••-•••{digits}";

    protected override async Task OnInitializedAsync() => await Refresh();
    protected override void OnParametersSet()
    {
        if (Section == _previous) return;
        _previous = Section;
        ClearPrivateFields();
        _error = _notice = null;
        _editing = false;
        _draft = null;
        _deleting = null;
        _filter = "";
        _selectedId = _nextSelection ?? (Section is "filings" or "ip" ? Items.FirstOrDefault()?.Id : null);
        _nextSelection = null;
        _destination = Section == "documents" ? _nextDestination ?? "company" : "company";
        _nextDestination = null;
        _upload = null;
        if (_workspace != null) ResetForm();
    }

    private void ResetForm()
    {
        _retentionId = _deleting = null;
        _company = _workspace!.Company with { };
        _einStage = _workspace.EinStage;
        _einRoute = _einStage switch { "Issued" => "existing", "Checking existing EIN" or "Submitted" => "recover", _ => "new" };
        if (Section is "filings" or "ip" && Selected == null) _selectedId = Items.FirstOrDefault()?.Id;
    }

    private void ClearPrivateFields()
    {
        _number = "";
        _removeNumber = false;
        _revealed = null;
    }

    private async Task Reload()
    {
        using var response = await Http.GetAsync(Api, _life.Token);
        await Ensure(response);
        var view = await response.Content.ReadFromJsonAsync<AffairsWorkspace>(_life.Token);
        if (view == null || view.OrganizationId != OrganizationId) throw new InvalidOperationException();
        _workspace = view;
        ResetForm();
    }

    private async Task Ensure(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            _workspace = null;
            ClearPrivateFields();
            _error = "Business Affairs is available to the current human CEO in this business.";
        }
        else if (response.StatusCode == HttpStatusCode.Conflict)
            _error = "The record changed. Refresh and review the current version before saving again.";
        else if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable &&
            response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable) ClearPrivateFields();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(_life.Token);
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("message", out var message))
                _error = message.GetString();
        }
        else if (response.StatusCode == HttpStatusCode.NotFound) _error = "That record or event could not be found. Check Calendar or refresh.";
        response.EnsureSuccessStatusCode();
    }

    private async Task Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _error = _notice = null;
        try { await action(); }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception) { _error ??= "Could not confirm this request. Refresh to check the saved state."; }
        finally { _busy = false; }
    }

    private Task Refresh() => Run(async () =>
    {
        ClearPrivateFields();
        _editing = false;
        _draft = null;
        await Reload();
    });

    private async Task Commit(AffairsChange change, string notice)
    {
        using var response = await Http.PostAsJsonAsync(Api + "/changes", change, _life.Token);
        await Ensure(response);
        ClearPrivateFields();
        _editing = false;
        _draft = null;
        _upload = null;
        _fileKey++;
        _deleting = null;
        if (change.Record != null) _selectedId = change.Record.Id;
        await Reload();
        _notice = notice;
    }

    private Task SaveCompany() => Run(() => Commit(new(_workspace!.Revision, Guid.NewGuid(), Company: _company), "Company details saved."));
    private Task SaveEin() => Run(() => Commit(new(_workspace!.Revision, Guid.NewGuid(),
        Ein: new(_einStage, string.IsNullOrWhiteSpace(_number) ? null : _number.Trim(), _removeNumber)), "EIN record updated."));
    private Task SaveRecord() => Run(() => Commit(new(_workspace!.Revision, Guid.NewGuid(), Record: _draft),
        _draft?.Topic == "follow-up" ? "Follow-up saved. Review the date before adding a reminder." : "Record saved. Use the assistant to prepare a packet."));
    private Task Remove(Guid id) => Run(() => Commit(new(_workspace!.Revision, Guid.NewGuid(), RemoveDocument: id), "Original removed."));

    private void Review(AffairsDocument doc)
    {
        _deleting = null;
        _retentionId = doc.Id;
        _reviewOn = doc.ReviewOn;
        _keep = doc.Keep;
    }

    private Task SaveRetention(Guid id) => Run(() => Commit(new(_workspace!.Revision, Guid.NewGuid())
        { Retention = new(id, _reviewOn, _keep) }, "Retention settings saved."));

    private Task Reprotect() => Run(async () =>
    {
        using var response = await Http.PostAsync($"{Api}/protect?revision={_workspace!.Revision}", null, _life.Token);
        await Ensure(response);
        await Reload();
        _notice = _workspace.Protection?.PendingProtection > 0
            ? "Batch protected. Continue until all originals use separate keys."
            : "All records now use separate keys.";
    });
    private Task Reveal() => Run(async () =>
    {
        if (_revealed != null) { _revealed = null; return; }
        using var response = await Http.PostAsJsonAsync(Api + "/ein/reveal", new { }, _life.Token);
        await Ensure(response);
        var number = await response.Content.ReadFromJsonAsync<RevealedEin>(_life.Token);
        if (Section == "ein") _revealed = number?.Number;
    });

    private void Edit(AffairsRecord? record = null)
    {
        _draft = record == null ? new() { Topic = Topics[0] } : record with { };
        _editing = true;
        _error = _notice = null;
    }

    private void CancelEdit()
    {
        _editing = false;
        _draft = null;
        _error = null;
    }

    private void FileChanged(InputFileChangeEventArgs e)
    {
        _error = _notice = null;
        _upload = e.File;
        if (_upload.Size is <= 0 or > AffairsOptions.MaxFileBytes)
        {
            _upload = null;
            _error = "Choose one nonempty PDF, PNG or JPEG up to 5 MB.";
        }
    }

    private Task Upload() => Run(async () =>
    {
        if (_upload == null) return;
        var file = _upload;
        var target = _destination;
        var linked = Guid.TryParse(target, out var id);
        await using var input = file.OpenReadStream(AffairsOptions.MaxFileBytes, _life.Token);
        using var output = new MemoryStream();
        await input.CopyToAsync(output, _life.Token);
        var upload = new AffairsUpload(file.Name, linked ? "record" : target, linked ? id : null, output.ToArray());
        await Commit(new(_workspace!.Revision, Guid.NewGuid(), Upload: upload), "Original stored in restricted Documents.");
    });

    private Task Download(Guid id) => Run(async () =>
    {
        using var response = await Http.PostAsJsonAsync($"{Api}/originals/{id}", new { }, _life.Token);
        await Ensure(response);
        var file = await response.Content.ReadFromJsonAsync<AffairsDownload>(_life.Token) ?? throw new InvalidOperationException();
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", _life.Token, "./_content/CSweet.UI/businessAffairs.js");
        await module.InvokeVoidAsync("saveOriginal", _life.Token, file.Name, file.Content);
        _notice = "Download requested. Protect the local copy.";
    });

    private Task Reminder(AffairsRecord item, int? days, bool detach = false) => Run(async () =>
    {
        using var response = await Http.PostAsJsonAsync(Api + "/reminder",
            new AffairsReminder(_workspace!.Revision, item.Id, days, detach), _life.Token);
        await Ensure(response);
        await Reload();
        _notice = detach ? "Link removed. The Calendar event was left unchanged." :
            days == null ? "Reminder cancelled." : "Reminder scheduled in Calendar.";
    });

    public void Dispose()
    {
        ClearPrivateFields();
        _life.Cancel();
        _life.Dispose();
    }
}
