using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

// Acceptance is historical. Recheck in a fresh scope so later revocation, expiry, and missed events
// are visible even when nobody is currently looking at the completed project.
public sealed class DeliveryAcceptanceReview(CSweetDbContext db, TimeProvider clock, IOutcomeCandidateCheck candidates)
{
    public async Task<bool> CheckAsync(Guid org, Guid id, long revision, CancellationToken ct)
    {
        var project = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(p =>
            p.OrganizationId == org && p.Id == id && p.Status == WorkstreamStatus.Completed && p.Revision == revision, ct);
        if (project == null) return false;
        var records = db.WorkOutcomeRecords.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.WorkstreamId == id && x.Revision == revision);
        if (await records.AnyAsync(x => x.Key == WorkOutcomeService.ReviewKey, ct)) return false;
        var saved = await records.SingleOrDefaultAsync(x => x.Key == WorkOutcomeService.AcceptanceKey, ct);
        if (saved == null) return false;
        var receipt = Decode<DeliveryAcceptance>(saved.DataJson);
        try
        {
            var result = await WorkstreamDeliveryCompletionValidator.ValidateAsync(db, project, receipt.Final, ct, candidates, clock);
            if (result.Acceptance is { } current && current.Basis.Digest == receipt.Basis.Digest &&
                current.ExecutionId == receipt.ExecutionId && current.Candidate.Digest == receipt.Candidate.Digest &&
                Digest(current.Outcomes) == Digest(receipt.Outcomes)) return false;
        }
        catch (InvalidOperationException) { /* No longer independently verifiable. */ }

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await new Core.ProjectWorkPolicy(db, clock).LockAsync(org, ct);
        if (await records.AnyAsync(x => x.Key == WorkOutcomeService.ReviewKey, ct) ||
            !await db.Workstreams.AsNoTracking().AnyAsync(p => p.Id == id && p.OrganizationId == org &&
                p.Status == WorkstreamStatus.Completed && p.Revision == revision, ct)) return false;
        var now = clock.GetUtcNow();
        var review = new { acceptanceRevision = revision, receipt.Final.PlanId, receipt.ExecutionId,
            owner = project.AccountableManagerOrganizationUserId, reason = "proof-needs-review" };
        db.WorkOutcomeRecords.Add(new() { OrganizationId = org, WorkstreamId = id, Revision = revision,
            Key = WorkOutcomeService.ReviewKey, ApprovedRevision = saved.ApprovedRevision, CreatedAt = now, DataJson = Encode(review) });
        var changed = new GenericResourceEvent(Guid.NewGuid(), now,
            new(org, id, null, null, null, null, null, receipt.Final.PlanId, null, project.ProfileKey),
            "Workstream", id, revision, project.ProfileKey ?? "workstream", "delivery.review-required", JsonSerializer.SerializeToElement(review, Json));
        db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, EventType = WorkstreamEventNames.ChangedV2,
            IdempotencyKey = $"acceptance-review:{id:N}:{revision}", DataJson = Encode(changed),
            Status = AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return true;
    }
}

internal sealed class DeliveryAcceptanceReviewWorker(IServiceScopeFactory factory, ILogger<DeliveryAcceptanceReviewWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var offset = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                var batch = await db.WorkOutcomeRecords.AsNoTracking().Where(r => r.Key == WorkOutcomeService.AcceptanceKey &&
                    db.Workstreams.Any(p => p.Id == r.WorkstreamId && p.OrganizationId == r.OrganizationId &&
                        p.Status == WorkstreamStatus.Completed && p.Revision == r.Revision) &&
                    !db.WorkOutcomeRecords.Any(q => q.WorkstreamId == r.WorkstreamId && q.OrganizationId == r.OrganizationId &&
                        q.Key == WorkOutcomeService.ReviewKey && q.Revision == r.Revision))
                    .OrderBy(r => r.CreatedAt).ThenBy(r => r.WorkstreamId).Skip(offset).Take(20)
                    .Select(r => new { r.OrganizationId, r.WorkstreamId, r.Revision }).ToArrayAsync(stoppingToken);
                offset = batch.Length == 20 ? offset + 20 : 0;
                foreach (var entry in batch)
                {
                    try
                    {
                        await using var item = factory.CreateAsyncScope();
                        await item.ServiceProvider.GetRequiredService<DeliveryAcceptanceReview>()
                            .CheckAsync(entry.OrganizationId, entry.WorkstreamId, entry.Revision, stoppingToken);
                    }
                    catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                    { logger.LogWarning(e, "Cannot recheck acceptance for project {Project}", entry.WorkstreamId); }
                }
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning(e, "Acceptance discovery will resume on the next pass"); }
        }
    }
}
