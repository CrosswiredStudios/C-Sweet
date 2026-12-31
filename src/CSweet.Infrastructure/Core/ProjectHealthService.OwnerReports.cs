using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Application.Communications;
using Microsoft.EntityFrameworkCore;
using CSweet.Infrastructure.Communications;

namespace CSweet.Infrastructure.Core;

public sealed partial class ProjectHealthService
{
    internal static async Task<Guid[]> ResolutionTurnLineageAsync(CSweet.Infrastructure.Persistence.CSweetDbContext context,
        Guid organization, Guid turnId, Guid employee, CancellationToken token)
    {
        var ids = new HashSet<Guid>(); Guid? cursor = turnId;
        while (cursor is { } id && ids.Count < 32 && ids.Add(id))
        {
            var turn = await context.ChatTurns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == organization &&
                x.TargetAgentOrganizationUserId == employee, token);
            if (turn is null) return [];
            cursor = turn.RetryOfTurnId;
        }
        return cursor is null ? ids.ToArray() : [];
    }
    private async Task RefreshOwnerReportsAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow(); var retryAt = now.AddMinutes(-15);
        var businessProjectIds = db.Workstreams.BusinessProjects().Select(x => x.Id);
        var candidates = await db.ProjectIncidents.Where(x => businessProjectIds.Contains(x.WorkstreamId) && x.Status == "Open" &&
            (x.OwnerReportRequestedAt == null || x.OwnerReportRequestedAt <= retryAt) &&
            db.CoreOrganizationUsers.Any(p => p.Id == x.CurrentRecipientId && p.IsActive && p.EmployeeType == EmployeeType.Human))
            .OrderBy(x => x.OwnerReportRequestedAt).ThenBy(x => x.DetectedAt).Take(25).ToListAsync(token);
        foreach (var incident in candidates)
        {
            incident.OwnerReportRequestedAt = now;
            var reporter = incident.ReporterOrganizationUserId ?? Deserialize<ManagementIncidentHop>(incident.HistoryJson).LastOrDefault()?.FromEmployeeId ?? incident.ProducerEmployeeId;
            try { await RequirePresentationAuthorAsync(incident, reporter, token); }
            catch (UnauthorizedAccessException) { continue; }
            var employee = await db.CoreOrganizationUsers.Include(x => x.AgentInstallation)!.ThenInclude(x => x!.Grant)
                .SingleOrDefaultAsync(x => x.Id == reporter && x.IsActive && x.OrganizationId == incident.OrganizationId, token);
            if (employee?.AgentInstallation is not { IsEnabled: true, RevisionStatus: CSweet.Domain.Setup.PluginRevisionStatus.Active, Grant: not null } installation ||
                !Deserialize<string>(installation.Grant.RequiredCapabilitiesJson).Contains(ProjectHealthCapabilities.Presentation) ||
                !Deserialize<string>(installation.Grant.EventSubscriptionsJson).Contains(ProjectHealthEvents.OwnerReportRequested)) continue;
            var state = await CurrentIncidentStateAsync(incident, token);
            var report = OwnerReport(incident);
            var needsReadableReport = false;
            if (report is not null)
                try { ManagerIncidentCoordinator.ValidateReport(report); }
                catch (ArgumentException) { needsReadableReport = true; }
            if (report is { RequiresOwnerInput: not null } && report.SourceHash == state.Hash && !needsReadableReport) continue;
            if (!await HasCurrentIncidentFailureAsync(incident, token)) continue;
            // Reports reread authorized current state. Keep one outstanding wake per
            // incident/recipient even if the evidence hash changes while it is queued.
            // Do not reset the debounce timestamp: completion permits a later fresh hint.
            var prefix = $"owner-report:{incident.Id:N}:{reporter:N}:";
            var outstanding = await db.AgentPlatformEventOutbox.Where(x => x.TargetInstallationId == installation.Id &&
                x.EventType == ProjectHealthEvents.OwnerReportRequested && x.IdempotencyKey.StartsWith(prefix))
                .Select(x => new { x.Id, x.Status }).ToArrayAsync(token);
            var sourceIds = outstanding.Select(x => x.Id.ToString("D")).ToArray();
            if (outstanding.Any(x => x.Status == AgentPlatformEventOutboxStatus.Pending) ||
                await db.AgentWorkItems.AnyAsync(x => x.AgentInstallationId == installation.Id &&
                    x.Name == ProjectHealthEvents.OwnerReportRequested && x.SourceType == "platform-event" &&
                    sourceIds.Contains(x.SourceId!) &&
                    (x.Status == CSweet.Domain.Setup.AgentWorkStatus.Pending || x.Status == CSweet.Domain.Setup.AgentWorkStatus.Leased), token)) continue;
            var key = $"owner-report:{incident.Id:N}:{reporter:N}:{state.Hash}:owner-input-v2:{installation.PackageVersionId:N}";
            if (await db.AgentPlatformEventOutbox.AnyAsync(x => x.IdempotencyKey == key, token)) continue;
            db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = incident.OrganizationId,
                TargetInstallationId = installation.Id, EventType = ProjectHealthEvents.OwnerReportRequested, IdempotencyKey = key,
                DataJson = JsonSerializer.Serialize(new ProjectHealthHint(incident.WorkstreamId, incident.Id, incident.Revision), Json),
                OccurredAt = now, NextAttemptAt = now });
        }
        await db.SaveChangesAsync(token);
    }
    internal static IncidentOwnerReport? OwnerReport(ProjectIncident incident) => incident.OwnerReportJson is null
        ? null : JsonSerializer.Deserialize<IncidentOwnerReport>(incident.OwnerReportJson, Json);

    internal async Task<IncidentCurrentState> CurrentIncidentStateAsync(ProjectIncident incident, CancellationToken token)
    {
        var project = await db.Workstreams.AsNoTracking().SingleAsync(x => x.Id == incident.WorkstreamId && x.OrganizationId == incident.OrganizationId, token);
        var facts = new List<ProjectDiagnosticEvidence>();
        var dependencyStatus = await DeliveryDependencyStatusAsync(incident, token);
        if (dependencyStatus is not null) facts.Add(dependencyStatus);
        var technicalDiagnostic = await TechnicalPlanningDiagnosticAsync(incident, token);
        if (technicalDiagnostic is not null)
            facts.Add(new("CurrentPlatformTechnicalIssue", incident.Id, incident.DetectedAt,
                "C-Sweet planning generator failure. " + technicalDiagnostic + "\n" + TechnicalPlanningAction));
        var affectedId = incident.AffectedWorkItemId ?? IncidentSource(incident.Fingerprint, "ticket") ?? IncidentSource(incident.Fingerprint, "dependency-wait") ?? IncidentSource(incident.Fingerprint, "recovery-wait");
        var ticket = affectedId is { } id ? await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == id && x.OrganizationId == incident.OrganizationId, token) : null;
        if (ticket != null && (ticket.ArchivedAt != null || db.HealthProjectForTask(ticket) != project.Id)) ticket = null;
        var target = await DecisionTargetAsync(incident, ticket, token);
        var linked = new HashSet<Guid>();
        if (ticket != null)
        {
            linked.Add(ticket.Id);
            foreach (var dependencyId in await db.CoreWorkTasks.AsNoTracking().Where(t => t.Id == ticket.Id)
                         .SelectMany(t => t.Dependencies.Select(d => d.DependsOnWorkItemId)).ToListAsync(token))
                linked.Add(dependencyId);
        }
        var context = ContextOf(ticket);
        if (context?.WorkItemId is Guid origin && await db.CoreWorkTasks.AsNoTracking().AnyAsync(t =>
                t.Id == origin && t.OrganizationId == project.OrganizationId && t.Board != null &&
                t.Board.WorkstreamId == project.Id && t.ArchivedAt == null, token)) linked.Add(origin);
        var corrections = new List<object>();
        if (linked.Count != 0)
        {
            var plans = db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == incident.OrganizationId &&
                p.WorkstreamId == project.Id && p.CorrectionsJson != "[]").OrderBy(p => p.Id)
                .Select(p => new { p.Id, p.CorrectionsJson, p.UpdatedAt });
            await foreach (var plan in plans.AsAsyncEnumerable().WithCancellation(token))
            {
                CSweet.WorkManagement.Contracts.WorkDeliveryCorrection[] records;
                try { records = JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.WorkDeliveryCorrection[]>(plan.CorrectionsJson, Json) ?? []; }
                catch (JsonException) { continue; }
                foreach (var correction in records.Where(c => c.RemediationTaskIds?.Any(linked.Contains) == true))
                {
                    corrections.Add(new { plan.Id, correction });
                    facts.Add(new("CurrentCorrectiveWork", correction.Id, plan.UpdatedAt, ProjectHealthReader.Safe(
                        $"Corrective work {correction.Status}. {correction.WaitingReason} Assignment does not confirm completion.")));
                }
            }
        }
        var stopped = await StoppedCollaborationEvidenceAsync(incident, ticket, token);
        facts.AddRange(stopped);
        if (ticket is not null && db.HealthProjectForTask(ticket) == project.Id)
            facts.Add(new("CurrentWorkItem", ticket.Id, ticket.UpdatedAt, ProjectHealthReader.Safe(
                $"{ticket.Title}: {ticket.Status}. {ticket.BlockReason ?? ticket.WaitingReason ?? ticket.ResultSummary}"),
                (await ResolveWorkItemDestinationAsync(incident, token))?.Link ?? $"/organizations/{incident.OrganizationId}/projects/{project.Id}"));
        var decisions = new List<WorkstreamDecisionRecord>();
        if (linked.Count > 0 || context?.DecisionId != null)
        {
            var scoped = db.WorkstreamDecisions.AsNoTracking().Where(x => x.OrganizationId == incident.OrganizationId &&
                x.WorkstreamId == project.Id && x.Status != "Superseded" && x.Status != "Cancelled")
                .OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id);
            await foreach (var decision in scoped.AsAsyncEnumerable().WithCancellation(token))
            {
                if (context?.DecisionId != decision.Id)
                {
                    CSweet.WorkManagement.Contracts.EvidenceReference[] refs;
                    try { refs = JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.EvidenceReference[]>(decision.EvidenceJson, Json) ?? []; }
                    catch (JsonException) { continue; }
                    if (!refs.Any(r => r.Kind is "WorkItem" or "WorkTask" && linked.Contains(r.ResourceId))) continue;
                }
                decisions.Add(decision);
                facts.Add(new("CurrentProjectDecision", decision.Id, decision.UpdatedAt, ProjectHealthReader.Safe(
                    $"{decision.Summary} Status: {decision.Status}. {decision.Rationale} {decision.BlockingImpact}")));
                if (decisions.Count == 20) break;
            }
        }
        var documentReferences = new List<IncidentDocumentReference>();
        foreach (var decision in decisions)
        {
            try
            {
                var references = JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.EvidenceReference[]>(decision.EvidenceJson, Json) ?? [];
                foreach (var reference in references.Where(x => x.RevisionId is not null && x.Digest is { Length: 64 }))
                    if (await db.CoreArtifacts.AnyAsync(x => x.Id == reference.ResourceId && x.OrganizationId == incident.OrganizationId && x.WorkstreamId == project.Id && x.ArchivedAt == null, token))
                        documentReferences.Add(new(reference.ResourceId, reference.RevisionId!.Value, reference.Digest!));
            }
            catch (JsonException) { /* Unreadable historical references are not reconstructed. */ }
        }
        var documents = documentReferences.Distinct().Take(8).ToArray();
        object? operation = null;
        if (IncidentSource(incident.Fingerprint, "coordination") is { } sessionId)
        {
            var collaboration = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sessionId &&
                x.OrganizationId == incident.OrganizationId && x.WorkstreamId == project.Id, token);
            operation = collaboration is null ? null : new { collaboration.Id, collaboration.Revision, collaboration.Status, collaboration.FinalSummary };
            if (collaboration is not null)
                facts.Add(new("CurrentCollaboration", collaboration.Id, collaboration.UpdatedAt,
                    $"{collaboration.Subject}. Current status: {collaboration.Status}. {collaboration.FinalSummary}"));
        }
        else if (IncidentSource(incident.Fingerprint, "stage") is { } stageId)
            operation = await db.WorkStageExecutions.AsNoTracking().Where(x => x.Id == stageId && x.ItemExecution!.WorkItem!.OrganizationId == incident.OrganizationId)
                .Select(x => new { x.Id, x.Status, x.LastError, x.LastSummary, x.UpdatedAt }).SingleOrDefaultAsync(token);
        else if (IncidentSource(incident.Fingerprint, "work") is { } workId)
            operation = await db.AgentWorkItems.AsNoTracking().Where(x => x.Id == workId && x.OrganizationId == incident.OrganizationId.ToString())
                .Select(x => new { x.Id, x.Status, x.LastError, x.AttemptCount }).SingleOrDefaultAsync(token);
        else if (IncidentSource(incident.Fingerprint, "chat") is { } turnId)
        {
            var turn = await db.ChatTurns.AsNoTracking().Where(x => x.Id == turnId && x.OrganizationId == incident.OrganizationId)
                .Select(x => new { x.Id, x.Status, x.ErrorCode, x.ErrorMessage, x.UpdatedAt }).SingleOrDefaultAsync(token);
            var execution = await CurrentChatExecutionAsync(incident, turnId, token);
            operation = new { turn, execution };
            if (turn is not null)
                facts.Add(new("CurrentInterruptedReply", turn.Id, turn.UpdatedAt, ProjectHealthReader.Safe(
                    $"Reply status: {turn.Status}. {turn.ErrorMessage} {execution.Summary}")));
        }
        var executionEvidence = await CurrentIncidentExecutionAsync(incident, token);
        facts.Add(new("CurrentRecoveryExecution", executionEvidence.WorkId ?? incident.Id, clock.GetUtcNow(), executionEvidence.Summary));
        // An auxiliary attempt on a ticket cannot stale a separate, still-required
        // owner decision. Exact operation incidents do bind their current execution.
        var operationExecution = new[] { "chat", "coordination", "stage", "work" }.Any(kind =>
            IncidentSource(incident.Fingerprint, kind) is not null) ? executionEvidence : null;
        var serialized = JsonSerializer.SerializeToUtf8Bytes(new { ownerInputPolicy = 6, target, context, dependencyStatus = dependencyStatus?.Detail, technicalDiagnostic, project.Id, incident.Fingerprint,
            incident.Reason, incident.EvidenceJson, ticket = ticket is null ? null : new { ticket.Id, ticket.Revision, ticket.Status, ticket.BlockReason,
                ticket.WaitingReason, ticket.ResultSummary, ticket.AssignedEmployeeId, ticket.AccountableOrganizationUserId },
            decisions = decisions.Select(x => new { x.Id, x.Revision, x.Status }), documents, operation, operationExecution,
            corrections }, Json);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(serialized);
        // Preserve existing decision bindings when the case has no additional collaboration evidence.
        if (stopped.Length != 0) hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(stopped, Json));
        return new(Convert.ToHexString(hash.GetHashAndReset()), project.Name, facts, documents) { DecisionTarget = target };
    }

    private async Task RequirePresentationAuthorAsync(ProjectIncident incident, Guid actor, CancellationToken token, bool allowClosedRead = false)
    {
        var human = await db.CoreOrganizationUsers.AnyAsync(x => x.Id == incident.CurrentRecipientId && x.OrganizationId == incident.OrganizationId &&
            x.IsActive && x.EmployeeType == EmployeeType.Human, token);
        var reporter = incident.ReporterOrganizationUserId ?? Deserialize<ManagementIncidentHop>(incident.HistoryJson).LastOrDefault()?.FromEmployeeId ?? incident.ProducerEmployeeId;
        if ((!allowClosedRead && incident.Status != "Open") || !await CanReadAsync(incident.OrganizationId, actor, incident.WorkstreamId, incident, token) ||
            (incident.CurrentRecipientId != actor && (!human || actor != reporter))) throw new UnauthorizedAccessException();
    }

    private async Task<IncidentOwnerReport> ValidateOwnerReportAsync(ProjectIncident incident, IncidentOwnerReport report, CancellationToken token)
    {
        ManagerIncidentCoordinator.ValidateReport(report);
        var current = await CurrentIncidentStateAsync(incident, token);
        if (report.SourceHash != current.Hash)
            throw new ProjectHealthStateException("project-health.stale_evidence", "The report's source evidence changed.");
        // A delayed rewrite of the same evidence must not strand an answer in flight
        // or reopen the same question once the continuation has saved its result.
        if (OwnerReport(incident)?.SourceHash == current.Hash &&
            (incident.ResolutionOutcome != null || await HasAnsweredReportAsync(incident, token)))
            throw new ProjectHealthStateException("project-health.stale_revision", "This question already has an answer.");
        if (await TechnicalPlanningFailureAsync(incident, token) is { } failure) report = TechnicalPlanningReport(report, failure);
        else if (await IsPlanningReplyRecoveryAsync(incident, token))
            report = report with { Title = "The team is waiting for planning advice",
                Summary = "The specialist’s reply could not be delivered in a usable form.",
                Recovery = "The requested advice is still outstanding.",
                NextStep = "The team will check whether the work still needs this advice when the specialist is updated.",
                RequiresOwnerInput = false, OwnerInputReason = null, Options = [], RecommendedOptionId = "" };
        if (IncidentSource(incident.Fingerprint, "stage") is { } stageId &&
            await DeliveryDependencyStatusAsync(incident, token) is { } dependencyStatus)
            report = report with { Summary = DependencyOwnerSummary(await StageBlockerTextAsync(stageId, incident.Reason, token), dependencyStatus.Detail) };
        if (report.RequiresOwnerInput == true && !MatchesTarget(report, current))
            return ManagerReview(current.Hash);
        if (report.RequiresOwnerInput != true) report = report with { DecisionTarget = null };
        // Sanitization and bounds also apply to model-generated presentation text.
        report = report with { Title = ValidateText(report.Title), Summary = ValidateText(report.Summary),
            Recovery = ValidateText(report.Recovery), NextStep = ValidateText(report.NextStep),
            OwnerInputReason = report.OwnerInputReason is null ? null : ValidateText(report.OwnerInputReason),
            Options = report.Options.Select(x => x with { Label = ValidateText(x.Label), Description = ValidateText(x.Description),
                IntendedOutcome = ValidateText(x.IntendedOutcome) }).ToArray() };
        return report;
    }

    private static void StoreOwnerReport(ProjectIncident incident, Guid actor, IncidentOwnerReport report)
    {
        var serialized = JsonSerializer.Serialize(report, Json);
        if (incident.OwnerReportJson == serialized && incident.ReporterOrganizationUserId == actor) return;
        incident.OwnerReportJson = serialized; incident.ReporterOrganizationUserId = actor; incident.ReportRevision++;
        incident.ResolutionOutcome = null;
    }

    public async Task<ManagementIncident> UpdatePresentationAsync(Guid organization, Guid actor, UpdateManagementIncidentPresentation request, CancellationToken token)
    {
        var incident = await RequireIncidentAsync(organization, actor, request.IncidentId, token);
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200) throw new ArgumentException("A bounded key is required.");
        if (request.OwnerReport is null == string.IsNullOrWhiteSpace(request.ResolutionOutcome))
            throw new ArgumentException("Supply a report or a resolution outcome.");
        var receipt = await db.ProjectIncidentReceipts.FindAsync([incident.Id, actor, request.IdempotencyKey], token);
        if (receipt is not null)
        {
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, Json)));
            if (receipt.RequestHash != hash) throw new InvalidOperationException("Idempotency key reused with different content.");
            return Map(incident);
        }
        await RequirePresentationAuthorAsync(incident, actor, token);
        if (incident.Revision != request.ExpectedRevision) throw new ProjectHealthStateException("project-health.stale_revision", "Incident changed.");
        if (request.OwnerReport is not null)
        {
            var preparedReport = await ValidateOwnerReportAsync(incident, request.OwnerReport, token);
            StoreOwnerReport(incident, actor, preparedReport);
            if (preparedReport.RequiresOwnerInput == false) await RetainManagerRecoveryAsync(incident, actor, token);
        }
        else
        {
            var decision = await db.ExecutiveDecisions.SingleOrDefaultAsync(x => x.Id == request.ResolutionDecisionId && x.OrganizationId == organization &&
                x.Status == ExecutiveDecisionStatus.Answered, token) ?? throw new UnauthorizedAccessException();
            var choice = ExecutiveDecisionServiceIncidentBinding(decision);
            if (choice?.IncidentId != incident.Id || decision.RequestingInstallationId !=
                await db.CoreOrganizationUsers.Where(x => x.Id == actor).Select(x => x.AgentInstallationId).SingleAsync(token))
                throw new UnauthorizedAccessException();
            var followUp = choice.ReportRevision != incident.ReportRevision;
            if (incident.CurrentRecipientId != decision.AnsweredByOrganizationUserId ||
                (followUp ? !await CanRecordFollowUpAsync(incident, actor, decision, choice, request.IdempotencyKey, token)
                          : !await IncidentRequiresOwnerInputAsync(incident, token)))
                throw new ProjectHealthStateException("project-health.stale_evidence", "This direction is no longer current.");
            incident.ResolutionOutcome = ValidateText(request.ResolutionOutcome!);
            if (!followUp) ExecutiveDecisionService.RecordIncidentOutcome(decision, incident.ResolutionOutcome);
            // A new question requires new evidence. Preserve the answered record for replay.
            var previous = OwnerReport(incident)!;
            var consumed = previous with { Recovery = incident.ResolutionOutcome[..Math.Min(1000, incident.ResolutionOutcome.Length)],
                RequiresOwnerInput = false, OwnerInputReason = null, Options = [], RecommendedOptionId = "", DecisionTarget = null,
                NextStep = "The team has your direction and will check the result." };
            incident.OwnerReportJson = JsonSerializer.Serialize(consumed, Json);
            if (!followUp) incident.ReportRevision++;
            await WithdrawIncidentAttentionAsync(incident, token);
        }
        db.ProjectIncidentReceipts.Add(new() { IncidentId = incident.Id, ActorId = actor, IdempotencyKey = request.IdempotencyKey,
            RequestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, Json))) });
        // RetainManagerRecoveryAsync owns the revision and any required handoff.
        if (incident.Revision == request.ExpectedRevision)
        {
            incident.Revision++;
            await NotifyAsync(incident, token);
        }
        await db.SaveChangesAsync(token);
        return Map(incident);
    }

    private static IncidentDecisionChoice? ExecutiveDecisionServiceIncidentBinding(ExecutiveDecision decision)
    {
        using var document = JsonDocument.Parse(decision.OptionsJson);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("incident", out var binding)
            ? binding.Deserialize<IncidentDecisionChoice>(Json) : null;
    }

    public async Task<IncidentResolutionContext> ReadResolutionAsync(Guid organization, Guid actor, ReadIncidentResolution request, CancellationToken token)
    {
        var lineage = await ResolutionTurnLineageAsync(db, organization, request.TurnId, actor, token);
        var decision = await db.ExecutiveDecisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.DecisionId && x.OrganizationId == organization &&
            x.NextChatTurnId != null && lineage.Contains(x.NextChatTurnId.Value) && x.Status == ExecutiveDecisionStatus.Answered, token) ?? throw new UnauthorizedAccessException();
        var binding = ExecutiveDecisionServiceIncidentBinding(decision) ?? throw new UnauthorizedAccessException();
        var incident = await RequireIncidentAsync(organization, actor, binding.IncidentId, token);
        await RequirePresentationAuthorAsync(incident, actor, token, allowClosedRead: true);
        var employee = await db.CoreOrganizationUsers.SingleAsync(x => x.Id == actor && x.OrganizationId == organization, token);
        if (employee.AgentInstallationId != decision.RequestingInstallationId || incident.CurrentRecipientId != decision.AnsweredByOrganizationUserId)
            throw new UnauthorizedAccessException();
        var report = OwnerReport(incident) ?? throw new InvalidOperationException("Report unavailable.");
        var handled = ExecutiveDecisionService.RecordedIncidentOutcome(decision) != null;
        var terminal = incident.Status is "Resolved" or "Superseded";
        if (handled && !terminal && !await CurrentAppliedDirectionAsync(incident, actor, binding, token))
            throw new InvalidOperationException("This direction is no longer current. Review the affected work before continuing.");
        handled |= terminal;
        if (!handled && incident.ReportRevision != binding.ReportRevision) throw new InvalidOperationException("Report changed.");
        if (!handled && !await IncidentRequiresOwnerInputAsync(incident, token))
            throw new InvalidOperationException("The selected fix needs review against changed project evidence.");
        var outcome = ExecutiveDecisionService.IncidentIntendedOutcome(decision);
        var turn = await db.ChatTurns.AsNoTracking().SingleAsync(x => x.Id == decision.NextChatTurnId && x.TargetAgentOrganizationUserId == actor, token);
        var snapshot = Map(incident);
        if (!handled && snapshot.AffectedWorkItemId is null)
            snapshot = snapshot with { AffectedWorkItemId = await ResolveCorrectionCommitmentAsync(incident, token) };
        return new(snapshot, decision.Id, binding.ReportRevision, outcome, decision.SelectedOptionId, decision.FreeTextAnswer, handled)
            { TurnId = turn.Id, ConversationId = decision.ConversationId, SourceMessageId = turn.UserMessageId,
                RecordedOutcome = ExecutiveDecisionService.RecordedIncidentOutcome(decision) ?? (terminal
                    ? incident.Status == "Resolved" ? "This blocker has cleared according to the current work records. No further recovery action is needed."
                        : "This incident was superseded. Review the current manager report; actions from this old report will not be replayed."
                    : null) };
    }
}
