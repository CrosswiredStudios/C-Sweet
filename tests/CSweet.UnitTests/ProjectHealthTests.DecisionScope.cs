using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class ProjectHealthTests
{
    [Fact]
    public async Task A_resumed_collaboration_drains_old_hints_and_a_new_blocker_wakes_the_manager_once()
    {
        await using var f = await Fixture.Create();
        var session = new Domain.Communications.AgentCoordinationSession
        {
            Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project.Id,
            InitiatorOrganizationUserId = f.Producer.Id, TargetOrganizationUserId = f.Director.Id,
            Status = Domain.Communications.AgentCoordinationStatus.Failed,
            UpdatedAt = f.Clock.Now, FinalSummary = "The work deadline elapsed."
        };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.Org, Kind = WorkBoardKind.Personal,
            OwnerOrganizationUserId = f.Producer.Id, Key = "reminders" };
        var card = f.Ticket(WorkTaskStatus.Blocked);
        card.BoardId = board.Id;
        card.AssignedEmployeeId = f.Producer.Id;
        card.CorrelationId = TrackedCollaboration.Correlation(session.Id);
        card.BlockReason = session.FinalSummary;
        card.PersonalWorkContextJson = JsonSerializer.Serialize(new { workstreamId = f.Project.Id, coordinationSessionId = session.Id });
        f.Db.AddRange(session, board, card);
        await f.Review();
        var incident = await f.Db.ProjectIncidents.SingleAsync(i => i.AffectedWorkItemId == card.Id);
        var current = await f.Service.CurrentIncidentStateAsync(incident, default);
        Assert.Contains(current.Facts, fact => fact.Kind == "StoppedCollaboration");
        var report = new IncidentOwnerReport("Planning is waiting", "The assigned specialist hasn't replied.",
            "The original request is retained.", "Check for a new reply.", [], "", current.Hash) { RequiresOwnerInput = false };
        await f.Service.ReportAsync(f.Org, f.Producer.Id, new(incident.Id, incident.Revision, "report",
            "Waiting", "Interrupted turn", "No reply", "Check for a response")
            { Disposition = IncidentDispositions.Escalate, OwnerReport = report }, default);
        var revision = incident.Revision;
        var wakes = f.Db.AgentPlatformEventOutbox.Where(e => e.EventType == ProjectHealthEvents.ReviewDue &&
            e.IdempotencyKey.StartsWith($"project-health:{incident.Id:N}:"));
        Assert.Single(wakes);
        f.Clock.Now += TimeSpan.FromMinutes(20);
        await f.Review();
        session.Status = Domain.Communications.AgentCoordinationStatus.Active;
        session.UpdatedAt = f.Clock.Now;
        session.FinalSummary = null;
        await f.Review();
        Assert.Equal(revision, incident.Revision);
        Assert.Single(wakes);
        Assert.NotNull(Assert.Single((await f.Service.ReadIncidentsAsync(f.Org, f.Producer.Id,
            new(IncidentId: incident.Id), default)).Incidents).ReviewAt);

        card.BlockReason = "A required document is now missing.";
        card.UpdatedAt = f.Clock.Now;
        card.Revision++;
        await f.Review();
        await f.Review();
        Assert.Equal(revision + 1, incident.Revision);
        Assert.Equal(2, wakes.Count());
        Assert.Null(Assert.Single((await f.Service.ReadIncidentsAsync(f.Org, f.Producer.Id,
            new(IncidentId: incident.Id), default)).Incidents).ReviewAt);
        Assert.Equal(WorkTaskStatus.Blocked, card.Status);
        Assert.Empty(f.Db.ExecutiveDecisions);
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("missing")]
    [InlineData("separate")]
    [InlineData("wrong-board")]
    [InlineData("not-completed")]
    [InlineData("claimed")]
    public async Task P3_retire_only_proven_completion_tracking(string kind)
    {
        await using var f = await Fixture.Create();
        var original = f.Ticket(kind == "not-completed" ? WorkTaskStatus.Cancelled : WorkTaskStatus.Completed);
        original.Identifier = "BRICK-17";
        var personal = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.Org, Kind = WorkBoardKind.Personal,
            OwnerOrganizationUserId = f.Producer.Id, Key = "reminders" };
        personal.Columns.Add(new() { Id = Guid.NewGuid(), BoardId = personal.Id, Category = WorkBoardColumnCategory.Done });
        var reminder = f.Ticket(WorkTaskStatus.Failed);
        reminder.BoardId = personal.Id;
        reminder.AssignedEmployeeId = f.Producer.Id;
        reminder.Title = "Verify cleanup evidence for BRICK-17";
        if (kind == "claimed") reminder.ClaimEventId = Guid.NewGuid();
        reminder.PersonalWorkContextJson = JsonSerializer.Serialize(new Wire.PersonalTodoWorkContext(
            WorkstreamId: f.Project.Id, BoardId: kind == "wrong-board" ? Guid.NewGuid() : f.Board.Id,
            WorkItemId: kind == "missing" ? null : original.Id)
            { Purpose = kind == "separate" ? null : ManagerIncidentCoordinator.TrackCompletionPurpose }, JsonSerializerOptions.Web);
        f.Db.AddRange(original, personal, reminder);
        await f.Db.SaveChangesAsync();
        var originalRevision = original.Revision;
        var revision = reminder.Revision;
        for (var pass = 0; pass < 2; pass++)
        {
            f.Db.ChangeTracker.Clear();
            await new WorkItemMutationEngine(f.Db, f.Clock).RetireCompletionTrackersAsync(f.Clock.Now, default);
            var observed = await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == reminder.Id);
            Assert.Equal(kind == "linked" ? WorkTaskStatus.Completed : WorkTaskStatus.Failed, observed.Status);
            Assert.Equal(revision + (kind == "linked" ? 1 : 0), observed.Revision);
            if (kind == "linked") Assert.Contains(original.Id.ToString("D"), observed.ResultSummary);
            Assert.Equal(originalRevision, (await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == original.Id)).Revision);
        }
    }

    [Fact]
    public async Task P3_two_questions_withdraw_only_the_changed_prerequisite()
    {
        await using var f = await Fixture.Create();
        var (first, source) = await PrepareOwnerReport(f);
        var second = f.Ticket(WorkTaskStatus.Failed);
        second.Title = "Playtest consent";
        second.BlockReason = "Only the owner can choose whether to schedule the playtest.";
        f.Db.Add(second);
        await f.Db.SaveChangesAsync();
        await f.Review();
        var incident = await f.Db.ProjectIncidents.SingleAsync(i => i.AffectedWorkItemId == second.Id);
        foreach (var manager in new[] { f.Producer.Id, f.Director.Id })
            await f.Service.ForwardAsync(f.Org, manager, new(incident.Id, incident.Revision, $"forward:{manager}", "Review scheduling"), default);
        var state = await f.Service.CurrentIncidentStateAsync(incident, default);
        var report = new IncidentOwnerReport("Schedule the playtest", "The team needs a scheduling decision.",
            "No session has been booked.", "Choose whether to schedule a session.",
            [new("book", "Book", "Book the session.", "Request a booking."), new("wait", "Wait", "Defer the test.", "Wait for approval.")],
            "wait", state.Hash) { DecisionTarget = state.DecisionTarget, RequiresOwnerInput = true, OwnerInputReason = second.BlockReason };
        await f.Service.ReportAsync(f.Org, f.Chief.Id, new(incident.Id, incident.Revision, "request", "Open scheduling",
            "Approval required", "Session date", "Choose a date") { OwnerReport = report }, default);
        await f.Service.DeliverAsync(default);
        var cards = await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default);
        Assert.Equal(2, cards.Count(x => x.HasPendingDecision));
        var other = cards.Single(x => x.Id == incident.Id).ResolutionDecision!.Id;
        source.Status = WorkTaskStatus.Completed;
        await f.Db.SaveChangesAsync();
        await f.Review();
        await f.Service.DeliverAsync(default);
        Assert.Equal(other, Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default), x => x.HasPendingDecision).ResolutionDecision!.Id);
        Assert.Equal(other, Assert.Single(f.Db.ExecutiveDecisions.Where(x => x.Status == ExecutiveDecisionStatus.Pending)).Id);
        Assert.Equal("Resolved", first.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P3_stale_authority_or_source_cannot_apply_an_answer(bool revoke)
    {
        await using var f = await Fixture.Create();
        var (incident, ticket) = await PrepareOwnerReport(f);
        var card = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var decisions = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        var choice = card.ResolutionDecision!.Id;
        var response = await decisions.AnswerAsync(f.Org, card.ReportConversationId!.Value, choice, f.Ceo.Id,
            new("reconcile", null, "accepted-choice"));
        Assert.True(response.Succeeded, response.Message);
        if (revoke) f.Chief.AgentInstallation!.Grant!.RequiredCapabilitiesJson = "[]";
        else ticket.Revision++;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReadResolutionAsync(f.Org, f.Chief.Id, new(choice, response.Turn!.Id), default));
        await Assert.ThrowsAsync<ProjectHealthStateException>(() => f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id,
            new(incident.Id, incident.Revision, "late-result", ResolutionDecisionId: choice, ResolutionOutcome: "Changed"), default));
        Assert.Null(incident.ResolutionOutcome);
        Assert.Equal(ExecutiveDecisionStatus.Answered, Assert.Single(f.Db.ExecutiveDecisions).Status);
        Assert.Single(f.Db.ChatTurns);
    }

    [Fact]
    public async Task P3_answer_survives_delayed_reporting_and_only_its_current_commitment_can_continue()
    {
        await using var f = await Fixture.Create();
        var (incident, ticket) = await PrepareOwnerReport(f);
        var original = ProjectHealthService.OwnerReport(incident)!;
        var card = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var decisions = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        var choice = card.ResolutionDecision!.Id;
        var answer = await decisions.AnswerAsync(f.Org, card.ReportConversationId!.Value, choice, f.Ceo.Id,
            new("reconcile", null, "accepted-choice"));
        Assert.True(answer.Succeeded, answer.Message);
        Task<ManagementIncident> LateReport() => f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id,
            new(incident.Id, incident.Revision, "late-report", original with { Recovery = "Another status update." }), default);
        await Assert.ThrowsAsync<ProjectHealthStateException>(LateReport);
        var resolution = await f.Service.ReadResolutionAsync(f.Org, f.Chief.Id, new(choice, answer.Turn!.Id), default);
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.Org, Kind = WorkBoardKind.Personal,
            OwnerOrganizationUserId = f.Chief.Id, Key = "recovery" };
        var commitment = f.Ticket(WorkTaskStatus.Running);
        commitment.BoardId = board.Id;
        commitment.AssignedEmployeeId = f.Chief.Id;
        commitment.SourceConversationId = resolution.ConversationId;
        commitment.SourceMessageId = resolution.SourceMessageId;
        commitment.CorrelationId = $"{ManagerIncidentCoordinator.PersonalCommitmentPrefix}{choice:N}:{resolution.TurnId:N}";
        commitment.PersonalWorkContextJson = JsonSerializer.Serialize(new Wire.PersonalTodoWorkContext(
            WorkstreamId: f.Project.Id, WorkItemId: ticket.Id), JsonSerializerOptions.Web);
        f.Db.AddRange(board, commitment);
        await f.Db.SaveChangesAsync();
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, new(incident.Id, incident.Revision,
            $"resolution-result:{choice:N}", ResolutionDecisionId: choice, ResolutionOutcome: "Scheduled follow-up."), default);
        await Assert.ThrowsAsync<ProjectHealthStateException>(LateReport);
        UpdateManagementIncidentPresentation FollowUp(long revision) => new(incident.Id, incident.Revision,
            $"resolution-followup:{choice:N}:{commitment.Id:N}:{revision}",
            ResolutionDecisionId: choice, ResolutionOutcome: "The review is underway.");
        await Assert.ThrowsAsync<ProjectHealthStateException>(() => f.Service.UpdatePresentationAsync(f.Org,
            f.Chief.Id, FollowUp(commitment.Revision + 1), default));
        var request = FollowUp(commitment.Revision);
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, request, default);
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, request, default);
        await f.Service.DeliverAsync(default);
        Assert.Equal(request.ResolutionOutcome, incident.ResolutionOutcome);
        Assert.Equal("Scheduled follow-up.", (await f.Service.ReadResolutionAsync(f.Org, f.Chief.Id,
            new(choice, answer.Turn.Id), default)).RecordedOutcome);
        Assert.Single(f.Db.ChatTurns);
        Assert.Equal(ExecutiveDecisionStatus.Answered, Assert.Single(f.Db.ExecutiveDecisions).Status);
        Assert.DoesNotContain(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default), x => x.HasUserAction);
        ticket.Revision++;
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReadResolutionAsync(f.Org,
            f.Chief.Id, new(choice, answer.Turn.Id), default));
    }
}
