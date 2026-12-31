using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Orchestration.Preview;

public sealed record Section(int Count, string Digest);
public sealed record TaskPin(Guid TaskId, Guid? BoardId, long Revision, string Status, Guid? PolicyRevisionId,
    string? Stage, string? Package, string Wait, string Action);

/// <summary>A quiescent upgrade comparison. Never assigns work or infers permission to resume it.</summary>
public sealed record AdoptionSnapshot(int Format, Guid Organization, DateTimeOffset ObservedAt,
    SortedDictionary<string, Section> Sections, TaskPin[] Work)
{
    public string[] Differences(AdoptionSnapshot after)
    {
        if (Format != after.Format || Organization != after.Organization)
            throw new InvalidDataException("Use the same business and snapshot format.");
        var changed = Sections.Keys.Union(after.Sections.Keys)
            .Where(k => Sections.GetValueOrDefault(k) != after.Sections.GetValueOrDefault(k)).ToList();
        if (!Work.SequenceEqual(after.Work)) changed.Add("task routing");
        return changed.ToArray();
    }

    public static async Task<AdoptionSnapshot> ReadAsync(CSweetDbContext db, Guid org, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", token);
        if (org == Guid.Empty || !await db.CoreOrganizations.AnyAsync(o => o.Id == org, token))
            throw new InvalidOperationException("The specified business was not found.");
        var key = org.ToString();
        var sections = new SortedDictionary<string, Section>(StringComparer.Ordinal);
        // Read the mapped scalar values once per row, including concurrency counters, attempt budgets,
        // approval revisions and receipt contents. Retain fixed-size hashes only. No navigation traversal.
        async Task Observe<T>(IQueryable<T> query) where T : class
        {
            var props = db.Model.FindEntityType(typeof(T))!.GetProperties().Where(p => !p.IsShadowProperty())
                .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.PropertyInfo
                    ?? throw new InvalidOperationException("Unmapped property.")).ToArray();
            var hashes = new List<byte[]>();
            await foreach (var row in query.AsNoTracking().AsAsyncEnumerable().WithCancellation(token))
                hashes.Add(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(props.Select(p => p.GetValue(row)))));
            hashes.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
            using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var hash in hashes) aggregate.AppendData(hash);
            sections.Add(typeof(T).Name, new(hashes.Count, Convert.ToHexStringLower(aggregate.GetHashAndReset())));
        }

        var tasks = db.CoreWorkTasks.Where(t => t.OrganizationId == org);
        var installs = db.AgentInstallations.Where(i => i.BusinessId == key);
        var jobs = db.AgentWorkItems.Where(i => i.OrganizationId == key);
        var runs = db.WorkSprintExecutions.Where(r => r.OrganizationId == org);
        var items = db.WorkItemExecutions.Where(i => runs.Any(r => r.Id == i.SprintExecutionId));
        var stages = db.WorkStageExecutions.Where(s => items.Any(i => i.Id == s.ItemExecutionId));
        var deliveries = db.WorkDeliveryExecutions.Where(e => e.Plan!.OrganizationId == org);
        await Observe(db.Workstreams.Where(p => p.OrganizationId == org));
        await Observe(db.WorkBoards.Where(b => b.OrganizationId == org));
        await Observe(db.WorkSprints.Where(s => s.OrganizationId == org));
        await Observe(tasks);
        await Observe(db.WorkItemDependencies.Where(d => tasks.Any(t => t.Id == d.WorkItemId)));
        await Observe(db.WorkOrchestrationPolicies.Where(p => p.OrganizationId == org));
        await Observe(db.WorkOrchestrationPolicyRevisions.Where(p => p.OrganizationId == org));
        await Observe(runs);
        await Observe(items);
        await Observe(stages);
        await Observe(db.WorkExecutionAttempts.Where(a => stages.Any(s => s.Id == a.StageExecutionId)));
        await Observe(db.WorkItemStageAssignments.Where(a => a.OrganizationId == org));
        await Observe(installs);
        await Observe(db.AgentPackageVersions.Where(p => installs.Any(i => i.PackageVersionId == p.Id)));
        await Observe(db.ScopedActionGrants.Where(g => g.OrganizationId == org));
        await Observe(db.AgentInstallationGrants.Where(g => installs.Any(i => i.Id == g.AgentInstallationId)));
        await Observe(jobs);
        await Observe(db.AgentWorkAttempts.Where(a => jobs.Any(j => j.Id == a.AgentWorkItemId)));
        await Observe(db.WorkItemApprovals.Where(a => a.OrganizationId == org));
        await Observe(db.CoreArtifacts.Where(a => a.OrganizationId == org));
        await Observe(db.SourceControlPublications.Where(p => p.OrganizationId == org));
        await Observe(db.CoreApprovals.Where(a => db.CoreArtifacts.Any(b => b.OrganizationId == org && b.Id == a.ArtifactId)));
        await Observe(db.WorkstreamDecisions.Where(d => d.OrganizationId == org));
        await Observe(db.WorkOutcomeRecords.Where(r => r.OrganizationId == org));
        await Observe(db.WorkQualityRuns.Where(r => r.OrganizationId == org));
        await Observe(db.WorkDeliveryPlans.Where(p => p.OrganizationId == org));
        await Observe(db.Set<WorkDeliveryFinding>().Where(f => f.OrganizationId == org));
        await Observe(deliveries);
        await Observe(db.WorkDeliveryPromotions.Where(p => deliveries.Any(e => e.Id == p.ExecutionId)));
        await Observe(db.WorkTaskIntegrationReceipts.Where(r => r.OrganizationId == org));
        await Observe(db.DurableMutationReceipts.Where(r => r.OrganizationId == org));
        await Observe(db.WorkDeliveryMutationReceipts.Where(r => r.OrganizationId == org));
        await Observe(db.WorkSprintMutationReceipts.Where(r => r.OrganizationId == org));
        await Observe(db.WorkItemMutationReceipts.Where(r => r.OrganizationId == org));
        await Observe(db.AgentPlatformEventOutbox.Where(o => o.OrganizationId == org));

        var pins = new List<TaskPin>();
        var preview = from t in tasks
                      from current in items.Where(i => i.WorkItemId == t.Id)
                          .OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id).Take(1).DefaultIfEmpty()
                      from installed in installs.Where(i => t.AssignedAgentInstallationId == i.Id).DefaultIfEmpty()
                      orderby t.Id
                      select new { t.Id, t.BoardId, t.Revision, t.Status, t.ClaimExpiresAt,
                          Decision = t.WaitingOnOrganizationUserId != null, Dependency = t.WaitingDependencyJson != null,
                          Waiting = t.WaitingReason != null, Blocked = t.BlockReason != null,
                          Policy = (Guid?)current.SprintExecution!.PolicyRevisionId, current.CurrentStageKey,
                          installed.PackageVersion!.Version };
        await foreach (var t in preview.AsAsyncEnumerable().WithCancellation(token))
        {
            var wait = t.Decision ? "owner" : t.Dependency ? "dependency" : t.Waiting ? "wait" : t.Blocked ? "block" : "none";
            var action = t.ClaimExpiresAt.HasValue ? "preserve claim and check lease" :
                wait == "owner" ? "preserve decision" : wait != "none" ? "check current prerequisite" : "preserve";
            pins.Add(new(t.Id, t.BoardId, t.Revision, t.Status.ToString(), t.Policy, t.CurrentStageKey, t.Version, wait, action));
        }
        await tx.CommitAsync(token);
        return new(1, org, DateTimeOffset.UtcNow, sections, pins.ToArray());
    }
}
