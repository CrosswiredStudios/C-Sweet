using System.Security.Cryptography;
using System.Text;
using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Marketing;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Fixture = CSweet.UnitTests.ConnectorPlanServiceTests.Fixture;

namespace CSweet.UnitTests;

public sealed class CampaignStudioTests
{
    private readonly Guid user=Guid.NewGuid();
    private readonly Clock clock=new();
    private readonly EphemeralDataProtectionProvider keys=new();

    [Fact]
    public void StudioMigrationIsDiscoveredAndDatabaseModelMatchesTheSnapshot()
    {
        using var db=new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        Assert.Contains("20261212180500_CampaignStudio",db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = new(2027,1,5,10,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    private CampaignStudioService Studio(Fixture f)
    {
        f.Db.ChangeTracker.Clear();
        return new(f.Db,clock,Options.Create(new PluginConnectionOptions { PublicBaseUrl="https://studio.example.org" }),keys);
    }

    private async Task<Guid> Seed(Fixture f)
    {
        f.Db.CoreOrganizations.Add(new() { Id=f.Organization,Name="Café Test" });
        f.Db.CoreOrganizationUsers.Add(new() { Id=Guid.NewGuid(),OrganizationId=f.Organization,
            EmployeeType=EmployeeType.Human,ApplicationUserId=user,PermissionLevel=OrganizationPermissionLevel.Owner });
        f.Connector.Grant!.RequiredCapabilitiesJson=$"[\"{PublicationQueue.Capability}\"]";
        f.Connector.Grant.EventSubscriptionsJson=$"[\"{PublicationQueue.Wake}\"]";
        f.Connector.Grant.ProvidedCapabilitiesJson="[]";
        f.Db.CoreOrganizationUsers.Add(new() { Id=Guid.NewGuid(),OrganizationId=f.Organization,
            DisplayName="Independent provider",EmployeeType=EmployeeType.Agent,AgentInstallationId=f.Connector.Id });
        await f.Db.SaveChangesAsync();
        await Studio(f).ChangeAsync(f.Organization,user,new(0,"campaign",Campaign:new() { Name="Opening",Goal="Bookings",
            Brief="Local offer",Budget=120,Ends=new(2027,2,10) }),default);
        var snap=await Get(f);
        Assert.Equal((await f.Db.CoreOrganizationUsers.SingleAsync(x => x.ApplicationUserId == user)).Id, snap.MemberId);
        Assert.True(Assert.Single(snap.Agents).Publisher);
        return Assert.Single(snap.Board.Campaigns).Id;
    }

    private Task<MarketingSnapshot> Get(Fixture f)=>Studio(f).GetAsync(f.Organization,user,default);
    private async Task Act(Fixture f,MarketingAction action)
    {
        var snapshot=await Get(f);
        await Studio(f).ChangeAsync(f.Organization,user,action with {Revision=snapshot.Revision},default);
    }
    private Task<PublicationResponse> Agent(Fixture f,PublicationRequest request)=>
        Studio(f).Broker(f.Organization,f.Connector.Id,request,default);

    private async Task<Guid> Schedule(Fixture f,Guid campaign,Guid? media=null)
    {
        await Act(f,new(0,"discover",f.Connector.Id));
        var pending=await Agent(f,new("pending"));
        Assert.True(pending.Discover);
        var version=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{f.Connection.Id:N}.{f.Connection.UpdatedAt.UtcTicks}")));
        var target=new PublicationAccount("account",version,"mastodon","123","Owner");
        await Agent(f,new("accounts",pending.RequestId,Accounts:[target]));
        await Act(f,new(0,"post",CampaignId:campaign,Post:new(){ Caption="Doors open tomorrow.",Account=target,
            Publisher=f.Connector.Id,MediaId=media,Stage="Review" },LocalTime:new(2027,1,5,10,30,0)));
        var id=(await Get(f)).Board.Posts.Single().Id;
        if(media!=null)
            await Assert.ThrowsAsync<ArgumentException>(()=>Act(f,new(0,"schedule",id,campaign)));
        await Act(f,new(0,"schedule",id,campaign,Text:media!=null?"rights":null));
        Assert.Empty((await Agent(f,new("pending"))).Due!);
        Assert.True(await f.Db.AgentPlatformEventOutbox.AnyAsync(e=>e.TargetInstallationId==f.Connector.Id &&
            e.EventType==PublicationQueue.Wake && e.NextAttemptAt==clock.Now.AddMinutes(30)));
        clock.Now=clock.Now.AddMinutes(30);
        return id;
    }

    [Fact]
    public async Task CommercialApprovalRetryAndRestartKeepTheOtherShotsAndPreviousCut()
    {
        await using var f=await Fixture.Create();
        var campaign=await Seed(f);
        var state=await Get(f);
        var owner=state.MemberId;
        var artist=state.Agents.Single().Id;
        var installation=await f.Db.AgentInstallations.Include(i=>i.Grant).SingleAsync(i=>i.Id==f.Connector.Id);
        installation.Grant!.ProvidedCapabilitiesJson="[\"generative-art.commercial.v1\"]";
        var room=Guid.NewGuid();
        var photo=Guid.NewGuid();
        f.Db.CoreConversations.Add(new() { Id=room, OrganizationId=f.Organization,IsPrivate=true });
        foreach(var id in new[]{owner,artist}) f.Db.ConversationParticipants.Add(new()
            { Id=Guid.NewGuid(),ConversationId=room,OrganizationUserId=id });
        f.Db.MediaAssets.Add(new() { Id=photo,OrganizationId=f.Organization,ContentType="image/png",FileName="product.png" });
        await f.Db.SaveChangesAsync();

        CommercialScene[] scenes=[new(Guid.NewGuid(),"Opening",photo,5,"subtle","Push in"),
            new(Guid.NewGuid(),"Demo",photo,5,"balanced","Pour"),new(Guid.NewGuid(),"End",photo,5,Caption:"Shop today")];
        var boardId=Guid.NewGuid();
        Task Change(string command,Guid? shot=null,Guid? request=null) => Act(f,new(0,"commercial",CampaignId:campaign,
            Commercial:new(command,boardId,artist,room,Scenes:scenes,ShotId:shot,RequestId:request)));
        async Task<CommercialBoard> Board() => Assert.Single((await Get(f)).Board.Commercials);
        var first=scenes[0];
        scenes[0]=first with { PhotoId=Guid.NewGuid() };
        await Assert.ThrowsAsync<ArgumentException>(()=>Change("save"));
        scenes[0]=first;
        await Change("save");
        await Assert.ThrowsAsync<ArgumentException>(()=>Change("prepare",first.Id));
        await Change("approve");

        async Task<Guid> Render(Guid? shot,bool accept=true)
        {
            await Change("prepare",shot);
            var brief=(await Board()).Pending!;
            var key=brief.RequestId;
            Assert.Equal("Ready to send",(await Get(f)).CommercialProgress.Single().Status);
            await Assert.ThrowsAsync<ArgumentException>(()=>Change("prepare",shot));
            await Assert.ThrowsAsync<ArgumentException>(()=>Change("accept",request:key));
            var message=Guid.NewGuid();
            var job=Guid.NewGuid();
            var clip=Guid.NewGuid();
            f.Db.CoreConversationMessages.Add(new() { Id=message,ConversationId=room,SenderOrganizationUserId=owner,
                Content=brief.ToMessage(), IdempotencyKey=$"communication-message:{owner:N}:{key:N}" });
            foreach(var part in brief.Parts) f.Db.ConversationMessageAttachments.Add(new() {
                Id=Guid.NewGuid(),MessageId=message,MediaAssetId=part.AssetId,ConversationId=room,OrganizationId=f.Organization });
            f.Db.GenAiJobs.Add(new() { Id=job,OrganizationId=f.Organization,AgentInstallationId=f.Connector.Id,
                MessageId=message,ConversationId=room,Status=CSweet.Domain.Setup.GenAiJobStatus.Succeeded });
            f.Db.MediaAssets.Add(new() { Id=clip,OrganizationId=f.Organization,GenAiJobId=job,Width=1280,Height=720,
                ContentType="video/mp4",DurationSeconds=brief.Parts.Sum(x=>x.Seconds),FileName="clip.mp4" });
            await f.Db.SaveChangesAsync();
            var reopened=await Studio(f).GetAsync(f.Organization,user,default);
            Assert.Equal(clip,Assert.Single(reopened.CommercialProgress).AssetId);
            await Change(accept?"accept":"reject",request:key);
            await Assert.ThrowsAsync<ArgumentException>(()=>Change("accept",request:key));
            return clip;
        }

        var opening=await Render(first.Id);
        var rejected=await Render(scenes[1].Id,false);
        var end=await Render(scenes[2].Id);
        await Assert.ThrowsAsync<ArgumentException>(()=>Change("prepare"));
        var demo=await Render(scenes[1].Id);
        var ready=await Board();
        Assert.DoesNotContain(rejected,ready.Selected.Values);
        Assert.Equal([opening,demo,end],ready.Request(null,Guid.NewGuid()).Parts.Select(p=>p.AssetId));
        var cut=await Render(null);
        Assert.Equal(cut,(await Board()).CurrentCut);
        scenes[2]=scenes[2] with { Caption="Order now" };
        await Change("save");
        var revised=await Board();
        Assert.Null(revised.CurrentCut);
        Assert.False(revised.Approved);
        Assert.Equal(3,revised.Selected.Count);
        Assert.Equal(cut,revised.ApprovedCut);
        scenes[1]=scenes[1] with { Motion="dynamic" };
        await Change("save");
        revised=await Board();
        Assert.Equal(2,revised.Selected.Count);
        Assert.Equal(opening,revised.Selected[first.Id]);
        Assert.Equal(end,revised.Selected[scenes[2].Id]);
        Assert.Equal(5,revised.History.Length);
        Assert.Empty((await Get(f)).Board.Posts);
        var participant=await f.Db.ConversationParticipants.SingleAsync(p=>p.ConversationId==room && p.OrganizationUserId==owner);
        participant.LeftAt=DateTimeOffset.UtcNow;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(()=>Change("approve"));
    }

    [Fact]
    public async Task ProductPhotoDraftPreservesMediaHistoryAndRequiresCopyForReview()
    {
        await using var f=await Fixture.Create();
        var campaign=await Seed(f);
        var owner=(await Get(f)).MemberId;
        var photo=Guid.NewGuid();
        var room=Guid.NewGuid();
        var job=Guid.NewGuid();
        f.Db.GenAiJobs.Add(new() { Id=job, OrganizationId=f.Organization, ConversationId=room,
            Status=CSweet.Domain.Setup.GenAiJobStatus.Succeeded });
        f.Db.MediaAssets.Add(new() { Id=photo, OrganizationId=f.Organization, ContentType="image/png",
            GenAiJobId=job, Sha256=new string('a',64),FileName="product.png" });
        f.Db.ConversationParticipants.Add(new(){ Id=Guid.NewGuid(),ConversationId=room,OrganizationUserId=owner });
        await f.Db.SaveChangesAsync();
        MarketingAction Save(CampaignPost post) => new(0,"post",post.Id,campaign,Post:post,LocalTime:new(2027,1,5,10,30,0));
        await Act(f,Save(new() { MediaId=photo, Channel="Social" }));
        var draft=Assert.Single((await Get(f)).Board.Posts);
        Assert.True(draft.Generated);
        Assert.Equal("Draft",draft.Stage);
        await Assert.ThrowsAsync<ArgumentException>(()=>Act(f,Save(draft with { Stage="Review" })));
        await Assert.ThrowsAsync<ArgumentException>(()=>Act(f,new(0,"remind",draft.Id,campaign)));
        await Act(f,Save(draft with { Caption="New product",MediaId=null }));
        var previous=Assert.Single(Assert.Single((await Get(f)).Board.Posts).History);
        Assert.Equal(photo,previous.MediaId);
        Assert.Equal("image/png",previous.Format);
        Assert.True(previous.Generated);
    }

    [Fact]
    public async Task MediaLinkChecksClaimRightsAndCurrentConversationMembership()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        var owner=(await f.Db.CoreOrganizationUsers.SingleAsync(x=>x.ApplicationUserId==user)).Id;
        var media=Guid.NewGuid();
        var room=Guid.NewGuid();
        f.Db.MediaAssets.Add(new() { Id=media,OrganizationId=f.Organization,ContentType="image/jpeg",
            Sha256=new string('a',64),FileName="photo.jpg" });
        f.Db.ConversationParticipants.Add(new(){ Id=Guid.NewGuid(),ConversationId=room,OrganizationUserId=owner });
        f.Db.ConversationMessageAttachments.Add(new(){ Id=Guid.NewGuid(),ConversationId=room,
            OrganizationId=f.Organization,MessageId=Guid.NewGuid(),MediaAssetId=media });
        await f.Db.SaveChangesAsync();
        var post=await Schedule(f,c,media);
        var token=(await Get(f)).Board.Posts.Single().Decision!.Value;
        Assert.Null(await Studio(f).ResolveAsset(f.Organization,post,token,default));
        var work=(await Agent(f,new("claim",post))).Work!;
        Assert.EndsWith($"{token:N}.jpg",work.MediaUrl);
        Assert.Null(await Studio(f).ResolveAsset(f.Organization,post,Guid.NewGuid(),default));
        Assert.Equal(media,await Studio(f).ResolveAsset(f.Organization,post,token,default));
        var member=await f.Db.ConversationParticipants.SingleAsync(x=>x.ConversationId==room);
        member.LeftAt=clock.Now;
        await f.Db.SaveChangesAsync();
        Assert.Null(await Studio(f).ResolveAsset(f.Organization,post,token,default));
    }

    [Fact]
    public async Task FollowUpAndWeeklyReminderHaveSeparateDurableDeadlines()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        await Act(f,new(0,"entry",Entry:new() { CampaignId=c,Kind="Task",Title="Seasonal review",Due=new(2027,1,6) }));
        clock.Now=clock.Now.AddDays(1);
        await Studio(f).Review(f.Organization,default);
        await Studio(f).Review(f.Organization,default);
        Assert.Equal(1,await f.Db.UserNotifications.CountAsync(x=>x.Category=="Marketing"));
        Assert.Null((await Get(f)).Board.Entries.Single().Reminder);
        clock.Now=clock.Now.AddDays(6);
        await Studio(f).Review(f.Organization,default);
        Assert.Equal(2,await f.Db.UserNotifications.CountAsync(x=>x.Category=="Marketing"));
    }

    [Fact]
    public async Task ExclusiveDeliverySurvivesReplayAndReceiptsAreBoundToTheClaim()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        var id=await Schedule(f,c);
        Assert.Equal(id,Assert.Single((await Agent(f,new("pending"))).Due!));
        var job=(await Agent(f,new("claim",id))).Work!;
        Assert.Equal("Doors open tomorrow.",job.Caption);
        Assert.Null((await Agent(f,new("claim",id))).Work);
        await Agent(f,new("result",id,Guid.NewGuid(),Outcome:"Accepted",Receipt:"wrong"));
        Assert.Equal("Sending",(await Get(f)).Board.Posts.Single().Stage);
        var result=new PublicationRequest("result",id,job.Claim,Outcome:"Accepted",Receipt:"555");
        await Agent(f,result);
        var accepted=await Get(f);
        await Agent(f,result);
        Assert.Equal(accepted.Revision,(await Get(f)).Revision);
        Assert.Equal("555",accepted.Board.Posts.Single().Receipt);
        for(int n=0;n<2;n++)
        {
            await Act(f,new(0,"inbox",id,c));
            var read=(await Agent(f,new("claim",id))).Work!;
            Assert.Equal("555",read.Receipt);
            await Agent(f,new("result",id,read.Claim,Outcome:"Read",Replies:[new("321","reader","Opening hours?")]));
        }
        Assert.Equal("Opening hours?",Assert.Single((await Get(f)).Board.Entries).Detail);
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("pause")]
    [InlineData("late")]
    [InlineData("pauseCampaign")]
    public async Task StaleWakeCannotPublish(string reason)
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        var id=await Schedule(f,c);
        if(reason=="revoke")
        {
            var current=await f.Db.PluginConnections.SingleAsync(x=>x.Id==f.Connection.Id);
            current.UpdatedAt=current.UpdatedAt.AddSeconds(5);
            await f.Db.SaveChangesAsync();
        }
        else if(reason=="late") clock.Now=clock.Now.AddHours(2);
        else await Act(f,new(0,reason,c));
        Assert.Null((await Agent(f,new("claim",id))).Work);
        Assert.Empty((await Agent(f,new("pending"))).Due!);
        Assert.Equal("Held",(await Get(f)).Board.Posts.Single().Stage);
    }

    [Fact]
    public async Task UnknownDeliveryStaysUnconfirmedAfterRestart()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        var id=await Schedule(f,c);
        Assert.NotNull((await Agent(f,new("claim",id))).Work);
        clock.Now=clock.Now.AddMinutes(32);
        await Studio(f).Review(f.Organization,default);
        Assert.Null((await Agent(f,new("claim",id))).Work);
        Assert.Equal("Unconfirmed",(await Get(f)).Board.Posts.Single().Stage);
    }

    [Fact]
    public async Task ManualCalendarReminderAndVersionedDraftRequireOwner()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Studio(f).GetAsync(f.Organization,Guid.NewGuid(),default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(()=>Studio(f).ChangeAsync(f.Organization,user,new(0,"pause"),default));
        var form=new CampaignPost { Caption="Coffee",Channel="Local radio" };
        await Act(f,new(0,"post",CampaignId:c,Post:form,LocalTime:new(2027,1,6,10,0,0)));
        var id=(await Get(f)).Board.Posts.Single().Id;
        await Act(f,new(0,"post",id,c,Post:form with { Caption="Coffee at noon",Stage="Review" },LocalTime:new(2027,1,6,10,0,0)));
        await Act(f,new(0,"remind",id,c));
        clock.Now=clock.Now.AddDays(1);
        await Studio(f).Review(f.Organization,default);
        var snap=await Get(f);
        var p=Assert.Single(snap.Board.Posts);
        Assert.Equal("Reminded",p.Stage);
        Assert.Equal("Coffee",Assert.Single(p.History).Caption);
        await Studio(f).Review(f.Organization,default);
        Assert.Equal(snap.Revision,(await Get(f)).Revision);
        Assert.False(await f.Db.AgentPlatformEventOutbox.AnyAsync(e=>e.EventType==PublicationQueue.Wake));
        Assert.True(await f.Db.ApplicationRealtimeOutbox.AnyAsync(e=>e.EventType==PublicationQueue.Changed));
    }

    [Fact]
    public async Task BudgetReservationIsBoundedAndSalesAndLeadsAreDeduplicated()
    {
        await using var f=await Fixture.Create();
        var c=await Seed(f);
        var policy=new MarketingPolicy { Mode="Budget",SpendLimit=100,Networks="mastodon",Until=clock.Now.AddDays(30) };
        Assert.True((await Agent(f,new("standalone"))).AllowStandalone);
        await Act(f,new(0,"policy",Policy:policy));
        Assert.False((await Agent(f,new("standalone"))).AllowStandalone);
        var entry=new StudioEntry { CampaignId=c,Title="Ad",Kind="Spend",Amount=30 };
        await Act(f,new(0,"entry",Entry:entry));
        await Act(f,new(0,"entry",Entry:entry with {Kind="Reservation",Amount=70}));
        await Assert.ThrowsAsync<ArgumentException>(()=>Act(f,new(0,"entry",Entry:entry with {Kind="Reservation",Amount=1})));
        await Act(f,new(0,"page",CampaignId:c,Page:new("Radio","Opening","Coffee","https://example.org","BREW",true,"A")));
        var link=(await Get(f)).Reports.Single();
        var secret=await Studio(f).Rotate(f.Organization,user,link.Id,default);
        var order=new Conversion("invoice-43",60,true,"Till");
        Assert.Null(await Studio(f).Visit(link.Id,"order",new string('x',64),order,default));
        Assert.NotNull(await Studio(f).Visit(link.Id,"order",secret,order,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>Act(f,new(0,"sale",link.Id,Order:order)));
        for(int i=0;i<2;i++) Assert.NotNull(await Studio(f).Visit(link.Id,"lead","owner@example.org",null,default));
        var snap=await Get(f);
        Assert.Equal(new CampaignNumbers(70,30,1,1,60),CampaignNumbers.For(snap,c));
        Assert.Equal(2,CampaignNumbers.For(snap,c).ReturnOnSpend);
        Assert.Equal(1,snap.Reports.Single().Imported);
        var contact=Assert.Single(snap.Reports.Single().Contacts);
        Assert.Equal("owner@example.org",contact.Email);
        await Act(f,new(0,"forget",contact.Id));
        Assert.Empty((await Get(f)).Reports.Single().Contacts);
        await Act(f,new(0,"disableLink",link.Id));
        Assert.Null(await Studio(f).Visit(link.Id,"order",secret,order with { Order="new" },default));
    }
}
