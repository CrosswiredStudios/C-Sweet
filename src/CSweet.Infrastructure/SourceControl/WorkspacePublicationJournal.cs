using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.TrustedServices;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.SourceControl;

/// <summary>One shared journal for the broker and the service closest to Git. The
/// provider response is durable before the HTTP response crosses back to the caller.</summary>
public static class WorkspacePublicationJournal
{
    public const string Prefix = "git.publish.v1:";
    public const string Intent = "intent", Sending = "sending", Confirmed = "confirmed";

    public sealed record Acknowledgement(string Provider, string DeliveryKind, string BranchName,
        string CommitSha, Uri? PullRequestUrl, IReadOnlyList<string>? ChangedFiles, string? DiffSummary);

    public static IQueryable<DurableMutationReceipt> Entries(CSweetDbContext db, Guid org, Guid task, string key) =>
        db.DurableMutationReceipts.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.PrincipalId == task && x.ResourceKey == Prefix + key);

    public static IQueryable<DurableMutationReceipt> Unconfirmed(CSweetDbContext db, Guid org, Guid task) =>
        db.DurableMutationReceipts.AsNoTracking().Where(i => i.OrganizationId == org && i.PrincipalId == task &&
            i.ResourceKey.StartsWith(Prefix) && i.MutationKey == Sending &&
            !db.DurableMutationReceipts.Any(r => r.OrganizationId == i.OrganizationId &&
                r.PrincipalId == i.PrincipalId && r.ResourceKey == i.ResourceKey && r.MutationKey == Confirmed));

    public static async Task<DurableMutationReceipt> AppendAsync(CSweetDbContext db, Guid org, Guid task, string key,
        string digest, string phase, object data, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction != null)
            throw new InvalidOperationException("Publication requires an independent durable journal write.");
        var entry = new DurableMutationReceipt
        {
            Id = Guid.NewGuid(), PrincipalId = task, OrganizationId = org, ResourceKey = Prefix + key,
            MutationKey = phase, ContentDigest = digest, ResultJson = JsonSerializer.Serialize(data, JsonSerializerOptions.Web),
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Add(entry);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.Entry(entry).State = EntityState.Detached;
            if (!await Entries(db, org, task, key).AnyAsync(x => x.MutationKey == phase, ct)) throw;
            throw new InvalidOperationException("A concurrent publication owns this operation. Read its receipt.");
        }
        return entry;
    }

    internal static async Task<AgentBrokerWorkspaceOperationResult> RecordAsync(CSweetDbContext db,
        SourceControlWorkspace workspace, AgentBrokerWorkspaceOperationRequest request, AgentBrokerWorkspaceOperationResult result)
    {
        if (request.Operation != "publish" || result.Status != "Published" || result.CommitSha == null ||
            result.Branch != workspace.BranchName || request.PushedCommitSha != null && request.PushedCommitSha != result.CommitSha ||
            !Uri.TryCreate(result.ReviewUrl, UriKind.Absolute, out var url)) return result;
        var entries = Entries(db, workspace.OrganizationId, workspace.WorkItemId, request.IdempotencyKey);
        var send = await entries.SingleOrDefaultAsync(r => r.MutationKey == Sending);
        // A rolling upgrade can still receive requests from a pre-journal broker.
        if (send == null || await entries.AnyAsync(r => r.MutationKey == Confirmed)) return result;
        if (JsonSerializer.Deserialize<Guid>(send.ResultJson) != workspace.Id)
            throw new InvalidOperationException("The publication response belongs to a different workspace.");
        await AppendAsync(db, workspace.OrganizationId, workspace.WorkItemId, request.IdempotencyKey, send.ContentDigest,
            Confirmed, new Acknowledgement(result.Provider, CSweet.Agent.SDK.GitDeliveryKinds.PullRequest,
                result.Branch, result.CommitSha, url, result.ChangedFiles, result.DiffSummary), CancellationToken.None);
        return result;
    }
}
