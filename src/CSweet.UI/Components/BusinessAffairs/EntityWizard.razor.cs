using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.BusinessAffairs;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.BusinessAffairs;

public partial class EntityWizard : IDisposable
{
    [Parameter, EditorRequired] public Guid OrganizationId { get; set; }
    [Inject] public HttpClient Http { get; set; } = default!;
    [Inject] public NavigationManager Navigation { get; set; } = default!;
    private string Root => $"/organizations/{OrganizationId:D}";
    private string Overview => Root + "/command-center";
    private string Api => "api" + Root + "/business-affairs";
    private enum Step { Company, Tax }
    private Step _step;
    private AffairsWorkspace? _workspace;
    private AffairsCompany _company = new();
    private EntityRegistration Registration => _company.Registration!;
    private readonly CancellationTokenSource _life = new();
    private bool _busy, _reloadNeeded, _expandDetails;
    private string? _error, _lookupMessage, _choice;
    private string _pasted = "", _number = "";
    private AffairsCompany[] _matches = [];
    private static readonly (string Value, string Label, string Hint)[] TaxChoices =
    [
        ("Issued", "I have an EIN", "Record its status or save the number if secure storage is available."),
        ("None", "I don’t have an EIN", "Help me check whether I need one."),
        ("Later", "Enter it later", "Keep going without answering today."),
        ("Unsure", "I’m not sure", "Help me check for an existing number.")
    ];
    private string Guidance => _choice switch
    {
        "None" => "You can check which steps apply to your business before starting an application.",
        "Unsure" => "Use Find or check to look for an existing number before applying.",
        _ => "You can work through the startup checklist at your pace and revisit tax IDs later."
    };

    protected override Task OnInitializedAsync() => Load();

