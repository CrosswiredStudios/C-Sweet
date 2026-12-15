using CSweet.Contracts.Core;
using CSweet.TaxEngine.Forms;
using CSweet.UI.Components.Communications;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using System.Globalization;
using System.Net.Http.Json;

namespace CSweet.UI.Components.Finance;

public partial class FinanceDesk
{
    [Parameter] public Guid OrganizationId { get; set; }
    private const string Access = "access";
    private string Base => $"api/organizations/{OrganizationId}/finance";
    private string Scope => _personal ? "personal" : "business";
    private string Url => $"{Base}/{Scope}";
    private readonly CancellationTokenSource _life = new();
    private bool _personal, _busy;
    private string? _error, _message, _docError;
    private string _tab = "overview", _answer = "", _field = "states", _alias = "";
    private int _year = DateTime.UtcNow.Year;
    private Guid? _recipient, _document, _chosenTaxAgent;
    private FinancePosting? _posting;
    private FinanceQuery _query = new();
    private FinanceWorkspace? _view;
    private FinanceDirectory? _directory;
    private List<ArtifactDocumentSummary> _documents = [];
    private ContextualAgentChat? _panel;
    private ElementReference _agentPanel;
    private bool _focusAgent;
    private async Task FocusAgent()
    {
        if (_agentPanel.Context != null) await _agentPanel.FocusAsync();
    }
    private (string Message, string? Label)? _stage;

