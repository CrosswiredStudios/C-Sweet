extern alias Director;
extern alias Producer;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Marcus = Director::CSweet.Agent.Director.VideoGame.VideoGameDirectorAgent;
using Gabriel = Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class ProjectHealthReviewJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Assessed_reminders_drain_retained_reviews_without_inference_or_another_wake(bool director, bool personal)
    {
        await using var studio = new FreshTeamSprintPlatform();
        await studio.OpenAsync("Stackfall");
        var actor = director ? await studio.AddProjectDirectorAsync() : studio.Gabriel;
        var db = studio.Db;
        var org = studio.Organization;
        var employee = actor.OrganizationUserId;
        var grant = await db.AgentInstallationGrants.SingleAsync(g => g.AgentInstallationId == actor.AgentInstallationId);
        grant.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectHealthCapabilities.Incidents,
            ProjectHealthCapabilities.Diagnostics, ProjectHealthCapabilities.Presentation, ProjectHealthCapabilities.Report });
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, OwnerOrganizationUserId = employee,
            Kind = WorkBoardKind.Personal, Key = "brief" };
        db.Add(board);
        var ticket = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Identifier = "TASK-1",
            Title = "Agree the production brief with the Producer", AssignedEmployeeId = employee,
            BoardId = personal ? board.Id : studio.Board, Status = WorkTaskStatus.Blocked,
            BlockReason = "The collaboration failed after the work deadline elapsed.", UpdatedAt = DateTimeOffset.UtcNow,
            PersonalWorkContextJson = personal ? JsonSerializer.Serialize(new { workstreamId = studio.Project,
                coordinationSessionId = Guid.NewGuid(), purpose = "collaboration-tracking" }) : null };
        db.Add(ticket);
        var backlog = personal ? 32 : 1;
        var incident = new ProjectIncident { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = studio.Project,
            Revision = backlog + 1,
            AffectedWorkItemId = ticket.Id, ProducerEmployeeId = employee, CurrentRecipientId = employee,
            Fingerprint = $"ticket:{ticket.Id:N}", Reason = "Ticket failed", Facts = ticket.BlockReason,
            EscalateAt = DateTimeOffset.UtcNow.AddMinutes(15), DetectedAt = DateTimeOffset.UtcNow };
        db.Add(incident);
        await db.SaveChangesAsync();
        var first = new ProjectHealthHint(studio.Project, incident.Id, incident.Revision);
        var firstId = Guid.NewGuid();
        var provider = Guid.NewGuid();
        var reports = new List<ReportManagementIncident>();
        int calls = 0, diagnostics = 0;
        async Task Deliver(ProjectHealthHint hint, Guid eventId)
        {
            db.ChangeTracker.Clear();
            var service = new ProjectHealthService(db, new(db, TimeProvider.System), TimeProvider.System);
            var runtime = new AgentTestRuntime();
            studio.Connect(runtime, actor);
            runtime.RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (r, ct) => service.ReadIncidentsAsync(org, employee, r, ct));
            runtime.RegisterCapability<ReadProjectDiagnostics, ProjectDiagnosticsPage>(ProjectHealthCapabilities.Diagnostics,
                (r, ct) => { diagnostics++; return service.ReadDiagnosticsAsync(org, employee, r, ct); });
            runtime.RegisterCapability<ReportManagementIncident, ManagementIncident>(ProjectHealthCapabilities.Report,
                async (r, ct) =>
                {
                    var saved = await service.ReportAsync(org, employee, r, ct);
                    reports.Add(r);
                    return saved;
                });
            runtime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (r, ct) =>
            {
                calls++;
                var text = JsonSerializer.Serialize(new IncidentOwnerReport("Production brief pending",
                    "The brief is waiting for the collaboration to resume.", "No retry is running.",
                    "I will check for recovery.", [], "", "") { RequiresOwnerInput = false }, JsonSerializerOptions.Web);
                return Task.FromResult(JsonSerializer.SerializeToElement(new { text }));
            });
            var host = new AgentTestHost(director ? new Marcus() : new Gabriel(), runtime,
                new(employee.ToString(), actor.DisplayName, null, actor.Role, null, [], null, null, null),
                org.ToString(), actor.AgentInstallationId.ToString());
            var cfg = await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update, new UpdateAgentConfigurationRequest(
                new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(provider),
                    ["llmModel"] = JsonSerializer.SerializeToElement("fixture") }));
            Assert.True(cfg.Succeeded, cfg.Error);
            var result = await host.DeliverEventAsync(ProjectHealthEvents.ReviewDue, hint, eventId);
            Assert.True(result.Succeeded, result.Error);
        }
        var wakes = db.AgentPlatformEventOutbox.Where(e => e.EventType == ProjectHealthEvents.ReviewDue &&
            e.TargetInstallationId == actor.AgentInstallationId);
        await Deliver(first,firstId);
        var report = Assert.Single(reports);
        Assert.Equal(IncidentDispositions.Escalate, report.Disposition);
        Assert.False(report.OwnerReport!.RequiresOwnerInput);
        Assert.Equal(1, calls);
        var before = diagnostics;
        Assert.True(before > 0);
        var saved = await db.ProjectIncidents.SingleAsync();
        Assert.Equal("Open", saved.Status);
        Assert.Equal(personal, saved.ReviewAt is null);
        Assert.Equal(personal, saved.EscalateAt is null);
        var revision = saved.Revision;
        var health = new ProjectHealthService(db, new(db, TimeProvider.System), TimeProvider.System);
        Assert.Empty((await health.ReadIncidentsAsync(org, employee, new(), default)).Incidents);
        var scoped = await health.ReadIncidentsAsync(org, employee, new(WorkstreamId: studio.Project), default);
        Assert.NotNull(Assert.Single(scoped.Incidents).ReviewAt);

        // Older Headquarters enqueued distinct revisions of one incident.
        // Claim and acknowledge each retained delivery through the real inbox.
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var worker = new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = actor.AgentInstallationId, OrganizationId = org.ToString() };
        db.Add(new AgentRuntimeInstance { Id = worker.RuntimeInstanceId, AgentInstallationId = worker.AgentInstallationId,
            TickId = worker.TickId, QueuedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var queued = new HashSet<Guid>();
        for (var i = 1; i <= backlog; i++)
        {
            var hint = new ProjectHealthHint(studio.Project, incident.Id, i);
            queued.Add((await inbox.EnqueueAsync(worker.OrganizationId, worker.AgentInstallationId,
                CSweet.Domain.Setup.AgentWorkKind.Event, ProjectHealthEvents.ReviewDue,
                JsonSerializer.SerializeToElement(hint, JsonSerializerOptions.Web), $"legacy-review:{i}",
                DateTimeOffset.UtcNow.AddHours(1), sourceType: "platform-event", sourceId: Guid.NewGuid().ToString())).Id);
        }
        Assert.Equal(backlog, queued.Count);
        db.ChangeTracker.Clear();
        foreach (var _ in queued)
        {
            var lease = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(worker, default));
            Assert.Contains(lease.WorkId, queued);
            await Deliver(lease.Payload.Deserialize<ProjectHealthHint>(JsonSerializerOptions.Web)!, lease.EventId!.Value);
            await inbox.CompleteAsync(worker, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        }
        await Deliver(first, firstId);
        Assert.Equal(queued.Count, await db.AgentWorkItems.CountAsync(w => queued.Contains(w.Id) &&
            w.Status == AgentWorkStatus.Completed && w.AttemptCount == 1));
        Assert.Single(reports);
        Assert.Equal(1, calls);
        Assert.Equal(before, diagnostics);
        Assert.Equal(revision, (await db.ProjectIncidents.SingleAsync()).Revision);
        Assert.Empty(await wakes.ToListAsync());
        Assert.Empty(await db.ExecutiveDecisions.ToListAsync());
    }
}
