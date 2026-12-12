using CSweet.Agent.SDK;
using System.Text.Json;
using System.Globalization;

namespace CSweet.FinanceSpecialists;

public sealed record SpecialistIdentity(string Id);

public sealed class ReviewAgent(SpecialistIdentity identity) : CSweetAgentBase
{
    public override string AgentId=>identity.Id;
    public override string Version=>"0.1.1";

    public override async Task HandleEventAsync(AgentEventEnvelope message,AgentRuntimeContext c,CancellationToken token)
    {
        if(message.EventType!=CommunicationEvents.MessageReceived)
        {
            await base.HandleEventAsync(message,c,token);
            return;
        }
        var turn=DeserializePayload<CommunicationMessageReceivedEvent>(message.Data);
        if(turn==null || turn.TurnId==Guid.Empty || !Guid.TryParse(turn.ConversationId,out var chatId))return;
        await using var writer=c.CreateTurnStream(turn.ConversationId,turn.TurnId,turn.Attempt,"Restricted");
        var hub=await c.Platform.Communication.ReadHubAsync(token);
        var chat=hub.Chats.SingleOrDefault(x=>x.Id==chatId);
        if(!Guid.TryParse(c.Identity?.EmployeeId,out var self) || hub.CurrentOrganizationUserId!=self ||
            chat is not {IsDirect:true} || chat.Participants.Count!=2 || !chat.Participants.Any(x=>x.OrganizationUserId==self) ||
            turn.Context?.TryGetValue(CommunicationMessageContextKeys.SenderOrganizationUserId,out var raw)!=true ||
            !Guid.TryParse(raw,out var sender) || sender==self ||
            !chat.Participants.Any(x=>x.OrganizationUserId==sender && x.EmployeeType=="Human"))
        {
            await writer.CommitAsync("Use a private conversation for a financial review.",token);
            return;
        }
        var input=message.Data.TryGetProperty("currentMessageContent",out var current) && current.ValueKind==JsonValueKind.String?
            current.GetString():turn.Message;
        var answer=AgentId=="com.csweet.finance.document-reviewer" ?
            await ReviewDocument(input,turn,c,token):Evaluate(input??"");
        await writer.CommitAsync(answer,token);
    }

    private sealed record Proposal(string Kind,string? Date,int? Year,decimal? Amount,bool? Unclear);
    private static readonly string[] Forms=["Receipt","Invoice","Pay slip","W-2","1099","K-1","Statement","Mortgage","Return","Insurance","Closing","Other"];
    private static readonly AgentAttachmentRequest Attachment=new(
        "Send one redacted document in a direct chat with the exact message “review document”. Remove identifiers first. The configured vision provider receives the entire file, which stays in chat history.",
        ["image/jpeg","image/png","image/webp","application/pdf"]);
    private static async Task<string> ReviewDocument(string? input,CommunicationMessageReceivedEvent turn,AgentRuntimeContext c,CancellationToken ct)
    {
        if(input?.Trim()!="review document" || !Attachment.Accepts(turn)) return Attachment.Prompt;
        var schema=JsonSerializer.SerializeToElement(new {
            type="object",additionalProperties=false,required=new[]{"kind","date","year","amount","unclear"},
            properties=new {
                kind=new {type="string",@enum=Forms},date=new {type=new[]{"string","null"}},
                year=new {type=new[]{"integer","null"}},amount=new {type=new[]{"number","null"}},
                unclear=new {type="boolean"}
            }
        });
        try
        {
            var proposal=await Attachment.ExtractAsync<Proposal>(c,turn,
                "Classify one document. Copy only the printed transaction date in YYYY-MM-DD, explicit tax year, and final receipt or invoice total. Use null for absent fields. No identifiers or free text. Set unclear for uncertain or multiple documents.",
                schema,p=>p.Unclear==false && Forms.Contains(p.Kind) && p.Kind!="Other" &&
                    (p.Year==null || p.Year is >=1900 and <=2100) &&
                    (p.Date==null || DateOnly.TryParseExact(p.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)) &&
                    (p.Amount==null || p.Kind is "Receipt" or "Invoice" && p.Amount is >0 and <=1000000000000m &&
                        decimal.Round(p.Amount.Value,2)==p.Amount.Value),ct);
            if(proposal!=null)
            {
                string next=proposal.Kind is "Receipt" or "Invoice"?"Compare the amount, currency and date with Transactions before linking the receipt.":
                    proposal.Kind=="Statement"?"Use the original statement to reconcile in Journal.":"Check the year and add it to the tax organizer if relevant.";
                return $"Proposed {proposal.Kind} · date {proposal.Date??"unknown"} · tax year {proposal.Year?.ToString()??"unknown"} · total {proposal.Amount?.ToString("N2")??"unknown"}. {next} Nothing has been posted.";
            }
        }
        catch(Exception error) when(error is not OperationCanceledException) { /* Keep provider and document data private. */ }
        return "No reliable proposal. Verify the document manually. Nothing was posted.";
    }

    protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request, AgentRuntimeContext context,
        CancellationToken cancellationToken)=>Task.FromResult(request.Capability=="assistant.converse.v1"?
        AgentWorkResult.Success(new { message=Evaluate("") }):AgentWorkResult.Failure("Unsupported capability."));

    private const string Help="In Finance → Books & planning, select the year and currency, choose my name and review the summary before sending. I can only see the numbers you send.";
    private string Evaluate(string text)
    {
        var rows=text.Trim().Split('\n',StringSplitOptions.TrimEntries);
        if(rows.Length<2 || rows[0]!="Finance review v1") return Help;
        var facts=new Dictionary<string,decimal>(StringComparer.Ordinal);
        string? currency=null;
        foreach(var row in rows.Skip(1))
        {
            var pair=row.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2)return Help;
            if(pair[0]=="Currency" && currency==null && pair[1].Length==3 && pair[1].All(char.IsAsciiLetterUpper))
            {
                currency=pair[1];
                continue;
            }
            if(!decimal.TryParse(pair[1],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) ||
                amount is < -10000000000000000m or >10000000000000000m || decimal.Round(amount,2)!=amount || !facts.TryAdd(pair[0],amount))return Help;
        }
        if(currency==null || !facts.TryGetValue("Year",out var year) || year is <1900 or >9900 || year!=decimal.Truncate(year))return Help;
        decimal N(string key)=>facts[key];
        string Money(decimal value)=>currency+" "+value.ToString("N2",CultureInfo.InvariantCulture);
        string Percent(decimal a,decimal b)=>b<=0?"unavailable":(a/b).ToString("P1",CultureInfo.InvariantCulture);
        try
        {
            var result=AgentId switch
            {
                "com.csweet.finance.bookkeeper"=>$"{N("Pending")} entries remain unposted. {N("Duplicates")} look like possible duplicates. {N("Unmatched")} cash accounts need year-end checks. Review duplicates before matching transfers, then reconcile to ending statements.",
                "com.csweet.finance.accounts-receivable"=>$"{Money(N("Open invoices"))} remains open. {Money(N("Overdue invoices"))} is overdue ({Percent(N("Overdue invoices"),N("Open invoices"))}). Match receipts before following up on the oldest invoice.",
                "com.csweet.finance.accounts-payable"=>$"Open bills and subscriptions total {Money(N("Bills"))}. Paying all of them would leave {Money(N("Cash")-N("Bills"))} before payroll. Check due dates, vendor details and duplicate bills before approval.",
                "com.csweet.finance.financial-analyst"=>$"Recorded result {Money(N("Income")-N("Expenses"))}. Change from prior year {Money(N("Income")-N("Expenses")-N("Prior result"))}. Net margin {Percent(N("Income")-N("Expenses"),N("Income"))}. Compare like periods and confirm that all costs are posted.",
                "com.csweet.finance.property-manager"=>$"Across {N("Properties")} properties, tagged income less expenses is {Money(N("Property income")-N("Property costs"))}. Open rent {Money(N("Open rent"))}. Compare each lease to rent deposits and separate improvements from maintenance for review.",
                "com.csweet.finance.payroll-specialist"=>$"Recorded cash after scheduled payroll and bills would be {Money(N("Cash")-N("Payroll")-N("Bills"))}. Payroll total {Money(N("Payroll"))}. Verify hours, withholding records and funding before approval. No payroll was run.",
                "com.csweet.finance.personal-financial-planner"=>$"Recorded goals are {Percent(N("Saved"),N("Targets"))} funded. Combined gap {Money(N("Goal gaps"))}. Year-end cash {Money(N("Cash"))}. Check each goal date against essential spending in Planning.",
                "com.csweet.finance.internal-auditor"=>$"{N("Unmatched")} cash accounts lack a year-end reconciliation. {N("Reopens")} reopenings and {N("Reversals")} reversals in the history. Review reasons and inspect {N("Duplicates")} possible duplicates before signing off.",
                _=>Help
            };
            return $"Review of the supplied {year} summary · {currency}\n{result}\nBased only on this snapshot. No ledger or account changes were made.";
        }
        catch(KeyNotFoundException){return "The summary is incomplete. "+Help;}
    }
}
