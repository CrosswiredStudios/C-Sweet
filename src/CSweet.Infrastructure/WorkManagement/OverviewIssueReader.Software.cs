using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Contracts.Core;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class OverviewIssueReader
{
    private static async Task<OverviewSoftwareReview?> SoftwareAttentionAsync(CSweetDbContext db, Guid org,
        Guid project, DateTimeOffset now, CancellationToken ct)
    {
        var pending = await new SoftwareReviews(db, org, project, now).OwnerPendingAsync(ct);
        // Review a whole manifest together. Keep unrelated jobs out of Select all,
        // and send only the actual outstanding choices with their current revisions.
        var first = await pending.OrderBy(x => x.Id).Select(x => new { x.OperationId }).FirstOrDefaultAsync(ct);
        if (first == null) return null;
        var batch = pending.Where(x => x.OperationId == first.OperationId);
        const int pageSize = 256; // maximum managed npm manifest
        // DeliveryComputeTest uses these project-scoped environment keys for independent testing.
        var testKey = $"project-test:{project:N}";
        var networkTestKey = $"project-test-internet:{project:N}";
        var operations = from op in db.ComputeOperations
                         join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
                         where op.OrganizationId == org && env.OrganizationId == org && env.WorkstreamId == project
                         select new { op.Id, op.Action, env.ProviderId, Testing = env.DesiredEnvironmentKey == testKey ||
                             env.DesiredEnvironmentKey == networkTestKey };
        var rows = await batch.OrderBy(x => x.Id).Take(pageSize).Select(x => new
        {
            x.Id, x.Revision, x.ItemJson, x.OperationId, x.Reason,
            Requester = db.CoreOrganizationUsers.Where(u => u.OrganizationId == org && u.AgentInstallationId == x.Requester)
                .OrderByDescending(u => u.IsActive).Select(u => u.DisplayName).FirstOrDefault(),
            Compute = operations.FirstOrDefault(op => op.Id == x.OperationId),
            Commit = db.Set<PipelineRun>().Where(r => r.WorkstreamId == project && r.BuildId == x.OperationId)
                .Select(r => r.CommitSha).FirstOrDefault() ??
                db.DeliveryBuilds.Where(b => b.OrganizationId == org && b.WorkstreamId == project && b.Id == x.OperationId)
                    .Select(b => b.SourceRevision).FirstOrDefault()
        }).ToArrayAsync(ct);
        if (rows.Length == 0) return null;

        var items = rows.Select(x => JsonSerializer.Deserialize<SoftwareItem>(x.ItemJson)!).ToArray();
        var images = items.Where(IsImage).Select(i => i.Version).Distinct().ToArray();
        var registered = images.Length == 0 ? [] : await db.Set<ComputeImageInventory>()
            .Where(i => i.OrganizationId == org && images.Contains(i.ImageDigest))
            .Select(i => i.ImageDigest).ToArrayAsync(ct);
        var requests = rows.Select((row, index) =>
        {
            var item = items[index];
            var operation = row.Compute?.Action switch
            {
                InfrastructureActions.Provision => "Create a project environment",
                InfrastructureActions.Start => "Start a project environment",
                InfrastructureActions.Restart => "Restart a project environment",
                InfrastructureActions.Execute => "Run a command in a project environment",
                not null => "Project compute operation",
                _ when !string.IsNullOrEmpty(row.Commit) => $"Build {row.Commit[..Math.Min(12, row.Commit.Length)]}",
                _ => null
            };
            return new OverviewSoftwareRequest(new(row.Id, row.Revision), item,
                string.IsNullOrWhiteSpace(row.Requester) ? "the project team" : row.Requester,
                row.OperationId, operation, row.Reason, IsImage(item) ? registered.Contains(item.Version) : null,
                IsImage(item) && OfficeComputePlacement.IsOfficeProvider(row.Compute?.ProviderId) &&
                    item.Name == OfficeComputePlacement.TemplateId(item.Version), row.Compute?.Testing == true,
                !string.IsNullOrEmpty(row.Commit));
        }).ToArray();
        var count = Math.Max(rows.Length, await pending.CountAsync(ct));
        return new(count, requests);
    }

    private static string SoftwareQuestion(OverviewSoftwareReview review, string project)
    {
        if (review.Requests.Count > 1)
            return review.Requests.All(x => x.Item.Kind == "library" && x.ForTesting)
                ? $"Can the team use these {review.Requests.Count} libraries to test {project}?"
                : $"Can the team use these programs for {project}?";
        var request = review.Requests[0];
        var name = request.IsOfficeImage ? "a C-Sweet computer" : request.InventoryRegistered != null ? "this computer setup" : request.Item.Name;
        return request.ForTesting
            ? $"Can {request.Requester} use {name} to test {project}?"
            : $"Can {request.Requester} use {name} for {project}?";
    }

    private static bool IsImage(SoftwareItem item) => item.Kind == "tool" &&
        ComputeSoftware.ValidDigest(item.Version) && item.Source == "image:" + item.Version;
}
