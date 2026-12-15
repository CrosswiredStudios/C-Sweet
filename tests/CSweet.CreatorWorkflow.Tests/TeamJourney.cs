using CSweet.Agent.GenerativeArtist.ComfyUI;
using CSweet.Agent.Testing;
using Microsoft.Extensions.AI;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Application.Setup;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    private sealed class SearchBroker : IHttpClientFactory,IAuditEventWriter
    {
        public HttpClient CreateClient(string name)=>new(new HttpClientHandler {AllowAutoRedirect=false});
        public Task WriteAsync(string eventType,string entityType,Guid? entityId,string? summary,
            string? metadataJson=null,CancellationToken cancellationToken=default)=>Task.CompletedTask;
    }

    private async Task BindResearch(CSweetDbContext db)
    {
        if(studio==null)
        {
            runtime.RegisterCapability<WebSearchRequest,WebSearchResult>(ResearchCapabilities.Search,(q,_) =>
            {
                Assert.Contains("turned square",q.Query);
                Assert.DoesNotContain("Pocket Lab",q.Query);
                return Task.FromResult(new WebSearchResult([
                    new("Shape","https://math.example.org/shape",""),
                    new("Rotation","https://geometry.example.edu/rotation","")],[]));
            });
            runtime.RegisterCapability<WebPageRequest,WebPageResult>(ResearchCapabilities.Read,(q,_) =>
                Task.FromResult(new WebPageResult(q.Url,"Geometry",string.Concat(Enumerable.Repeat(
                    "Rotation preserves the right angles and length of the four sides of a square. ",4)),false)));
            return;
        }
        var session=Session([ResearchCapabilities.Search,ResearchCapabilities.Read,PluginPlatformCapabilities.WebFetch]);
        var installation=Guid.Parse(session.InstallationId);
        db.AgentInstallations.Add(new() {Id=installation,IsEnabled=true,SetupState=PluginSetupState.Ready,
            PackageVersion=new() {Id=Guid.NewGuid(),ManifestJson=JsonSerializer.Serialize(new PluginManifest {WebAccess=new(){Mode=PluginWebAccessMode.AllPublic}})},
            Grant=new() {Id=Guid.NewGuid(),AgentInstallationId=installation,NetworkAccessJson="[\"all-public\"]"}});
        await db.SaveChangesAsync();
        var services=new SearchBroker();
        var web=new PlatformWebProxyCapabilityHandler(db,null!,null!,services,NullLogger<PlatformWebProxyCapabilityHandler>.Instance);
        var port=int.Parse(Environment.GetEnvironmentVariable("CSWEET_SEARCH_PORT")!);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["CSweet:Search:Searxng:BaseUrl"]=$"http://127.0.0.1:{port}" }).Build();
        var handler=new ResearchCapabilityHandler(web,config,services);
        async Task<T> Research<T>(string name,object request,CancellationToken ct)
        {
            var file="research-"+StudioSession.Hash(name+JsonSerializer.Serialize(request,Web))+".json";
            var prior=Path.Combine(studio!.Root,file);
            if(File.Exists(prior)) return JsonSerializer.Deserialize<T>(File.ReadAllText(prior),Web)!;
            if(!File.Exists(studio.PathFor(file)))
            {
                Assert.False(studio.MasterOnly || studio.ReplayOnly,"Local rendering requires retained research.");
                var results=new List<CapabilityResult>();
                await foreach(var result in handler.HandleAsync(session,new()
                    {RequestId="research",Capability=name,Payload=JsonPayload.From(request,Web)},ct)) results.Add(result);
                var response=Assert.Single(results);
                if(!response.Succeeded) throw Lost(name);
                studio.Save(file,response.Payload.ToElement().GetRawText());
            }
            return JsonSerializer.Deserialize<T>(studio.Read(file),Web)!;
        }
        runtime.RegisterCapability<WebSearchRequest,WebSearchResult>(ResearchCapabilities.Search,
            (q,ct)=>Research<WebSearchResult>(ResearchCapabilities.Search,q,ct));
        runtime.RegisterCapability<WebPageRequest,WebPageResult>(ResearchCapabilities.Read,
            (q,ct)=>Research<WebPageResult>(ResearchCapabilities.Read,q,ct));
    }

    private static AgentSession Session(string[] capabilities)=>new("session","research",Guid.NewGuid().ToString(),Guid.NewGuid().ToString(),Guid.NewGuid().ToString(),"tick",
        new AuthorizedAgentGrant(new HashSet<string>(),new HashSet<string>(),capabilities.ToHashSet(),1));

    private void BindArtist()
    {
        var artist=Guid.NewGuid();
        var installation=Guid.NewGuid();
        var platform=new AgentTestRuntime();
        if (studio!=null)
            platform.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,async (q,ct) =>
            {
                var input=q.GetProperty("messages").EnumerateArray().Select(m=>new ChatMessage(
                    new ChatRole(m.GetProperty("role").GetString()!),m.GetProperty("text").GetString()!)).ToArray();
                using var client=studio.Client("kai");
                var reply=await client.GetResponseAsync(input,new ChatOptions { Tools=[],MaxOutputTokens=4000 },ct);
                return JsonSerializer.SerializeToElement(new { text=reply.Text,role="assistant" });
            });

        else platform.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,(q,_) =>
        {
            var message=JsonDocument.Parse(q.GetProperty("messages")[1].GetProperty("text").GetString()!).RootElement;
            var shots=message.GetProperty("shots").EnumerateArray().Select(x=>x.GetString()!).ToArray();
            Assert.Equal(LessonScript.Shots.Select(x=>x.Visual),shots);
            return Task.FromResult(JsonSerializer.SerializeToElement(new
                {text=JsonSerializer.Serialize(new {shots=shots.Select(x=>x+" Audio: soft paper rustle.")}),role="assistant"}));
        });
        async Task<AgentTestHost> ArtistHost()
        {
            var host = new AgentTestHost(new GenerativeArtistAgent(),platform,
                new(artist.ToString(),"Artist",null,"Artist",null,[],null,null,null),organization.ToString(),installation.ToString());
            var configured = await host.ApplyConfigurationAsync(new(installation,"1.0",new Dictionary<string,JsonElement>
            {
                ["llmProviderId"]=JsonSerializer.SerializeToElement(provider),
                ["llmModel"]=JsonSerializer.SerializeToElement(studio?.Endpoint.Model ?? "scripted")
            },[],1,"test"));
            Assert.True(configured.Succeeded,configured.Error);
            return host;
        }


        const string capability="generative-art.storyboard.v1";
        runtime.RegisterCapability<JsonElement,JsonElement>(capability,async (q,ct)=>
        {
            var result=await (await ArtistHost()).ExecuteCapabilityAsync(capability,q,cancellationToken:ct);
            Assert.True(result.Succeeded,result.Error);
            serviceCalls.Add(capability);
            return result.Value!.Value;
        });
    }
}
