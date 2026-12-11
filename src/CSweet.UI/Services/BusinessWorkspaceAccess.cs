using System.Net;
using CSweet.Contracts.Core;

namespace CSweet.UI.Services;

public sealed class BusinessWorkspaceAccess(IOrganizationApiClient organizations)
{
    private readonly HashSet<Guid> _submitting = [];
    private readonly HashSet<Guid> _accepted = [];

    public bool IsSubmitting(Guid businessId) => _submitting.Contains(businessId);

    public bool IsSelectable(OrganizationResponse business) =>
        business.Status is not ("Deleting" or "DeletionFailed") && !IsSubmitting(business.Id) && !_accepted.Contains(business.Id);

    public async Task<string?> RedirectForRouteAsync(string path, IBusinessContext context, CancellationToken cancellationToken)
    {
        if (BusinessNavigation.OrganizationIdFromPath(path) is not { } businessId ||
            await CanOpenAsync(businessId, cancellationToken)) return null;

        cancellationToken.ThrowIfCancellationRequested();
        await context.InitializeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await context.RemoveDeletedBusinessAsync(businessId, cancellationToken);
        return BusinessNavigation.OverviewDestination(context.SelectedBusiness);
    }

    private async Task<bool> CanOpenAsync(Guid businessId, CancellationToken cancellationToken)
    {
        if (IsSubmitting(businessId) || _accepted.Contains(businessId)) return false;
        try
        {
            return IsSelectable(await organizations.GetAsync(businessId, cancellationToken));
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (ApiClientException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task DeleteAsync(Guid businessId)
    {
        _submitting.Add(businessId);
        try
        {
            await organizations.DeleteAsync(businessId);
            _accepted.Add(businessId);
        }
        catch (ApiClientException exception) when (IsCleanupPending(exception) || IsCleanupFailed(exception))
        {
            // The server has persisted deletion intent. Keep it hidden through stale list responses.
            _accepted.Add(businessId);
            throw;
        }
        finally
        {
            _submitting.Remove(businessId);
        }
    }

    public static bool IsCleanupPending(ApiClientException exception) =>
        exception.ErrorCode is "compute_cleanup_pending" or "agent_cleanup_pending" or "storage_cleanup_pending";

    public static bool IsCleanupFailed(ApiClientException exception) =>
        exception.ErrorCode is "compute_cleanup_failed" or "deletion_failed";
}
