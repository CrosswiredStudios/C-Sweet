using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class HiringService
{
    private const string HirePackageRecoveryKind = "host-hire-package-recovery.v1";

    private static string DelegatedSlotKey(WorkforcePlan plan) =>
        $"delegated-hire:{plan.Id:N}:{plan.FulfilledHeadcount}";

    private Task<StaffingActionProposal?> ReadDelegatedSlotAsync(WorkforcePlan plan, CancellationToken ct)
    {
        var key = DelegatedSlotKey(plan);
        var packagePrefix = key + ":package:";
        return db.StaffingActionProposals.Where(x => x.OrganizationId == plan.OrganizationId &&
                x.WorkforcePlanId == plan.Id && x.RequestingInstallationId == Guid.Empty &&
                (x.IdempotencyKey == key || x.IdempotencyKey.StartsWith(packagePrefix)))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    }

    private async Task<bool> MatchesDelegatedCandidateAsync(StaffingActionProposal workflow, string catalogReference, CancellationToken ct)
    {
        var candidateId = ParseCandidateReference(workflow.CandidateId);
        var candidate = await db.WorkforceCandidates.AsNoTracking().SingleAsync(x => x.Id == candidateId, ct);
        return ReadMetadata(candidate.ExplanationJson).CatalogReference == catalogReference;
    }

    private async Task<AgentDefinition?> ReadReadyHireReplacementAsync(StaffingActionProposal workflow, CancellationToken ct)
    {
        if (workflow.Status != ProposalStatus.Pending || workflow.ResultOrganizationUserId.HasValue) return null;
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)!;
        if (snapshot.EmbeddedAgent is not { DefinitionId: Guid definitionId } embedded) return null;
        var replacement = await db.AgentDefinitions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == definitionId && x.AgentId == embedded.AgentId && x.PackageVersionId != embedded.ImportId &&
            x.Status == AgentDefinitionStatus.Available && x.IsAvailableForHire, ct);
        if (replacement is null) return null;
        if (await db.AgentHireOperations.AnyAsync(x => x.WorkflowId == workflow.Id &&
            x.Status != AgentHireOperationStatus.Failed && x.Status != AgentHireOperationStatus.AwaitingConfirmation, ct)) return null;
        return await FindExistingMarketplaceHireAsync(workflow, snapshot, definitionId, ct, replacement.PackageVersionId) is null
            ? replacement : null;
    }

    private async Task SupersedeDelegatedHireAsync(StaffingActionProposal previous, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        previous.Status = ProposalStatus.Cancelled;
        previous.DecidedAt = now;
        previous.DecisionComment = "Superseded by a new delegated review of the installed package.";
        var operation = await db.AgentHireOperations.SingleOrDefaultAsync(x => x.WorkflowId == previous.Id, ct);
        if (operation is not null)
        {
            operation.Status = AgentHireOperationStatus.Cancelled;
            operation.DismissedAt = now;
            operation.CompletedAt ??= now;
            operation.UpdatedAt = now;
            QueueOperationChanged(operation);
        }
    }

    private async Task RecordFailedDelegatedBuildAsync(StaffingActionProposal workflow, Guid ownerId, string message, CancellationToken ct)
    {
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)!;
        if (snapshot.EmbeddedAgent?.DefinitionId is not Guid definitionId ||
            !await db.AgentDefinitions.AnyAsync(x => x.Id == definitionId && x.Status == AgentDefinitionStatus.BuildFailed, ct) ||
            await db.AgentHireOperations.AnyAsync(x => x.WorkflowId == workflow.Id, ct)) return;
        var operation = NewOperation(workflow.Id, workflow.OrganizationId, ownerId);
        operation.AgentDefinitionId = definitionId;
        operation.Status = AgentHireOperationStatus.Failed;
        operation.Error = message;
        operation.CompletedAt = operation.UpdatedAt;
        db.AgentHireOperations.Add(operation);
        QueueOperationChanged(operation);
    }

    private IQueryable<PendingHirePackageRecovery> UpdatedHireCandidates(Guid? workflowId = null) =>
        from operation in db.AgentHireOperations.AsNoTracking()
        join workflow in db.StaffingActionProposals.AsNoTracking() on operation.WorkflowId equals workflow.Id
        join plan in db.WorkforcePlans.AsNoTracking() on workflow.WorkforcePlanId equals plan.Id
        join definition in db.AgentDefinitions.AsNoTracking() on operation.AgentDefinitionId equals (Guid?)definition.Id
        where (!workflowId.HasValue || workflow.Id == workflowId) &&
            (operation.Status == AgentHireOperationStatus.Failed || operation.Status == AgentHireOperationStatus.AwaitingConfirmation) &&
            workflow.Status == ProposalStatus.Pending && workflow.IdempotencyKey.StartsWith("delegated-hire:") &&
            workflow.OrganizationId == plan.OrganizationId && plan.Status == ProposalStatus.Pending &&
            plan.FulfilledHeadcount < plan.Headcount && plan.ManualSelectionRequestedAt == null &&
            definition.IsAvailableForHire && definition.Status == AgentDefinitionStatus.Available && definition.UpdatedAt >= workflow.CreatedAt &&
            db.CoreOrganizationUsers.Any(x => x.OrganizationId == plan.OrganizationId && x.AgentInstallationId == plan.RequestingInstallationId &&
                x.IsActive && x.ArchivedAt == null && db.LeadershipAssignments.Any(a => a.OrganizationId == plan.OrganizationId &&
                    a.OrganizationUserId == x.Id && a.PositionKey == LeadershipPositionKeys.ChiefOfStaff && a.EndsAt == null))
        let key = workflow.Id.ToString() + ":" + definition.PackageVersionId.ToString()
        where !db.PluginOperationalStates.Any(x => x.AgentInstallationId == plan.RequestingInstallationId &&
            x.Kind == HirePackageRecoveryKind && x.ExternalKey == key)
        orderby definition.UpdatedAt, workflow.Id
        select new PendingHirePackageRecovery(workflow.Id, plan.OrganizationId, plan.Id, plan.RequestingInstallationId, key);

    internal async Task<bool> RecoverNextUpdatedHireAsync(CancellationToken ct = default)
    {
        var candidate = await UpdatedHireCandidates().FirstOrDefaultAsync(ct);
        if (candidate is null) return false;
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockHiringOrganizationAsync(candidate.OrganizationId, ct);
        var current = await UpdatedHireCandidates(candidate.WorkflowId).FirstOrDefaultAsync(ct);
        if (current is null) return false;
        var workflow = await db.StaffingActionProposals.SingleAsync(x => x.Id == current.WorkflowId, ct);
        var plan = await db.WorkforcePlans.SingleAsync(x => x.Id == current.RecommendationId, ct);
        var previous = await ReadDelegatedSlotAsync(plan, ct);
        if (previous?.Id == workflow.Id && await ReadReadyHireReplacementAsync(workflow, ct) is not null)
        {
            var policy = await ReadPolicyAsync(current.OrganizationId, current.InstallationId, ct);
            var bound = await BoundPolicyAsync(plan, ct);
            if (policy.SetupComplete && policy.Settings.Mode == HiringSelectionMode.Automatic && bound.Mode == HiringSelectionMode.Automatic)
            {
                var wait = await DependencyWaits.FindAsync(db, current.OrganizationId, current.InstallationId,
                    HiringDependencyOperation, current.RecommendationId, ct);
                if (wait is not null && DependencyWaits.Read(wait).Status == "NeedsReview")
                    await SettleHiringDependencyAsync(current.OrganizationId, current.InstallationId, current.RecommendationId, "Retrying", null, ct);
                await SubmitDelegatedAsync(current.OrganizationId, current.InstallationId, current.RecommendationId, ct);
            }
        }
        var now = DateTimeOffset.UtcNow;
        db.PluginOperationalStates.Add(new PluginOperationalState
        {
            Id = Guid.NewGuid(), OrganizationId = current.OrganizationId, AgentInstallationId = current.InstallationId,
            Kind = HirePackageRecoveryKind, ExternalKey = current.Key, CreatedAt = now, UpdatedAt = now, Revision = 1
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return true;
    }

    private sealed record PendingHirePackageRecovery(Guid WorkflowId, Guid OrganizationId, Guid RecommendationId,
        Guid InstallationId, string Key);
}
