using System.Text.Json;
using CSweet.Application.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.Core;

/// <summary>Materializes approval-bound Workstream commands against an immutable profile digest.</summary>
public sealed class WorkstreamManagedActionExecutor(CSweetDbContext db, TimeProvider clock, IOutcomeCandidateCheck? candidates = null) : IManagedActionExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionType) => actionType is "workstream.create.v2" or "workstream.change.v1";

    public async Task<ManagedActionExecutionResult> ExecuteAsync(
        ActionProposal proposal, OrganizationUser approvingActor, CancellationToken cancellationToken = default)
    {
        if (approvingActor.OrganizationId != proposal.OrganizationId || !approvingActor.IsActive || approvingActor.ArchivedAt.HasValue)
            throw new UnauthorizedAccessException("The approver must be an active member of the proposal organization.");
        if (!CanExecute(proposal.ActionType)) throw new InvalidOperationException("The managed action type is not supported by this executor.");
        using var binding = JsonDocument.Parse(proposal.PayloadJson);
        var root = binding.RootElement;
        if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The approval-bound command payload is missing.");
        return proposal.ActionType == "workstream.create.v2"
            ? await CreateAsync(proposal, approvingActor, root, payload, cancellationToken)
            : await ChangeAsync(proposal, approvingActor, root, payload, cancellationToken);
    }

    private async Task<ManagedActionExecutionResult> CreateAsync(
        ActionProposal proposal, OrganizationUser actor, JsonElement binding, JsonElement payload, CancellationToken token)
    {
        var existing = await db.Workstreams.SingleOrDefaultAsync(x => x.SourceProposalId == proposal.Id, token);
        if (existing is not null) return new(existing.Id, existing.Revision, $"Workstream '{existing.Name}' already exists.");
        var request = payload.Deserialize<W.WorkstreamPlanProposalV2Request>(JsonOptions)
            ?? throw new InvalidOperationException("The Workstream command is invalid.");
        if (actor.OrganizationId != proposal.OrganizationId)
            throw new UnauthorizedAccessException("The approver is outside the proposal organization.");
        var manager = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == proposal.OrganizationId && x.Id == request.AccountableManagerOrganizationUserId && x.IsActive, token)
            ?? throw new InvalidOperationException("The selected accountable manager is no longer active.");
        OrganizationTeam? initialTeam = null;
        if (request.InitialTeamId.HasValue)
            initialTeam = await db.OrganizationTeams.AsNoTracking().SingleOrDefaultAsync(x =>
                x.OrganizationId == proposal.OrganizationId && x.Id == request.InitialTeamId.Value && x.ArchivedAt == null, token)
                ?? throw new InvalidOperationException("The selected initial team is no longer active.");
        if (request.InitialSupervisors.GroupBy(x => new { x.SupervisorOrganizationUserId, RoleKey = x.RoleKey.Trim() }).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Initial supervisor assignments must be unique.");
        if (request.InitialSupervisors.Any(x => string.IsNullOrWhiteSpace(x.RoleKey) || x.RoleKey.Length > 160))
            throw new InvalidOperationException("Every initial supervisor requires a valid role key.");
        var supervisorIds = request.InitialSupervisors.Select(x => x.SupervisorOrganizationUserId).Distinct().ToArray();
        var activeSupervisorIds = supervisorIds.Length == 0
            ? []
            : await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == proposal.OrganizationId &&
                    supervisorIds.Contains(x.Id) && x.IsActive)
                .Select(x => x.Id).ToArrayAsync(token);
        if (activeSupervisorIds.Length != supervisorIds.Length)
            throw new InvalidOperationException("One or more initial supervisors are no longer active.");
        var profile = await db.WorkstreamProfileDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Key == request.ProfileKey && x.Version == request.ProfileVersion && x.Status == W.WorkstreamProfileStatuses.Active, token)
            ?? throw new InvalidOperationException("The selected Workstream profile is no longer active.");
        var boundDigest = binding.TryGetProperty("profileDefinitionDigest", out var digest) ? digest.GetString() : null;
        if (!string.Equals(profile.DefinitionDigest, boundDigest, StringComparison.Ordinal))
            throw new InvalidOperationException("The profile definition no longer matches the approval-bound digest.");
        using (var schema = JsonDocument.Parse(profile.MetadataSchemaJson))
            WorkstreamProfileDefinitionValidator.ValidateProfileData(schema.RootElement, request.ProfileData);
        ValidateLifecycleStage(profile.DefinitionJson, request.LifecycleStage);
        if (request.InitialMilestones.GroupBy(x => x.Key, StringComparer.Ordinal).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Milestone keys must be unique.");
        if (request.InitialEvidence.GroupBy(x => new { x.Kind, x.ResourceId, x.RevisionId }).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Initial evidence references must be unique.");
        var initialArtifacts = new List<Artifact>();
        foreach (var evidence in request.InitialEvidence.Where(x => x.Kind.Equals("artifact", StringComparison.OrdinalIgnoreCase)))
        {
            var artifact = await db.CoreArtifacts.Include(x => x.Revisions).SingleOrDefaultAsync(x =>
                x.OrganizationId == proposal.OrganizationId && x.Id == evidence.ResourceId, token)
                ?? throw new InvalidOperationException("An initial artifact evidence reference is unavailable.");
            var revision = artifact.Revisions.SingleOrDefault(x => x.Id == evidence.RevisionId)
                ?? throw new InvalidOperationException("An initial artifact evidence revision is unavailable.");
            if (!string.Equals(revision.ContentSha256, evidence.Digest, StringComparison.OrdinalIgnoreCase) ||
                revision.Status != ArtifactRevisionStatus.Accepted)
                throw new InvalidOperationException("Initial artifact evidence must bind an exact accepted revision and digest.");
            if (artifact.WorkstreamId.HasValue)
                throw new InvalidOperationException("Initial artifact evidence is already bound to another Workstream.");
            initialArtifacts.Add(artifact);
        }

        Workstream? importedProject = null;
        if (request.ExistingProjectId.HasValue != request.ExpectedProjectRevision.HasValue) throw new InvalidOperationException("Imported project identity and revision are required together.");
        if (request.ExistingProjectId.HasValue)
            importedProject = await ImportedProjectAdoption.RequireAsync(db, proposal.OrganizationId, request, token);
        var now = clock.GetUtcNow();
        var workstream = new Workstream
        {
            Id = Guid.NewGuid(), SourceProposalId = proposal.Id, OrganizationId = proposal.OrganizationId,
            StrategicObjectiveId = request.StrategicObjectiveId,
            AccountableManagerOrganizationUserId = manager.Id,
            Name = request.Name.Trim(), Outcome = request.Outcome.Trim(),
            SuccessCriteriaJson = JsonSerializer.Serialize(request.SuccessCriteria, JsonOptions),
            LifecycleStage = request.LifecycleStage, ManagerTitle = manager.Role?.Name ?? "Accountable Manager",
            RequiredCapabilitiesJson = JsonSerializer.Serialize(request.RequiredCapabilities, JsonOptions),
            Status = WorkstreamStatus.Approved, TargetDate = request.TargetDate,
            BudgetAmount = request.ProposedBudgetAmount, BudgetCurrency = request.ProposedBudgetCurrency,
            ProfileKey = profile.Key, ProfileVersion = profile.Version,
            ProfileDataJson = request.ProfileData.GetRawText(), ProfileDefinitionDigest = profile.DefinitionDigest,
            CreatedAt = now, UpdatedAt = now
        };
        if (importedProject is null) db.Workstreams.Add(workstream);
        else
        {
            var preservedId = importedProject.Id; var createdAt = importedProject.CreatedAt; var revision = importedProject.Revision + 1;
            workstream.Id = preservedId;
            db.Entry(importedProject).CurrentValues.SetValues(workstream);
            importedProject.CreatedAt = createdAt; importedProject.Revision = revision;
            workstream = importedProject;
        }
        foreach (var artifact in initialArtifacts)
        {
            artifact.WorkstreamId = workstream.Id;
            artifact.TeamId = initialTeam?.Id;
            artifact.UpdatedAt = now;
        }
        db.WorkstreamAuthorityEnvelopes.Add(new WorkstreamAuthorityEnvelopeRecord
        {
            Id = Guid.NewGuid(), OrganizationId = proposal.OrganizationId, WorkstreamId = workstream.Id,
            MaximumBudgetVariance = request.AuthorityEnvelope.MaximumBudgetVariance,
            MaximumScheduleVarianceDays = request.AuthorityEnvelope.MaximumScheduleVarianceDays,
            AuthorizedStaffingRoleKeysJson = JsonSerializer.Serialize(request.AuthorityEnvelope.AuthorizedStaffingRoleKeys, JsonOptions),
            HumanRequiredActionKeysJson = JsonSerializer.Serialize(request.AuthorityEnvelope.HumanRequiredActionKeys, JsonOptions),
            AgentAuthorizedActionKeysJson = JsonSerializer.Serialize(request.AuthorityEnvelope.AgentAuthorizedActionKeys, JsonOptions),
            ExpiresAt = request.AuthorityEnvelope.ExpiresAt, CreatedAt = now, UpdatedAt = now
        });
        if (initialTeam is not null)
            db.WorkstreamTeamAssignments.Add(new WorkstreamTeamAssignmentRecord
            {
                Id = Guid.NewGuid(), OrganizationId = proposal.OrganizationId, WorkstreamId = workstream.Id,
                TeamId = initialTeam.Id, StartsAt = now
            });
        foreach (var supervisor in request.InitialSupervisors)
            db.WorkstreamSupervisionAssignments.Add(new WorkstreamSupervisionAssignment
            {
                Id = Guid.NewGuid(), OrganizationId = proposal.OrganizationId, WorkstreamId = workstream.Id,
                SupervisorOrganizationUserId = supervisor.SupervisorOrganizationUserId,
                RoleKey = supervisor.RoleKey.Trim(), StartsAt = now
            });
        var position = 0;
        foreach (var milestone in request.InitialMilestones)
        {
            ValidateLifecycleStage(profile.DefinitionJson, milestone.LifecycleStage);
            var milestoneId = Guid.NewGuid();
            db.WorkstreamMilestones.Add(new WorkstreamMilestoneRecord
            {
                Id = milestoneId, OrganizationId = proposal.OrganizationId, WorkstreamId = workstream.Id,
                Key = milestone.Key, Name = milestone.Name, LifecycleStage = milestone.LifecycleStage,
                TargetDate = milestone.TargetDate,
                RequiredEvidenceTypeKeysJson = JsonSerializer.Serialize(milestone.RequiredEvidenceTypeKeys, JsonOptions),
                RequiredReviewerRoleKeysJson = JsonSerializer.Serialize(milestone.RequiredReviewerRoleKeys, JsonOptions),
                Position = position++
            });
            var matchingEvidence = request.InitialEvidence.Where(x =>
                milestone.RequiredEvidenceTypeKeys.Contains(x.TypeKey, StringComparer.Ordinal)).ToList();
            var submitted = milestone.RequiredEvidenceTypeKeys.Count > 0 && milestone.RequiredEvidenceTypeKeys.All(required =>
                matchingEvidence.Any(x => string.Equals(x.TypeKey, required, StringComparison.Ordinal)));
            db.WorkstreamGates.Add(new WorkstreamGateRecord
            {
                Id = Guid.NewGuid(), OrganizationId = proposal.OrganizationId, WorkstreamId = workstream.Id,
                MilestoneId = milestoneId, Key = milestone.Key, Name = milestone.Name,
                LifecycleStage = milestone.LifecycleStage,
                RequiredEvidenceTypeKeysJson = JsonSerializer.Serialize(milestone.RequiredEvidenceTypeKeys, JsonOptions),
                RequiredReviewerRoleKeysJson = JsonSerializer.Serialize(milestone.RequiredReviewerRoleKeys, JsonOptions),
                EvidenceJson = JsonSerializer.Serialize(matchingEvidence, JsonOptions),
                Status = submitted ? W.WorkstreamGateStatuses.Submitted : W.WorkstreamGateStatuses.Pending,
                SubmissionSummary = submitted ? "Initial accepted evidence was submitted with the approval-bound Workstream plan." : null,
                SubmittedAt = submitted ? now : null,
                DueAt = milestone.TargetDate
            });
        }
        await new ProjectSetupService(db, clock, new(db, clock)).ProvisionApprovedAsync(workstream, actor, request.InitialTeamId, request.ProfileData, token);
        return new(workstream.Id, workstream.Revision, $"Created Workstream '{workstream.Name}'.");
    }

    private async Task<ManagedActionExecutionResult> ChangeAsync(
        ActionProposal proposal, OrganizationUser actor, JsonElement binding, JsonElement payload, CancellationToken token)
    {
        var request = payload.Deserialize<W.WorkstreamChangeProposalRequest>(JsonOptions)
            ?? throw new InvalidOperationException("The Workstream change command is invalid.");
        await new ProjectWorkPolicy(db, clock).LockAsync(proposal.OrganizationId, token);
        var workstream = await db.Workstreams.SingleOrDefaultAsync(x =>
            x.OrganizationId == proposal.OrganizationId && x.Id == request.WorkstreamId, token)
            ?? throw new InvalidOperationException("The Workstream no longer exists.");
        if (workstream.Revision > request.ExpectedRevision)
        {
            // An already-applied command is identified by the proposal audit binding, not merely by revision.
            var applied = await db.AuditEvents.AsNoTracking().AnyAsync(x => x.EventType == "workstream.change.v1.executed" &&
                x.EntityId == workstream.Id && x.MetadataJson != null && x.MetadataJson.Contains(proposal.Id.ToString()), token);
            if (applied) return new(workstream.Id, workstream.Revision, "The Workstream change was already applied.");
            throw new DbUpdateConcurrencyException("The Workstream changed after the proposal was reviewed.");
        }
        if (workstream.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The Workstream revision no longer matches the approval binding.");
        var isHumanOwner = actor.EmployeeType == EmployeeType.Human && actor.PermissionLevel == OrganizationPermissionLevel.Owner;
        if (!isHumanOwner && workstream.AccountableManagerOrganizationUserId != actor.Id && !await db.WorkstreamSupervisionAssignments.AsNoTracking().AnyAsync(x =>
                x.WorkstreamId == workstream.Id && x.SupervisorOrganizationUserId == actor.Id && x.EndsAt == null, token))
            throw new UnauthorizedAccessException("Only the human organization owner, accountable manager or active supervisor may approve this change.");
        var boundDigest = binding.TryGetProperty("profileDefinitionDigest", out var digest) ? digest.GetString() : null;
        if (!string.Equals(workstream.ProfileDefinitionDigest, boundDigest, StringComparison.Ordinal))
            throw new InvalidOperationException("The Workstream profile digest changed after the proposal was reviewed.");
        var profile = await db.WorkstreamProfileDefinitions.AsNoTracking().SingleAsync(x =>
            x.Key == workstream.ProfileKey && x.Version == workstream.ProfileVersion && x.DefinitionDigest == workstream.ProfileDefinitionDigest, token);
        // Reject invalid closure requests before mutating the tracked project or appending scope history.
        var completeDelivery = request.Changes.TryGetProperty("deliveryCompletion", out var completion);
        var stages = request.Changes.EnumerateObject().Where(p => p.Name == "lifecycleStage")
            .Select(p => RequiredString(p.Value, "lifecycleStage", 80)).ToArray();
        if (stages.Length > 1 || request.Changes.EnumerateObject().Count(p => p.Name == "deliveryCompletion") > 1)
            throw new InvalidOperationException("Provide one project change and one set of completion evidence.");
        var nextStage = stages.SingleOrDefault();
        if (completeDelivery)
        {
            if (workstream.Status is WorkstreamStatus.Cancelled or WorkstreamStatus.Completed ||
                workstream.LifecycleStage.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) ||
                nextStage is not null && !nextStage.Equals("Completed", StringComparison.OrdinalIgnoreCase) ||
                request.Changes.EnumerateObject().Any(x => x.Name is not ("deliveryCompletion" or "lifecycleStage")))
                throw new InvalidOperationException("Approve changes to the project separately before accepting its final delivery.");
            if (nextStage is not null) ValidateLifecycleTransition(profile.DefinitionJson, workstream.LifecycleStage, nextStage);
        }
        else if ((nextStage ?? workstream.LifecycleStage).Equals("Completed", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The project needs independent proof of final delivery before completion.");
        var previousName = workstream.Name;
        var previousOutcome = workstream.Outcome;
        var previousCriteria = workstream.SuccessCriteriaJson;
        var upgrade = await WorkstreamProfileUpgrade.ResolveAsync(db, workstream, request.Changes, token);
        if (upgrade is not null)
        {
            workstream.ProfileVersion = upgrade.Version;
            workstream.ProfileDefinitionDigest = upgrade.DefinitionDigest;
        }
        else if (request.Changes.TryGetProperty("gatePlan", out var selection))
        {
            if (!isHumanOwner || request.Changes.EnumerateObject().Count() != 1)
                throw new UnauthorizedAccessException("Changing existing gates and delegating decisions requires a separate owner approval.");
            await new WorkstreamGateReviewService(db, clock).ApplyPlanAsync(workstream,
                selection.Deserialize<W.WorkstreamGatePlan>(JsonOptions) ?? throw new ArgumentException("Missing gate plan."), actor.Id, token);
        }
        else if (!completeDelivery) ApplyChanges(workstream, profile, request.Changes);
        var outcomes = new WorkOutcomeService(db, clock, candidates);
        await outcomes.RecordScopeChangeAsync(workstream, previousOutcome, previousCriteria, proposal.Id, actor.Id, token);
        WorkOutcomeObservation? coverage = null;
        if (completeDelivery)
        {
            coverage = await WorkstreamDeliveryCompletionValidator.ValidateAsync(db,workstream,
                completion.Deserialize<W.WorkstreamDeliveryCompletion>(JsonOptions) ?? throw new ArgumentException("Completion evidence is missing."),token,candidates,clock);
        }
        var projectSetup = new ProjectSetupService(db, clock, new(db, clock));
        if (completeDelivery || workstream.LifecycleStage.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            if (completeDelivery && await db.CoreWorkTasks.AnyAsync(x => x.Board != null && x.Board.WorkstreamId == workstream.Id &&
                x.ArchivedAt == null && x.Status != WorkTaskStatus.Completed && x.Status != WorkTaskStatus.Cancelled, token))
                throw new InvalidOperationException("Finish or cancel the project's open tickets before completing it.");
            if (coverage is not null)
            {
                outcomes.RecordAcceptance(workstream, actor.Id, coverage);
                if (nextStage is not null) workstream.LifecycleStage = nextStage;
            }
            workstream.Status = completeDelivery ? WorkstreamStatus.Completed : WorkstreamStatus.Cancelled;
            foreach (var reservation in await db.ProjectManagerReservations.Where(x => x.WorkstreamId == workstream.Id).ToListAsync(token))
                db.ProjectManagerReservations.Remove(reservation);
        }
        else if (workstream.Status is WorkstreamStatus.Completed or WorkstreamStatus.Cancelled && workstream.AccountableManagerOrganizationUserId is { } managerId)
        {
            await projectSetup.ReserveManagerAsync(proposal.OrganizationId, managerId, workstream.Id, null, token);
            workstream.Status = WorkstreamStatus.Active;
        }
        workstream.Revision++; workstream.UpdatedAt = clock.GetUtcNow();
        await projectSetup.QueueNameChangeAsync(workstream, previousName, actor, token);
        var now = clock.GetUtcNow();
        var context = new W.AgentWorkContext(proposal.OrganizationId, workstream.Id, null, null, null, null, null,
            proposal.Id, null, workstream.ProfileKey);
        var changed = new W.GenericResourceEvent(Guid.NewGuid(), now, context, "Workstream", workstream.Id,
            workstream.Revision, workstream.ProfileKey ?? "workstream", "changed",
            JsonSerializer.SerializeToElement(new { proposalId = proposal.Id, approverId = actor.Id,
                workstream.ProfileVersion, workstream.ProfileDefinitionDigest, request.Changes, coverage }, JsonOptions));
        // Save with the approved state change so delivery cannot resume against an uncommitted pin.
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = proposal.OrganizationId, EventType = W.WorkstreamEventNames.ChangedV2,
            DataJson = JsonSerializer.Serialize(changed, JsonOptions),
            IdempotencyKey = $"{W.WorkstreamEventNames.ChangedV2}:{workstream.Id:N}:{workstream.Revision}",
            Status = AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
        });
        return new(workstream.Id, workstream.Revision, $"Updated Workstream '{workstream.Name}'.");
    }

    private static void ApplyChanges(Workstream workstream, WorkstreamProfileDefinitionRecord profile, JsonElement changes)
    {
        foreach (var change in changes.EnumerateObject())
        {
            switch (change.Name)
            {
                case "name": workstream.Name = RequiredString(change.Value, "name"); break;
                case "outcome": workstream.Outcome = RequiredString(change.Value, "outcome"); break;
                case "successCriteria" when change.Value.ValueKind == JsonValueKind.Array:
                    workstream.SuccessCriteriaJson = change.Value.GetRawText(); break;
                case "lifecycleStage":
                    var next = RequiredString(change.Value, "lifecycleStage", 80);
                    ValidateLifecycleTransition(profile.DefinitionJson, workstream.LifecycleStage, next);
                    workstream.LifecycleStage = next; break;
                case "deliveryCompletion": break; // Validated against authoritative final-product evidence before applying status.
                case "targetDate": workstream.TargetDate = change.Value.ValueKind == JsonValueKind.Null ? null : change.Value.GetDateTimeOffset(); break;
                case "budgetAmount": workstream.BudgetAmount = change.Value.ValueKind == JsonValueKind.Null ? null : change.Value.GetDecimal(); break;
                case "budgetCurrency": workstream.BudgetCurrency = change.Value.ValueKind == JsonValueKind.Null ? null : RequiredString(change.Value, "budgetCurrency", 8); break;
                case "profileData":
                    using (var schema = JsonDocument.Parse(profile.MetadataSchemaJson))
                        WorkstreamProfileDefinitionValidator.ValidateProfileData(schema.RootElement, change.Value);
                    workstream.ProfileDataJson = change.Value.GetRawText(); break;
                default: throw new InvalidOperationException($"Unsupported Workstream change field '{change.Name}'.");
            }
        }
    }

    private static void ValidateLifecycleStage(string definitionJson, string stage)
    {
        using var document = JsonDocument.Parse(definitionJson);
        var stages = document.RootElement.GetProperty("lifecycle").GetProperty("stages");
        if (!stages.EnumerateArray().Any(x => x.GetProperty("key").GetString() == stage))
            throw new InvalidOperationException($"Lifecycle stage '{stage}' is not declared by the profile.");
    }

    internal static void ValidateLifecycleTransition(string definitionJson, string current, string next)
    {
        if (current == next) return;
        using var document = JsonDocument.Parse(definitionJson);
        var lifecycle = document.RootElement.GetProperty("lifecycle");
        ValidateLifecycleStage(definitionJson, next);
        if (!lifecycle.TryGetProperty("transitions", out var transitions) || transitions.ValueKind != JsonValueKind.Array ||
            !transitions.EnumerateArray().Any(x => x.GetProperty("from").GetString() == current && x.GetProperty("to").GetString() == next))
            throw new InvalidOperationException($"Lifecycle transition '{current}' to '{next}' is not allowed by the profile.");
    }

    private static string RequiredString(JsonElement element, string name, int? maximum = null)
    {
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()) || (maximum.HasValue && element.GetString()!.Length > maximum.Value))
            throw new InvalidOperationException($"Workstream field '{name}' is invalid.");
        return element.GetString()!.Trim();
    }
}
