using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Policy = CSweet.WorkManagement.Contracts.WorkstreamGatePolicy;
using State = CSweet.WorkManagement.Contracts.WorkstreamGateStatuses;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Resolve current evidence from the approved project. No event or model can supply proof.</summary>
public sealed class WorkstreamGateReviewService(CSweetDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static T[] Items<T>(string json) => JsonSerializer.Deserialize<T[]>(json, Web) ?? [];
    private static string Brief(string? text) => text is { Length: > 1200 } ? text[..1200] : text ?? "";

    public async Task<Dictionary<Guid, WorkstreamGateReview>> ReadAsync(Workstream project, Guid manager,
        IReadOnlyList<WorkstreamGateRecord> gates, CancellationToken ct)
    {
        if (manager != project.AccountableManagerOrganizationUserId)
            throw new UnauthorizedAccessException("Only the accountable manager may request review context.");
        var org = project.OrganizationId;
        var envelope = await db.WorkstreamAuthorityEnvelopes.AsNoTracking().SingleAsync(a =>
            a.OrganizationId == org && a.WorkstreamId == project.Id, ct);
        var grants = Items<string>(envelope.AgentAuthorizedActionKeysJson);
        var reserved = Items<string>(envelope.HumanRequiredActionKeysJson);
        var managed = grants.Contains(Policy.Managed);
        var types = gates.SelectMany(g => Items<string>(g.RequiredEvidenceTypeKeysJson)).Distinct().ToArray();
        var candidates = await EvidenceAsync(project, types, grants, ct);
        var tasks = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org && t.Board != null &&
                t.Board.WorkstreamId == project.Id && t.Board.ManagerOrganizationUserId == manager && t.ArchivedAt == null &&
                t.Status == WorkTaskStatus.Completed)
            .OrderByDescending(t => t.UpdatedAt).ThenBy(t => t.Id).Take(24)
            .Select(t => new { t.Id, t.Identifier, t.Title, t.ResultSummary, t.Revision }).ToListAsync(ct);
        var sprints = await db.WorkSprints.AsNoTracking().Where(s => s.OrganizationId == org && s.Board != null &&
                s.Board.WorkstreamId == project.Id && s.Board.ManagerOrganizationUserId == manager &&
                s.Status == WorkSprintStatus.Completed)
            .OrderByDescending(s => s.CompletedAt).ThenBy(s => s.Id).Take(4)
            .Select(s => new { s.Id, s.Name, s.Goal, s.Revision }).ToListAsync(ct);
        var work = sprints.Select(s => $"Sprint {s.Name} ({s.Id:N}/{s.Revision}) {Brief(s.Goal)}")
            .Concat(tasks.Select(t => $"{t.Identifier ?? t.Id.ToString("N")} (r{t.Revision}) {t.Title} {Brief(t.ResultSummary)}")).ToArray();
        return gates.ToDictionary(g => g.Id, g =>
        {
            var required = Items<string>(g.RequiredEvidenceTypeKeysJson);
            var roles = Items<string>(g.RequiredReviewerRoleKeysJson);
            var canDecide = managed && (envelope.ExpiresAt == null || envelope.ExpiresAt > clock.GetUtcNow()) &&
                !roles.Contains("human-owner") && !reserved.Intersect(["*", g.Key, g.LifecycleStage, Policy.Decide(g.Key)]).Any() &&
                grants.Contains(Policy.Decide(g.Key));
            return new WorkstreamGateReview(required, roles, required.Where(candidates.ContainsKey).Select(t => candidates[t]).ToArray(),
                Items<EvidenceReference>(g.EvidenceJson), g.SubmissionSummary, g.DecisionRationale, managed, canDecide,
                g.SubmittedByOrganizationUserId == manager, work);
        });
    }

    private async Task<Dictionary<string, GateEvidence>> EvidenceAsync(Workstream project, string[] types,
        string[] grants, CancellationToken ct)
    {
        var org = project.OrganizationId;
        var found = new Dictionary<string, GateEvidence>(StringComparer.Ordinal);
        var documentTypes = types.Where(t => !grants.Contains(Policy.Build(t))).ToArray();
        var documents = await db.ArtifactRevisions.AsNoTracking().Where(r => r.OrganizationId == org &&
            r.Artifact!.OrganizationId == org && r.Artifact.WorkstreamId == project.Id && r.Artifact.ArchivedAt == null &&
            r.Status == ArtifactRevisionStatus.Accepted && r.Id == r.Artifact.AcceptedRevisionId &&
            documentTypes.Contains(r.Artifact.DocumentType)).OrderByDescending(r => r.Artifact!.UpdatedAt).ThenBy(r => r.Id)
            .Select(r => new { r.ArtifactId, r.Id, r.ContentSha256, r.Artifact!.DocumentType, r.Artifact.Title,
                Text = r.Content.Substring(0, Math.Min(1200, r.Content.Length)) }).Take(64).ToListAsync(ct);
        foreach (var doc in documents.Where(d => !string.IsNullOrWhiteSpace(d.ContentSha256)))
            found.TryAdd(doc.DocumentType, new(new("artifact", doc.ArtifactId, doc.Id, doc.ContentSha256,
                doc.DocumentType, "Accepted"), $"{doc.Title} {doc.Text}"));

        var build = await db.DeliveryBuilds.AsNoTracking().Where(b => b.OrganizationId == org && b.WorkstreamId == project.Id &&
                b.CertificationRunId == null && (b.Status == DeliveryBuildStatuses.Succeeded || b.Status == "Failed"))
            .OrderByDescending(b => b.UpdatedAt).ThenByDescending(b => b.Id).FirstOrDefaultAsync(ct);
        if (build?.Status == DeliveryBuildStatuses.Succeeded && !string.IsNullOrWhiteSpace(build.SourceRevision) &&
            JsonSerializer.Deserialize<BuildExecutionProvenance>(build.ProvenanceJson, Web)?.SourceRevision == build.SourceRevision &&
            Items<BuildOutputManifestEntry>(build.OutputsJson).Length > 0 &&
            !await db.DeliveryValidations.AnyAsync(v => v.OrganizationId == org && v.BuildId == build.Id &&
                (v.Status == "Failed" || v.Status == "Blocked"), ct))
        {
            foreach (var type in types.Where(t => grants.Contains(Policy.Build(t))))
                found[type] = new(new("build", build.Id, null, build.SourceRevision, type, "Succeeded"), build.TargetKey);
            var evaluations = await db.EvaluationSessions.AsNoTracking().Where(e => e.OrganizationId == org &&
                    e.WorkstreamId == project.Id && e.BuildId == build.Id && types.Contains(e.TypeKey) && e.Status == "Completed")
                .OrderByDescending(e => e.UpdatedAt).ThenByDescending(e => e.Id).Take(32).ToListAsync(ct);
            foreach (var e in evaluations.DistinctBy(e => e.TypeKey))
            {
                var evidence = Items<EvidenceReference>(e.EvidenceJson);
                if (JsonSerializer.Deserialize<JsonElement>(e.ReportJson).ValueKind != JsonValueKind.Object ||
                    evidence.Any(x => x.ResourceId == build.Id && x.Status is "Failed" or "Blocked") ||
                    !evidence.Any(x => x.Kind == "build" && x.ResourceId == build.Id && x.Digest == build.SourceRevision && x.Status == "Passed"))
                    continue;
                found[e.TypeKey] = new(new("evaluation", e.Id, null, WorkDeliveryService.Digest(new { e.Revision, e.ReportJson, build.SourceRevision }),
                    e.TypeKey, "Passed"), Brief(e.ReportJson));
            }
        }
        var releases = await db.ReleaseReadinessRecords.AsNoTracking().Where(r => r.OrganizationId == org &&
                r.WorkstreamId == project.Id && types.Contains(r.TypeKey))
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).Take(16).ToListAsync(ct);
        foreach (var r in releases.DistinctBy(r => r.TypeKey).Where(r => r.Status == "Ready" &&
                     !Items<ReviewFinding>(r.FindingsJson).Any(f => f.Blocking)))
            found[r.TypeKey] = new(new("release-readiness", r.Id, null, WorkDeliveryService.Digest(new { r.Revision, r.EvidenceJson }),
                r.TypeKey, "Ready"), Brief(r.EvidenceJson));
        return found;
    }

    public async Task ApplyPlanAsync(Workstream project, WorkstreamGatePlan plan, Guid owner, CancellationToken ct)
    {
        var gates = await db.WorkstreamGates.Where(g => g.OrganizationId == project.OrganizationId && g.WorkstreamId == project.Id)
            .ToListAsync(ct);
        var authority = await db.WorkstreamAuthorityEnvelopes.SingleAsync(a => a.OrganizationId == project.OrganizationId &&
            a.WorkstreamId == project.Id, ct);
        var grants = Items<string>(authority.AgentAuthorizedActionKeysJson).ToHashSet();
        var reserved = Items<string>(authority.HumanRequiredActionKeysJson);
        if (grants.Contains(Policy.Managed) || !grants.Contains("gate-submit") || authority.ExpiresAt <= clock.GetUtcNow() ||
            reserved.Intersect(["*", "gate-submit"]).Any() || plan.SelectedKeys is not { Count: > 0 } ||
            plan.SelectedKeys.Distinct().Count() != plan.SelectedKeys.Count ||
            plan.SelectedKeys.Except(gates.Select(g => g.Key)).Any() ||
            string.IsNullOrWhiteSpace(plan.BuildTypeKey) || !gates.Any(g => Items<string>(g.RequiredEvidenceTypeKeysJson).Contains(plan.BuildTypeKey)))
            throw new InvalidOperationException("Select current milestones for an existing delegated project.");
        grants.Add(Policy.Managed);
        grants.Add(Policy.Build(plan.BuildTypeKey));
        foreach (var gate in gates)
        {
            if (!plan.SelectedKeys.Contains(gate.Key))
            {
                if (gate.Status != State.Pending || gate.Revision != 1 || gate.LifecycleStage == project.LifecycleStage ||
                    gate.DecidedAt.HasValue || gate.SubmittedAt.HasValue || Items<EvidenceReference>(gate.EvidenceJson).Length > 0)
                    throw new InvalidOperationException("A current or reviewed gate must be retained.");
                gate.Status = State.NotApplicable;
                gate.DecisionRationale = "Outside the owner-approved delivery scope.";
                gate.DecidedAt = clock.GetUtcNow();
                gate.DecidedByOrganizationUserId = owner;
                gate.Revision++;
            }
            else if (!Items<string>(gate.RequiredReviewerRoleKeysJson).Contains("human-owner") &&
                !reserved.Intersect([gate.Key, gate.LifecycleStage, Policy.Decide(gate.Key)]).Any())
                grants.Add(Policy.Decide(gate.Key));
        }
        authority.AgentAuthorizedActionKeysJson = JsonSerializer.Serialize(grants.Order(), Web);
        authority.UpdatedAt = clock.GetUtcNow();
        authority.Revision++;
    }

    public async Task ValidateAsync(Workstream project, WorkstreamGateRecord gate, Guid? agent,
        IReadOnlyList<EvidenceReference> evidence, bool deciding, bool progress, CancellationToken ct, bool negativeDecision = false)
    {
        if (gate.Status == State.NotApplicable) throw new InvalidOperationException("This gate is outside the approved scope.");
        var envelope = await db.WorkstreamAuthorityEnvelopes.AsNoTracking().SingleOrDefaultAsync(a =>
            a.OrganizationId == project.OrganizationId && a.WorkstreamId == project.Id, ct);
        var grants = envelope == null ? [] : Items<string>(envelope.AgentAuthorizedActionKeysJson);
        if (!grants.Contains(Policy.Managed) && !progress) return;
        if (project.Status is not (WorkstreamStatus.Approved or WorkstreamStatus.Active))
            throw new InvalidOperationException("A closed project cannot accept new gate activity.");
        var reserved = envelope == null ? [] : Items<string>(envelope.HumanRequiredActionKeysJson);
        if (agent.HasValue && (agent != project.AccountableManagerOrganizationUserId || envelope == null ||
            envelope.ExpiresAt <= clock.GetUtcNow() || !grants.Contains("gate-submit") ||
            reserved.Intersect(["*", "gate-submit"]).Any() ||
            deciding && (!grants.Contains(Policy.Decide(gate.Key)) ||
                Items<string>(gate.RequiredReviewerRoleKeysJson).Contains("human-owner") ||
                reserved.Intersect([gate.Key, gate.LifecycleStage, Policy.Decide(gate.Key)]).Any())))
            throw new UnauthorizedAccessException("Gate management has not been delegated.");
        if (progress)
        {
            if (!grants.Contains(Policy.Managed) || gate.Status is not (State.Pending or State.ChangesRequired) || evidence.Count != 0)
                throw new InvalidOperationException("Progress requires an open gate and no submitted evidence.");
            return;
        }
        if (agent.HasValue && gate.Status == State.Submitted && gate.SubmittedByOrganizationUserId != agent &&
            !WorkstreamLifecycleService.HasInitialSubmission(gate))
            throw new InvalidOperationException("Another reviewer owns the submission.");
        if (deciding && negativeDecision) return;
        var required = Items<string>(gate.RequiredEvidenceTypeKeysJson);
        var current = await EvidenceAsync(project, required, grants, ct);
        if (required.Length == 0 || evidence.Count != required.Length ||
            required.Any(type => !current.TryGetValue(type, out var proof) || !evidence.Contains(proof.Reference)))
            throw new DbUpdateConcurrencyException("Refresh the gate. Its exact project evidence is missing or has changed.");
        if (!deciding && gate.Status is State.ChangesRequired or State.Submitted &&
            Items<EvidenceReference>(gate.EvidenceJson).ToHashSet().SetEquals(evidence))
            throw new InvalidOperationException("Requested changes require revised evidence.");
    }
}
