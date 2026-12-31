using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.Security;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkManagementCapabilityHandlerTests
{
    private sealed class Publisher : CSweetAgentBase
    {
        public override string AgentId => "alternate.planner";
        public override string Version => "1.0.0";

        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
            AgentCapabilityRequest request,AgentRuntimeContext context,CancellationToken ct)
        {
            if (request.Arguments.TryGetProperty("itemId",out _))
                return AgentWorkResult.Success(await context.Platform.Work.RevisePlanningAsync(
                    request.Arguments.Deserialize<Wire.ReviseWorkItemPlanningRequest>(JsonOptions)!,ct));
            var input = request.Arguments.Deserialize<Wire.CreateWorkItemRequest>(JsonOptions)!;
            return AgentWorkResult.Success(await context.Platform.Work.CreateItemAsync(input,ct));
        }
    }

    [Fact, Trait("Category","AgentHarness")]
    public async Task G1_create_permission_cannot_publish_on_behalf_of_the_resolution_owner()
    {
        await using var db = CreateDb();
        var setup = SeedInstallation(db);
        var manager = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new OrganizationUser { Id=manager,OrganizationId=setup.OrganizationId,
            DisplayName="Resolution owner",IsActive=true,PermissionLevel=OrganizationPermissionLevel.Manager });
        var column = Column("Ready",WorkBoardColumnCategory.ToDo,0);
        var board = new WorkBoard { Id=Guid.NewGuid(),OrganizationId=setup.OrganizationId,
            Name="Returns",ManagerOrganizationUserId=manager,Columns=[column] };
        db.WorkBoards.Add(board);
        var parent = new WorkTask { Id=Guid.NewGuid(),OrganizationId=setup.OrganizationId,BoardId=board.Id,
            Title="Return",Kind=WorkItemKind.Story,BoardColumnId=column.Id,TypeKey=Wire.WorkItemTypeKeys.GeneralStoryV1 };
        db.CoreWorkTasks.Add(parent);
        Grant(db,setup,WorkItemActions.Create,GrantScopeKind.Board,board.Id);
        Grant(db,setup,WorkItemActions.RevisePlanning,GrantScopeKind.Board,board.Id);
        await db.SaveChangesAsync();
        var finding = Guid.NewGuid();
        var claim = new EvidenceWriteScope(["reference.md"],[finding]) {
            ResolutionOwnerId=manager,SharedFindings=[finding] };
        var command = new Wire.CreateWorkItemRequest(board.Id,"Correct reference","Preserve source","Task","Medium",
            null,parent.Id,null,"reference") { TypeKey=Wire.WorkItemTypeKeys.GeneralTaskV1,
            Planning=new(["Write the reference"],["Check sources"],[claim.Constraint(),RefinementPublication.Group(["first","second"])]),
            ProposalProvenance=new(Guid.NewGuid(),new string('b',64),"first") };

        async Task<(bool Accepted,string? Error)> Publish(object request)
        {
            var handler = CreateHandler(db,new TestAuditEventWriter());
            var runtime = new AgentTestRuntime();
            foreach (var action in new[] { WorkItemCapabilities.Create, WorkItemCapabilities.RevisePlanning })
                runtime.RegisterCapability<JsonElement,Wire.WorkItem>(action,async (r,_) => {
                    var response = await InvokeAsync(handler,Session(setup,action),action,r);
                    if (!response.Succeeded) throw new InvalidOperationException(response.Error);
                    return JsonSerializer.Deserialize<Wire.WorkItem>(response.Payload.ToByteArray(),JsonOptions)!;
                });
            try
            {
                var result = await new AgentTestHost(new Publisher(),runtime).ExecuteCapabilityAsync("publish",
                    JsonSerializer.SerializeToElement(request,JsonOptions));
                return (result.Succeeded,result.Error);
            }
            catch (InvalidOperationException ex) { return (false,ex.Message); }
        }

        var ordinary = command with { Planning=new(["Inspect"],["Read sources"]),ProposalProvenance=null,
            Title="Inspect record",IdempotencyKey="ordinary" };
        var allowed = await Publish(ordinary);
        Assert.True(allowed.Accepted,allowed.Error);
        var task = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id != parent.Id);
        var revision = new Wire.ReviseWorkItemPlanningRequest(board.Id,task.Id,command.Title,command.Description,parent.Id,
            command.Planning!,task.Revision,task.PlanningRevision,"replace") { ProposalProvenance=command.ProposalProvenance };
        for (var i=0;i<2;i++)
        {
            var blocked = await Publish(command);
            Assert.False(blocked.Accepted);
            Assert.Contains("resolution owner",blocked.Error);
            var denied = await Publish(revision);
            Assert.False(denied.Accepted);
            Assert.Contains("resolution owner",denied.Error);
        }
        Assert.Equal(2,await db.CoreWorkTasks.CountAsync());
        Assert.False(await db.CoreWorkTasks.AnyAsync(t => t.ProposalCoordinationSessionId != null));
    }
}
