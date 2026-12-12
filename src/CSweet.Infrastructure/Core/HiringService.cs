using System.Text.Json;
using CSweet.Application.BusinessOnboarding;
using CSweet.Application.Core;
using CSweet.Application.Agents;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Core;
using CSweet.Contracts.Plugins;
using CSweet.Contracts.Realtime;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AgentAvailabilityState = CSweet.Agent.SDK.AgentAvailabilityState;
using AgentCatalogSource = CSweet.Agent.SDK.AgentCatalogSource;

namespace CSweet.Infrastructure.Core;

public sealed partial class HiringService(
    CSweetDbContext db,
    IOrganizationUserService organizationUsers,
    IAuditEventWriter audit,
    IAgentImportPreviewService? importPreview = null,
    IAgentInstallationService? agentInstallations = null,
    IAgentCatalogService? agentCatalog = null,
    IAgentDefinitionService? agentDefinitions = null,
    ILocalAgentSourceArchiveService? localAgentArchives = null,
    IPluginArchiveImportService? archiveImport = null,
    IResourceChangeService? resourceChanges = null,
    ITeamService? teams = null,
    IBusinessOnboardingService? businessOnboarding = null,
    ILogger<HiringService>? logger = null) : IHiringAutonomyService, IHiringService, IAgentHireOrchestrator, IAgentHireOperationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // Retained only for binary/source compatibility with older composition roots; imports now use definitions.
    private IAgentInstallationService? LegacyAgentInstallationService => agentInstallations;
    public const string ApprovalMessageSource = "HiringWorkflowApproval";

    public async Task<HiringCandidateSearchContext?> GetCandidateSearchContextAsync(
        Guid organizationId, Guid recommendationId, CancellationToken cancellationToken = default)
    {
        var plan = await db.WorkforcePlans.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == recommendationId && x.OrganizationId == organizationId, cancellationToken);
        if (plan is null) return null;

        ResourceChangeRoleRecord? role = null;
        if (plan.SourceResourceChangeRequestId is Guid requestId)
        {
            role = await db.ResourceChangeRoles.AsNoTracking().SingleOrDefaultAsync(x =>
                x.ResourceChangeRequestId == requestId && x.RoleKey == plan.RoleKey && x.IsDesired &&
                x.Request != null && x.Request.OrganizationId == organizationId &&
                x.Request.Status == ResourceChangeRequestStatus.Approved, cancellationToken);
            if (role is null)
            {
                var approval = await ResolveHiringApprovalAsync(plan, cancellationToken);
                role = approval?.Roles.SingleOrDefault(x => x.IsDesired && x.RoleKey == plan.RoleKey);
            }
        }
        var category = string.IsNullOrWhiteSpace(role?.RoleCategoryKey) ? plan.RoleKey : role.RoleCategoryKey;
        return new(plan.Title,
            CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(category)
                ? CSweet.Agent.SDK.RoleTaxonomy.CoreRoleKey(category!) : null,
            ReadStrings(role?.PreferredSpecializationKeysJson));
    }

    public async Task<HiringRecommendationResponse> UpsertRecommendationAsync(
        Guid organizationId,
        Guid requestingInstallationId,
        UpsertHiringRecommendationRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        await EmployeeActionExpiration.RequireAvailableAsync(db, organizationId, requestingInstallationId, cancellationToken);
        var result = await UpsertRecommendationCoreAsync(organizationId, requestingInstallationId, request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<HiringRecommendationResponse> UpsertRecommendationCoreAsync(
        Guid organizationId, Guid requestingInstallationId, UpsertHiringRecommendationRequest request,
        CancellationToken cancellationToken)
    {
        var key = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var existing = await db.WorkforcePlans.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.RequestingInstallationId == requestingInstallationId && x.IdempotencyKey == key, cancellationToken);
        if (existing is { Status: ProposalStatus.Approved or ProposalStatus.Cancelled })
            return ToRecommendation(existing, await ResolveCandidatesAsync(organizationId,
                ReadIds(existing.AssignmentsJson).Select(CandidateReference).ToList(), cancellationToken));
        request = await BindStaffingRequestAsync(organizationId, requestingInstallationId, request, existing, cancellationToken);
        var title = CSweet.Application.Common.AuthoredText.Required(request.Title, nameof(request.Title));
        var objective = CSweet.Application.Common.AuthoredText.Required(request.Objective, nameof(request.Objective));
        var references = (request.CandidateReferences ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (references.Count > 3) throw new ArgumentException("A recommendation may contain up to three ranked candidates.");
        if (request.Priority is < 1 or > 100) throw new ArgumentException("Priority must be between 1 and 100, where 1 is highest.");
        if (references.Count == 0 && !string.IsNullOrWhiteSpace(request.RecommendedCandidateReference))
            throw new ArgumentException("A recommendation without candidates cannot select a recommended candidate.");
        if (references.Count > 0 && (string.IsNullOrWhiteSpace(request.RecommendedCandidateReference) ||
            !references.Contains(request.RecommendedCandidateReference, StringComparer.Ordinal)))
            throw new ArgumentException("The recommended candidate must be in the ranked candidate list.");
        var candidates = await ResolveCandidatesAsync(organizationId, references, cancellationToken);
        if (candidates.Count != references.Count) throw new ArgumentException("One or more candidate references are invalid or expired.");
        if (request.WorkstreamId.HasValue && !await db.Workstreams.AsNoTracking().AnyAsync(x =>
                x.Id == request.WorkstreamId && x.OrganizationId == organizationId, cancellationToken))
            throw new ArgumentException("The workstream does not belong to this organization.");
        if (request.AssignAsProjectManager)
        {
            if (request.WorkstreamId is not { } projectId || request.Headcount != 1 || (request.TeamId.HasValue && !request.SourceResourceChangeRequestId.HasValue) ||
                !await db.ProjectRepositoryAssociations.AnyAsync(x => x.OrganizationId == organizationId && x.ProjectId == projectId, cancellationToken) ||
                !await db.Workstreams.AnyAsync(x => x.OrganizationId == organizationId && x.Id == projectId && x.Status == WorkstreamStatus.Proposed && x.AccountableManagerOrganizationUserId == null, cancellationToken) ||
                !await db.LeadershipAssignments.AnyAsync(x => x.OrganizationId == organizationId && x.PositionKey == "chief-of-staff" && x.EndsAt == null &&
                    db.CoreOrganizationUsers.Any(u => u.Id == x.OrganizationUserId && u.AgentInstallationId == requestingInstallationId && u.IsActive), cancellationToken))
                throw new UnauthorizedAccessException("Only the current Chief may recommend an initial dedicated manager for an unassigned imported project.");
        }
        if (request.AssignAsProjectManager)
        {
            var profile = await db.ImportedProjectProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == request.WorkstreamId && x.OrganizationId == organizationId && x.Status == "Accepted", cancellationToken);
            var accepted = profile is null ? null : JsonSerializer.Deserialize<CSweet.Contracts.PersonalAssistant.RepositoryProjectBrief>(profile.AcceptedJson, JsonOptions);
            var expectedRole = accepted?.Category switch { "Software" => "software-product-manager", "VideoGame" => "game-producer", _ => null };
            if (expectedRole is null || request.RoleKey != expectedRole || expectedRole == "game-producer" && !request.SourceResourceChangeRequestId.HasValue)
                throw new UnauthorizedAccessException("The manager recommendation must match the accepted profile and normal category-specific staffing approval.");
        }
        Guid? approvedTeamId = request.TeamId;
        if (request.SourceResourceChangeRequestId.HasValue)
        {
            var approvedChange = await db.ResourceChangeRequests.AsNoTracking()
                .Include(x => x.Roles)
                .SingleOrDefaultAsync(x =>
                    x.Id == request.SourceResourceChangeRequestId.Value &&
                    x.OrganizationId == organizationId &&
                    x.Status == ResourceChangeRequestStatus.Approved,
                    cancellationToken)
                ?? throw new ArgumentException("The linked approved resource-change request was not found.");
            if (request.AssignAsProjectManager && (approvedChange.WorkstreamId != request.WorkstreamId || request.RoleKey != "game-producer"))
                throw new UnauthorizedAccessException("A project-bound team manager hire must match the approved imported game Producer role.");
            approvedTeamId = approvedChange.TeamId;
            if (request.TeamId.HasValue && request.TeamId != approvedTeamId)
                throw new UnauthorizedAccessException("The requested team does not match the approved resource change.");
            if (!string.IsNullOrWhiteSpace(request.RoleKey) &&
                !approvedChange.Roles.Any(x => x.IsDesired && x.RoleKey == request.RoleKey && x.TeamId == approvedTeamId))
                throw new UnauthorizedAccessException("The requested role is not part of the approved team plan.");
            if (await db.StaffingCorrections.AnyAsync(x => x.OrganizationId == organizationId && x.SourceRequestId == approvedChange.Id &&
                x.RoleKey == request.RoleKey && x.Status == "Pending", cancellationToken))
            {
                var stopped = await db.WorkforcePlans.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                    x.RequestingInstallationId == requestingInstallationId && x.IdempotencyKey == key && x.Status == ProposalStatus.Cancelled, cancellationToken);
                if (stopped is not null) return ToRecommendation(stopped, []);
                throw new InvalidOperationException("This staffing slot is under correction. Await the replacement plan's approval.");
            }
        }
        if (approvedTeamId.HasValue && !await db.OrganizationTeams.AsNoTracking().AnyAsync(x =>
                x.Id == approvedTeamId && x.OrganizationId == organizationId && x.ArchivedAt == null,
                cancellationToken))
            throw new ArgumentException("The selected team is not active in this organization.");

        if (existing is null && request.SourceResourceChangeRequestId is Guid source && request.RoleKey is not null &&
            await db.StaffingCorrections.AnyAsync(x => x.OrganizationId == organizationId &&
                x.ReplacementRequestId == source && x.Status == "Completed" && x.RoleKey == request.RoleKey, cancellationToken))
        {
            // A chat retry and redelivery of the approved replacement can have different keys.
            var prior = await db.WorkforcePlans.Where(x => x.OrganizationId == organizationId &&
                x.SourceResourceChangeRequestId == source && x.RoleKey == request.RoleKey &&
                x.RequestingInstallationId == requestingInstallationId && x.Status != ProposalStatus.Cancelled)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            if (prior is not null)
                return ToRecommendation(prior, await ResolveCandidatesAsync(organizationId,
                    ReadIds(prior.AssignmentsJson).Select(CandidateReference).ToList(), cancellationToken));
        }
        var now = DateTimeOffset.UtcNow;
        var orderedIds = references.Select(reference => ParseCandidateReference(reference)).ToList();
        var recommendedId = string.IsNullOrWhiteSpace(request.RecommendedCandidateReference)
            ? (Guid?)null
            : ParseCandidateReference(request.RecommendedCandidateReference);
        var plan = existing ?? new WorkforcePlan
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, RequestingInstallationId = requestingInstallationId,
            IdempotencyKey = key, CreatedAt = now, Status = ProposalStatus.Pending
        };
        plan.WorkstreamId = request.WorkstreamId;
        plan.AssignAsProjectManager = request.AssignAsProjectManager;
        plan.TeamId = approvedTeamId;
        plan.Title = title;
        plan.Objective = objective;
        plan.Priority = request.Priority;
        plan.RoleKey = string.IsNullOrWhiteSpace(request.RoleKey)
            ? null
            : Required(request.RoleKey, 160, nameof(request.RoleKey));
        plan.Headcount = request.Headcount is >= 1 and <= 100
            ? request.Headcount
            : throw new ArgumentException("Headcount must be between 1 and 100.");
        plan.SourceResourceChangeRequestId = request.SourceResourceChangeRequestId;
        plan.RecommendedCandidateId = recommendedId;
        plan.AssignmentsJson = JsonSerializer.Serialize(orderedIds, JsonOptions);
        var recommendedCandidate = recommendedId.HasValue ? candidates.First(x => x.Id == recommendedId.Value) : null;
        plan.EstimatedMonthlyCost = recommendedCandidate?.EstimatedCost;
        plan.Currency = recommendedCandidate?.Currency;
        plan.UpdatedAt = now;
        foreach (var candidate in candidates) candidate.WorkforcePlanId = plan.Id;
        if (existing is null) db.WorkforcePlans.Add(plan);
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("hiring.recommendation.upserted", nameof(WorkforcePlan), plan.Id,
            $"Ranked {candidates.Count} candidates for {title}.", cancellationToken: cancellationToken);
        return ToRecommendation(plan, candidates);
    }

    public async Task<HiringRecommendationResponse> ResolveRecommendationAsync(
        Guid organizationId,
        Guid requestingInstallationId,
        ResolveHiringRecommendationRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        var result = await ResolveRecommendationCoreAsync(organizationId, requestingInstallationId, request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<HiringRecommendationResponse> ResolveRecommendationCoreAsync(
        Guid organizationId, Guid requestingInstallationId, ResolveHiringRecommendationRequest request,
        CancellationToken cancellationToken)
    {
        var key = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var plan = await db.WorkforcePlans.SingleOrDefaultAsync(x =>
            x.Id == request.RecommendationId &&
            x.OrganizationId == organizationId &&
            x.RequestingInstallationId == requestingInstallationId,
            cancellationToken) ?? throw new ArgumentException("The hiring recommendation was not found.");
        var fulfillmentByKey = await db.HiringRecommendationFulfillments.AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkforcePlanId == plan.Id && x.IdempotencyKey == key, cancellationToken);
        if (fulfillmentByKey is not null &&
            fulfillmentByKey.ResultOrganizationUserId != request.ResultOrganizationUserId)
            throw new InvalidOperationException("The fulfillment idempotency key was already used for another employee.");
        var fulfillmentByEmployee = await db.HiringRecommendationFulfillments.AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkforcePlanId == plan.Id &&
                x.ResultOrganizationUserId == request.ResultOrganizationUserId, cancellationToken);
        if (fulfillmentByKey is not null || fulfillmentByEmployee is not null)
        {
            var replayCandidates = await ResolveCandidatesAsync(organizationId, ReadIds(plan.AssignmentsJson)
                .Select(CandidateReference).ToList(), cancellationToken);
            return ToRecommendation(plan, replayCandidates);
        }
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == request.ResultOrganizationUserId &&
                x.OrganizationId == organizationId &&
                x.IsActive,
                cancellationToken))
            throw new ArgumentException("The resulting employee was not found.");
        if (plan.Status != ProposalStatus.Pending || plan.FulfilledHeadcount >= plan.Headcount)
            throw new InvalidOperationException("The hiring recommendation is already fulfilled.");
        if (plan.AssignAsProjectManager)
            throw new InvalidOperationException("An imported project manager must be assigned through the reviewed hiring workflow.");
        if (plan.TeamId.HasValue)
        {
            var teamService = teams
                ?? throw new InvalidOperationException("Team management is unavailable for this hire.");
            await teamService.AssignFromWorkflowAsync(
                organizationId,
                plan.TeamId.Value,
                request.ResultOrganizationUserId,
                teamRoleId: null,
                "HiringRecommendation",
                plan.Id,
                cancellationToken);
        }
        var completed = await RecordRecommendationFulfillmentAsync(
            plan,
            request.ResultOrganizationUserId,
            staffingActionProposalId: null,
            source: "AgentResolution",
            key,
            DateTimeOffset.UtcNow,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(
            completed ? "hiring.recommendation.fulfilled" : "hiring.recommendation.progressed",
            nameof(WorkforcePlan),
            plan.Id,
            $"Recorded employee {request.ResultOrganizationUserId:D} for {plan.Title} ({plan.FulfilledHeadcount}/{plan.Headcount}).",
            cancellationToken: cancellationToken);
        var candidates = await ResolveCandidatesAsync(organizationId, ReadIds(plan.AssignmentsJson)
            .Select(CandidateReference).ToList(), cancellationToken);
        return ToRecommendation(plan, candidates);
    }

    public async Task<HiringRecommendationResponse> WithdrawRecommendationAsync(
        Guid organizationId,
        Guid requestingInstallationId,
        WithdrawHiringRecommendationRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        var result = await WithdrawRecommendationCoreAsync(organizationId, requestingInstallationId, request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<HiringRecommendationResponse> WithdrawRecommendationCoreAsync(
        Guid organizationId, Guid requestingInstallationId, WithdrawHiringRecommendationRequest request,
        CancellationToken cancellationToken)
    {
        _ = CSweet.Application.Common.AuthoredText.Required(request.Reason, nameof(request.Reason));
        _ = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var plan = await db.WorkforcePlans.SingleOrDefaultAsync(x =>
            x.Id == request.RecommendationId &&
            x.OrganizationId == organizationId &&
            x.RequestingInstallationId == requestingInstallationId,
            cancellationToken) ?? throw new ArgumentException("The hiring recommendation was not found.");
        if (plan.Status == ProposalStatus.Pending)
        {
            await HiringRecommendationCancellation.CancelAsync(db, plan, request.Reason, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await audit.WriteAsync("hiring.recommendation.withdrawn", nameof(WorkforcePlan), plan.Id,
                request.Reason, cancellationToken: cancellationToken);
        }
        return ToRecommendation(plan, []);
    }

    public async Task<HiringWorkflowResponse> StageWorkflowAsync(
        Guid organizationId,
        Guid requestingInstallationId,
        StageHiringWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        await EmployeeActionExpiration.RequireAvailableAsync(db, organizationId, requestingInstallationId, cancellationToken);
        var result = await StageWorkflowCoreAsync(organizationId, requestingInstallationId, request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<HiringWorkflowResponse> StageWorkflowCoreAsync(
        Guid organizationId, Guid requestingInstallationId, StageHiringWorkflowRequest request, CancellationToken cancellationToken)
    {
        var roleTitle = Required(request.RoleTitle, 160, nameof(request.RoleTitle));
        var key = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var existing = await db.StaffingActionProposals.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.RequestingInstallationId == requestingInstallationId &&
            x.IdempotencyKey == key, cancellationToken);
        if (existing is not null) return ToWorkflow(existing);

        var recommendation = await db.WorkforcePlans.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.RecommendationId &&
            x.OrganizationId == organizationId &&
            x.Status == ProposalStatus.Pending &&
            x.FulfilledHeadcount < x.Headcount,
            cancellationToken)
            ?? throw new ArgumentException("The hiring recommendation was not found.");
        var candidateId = ParseCandidateReference(request.CandidateReference);
        if (!ReadIds(recommendation.AssignmentsJson).Contains(candidateId))
            throw new ArgumentException("The selected candidate is not part of this recommendation.");
        var candidate = await db.WorkforceCandidates.AsNoTracking().SingleAsync(x =>
            x.Id == candidateId && x.OrganizationId == organizationId, cancellationToken);
        if (!candidate.IsAvailable) throw new InvalidOperationException("The candidate is no longer available.");
        var reportsToOrganizationUserId = await ResolveApprovedReportsToAsync(
            organizationId,
            recommendation,
            request.ReportsToOrganizationUserId,
            cancellationToken);
        if (!candidate.IsHuman && !reportsToOrganizationUserId.HasValue)
            throw new ArgumentException("A managing employee is required when hiring an agent.");
        if (reportsToOrganizationUserId.HasValue && !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == reportsToOrganizationUserId &&
                x.OrganizationId == organizationId &&
                x.IsActive,
                cancellationToken))
            throw new ArgumentException("The proposed manager does not belong to this organization.");

        var requester = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.AgentInstallationId == requestingInstallationId &&
            x.IsActive,
            cancellationToken) ?? throw new UnauthorizedAccessException(
                "The requesting installation is not an active employee.");
        var owners = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId &&
            x.PermissionLevel == OrganizationPermissionLevel.Owner &&
            x.IsActive).ToListAsync(cancellationToken);
        if (owners.Count == 0)
            throw new InvalidOperationException(
                "The organization has no active owner available to approve this hire.");
        if (!request.ConversationId.HasValue || !request.ChatTurnId.HasValue)
            throw new ArgumentException("A submitted hiring workflow must originate from an owner conversation turn.");
        var conversation = await db.CoreConversations.Include(x => x.Participants).SingleOrDefaultAsync(x =>
            x.Id == request.ConversationId.Value &&
            x.OrganizationId == organizationId &&
            x.ArchivedAt == null,
            cancellationToken) ?? throw new ArgumentException("The hiring workflow conversation was not found.");
        var participantIds = conversation.Participants.Where(x => x.LeftAt == null)
            .Select(x => x.OrganizationUserId).ToHashSet();
        var owner = owners.SingleOrDefault(candidate => participantIds.Contains(candidate.Id))
            ?? throw new UnauthorizedAccessException(
                "The hiring workflow conversation does not include an active organization owner.");
        if (conversation.Kind != ConversationKind.DirectHumanAgent ||
            participantIds.Count != 2 ||
            !participantIds.Contains(requester.Id) ||
            !participantIds.Contains(owner.Id))
            throw new UnauthorizedAccessException(
                "A hiring workflow must be attached to the requesting agent's direct owner conversation.");
        var validTurn = await db.ChatTurns.AsNoTracking().Include(x => x.UserMessage).AnyAsync(x =>
            x.Id == request.ChatTurnId.Value &&
            x.OrganizationId == organizationId &&
            x.ConversationId == conversation.Id &&
            x.TargetAgentOrganizationUserId == requester.Id &&
            x.UserMessage != null &&
            x.UserMessage.SenderOrganizationUserId == owner.Id,
            cancellationToken);
        if (!validTurn)
            throw new UnauthorizedAccessException("The hiring workflow must originate from the current owner turn.");

        var snapshot = await BuildWorkflowSnapshotAsync(candidate, roleTitle, reportsToOrganizationUserId,
            request.RequiredGrants ?? [], cancellationToken, teamId: recommendation.TeamId);
        var now = DateTimeOffset.UtcNow;
        var messageId = Guid.NewGuid();
        var workflow = new StaffingActionProposal
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, WorkforcePlanId = recommendation.Id,
            RequestingInstallationId = requestingInstallationId, IdempotencyKey = key,
            ActionType = "install-and-hire", CandidateSource = candidate.Source,
            CandidateId = request.CandidateReference, PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions),
            Status = ProposalStatus.Pending, CreatedAt = now, SubmittedAt = now,
            ConversationId = conversation.Id, ConversationMessageId = messageId, ChatTurnId = request.ChatTurnId
        };
        db.StaffingActionProposals.Add(workflow);
        db.CoreConversationMessages.Add(new ConversationMessage
        {
            Id = messageId,
            ConversationId = conversation.Id,
            Role = ConversationRole.Assistant,
            Content = $"Approval requested to hire {candidate.DisplayName} as {roleTitle}.",
            CreatedAt = now,
            ChatTurnId = request.ChatTurnId,
            SenderOrganizationUserId = requester.Id,
            CorrelationId = workflow.Id,
            CausationId = request.ChatTurnId,
            DeliveryIntent = CommunicationDeliveryIntent.RequestResponse,
            SourceProvider = ApprovalMessageSource,
            IdempotencyKey = $"hiring-workflow:{workflow.Id:N}"
        });
        conversation.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("hiring.workflow.staged", nameof(StaffingActionProposal), workflow.Id,
            $"Staged {roleTitle} hiring workflow for owner approval.", cancellationToken: cancellationToken);
        return ToWorkflow(workflow);
    }

    public async Task<IReadOnlyList<HiringRecommendationResponse>> ListRecommendationsAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        await RestoreHiredChiefAsync(organizationId, cancellationToken);
        await EmployeeActionExpiration.ReconcileAsync(db, organizationId, cancellationToken);
        var plans = await db.WorkforcePlans.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId && x.Status == ProposalStatus.Pending)
            .OrderBy(x => x.Priority).ThenBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var candidateIds = plans.SelectMany(x => ReadIds(x.AssignmentsJson)).Distinct().ToList();
        var candidates = await db.WorkforceCandidates.AsNoTracking().Where(x => candidateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var installationIds = plans.Select(x => x.RequestingInstallationId).Distinct().ToList();
        var suggestedBy = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.AgentInstallationId.HasValue &&
                        installationIds.Contains(x.AgentInstallationId.Value))
            .ToDictionaryAsync(x => x.AgentInstallationId!.Value, x => x.DisplayName, cancellationToken);
        var sourceIds = plans.Where(x => x.SourceResourceChangeRequestId.HasValue)
            .Select(x => x.SourceResourceChangeRequestId!.Value).Distinct().ToList();
        var sourceRequests = await db.ResourceChangeRequests.AsNoTracking()
            .Where(x => sourceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var people = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        var sourceTeamIds = sourceRequests.Values.Where(x => x.TeamId.HasValue)
            .Select(x => x.TeamId!.Value).Distinct().ToList();
        var sourceTeams = await db.OrganizationTeams.AsNoTracking()
            .Where(x => sourceTeamIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        return await WithHiringModesAsync(plans, plans.Select(plan => ToRecommendation(plan, ReadIds(plan.AssignmentsJson)
            .Where(candidates.ContainsKey).Select(id => candidates[id]).ToList(),
            suggestedBy.GetValueOrDefault(plan.RequestingInstallationId),
            plan.SourceResourceChangeRequestId.HasValue && sourceRequests.TryGetValue(plan.SourceResourceChangeRequestId.Value, out var source)
                ? people.GetValueOrDefault(source.RequesterOrganizationUserId) : null,
            plan.SourceResourceChangeRequestId.HasValue && sourceRequests.TryGetValue(plan.SourceResourceChangeRequestId.Value, out source) && source.TeamId.HasValue
                ? sourceTeams.GetValueOrDefault(source.TeamId.Value) : null,
            plan.SourceResourceChangeRequestId.HasValue && sourceRequests.TryGetValue(plan.SourceResourceChangeRequestId.Value, out source)
                ? people.GetValueOrDefault(source.ManagerOrganizationUserId) : null,
            plan.SourceResourceChangeRequestId.HasValue && sourceRequests.TryGetValue(plan.SourceResourceChangeRequestId.Value, out source) && source.DecidedByOrganizationUserId.HasValue
                ? people.GetValueOrDefault(source.DecidedByOrganizationUserId.Value) : null)).ToList(), cancellationToken);
    }

    public async Task<IReadOnlyList<HiringRecommendationResponse>> ListRecommendationsForInstallationAsync(
        Guid organizationId,
        Guid requestingInstallationId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        await new WorkManagement.WorkItemMutationEngine(db, TimeProvider.System)
            .ReconcileHiringRecommendationsAsync(organizationId, requestingInstallationId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        var plans = await db.WorkforcePlans.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId &&
                x.RequestingInstallationId == requestingInstallationId &&
                x.Status == ProposalStatus.Pending)
            .OrderBy(x => x.Priority).ThenBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var candidateIds = plans.SelectMany(x => ReadIds(x.AssignmentsJson)).Distinct().ToList();
        var candidates = await db.WorkforceCandidates.AsNoTracking().Where(x => candidateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var suggestedBy = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.AgentInstallationId == requestingInstallationId)
            .Select(x => x.DisplayName)
            .FirstOrDefaultAsync(cancellationToken);
        return await WithHiringModesAsync(plans, plans.Select(plan => ToRecommendation(plan, ReadIds(plan.AssignmentsJson)
            .Where(candidates.ContainsKey).Select(id => candidates[id]).ToList(), suggestedBy)).ToList(), cancellationToken);
    }

    public async Task<HiringDashboardResponse> GetDashboardAsync(Guid organizationId, CancellationToken cancellationToken = default)
    {
        var recommendations = await ListRecommendationsAsync(organizationId, cancellationToken);
        var workflows = await db.StaffingActionProposals.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x)
            .ToListAsync(cancellationToken);
        return new(recommendations, workflows.Select(ToWorkflow).ToList())
        {
            ResourceChanges = resourceChanges is null
                ? []
                : await resourceChanges.ListForDashboardAsync(organizationId, cancellationToken)
        };
    }

    public async Task<MarketplaceHirePreviewResponse> PreviewMarketplaceHireAsync(
        Guid organizationId,
        Guid applicationUserId,
        PreviewMarketplaceHireRequest request,
        CancellationToken cancellationToken = default)
    {
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.ApplicationUserId == applicationUserId &&
            x.IsActive,
            cancellationToken);
        if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
            throw new UnauthorizedAccessException("Only an organization owner may review an agent hire.");
        await EmployeeActionExpiration.ReconcileAsync(db, organizationId, cancellationToken);
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        var requestedRoleTitle = Required(request.RoleTitle, 160, nameof(request.RoleTitle));
        var employeeDisplayName = Required(
            request.EmployeeDisplayName,
            160,
            nameof(request.EmployeeDisplayName));
        var key = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        WorkforcePlan? linkedRecommendation = null;
        if (request.RecommendationId.HasValue)
        {
            linkedRecommendation = await db.WorkforcePlans.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.RecommendationId.Value &&
                x.OrganizationId == organizationId &&
                x.Status == ProposalStatus.Pending &&
                x.FulfilledHeadcount < x.Headcount,
                cancellationToken) ?? throw new ArgumentException("The linked hiring recommendation was not found or is already fulfilled.");
            await EmployeeActionExpiration.RequireAvailableAsync(db, organizationId, linkedRecommendation.RequestingInstallationId, cancellationToken);
            if (request.TeamId.HasValue && request.TeamId != linkedRecommendation.TeamId)
                throw new UnauthorizedAccessException("The selected team does not match the linked hiring recommendation.");
        }
        var roleTitle = requestedRoleTitle;
        var approvedTeamId = linkedRecommendation?.TeamId ?? request.TeamId;
        var reportsToOrganizationUserId = await ResolveApprovedReportsToAsync(
            organizationId,
            linkedRecommendation,
            request.ReportsToOrganizationUserId,
            cancellationToken);
        if (!reportsToOrganizationUserId.HasValue)
            throw new ArgumentException("A managing employee is required when hiring an agent.");
        var existing = await db.StaffingActionProposals.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.RequestingInstallationId == Guid.Empty &&
            x.IdempotencyKey == key,
            cancellationToken);
        if (existing is not null)
        {
            var expectedWorkforcePlanId = linkedRecommendation?.Id ?? Guid.Empty;
            if (existing.WorkforcePlanId != expectedWorkforcePlanId)
                throw new InvalidOperationException(
                    "The Marketplace preview idempotency key was already used for another hiring recommendation.");
            var existingCandidateId = ParseCandidateReference(existing.CandidateId);
            var existingCandidate = await db.WorkforceCandidates.AsNoTracking()
                .SingleAsync(x => x.Id == existingCandidateId, cancellationToken);
            return ToMarketplacePreview(existing, existingCandidate);
        }

        var catalog = agentCatalog ?? throw new InvalidOperationException("The agent catalog service is unavailable.");
        var agent = await catalog.ResolveAsync(organizationId, request.AgentReference, cancellationToken)
            ?? throw new ArgumentException("The selected catalog agent could not be resolved.");
        if (linkedRecommendation?.SourceResourceChangeRequestId is { } approvedRequestId &&
            !string.IsNullOrWhiteSpace(linkedRecommendation.RoleKey))
        {
            var approvedRole = await db.ResourceChangeRoles.AsNoTracking().SingleOrDefaultAsync(x =>
                x.ResourceChangeRequestId == approvedRequestId &&
                x.RoleKey == linkedRecommendation.RoleKey && x.IsDesired,
                cancellationToken);
            if (!string.IsNullOrWhiteSpace(approvedRole?.RoleCategoryKey) &&
                !CSweet.Agent.SDK.RoleTaxonomy.SatisfiesRole(
                    agent.RoleCategoryKeys ?? [], approvedRole.RoleCategoryKey))
                throw new ArgumentException($"The selected agent does not declare the approved {approvedRole.RoleCategoryKey} role.");
        }
        if (agent.Availability is not AgentAvailabilityState.AvailableToInstall and
            not AgentAvailabilityState.InstalledEnabled)
            throw new InvalidOperationException("The selected agent is not currently available to hire.");
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == reportsToOrganizationUserId.Value &&
                x.OrganizationId == organizationId &&
                x.IsActive,
                cancellationToken))
            throw new ArgumentException("The proposed manager does not belong to this organization.");

        var candidate = CreateCatalogCandidate(organizationId, agent, linkedRecommendation?.Id);
        db.WorkforceCandidates.Add(candidate);
        var snapshot = await BuildWorkflowSnapshotAsync(
            candidate,
            roleTitle,
            reportsToOrganizationUserId,
            [],
            cancellationToken,
            teamId: approvedTeamId,
            objective: linkedRecommendation?.Objective ?? $"Hire {roleTitle} through Marketplace.",
            employeeDisplayName: employeeDisplayName);
        var now = DateTimeOffset.UtcNow;
        var workflow = new StaffingActionProposal
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkforcePlanId = linkedRecommendation?.Id ?? Guid.Empty,
            RequestingInstallationId = Guid.Empty,
            IdempotencyKey = key,
            ActionType = "marketplace-install-and-hire",
            CandidateSource = candidate.Source,
            CandidateId = CandidateReference(candidate.Id),
            PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions),
            Status = ProposalStatus.Pending,
            CreatedAt = now
        };
        if (request.SupersedesWorkflowId.HasValue)
        {
            var superseded = await db.StaffingActionProposals.SingleOrDefaultAsync(x =>
                x.Id == request.SupersedesWorkflowId.Value &&
                x.OrganizationId == organizationId &&
                x.RequestingInstallationId == Guid.Empty &&
                x.SubmittedAt == null &&
                x.Status == ProposalStatus.Pending,
                cancellationToken);
            if (superseded is not null)
            {
                superseded.Status = ProposalStatus.Cancelled;
                superseded.DecidedByOrganizationUserId = owner.Id;
                superseded.DecisionComment = "Superseded by an updated Marketplace review.";
                superseded.DecidedAt = now;
            }
        }
        db.StaffingActionProposals.Add(workflow);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        await audit.WriteAsync("hiring.marketplace.previewed", nameof(StaffingActionProposal), workflow.Id,
            $"Prepared an immutable Marketplace review for {employeeDisplayName} ({agent.Name}) as {roleTitle}.",
            cancellationToken: cancellationToken);
        return ToMarketplacePreview(workflow, candidate);
    }

    Task<MarketplaceHirePreviewResponse> IAgentHireOrchestrator.PreviewAsync(
        Guid organizationId,
        Guid applicationUserId,
        PreviewMarketplaceHireRequest request,
        CancellationToken cancellationToken) =>
        PreviewMarketplaceHireAsync(organizationId, applicationUserId, request, cancellationToken);

    Task<AgentHireOperationResponse?> IAgentHireOrchestrator.ConfirmAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        ConfirmHiringWorkflowRequest request,
        CancellationToken cancellationToken) =>
        StartAsync(organizationId, workflowId, applicationUserId, request, cancellationToken);

    public async Task<AgentHireOperationResponse?> StartAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        ConfirmHiringWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        var owner = await RequireOwnerAsync(organizationId, applicationUserId, cancellationToken);
        var existing = await db.AgentHireOperations.SingleOrDefaultAsync(
            x => x.WorkflowId == workflowId && x.OrganizationId == organizationId,
            cancellationToken);
        if (existing is not null && existing.Status is not (AgentHireOperationStatus.AwaitingConfirmation or AgentHireOperationStatus.Failed))
            return await ToOperationAsync(existing, cancellationToken);

        try
        {
            var completed = await ConfirmWorkflowAsync(
                organizationId, workflowId, applicationUserId, request, cancellationToken);
            if (completed is null) return null;
            var operation = existing ?? NewOperation(workflowId, organizationId, owner.Id);
            operation.InitiatedByOrganizationUserId = owner.Id;
            operation.Status = completed.ResultAgentRequiresSetup
                ? AgentHireOperationStatus.NeedsSetup
                : AgentHireOperationStatus.Succeeded;
            operation.CompletedAt = DateTimeOffset.UtcNow;
            operation.UpdatedAt = operation.CompletedAt.Value;
            operation.Error = null;
            if (existing is null) db.AgentHireOperations.Add(operation);
            QueueOperationChanged(operation);
            await db.SaveChangesAsync(cancellationToken);
            return await ToOperationAsync(operation, cancellationToken);
        }
        catch (AgentDefinitionBuildPendingException pending)
        {
            var workflow = await db.StaffingActionProposals.SingleAsync(
                x => x.Id == workflowId && x.OrganizationId == organizationId,
                cancellationToken);
            workflow.ApprovedByOrganizationUserId = owner.Id;
            var operation = existing ?? NewOperation(workflowId, organizationId, owner.Id);
            operation.InitiatedByOrganizationUserId = owner.Id;
            operation.AgentDefinitionId = pending.DefinitionId;
            operation.Status = AgentHireOperationStatus.Building;
            operation.Error = null;
            operation.DismissedAt = null;
            operation.UpdatedAt = DateTimeOffset.UtcNow;
            if (existing is null) db.AgentHireOperations.Add(operation);
            QueueOperationChanged(operation);
            await db.SaveChangesAsync(cancellationToken);
            return await ToOperationAsync(operation, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<AgentHireOperationResponse>> ListForUserAsync(
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var ownerIds = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.ApplicationUserId == applicationUserId && x.IsActive &&
                        x.PermissionLevel == OrganizationPermissionLevel.Owner)
            .Select(x => new { x.Id, x.OrganizationId })
            .ToListAsync(cancellationToken);
        if (ownerIds.Count == 0) return [];

        await ReconcileInterruptedMarketplaceHiresAsync(ownerIds.Select(x => x.OrganizationId).ToHashSet(), cancellationToken);
        var organizationIds = ownerIds.Select(x => x.OrganizationId).ToHashSet();
        var actorIds = ownerIds.Select(x => x.Id).ToHashSet();
        var operations = await db.AgentHireOperations.AsNoTracking()
            .Where(x => organizationIds.Contains(x.OrganizationId) && x.DismissedAt == null &&
                        (!x.InitiatedByOrganizationUserId.HasValue || actorIds.Contains(x.InitiatedByOrganizationUserId.Value)))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        var responses = new List<AgentHireOperationResponse>(operations.Count);
        foreach (var operation in operations)
            responses.Add(await ToOperationAsync(operation, cancellationToken));
        return responses;
    }

    public async Task<AgentHireOperationResponse?> GetForUserAsync(
        Guid operationId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var operation = await AuthorizedOperationAsync(operationId, applicationUserId, cancellationToken);
        return operation is null ? null : await ToOperationAsync(operation, cancellationToken);
    }

    public async Task<AgentHireOperationResponse?> RetryAsync(
        Guid operationId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var operation = await AuthorizedOperationAsync(operationId, applicationUserId, cancellationToken);
        if (operation is null) return null;
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(operation.OrganizationId, cancellationToken);
        if (db.Database.IsRelational()) await db.Entry(operation).ReloadAsync(cancellationToken);
        if (operation.Status is not (AgentHireOperationStatus.Failed or AgentHireOperationStatus.AwaitingConfirmation))
            throw new InvalidOperationException("Only failed or interrupted agent hires can be retried.");

        var owner = await RequireOwnerAsync(operation.OrganizationId, applicationUserId, cancellationToken);
        operation.InitiatedByOrganizationUserId = owner.Id;
        operation.RetryCount++;
        operation.Error = null;
        operation.DismissedAt = null;
        operation.CompletedAt = null;
        operation.UpdatedAt = DateTimeOffset.UtcNow;
        if (operation.AgentDefinitionId.HasValue && agentDefinitions is not null)
        {
            var definition = await agentDefinitions.GetAsync(operation.AgentDefinitionId.Value, cancellationToken);
            if (definition?.Build?.Status is "Failed" or "Cancelled")
                definition = await agentDefinitions.RetryBuildAsync(operation.AgentDefinitionId.Value, cancellationToken);
            operation.Status = definition?.IsAvailableForHire == true
                ? AgentHireOperationStatus.Queued
                : AgentHireOperationStatus.Building;
        }
        else
        {
            operation.Status = AgentHireOperationStatus.Queued;
        }
        QueueOperationChanged(operation);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await ToOperationAsync(operation, cancellationToken);
    }

    public async Task<AgentHireOperationResponse?> DismissAsync(
        Guid operationId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var operation = await AuthorizedOperationAsync(operationId, applicationUserId, cancellationToken);
        if (operation is null) return null;
        if (operation.Status is not (AgentHireOperationStatus.Succeeded or AgentHireOperationStatus.NeedsSetup or AgentHireOperationStatus.Failed or AgentHireOperationStatus.Cancelled))
            throw new InvalidOperationException("An active agent hire cannot be dismissed.");
        operation.DismissedAt = DateTimeOffset.UtcNow;
        operation.UpdatedAt = operation.DismissedAt.Value;
        QueueOperationChanged(operation);
        await db.SaveChangesAsync(cancellationToken);
        return await ToOperationAsync(operation, cancellationToken);
    }

    public async Task<bool> ProcessNextAsync(string leaseOwner, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var candidateId = await db.AgentHireOperations.AsNoTracking()
            .Where(x => x.DismissedAt == null &&
                        (x.Status == AgentHireOperationStatus.Queued ||
                         x.Status == AgentHireOperationStatus.Building ||
                         x.Status == AgentHireOperationStatus.CompletingHire) &&
                        (!x.LeaseUntil.HasValue || x.LeaseUntil < now))
            .OrderBy(x => x.CreatedAt)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (!candidateId.HasValue) return false;

        AgentHireOperation? operation;
        if (db.Database.IsRelational())
        {
            var claimed = await db.AgentHireOperations
                .Where(x => x.Id == candidateId.Value &&
                    (x.Status == AgentHireOperationStatus.Queued || x.Status == AgentHireOperationStatus.Building || x.Status == AgentHireOperationStatus.CompletingHire) &&
                    (!x.LeaseUntil.HasValue || x.LeaseUntil < now))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.LeaseOwner, leaseOwner)
                    .SetProperty(x => x.LeaseUntil, now.AddMinutes(2)), cancellationToken);
            if (claimed == 0) return true;
            operation = await db.AgentHireOperations.SingleAsync(x => x.Id == candidateId.Value, cancellationToken);
        }
        else
        {
            operation = await db.AgentHireOperations.SingleAsync(x => x.Id == candidateId.Value, cancellationToken);
            operation.LeaseOwner = leaseOwner;
            operation.LeaseUntil = now.AddMinutes(2);
            await db.SaveChangesAsync(cancellationToken);
        }

        var completedAtomically = false;
        var originalStatus = operation.Status;
        var originalError = operation.Error;
        try
        {
            if (!operation.AgentDefinitionId.HasValue || agentDefinitions is null)
                throw new InvalidOperationException("The imported agent definition could not be found.");
            var definition = await agentDefinitions.GetAsync(operation.AgentDefinitionId.Value, cancellationToken)
                ?? throw new InvalidOperationException("The imported agent definition could not be found.");
            if (definition.Build?.Status is "Failed" or "Cancelled" || definition.Status == AgentDefinitionStatus.BuildFailed.ToString())
            {
                operation.Status = AgentHireOperationStatus.Failed;
                operation.Error = BuildFailure(definition);
                operation.CompletedAt = DateTimeOffset.UtcNow;
            }
            else if (!definition.IsAvailableForHire &&
                     (definition.Build?.Status == "Succeeded" ||
                      definition.Status == AgentDefinitionStatus.NeedsConfiguration.ToString()))
            {
                operation.Status = AgentHireOperationStatus.Failed;
                operation.Error = $"The {definition.AgentName} build completed, but its required defaults are incomplete.";
                operation.CompletedAt = DateTimeOffset.UtcNow;
            }
            else if (!definition.IsAvailableForHire)
            {
                operation.Status = AgentHireOperationStatus.Building;
            }
            else
            {
                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                await LockHiringOrganizationAsync(operation.OrganizationId, cancellationToken);
                await db.Entry(operation).ReloadAsync(cancellationToken);
                if (operation.Status == AgentHireOperationStatus.Cancelled) return true;
                operation.Status = AgentHireOperationStatus.CompletingHire;
                operation.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(
                    x => x.Id == operation.InitiatedByOrganizationUserId && x.ApplicationUserId.HasValue,
                    cancellationToken);
                var workerWorkflow = await db.StaffingActionProposals.AsNoTracking().SingleAsync(x => x.Id == operation.WorkflowId, cancellationToken);
                _executingDelegation = workerWorkflow.DelegatedInstallationId.HasValue;
                var completed = await ConfirmWorkflowAsync(
                    operation.OrganizationId,
                    operation.WorkflowId,
                    owner.ApplicationUserId!.Value,
                    new ConfirmHiringWorkflowRequest($"agent-hire-worker:{operation.Id:D}"),
                    cancellationToken) ?? throw new InvalidOperationException("The hiring workflow no longer exists.");
                operation.Status = completed.ResultAgentRequiresSetup
                    ? AgentHireOperationStatus.NeedsSetup
                    : AgentHireOperationStatus.Succeeded;
                operation.Error = null;
                operation.CompletedAt = DateTimeOffset.UtcNow;
                operation.LeaseOwner = null;
                operation.LeaseUntil = null;
                operation.UpdatedAt = operation.CompletedAt.Value;
                QueueOperationChanged(operation);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                _executingDelegation = false;
                completedAtomically = true;
            }
        }
        catch (AgentDefinitionBuildPendingException pending)
        {
            operation.AgentDefinitionId = pending.DefinitionId;
            operation.Status = AgentHireOperationStatus.Building;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            operation.Status = AgentHireOperationStatus.Failed;
            operation.Error = exception.Message;
            operation.CompletedAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            _executingDelegation = false;
            if (!completedAtomically)
            {
                await using var settlement = db.Database.IsRelational() && db.Database.CurrentTransaction is null
                    ? await db.Database.BeginTransactionAsync(CancellationToken.None) : null;
                await LockHiringOrganizationAsync(operation.OrganizationId, CancellationToken.None);
                var cancelled = await db.AgentHireOperations.AsNoTracking().AnyAsync(x =>
                    x.Id == operation.Id && x.Status == AgentHireOperationStatus.Cancelled, CancellationToken.None);
                if (cancelled)
                    await db.Entry(operation).ReloadAsync(CancellationToken.None);
                else
                {
                    operation.LeaseOwner = null;
                    operation.LeaseUntil = null;
                    operation.UpdatedAt = DateTimeOffset.UtcNow;
                    if (operation.Status != originalStatus || !string.Equals(operation.Error, originalError, StringComparison.Ordinal))
                        QueueOperationChanged(operation);
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                if (settlement is not null) await settlement.CommitAsync(CancellationToken.None);
            }
        }
        if (completedAtomically)
        {
            var finished = await db.StaffingActionProposals.AsNoTracking().SingleAsync(x => x.Id == operation.WorkflowId, cancellationToken);
            if (finished.DelegatedInstallationId is Guid chiefId && await db.WorkforcePlans.AnyAsync(x => x.Id == finished.WorkforcePlanId && x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount, cancellationToken))
            {
                try { _ = await SubmitDelegatedAsync(operation.OrganizationId, chiefId, finished.WorkforcePlanId, cancellationToken); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                { logger?.LogWarning(exception, "Remaining automatic hiring slots require review for recommendation {RecommendationId}.", finished.WorkforcePlanId); }
            }
        }
        return true;
    }

    public Task<HiringWorkflowResponse?> ConfirmWorkflowAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        ConfirmHiringWorkflowRequest request,
        CancellationToken cancellationToken = default) =>
        DecideWorkflowAsync(
            organizationId,
            workflowId,
            applicationUserId,
            new DecideHiringWorkflowRequest(
                HiringWorkflowDecisionKinds.Approve,
                null,
                request.IdempotencyKey)
            {
                ConfigurationSettings = request.ConfigurationSettings
            },
            cancellationToken);

    public async Task<HiringWorkflowResponse?> DecideWorkflowAsync(Guid organizationId, Guid workflowId,
        Guid applicationUserId, DecideHiringWorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await EmployeeActionExpiration.ReconcileAsync(db, organizationId, cancellationToken);
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockHiringOrganizationAsync(organizationId, cancellationToken);
        try
        {
            var result = await DecideWorkflowCoreAsync(organizationId, workflowId, applicationUserId, request, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (AgentDefinitionBuildPendingException)
        {
            // The immutable package/definition snapshot must survive the asynchronous build wait.
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            throw;
        }
    }

    private async Task<HiringWorkflowResponse?> DecideWorkflowCoreAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        DecideHiringWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        _ = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var decision = Required(request.Decision, 16, nameof(request.Decision));
        if (decision is not HiringWorkflowDecisionKinds.Approve and not HiringWorkflowDecisionKinds.Reject)
            throw new ArgumentException("A hiring workflow decision must be Approve or Reject.");

        DateTimeOffset? relationalClaimedAt = null;
        Guid? claimingOwnerId = null;
        try
        {
            if (db.Database.IsRelational())
            {
                var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.OrganizationId == organizationId &&
                    x.ApplicationUserId == applicationUserId &&
                    x.IsActive,
                    cancellationToken);
                if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
                    throw new UnauthorizedAccessException("Only an organization owner may decide a hiring workflow.");
                var claimedAt = DateTimeOffset.UtcNow;
                var claimed = await db.StaffingActionProposals
                    .Where(x => x.Id == workflowId &&
                                x.OrganizationId == organizationId &&
                                x.Status == ProposalStatus.Pending &&
                                x.DecidedAt == null)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.DecidedByOrganizationUserId, owner.Id)
                        .SetProperty(x => x.DecidedAt, claimedAt), cancellationToken);
                if (claimed == 0)
                {
                    var current = await db.StaffingActionProposals.AsNoTracking().SingleOrDefaultAsync(x =>
                        x.Id == workflowId && x.OrganizationId == organizationId, cancellationToken);
                    if (current is null) return null;
                    if ((decision == HiringWorkflowDecisionKinds.Approve && current.Status == ProposalStatus.Approved) ||
                        (decision == HiringWorkflowDecisionKinds.Reject && current.Status == ProposalStatus.Rejected))
                        return ToWorkflow(current);
                    throw new InvalidOperationException(
                        current.Status == ProposalStatus.Pending
                            ? "The hiring workflow is already being decided."
                            : "The hiring workflow is no longer pending.");
                }
                relationalClaimedAt = claimedAt;
                claimingOwnerId = owner.Id;
            }
            if (decision == HiringWorkflowDecisionKinds.Reject)
                return await RejectWorkflowCoreAsync(
                    organizationId, workflowId, applicationUserId, request.Comment, cancellationToken);
            return await ConfirmWorkflowCoreAsync(
                organizationId,
                workflowId,
                applicationUserId,
                new ConfirmHiringWorkflowRequest(request.IdempotencyKey)
                {
                    ConfigurationSettings = request.ConfigurationSettings
                },
                cancellationToken);
        }
        catch
        {
            if (relationalClaimedAt.HasValue && claimingOwnerId.HasValue)
            {
                try
                {
                    await db.StaffingActionProposals
                        .Where(x => x.Id == workflowId &&
                                    x.OrganizationId == organizationId &&
                                    x.Status == ProposalStatus.Pending &&
                                    x.DecidedByOrganizationUserId == claimingOwnerId &&
                                    x.DecidedAt == relationalClaimedAt)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(x => x.DecidedByOrganizationUserId, (Guid?)null)
                            .SetProperty(x => x.DecidedAt, (DateTimeOffset?)null), CancellationToken.None);
                }
                catch
                {
                    // Preserve the actionable decision failure if the best-effort claim release also fails.
                }
            }
            throw;
        }
    }

    private async Task<HiringWorkflowResponse?> ConfirmWorkflowCoreAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        ConfirmHiringWorkflowRequest request,
        CancellationToken cancellationToken)
    {
        _ = Required(request.IdempotencyKey, 160, nameof(request.IdempotencyKey));
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == applicationUserId && x.IsActive,
            cancellationToken);
        if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
            throw new UnauthorizedAccessException("Only an organization owner may approve a hiring workflow.");
        var workflow = await db.StaffingActionProposals.SingleOrDefaultAsync(x =>
            x.Id == workflowId && x.OrganizationId == organizationId, cancellationToken);
        if (workflow is null) return null;
        if (db.Database.IsRelational()) await db.Entry(workflow).ReloadAsync(cancellationToken);
        if (workflow.Status == ProposalStatus.Approved) return ToWorkflow(workflow);
        if (workflow.Status != ProposalStatus.Pending)
            throw new InvalidOperationException("The hiring workflow is no longer pending.");

        if (workflow.RequestingInstallationId != Guid.Empty)
            await EmployeeActionExpiration.RequireAvailableAsync(db, organizationId, workflow.RequestingInstallationId, cancellationToken);

        if (workflow.DelegatedInstallationId.HasValue)
        {
            if (_executingDelegation) await ValidateDelegationAsync(workflow, cancellationToken);
            else workflow.DelegatedInstallationId = null; // Explicit owner confirmation replaces delegation.
        }
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The hiring workflow snapshot is invalid.");
        var candidateId = ParseCandidateReference(workflow.CandidateId);
        var candidate = await db.WorkforceCandidates.SingleAsync(x => x.Id == candidateId &&
            x.OrganizationId == organizationId, cancellationToken);
        if (workflow.ActionType == "marketplace-install-and-hire")
            await ValidateMarketplaceRecommendationRoleAsync(candidate, snapshot, cancellationToken);
        if (workflow.WorkforcePlanId != Guid.Empty)
        {
            var livePlan = await db.WorkforcePlans.AsNoTracking().SingleAsync(x => x.Id == workflow.WorkforcePlanId && x.OrganizationId == organizationId, cancellationToken);
            await EmployeeActionExpiration.RequireAvailableAsync(db, organizationId, livePlan.RequestingInstallationId, cancellationToken);
            if (livePlan.AssignAsProjectManager != snapshot.AssignAsProjectManager || livePlan.WorkstreamId != snapshot.WorkstreamId)
                throw new InvalidOperationException("The reviewed project-assignment intent changed. Review the hire again.");
            if (livePlan.Status != ProposalStatus.Pending || livePlan.FulfilledHeadcount >= livePlan.Headcount)
                throw new InvalidOperationException("The hiring recommendation is withdrawn or already fulfilled.");
            if (livePlan.AssignAsProjectManager)
                await RequireImportedManagerTargetAsync(organizationId, livePlan.WorkstreamId, livePlan.RoleKey, cancellationToken);
            if (livePlan.SourceResourceChangeRequestId is Guid sourcePlanId)
            {
                if (await HasStaffingMatchAsync(livePlan, cancellationToken))
                    throw new InvalidOperationException("Review the available employee in Needs Attention before hiring another person for this role.");
                var approval = await ResolveHiringApprovalAsync(livePlan, cancellationToken);
                var approvedRole = approval?.Roles.SingleOrDefault(x => x.RoleKey == livePlan.RoleKey && x.IsDesired)
                    ?? throw new InvalidOperationException(UnavailableHiringRole);
                var fulfilledSeats = await db.WorkforcePlans.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
                    x.SourceResourceChangeRequestId == sourcePlanId && x.RoleKey == livePlan.RoleKey).SumAsync(x => x.FulfilledHeadcount, cancellationToken);
                var previousHeadcount = await db.ResourceChangeRoles.AsNoTracking().Where(x =>
                    x.ResourceChangeRequestId == sourcePlanId && x.RoleKey == livePlan.RoleKey && !x.IsDesired)
                    .Select(x => (int?)x.Headcount).SingleOrDefaultAsync(cancellationToken) ?? 0;
                // The lineage check caps cumulative hires at today's total. A later
                // increase must not enlarge the original recommendation's authority.
                var originalHeadcount = approval!.Id == sourcePlanId ? approvedRole.Headcount :
                    await db.ResourceChangeRoles.Where(x => x.ResourceChangeRequestId == sourcePlanId &&
                        x.RoleKey == livePlan.RoleKey && x.IsDesired).Select(x => x.Headcount).SingleAsync(cancellationToken);
                var approvedNewSeats = Math.Max(0, originalHeadcount - previousHeadcount);
                if (fulfilledSeats >= approvedNewSeats || livePlan.Headcount > approvedNewSeats)
                    throw new InvalidOperationException("The hire exceeds the approved role headcount.");
                var approvedReportsTo = approvedRole.ReportsToOrganizationUserId ?? snapshot.ReportsToOrganizationUserId;
                if (snapshot.TeamId != livePlan.TeamId || approvedRole.TeamId != livePlan.TeamId ||
                    approvedReportsTo != snapshot.ReportsToOrganizationUserId)
                    throw new InvalidOperationException("The approved team or reporting manager changed; create a new review.");
                if (approvedRole.HumanRequired && !candidate.IsHuman ||
                    !SatisfiesHiringCapabilities(ReadStrings(approvedRole.RequiredCapabilitiesJson), candidate, snapshot))
                    throw new InvalidOperationException("The candidate no longer satisfies the approved role requirements.");
            }
        }
        (Guid UserId, Guid InstallationId)? existingMarketplaceHire = null;
        if (workflow.ActionType == "marketplace-install-and-hire" && snapshot.EmbeddedAgent?.DefinitionId is Guid definitionId)
            existingMarketplaceHire = await FindExistingMarketplaceHireAsync(workflow, snapshot, definitionId, cancellationToken);
        if (!existingMarketplaceHire.HasValue)
            await RevalidateAsync(organizationId, candidate, snapshot, workflowId, cancellationToken);

        var role = await db.CoreRoles.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.Name == snapshot.RoleTitle, cancellationToken);
        if (role is null)
        {
            var now = DateTimeOffset.UtcNow;
            role = new Role { Id = Guid.NewGuid(), OrganizationId = organizationId, Name = snapshot.RoleTitle,
                Description = $"Approved through hiring workflow {workflow.Id}.", AuthorityLevel = AuthorityLevel.ExecutionWithApproval,
                CreatedAt = now, UpdatedAt = now };
            db.CoreRoles.Add(role);
            await db.SaveChangesAsync(cancellationToken);
        }

        Guid resultUserId;
        if (existingMarketplaceHire.HasValue)
        {
            resultUserId = existingMarketplaceHire.Value.UserId;
            snapshot = snapshot with { EmbeddedAgent = snapshot.EmbeddedAgent! with
            {
                InstallationId = existingMarketplaceHire.Value.InstallationId
            } };
            workflow.PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions);
            goto CompleteWorkflow;
        }
        if (candidate.Source == "CurrentStaff")
        {
            var workerId = Guid.Parse(candidate.ExternalCandidateId);
            var employee = await db.CoreOrganizationUsers.SingleAsync(x => x.OrganizationId == organizationId &&
                x.WorkerId == workerId && x.IsActive, cancellationToken);
            employee.RoleId = role.Id;
            if (snapshot.WorkstreamId.HasValue && !await db.Responsibilities.AnyAsync(x =>
                    x.OrganizationUserId == employee.Id && x.WorkstreamId == snapshot.WorkstreamId && x.Status == "Active",
                    cancellationToken))
                db.Responsibilities.Add(new Responsibility { Id = Guid.NewGuid(), OrganizationId = organizationId,
                    OrganizationUserId = employee.Id, WorkstreamId = snapshot.WorkstreamId, Title = snapshot.RoleTitle,
                    Outcome = snapshot.Objective, Status = "Active" });
            await db.SaveChangesAsync(cancellationToken);
            resultUserId = employee.Id;
        }
        else if (candidate.Source == "InstalledPlugin" && snapshot.EmbeddedAgent is null)
        {
            var installationId = Guid.Parse(candidate.ExternalCandidateId);
            var existingEmployee = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
                x.OrganizationId == organizationId && x.AgentInstallationId == installationId && x.IsActive,
                cancellationToken);
            if (existingEmployee is not null)
            {
                resultUserId = existingEmployee.Id;
                goto CompleteWorkflow;
            }
            var result = await organizationUsers.CreateAsync(organizationId, new CreateOrganizationUserRequest(
                ResolveEmployeeDisplayName(snapshot, candidate.DisplayName),
                null,
                (int)OrganizationPermissionLevel.Contributor,
                (int)EmployeeType.Agent,
                role.Id, null, snapshot.ReportsToOrganizationUserId, AgentInstallationId: installationId)
                { RoleCategoryKey = snapshot.RoleCategoryKey },
                cancellationToken, applicationUserId,
                workflow.ActionType == "marketplace-install-and-hire" ? "Marketplace" : "HiringWorkflow");
            if (!result.Succeeded || result.OrganizationUser is null)
                throw new InvalidOperationException(result.Message);
            resultUserId = result.OrganizationUser.Id;
        }
        else if (IsInstallableAgentCatalogSource(candidate.Source) ||
                 candidate.Source == "InstalledPlugin" && snapshot.EmbeddedAgent is not null)
        {
            var embedded = snapshot.EmbeddedAgent
                ?? throw new InvalidOperationException("The catalog agent definition snapshot is missing.");
            // Keep the approved employee settings durable while an imported package builds.
            embedded = embedded with { ConfigurationSettings = embedded.ConfigurationSettings ?? request.ConfigurationSettings };
            var definitionService = agentDefinitions
                ?? throw new InvalidOperationException("The agent definition service is unavailable.");
            AgentDefinitionResponse definition;
            if (embedded.DefinitionId.HasValue)
            {
                definition = await definitionService.GetAsync(embedded.DefinitionId.Value, cancellationToken)
                    ?? throw new InvalidOperationException("The approved catalog agent definition no longer exists.");
                if (definition.PackageVersionId != embedded.ImportId)
                    throw new InvalidOperationException("The installed agent version changed; open a new hiring review to use the currently approved package.");
            }
            else
            {
                definition = await definitionService.ImportAsync(
                    embedded.ImportId,
                    new InstallAgentRequest(
                        organizationId.ToString("D"),
                        embedded.ActivationMode,
                        300,
                        "Skip",
                        embedded.ProvidedCapabilities,
                        embedded.Subscriptions,
                        embedded.Publications,
                        [],
                        embedded.NetworkAccess,
                        86_400,
                        1024,
                        100)
                    {
                        GrantedRequestedCapabilities = embedded.RequestedCapabilities,
                        PluginScope = "Organization",
                        ConfigurationSettings = embedded.ConfigurationSettings,
                        ReuseExistingDefinition = true
                    },
                    cancellationToken);
                embedded = embedded with { DefinitionId = definition.Id };
                snapshot = snapshot with { EmbeddedAgent = embedded };
                workflow.PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions);
                await db.SaveChangesAsync(cancellationToken);
            }
            if (!definition.IsAvailableForHire)
            {
                if (string.Equals(definition.Status, AgentDefinitionStatus.Building.ToString(), StringComparison.Ordinal))
                {
                    throw new AgentDefinitionBuildPendingException(
                        definition.Id,
                        $"{definition.AgentName} is building. The hire will continue automatically when the build finishes.");
                }

                if (string.Equals(definition.Status, AgentDefinitionStatus.BuildFailed.ToString(), StringComparison.Ordinal) ||
                    definition.Build?.Status is nameof(AgentBuildStatus.Failed) or nameof(AgentBuildStatus.Cancelled))
                {
                    var failedStep = definition.Build?.Steps?.FirstOrDefault(step =>
                        step.Status is nameof(AgentBuildStatus.Failed) or nameof(AgentBuildStatus.Cancelled) ||
                        !string.IsNullOrWhiteSpace(step.Error));
                    throw new InvalidOperationException(
                        failedStep?.Error ?? definition.Build?.FailureMessage ??
                        $"The {definition.AgentName} build did not complete.");
                }

                throw new InvalidOperationException(
                    $"The {definition.AgentName} build completed, but its required defaults are incomplete.");
            }
            var result = await organizationUsers.CreateAsync(organizationId, new CreateOrganizationUserRequest(
                    ResolveEmployeeDisplayName(snapshot, definition.AgentName),
                    null,
                    (int)OrganizationPermissionLevel.Contributor,
                    (int)EmployeeType.Agent,
                    role.Id,
                    null,
                    snapshot.ReportsToOrganizationUserId,
                    AgentDefinitionId: definition.Id)
                {
                    RoleCategoryKey = snapshot.RoleCategoryKey,
                    ConfigurationOverrides = embedded.ConfigurationSettings
                },
                cancellationToken,
                applicationUserId,
                workflow.ActionType == "marketplace-install-and-hire" ? "Marketplace" : "HiringWorkflow");
            if (!result.Succeeded || result.OrganizationUser is null)
                throw new InvalidOperationException(result.Message);
            resultUserId = result.OrganizationUser.Id;
            embedded = embedded with
            {
                DefinitionId = definition.Id,
                InstallationId = result.OrganizationUser.AgentInstallationId
            };
            snapshot = snapshot with { EmbeddedAgent = embedded };
            workflow.PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions);
        }
        else
        {
            throw new InvalidOperationException("This candidate source cannot be hired until its installation or provider engagement succeeds.");
        }

