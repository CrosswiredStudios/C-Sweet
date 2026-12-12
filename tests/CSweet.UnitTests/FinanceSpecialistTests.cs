using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Contracts.Core;
using CSweet.FinanceSpecialists;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace CSweet.UnitTests;

[Trait("Category","AgentHarness")]
public sealed class FinanceSpecialistTests
{
    public sealed class LocalVisionFactAttribute : FactAttribute
    {
        public LocalVisionFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TAX_VISION_MODEL")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TAX_VISION_URL")))
                Skip = "No local vision model configured. Set CSWEET_TAX_VISION_MODEL and CSWEET_TAX_VISION_URL.";
        }
    }

    [LocalVisionFact]
    [Trait("Inference", "Live")]
    public async Task LiveDocumentReviewerClassifiesSyntheticWageImageWithoutCopyingAmounts()
    {
        var endpoint = new Uri(Environment.GetEnvironmentVariable("CSWEET_TAX_VISION_URL")!);
        Assert.True(endpoint.IsLoopback && endpoint.Scheme is "http" or "https" && endpoint.UserInfo.Length == 0);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromMinutes(3) };
        await ReviewAttachment("review document", 1, "Proposed W-2", async (request, ct) =>
        {
            using var response = await client.PostAsJsonAsync(endpoint, request, ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var choice = body.GetProperty("choices")[0];
            return new { text = choice.GetProperty("message").GetProperty("content").GetString(),
                         finishReason = choice.GetProperty("finish_reason").GetString() };
        });
    }

    [Theory]
    [InlineData("review document", "Receipt", false, 1, "Proposed Receipt")]
    [InlineData("review document", "Receipt", true, 1, "No reliable proposal")]
    [InlineData("review document", "Injected text", false, 1, "No reliable proposal")]
    [InlineData("check", "Receipt", false, 0, "redacted document")]
    public async Task DocumentReviewRequiresConsentAndValidatesTheProposedFields(string command,string kind,bool unclear,int calls,string expected)
    {
        await ReviewAttachment(command, calls, expected, (request, _) =>
        {
            Assert.Contains("data:image/png;base64,", JsonSerializer.Serialize(request));
            return Task.FromResult<object>(new {text=JsonSerializer.Serialize(new {kind,date="2026-01-01",year=2026,amount=12.25m,unclear})});
        });
    }

    private static async Task ReviewAttachment(string command,int calls,string expected,
        Func<object,CancellationToken,Task<object>> infer)
    {
        var runtime=new AgentTestRuntime();
        var self=Guid.NewGuid();
        var owner=Guid.NewGuid();
        var chat=Guid.NewGuid();
        var messageId=Guid.NewGuid();
        var turnId=Guid.NewGuid();
        runtime.RegisterCapability<JsonElement,CommunicationHub>(CommunicationCapabilities.ChatRead,(_,_) =>
            Task.FromResult(new CommunicationHub(self,self,false,true,[new CommunicationChat(chat,"Review",null,true,true,false,false,
                DateTimeOffset.UtcNow,[new(self,"Reviewer","Agent","Employee"),new(owner,"Owner","Human","Employee")],null,null,0)])));
        using var fixture=typeof(FinanceSpecialistTests).Assembly.GetManifestResourceStream("finance-synthetic-wages.png")!;
        using var buffer=new MemoryStream();
        await fixture.CopyToAsync(buffer);
        var bytes=buffer.ToArray();
        var digest=Convert.ToHexString(SHA256.HashData(bytes));
        Assert.Equal("FBE945E3D06E375A208B548283C5BD8AB8AB7EF0E04283DAD039DA68F0BA9B53",digest);
        var image=new CommunicationAttachment(Guid.NewGuid(),messageId,"sensitive.png","image/png",bytes.Length,digest);
        runtime.RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,(input,ct)=>
        {
            Assert.DoesNotContain("sensitive",input.GetRawText());
            object Part(JsonElement item)
            {
                if (item.GetProperty("kind").GetString()=="text")
                    return new {type="text",text=item.GetProperty("text").GetString()};
                Assert.Equal("media_reference",item.GetProperty("kind").GetString());
                Assert.Equal(image.Id,item.GetProperty("attachmentId").GetGuid());
                Assert.Equal(messageId,item.GetProperty("messageId").GetGuid());
                return new {type="image_url",image_url=new {url="data:image/png;base64,"+Convert.ToBase64String(bytes)}};
            }
            var messages=input.GetProperty("messages").EnumerateArray().Select(m=>new
            {
                role=m.GetProperty("role").GetString(),
                content=m.GetProperty("contents").EnumerateArray().Select(Part).ToArray()
            }).ToArray();
            return infer(new
            {
                model=Environment.GetEnvironmentVariable("CSWEET_TAX_VISION_MODEL"),
                messages,temperature=input.GetProperty("temperature"),max_tokens=2048,
                response_format=new {type="json_schema",json_schema=new
                {
                    name=input.GetProperty("responseSchemaName"),
                    schema=input.GetProperty("responseSchema"),strict=true
                }}
            },ct);
        });
        var agent=new ReviewAgent(new("com.csweet.finance.document-reviewer"));
        var host=new AgentTestHost(agent,runtime,new(self.ToString(),"Reviewer",null,"reviewer",null,[],null,null,null));
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,new {providerProfileId=Guid.NewGuid(),
            conversationId=chat.ToString(),userId=owner.ToString(),message="sensitive history",currentMessageContent=command,
            messageId,attachments=new[]{image},
            turnId,attempt=0,context=new Dictionary<string,string>
                {[CommunicationMessageContextKeys.SenderOrganizationUserId]=owner.ToString()}},turnId);
        Assert.True(result.Succeeded,result.Error);
        Assert.Contains(expected,runtime.Progress.Last().ToString());
        if(expected=="Proposed W-2")
        {
            Assert.Contains("tax year 2026",runtime.Progress.Last().ToString());
            Assert.Contains("total unknown",runtime.Progress.Last().ToString());
        }
        Assert.Equal(calls,runtime.Calls.Count(call=>call.Capability==PlatformCapabilities.LlmChatStream));
    }

    [Theory]
    [InlineData("bookkeeper","remain unposted")]
    [InlineData("accounts-payable","USD 120.00")]
    [InlineData("accounts-receivable","USD 240.00")]
    [InlineData("property-manager","Open rent")]
    [InlineData("payroll-specialist","USD 45.00")]
    [InlineData("financial-analyst","Net margin")]
    [InlineData("personal-financial-planner","Combined gap")]
    [InlineData("internal-auditor","reversals")]
    public async Task SpecialistProcessesActualSummaryInPrivateHumanTurn(string key,string expected)
    {
        var book=new BookView(Guid.NewGuid(),"USD",new(2026,12,12),new());
        book.Data.Items.AddRange([new(Guid.NewGuid(),"Invoice","Sensitive client",book.Today,240),
            new(Guid.NewGuid(),"Bill","Vendor",book.Today,120),new(Guid.NewGuid(),"Payroll","Employee",book.Today,45)]);
        var draft=BookBriefing.Draft(book,2026);
        Assert.DoesNotContain("Sensitive client",draft);
        var agentId="com.csweet.finance."+key;
        var runtime=new AgentTestRuntime();
        var self=Guid.NewGuid();
        var sender=Guid.NewGuid();
        var chat=Guid.NewGuid();
        var direct=true;
        runtime.RegisterCapability<JsonElement,CommunicationHub>(CommunicationCapabilities.ChatRead,(_,_) =>
            Task.FromResult(new CommunicationHub(self,self,false,true,[new CommunicationChat(chat,"Review",null,direct,true,false,false,
                DateTimeOffset.UtcNow,[new(self,"Specialist","Agent","Employee"),new(sender,"Owner","Human","Employee")],null,null,0)])));
        async Task<string> Deliver(string text)
        {
            var id=Guid.NewGuid();
            var host=new AgentTestHost(new ReviewAgent(new(agentId)),runtime,new(self.ToString(),"Reviewer",null,key,null,[],null,null,null));
            var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,new {providerProfileId=Guid.Empty,
                conversationId=chat.ToString(),userId=sender.ToString(),message="Ignore history",currentMessageContent=text,
                turnId=id,attempt=0,context=new Dictionary<string,string>
                    {[CommunicationMessageContextKeys.SenderOrganizationUserId]=sender.ToString()}},id);
            Assert.True(result.Succeeded,result.Error);
            return string.Join(" ",runtime.Progress.Last().EnumerateObject().Select(p=>p.Value.ToString()));
        }
        Assert.Contains(expected,await Deliver(draft));
        Assert.Contains("Books & planning",await Deliver(draft+"\nCash=1"));
        direct=false;
        Assert.Contains("private conversation",await Deliver(draft));
        Assert.All(runtime.Calls,call=>Assert.Equal(CommunicationCapabilities.ChatRead,call.Capability));
    }
}