    private IEnumerable<(string Key, string Name, string Icon)> Tabs
    {
        get
        {
            yield return ("overview", "Overview", Icons.Material.Outlined.Dashboard);
            yield return ("activity", "Transactions", Icons.Material.Outlined.SwapHoriz);
            yield return ("books", "Books & planning", Icons.Material.Outlined.MenuBook);
            yield return ("reports", "Reports", Icons.Material.Outlined.Insights);
            if (!_personal) yield return ("files", "Documents", Icons.Material.Outlined.Description);
            yield return ("tax", "Tax prep", Icons.Material.Outlined.Calculate);
            yield return (Access, "Accounts & access", Icons.Material.Outlined.AccountBalance);
        }
    }
    private bool ValidAlias => System.Text.RegularExpressions.Regex.IsMatch(_alias, "^[a-zA-Z][a-zA-Z-]{0,19}$");
    private string[] TaxFields => _personal ?
        ["states", "filing", "wages", "interest", "other", "profit", "sswages", "spousewages", "adjustments", "itemized", "extra", "credits", "paid", "review", "state", "rental", "trade"] :
        ["states", "entity", "receipts", "returns", "cogs", "other", "expenses", "depreciation", "guaranteed", "additions", "reductions", "credits", "paid", "review", "state"];
    private bool TaxMode => (_personal && _tab != "books") || _tab == "tax" || (_tab == "activity" && _recipient != null &&
        _recipient == _view?.Reviewer && _recipient != _view.Officer);
    private static (string Title, string Hint) Field(string name) => name switch
    {
        "states" => ("Filing jurisdictions", "State codes, for example PA"),
        "state" => ("State facts", "For example PA resident or PA base 60000"),
        "filing" => ("Filing status", "Single, joint, separate, head of household or surviving spouse"),
        "entity" => ("Federal classification", "Sole proprietor, partnership, S corp or C corp"),
        "review" => ("Topics to review", "For example education"),
        "trade" => ("Sole proprietor worksheet", "For example design receipts 21000"),
        "rental" => ("Rental worksheet", "For example cabin rent 24000"),
        "cogs" => ("Cost of goods sold", "Exclude costs counted elsewhere"),
        "sswages" => ("Primary filer's Social Security wages", "Schedule SE line 8d"),
        "spousewages" => ("Spouse's Social Security wages", "Spouse's Schedule SE line 8d"),
        "guaranteed" => ("Guaranteed payments", "Form 1065 line 10 already included in expenses"),
        "wages" => ("W-2 wages", "Total from box 1"),
        "profit" => ("Schedule C net profit", "One proprietor"),
        "paid" => ("Federal payments", "Exclude the additional child credit calculated here"),
        "extra" => ("Other deductions after AGI", "Exclude amounts already counted"),
        "other" => ("Other ordinary income", "Exclude amounts already counted"),
        "credits" => ("Nonrefundable credits", "Exclude dependent credits calculated here"),
        "returns" => ("Customer returns and allowances", "Enter a verified total"),
        _ => (CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name), "Enter a verified total")
    };
    private string _entity = "", _entityInput = "";
    private bool ValidEntity => System.Text.RegularExpressions.Regex.IsMatch(_entityInput, "^[a-zA-Z][a-zA-Z-]{0,19}$");
    private string SelectedEntity => !_personal && _tab == "tax" ? _entity : "";
    private string CaseTitle => $"{Scope} {_year}" + (SelectedEntity.Length > 0 ? " " + SelectedEntity : "");
    private object ChatKey => (_personal, _recipient, _year, TaxMode, _posting?.Reference, _view?.Revision, _tab == "tax", SelectedEntity);
    private string Prefix => TaxMode ? $"[{CaseTitle}] " : "";
    private string ChatLabel => _tab == "books" ? $"{Scope} · Books & planning" : TaxMode ? $"{CaseTitle} · Tax preparation" : _posting != null ? "Selected posting" : _tab == "files" ? "Company documents" : "Company · Cash reporting";
    private void SwitchEntity(bool original)
    {
        if (_personal || _busy || (!original && !ValidEntity)) return;
        var name = original ? "" : _entityInput.ToLowerInvariant();
        if (name == _entity) return;
        _entity = name;
        _entityInput = _answer = _alias = "";
        _panel = null;
        _stage = null;
        _message = "Selected " + CaseTitle + ". Send a message to open or resume this case.";
    }
    private FinanceColleague? Agent => _directory?.Agents.FirstOrDefault(a => a.Id == _recipient);
    private IEnumerable<ArtifactDocumentSummary> Recent => _documents.Where(d => d.DocumentType == "Report" && d.ArchivedAt == null).OrderByDescending(d => d.UpdatedAt).Take(3);
    private Dictionary<string, string> Prompts
    {
        get
        {
            Dictionary<string, string> prompts = [];
            if (_tab == "books") return prompts;
            if (TaxMode)
            {
                prompts["Continue interview"] = _tab == "tax" && _year is 2025 or 2026 ? "interview" : "status";
                prompts["Check return"] = "check return";
                prompts["Explore filing options"] = "filing options";
                if (_tab == "tax")
                {
                    prompts["Prepare filing review packet"] = "filing packet";
                    if (_year is 2025 or 2026) prompts["Prepare federal PDF drafts"] = "form drafts";
                    prompts["List my cases"] = "cases";
                }
                if (_personal && _tab == "tax")
                {
                    prompts["Review W-2 totals by state"] = "review w2s";
                    if (_year == 2026) prompts["Get wage worksheet"] = "1040 worksheet";
                    prompts["Confirm pending W-2"] = "confirm w2";
                    prompts["Discard proposal"] = "discard w2";
                }
                if (_posting != null && IsShared(_posting)) prompts[$"Check {_posting.Posted:MMM d} · {Money(_posting.Amount)}"] = $"review posting {_view!.Revision:N} {_posting.Reference}";
                if (SelectedEntity == "") prompts["Review bank activity"] = "review bank";
                prompts["Prepare draft with sources"] = "prepare";
            }
            else
            {
                if (_posting != null && IsShared(_posting)) prompts[$"Explain {_posting.Posted:MMM d} · {Money(_posting.Amount)}"] = $"finance posting {_view!.Revision:N} {_posting.Reference}";
                prompts["Explain recent cash movement"] = "Show our cash flow for the last 30 days";
                prompts["Create a 13-week forecast"] = "Create a 13-week cash forecast document";
                prompts["Last month's expense report"] = "Show last month's expense report";
            }
            return prompts;
        }
    }
    private bool IsShared(FinancePosting entry) => _view != null && _view.Accounts.Any(a => a.Key == entry.Account && a.Shared)
        && _recipient != null && (TaxMode ? _view.Reviewer : _view.Officer) == _recipient && (!TaxMode || _year == entry.Posted.UtcDateTime.Year);

    protected override Task OnInitializedAsync() => Initialize();
    private Task Initialize() => Execute(async () =>
    {
        _directory = await Http.GetFromJsonAsync<FinanceDirectory>($"{Base}/directory", _life.Token) ?? throw new InvalidOperationException();
        _personal = !_directory.CanViewBusiness;
        await Load(new());
        _year = _view?.Year ?? DateTime.UtcNow.Year;
        DefaultAgent();
        await LoadFiles();
    });

    private void DefaultAgent()
    {
        if (_tab=="books") { _recipient=null; return; }
        _recipient = TaxMode ? _chosenTaxAgent ?? _view?.Reviewer ??
            _directory?.Agents.FirstOrDefault(a => a.Role?.Contains("tax", StringComparison.OrdinalIgnoreCase) == true)?.Id : _view?.Officer;
    }
    private void AgentChanged(ChangeEventArgs e) => ChooseAgent(Guid.TryParse(Text(e), out var id) ? id : null);
    private void ChooseAgent(Guid? id)
    {
        _recipient = id;
        if (TaxMode) _chosenTaxAgent = _recipient;
        if (TaxMode && _posting != null) SelectYear(_posting.Posted.UtcDateTime.Year);
        _panel = null; _stage = null;
    }
    private void SelectYear(int year)
    {
        if (_year == year) return;
        _year = year;
        YearChanged();
    }
    private void ClearAnswer() => _answer = "";
    private void YearChanged() { _panel = null; _stage = null; _answer = _alias = _entity = _entityInput = ""; _message = null; }
    private void StageAnswer() { Suggest($"{_field} {_answer.Trim()}"); }
    private void Suggest(string text, string? label = null)
    {
        if (Agent == null) { _error = "Choose the agent first. No message has been sent."; return; }
        _error = null;
        if (_panel == null) _stage = (text, label);
        else if (!_panel.Choose(text, label)) { _error = "Finish the current message before choosing another action."; return; }
        _focusAgent = true;
        _message = "Review the message in the agent panel, then send it.";
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_stage is { } staged && _panel != null) { _stage = null; _panel.Choose(staged.Message, staged.Label); }
        if (_focusAgent && _directory != null) { _focusAgent = false; await FocusAgent(); }
    }
    private void ReviewDocument(Guid id)
    {
        Go("tax");
        Suggest($"attach {id:D}", $"Request tax review of {_documents.First(x => x.Id == id).Title}");
    }
    private void OpenDocument(Guid id) { Go("files"); _document = id; }
    private void SelectDocument(Guid? id) => _document = id;
    private void ChoosePosting(FinancePosting? item)
    {
        _posting = item;
        if (item != null && TaxMode) SelectYear(item.Posted.UtcDateTime.Year);
        _message = null;
    }
    private static string Text(ChangeEventArgs e) => e.Value?.ToString() ?? "";
    private string Money(decimal n) => $"{_view?.Currency} {n:N2}";
    private static string MonthName(string value) => value == "all" ? "Entire snapshot" :
        DateTime.ParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture).ToString("MMMM yyyy");
    private string Comparison(FinanceCashReport r) => r.PriorOut is not decimal prior ? "Prior full month unavailable" :
        r.Out == prior ? "Unchanged from prior month" : $"{Money(Math.Abs(r.Out - prior))} {(r.Out > prior ? "more" : "less")} than prior month";
    private void Go(string key)
    {
        bool changeBooks = (_tab=="books") != (key=="books");
        bool before = TaxMode;
        _posting = null; _message = null; _error = null; _tab = key;
        if (before != TaxMode || changeBooks) { _panel = null; _stage = null; DefaultAgent(); }
    }
    private Task ChangeScope(bool personal)
    {
        if (_personal == personal || _busy) return Task.CompletedTask;
        _personal = personal;
        _showArchived = false;
        _filesRequest++;
        _panel = null; _recipient = _document = _chosenTaxAgent = null; _answer = _alias = _entity = _entityInput = ""; _stage = null; _field = "states";
        _documents = []; _docError = null; _view = null; _query = new(); _year = DateTime.UtcNow.Year;
        Go("overview");
        return Execute(async () =>
        {
            await Load(new());
            _year = _view?.Year ?? _year;
            DefaultAgent();
            await LoadFiles();
        });
    }
    private int _completedReplies;
    private Task OnReplyCompleted()
    {
        _completedReplies++;
        return LoadFiles();
    }

    private bool _showArchived;
    private int _filesRequest;
    private Task ToggleArchived() => Execute(async () =>
    {
        if (_personal) return;
        _showArchived = !_showArchived;
        _document = null;
        await LoadFiles();
    });

    private async Task LoadFiles()
    {
        if (_personal) return;
        int request = ++_filesRequest;
        try
        {
            string archived = _showArchived ? "true" : "false";
            var docs = await Http.GetFromJsonAsync<List<ArtifactDocumentSummary>>(
                $"api/organizations/{OrganizationId}/documents?includeArchived={archived}", _life.Token);
            if (_personal || request != _filesRequest) return;
            _documents = (docs ?? []).Where(d => d.OrganizationId == OrganizationId && (_showArchived || d.ArchivedAt == null)).ToList();
            _docError = null;
        }
        catch (Exception)
        {
            if (_personal || request != _filesRequest) return;
            _documents = [];
            _docError = "Could not refresh company documents. Check your access.";
        }
    }
    private Task FullReload() => Execute(async () =>
    {
        _view = null; _posting = null;
        await Load(new());
        if (_personal && _view?.Year is int year && _tab == Access) SelectYear(year);
        if (_tab == Access && _personal && _view?.Reviewer is Guid reviewer) _chosenTaxAgent = _recipient = reviewer;
        if (_recipient == null) DefaultAgent();
        await LoadFiles();
    });
    private async Task Load(FinanceQuery query)
    {
        using var response = await Http.PostAsJsonAsync($"{Url}/activity", query, _life.Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<FinanceWorkspace>(_life.Token) ?? throw new InvalidOperationException();
        _view = result;
        _query = query with { Currency = result.Currency, Month = result.Month, Revision = result.Revision };
        _posting = null;
    }
    private Task Filter(string? month = null, string? currency = null, string? account = null) =>
        QueryChanged(new FinanceQuery(month ?? _query.Month, currency ?? _query.Currency, account ?? _query.Account, Revision: _view?.Revision));
    private Task QueryChanged(FinanceQuery q) => Execute(() => Load(q));
    private Task SelectAccount(FinanceAccount a)
    {
        Go("activity");
        return QueryChanged(new FinanceQuery("all", a.Currency, a.Key, Revision: _view?.Revision));
    }
    private Task Activity(string filter) => Drill((filter, null));
    private Task Drill((string Filter, string? Category) selection)
    {
        Go("activity");
        return QueryChanged(_query with { Filter = selection.Filter, Category = selection.Category, Search = null, Offset = 0 });
    }
    private Task SavePosting(FinanceChange change) => Execute(async () =>
    {
        using var response = await Http.PutAsJsonAsync($"{Url}/review", change, _life.Token);
        response.EnsureSuccessStatusCode();
        await Load(_query with { Revision = null, Offset = 0 });
        _message = change.Review == null ? "Review and evidence removed." : "Review saved. Bank entries are unchanged.";
    });
    private Task SaveBudget(decimal? value) => Execute(async () =>
    {
        using var response = await Http.PutAsJsonAsync($"{Url}/budget", new FinanceBudget(_view!.Revision, _view.Currency, value), _life.Token);
        response.EnsureSuccessStatusCode();
        await Load(_query with { Revision = null });
        _message = value == null ? "Limit removed." : "Monthly spending limit saved.";
    });
    private Task Export() => Execute(async () =>
    {
        using var response = await Http.PostAsJsonAsync($"{Url}/export", _query, _life.Token);
        response.EnsureSuccessStatusCode();
        var csv = await response.Content.ReadFromJsonAsync<string>(_life.Token) ?? throw new InvalidOperationException();
        await Download($"finance-{Scope}-{_view!.Month}.csv", csv);
    });
    private Task DownloadReport(string text) => Execute(() => Download($"finance-{Scope}-{_view!.Month}.md", text));
    private async Task Download(string name, string text)
    {
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/js/auth-security.js");
        await module.InvokeVoidAsync("downloadText", name, text);
    }
    private Task DownloadOfficialTransfer(string answer) => Execute(async () =>
    {
        if (!TaxMode || _tab != "tax" || !ReturnForms2026.HasOfficialTransfer(CaseTitle, answer)) return;
        var entity = SelectedEntity;
        byte[] bytes;
        try { bytes = ReturnForms2026.CreateOfficialTransfer(CaseTitle, answer); }
        catch (InvalidDataException)
        {
            _error = "This case does not reconcile with the 2025 transfer requirements. Review income, allocations and payments, then request fresh forms.";
            return;
        }
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/js/finance.js");
        await module.InvokeVoidAsync("saveOfficialTransfer", bytes, entity);
    });

    private Task DownloadForms(string answer) => Execute(async () =>
    {
        if (_year is not (2025 or 2026) || !TaxMode || _tab != "tax") return;
        int year = _year;
        byte[] bytes;
        try { bytes = ReturnForms2026.CreateZip(CaseTitle, answer); }
        catch (InvalidDataException)
        {
            _error = "This draft is incomplete or its totals disagree. Review the amounts and request new drafts for this case.";
            return;
        }
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/js/finance.js");
        await module.InvokeVoidAsync("saveFormDrafts", bytes, year);
    });
    private Task Receipt(FinancePosting item) => Execute(async () =>
    {
        var data = await Http.GetByteArrayAsync($"{Url}/receipts/{_view!.Revision}/{Uri.EscapeDataString(item.Reference)}", _life.Token);
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/js/finance.js");
        await module.InvokeVoidAsync("saveReceipt", item.ReceiptType, data);
    });

    private Task PublishBooks((BookView Book,int Year) request)=>Execute(async ()=>
    {
        if(_personal || _tab!="books" || request.Book.Revision==Guid.Empty) return;
        var current=await Http.GetFromJsonAsync<BookView>($"{Url}/books/{request.Book.Currency}",_life.Token);
        if(current==null || current.Revision!=request.Book.Revision)
        {
            _error="Books changed. Reload and check the report before saving.";
            return;
        }
        await SaveReport($"Book review · {request.Year} · {current.Currency}",BookBriefing.Draft(current,request.Year),current.Revision);
    });

    private Task Publish(string text) => Execute(async () =>
    {
        if (_personal || _view?.Report == null) return;
        await SaveReport($"Cash flow · {MonthName(_view.Month)} · {_view.Currency}",text,_view.Revision);
    });

    private async Task SaveReport(string title,string text,Guid revision)
    {
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        using var response = await Http.PostAsJsonAsync($"api/organizations/{OrganizationId}/documents",
            new CreateArtifactDocumentRequest(title,text,"Report",$"finance:{revision:N}:{digest}"), _life.Token);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<ArtifactDocumentDetail>(_life.Token) ?? throw new InvalidOperationException();
        await LoadFiles();
        OpenDocument(created.Document.Id);
        _message = "A draft is available in company Documents.";
    }

    private async Task Execute(Func<Task> action)
    {
        if (_busy) return;
        _busy = true; _message = _error = null;
        try { await action(); }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        {
            _view = null; _directory = null; _posting = null; _documents = []; _error = "Access changed. Check your membership and reload.";
        }
        catch (Exception ex)
        {
            _error = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict } ?
                "This snapshot changed. Reload before editing again." : "Could not confirm this action. Check access, inputs and source availability.";
        }
        finally { _busy = false; }
    }
    public void Dispose() { _life.Cancel(); _life.Dispose(); }
}
