using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

[Trait("Category","AgentHarness")]
public sealed class WorkEvidencePostgresTests
{
    [WorkSchedulingPostgresTests.Postgres]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reservations_are_serialized_across_connections_and_release_on_completion(bool overlap)
    {
        await using var store = new WorkSchedulingPostgresTests.Database();
        await store.CreateAsync();
        var org = Guid.NewGuid();
        var board = Guid.NewGuid();
        var column = Guid.NewGuid();
        await using (var seed = store.Open())
        {
            seed.AddRange(new Organization { Id=org, Name="Arcade" }, new WorkBoard { Id=board, OrganizationId=org,
                Key="GAME", Name="Game", Columns=[new() { Id=column, BoardId=board, Name="Ready" }] });
            await seed.SaveChangesAsync();
        }
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Reserve(int number)
        {
            await using var db = store.Open();
            var path = overlap || number == 1 ? "src/score.ts" : "src/score.tsx";
            var scope = new EvidenceWriteScope([path],[Guid.NewGuid()]);
            var item = new WorkTask { Id=Guid.NewGuid(), OrganizationId=org, BoardId=board, BoardColumnId=column,
                IdentifierSequence=number, Identifier="GAME-"+number, IsExecutable=true, Kind=WorkItemKind.Task,
                Title="Inspect src/score.ts", Status=WorkTaskStatus.Ready, PlanningRevision=1,
                PlanningSpecificationJson=JsonSerializer.Serialize(new W.WorkItemPlanningSpecification(["Edit"],["Check"],
                    [scope.Constraint()]),JsonSerializerOptions.Web) };
            db.Add(item);
            await start.Task;
            try { await db.SaveChangesAsync(); return true; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Another open ticket")) { return false; }
        }
        var first = Reserve(1);
        var second = Reserve(2);
        start.SetResult();
        var accepted = await Task.WhenAll(first, second);
        await using var check = store.Open();
        Assert.Equal(overlap ? 1 : 2,accepted.Count(x => x));
        Assert.Equal(overlap ? 1 : 2,await check.CoreWorkTasks.CountAsync());
        if (!overlap) return;
        (await check.CoreWorkTasks.SingleAsync()).Status = WorkTaskStatus.Completed;
        await check.SaveChangesAsync();
        Assert.True(await Reserve(3));
        Assert.Equal(2,await check.CoreWorkTasks.CountAsync());
    }
}