CompleteWorkflow:
        WorkforcePlan? fulfilledPlan = null;
        if (workflow.WorkforcePlanId != Guid.Empty)
        {
            fulfilledPlan = await db.WorkforcePlans.SingleAsync(x =>
                x.Id == workflow.WorkforcePlanId && x.OrganizationId == organizationId,
                cancellationToken);
            if (fulfilledPlan.Status != ProposalStatus.Pending ||
                fulfilledPlan.FulfilledHeadcount >= fulfilledPlan.Headcount)
                throw new InvalidOperationException("The linked hiring recommendation is already fulfilled.");
            if (await db.HiringRecommendationFulfillments.AsNoTracking().AnyAsync(x =>
                    x.WorkforcePlanId == fulfilledPlan.Id &&
                    x.ResultOrganizationUserId == resultUserId,
                    cancellationToken))
                throw new InvalidOperationException("This employee already fulfills the linked hiring recommendation.");
        }
        if (snapshot.TeamId.HasValue)
        {
            var teamService = teams
                ?? throw new InvalidOperationException("Team management is unavailable for this hire.");
            await teamService.AssignFromWorkflowAsync(
                organizationId,
                snapshot.TeamId.Value,
                resultUserId,
                role.Id,
                "HiringWorkflow",
                workflow.Id,
                cancellationToken);
        }
        workflow.Status = ProposalStatus.Approved;
        workflow.ApprovedByOrganizationUserId = owner.Id;
        workflow.DecidedByOrganizationUserId = owner.Id;
        workflow.ResultOrganizationUserId = resultUserId;
        workflow.DecidedAt = DateTimeOffset.UtcNow;
        var recommendationCompleted = false;
        if (fulfilledPlan is not null)
        {
            recommendationCompleted = await RecordRecommendationFulfillmentAsync(
                fulfilledPlan,
                resultUserId,
                workflow.Id,
                "HiringWorkflow",
                $"workflow:{workflow.Id:N}",
                workflow.DecidedAt.Value,
                cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("hiring.workflow.approved", nameof(StaffingActionProposal), workflow.Id,
            $"Owner approved and completed the {snapshot.RoleTitle} workflow.", cancellationToken: cancellationToken);
        if (snapshot.AssignAsProjectManager && snapshot.WorkstreamId is { } importedProjectId)
            await AssignImportedProjectManagerAsync(organizationId, importedProjectId, resultUserId, cancellationToken);
        await TryAutoAssignChiefOfStaffAsync(organizationId, resultUserId, snapshot.RoleTitle, cancellationToken);
        if (fulfilledPlan is not null)
            await audit.WriteAsync(
                recommendationCompleted ? "hiring.recommendation.fulfilled" : "hiring.recommendation.progressed",
                nameof(WorkforcePlan),
                fulfilledPlan.Id,
                $"Recorded employee {resultUserId:D} for {fulfilledPlan.Title} ({fulfilledPlan.FulfilledHeadcount}/{fulfilledPlan.Headcount}).",
                cancellationToken: cancellationToken);
        return ToWorkflow(workflow);
    }

    private async Task TryAutoAssignChiefOfStaffAsync(
        Guid organizationId,
        Guid resultUserId,
        string roleTitle,
        CancellationToken cancellationToken)
    {
        if (businessOnboarding is null || !IsChiefOfStaffRole(roleTitle))
            return;
        var hasChief = await db.LeadershipAssignments.AsNoTracking().AnyAsync(x =>
            x.OrganizationId == organizationId && x.PositionKey == "chief-of-staff" && x.EndsAt == null &&
            db.CoreOrganizationUsers.Any(employee => employee.Id == x.OrganizationUserId &&
                employee.OrganizationId == organizationId && employee.IsActive && employee.ArchivedAt == null),
            cancellationToken);
        if (hasChief)
            return;
        var employee = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == resultUserId && x.OrganizationId == organizationId && x.IsActive,
            cancellationToken);
        if (employee?.AgentInstallationId is null)
            return;
        var chiefResult = await businessOnboarding.AssignExistingChiefAsync(
            organizationId,
            resultUserId,
            cancellationToken);
        if (!chiefResult.Succeeded)
            throw new InvalidOperationException(
                chiefResult.Message ?? "The hired Chief of Staff could not be assigned to organization leadership.");
        await audit.WriteAsync("leadership_assignment.auto_created", nameof(OrganizationUser), resultUserId,
            $"Auto-assigned '{roleTitle}' hire as Chief of Staff.", cancellationToken: cancellationToken);
    }

    private static bool IsChiefOfStaffRole(string? roleTitle) =>
        !string.IsNullOrWhiteSpace(roleTitle) &&
        (string.Equals(roleTitle.Trim(), "Chief of Staff", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(NormalizeRoleKey(roleTitle), "chief-of-staff", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeRoleKey(string value)
    {
        var trimmed = value.Trim().ToLowerInvariant();
        var builder = new System.Text.StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
            builder.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        return System.Text.RegularExpressions.Regex.Replace(builder.ToString(), "-{2,}", "-").Trim('-');
    }

    private async Task<HiringWorkflowResponse?> RejectWorkflowCoreAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        string? comment,
        CancellationToken cancellationToken)
    {
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == applicationUserId && x.IsActive,
            cancellationToken);
        if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
            throw new UnauthorizedAccessException("Only an organization owner may reject a hiring workflow.");
        var workflow = await db.StaffingActionProposals.SingleOrDefaultAsync(x =>
            x.Id == workflowId && x.OrganizationId == organizationId, cancellationToken);
        if (workflow is null) return null;
        if (workflow.Status == ProposalStatus.Rejected) return ToWorkflow(workflow);
        if (workflow.Status != ProposalStatus.Pending)
            throw new InvalidOperationException("The hiring workflow is no longer pending.");

        workflow.Status = ProposalStatus.Rejected;
        workflow.DecidedByOrganizationUserId = owner.Id;
        workflow.DecisionComment = CSweet.Application.Common.AuthoredText.Optional(comment);
        workflow.DecidedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("hiring.workflow.rejected", nameof(StaffingActionProposal), workflow.Id,
            workflow.DecisionComment ?? "Owner rejected the hiring workflow.", cancellationToken: cancellationToken);
        return ToWorkflow(workflow);
    }

    public async Task<HiringWorkflowResponse?> CancelMarketplacePreviewAsync(
        Guid organizationId,
        Guid workflowId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        if (await db.AgentHireOperations.AsNoTracking().AnyAsync(
                x => x.WorkflowId == workflowId && x.OrganizationId == organizationId &&
                     x.Status != AgentHireOperationStatus.AwaitingConfirmation,
                cancellationToken))
            throw new InvalidOperationException("An approved agent hire continues in the background and cannot be cancelled as a preview.");
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == applicationUserId && x.IsActive,
            cancellationToken);
        if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
            throw new UnauthorizedAccessException("Only an organization owner may cancel a Marketplace review.");
        var workflow = await db.StaffingActionProposals.SingleOrDefaultAsync(x =>
            x.Id == workflowId && x.OrganizationId == organizationId &&
            x.RequestingInstallationId == Guid.Empty && x.SubmittedAt == null,
            cancellationToken);
        if (workflow is null) return null;
        if (workflow.Status == ProposalStatus.Pending)
        {
            workflow.Status = ProposalStatus.Cancelled;
            workflow.DecidedByOrganizationUserId = owner.Id;
            workflow.DecisionComment = "Marketplace review cancelled.";
            workflow.DecidedAt = DateTimeOffset.UtcNow;
            var interrupted = await db.AgentHireOperations.SingleOrDefaultAsync(
                x => x.WorkflowId == workflowId && x.Status == AgentHireOperationStatus.AwaitingConfirmation,
                cancellationToken);
            if (interrupted is not null)
            {
                interrupted.DismissedAt = DateTimeOffset.UtcNow;
                interrupted.UpdatedAt = interrupted.DismissedAt.Value;
                QueueOperationChanged(interrupted);
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        return ToWorkflow(workflow);
    }

    public async Task<IReadOnlyDictionary<Guid, HiringWorkflowApprovalResponse>> ListApprovalCardsAsync(
        Guid organizationId,
        Guid? conversationId = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.StaffingActionProposals.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId &&
            (x.SubmittedAt != null || x.Status != ProposalStatus.Pending));
        if (conversationId.HasValue)
            query = query.Where(x => x.ConversationId == conversationId);
        var workflows = await query.OrderByDescending(x => x.CreatedAt).Take(250).ToListAsync(cancellationToken);
        var candidateIds = workflows.Select(x => ParseCandidateReference(x.CandidateId)).Distinct().ToList();
        var candidates = await db.WorkforceCandidates.AsNoTracking()
            .Where(x => candidateIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var managerIds = workflows.Select(x =>
                JsonSerializer.Deserialize<WorkflowSnapshot>(x.PayloadJson, JsonOptions)?.ReportsToOrganizationUserId)
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var managerNames = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => managerIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        return workflows.Where(x => candidates.ContainsKey(ParseCandidateReference(x.CandidateId)))
            .ToDictionary(
                x => x.Id,
                x => ToApprovalCard(
                    x,
                    candidates[ParseCandidateReference(x.CandidateId)],
                    managerNames));
    }

    private async Task<WorkflowSnapshot> BuildWorkflowSnapshotAsync(
        WorkforceCandidate candidate,
        string roleTitle,
        Guid? reportsTo,
        IReadOnlyList<string> requiredGrants,
        CancellationToken token,
        Guid? workstreamId = null,
        Guid? teamId = null,
        string? objective = null,
        string? employeeDisplayName = null)
    {
        string? digest = null;
        IReadOnlyList<string> currentGrants = [];
        IReadOnlyList<string> approvedRequiredGrants = requiredGrants
            .Distinct(StringComparer.Ordinal)
            .ToList();
        EmbeddedAgentInstallSnapshot? embeddedAgent = null;
        string? roleCategoryKey = null;
        IReadOnlyList<string> preferredSpecializationKeys = [];
        if (candidate.Source == "InstalledPlugin" && Guid.TryParse(candidate.ExternalCandidateId, out var installationId))
        {
            var installation = await db.AgentInstallations.AsNoTracking().Include(x => x.PackageVersion).Include(x => x.Grant)
                .SingleAsync(x => x.Id == installationId, token);
            digest = installation.PackageVersion?.PackageDigest ?? installation.PackageVersion?.ManifestDigest;
            currentGrants = ReadStrings(installation.Grant?.RequiredCapabilitiesJson);
            var isStaffed = await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == candidate.OrganizationId && x.AgentInstallationId == installationId &&
                x.IsActive, token);
            if (!isStaffed && requiredGrants.Except(currentGrants, StringComparer.Ordinal).Any())
                throw new InvalidOperationException("The installed agent does not currently have all required grants.");
            if (isStaffed)
            {
                var definition = installation.AgentDefinitionId.HasValue
                    ? await db.AgentDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
                        x.Id == installation.AgentDefinitionId && x.IsAvailableForHire, token)
                    : null;
                var package = installation.PackageVersion;
                if (package is null || (installation.AgentDefinitionId.HasValue &&
                    (definition is null || definition.PackageVersionId != package.Id)) ||
                    package.Status != AgentPackageVersionStatus.Built ||
                    string.IsNullOrWhiteSpace(package.PackageDigest) ||
                    string.IsNullOrWhiteSpace(package.ArtifactSignature))
                    throw new InvalidOperationException("This agent package is not available for another hire.");
                var manifest = AgentConfigurationRules.DeserializeManifest(package.ManifestJson);
                if (!manifest.Runtime.SupportsMultipleInstallations)
                    throw new InvalidOperationException("This agent package does not support multiple employees in one business.");
                if (definition is not null)
                    currentGrants = ReadStrings(definition.DefaultRequiredCapabilitiesJson);
                if (requiredGrants.Except(currentGrants, StringComparer.Ordinal).Any())
                    throw new InvalidOperationException("The agent hire does not have all required grants.");
                approvedRequiredGrants = currentGrants;
                embeddedAgent = new EmbeddedAgentInstallSnapshot(
                    package.Id, string.Empty, package.CommitSha ?? string.Empty,
                    package.ManifestDigest, package.AgentId,
                    definition?.DefaultActivationMode.ToString() ?? manifest.Runtime.DefaultActivationMode,
                    ReadStrings(definition?.DefaultProvidedCapabilitiesJson ?? installation.Grant?.ProvidedCapabilitiesJson),
                    currentGrants,
                    ReadStrings(definition?.DefaultEventSubscriptionsJson ?? installation.Grant?.EventSubscriptionsJson), [],
                    ReadStrings(definition?.DefaultNetworkAccessJson ?? installation.Grant?.NetworkAccessJson),
                    AgentTokenBudget.WithReasoning(manifest).Where(field => !field.Secret).ToArray(),
                    manifest.Setup?.Required == true, IsLocalArchive: true,
                    DefinitionId: definition?.Id);
            }
        }
        else if (IsInstallableAgentCatalogSource(candidate.Source))
        {
            var metadata = ReadMetadata(candidate.ExplanationJson);
            AgentImportPreviewResponse preview;
            AgentDefinition? approvedDefinition = null;
            var isLocalArchive = candidate.Source == "LocalDirectoryCatalog";
            if (isLocalArchive)
            {
                if (string.IsNullOrWhiteSpace(metadata.CatalogReference))
                    throw new InvalidOperationException("The local agent candidate has no resolvable catalog reference.");
                var archiveService = localAgentArchives
                    ?? throw new InvalidOperationException("The local agent archive service is unavailable.");
                var importer = archiveImport
                    ?? throw new InvalidOperationException("The source archive import service is unavailable.");
                var archive = await archiveService.CreateArchiveAsync(metadata.CatalogReference, token);
                await using var stream = new MemoryStream(archive.Content, writable: false);
                preview = await importer.PreviewSourceArchiveAsync(stream, archive.FileName, token);
            }
            else
            {
                var repositoryUrl = metadata.RepositoryUrl;
                string? catalogAgentId = null;
                if (!string.IsNullOrWhiteSpace(metadata.CatalogReference) && agentCatalog is not null)
                {
                    var resolved = await agentCatalog.ResolveAsync(
                        candidate.OrganizationId,
                        metadata.CatalogReference,
                        token);
                    repositoryUrl = resolved?.RepositoryUrl;
                    catalogAgentId = resolved?.AgentId;
                }
                if (string.IsNullOrWhiteSpace(repositoryUrl))
                    throw new InvalidOperationException("The catalog agent candidate has no installable repository URL.");
                var normalizedUrl = GitHubRepositoryUrlNormalizer.Normalize(repositoryUrl).RepositoryUrl.ToLowerInvariant();
                approvedDefinition = await db.AgentDefinitions.AsNoTracking()
                    .Include(x => x.PackageVersion).ThenInclude(x => x!.PackageSource)
                    .Where(x => x.PackageSource!.RepositoryUrl.ToLower() == normalizedUrl &&
                        (catalogAgentId == null || x.AgentId == catalogAgentId))
                    .SingleOrDefaultAsync(token);
                if (approvedDefinition is not null)
                {
                    if (approvedDefinition.Status == AgentDefinitionStatus.Disabled)
                        throw new InvalidOperationException("This agent definition is disabled. Review it in Installed Agents before hiring.");
                    var package = approvedDefinition.PackageVersion
                        ?? throw new InvalidOperationException("The approved agent package was not found.");
                    // Hiring uses the approved package, even if the repository branch has moved.
                    // Only the Installed Agents update flow may replace this definition.
                    var manifest = AgentConfigurationRules.DeserializeManifest(package.ManifestJson);
                    preview = AgentImportPreviewService.ToResponse(package, package.PackageSource!, manifest, []) with
                    {
                        DefaultActivationMode = approvedDefinition.DefaultActivationMode.ToString(),
                        Capabilities = ReadStrings(approvedDefinition.DefaultProvidedCapabilitiesJson),
                        RequestedCapabilities = ReadStrings(approvedDefinition.DefaultRequiredCapabilitiesJson),
                        RequestedSubscriptions = ReadStrings(approvedDefinition.DefaultEventSubscriptionsJson),
                        RequestedPublications = [],
                        RequestedNetworkAccess = ReadStrings(approvedDefinition.DefaultNetworkAccessJson)
                    };
                }
                else
                {
                    var previewService = importPreview
                        ?? throw new InvalidOperationException("The agent import preview service is unavailable.");
                    preview = await previewService.PreviewAsync(new PreviewAgentImportRequest(repositoryUrl), token);
                }
            }
            ValidateCatalogPreview(preview, requiredGrants, approvedDefinition is not null);

            digest = preview.ManifestDigest;
            currentGrants = preview.RequestedCapabilities
                .Distinct(StringComparer.Ordinal)
                .ToList();
            approvedRequiredGrants = currentGrants;
            embeddedAgent = new EmbeddedAgentInstallSnapshot(
                preview.ImportId,
                preview.RepositoryUrl,
                preview.CommitSha,
                preview.ManifestDigest,
                preview.AgentId,
                string.IsNullOrWhiteSpace(preview.DefaultActivationMode)
                    ? "AlwaysOn"
                    : preview.DefaultActivationMode,
                preview.Capabilities.Distinct(StringComparer.Ordinal).ToList(),
                currentGrants,
                preview.RequestedSubscriptions.Distinct(StringComparer.Ordinal).ToList(),
                preview.RequestedPublications.Distinct(StringComparer.Ordinal).ToList(),
                 preview.RequestedNetworkAccess.Distinct(StringComparer.Ordinal).ToList(),
                 preview.ConfigurationFields.Where(field => !field.Secret).ToList(),
                 preview.Setup?.Required == true,
                 isLocalArchive,
                 DefinitionId: approvedDefinition?.Id,
                 UsesApprovedDefinition: approvedDefinition is not null);
        }
        var assignAsProjectManager = false;
        if (candidate.WorkforcePlanId is { } planId)
        {
            var plan = await db.WorkforcePlans.AsNoTracking().SingleAsync(x => x.Id == planId, token);
            workstreamId = plan.WorkstreamId;
            assignAsProjectManager = plan.AssignAsProjectManager;
            teamId = plan.TeamId;
            objective = plan.Objective;
            if (plan.SourceResourceChangeRequestId is { } resourceChangeId &&
                !string.IsNullOrWhiteSpace(plan.RoleKey))
            {
                var approvedRole = await db.ResourceChangeRoles.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.ResourceChangeRequestId == resourceChangeId &&
                    x.RoleKey == plan.RoleKey &&
                    x.IsDesired,
                    token);
                roleCategoryKey = approvedRole?.RoleCategoryKey;
                preferredSpecializationKeys = ReadStrings(approvedRole?.PreferredSpecializationKeysJson);
            }
        }
        if (string.IsNullOrWhiteSpace(objective))
            throw new InvalidOperationException("The hiring workflow objective is missing.");
        return new(roleTitle, reportsTo, workstreamId, teamId, objective, candidate.EstimatedCost, candidate.Currency,
            digest, approvedRequiredGrants, currentGrants, embeddedAgent, employeeDisplayName,
            roleCategoryKey, preferredSpecializationKeys, AssignAsProjectManager: assignAsProjectManager);
    }

    private const string UnavailableHiringRole =
        "This position changed or was filled. Refresh hiring to review the current plan before choosing a candidate.";

    private async Task<ResourceChangeRequestRecord?> ResolveHiringApprovalAsync(WorkforcePlan plan, CancellationToken token)
    {
        var resolution = await new ApprovedStaffingLineage(db, plan.OrganizationId)
            .ResolveAsync(plan.SourceResourceChangeRequestId, plan.RoleKey, token, forHiring: true);
        if (resolution is null || resolution.Current.TeamId != plan.TeamId ||
            (plan.AssignAsProjectManager && resolution.Current.WorkstreamId != plan.WorkstreamId)) return null;
        return resolution.Current;
    }

    private async Task<Guid?> ResolveApprovedReportsToAsync(
        Guid organizationId,
        WorkforcePlan? recommendation,
        Guid? requestedReportsToOrganizationUserId,
        CancellationToken cancellationToken)
    {
        if (recommendation?.SourceResourceChangeRequestId is not { } sourceRequestId)
            return requestedReportsToOrganizationUserId;

        var approvedRequest = string.IsNullOrWhiteSpace(recommendation.RoleKey)
            ? await db.ResourceChangeRequests.AsNoTracking().Include(x => x.Roles)
                .SingleOrDefaultAsync(x => x.Id == sourceRequestId && x.OrganizationId == organizationId &&
                    x.Status == ResourceChangeRequestStatus.Approved, cancellationToken)
            : await ResolveHiringApprovalAsync(recommendation, cancellationToken);
        if (approvedRequest is null) throw new InvalidOperationException(UnavailableHiringRole);
        var desiredRoles = approvedRequest.Roles.Where(x => x.IsDesired && x.TeamId == recommendation.TeamId);
        var approvedRole = string.IsNullOrWhiteSpace(recommendation.RoleKey)
            ? desiredRoles.Where(x => x.Title == recommendation.Title).Take(2).ToList() is [var only] ? only : null
            : desiredRoles.SingleOrDefault(x => x.RoleKey == recommendation.RoleKey);

        // A direct reporting target is part of the manager-approved plan and cannot be
        // replaced by whichever owner happens to complete the Marketplace workflow.
        return approvedRole?.ReportsToOrganizationUserId ?? requestedReportsToOrganizationUserId;
    }

    private async Task<(Guid UserId, Guid InstallationId)?> FindExistingMarketplaceHireAsync(
        StaffingActionProposal workflow, WorkflowSnapshot snapshot, Guid definitionId, CancellationToken token,
        Guid? replacementPackageId = null)
    {
        var embedded = snapshot.EmbeddedAgent;
        if (embedded is null || string.IsNullOrWhiteSpace(snapshot.EmployeeDisplayName))
            return null;
        var matches = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == workflow.OrganizationId && x.IsActive &&
                        x.EmployeeType == EmployeeType.Agent &&
                        x.DisplayName == snapshot.EmployeeDisplayName &&
                        x.CreatedAt >= workflow.CreatedAt &&
                        x.ReportsToOrganizationUserId == snapshot.ReportsToOrganizationUserId &&
                        x.Role != null && x.Role.Name == snapshot.RoleTitle &&
                        x.AgentInstallation != null &&
                        x.AgentInstallation.AgentDefinitionId == definitionId &&
                        (x.AgentInstallation.PackageVersionId == embedded.ImportId ||
                         x.AgentInstallation.PackageVersionId == replacementPackageId))
            .Select(x => new { x.Id, x.AgentInstallationId })
            .ToListAsync(token);
        (Guid UserId, Guid InstallationId)? marketplaceMatch = null;
        foreach (var match in matches)
        {
            if (match.AgentInstallationId is not { } installationId) continue;
            var hireEventJson = await db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(x => x.OrganizationId == workflow.OrganizationId &&
                            x.IdempotencyKey == $"employee-hired:{match.Id:D}")
                .Select(x => x.DataJson)
                .SingleOrDefaultAsync(token);
            if (hireEventJson is null ||
                !string.Equals(JsonSerializer.Deserialize<EmployeeHiredEvent>(hireEventJson, JsonOptions)?.Source,
                    "Marketplace", StringComparison.Ordinal))
                continue;
            if (marketplaceMatch.HasValue)
                throw new InvalidOperationException(
                    "Multiple employees match this interrupted hire. Review the team before retrying.");
            marketplaceMatch = (match.Id, installationId);
        }
        return marketplaceMatch;
    }

    private async Task ValidateMarketplaceRecommendationRoleAsync(
        WorkforceCandidate candidate, WorkflowSnapshot snapshot, CancellationToken token)
    {
        if (candidate.WorkforcePlanId is not { } planId || snapshot.EmbeddedAgent is null)
            return;
        var plan = await db.WorkforcePlans.AsNoTracking().SingleAsync(x => x.Id == planId, token);
        if (plan.SourceResourceChangeRequestId is not { } approvedRequestId ||
            string.IsNullOrWhiteSpace(plan.RoleKey))
            return;
        var approvedRole = await db.ResourceChangeRoles.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ResourceChangeRequestId == approvedRequestId && x.RoleKey == plan.RoleKey && x.IsDesired,
            token);
        if (string.IsNullOrWhiteSpace(approvedRole?.RoleCategoryKey))
            return;
        var package = await db.AgentPackageVersions.AsNoTracking().SingleAsync(x =>
            x.Id == snapshot.EmbeddedAgent.ImportId, token);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(package.ManifestJson, JsonOptions)
            ?? throw new InvalidOperationException("The approved agent manifest is unavailable.");
        if (!CSweet.Agent.SDK.RoleTaxonomy.SatisfiesRole(
                manifest.RolePolicy?.DeclaredRoleKeys ?? [], approvedRole.RoleCategoryKey))
            throw new InvalidOperationException(
                $"The selected agent does not declare the approved {approvedRole.RoleCategoryKey} role.");
    }

    private async Task RevalidateAsync(Guid organizationId, WorkforceCandidate candidate, WorkflowSnapshot snapshot,
        Guid workflowId, CancellationToken token)
    {
        if (!candidate.IsAvailable) throw new InvalidOperationException("The candidate is no longer available.");
        var profile = await db.FinancialOperatingProfiles.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId, token);
        if (profile?.MaximumConcurrentHires is { } cap)
        {
            var pending = await db.StaffingActionProposals.CountAsync(x => x.OrganizationId == organizationId &&
                x.Status == ProposalStatus.Pending && x.Id != workflowId, token);
            if (pending >= cap) throw new InvalidOperationException("The organization's concurrent hiring cap has been reached.");
        }
        if (snapshot.Price is > 0)
        {
            if (profile?.MaximumMonthlyWorkforceSpend is { } max && snapshot.Price > max)
                throw new InvalidOperationException("The candidate price exceeds the workforce spending control.");
            var now = DateTimeOffset.UtcNow;
            var budget = await db.Budgets.AsNoTracking().Where(x => x.OrganizationId == organizationId && x.IsActive && !x.MonthlyPurchaseAllowance &&
                x.ScopeType == BudgetScopeType.Organization && x.PeriodStart <= now && x.PeriodEnd > now &&
                x.Currency == snapshot.Currency).OrderBy(x => x.LimitAmount).FirstOrDefaultAsync(token);
            var committed = await db.StaffingActionProposals.AsNoTracking().Where(x => x.OrganizationId == organizationId && x.Id != workflowId &&
                (x.Status == ProposalStatus.Approved || x.Status == ProposalStatus.Pending && x.ApprovedByOrganizationUserId != null))
                .Select(x => x.PayloadJson).ToListAsync(token);
            var total = committed.Select(x => JsonSerializer.Deserialize<WorkflowSnapshot>(x, JsonOptions)!)
                .Where(x => string.Equals(x.Currency, snapshot.Currency, StringComparison.OrdinalIgnoreCase)).Sum(x => x.Price ?? 0);
            if (profile?.MaximumMonthlyWorkforceSpend is { } totalCap && total + snapshot.Price > totalCap)
                throw new InvalidOperationException("The hiring workflow exceeds the total workforce spending control.");
            if (budget is null || total + snapshot.Price > budget.LimitAmount)
                throw new InvalidOperationException("The hiring workflow no longer fits an active organization budget.");
        }
        if (candidate.Source == "InstalledPlugin")
        {
            var installationId = Guid.Parse(candidate.ExternalCandidateId);
            var current = await db.AgentInstallations.AsNoTracking().Include(x => x.PackageVersion).Include(x => x.Grant)
                .SingleOrDefaultAsync(x => x.Id == installationId && x.IsEnabled &&
                    x.BusinessId == organizationId.ToString(), token)
                ?? throw new InvalidOperationException("The installed agent is no longer available.");
            var digest = current.PackageVersion?.PackageDigest ?? current.PackageVersion?.ManifestDigest;
            if (!string.Equals(digest, snapshot.PackageDigest, StringComparison.Ordinal))
                throw new InvalidOperationException("The agent package digest changed; create a new approval.");
            if (snapshot.EmbeddedAgent is { } embedded)
            {
                var definition = embedded.DefinitionId.HasValue
                    ? await db.AgentDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
                        x.Id == embedded.DefinitionId && x.IsAvailableForHire &&
                        x.PackageVersionId == embedded.ImportId, token)
                    : null;
                if (embedded.DefinitionId.HasValue && definition is null)
                    throw new InvalidOperationException("The agent definition changed; create a new approval.");
                var granted = definition?.DefaultRequiredCapabilitiesJson ?? current.Grant?.RequiredCapabilitiesJson;
                var provided = definition?.DefaultProvidedCapabilitiesJson ?? current.Grant?.ProvidedCapabilitiesJson;
                var subscriptions = definition?.DefaultEventSubscriptionsJson ?? current.Grant?.EventSubscriptionsJson;
                var network = definition?.DefaultNetworkAccessJson ?? current.Grant?.NetworkAccessJson;
                if (!SameGrantSet(snapshot.RequiredGrants, ReadStrings(granted)) ||
                    !SameGrantSet(embedded.ProvidedCapabilities, ReadStrings(provided)) ||
                    !SameGrantSet(embedded.Subscriptions, ReadStrings(subscriptions)) ||
                    !SameGrantSet(embedded.NetworkAccess, ReadStrings(network)))
                    throw new InvalidOperationException("The approved agent access changed; create a new approval.");
            }
            else if (snapshot.RequiredGrants.Except(
                         ReadStrings(current.Grant?.RequiredCapabilitiesJson), StringComparer.Ordinal).Any())
                throw new InvalidOperationException("The approved grants changed; create a new approval.");
        }
        else if (IsInstallableAgentCatalogSource(candidate.Source))
        {
            var embedded = snapshot.EmbeddedAgent
                ?? throw new InvalidOperationException("The catalog agent installation snapshot is missing.");
            if (embedded.UsesApprovedDefinition)
            {
                var definition = await db.AgentDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.Id == embedded.DefinitionId && x.AgentId == embedded.AgentId &&
                    x.PackageVersionId == embedded.ImportId && x.Status != AgentDefinitionStatus.Disabled, token);
                if (definition is null)
                    throw new InvalidOperationException("The installed agent version changed; open a new hiring review to use the currently approved package.");
                if (!SameGrantSet(embedded.RequestedCapabilities, ReadStrings(definition.DefaultRequiredCapabilitiesJson)) ||
                    !SameGrantSet(embedded.ProvidedCapabilities, ReadStrings(definition.DefaultProvidedCapabilitiesJson)) ||
                    !SameGrantSet(embedded.Subscriptions, ReadStrings(definition.DefaultEventSubscriptionsJson)) ||
                    !SameGrantSet(embedded.NetworkAccess, ReadStrings(definition.DefaultNetworkAccessJson)))
                    throw new InvalidOperationException("The approved agent access changed; create a new approval.");
            }
            if (embedded.IsLocalArchive)
            {
                var current = await db.AgentPackageVersions.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.Id == embedded.ImportId &&
                    x.ManifestDigest == embedded.ManifestDigest &&
                    x.AgentId == embedded.AgentId,
                    token);
                if (current is null)
                    throw new InvalidOperationException(
                        "The approved local agent snapshot changed or was removed; create a new approval.");
            }
            else
            {
                // Preview pinned the commit and stored the reviewed manifest. Confirm against that
                // immutable local record so approval does not depend on a second GitHub request.
                var current = await db.AgentPackageVersions.AsNoTracking()
                    .Include(x => x.PackageSource)
                    .SingleOrDefaultAsync(x => x.Id == embedded.ImportId, token);
                if (current is null ||
                    !string.Equals(current.PackageSource?.RepositoryUrl, embedded.RepositoryUrl, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.CommitSha, embedded.CommitSha, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.ManifestDigest, embedded.ManifestDigest, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.AgentId, embedded.AgentId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "The approved catalog agent snapshot changed or was removed; create a new approval.");
                }
            }
        }
        else if (candidate.Source == "CurrentStaff")
        {
            var workerId = Guid.Parse(candidate.ExternalCandidateId);
            var current = await db.CoreWorkers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workerId && x.IsEnabled &&
                (x.OrganizationId == organizationId || x.OrganizationId == null), token)
                ?? throw new InvalidOperationException("The recommended staff resource is no longer available.");
            if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.OrganizationId == organizationId &&
                    x.WorkerId == workerId && x.IsActive, token))
                throw new InvalidOperationException("The recommended employee is no longer on current staff.");
            var currentPrice = ReadCost(current.CostModelJson);
            if (currentPrice != snapshot.Price)
                throw new InvalidOperationException("The candidate price changed; create a new approval.");
        }
    }

    private async Task<List<WorkforceCandidate>> ResolveCandidatesAsync(Guid organizationId, IReadOnlyList<string> references,
        CancellationToken token)
    {
        var ids = references.Select(ParseCandidateReference).ToList();
        return await db.WorkforceCandidates.Where(x => x.OrganizationId == organizationId && ids.Contains(x.Id))
            .ToListAsync(token);
    }

    private async Task<bool> RecordRecommendationFulfillmentAsync(
        WorkforcePlan plan,
        Guid resultOrganizationUserId,
        Guid? staffingActionProposalId,
        string source,
        string idempotencyKey,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var existingByKey = await db.HiringRecommendationFulfillments.AsNoTracking().SingleOrDefaultAsync(x =>
            x.WorkforcePlanId == plan.Id && x.IdempotencyKey == idempotencyKey,
            cancellationToken);
        if (existingByKey is not null)
        {
            if (existingByKey.ResultOrganizationUserId != resultOrganizationUserId)
                throw new InvalidOperationException("The fulfillment idempotency key was already used for another employee.");
            return plan.Status == ProposalStatus.Approved;
        }
        if (await db.HiringRecommendationFulfillments.AsNoTracking().AnyAsync(x =>
                x.WorkforcePlanId == plan.Id && x.ResultOrganizationUserId == resultOrganizationUserId,
                cancellationToken))
            throw new InvalidOperationException("This employee already fulfills the hiring recommendation.");
        if (plan.Status != ProposalStatus.Pending || plan.FulfilledHeadcount >= plan.Headcount)
            throw new InvalidOperationException("The hiring recommendation is already fulfilled.");

        db.HiringRecommendationFulfillments.Add(new HiringRecommendationFulfillment
        {
            Id = Guid.NewGuid(),
            OrganizationId = plan.OrganizationId,
            WorkforcePlanId = plan.Id,
            ResultOrganizationUserId = resultOrganizationUserId,
            StaffingActionProposalId = staffingActionProposalId,
            Source = source,
            IdempotencyKey = idempotencyKey,
            CreatedAt = occurredAt
        });
        plan.FulfilledHeadcount++;
        plan.UpdatedAt = occurredAt;
        if (plan.FulfilledHeadcount < plan.Headcount)
            return false;

        plan.Status = ProposalStatus.Approved;
        plan.DecidedAt = occurredAt;
        await HiringRecommendationCancellation.RetireReviewsAsync(db, plan, staffingActionProposalId,
            "The last opening on this recommendation has been filled.", occurredAt, cancellationToken);
        await new WorkManagement.WorkItemMutationEngine(db, TimeProvider.System)
            .SettleHiringRecommendationAsync(plan, cancellationToken);
        var resultIds = await db.HiringRecommendationFulfillments.AsNoTracking()
            .Where(x => x.WorkforcePlanId == plan.Id)
            .Select(x => x.ResultOrganizationUserId)
            .ToListAsync(cancellationToken);
        if (!resultIds.Contains(resultOrganizationUserId))
            resultIds.Add(resultOrganizationUserId);
        await CompleteSuggestedHiringActionsAsync(
            plan.OrganizationId,
            plan.Id,
            resultOrganizationUserId,
            occurredAt,
            cancellationToken);
        var fulfilledEvent = new HiringRecommendationFulfilledEvent(
            plan.OrganizationId,
            plan.Id,
            plan.SourceResourceChangeRequestId,
            plan.RequestingInstallationId,
            plan.RoleKey,
            plan.Title,
            plan.TeamId,
            plan.WorkstreamId,
            plan.Headcount,
            plan.FulfilledHeadcount,
            resultIds.Distinct().Order().ToList(),
            occurredAt);
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = plan.OrganizationId,
            EventType = HiringEvents.RecommendationFulfilled,
            DataJson = JsonSerializer.Serialize(fulfilledEvent, JsonOptions),
            IdempotencyKey = $"hiring-recommendation-fulfilled:{plan.Id:N}",
            Status = AgentPlatformEventOutboxStatus.Pending,
            NextAttemptAt = occurredAt,
            OccurredAt = occurredAt
        });
        return true;
    }

    private async Task CompleteSuggestedHiringActionsAsync(
        Guid organizationId,
        Guid recommendationId,
        Guid resultOrganizationUserId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        var unfinishedActions = await db.SuggestedUserActions
            .Where(action =>
                action.OrganizationId == organizationId &&
                action.WorkflowType == CSweet.Contracts.Communications.SuggestedUserActionWorkflows.BrowseHiringMarketplace &&
                (action.Status == CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending ||
                 action.Status == CSweet.Contracts.Communications.SuggestedUserActionStatuses.Superseded))
            .ToListAsync(cancellationToken);
        foreach (var action in unfinishedActions.Where(action =>
                     ReadSuggestedActionRecommendationId(action.ParametersJson) == recommendationId))
        {
            await Communications.SuggestedUserActionMaterializer.CompleteAsync(
                db, action, resultOrganizationUserId, completedAt, cancellationToken);
        }
    }

    private static Guid? ReadSuggestedActionRecommendationId(string parametersJson)
    {
        try
        {
            using var document = JsonDocument.Parse(parametersJson);
            return document.RootElement.TryGetProperty("recommendationId", out var recommendation) &&
                   recommendation.ValueKind == JsonValueKind.String &&
                   recommendation.TryGetGuid(out var recommendationId)
                ? recommendationId
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HiringRecommendationResponse ToRecommendation(
        WorkforcePlan plan,
        IReadOnlyList<WorkforceCandidate> candidates,
        string? suggestedBy = null,
        string? requestingEmployee = null,
        string? requestingTeam = null,
        string? assignedApprover = null,
        string? actualDecisionMaker = null)
    {
        var byId = candidates.ToDictionary(x => x.Id);
        var ordered = ReadIds(plan.AssignmentsJson).Where(byId.ContainsKey).Select(id => ToCandidate(byId[id])).ToList();
        return new(plan.Id, plan.WorkstreamId, plan.Title, plan.Objective, plan.Status.ToString(),
            plan.RecommendedCandidateId.HasValue ? CandidateReference(plan.RecommendedCandidateId.Value) : null,
            ordered, plan.CreatedAt, plan.UpdatedAt)
        {
            Priority = plan.Priority,
            HiringUrl = $"/organizations/{plan.OrganizationId:D}/marketplace?role={Uri.EscapeDataString(plan.Title)}&recommendationId={plan.Id:D}",
            SelectedCatalogAgentJson = plan.SelectedCatalogAgentJson,
            SelectionRationale = plan.SelectionRationale,
            ManualSelectionRequested = plan.ManualSelectionRequestedAt.HasValue,
            // Preserve the existing durable selection outcome, including older recommendations.
            // An unstarted search or an explicit owner-selection mode is not a failed match.
            NoSuitableAgentFound = string.IsNullOrWhiteSpace(plan.SelectedCatalogAgentJson) &&
                plan.SelectionRationale == NoSuitableAgentRationale,
            SuggestedBy = suggestedBy,
            RoleKey = plan.RoleKey,
            Headcount = plan.Headcount,
            FulfilledHeadcount = plan.FulfilledHeadcount,
            RemainingHeadcount = Math.Max(0, plan.Headcount - plan.FulfilledHeadcount),
            SourceResourceChangeRequestId = plan.SourceResourceChangeRequestId,
            TeamId = plan.TeamId,
            RequestingEmployee = requestingEmployee,
            RequestingTeam = requestingTeam,
            AssignedApprover = assignedApprover,
            ActualDecisionMaker = actualDecisionMaker
        };
    }

    private static HiringCandidateResponse ToCandidate(WorkforceCandidate candidate)
    {
        var metadata = ReadMetadata(candidate.ExplanationJson);
        return new(CandidateReference(candidate.Id), candidate.Source, candidate.DisplayName,
            metadata.ResourceType ?? (candidate.IsHuman ? "Human" : "Agent"), ReadStrings(candidate.CapabilitiesJson),
            metadata.Credentials, candidate.Score, candidate.EstimatedCost, candidate.Currency,
            candidate.Source is "CurrentStaff" or "InstalledPlugin" or "CSweetEmbeddedCatalog"
                ? "Platform verified"
                : "Provider supplied",
            candidate.IsAvailable,
            candidate.Source == "InstalledPlugin"
                ? "Installed"
                : candidate.Source == "CurrentStaff"
                    ? "On staff"
                    : candidate.Source == "CSweetEmbeddedCatalog"
                        ? "Embedded source available"
                        : "Not installed",
            metadata.RequiredGrants, metadata.Rationale ?? string.Empty);
    }

    private static HiringWorkflowResponse ToWorkflow(StaffingActionProposal workflow)
    {
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions);
        return new(workflow.Id, workflow.WorkforcePlanId, workflow.CandidateId, snapshot?.RoleTitle ?? "Role",
            workflow.Status.ToString(), workflow.Status switch
            {
                ProposalStatus.Pending when workflow.SubmittedAt.HasValue => "Awaiting owner approval.",
                ProposalStatus.Pending => "Marketplace review draft.",
                ProposalStatus.Rejected => "Workflow rejected.",
                ProposalStatus.Cancelled => "Workflow cancelled.",
                _ => "Workflow completed."
            },
            workflow.CreatedAt, workflow.ResultOrganizationUserId)
        {
            ResultAgentInstallationId = snapshot?.EmbeddedAgent?.InstallationId,
            ResultAgentRequiresSetup = snapshot?.EmbeddedAgent?.NeedsSetup == true
        };
    }

    private static HiringWorkflowApprovalResponse ToApprovalCard(
        StaffingActionProposal workflow,
        WorkforceCandidate candidate,
        IReadOnlyDictionary<Guid, string> managerNames)
    {
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The hiring workflow snapshot is invalid.");
        var embedded = snapshot.EmbeddedAgent;
        return new HiringWorkflowApprovalResponse(
            workflow.Id,
            snapshot.RoleTitle,
            workflow.CandidateId,
            candidate.DisplayName,
            candidate.Source,
            ResolveEmployeeDisplayName(snapshot, candidate.DisplayName),
            snapshot.ReportsToOrganizationUserId,
            snapshot.ReportsToOrganizationUserId.HasValue
                ? managerNames.GetValueOrDefault(snapshot.ReportsToOrganizationUserId.Value)
                : null,
            workflow.Status.ToString(),
            candidate.Source == "InstalledPlugin"
                ? embedded is null
                    ? "Use the existing enabled agent instance and create the employee."
                    : "Create another employee from this approved agent package."
                : candidate.Source == "CurrentStaff"
                    ? "Assign the approved role to the existing employee."
                    : "Import the reviewed source snapshot, install it with the approved access, and create the employee.",
            embedded?.RequestedCapabilities ?? snapshot.RequiredGrants,
            embedded?.Subscriptions ?? [],
            embedded?.NetworkAccess ?? [],
            embedded?.ConfigurationFields ?? [],
            workflow.CreatedAt,
            workflow.SubmittedAt,
            workflow.DecidedAt,
            workflow.DecisionComment)
        {
            TeamId = snapshot.TeamId
        };
    }

    private static MarketplaceHirePreviewResponse ToMarketplacePreview(
        StaffingActionProposal workflow,
        WorkforceCandidate candidate)
    {
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The Marketplace hire snapshot is invalid.");
        var metadata = ReadMetadata(candidate.ExplanationJson);
        var embedded = snapshot.EmbeddedAgent;
        return new(
            workflow.Id,
            metadata.CatalogReference ?? candidate.ExternalCandidateId,
            candidate.DisplayName,
            ResolveEmployeeDisplayName(snapshot, candidate.DisplayName),
            snapshot.RoleTitle,
            snapshot.ReportsToOrganizationUserId,
            candidate.Source,
            candidate.Source is "CurrentStaff" or "InstalledPlugin" or "CSweetEmbeddedCatalog"
                ? "Platform verified"
                : "Provider supplied",
            candidate.EstimatedCost,
            candidate.Currency,
            ReadStrings(candidate.CapabilitiesJson),
            embedded?.RequestedCapabilities ?? snapshot.RequiredGrants,
            embedded?.Subscriptions ?? [],
            embedded?.NetworkAccess ?? [],
            candidate.Source == "InstalledPlugin"
                ? embedded is null
                    ? "Use the existing enabled agent instance."
                    : "Create another employee from this approved agent package."
                : "Import an immutable source snapshot, install it with the reviewed grants, then create the employee.",
            workflow.Status.ToString())
        {
            ConfigurationFields = embedded?.NeedsSetup == true ? [] : embedded?.ConfigurationFields ?? [],
            TeamId = snapshot.TeamId
        };
    }

    private static string CandidateReference(Guid id) => $"candidate:{id:N}";
    private static Guid ParseCandidateReference(string reference) =>
        reference.StartsWith("candidate:", StringComparison.Ordinal) && Guid.TryParseExact(reference[10..], "N", out var id)
            ? id : throw new ArgumentException("The candidate reference is invalid.");
    private static List<Guid> ReadIds(string json) => JsonSerializer.Deserialize<List<Guid>>(json, JsonOptions) ?? [];
    private static bool SameGrantSet(IReadOnlyList<string> approved, IReadOnlyList<string> current) =>
        approved.ToHashSet(StringComparer.Ordinal).SetEquals(current);

    private static IReadOnlyList<string> ReadStrings(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<IReadOnlyList<string>>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }
    private static decimal? ReadCost(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("amount", out var value) && value.TryGetDecimal(out var amount)
                ? amount : null;
        }
        catch (JsonException) { return null; }
    }
    private static CandidateMetadata ReadMetadata(string json)
    {
        try { return JsonSerializer.Deserialize<CandidateMetadata>(json, JsonOptions) ?? new(); }
        catch (JsonException) { return new(); }
    }
    private static bool IsInstallableAgentCatalogSource(string source) =>
        source is "CSweetEmbeddedCatalog" or "CSweetMarketplace" or "LocalDirectoryCatalog";

    private static void ValidateCatalogPreview(
        AgentImportPreviewResponse preview,
        IReadOnlyList<string> requiredGrants,
        bool usesReviewedDefinition)
    {
        if (!preview.PluginKind.Equals("Agent", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The catalog source does not contain an agent plugin.");
        if (preview.RequestedPermissions.Count > 0)
            throw new InvalidOperationException("Catalog agents using legacy permissions cannot be installed through hiring.");
        // Network requests are part of the immutable hiring review and are checked against
        // delegated policy at commit. The shared owner review can approve them directly.
        if (requiredGrants.Except(preview.RequestedCapabilities, StringComparer.Ordinal).Any())
            throw new InvalidOperationException("The requested grant list contains capabilities not declared by the catalog agent.");
    }
    private async Task<OrganizationUser> RequireOwnerAsync(
        Guid organizationId,
        Guid applicationUserId,
        CancellationToken cancellationToken)
    {
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == applicationUserId && x.IsActive,
            cancellationToken);
        if (owner?.PermissionLevel != OrganizationPermissionLevel.Owner)
            throw new UnauthorizedAccessException("Only an organization owner may manage an agent hire.");
        return owner;
    }

    private async Task<AgentHireOperation?> AuthorizedOperationAsync(
        Guid operationId,
        Guid applicationUserId,
        CancellationToken cancellationToken)
    {
        var operation = await db.AgentHireOperations.SingleOrDefaultAsync(x => x.Id == operationId, cancellationToken);
        if (operation is null) return null;
        var owner = await RequireOwnerAsync(operation.OrganizationId, applicationUserId, cancellationToken);
        if (operation.InitiatedByOrganizationUserId.HasValue && operation.InitiatedByOrganizationUserId != owner.Id)
            throw new UnauthorizedAccessException("This agent hire belongs to a different organization owner.");
        return operation;
    }

    private static AgentHireOperation NewOperation(Guid workflowId, Guid organizationId, Guid ownerId)
    {
        var now = DateTimeOffset.UtcNow;
        return new AgentHireOperation
        {
            Id = Guid.NewGuid(), WorkflowId = workflowId, OrganizationId = organizationId,
            InitiatedByOrganizationUserId = ownerId, Status = AgentHireOperationStatus.Starting,
            CreatedAt = now, UpdatedAt = now
        };
    }

    private async Task<AgentHireOperationResponse> ToOperationAsync(
        AgentHireOperation operation,
        CancellationToken cancellationToken)
    {
        var workflow = await db.StaffingActionProposals.AsNoTracking()
            .SingleAsync(x => x.Id == operation.WorkflowId, cancellationToken);
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions);
        AgentDefinitionResponse? definition = null;
        if (operation.AgentDefinitionId.HasValue && agentDefinitions is not null)
            definition = await agentDefinitions.GetAsync(operation.AgentDefinitionId.Value, cancellationToken);
        var candidateName = "Agent";
        var candidateGuid = ParseCandidateReference(workflow.CandidateId);
        candidateName = await db.WorkforceCandidates.AsNoTracking()
            .Where(x => x.Id == candidateGuid)
            .Select(x => x.DisplayName)
            .FirstOrDefaultAsync(cancellationToken) ?? candidateName;
        var agentName = definition?.AgentName ?? candidateName;
        var employeeName = snapshot is null ? agentName : ResolveEmployeeDisplayName(snapshot, agentName);
        var steps = definition?.Build?.Steps ?? [];
        var completedSteps = steps.Count(x => x.Status == AgentBuildStepStatuses.Succeeded);
        var activeStep = steps.FirstOrDefault(x => x.Status == AgentBuildStepStatuses.InProgress);
        var phase = operation.Status switch
        {
            AgentHireOperationStatus.Starting => "Starting hire",
            AgentHireOperationStatus.Queued => "Hire queued",
            AgentHireOperationStatus.Building => "Building agent",
            AgentHireOperationStatus.CompletingHire => "Completing hire",
            AgentHireOperationStatus.Succeeded => "Hire complete",
            AgentHireOperationStatus.NeedsSetup => "Setup required",
            AgentHireOperationStatus.Failed => "Hire failed",
            AgentHireOperationStatus.Cancelled => "Hire cancelled",
            _ => "Review hire status"
        };
        var detail = operation.Status switch
        {
            AgentHireOperationStatus.Building when activeStep is not null =>
                string.IsNullOrWhiteSpace(activeStep.Detail) ? activeStep.Label : $"{activeStep.Label}: {activeStep.Detail}",
            AgentHireOperationStatus.Building => definition?.Build?.Status switch
            {
                "Queued" => $"{agentName} build queued…",
                "Cloning" => $"Preparing {agentName} source…",
                _ => $"Building {agentName}…"
            },
            AgentHireOperationStatus.CompletingHire => $"Adding {employeeName} to the team…",
            AgentHireOperationStatus.Succeeded => $"{employeeName} joined the team.",
            AgentHireOperationStatus.NeedsSetup => $"{employeeName} joined the team and needs setup.",
            AgentHireOperationStatus.Failed => operation.Error ?? "The agent hire could not be completed.",
            AgentHireOperationStatus.Cancelled => operation.Error ?? "The agent hire was cancelled.",
            AgentHireOperationStatus.AwaitingConfirmation => $"The result of the previous {employeeName} hire could not be confirmed. Check your team before resuming.",
            _ => $"Preparing {employeeName}…"
        };
        var needsSetup = snapshot?.EmbeddedAgent?.NeedsSetup == true;
        var installationId = snapshot?.EmbeddedAgent?.InstallationId;
        var actionUri = operation.Status switch
        {
            AgentHireOperationStatus.NeedsSetup when installationId.HasValue =>
                $"/organizations/{operation.OrganizationId:D}/plugin-setup/{installationId:D}",
            AgentHireOperationStatus.Succeeded => $"/organizations/{operation.OrganizationId:D}/employees",
            _ when operation.AgentDefinitionId.HasValue => $"/settings/agents?definitionId={operation.AgentDefinitionId:D}",
            _ => $"/organizations/{operation.OrganizationId:D}/employees"
        };
        return new AgentHireOperationResponse(
            operation.Id, operation.WorkflowId, operation.OrganizationId, operation.AgentDefinitionId,
            agentName, employeeName, operation.Status.ToString(), phase, detail,
            completedSteps, steps.Count, workflow.ResultOrganizationUserId, installationId,
            needsSetup, actionUri, operation.Error, operation.UpdatedAt)
        {
            RecommendationId = workflow.WorkforcePlanId == Guid.Empty ? null : workflow.WorkforcePlanId
        };
    }

    private async Task ReconcileInterruptedMarketplaceHiresAsync(
        IReadOnlySet<Guid> organizationIds,
        CancellationToken cancellationToken)
    {
        var interruptedWorkflowIds = await db.AgentHireOperations.AsNoTracking()
            .Where(x => x.Status == AgentHireOperationStatus.AwaitingConfirmation || x.Status == AgentHireOperationStatus.Failed)
            .Select(x => x.WorkflowId)
            .ToHashSetAsync(cancellationToken);
        var candidates = await db.StaffingActionProposals
            .Where(x => organizationIds.Contains(x.OrganizationId) &&
                        x.ActionType == "marketplace-install-and-hire" &&
                        (x.Status == ProposalStatus.Pending ||
                         (x.Status == ProposalStatus.Approved && interruptedWorkflowIds.Contains(x.Id))))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        foreach (var workflow in candidates)
        {
            var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions);
            if (snapshot?.EmbeddedAgent?.DefinitionId is not Guid definitionId) continue;
            var operation = await db.AgentHireOperations.SingleOrDefaultAsync(
                x => x.WorkflowId == workflow.Id, cancellationToken);
            if (operation is not null && operation.Status is not (AgentHireOperationStatus.AwaitingConfirmation or AgentHireOperationStatus.Failed))
                continue;
            if (workflow.Status == ProposalStatus.Approved && workflow.ResultOrganizationUserId.HasValue &&
                operation is not null)
            {
                operation.Status = snapshot.EmbeddedAgent?.NeedsSetup == true
                    ? AgentHireOperationStatus.NeedsSetup
                    : AgentHireOperationStatus.Succeeded;
                operation.Error = null;
                operation.CompletedAt = DateTimeOffset.UtcNow;
                operation.UpdatedAt = operation.CompletedAt.Value;
                QueueOperationChanged(operation);
                await db.SaveChangesAsync(cancellationToken);
                continue;
            }

            (Guid UserId, Guid InstallationId)? employee;
            try
            {
                employee = await FindExistingMarketplaceHireAsync(workflow, snapshot, definitionId, cancellationToken);
            }
            catch (InvalidOperationException exception)
            {
                logger?.LogWarning(exception,
                    "Could not identify the employee for marketplace hire workflow {WorkflowId}.", workflow.Id);
                continue;
            }
            if (employee.HasValue)
            {
                var owner = await db.CoreOrganizationUsers.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.OrganizationId == workflow.OrganizationId && x.IsActive &&
                    x.PermissionLevel == OrganizationPermissionLevel.Owner && x.ApplicationUserId.HasValue,
                    cancellationToken);
                if (owner?.ApplicationUserId is { } applicationUserId)
                {
                    try
                    {
                        _executingDelegation = workflow.DelegatedInstallationId.HasValue;
                        HiringWorkflowResponse? completed;
                        try
                        {
                            completed = await ConfirmWorkflowAsync(
                                workflow.OrganizationId, workflow.Id, applicationUserId,
                                new ConfirmHiringWorkflowRequest($"recover-marketplace-hire:{workflow.Id:D}"),
                                cancellationToken);
                        }
                        finally { _executingDelegation = false; }
                        if (completed?.ResultOrganizationUserId == employee.Value.UserId)
                        {
                            operation ??= NewOperation(workflow.Id, workflow.OrganizationId, owner.Id);
                            operation.InitiatedByOrganizationUserId = owner.Id;
                            operation.AgentDefinitionId = definitionId;
                            operation.Status = completed.ResultAgentRequiresSetup
                                ? AgentHireOperationStatus.NeedsSetup
                                : AgentHireOperationStatus.Succeeded;
                            operation.Error = null;
                            operation.CompletedAt = DateTimeOffset.UtcNow;
                            operation.UpdatedAt = operation.CompletedAt.Value;
                            if (db.Entry(operation).State == EntityState.Detached)
                                db.AgentHireOperations.Add(operation);
                            QueueOperationChanged(operation);
                            await db.SaveChangesAsync(cancellationToken);
                            continue;
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger?.LogWarning(exception,
                            "Could not reconcile completed marketplace hire workflow {WorkflowId}.", workflow.Id);
                        db.ChangeTracker.Clear();
                        continue;
                    }
                }
            }

            if (operation is not null) continue;
            db.AgentHireOperations.Add(new AgentHireOperation
            {
                Id = Guid.NewGuid(), WorkflowId = workflow.Id, OrganizationId = workflow.OrganizationId,
                AgentDefinitionId = definitionId, Status = AgentHireOperationStatus.AwaitingConfirmation,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private void QueueOperationChanged(AgentHireOperation operation)
    {
        var workflow = db.StaffingActionProposals.Local.FirstOrDefault(x => x.Id == operation.WorkflowId)
            ?? db.StaffingActionProposals.AsNoTracking().FirstOrDefault(x => x.Id == operation.WorkflowId);
        var auditSnapshot = workflow is null ? null : JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions);
        if (auditSnapshot?.AuditWorkItemId is { } auditCardId &&
            db.CoreWorkTasks.FirstOrDefault(x => x.Id == auditCardId && x.OrganizationId == operation.OrganizationId && !x.IsExecutable) is { } auditCard)
        {
            var fulfilled = db.WorkforcePlans.Any(x => x.Id == workflow!.WorkforcePlanId && x.FulfilledHeadcount >= x.Headcount);
            var status = operation.Status == AgentHireOperationStatus.Cancelled ? WorkTaskStatus.Cancelled
                : operation.Status == AgentHireOperationStatus.Succeeded && fulfilled ? WorkTaskStatus.Completed
                : operation.Status is AgentHireOperationStatus.Failed or AgentHireOperationStatus.NeedsSetup or AgentHireOperationStatus.AwaitingConfirmation
                    ? WorkTaskStatus.Blocked : WorkTaskStatus.Running;
            auditCard.Status = status;
            var category = status == WorkTaskStatus.Cancelled ? CSweet.Domain.WorkManagement.WorkBoardColumnCategory.Cancelled
                : status == WorkTaskStatus.Completed ? CSweet.Domain.WorkManagement.WorkBoardColumnCategory.Done
                : status == WorkTaskStatus.Blocked ? CSweet.Domain.WorkManagement.WorkBoardColumnCategory.Blocked
                : CSweet.Domain.WorkManagement.WorkBoardColumnCategory.InProgress;
            auditCard.BoardColumnId = db.WorkBoardColumns.Where(x => x.BoardId == auditCard.BoardId && x.Category == category).Select(x => x.Id).Single();
            auditCard.UpdatedAt = DateTimeOffset.UtcNow; auditCard.Revision++;
            auditCard.ResultSummary = $"Automatic hiring: {operation.Status}. {operation.Error}".Trim();
            CSweet.Infrastructure.WorkManagement.ChiefWorkCards.Notify(db, auditCard, DateTimeOffset.UtcNow);
            db.WorkItemActivities.Add(new CSweet.Domain.WorkManagement.WorkItemActivity
            {
                Id = Guid.NewGuid(), OrganizationId = operation.OrganizationId, BoardId = auditCard.BoardId!.Value,
                WorkItemId = auditCard.Id, EventType = "chief.hiring.operation", Action = "platform.hiring-delegation.submit.v1",
                ActorKind = workflow!.DelegatedInstallationId.HasValue ? CSweet.Domain.Security.GrantSubjectKind.AgentInstallation : CSweet.Domain.Security.GrantSubjectKind.OrganizationUser,
                ActorSubjectId = workflow.DelegatedInstallationId ?? operation.InitiatedByOrganizationUserId ?? Guid.Empty,
                DataJson = JsonSerializer.Serialize(new { operationId = operation.Id, workflowId = workflow.Id, recommendationId = workflow.WorkforcePlanId,
                    status = operation.Status.ToString(), operation.Error }, JsonOptions), OccurredAt = DateTimeOffset.UtcNow
            });
        }
        if (workflow?.DelegatedInstallationId is Guid chiefInstallation)
        {
            var chief = db.CoreOrganizationUsers.AsNoTracking().FirstOrDefault(x => x.OrganizationId == operation.OrganizationId && x.AgentInstallationId == chiefInstallation && x.IsActive);
            var conversation = chief is null ? null : db.CoreConversations.AsNoTracking().FirstOrDefault(x => x.OrganizationId == operation.OrganizationId &&
                x.AgentOrganizationUserId == chief.Id && x.InitiatedByOrganizationUserId == operation.InitiatedByOrganizationUserId && x.ArchivedAt == null);
            var key = $"delegated-hire-status:{operation.Id:N}:{operation.RetryCount}:{operation.Status}";
            if (conversation is not null && !db.CoreConversationMessages.Local.Any(x => x.IdempotencyKey == key) &&
                !db.CoreConversationMessages.Any(x => x.ConversationId == conversation.Id && x.IdempotencyKey == key))
            {
                var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions);
                db.CoreConversationMessages.Add(new ConversationMessage { Id = Guid.NewGuid(), ConversationId = conversation.Id,
                    Role = ConversationRole.Assistant, SenderOrganizationUserId = chief!.Id, SourceProvider = "DelegatedHiring",
                    IdempotencyKey = key, CorrelationId = operation.Id, CausationId = workflow.Id, CreatedAt = DateTimeOffset.UtcNow,
                    Content = $"Automatic hiring for {snapshot?.RoleTitle}: {operation.Status}. {operation.Error}".Trim() });
            }
        }
        if (!operation.InitiatedByOrganizationUserId.HasValue) return;
        var now = DateTimeOffset.UtcNow;
        db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = operation.OrganizationId,
            RecipientOrganizationUserId = operation.InitiatedByOrganizationUserId,
            EventType = AppRealtimeEvents.AgentHireOperationChanged,
            Subject = $"organizations/{operation.OrganizationId:D}/agent-hires/{operation.Id:D}",
            DataJson = JsonSerializer.Serialize(
                new AgentHireOperationChangedEvent(operation.Id, operation.OrganizationId, operation.Status.ToString()),
                JsonOptions),
            Status = ApplicationRealtimeOutboxStatus.Pending,
            NextAttemptAt = now, OccurredAt = now
        });
    }

    private static string BuildFailure(AgentDefinitionResponse definition)
    {
        var failedStep = definition.Build?.Steps?.FirstOrDefault(x =>
            x.Status is AgentBuildStepStatuses.Failed or AgentBuildStepStatuses.Cancelled ||
            !string.IsNullOrWhiteSpace(x.Error));
        return failedStep?.Error ?? definition.Build?.FailureMessage ?? $"The {definition.AgentName} build did not complete.";
    }

    private static string Truncate(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum];

    private static string Required(string? value, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"{name} is required.");
        var result = value.Trim();
        if (result.Length > maximum) throw new ArgumentException($"{name} exceeds {maximum} characters.");
        return result;
    }

    private static string ResolveEmployeeDisplayName(WorkflowSnapshot snapshot, string fallback) =>
        string.IsNullOrWhiteSpace(snapshot.EmployeeDisplayName)
            ? fallback
            : snapshot.EmployeeDisplayName.Trim();

    private sealed record WorkflowSnapshot(string RoleTitle, Guid? ReportsToOrganizationUserId, Guid? WorkstreamId,
        Guid? TeamId,
        string Objective, decimal? Price, string? Currency, string? PackageDigest,
        IReadOnlyList<string> RequiredGrants, IReadOnlyList<string> ApprovedGrants,
        EmbeddedAgentInstallSnapshot? EmbeddedAgent = null,
        string? EmployeeDisplayName = null,
        string? RoleCategoryKey = null,
        IReadOnlyList<string>? PreferredSpecializationKeys = null,
        Guid? AuditWorkItemId = null,
        bool AssignAsProjectManager = false);
    private sealed record EmbeddedAgentInstallSnapshot(
        Guid ImportId,
        string RepositoryUrl,
        string CommitSha,
        string ManifestDigest,
        string AgentId,
        string ActivationMode,
        IReadOnlyList<string> ProvidedCapabilities,
        IReadOnlyList<string> RequestedCapabilities,
        IReadOnlyList<string> Subscriptions,
        IReadOnlyList<string> Publications,
        IReadOnlyList<string> NetworkAccess,
        IReadOnlyList<PluginConfigurationField> ConfigurationFields,
        bool NeedsSetup = false,
        bool IsLocalArchive = false,
        Guid? InstallationId = null,
        Guid? DefinitionId = null,
        IReadOnlyDictionary<string, JsonElement>? ConfigurationSettings = null,
        bool UsesApprovedDefinition = false);
    private sealed record CandidateMetadata
    {
        public string? ResourceType { get; init; }
        public IReadOnlyList<string> Credentials { get; init; } = [];
        public string? Rationale { get; init; }
        public IReadOnlyList<string> RequiredGrants { get; init; } = [];
        public string? RepositoryUrl { get; init; }
        public string? CatalogReference { get; init; }
    }
}
