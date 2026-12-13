using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace CSweet.UI.Components.Finance;

public partial class FinanceBooksPanel : IDisposable
{
    [Parameter] public string Root { get; set; }="";
    [Parameter] public string Scope { get; set; }="";
    [Parameter] public FinanceWorkspace? Snapshot { get; set; }
    [Parameter] public FinanceDirectory Directory { get; set; }=default!;
    [Parameter] public EventCallback<string> Stage { get; set; }
    [Parameter] public EventCallback<(BookView Book,int Year)> Publish { get; set; }
    [Parameter] public EventCallback<(string Name,string Text)> Download { get; set; }
    [Inject] private HttpClient Http { get; set; }=default!;

    private readonly CancellationTokenSource _life=new();
    private static readonly string[] Pages=["Review","Journal","Statements","Operations","Properties & units","Investments","Planning","Tax center","Access & history"];
    private BookView? _book;
    private BookData Data=>_book!.Data;
    private string _currency="USD",_chosen="USD",_page="Review",_filter="",_cash="Cash",_offset="Other expense",_memo="",_kind="Invoice",_newClass="Expense";
    private string? _error,_message,_unit,_file,_selected,_transfer,_match,_source,_selectedLot;
    private BookMember[] _members=[];
    private SharedBooks[] _shares=[];
    private CompanyFigures[]? _companies;
    private Task CompareCompanies()=>Run(async ()=>
    {
        var year=_year;
        var rows=await Http.GetFromJsonAsync<CompanyFigures[]>($"{Root}/portfolio/{_currency}/{year}",_life.Token);
        if(_year==year) _companies=rows;
    });
    private BookChange? _uncertain;
    private BookChange? _tradeBatch;
    private TradePreview? _preview;
    private DateOnly _date=DateOnly.FromDateTime(DateTime.UtcNow),_through=DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
    private Guid? _reviewer;
    private string _reviewEmail="",_reviewCode="",_reviewAlias="";
    private DateOnly _externalThrough;
    private bool _approveReview;
    private int _year=DateTime.UtcNow.Year,_repeat,_offsetPage;
    private bool _busy,_hidden;
    private decimal _amount,_quantity,_starting,_income,_expenses,_change,_extra,_upfront;
    private int _months=12;
    private decimal _principal,_rate;
    private int _term=60;
    private readonly Dictionary<Guid,string> _reasons=new();
    private void LoadLoan(BookItem loan)
    {
        _principal=loan.Amount;
        _rate=loan.Quantity;
        _message="Open Loan payoff illustration above and select the remaining term.";
    }
    private BookPosting[] _pending=[];
    private BookIssue[] _issues=[];
    private BookPosting? Selection=>_pending.FirstOrDefault(p=>p.Reference==_selected);
    private BookItem? _pay;
    private string _postedEntry = "";
    private IEnumerable<string> Units=>Data.Items.Where(i=>BookAnalysis.Units.Contains(i.Kind)).Select(i=>i.Name);
    private IEnumerable<string> Cash=>Data.Accounts.Where(a=>a.Cash).Select(a=>a.Name);
    private string Endpoint=>$"{Root}/{Scope}/books/{_currency}";
    private BookReport Report(int year,string? unit=null)=>BookAnalysis.Report(Data,new(year,1,1),new(year,12,31),unit);
    private sealed class Part
    {
        public string Account {get;set;}="Other expense";
        public string? Unit {get;set;}
        public decimal Amount {get;set;}
    }
    private List<Part> _parts=[];
    private static string? Null(string? s)=>string.IsNullOrWhiteSpace(s)?null:s;
    private string F(decimal n)=>$"{_currency} {n:N2}";
    private BookChange Command(string key)=>new(_book!.Revision,Guid.NewGuid(),key,_date,Null(_memo),_amount,
        _cash,Null(_unit),Null(_note),Quantity:_quantity);
    private string _note="";
    protected override Task OnInitializedAsync()
    {
        _chosen=Snapshot?.Currency is {Length:3} c?c:"USD";
        return Load();
    }
    private void Reset()
    {
        _companies=null;
        _preview=null;
        _tradeBatch=null;
        _reasons.Clear();
        _principal=_rate=0;
        _term=60;
        _selected=_transfer=_file=_match=_unit=_source=_selectedLot=null;
        _memo=_note=_filter="";
        _amount=_quantity=_starting=_income=_expenses=_change=_extra=_upfront=0;
        _pay=null;_repeat=_offsetPage=0;_parts=[];_hidden=false;
        _cash="Cash";_offset="Other expense";_reviewer=null;
        _date=_book?.Today??DateOnly.FromDateTime(DateTime.UtcNow);
        _through=_date.AddDays(7);
        _externalThrough=_through;
        _reviewEmail=_reviewCode=_reviewAlias="";
        _approveReview=false;
        if(_page=="Tax center" && _date.Year!=_year) _date=new(_year,12,31);
    }
    private void Navigate(string page)
    {
        _page=page;Reset();_message=_error=null;
        _kind=page switch {"Properties & units"=>"Property","Tax center"=>"Document","Planning"=>"Goal",_=>"Invoice"};
    }
    private void Set(BookView view)
    {
        _book=view;
        _pending=BookAnalysis.Pending(view.Data);
        _issues=BookAnalysis.Issues(view.Data,view.Today).OrderBy(i=>i.Date).ToArray();
        Reset();
    }
    private async Task Run(Func<Task> job)
    {
        if(_busy) return;
        _busy=true;
        _error=_message=null;
        try { await job(); }
        catch(Exception e) when(e is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            _error="Could not verify the operation. Reload the book or retry the same request.";
        }
        finally { _busy=false; }
    }
    private Task Load()=>Run(async ()=>{
        var code=_chosen.Trim().ToUpperInvariant();
        if(code.Length!=3 || code.Any(c=>c is <'A' or >'Z')) { _error="Use a three-letter currency."; return; }
        _book=null;_currency=_chosen=code;_uncertain=null;_shares=[];_members=[];
        Set(await Http.GetFromJsonAsync<BookView>(Endpoint,_life.Token)??throw new InvalidOperationException());
        _members=await Http.GetFromJsonAsync<BookMember[]>(Root+"/members",_life.Token)??[];
        _shares=await Http.GetFromJsonAsync<SharedBooks[]>(Root+"/shared",_life.Token)??[];
    });
    private async Task<bool> Successful(HttpResponseMessage response)
    {
        if(!response.IsSuccessStatusCode)
        {
            if((int)response.StatusCode<500) _uncertain=null;
            _error=(int)response.StatusCode==400?
                (await response.Content.ReadFromJsonAsync<JsonElement>(_life.Token)).GetProperty("message").GetString():
                "The book changed or access expired. Reload to review it.";
            return false;
        }
        return true;
    }
    private async Task Receive(HttpResponseMessage response)
    {
        if(!await Successful(response)) return;
        Set(await response.Content.ReadFromJsonAsync<BookView>(_life.Token)??throw new InvalidOperationException());
        _uncertain=null;
        _message="Saved · "+Data.Events.Last().Detail;
    }
    private Task Apply(BookChange c)=>Run(async ()=>{
        if(_uncertain!=null && _uncertain!=c){_error="Retry or reload before making another change.";return;}
        _uncertain=c;
        using var response=await Http.PostAsJsonAsync(Endpoint,c,_life.Token);
        await Receive(response);
    });
    private Task ReadFile(InputFileChangeEventArgs ev)=>Run(async ()=>{
        _tradeBatch=null;
        _preview=null;
        _file=null;
        if(ev.File.Size>3_000_000) { _error="Choose a CSV up to 3 MB.";return; }
        using var reader=new StreamReader(ev.File.OpenReadStream(3_000_000,_life.Token));
        _file=await reader.ReadToEndAsync(_life.Token);
    });
    private Task PreviewTrades()=>Run(async ()=>{
        _tradeBatch=null;
        _preview=null;
        var batch=new BookChange(_book!.Revision,Guid.NewGuid(),"trades",_book.Today,Csv:_file);
        using var response=await Http.PostAsJsonAsync(Endpoint+"/trades/preview",batch,_life.Token);
        if(!await Successful(response)) return;
        _preview=await response.Content.ReadFromJsonAsync<TradePreview>(_life.Token);
        _tradeBatch=batch;
    });
    private Task Restore(InputFileChangeEventArgs ev)=>Run(async ()=>{
        await using var stream=ev.File.OpenReadStream(35_000_000,_life.Token);
        var backup=await JsonSerializer.DeserializeAsync<BookBackup>(stream,cancellationToken:_life.Token);
        using var response=await Http.PostAsJsonAsync(Endpoint+"/restore",backup,_life.Token);
        await Receive(response);
    });
    private Task Backup()=>Run(async ()=>{
        var backup=await Http.GetFromJsonAsync<BookBackup>(Endpoint+"/backup",_life.Token);
        await Download.InvokeAsync(($"books-{Scope}-{_currency}.json",JsonSerializer.Serialize(backup)));
    });
    private void Pick(BookPosting p)
    {
        _selected=p.Reference;_transfer=_match=null;
        var rule=BookAnalysis.Match(Data,p);
        var name=rule?.Account??p.Suggested;
        _parts=[new(){Amount=Math.Abs(p.Amount),Account=Data.Accounts.Any(a=>a.Name==name)?name!:
            p.Amount>0?"Other income":"Other expense",Unit=rule?.Unit}];
    }
    private Task Post(BookPosting p)=>Apply(Command("post") with {Reference=p.Reference,
        Lines=_parts.Select(x=>new LedgerLine(x.Account,p.Amount<0?x.Amount:0,p.Amount>0?x.Amount:0,Null(x.Unit))).ToArray()});
    private Task Journal()=>Apply(Command("journal") with {Lines=[new(_cash,_amount,0,Null(_unit)),new(_offset,0,_amount,Null(_unit))]});
    private Task Create()=>Apply(Command("item") with {Kind=_kind,RepeatMonths=_repeat});
    private void Pay(BookItem item)
    {
        _pay=item;_match=null;
        _postedEntry = "";
        _offset=item.Kind switch {"Invoice"=>"Sales","Lease"=>"Rent received","Payroll"=>"Payroll",_=>"Other expense"};
    }
    private Task Settle(BookItem i)=>Apply(Command("finish") with {Target=i.Id,Name=_offset,Reference=Null(_match)});
    private Task RemoveProviderMatch(Guid id) => Apply(new BookChange(
        _book!.Revision, Guid.NewGuid(), "unlink-provider", _book.Today, Target:id));
    private Task ChangeLink(BookItem item, bool unlink) => Apply(new BookChange(
        _book!.Revision, Guid.NewGuid(), unlink ? "unlink-settlement" : "link-settlement",
        _book.Today, Reference: unlink ? null : _postedEntry, Target: item.Id));
    private bool Hidden(BookIssue i)=>Data.Decisions.Any(d=>d.Key==i.Key &&
        (d.Status=="Dismissed" || d.Status=="Snoozed" && d.Until>_book!.Today));
    private Task Decision(BookIssue i,string status)=>Apply(Command("decision") with {Reference=i.Key,Kind=status,Date=_book!.Today.AddDays(7)});
    private Task Discuss(string question)=>Stage.InvokeAsync(question);
    private Task ShareExternally()=>Apply(new BookChange(_book!.Revision,Guid.NewGuid(),
        "external-review",_externalThrough,_reviewAlias,_year,_reviewEmail,Reference:_reviewCode));
    private string Member(Guid key)=>key==Guid.Empty?"Company":_members.FirstOrDefault(m=>m.Id==key)?.Name??"Former member";
    private Task Trade(bool sell)
    {
        var lot=Data.Items.FirstOrDefault(i=>i.Id.ToString()==_selectedLot);
        return Apply(Command(sell?"sell":"buy") with {Name=sell?lot?.Name:_memo,Unit=sell?lot?.Unit:Null(_unit),Target=sell?lot?.Id:null});
    }
    private void UseScenario(BookItem item)
    {
        if(item.Note==null) return;
        try
        {
            var n=JsonSerializer.Deserialize<decimal[]>(item.Note);
            if(n is {Length:7} && n[6] is >=1 and <=600)
                (_starting,_income,_expenses,_change,_extra,_upfront,_months)=(n[0],n[1],n[2],n[3],n[4],n[5],(int)n[6]);
        }
        catch(JsonException){_error="This scenario has no valid assumptions.";}
    }
    private Task SaveScenario()=>Apply(Command("item") with {Kind="Scenario",Note=JsonSerializer.Serialize(
        new decimal[]{_starting,_income,_expenses,_change,_extra,_upfront,_months})});
    private ProjectionPoint[] Forecast()
    {
        try {return BookAnalysis.Project(_starting,_income,_expenses,_change,_extra,_upfront,_months);}
        catch(ArgumentException){return [];}
    }
    public void Dispose(){_life.Cancel();_life.Dispose();}
}
