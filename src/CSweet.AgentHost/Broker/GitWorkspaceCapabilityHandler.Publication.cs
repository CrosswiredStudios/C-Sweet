using System.Text.Json;
using Journal = CSweet.Infrastructure.SourceControl.WorkspacePublicationJournal;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.TrustedServices;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed partial class GitWorkspaceCapabilityHandler
{
    // A provider acknowledgement can survive a subsequent local validation or commit
    // failure. Never contact the provider twice to reconstruct that acknowledgement.
    private async Task<TrustedWorkspacePublication> PublishOnceAsync(WorkspaceContext context,
        TrustedWorkspacePublishRequest request, CancellationToken ct)
    {
        var workspace = context.Workspace;
        var source = request.PushedCommitSha ?? workspace.CheckpointDigest;
        var identity = MutationContent.Digest(new { workspace.OrganizationId, workspace.RepositoryId,
            workspace.WorkItemId, workspace.BranchName,
            target = string.IsNullOrWhiteSpace(workspace.IntegrationTargetBranch) ? context.Repository.DefaultBranch : workspace.IntegrationTargetBranch,
            occurrence = source ?? request.Workspace.IdempotencyKey });
        var content = MutationContent.Digest(new { source, request.CommitMessage, request.ProposedChangeTitle,
            request.ProposedChangeBody, request.Validations });
        var org = workspace.OrganizationId;
        var task = workspace.WorkItemId;
        var journal = Journal.Entries(db, org, task, identity);
        var entries = await journal.ToListAsync(ct);
        if (entries.Any(x => x.ContentDigest != content))
            throw new InvalidOperationException("Publication input changed. Reconcile the existing operation before publishing.");

        static TrustedWorkspacePublication Read(DurableMutationReceipt saved)
        {
            var ack = JsonSerializer.Deserialize<Journal.Acknowledgement>(saved.ResultJson, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("The publication receipt needs inspection.");
            return new(ack.Provider, ack.DeliveryKind, ack.BranchName, ack.CommitSha, ack.PullRequestUrl,
                ack.ChangedFiles, ack.DiffSummary);
        }

        if (entries.SingleOrDefault(x => x.MutationKey == Journal.Confirmed) is { } saved) return Read(saved);
        if (await Journal.Unconfirmed(db, org, task).AnyAsync(ct))
            throw new InvalidOperationException("Publication is unconfirmed. Check the existing branch and review before sending again.");
        if (entries.Count == 0)
            await Journal.AppendAsync(db, org, task, identity, content, Journal.Intent,
                new { workspace.Id, workspace.RepositoryId, workspace.AssignmentRevision, source }, ct);
        // A restart can resume a prepared intent. Once this unique fence commits, an
        // interrupted send requires independent confirmation, even after lease expiry.
        var send = await Journal.AppendAsync(db, org, task, identity, content, Journal.Sending, workspace.Id, ct);
        TrustedWorkspacePublication result;
        try
        {
            result = await gitHost.PublishAsync(request with
            {
                Workspace = request.Workspace with { IdempotencyKey = identity }
            }, ct);
        }
        catch (WorkspaceOperationException error) when (WorkspaceOperationErrors.IsRepositoryBusy(error))
        {
            // Typed pre-write lock acquisition failure proves absence of an effect.
            db.Remove(send);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or TimeoutException)
        {
            if (await journal.SingleOrDefaultAsync(r => r.MutationKey == Journal.Confirmed, CancellationToken.None)
                is { } confirmed) return Read(confirmed);
            throw;
        }
        if (await journal.SingleOrDefaultAsync(r => r.MutationKey == Journal.Confirmed, CancellationToken.None)
            is { } receipt) return Read(receipt);
        // A direct adapter or a previous Core version may have no journal of its own.
        await Journal.AppendAsync(db, org, task, identity, content, Journal.Confirmed,
            new Journal.Acknowledgement(result.Provider, result.DeliveryKind, result.BranchName, result.CommitSha,
                result.PullRequestUrl, result.ChangedFiles, result.DiffSummary), CancellationToken.None);
        return result;
    }
}
