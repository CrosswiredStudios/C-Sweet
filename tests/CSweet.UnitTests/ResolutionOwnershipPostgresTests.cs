using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

[Trait("Category","AgentHarness")]
public sealed class ResolutionOwnershipPostgresTests
{
    [WorkSchedulingPostgresTests.Postgres]
    [InlineData("same-resolution",2)]
    [InlineData("same-target",1)]
    [InlineData("other-session",1)]
    [InlineData("other-owner",1)]
    [InlineData("legacy",1)]
    [InlineData("same-key",1)]
    [InlineData("orphan",2)]
    [InlineData("withdrawn",2)]
    [InlineData("cancelled-contribution",3)]
    public async Task S1_only_distinct_members_of_one_resolution_can_share_a_finding(string variation,int count)
    {
        await using var store = new WorkSchedulingPostgresTests.Database();
        await store.CreateAsync();
        var org = Guid.NewGuid();
        var board = Guid.NewGuid();
        var column = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var finding = Guid.NewGuid();
        var session = Guid.NewGuid();
        var repo = Guid.NewGuid();
        var administrator = new ApplicationUser { Id=Guid.NewGuid(), UserName="board-admin" };
        await using (var db = store.Open())
        {
            if (variation == "withdrawn")
                db.AddRange(administrator,new OrganizationUser { Id=Guid.NewGuid(), OrganizationId=org,
                    ApplicationUserId=administrator.Id, DisplayName="Administrator", EmployeeType=EmployeeType.Human,
                    PermissionLevel=OrganizationPermissionLevel.Owner });
            db.AddRange(new Organization { Id=org, Name="Lab" },
                new OrganizationUser { Id=owner, OrganizationId=org, DisplayName="Manager" },
                new OrganizationUser { Id=peer, OrganizationId=org, DisplayName="Peer" },
                new WorkBoard { Id=board, OrganizationId=org, Key="TEST", Name="Test", ManagerOrganizationUserId=owner,
                    Columns=[new() { Id=column, BoardId=board, Name="Ready" }] });
            await db.SaveChangesAsync();
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Reserve(int n)
        {
            await using var db = store.Open();
            var second = n == 2;
            var path = n == 3 ? "c.cs" : second && variation != "same-target" ? "b.cs" : "a.cs";
            var observation = second && variation is "same-target" or "orphan" ? Guid.NewGuid() : finding;
            var scope = new EvidenceWriteScope([],[observation]) {
                SharedFindings = second && variation == "legacy" ? null : [observation],
                ResolutionOwnerId = second && variation == "legacy" ? null : second && variation == "other-owner" ? peer : owner,
                Claims = [new("file",repo,path,ResourceAccess.Write,"main")] };
            var planning = new W.WorkItemPlanningSpecification(["Edit"],["Check"],
                [scope.Constraint(),RefinementPublication.Group(count == 3 ? ["first","second","third"] : ["first","second"])]);
            db.Add(new WorkTask { Id=Guid.NewGuid(), OrganizationId=org, BoardId=board, BoardColumnId=column,
                IdentifierSequence=n, Identifier="TEST-"+n, IsExecutable=true, Kind=WorkItemKind.Task,
                Title="Change module", Status=WorkTaskStatus.Ready, PlanningRevision=1,
                AccountableOrganizationUserId=second ? peer : owner,
                ProposalCoordinationSessionId=second && variation=="other-session" ? Guid.NewGuid() : session,
                ProposalArtifactDigest=new string('b',64), ProposalItemKey=n == 3 ? "third" : second && variation!="same-key" ? "second" : "first",
                PlanningSpecificationJson=JsonSerializer.Serialize(planning,JsonSerializerOptions.Web) });
            await start.Task;
            try { await db.SaveChangesAsync(); return true; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Another open ticket") ||
                variation == "other-owner" && ex.Message.Contains("current board manager")) { return false; }
        }
        var first = Reserve(1);
        var second = Reserve(2);
        start.SetResult();
        var accepted = (await Task.WhenAll(first,second)).Count(result => result);
        if (count == 3 && await Reserve(3)) accepted++;
        Assert.Equal(count,accepted);
        await using var fresh = store.Open();
        var retained = await fresh.CoreWorkTasks.AsNoTracking().ToListAsync();
        Assert.Equal(count,retained.Count);
        if (variation == "cancelled-contribution")
        {
            var cancelled = await fresh.CoreWorkTasks.SingleAsync(t => t.ProposalItemKey == "third");
            cancelled.Status = WorkTaskStatus.Cancelled;
            await fresh.SaveChangesAsync();
            await using var restarted = store.Open();
            foreach (var other in retained.Where(t => t.Id != cancelled.Id))
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    WorkEvidenceOwnership.ReadAsync(restarted,org,other.Id,default));
            return;
        }
        if (variation == "withdrawn")
        {
            async Task Configure(Guid manager)
            {
                await using var context = store.Open();
                var service = new WorkBoardService(context,new ScopedActionAuthorizationService(context),new TestAuditEventWriter());
                var before = await context.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == board);
                Assert.NotNull(await service.UpdateAsync(org,board,administrator.Id,
                    new(before.Name,before.Description,before.WorkstreamId,before.IsDefault,before.Revision)
                    { ManagerOrganizationUserId=manager }));
            }
            await Configure(peer);
            foreach (var task in retained)
                await Assert.ThrowsAsync<InvalidOperationException>(() => WorkEvidenceOwnership.ReadAsync(fresh,org,task.Id,default));

            // Only the explicit authority restoration can clear this hold. Neither
            // the successor nor the contributor can rewrite the reviewed manifest.
            await Configure(owner);
            await using var restored = store.Open();
            var records = await restored.CoreWorkTasks.AsNoTracking().ToDictionaryAsync(t=>t.Id);
            Assert.Equal(retained.Count,records.Count);
            foreach (var original in retained)
            {
                var current = records[original.Id];
                Assert.Equal(original.PlanningSpecificationJson,current.PlanningSpecificationJson);
                Assert.Equal(original.AssignmentRevision,current.AssignmentRevision);
                Assert.Equal(original.PlanningRevision,current.PlanningRevision);
                Assert.Equal(original.ProposalItemKey,current.ProposalItemKey);
                Assert.Equal(owner,(await WorkEvidenceOwnership.ReadAsync(restored,org,current.Id,default))!.ResolutionOwnerId);
            }
        }
        foreach (var task in retained)
        {
            if (count < 2 || variation == "orphan")
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    WorkEvidenceOwnership.ReadAsync(fresh,org,task.Id,default));
                continue;
            }
            var issued = Assert.IsType<EvidenceWriteScope>(await WorkEvidenceOwnership.ReadAsync(fresh,org,task.Id,default));
            var file = Assert.Single(issued.Claims);
            issued.VerifyChanges([file.Slot],repo,"main");
            Assert.Throws<InvalidOperationException>(() => issued.VerifyChanges(["c.cs"],repo,"main"));
            Assert.Throws<InvalidOperationException>(() => issued.VerifyChanges([file.Slot],repo,"other"));
        }
        if (variation == "same-resolution")
        {
            var task = await fresh.CoreWorkTasks.FirstAsync();
            var planning = JsonSerializer.Deserialize<W.WorkItemPlanningSpecification>(
                task.PlanningSpecificationJson!, JsonSerializerOptions.Web)!;
            var changed = new EvidenceWriteScope(["outside.cs"],[Guid.NewGuid()]);
            task.PlanningSpecificationJson = JsonSerializer.Serialize(planning with {
                Constraints = [changed.Constraint(),RefinementPublication.ReadGroup(planning)!]
            },JsonSerializerOptions.Web);
            await Assert.ThrowsAsync<InvalidOperationException>(() => fresh.SaveChangesAsync());
            await using var check = store.Open();
            Assert.Equal(finding,Assert.Single((await WorkEvidenceOwnership.ReadAsync(check,org,task.Id,default))!.FindingIds));
        }
    }
}