    private async Task Load()
    {
        if (_busy) return;
        _error = null;
        _busy = true;
        try { await ReadSaved(); }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            _reloadNeeded = true;
            _error = "Company records are unavailable. Check your CEO access and reload.";
        }
        finally { _busy = false; }
    }

    private async Task ReadSaved()
    {
        if (_life.IsCancellationRequested) throw new OperationCanceledException();
        var saved = await Http.GetFromJsonAsync<AffairsWorkspace>(Api, _life.Token);
        if (saved == null || saved.OrganizationId != OrganizationId) throw new JsonException();
        _workspace = saved;
        _reloadNeeded = false;
        BackToCompany();
        if (saved.Company.Registration != null) _step = Step.Tax;
    }

    private void BackToCompany()
    {
        _step = Step.Company;
        _error = null;
        ResetLookup();
        var company = _workspace!.Company;
        _expandDetails = company.Registration != null;
        _company = company with { Registration = company.Registration is { } r ? r with { } : new() { State = company.State } };
        _number = "";
        _choice = _workspace.EinPreference;
    }

    private void ResetLookup()
    {
        _pasted = "";
        _matches = [];
        _lookupMessage = null;
    }

    private static bool Different(string value, string previous) =>
        !string.IsNullOrWhiteSpace(previous) && !string.Equals(value, previous.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ParseRecord()
    {
        var result = BizfileText.Parse(_pasted);
        ResetLookup();
        _matches = result == null ? [] : [result];
        _lookupMessage = result == null
            ? "We couldn’t identify one record. Include the business name and entity number, or fill in the fields yourself."
            : "From pasted text. Check the details against bizfile before using them.";
    }

    private async Task Search()
    {
        if (_busy || Registration.State != "CA") return;
        _busy = true;
        ResetLookup();
        _lookupMessage = "Checking California records…";
        var query = string.IsNullOrWhiteSpace(_company.RegistryNumber)
            ? new CaliforniaSearch(_company.Name, null) : new CaliforniaSearch(null, _company.RegistryNumber);
        try
        {
            var token = _life.Token;
            using var response = await Http.PostAsJsonAsync(Api + "/california/search", query, token);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                _lookupMessage = "Use at least three characters in the name or enter the state entity number without spaces.";
                return;
            }
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<CaliforniaMatches>(token) ?? throw new JsonException();
            _matches = result.Companies;
            _lookupMessage = _matches.Length == 0 ? "No match. Try another name, check bizfile or enter the details yourself."
                : result.More ? "Showing the first ten matches. Enter the entity number to narrow your search."
                : "California Secretary of State results. Check the number and address before choosing a record.";
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            _lookupMessage = "We couldn’t reach the registry. Use the public bizfile search below or enter your details.";
        }
        finally { _busy = false; }
    }

    private void ApplyRecord(AffairsCompany record)
    {
        _expandDetails = true;
        var reg = record.Registration!;
        // An incomplete match must never inherit addresses or officers from a different entity.
        if (Different(record.RegistryNumber, _company.RegistryNumber) ||
            Different(record.RegistryNumber, _workspace!.Company.RegistryNumber))
            _company = new() { Registration = new() };
        _company = record with
        {
            TradeName = _company.TradeName, Officers = _company.Officers,
            Formed = _company.Formed,
            State = record.State == "" ? _company.State : record.State,
            Structure = record.Structure == "" ? _company.Structure : record.Structure,
            Address = record.Address == "" ? _company.Address : record.Address,
            RegisteredAgent = record.RegisteredAgent == "" ? _company.RegisteredAgent : record.RegisteredAgent,
            Registration = reg with
            {
                Filed = reg.Filed ?? Registration.Filed,
                StatementDue = reg.StatementDue ?? Registration.StatementDue,
                StatementFrequency = reg.StatementFrequency == "" ? Registration.StatementFrequency : reg.StatementFrequency,
                AgentAddress = reg.AgentAddress == "" ? Registration.AgentAddress : reg.AgentAddress,
                MailingAddress = reg.MailingAddress == "" ? Registration.MailingAddress : reg.MailingAddress,
                Management = reg.Management == "" ? Registration.Management : reg.Management,
                ForeignEntityName = reg.ForeignEntityName == "" ? Registration.ForeignEntityName : reg.ForeignEntityName,
                EntityType = reg.EntityType == "" ? Registration.EntityType : reg.EntityType,
                Jurisdiction = reg.Jurisdiction == "" ? Registration.Jurisdiction : reg.Jurisdiction,
                Status = reg.Status == "" ? Registration.Status : reg.Status
            }
        };
        ResetLookup();
        _lookupMessage = "Review the filled fields below. Confirm the formation date separately, as it can differ from the filing date.";
    }

    private void SelectChoice(string value)
    {
        _choice = value;
        _number = "";
        _error = null;
    }

    private Task SaveCompany() => Save(new(_workspace!.Revision, Guid.NewGuid(), Company: _company));

    private Task SaveTax(bool openGuide)
    {
        if (_busy || _reloadNeeded) return Task.CompletedTask;
        var destination = openGuide
            ? Root + (_choice == "Later" ? "/business-affairs" : "/business-affairs/ein")
            : Overview;
        if (_workspace!.EinStage != "Not started" || _workspace.EinPreference == _choice && _choice != null)
        {
            Navigation.NavigateTo(destination);
            return Task.CompletedTask;
        }
        if (_choice == null) return Task.CompletedTask;
        var change = new AffairsChange(_workspace.Revision, Guid.NewGuid());
        change = _choice == "Issued"
            ? change with { Ein = new("Issued", string.IsNullOrWhiteSpace(_number) ? null : _number.Trim()) }
            : change with { EinPreference = _choice };
        _number = "";
        return Save(change, destination);
    }

    private sealed record Failure(string Message);
    private async Task Save(AffairsChange change, string? destination = null)
    {
        if (_busy || _reloadNeeded) return;
        _error = null;
        _busy = true;
        try
        {
            var token = _life.Token;
            using var response = await Http.PostAsJsonAsync(Api + "/changes", change, token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable)
            {
                _error = (await response.Content.ReadFromJsonAsync<Failure>(token))?.Message ?? "Check the information and try again.";
                return;
            }
            response.EnsureSuccessStatusCode();
            await ReadSaved();
            if (destination != null && !_life.IsCancellationRequested) Navigation.NavigateTo(destination);
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            _error = "We couldn’t confirm the saved step. Reload to see the latest details before trying again.";
            _reloadNeeded = true;
        }
        finally { _busy = false; }
    }

    private static bool IsRequestFailure(Exception ex) => ex is HttpRequestException or JsonException or OperationCanceledException;
    public void Dispose()
    {
        _life.Cancel();
        _life.Dispose();
        _number = _pasted = "";
    }
}
