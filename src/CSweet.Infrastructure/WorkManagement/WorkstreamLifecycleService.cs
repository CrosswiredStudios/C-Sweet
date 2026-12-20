using System.Data;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Records progress within an approved plan. The manager selects the phase. Gate decisions remain separate.</summary>
public sealed class WorkstreamLifecycleService(CSweetDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static bool HasInitialSubmission(WorkstreamGateRecord gate) =>
        gate.Status == WorkstreamGateStatuses.Submitted && gate.Revision == 1 &&
        gate.SubmittedAt.HasValue && gate.SubmittedByOrganizationUserId is null && gate.DecidedAt is null;

    public async Task<MutationResponse> AdvanceAsync(Guid org, Guid actor, AdvanceWorkstreamLifecycleRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 160 ||
            string.IsNullOrWhiteSpace(request.ProfileDefinitionDigest) || string.IsNullOrWhiteSpace(request.ToStage) ||
            request.FromStage == request.ToStage)
            throw new ArgumentException("A distinct phase, pinned profile and bounded command key are required.");
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        await new ProjectWorkPolicy(db, clock).LockAsync(org, ct);
        var project = await db.Workstreams.BusinessProjects().SingleOrDefaultAsync(p =>
            p.OrganizationId == org && p.Id == request.WorkstreamId, ct);
        if (project?.AccountableManagerOrganizationUserId != actor ||
            !await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == actor && u.IsActive && u.ArchivedAt == null, ct) ||
            !await db.ProjectParticipants.AnyAsync(p => p.OrganizationId == org && p.WorkstreamId == request.WorkstreamId &&
                p.OrganizationUserId == actor && p.RemovedAt == null, ct))
            throw new UnauthorizedAccessException("Only the current active accountable project manager may record progress.");

        var resource = $"workstream-lifecycle:{project.Id:N}";
        var digest = WorkDeliveryService.Digest(request);
        var receipt = await db.DurableMutationReceipts.AsNoTracking().SingleOrDefaultAsync(r =>
            r.OrganizationId == org && r.PrincipalId == actor && r.ResourceKey == resource && r.MutationKey == request.IdempotencyKey, ct);
        if (receipt != null)
        {
            if (receipt.ContentDigest != digest) throw new InvalidOperationException("This key already binds a different transition.");
            return JsonSerializer.Deserialize<MutationResponse>(receipt.ResultJson, Web)!;
        }
        if (project.Status is not (WorkstreamStatus.Approved or WorkstreamStatus.Active) ||
            project.Revision != request.ExpectedRevision || project.LifecycleStage != request.FromStage ||
            project.ProfileDefinitionDigest != request.ProfileDefinitionDigest)
            throw new DbUpdateConcurrencyException("The project, phase or profile changed. Refresh the portfolio.");
        var definition = await db.WorkstreamProfileDefinitions.AsNoTracking().SingleAsync(p =>
            p.Key == project.ProfileKey && p.Version == project.ProfileVersion && p.DefinitionDigest == request.ProfileDefinitionDigest, ct);
        var milestones = await db.WorkstreamMilestones.AsNoTracking().Where(m => m.OrganizationId == org && m.WorkstreamId == project.Id)
            .OrderBy(m => m.Position).ToListAsync(ct);
        var source = milestones.Single(m => m.LifecycleStage == request.FromStage);
        var target = milestones.Single(m => m.LifecycleStage == request.ToStage);
        var gates = await db.WorkstreamGates.AsNoTracking().Where(g => g.OrganizationId == org && g.WorkstreamId == project.Id)
            .ToListAsync(ct);
        WorkstreamGateRecord Gate(WorkstreamMilestoneRecord m) => gates.Single(g =>
            g.MilestoneId == m.Id && g.Key == m.Key && g.LifecycleStage == m.LifecycleStage);
        var from = Gate(source);
        var to = Gate(target);
        var proof = gates.Single(g => g.Id == request.GateId);
        if (proof.Revision != request.ExpectedGateRevision || proof != from && proof != to)
            throw new DbUpdateConcurrencyException("The milestone binding has changed.");
        var now = clock.GetUtcNow();
        var envelope = await db.WorkstreamAuthorityEnvelopes.AsNoTracking()
            .SingleOrDefaultAsync(e => e.OrganizationId == org && e.WorkstreamId == project.Id, ct);
        if (envelope is null || envelope.ExpiresAt <= now)
            throw new InvalidOperationException("approval_required:A current project authority envelope is required.");
        var reserved = Keys(envelope.HumanRequiredActionKeysJson);
        if (from.Status == WorkstreamGateStatuses.NotApplicable || to.Status == WorkstreamGateStatuses.NotApplicable ||
            target.Position <= source.Position || milestones.Any(m => m.Position > source.Position && m.Position < target.Position &&
                Gate(m).Status != WorkstreamGateStatuses.NotApplicable))
            throw new InvalidOperationException("Progress must follow adjacent milestones of the approved plan.");
        if (Keys(envelope.AgentAuthorizedActionKeysJson).Contains(WorkstreamGatePolicy.Managed))
            ValidateSelectedPath(definition.DefinitionJson, source.LifecycleStage, target.LifecycleStage, reserved);
        else WorkstreamManagedActionExecutor.ValidateLifecycleTransition(definition.DefinitionJson, request.FromStage, request.ToStage);
        if (reserved.Overlaps(["*", "work-planning", "lifecycle.advance", WorkstreamCapabilityNames.AdvanceLifecycleV1, target.LifecycleStage,
                target.Key, $"gate:{to.Key}:decide", $"gate:{from.Key}:decide"]) ||
            Keys(to.RequiredReviewerRoleKeysJson).Contains("human-owner") || Keys(from.RequiredReviewerRoleKeysJson).Contains("human-owner"))
            throw new InvalidOperationException("approval_required:This transition is reserved for human review.");
        if (!Keys(envelope.AgentAuthorizedActionKeysJson).Overlaps(["*", "work-planning", "lifecycle.advance", WorkstreamCapabilityNames.AdvanceLifecycleV1]))
            throw new UnauthorizedAccessException("The project has not delegated planning or lifecycle authority.");
        if (new[] { from, to }.Any(g => g.Status is WorkstreamGateStatuses.Rejected or WorkstreamGateStatuses.ChangesRequired ||
            g.Status == WorkstreamGateStatuses.Submitted && !HasInitialSubmission(g) ||
            JsonSerializer.Deserialize<ReviewFinding[]>(g.FindingsJson, Web)!.Any(f => f.Blocking)))
            throw new InvalidOperationException("Resolve the outstanding milestone review first.");

        if (request.EvaluatedBuild is { } build)
        {
            if (proof != to || to.Status != WorkstreamGateStatuses.Pending)
                throw new InvalidOperationException("Evaluation evidence must identify a pending destination milestone.");
            await RequireEvaluationAsync(project, build, target, milestones, definition.DefinitionJson, ct);
        }
        else if (proof == from && source.Position == 0 && to.Status == WorkstreamGateStatuses.Pending)
        {
            if (from.Status != WorkstreamGateStatuses.Approved)
                await RequireInitialEvidenceAsync(project, from, ct);
        }
        else if (proof != to || to.Status != WorkstreamGateStatuses.Approved)
            throw new InvalidOperationException("The destination milestone has not been approved.");

        project.LifecycleStage = request.ToStage;
        project.Revision++;
        project.UpdatedAt = now;
        var result = new MutationResponse(true, project.Revision, null, $"Recorded phase {request.ToStage}.");
        db.DurableMutationReceipts.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = org, PrincipalId = actor, ResourceKey = resource,
            MutationKey = request.IdempotencyKey, ContentDigest = digest, ResultJson = JsonSerializer.Serialize(result, Web), CreatedAt = now
        });
        var change = new GenericResourceEvent(Guid.NewGuid(), now,
            new(org, project.Id, null, null, null, proof.MilestoneId, proof.Id, Guid.NewGuid(), null, project.ProfileKey),
            "Workstream", project.Id, project.Revision, project.ProfileKey!, "lifecycle.advanced",
            JsonSerializer.SerializeToElement(new { actor, request.FromStage, request.ToStage, request.GateId,
                request.ExpectedGateRevision, request.ProfileDefinitionDigest, request.EvaluatedBuild }, Web));
        db.AgentPlatformEventOutbox.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = org, EventType = WorkstreamEventNames.ChangedV2,
            DataJson = JsonSerializer.Serialize(change, Web), IdempotencyKey = $"{WorkstreamEventNames.ChangedV2}:{project.Id:N}:{project.Revision}",
            Status = AgentPlatformEventOutboxStatus.Pending, OccurredAt = now, NextAttemptAt = now
        });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return result;
    }

    // A sparse plan may cross unselected profile stages, never an undeclared edge or an owner boundary.
    private static void ValidateSelectedPath(string json, string from, string to, HashSet<string> reserved)
    {
        using var document = JsonDocument.Parse(json);
        var stages = document.RootElement.GetProperty("lifecycle").GetProperty("stages").EnumerateArray()
            .Select(s => s.GetProperty("key").GetString()!).ToArray();
        int start = Array.IndexOf(stages, from), end = Array.IndexOf(stages, to);
        if (start < 0 || end <= start) throw new InvalidOperationException("Invalid milestone sequence.");
        for (var i = start + 1; i <= end; i++)
        {
            WorkstreamManagedActionExecutor.ValidateLifecycleTransition(json, stages[i - 1], stages[i]);
            if (reserved.Contains(stages[i]) || document.RootElement.TryGetProperty("milestones", out var definitions) &&
                definitions.EnumerateArray().Any(m => m.GetProperty("stage").GetString() == stages[i] &&
                    (reserved.Contains(m.GetProperty("key").GetString()!) ||
                    reserved.Contains(WorkstreamGatePolicy.Decide(m.GetProperty("key").GetString()!)) ||
                    m.TryGetProperty("requiredReviewerRoleKeys", out var roles) &&
                    roles.EnumerateArray().Any(r => r.GetString() == "human-owner"))))
                throw new InvalidOperationException("approval_required:An intermediate milestone requires human review.");
        }
    }

    private static HashSet<string> Keys(string json) => JsonSerializer.Deserialize<HashSet<string>>(json, Web)!;

    private async Task RequireInitialEvidenceAsync(Workstream project, WorkstreamGateRecord gate, CancellationToken ct)
    {
        if (!HasInitialSubmission(gate) || !await db.ActionProposals.AnyAsync(p => p.Id == project.SourceProposalId &&
                p.OrganizationId == project.OrganizationId && p.ActionType == "workstream.create.v2" && p.Status == ProposalStatus.Approved, ct))
            throw new InvalidOperationException("The approved project did not supply this initial milestone.");
        var evidence = JsonSerializer.Deserialize<EvidenceReference[]>(gate.EvidenceJson, Web)!;
        if (evidence.Length == 0 || !Keys(gate.RequiredEvidenceTypeKeysJson).SetEquals(evidence.Select(e => e.TypeKey)))
            throw new InvalidOperationException("Initial plan evidence is incomplete.");
        foreach (var item in evidence)
            if (item.Kind != "artifact" || item.Status != "Accepted" || string.IsNullOrWhiteSpace(item.Digest) ||
                !await db.ArtifactRevisions.AnyAsync(r => r.OrganizationId == project.OrganizationId && r.ArtifactId == item.ResourceId &&
                    r.Id == item.RevisionId && r.Status == ArtifactRevisionStatus.Accepted && r.ContentSha256 == item.Digest &&
                    r.Artifact!.OrganizationId == project.OrganizationId && r.Artifact.WorkstreamId == project.Id &&
                    r.Artifact.DocumentType == item.TypeKey && r.Artifact.AcceptedRevisionId == r.Id && r.Artifact.ArchivedAt == null, ct))
                throw new InvalidOperationException("The approved initial evidence is no longer current.");
    }

    private async Task RequireEvaluationAsync(Workstream project, EvaluatedBuildMilestone proof, WorkstreamMilestoneRecord target,
        List<WorkstreamMilestoneRecord> milestones, string definitionJson, CancellationToken ct)
    {
        var org = project.OrganizationId;
        var package = await db.ArtifactPackages.AsNoTracking().Include(p => p.Members).SingleOrDefaultAsync(p =>
            p.Id == proof.PackageId && p.OrganizationId == org && p.WorkstreamId == project.Id && p.ArchivedAt == null &&
            p.Version == proof.PackageVersion && p.Status == ArtifactDocumentStatus.Approved && p.AcceptedAt != null, ct);
        if (package is null || package.Members.Count == 0)
            throw new InvalidOperationException("An approved project package is required.");
        var ids = package.Members.Select(m => m.ArtifactId).ToList();
        var current = await db.ArtifactRevisions.AsNoTracking().Where(r => r.OrganizationId == org && ids.Contains(r.ArtifactId) &&
            r.Status == ArtifactRevisionStatus.Accepted && r.Artifact!.OrganizationId == org && r.Artifact.WorkstreamId == project.Id &&
            r.Artifact.ArchivedAt == null && r.Artifact.AcceptedRevisionId == r.Id).Select(r => new { r.ArtifactId, r.Id }).ToListAsync(ct);
        if (package.Members.Any(m => !current.Any(r => r.ArtifactId == m.ArtifactId && r.Id == m.AcceptedRevisionId)))
            throw new InvalidOperationException("The approved package has stale evidence.");
        var build = await db.DeliveryBuilds.AsNoTracking().SingleOrDefaultAsync(b => b.OrganizationId == org &&
            b.WorkstreamId == project.Id && b.Id == proof.BuildId && b.SourceRevision == proof.SourceRevision &&
            b.Status == DeliveryBuildStatuses.Succeeded, ct);
        if (build is null || string.IsNullOrWhiteSpace(proof.SourceRevision) ||
            JsonSerializer.Deserialize<BuildExecutionProvenance>(build.ProvenanceJson, Web)?.SourceRevision != proof.SourceRevision ||
            JsonSerializer.Deserialize<BuildOutputManifestEntry[]>(build.OutputsJson, Web) is not { Length: > 0 } ||
            await db.DeliveryValidations.AnyAsync(v => v.OrganizationId == org && v.BuildId == proof.BuildId &&
                (v.WorkstreamId != project.Id || v.Status == "Failed" || v.Status == "Blocked"), ct))
            throw new InvalidOperationException("A successful build with matching provenance and no blocking validation is required.");
        var evaluation = await db.EvaluationSessions.AsNoTracking().SingleOrDefaultAsync(e => e.OrganizationId == org &&
            e.WorkstreamId == project.Id && e.Id == proof.EvaluationId && e.BuildId == proof.BuildId &&
            e.Revision == proof.EvaluationRevision && e.Status == "Completed", ct);
        // Later milestones can require the same evidence types. Only the first such phase can be entered
        // from a verified evaluation alone. Subsequent advances need their own recorded approvals.
        var required = Keys(target.RequiredEvidenceTypeKeysJson);
        using var definition = JsonDocument.Parse(definitionJson);
        if (evaluation is null || evaluation.UpdatedAt < package.AcceptedAt ||
            !definition.RootElement.TryGetProperty("artifactTypes", out var types) ||
            !required.Remove(evaluation.TypeKey) || required.Count != 1 ||
            !types.EnumerateArray().Any(t => required.Contains(t.GetProperty("key").GetString()!)) ||
            types.EnumerateArray().Any(t => t.GetProperty("key").GetString() == evaluation.TypeKey) ||
            milestones.FirstOrDefault(m => Keys(m.RequiredEvidenceTypeKeysJson).Contains(evaluation.TypeKey)) != target ||
            JsonSerializer.Deserialize<JsonElement>(evaluation.ReportJson).ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The evaluation does not match the current project milestone.");
        var observations = JsonSerializer.Deserialize<EvidenceReference[]>(evaluation.EvidenceJson, Web)!;
        if (observations.Any(r => r.ResourceId == build.Id && r.Status is "Failed" or "Blocked") ||
            !observations.Any(r => r.Kind == "build" && r.ResourceId == build.Id && r.Digest == proof.SourceRevision && r.Status == "Passed"))
            throw new InvalidOperationException("The milestone needs a passing evaluation of this exact build.");
    }
}
