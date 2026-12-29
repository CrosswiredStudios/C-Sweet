using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Communications;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ProjectHealthTests
{
    [Fact]
    public async Task OwnerReportWakeCoalescesChangedEvidenceThroughOutboxAndInboxThenRefreshesAfterCompletion()
    {
        await using var f = await Fixture.Create();
        var (incident, ticket) = await PrepareOwnerReport(f, deliver: false);
        async Task ChangeEvidence()
        {
            f.Clock.Now += TimeSpan.FromMinutes(16);
            ticket.Revision++; ticket.UpdatedAt = f.Clock.Now;
            await f.Db.SaveChangesAsync(); await f.Service.ReviewDueAsync(default);
        }
        await ChangeEvidence();
        var wake = Assert.Single(f.Db.AgentPlatformEventOutbox.Where(x => x.EventType == ProjectHealthEvents.OwnerReportRequested));
        await ChangeEvidence();
        Assert.Single(f.Db.AgentPlatformEventOutbox.Where(x => x.EventType == ProjectHealthEvents.OwnerReportRequested));
        wake.Status = AgentPlatformEventOutboxStatus.Published;
        var delivery = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(),
            AgentInstallationId = f.Chief.AgentInstallationId!.Value, Name = ProjectHealthEvents.OwnerReportRequested,
            SourceType = "platform-event", SourceId = wake.Id.ToString("D"), Status = AgentWorkStatus.Pending };
        f.Db.Add(delivery); await f.Db.SaveChangesAsync();
        await ChangeEvidence();
        delivery.Status = AgentWorkStatus.Leased; await f.Db.SaveChangesAsync();
        await ChangeEvidence();
        Assert.Single(f.Db.AgentPlatformEventOutbox.Where(x => x.EventType == ProjectHealthEvents.OwnerReportRequested));
        delivery.Status = AgentWorkStatus.Completed; await f.Db.SaveChangesAsync();
        await ChangeEvidence();
        Assert.Equal(2, f.Db.AgentPlatformEventOutbox.Count(x => x.EventType == ProjectHealthEvents.OwnerReportRequested));
        Assert.Equal("Open", incident.Status); // Coalescing never resolves the actual incident.
    }

    [Fact]
    public async Task OlderWordyReportsShowSharedConciseFactsWithoutChangingTheirHistoryOrAuthority()
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        var original = ProjectHealthService.OwnerReport(incident)!;
        var verbose = original with { Summary = "Runtime and permission diagnostics: " + string.Join(' ', Enumerable.Repeat("technical", 100)) };
        incident.OwnerReportJson = JsonSerializer.Serialize(verbose, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await f.Db.SaveChangesAsync();
        var revision = incident.ReportRevision;
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.Contains("accepted brief", attention.OwnerReport);
        Assert.DoesNotContain("permission diagnostics", attention.OwnerReport);
        Assert.Equal(revision, incident.ReportRevision);
        Assert.Equal(verbose.Summary, ProjectHealthService.OwnerReport(incident)!.Summary);
        Assert.Contains(original.Summary, Assert.Single(f.Db.CoreConversationMessages).Content);
        Assert.Equal("Open", incident.Status);
    }

    [Fact]
    public async Task EvidenceOrRetryFreshnessChangesDoNotRepeatTheManagerReport()
    {
        await using var f = await Fixture.Create(); var (incident, ticket) = await PrepareOwnerReport(f);
        var message = Assert.Single(f.Db.CoreConversationMessages);
        var receipts = f.Db.ProjectIncidentDeliveries.Count(x => x.DeliveredAt != null);
        ticket.Revision++; ticket.UpdatedAt = f.Clock.Now.AddSeconds(15);
        incident.Revision++;
        f.Db.ProjectIncidentDeliveries.Add(new() { Id = Guid.NewGuid(), IncidentId = incident.Id, RecipientId = f.Ceo.Id,
            SenderId = f.Chief.Id, Revision = incident.Revision, NextAttemptAt = f.Clock.Now });
        await f.Db.SaveChangesAsync(); await f.Service.DeliverAsync(default);
        Assert.Equal(message.Content, Assert.Single(f.Db.CoreConversationMessages).Content);
        Assert.Single(f.Db.UserNotifications);
        Assert.Equal(receipts + 1, f.Db.ProjectIncidentDeliveries.Count(x => x.DeliveredAt != null));
        Assert.Empty(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var presentation = await f.Service.PresentAsync(incident, default);
        Assert.Contains("Project records have changed", presentation.Summary);
        Assert.Contains("No response to the previous report", presentation.NextStep);
    }

    [Fact]
    public async Task AuthoritativeRecoveryClosesOnlyItsPendingChoicesAndRemovesAttention()
    {
        await using var f = await Fixture.Create(); var (incident, ticket) = await PrepareOwnerReport(f);
        var choice = Assert.Single(f.Db.ExecutiveDecisions);
        var unrelated = new ExecutiveDecision { Id = Guid.NewGuid(), OrganizationId = f.Org, ConversationId = choice.ConversationId,
            RequestingInstallationId = choice.RequestingInstallationId, Prompt = "Unrelated question", OptionsJson = "[]", IdempotencyKey = "unrelated" };
        f.Db.ExecutiveDecisions.Add(unrelated);
        ticket.Status = WorkTaskStatus.Completed;
        await f.Db.SaveChangesAsync(); await f.Review(); await f.Service.DeliverAsync(default);
        Assert.Equal("Resolved", incident.Status);
        Assert.Equal(ExecutiveDecisionStatus.Cancelled, choice.Status);
        Assert.Equal(ExecutiveDecisionStatus.Pending, unrelated.Status);
        Assert.Empty(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.Contains(f.Db.ApplicationRealtimeOutbox, x => x.EventType == CSweet.Contracts.Communications.CommunicationEvents.DecisionUpdated);
        Assert.Equal(2, f.Db.CoreConversationMessages.Count());
    }

    [Fact]
    public async Task DiscoveryClosesLegacyResolvedQuestionsOnceWithoutDeletingMessages()
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        var choice = Assert.Single(f.Db.ExecutiveDecisions);
        incident.Status = "Resolved"; await f.Db.SaveChangesAsync();
        await f.Service.ReviewDueAsync(default);
        Assert.Equal(ExecutiveDecisionStatus.Cancelled, choice.Status);
        var events = f.Db.ApplicationRealtimeOutbox.Count();
        await f.Service.ReviewDueAsync(default);
        Assert.Equal(events, f.Db.ApplicationRealtimeOutbox.Count());
        Assert.Single(f.Db.CoreConversationMessages);
    }

    [Fact]
    public async Task InvalidOwnerReportsDoNotLeaveAReceiptOrPartiallyReplaceFindings()
    {
        await using var f = await Fixture.Create(); await f.FailTicket(); var incident = Assert.Single(f.Db.ProjectIncidents);
        var facts = incident.Facts;
        var invalid = new IncidentOwnerReport("Invalid", "Summary", "Recovery", "Next", [], "missing", new string('A', 64));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.ReportAsync(f.Org, f.Producer.Id,
            new(incident.Id, incident.Revision, "invalid-owner", "Should not replace facts", "Cause", "Missing", "Action") { OwnerReport = invalid }, default));
        await f.Db.SaveChangesAsync();
        Assert.Empty(f.Db.ProjectIncidentReceipts); Assert.Equal(facts, incident.Facts); Assert.Null(incident.OwnerReportJson);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P3_audio_choice_belongs_only_to_the_release_prerequisite(bool unrelated)
    {
        await using var f = await Fixture.Create();
        var completed = f.Ticket(WorkTaskStatus.Completed);
        completed.Identifier = "BRICK-11";
        completed.Title = "Verify keyboard movement";
        var release = f.Ticket(unrelated ? WorkTaskStatus.Ready : WorkTaskStatus.Failed);
        release.Identifier = "BRICK-20";
        release.Title = "Resolve sound coverage before release";
        release.BlockReason = unrelated ? null : "An owner must authorize the additional sound budget.";
        if (!unrelated)
        {
            release.WaitingOnOrganizationUserId = f.Ceo.Id;
            release.WaitingReason = "Confirm the sound budget for BRICK-20.";
        }
        f.Db.AddRange(completed, release);
        var affected = release;
        if (unrelated)
        {
            var personal = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.Org, Kind = WorkBoardKind.Personal,
                OwnerOrganizationUserId = f.Producer.Id, Name = "Personal" };
            affected = f.Ticket(WorkTaskStatus.Failed);
            affected.BoardId = personal.Id;
            affected.AssignedEmployeeId = f.Producer.Id;
            affected.Title = "Check the QA receipt for BRICK-11";
            affected.BlockReason = "Could not locate the original QA receipt.";
            affected.PersonalWorkContextJson = JsonSerializer.Serialize(new { workstreamId = f.Project.Id });
            f.Db.AddRange(personal, affected);
        }
        await f.Db.SaveChangesAsync();
        await f.Review();
        var (incident, _) = await PrepareOwnerReport(f, source: affected);
        Assert.Equal($"ticket:{affected.Id:N}", incident.Fingerprint);
        if (unrelated)
        {
            Assert.Empty(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
            Assert.Empty(f.Db.ExecutiveDecisions);
            Assert.Empty(f.Db.UserNotifications);
            Assert.Equal("Open", incident.Status);
            Assert.Equal(WorkTaskStatus.Failed, affected.Status);
            Assert.Equal(WorkTaskStatus.Completed, completed.Status);
            return;
        }
        var card = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.Equal(incident.Id, card.ResolutionDecision!.IncidentId);
        Assert.Contains("sound budget", card.OwnerReport);
        Assert.Equal(WorkTaskStatus.Completed, (await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == completed.Id)).Status);
        Assert.Empty(f.Db.ChatTurns);
    }

    private static async Task<(ProjectIncident Incident, WorkTask Ticket)> PrepareOwnerReport(Fixture f, bool deliver = true,
        Func<ProjectIncident, Task>? bindSource = null, WorkTask? source = null)
    {
        var ticket = source ?? f.Ticket(WorkTaskStatus.Failed);
        if (source is null)
        {
            f.Db.Add(ticket);
            ticket.Title = "Reconcile scope, technical backlog and delivery staffing";
            ticket.BlockReason = "Incorporate recorded authority direction in an updated accepted brief before committing scope.";
        }
        await f.Db.SaveChangesAsync();
        if (source is null) await f.Review();
        var incident = Assert.Single(f.Db.ProjectIncidents);
        foreach (var actor in new[] { f.Producer.Id, f.Director.Id })
            await f.Service.ForwardAsync(f.Org, actor, new(incident.Id, incident.Revision, $"forward:{actor}", "Management review"), default);
        f.Chief.AgentInstallation = new() { Id = f.Chief.AgentInstallationId!.Value, BusinessId = f.Org.ToString(),
            Grant = new() { Id = Guid.NewGuid(), AgentInstallationId = f.Chief.AgentInstallationId.Value,
                RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectHealthCapabilities.Presentation, ProjectHealthCapabilities.Resolution }),
                EventSubscriptionsJson = JsonSerializer.Serialize(new[] { ProjectHealthEvents.OwnerReportRequested }) } };
        f.Db.Add(f.Chief.AgentInstallation);
        await f.Db.SaveChangesAsync();
        if (bindSource is not null) await bindSource(incident);
        var state = await f.Service.CurrentIncidentStateAsync(incident, default);
        var report = new IncidentOwnerReport("Prism Break: scope reconciliation is blocked",
            "The scope reconciliation task remains blocked. Recorded authority direction must be incorporated into the accepted brief. Remaining logistics facts must be collected while unaffected work continues.",
            "No completed recovery is recorded.", "Coordinate a brief revision with the accountable Producer.",
            [new("reconcile", "Reconcile the accepted brief", "Coordinate the accepted direction with the Producer.", "Coordinate the accepted brief revision with the accountable Producer, preserving approvals."),
             new("evidence", "Collect missing logistics facts", "Identify the remaining contractor and playtest facts.", "Identify and request the missing logistics facts.")], "reconcile", state.Hash)
            { RequiresOwnerInput = true, OwnerInputReason = "Confirm the contractor budget before committing delivery scope." };
        if (source is not null)
            report = new IncidentOwnerReport("Sound scope for release",
                "The sound budget for BRICK-20 needs approval before the team can commit to additional sound effects.",
                "The existing sound effects remain available.", "Confirm the budget for additional sound effects.",
                [new("retain", "Keep existing sounds", "Use the current budget.", "Keep the sound scope unchanged."),
                 new("expand", "Add new sounds", "Authorize the cost.", "Authorize the additional sound budget.")],
                "retain", state.Hash) { RequiresOwnerInput = true, OwnerInputReason = "Confirm the sound budget for BRICK-20." };
        report = report with { DecisionTarget = state.DecisionTarget };
        await f.Service.ReportAsync(f.Org, f.Chief.Id, new(incident.Id, incident.Revision, "owner-report", incident.Facts,
            "Recorded scope reconciliation blocker", "Remaining logistics facts", report.NextStep) { OwnerReport = report }, default);
        if (deliver) await f.Service.DeliverAsync(default);
        return (incident, ticket);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approved_board_collaboration_correction_binds_only_one_exact_owning_commitment(bool ambiguous)
    {
        await using var f = await Fixture.Create();
        var sessionId = Guid.NewGuid();
        var personal = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = f.Org, Kind = WorkBoardKind.Personal,
            OwnerOrganizationUserId = f.Producer.Id, Key = "producer" };
        var commitment = Commitment(f.Project.Id);
        var (incident, _) = await PrepareOwnerReport(f, bindSource: async incident =>
        {
            incident.AffectedWorkItemId = null;
            incident.Fingerprint = $"coordination:{sessionId:N}";
            f.Db.AddRange(personal, commitment, Commitment(Guid.NewGuid()));
            if (ambiguous) f.Db.Add(Commitment(f.Project.Id));
            f.Db.Add(new CSweet.Domain.Communications.AgentCoordinationSession { Id = sessionId, OrganizationId = f.Org, WorkstreamId = f.Project.Id,
                SourceKind = "Board", SourceBoardId = f.Board.Id, InitiatorOrganizationUserId = f.Producer.Id,
                InitiatorInstallationId = f.Producer.AgentInstallationId!.Value, TargetOrganizationUserId = f.Director.Id,
                Status = AgentCoordinationStatus.Blocked, Subject = "Review scope", ConversationId = Guid.NewGuid(),
                Turns = [new() { Id = Guid.NewGuid(), Ordinal = 0, SpeakerOrganizationUserId = f.Producer.Id,
                    ArtifactKey = "approved-source", Disposition = "Continue", Content = "Review the accepted plan." }] });
            await f.Db.SaveChangesAsync();
        });
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var decision = attention.ResolutionDecision!;
        var service = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        const string approvedDirection = "Use code-made visuals for the bricks and paddle. Keep the existing quality bar.";
        var answer = await service.AnswerAsync(f.Org, attention.ReportConversationId!.Value, decision.Id, f.Ceo.Id,
            new(null, approvedDirection, "approve-source-correction"));
        Assert.True(answer.Succeeded, answer.Message);
        var resolution = await f.Service.ReadResolutionAsync(f.Org, f.Chief.Id, new(decision.Id, answer.Turn!.Id), default);
        Assert.Equal(approvedDirection, resolution.IntendedOutcome);
        Assert.Equal(ambiguous ? null : commitment.Id, resolution.Incident.AffectedWorkItemId);
        Assert.Null(incident.AffectedWorkItemId);
        Assert.Equal("Open", incident.Status);

        WorkTask Commitment(Guid project) => new() { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = personal.Id,
            AssignedEmployeeId = f.Producer.Id, AssignedAgentInstallationId = f.Producer.AgentInstallationId,
            Title = "Apply approved scope", Status = WorkTaskStatus.Blocked, BlockReason = "Accepted direction required",
            PersonalWorkContextJson = JsonSerializer.Serialize(new { workstreamId = project, boardId = f.Board.Id,
                sourceFingerprint = "approved-source" }) };
    }

    [Fact]
    public async Task ManagerReportAppearsOnlyWhenItsResponseChoicesHaveBeenDelivered()
    {
        await using var f = await Fixture.Create(); await PrepareOwnerReport(f, deliver: false);
        Assert.Empty(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.Empty(f.Db.CoreConversationMessages);
        await f.Service.DeliverAsync(default);
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.False(attention.ReportDeliveryPending); Assert.NotNull(attention.ResolutionDecision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerReportAndChoicesShareOneAttentionItemAndAnswerStartsOneTurn(bool custom)
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        Assert.Equal(f.Chief.Id, attention.ReporterOrganizationUserId);
        Assert.Contains("Remaining logistics facts", attention.OwnerReport);
        var reportMessage = Assert.Single(f.Db.CoreConversationMessages);
        Assert.Contains(attention.OwnerReport!.Split('\n')[0], reportMessage.Content);
        var service = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        Assert.Empty(await service.ListPendingForUserAsync(f.Org, f.Ceo.Id));
        var choice = attention.ResolutionDecision!;
        Assert.Equal(incident.Id, choice.IncidentId);
        var request = new AnswerExecutiveDecisionRequest(custom ? null : "reconcile", custom ? "Ask me for the contractor's identity first" : null, "answer-key");
        var answer = await service.AnswerAsync(f.Org, attention.ReportConversationId!.Value, choice.Id, f.Ceo.Id, request);
        var replay = await service.AnswerAsync(f.Org, attention.ReportConversationId.Value, choice.Id, f.Ceo.Id, request);
        Assert.True(answer.Succeeded, answer.Message); Assert.Equal(answer.Turn!.Id, replay.Turn!.Id); Assert.Single(f.Db.ChatTurns);
        Assert.Equal("Open", incident.Status); Assert.Empty(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var resolved = await f.Service.ReadResolutionAsync(f.Org, f.Chief.Id, new(choice.Id, answer.Turn.Id), default);
        Assert.Equal(custom ? request.SomethingElse : ProjectHealthService.OwnerReport(incident)!.Options[0].IntendedOutcome, resolved.IntendedOutcome);
        Assert.False(resolved.AlreadyHandled);
    }

    [Theory]
    [InlineData("work-changed")]
    [InlineData("resolved")]
    [InlineData("reporter-deactivated")]
    [InlineData("hierarchy-changed")]
    public async Task StaleOrUnauthorizedIncidentChoicesCannotStartRecovery(string change)
    {
        await using var f = await Fixture.Create(); var (incident, ticket) = await PrepareOwnerReport(f);
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        switch (change)
        {
            case "work-changed": ticket.Revision++; ticket.BlockReason = "Different blocker"; break;
            case "resolved": incident.Status = "Resolved"; break;
            case "reporter-deactivated": f.Chief.IsActive = false; break;
            case "hierarchy-changed": f.Director.ReportsToOrganizationUserId = f.Ceo.Id; break;
        }
        await f.Db.SaveChangesAsync();
        var service = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        var response = await service.AnswerAsync(f.Org, attention.ReportConversationId!.Value, attention.ResolutionDecision!.Id, f.Ceo.Id, new("reconcile", null, "answer"));
        Assert.False(response.Succeeded); Assert.Empty(f.Db.ChatTurns);
        // AnswerAsync already cancels requests from inactive employees before checking the
        // incident binding. Other freshness/authority failures preserve the pending record.
        Assert.Equal(change == "reporter-deactivated" ? "Cancelled" : "Pending", f.Db.ExecutiveDecisions.Single().Status.ToString());
    }

    [Fact]
    public async Task ReportPresentationUpdatesDoNotChangeRoutingOrDeadlineAndReplaySafely()
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        var recipient = incident.CurrentRecipientId; var deadline = incident.EscalateAt;
        var request = new UpdateManagementIncidentPresentation(incident.Id, incident.Revision, "presentation-update",
            ProjectHealthService.OwnerReport(incident)! with { Recovery = "The accepted brief has not yet been updated." });
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, request, default);
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, request, default);
        Assert.Equal(recipient, incident.CurrentRecipientId); Assert.Equal(deadline, incident.EscalateAt); Assert.Equal("Open", incident.Status);
        Assert.Equal(2, incident.ReportRevision);
        await f.Service.DeliverAsync(default);
        // Recovery prose alone cannot invent changed execution or another owner alert.
        Assert.Single(f.Db.CoreConversationMessages);
        Assert.Single(f.Db.ExecutiveDecisions.Where(x => x.Status == ExecutiveDecisionStatus.Pending));
        Assert.Single(f.Db.ExecutiveDecisions.Where(x => x.Status == ExecutiveDecisionStatus.Superseded));
    }

    [Fact]
    public async Task UnrelatedProjectHistoryCannotCreateOrInvalidateAnOwnerChoice()
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        foreach (var summary in new[] { "Audio contractor identity is missing; prototype can proceed.", "Playtest budget is missing; content can proceed." })
            f.Db.WorkstreamDecisions.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project.Id,
                TypeKey = "planning", Summary = summary, Status = "Decided", Rationale = summary, CreatedAt = f.Clock.Now, UpdatedAt = f.Clock.Now });
        await f.Db.SaveChangesAsync();
        var diagnostics = await f.Service.ReadDiagnosticsAsync(f.Org, f.Chief.Id, new(incident.Id), default);
        Assert.DoesNotContain(diagnostics.CurrentState!.Facts, x => x.Kind == "CurrentProjectDecision");
        Assert.Equal(ProjectHealthService.OwnerReport(incident)!.SourceHash, diagnostics.CurrentState.Hash);
        Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
    }

    [Fact]
    public async Task RecoveryOutcomeConsumesOneDecisionAndReplaysItsOwnSavedResult()
    {
        await using var f = await Fixture.Create(); var (incident, _) = await PrepareOwnerReport(f);
        var attention = Assert.Single(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default));
        var service = new ExecutiveDecisionService(f.Db, new ChatTurnService(f.Db));
        var answered = await service.AnswerAsync(f.Org, attention.ReportConversationId!.Value, attention.ResolutionDecision!.Id, f.Ceo.Id,
            new("evidence", null, "answer"));
        Assert.True(answered.Succeeded, answered.Message);
        var request = new UpdateManagementIncidentPresentation(incident.Id, incident.Revision,
            $"resolution-result:{attention.ResolutionDecision.Id:N}", ResolutionDecisionId: attention.ResolutionDecision.Id,
            ResolutionOutcome: "Please provide the contractor identity and playtest recruitment budget.");
        await f.Service.UpdatePresentationAsync(f.Org, f.Chief.Id, request, default);
        await f.Service.DeliverAsync(default);
        Assert.DoesNotContain(await f.Service.ReadAttentionAsync(f.Org, f.Ceo.Id, default), x => x.HasUserAction);
        Assert.Equal(ExecutiveDecisionStatus.Answered, Assert.Single(f.Db.ExecutiveDecisions).Status);
        var original = await f.Service.ReadResolutionAsync(f.Org, f.Chief.Id, new(attention.ResolutionDecision.Id, answered.Turn!.Id), default);
        Assert.True(original.AlreadyHandled); Assert.Equal(request.ResolutionOutcome, original.RecordedOutcome);
        Assert.Single(f.Db.ChatTurns);
    }
}
