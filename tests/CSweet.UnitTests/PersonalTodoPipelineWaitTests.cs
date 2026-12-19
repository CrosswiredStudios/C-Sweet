using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class PersonalTodoServiceTests
{
    [Theory]
    [InlineData("manager", true)]
    [InlineData("participant", true)]
    [InlineData("team", true)]
    [InlineData("outsider", false)]
    [InlineData("removed", false)]
    [InlineData("left-team", false)]
    [InlineData("ended-assignment", false)]
    [InlineData("archived-team", false)]
    [InlineData("wrong-project", false)]
    [InlineData("wrong-organization", false)]
    [InlineData("no-read-grant", false)]
    [InlineData("wrong-installation", false)]
    public async Task Pipeline_wait_requires_current_project_access_and_the_owning_reader(string scenario, bool allowed)
    {
        await using var db = CreateDb();
        var setup = Seed(db);
        var org = setup.Organization.Id;
        var employee = setup.Agent.Id;
        var installation = setup.Agent.AgentInstallationId!.Value;
        var project = Guid.NewGuid();
        var team = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        SeedDependencyScope(db, setup, team, project);
        if (scenario != "manager") db.Workstreams.Local.Single().AccountableManagerOrganizationUserId = setup.FirstManager.Id;
        if (scenario is "participant" or "removed")
            db.ProjectParticipants.Add(new ProjectParticipant { OrganizationId = org, WorkstreamId = project,
                OrganizationUserId = employee, RemovedAt = scenario == "removed" ? now : null });
        else if (scenario is not ("manager" or "outsider"))
        {
            db.WorkstreamTeamAssignments.Add(new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org,
                WorkstreamId = project, TeamId = team, EndsAt = scenario == "ended-assignment" ? now : null });
            db.TeamMemberships.Add(new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team,
                OrganizationUserId = employee, EndedAt = scenario == "left-team" ? now : null });
            if (scenario == "archived-team") db.OrganizationTeams.Local.Single().ArchivedAt = now;
        }
        db.AddRange(new AgentInstallation { Id = installation,
                BusinessId = (scenario == "wrong-organization" ? Guid.NewGuid() : org).ToString() },
            new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation,
                RequiredCapabilitiesJson = scenario == "no-read-grant" ? "[]" :
                    JsonSerializer.Serialize(new[] { Wire.ProjectPipelineCapabilities.Read }) });
        await db.SaveChangesAsync();
        var service = new PersonalTodoService(db, TimeProvider.System);
        var owner = new PersonalTodoActor(employee, installation);
        var item = await service.AddAsync(org, owner, Add("Track pipeline", "track-pipeline", null) with
            { WorkContext = new(WorkstreamId: project) });
        var task = await db.CoreWorkTasks.SingleAsync(t => t.Id == item.Id);
        var claim = Guid.NewGuid();
        task.Status = WorkTaskStatus.Running;
        task.ClaimEventId = claim;
        task.ClaimExpiresAt = now.AddMinutes(5);
        task.Revision++;
        await db.SaveChangesAsync();

        var dependency = new Wire.PersonalTodoDependency(Wire.ProjectPipelineCapabilities.Changed,
            scenario == "wrong-project" ? Guid.NewGuid() : project, "missing");
        var request = new Wire.DeferPersonalTodoItemRequest(item.Id, claim, task.Revision,
            now.AddHours(1), "Waiting for build setup", null, "watch-pipeline") { Dependency = dependency };
        if (!allowed)
        {
            var caller = scenario == "wrong-installation" ? new PersonalTodoActor(employee, Guid.NewGuid()) : owner;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DeferAsync(org, caller, request));
            Assert.Equal(claim, task.ClaimEventId);
            Assert.Null(task.WaitingDependencyJson);
            return;
        }
        var deferred = await service.DeferAsync(org, owner, request);
        Assert.Equal(dependency, deferred.Wait!.Dependency);
        Assert.Null(task.ClaimEventId);
        Assert.Empty(db.WorkDeliveryPlans);
    }
}
