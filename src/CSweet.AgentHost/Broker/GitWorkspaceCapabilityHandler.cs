using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.Security;
using CSweet.Application.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using CSweet.Infrastructure.SourceControl;
using CSweet.TrustedServices;

namespace CSweet.AgentHost.Broker;

/// <summary>
/// Authorizes assignment-scoped source-control operations and delegates them to CSweet.GitHost.
/// This process never handles provider credentials and never executes Git or repository code.
/// </summary>
public sealed partial class GitWorkspaceCapabilityHandler(
    CSweetDbContext db,
    ITrustedGitHostClient gitHost,
    IScopedActionAuthorizationService authorization,
    ISourceControlDecisionSigner decisionSigner,
    IOptions<WorkspaceSyncTransferOptions> transferOptions,
    ITrustedSourceControlHostClient? deliveryHost = null) : IPlatformCapabilityHandler
{
    private readonly WorkspaceSyncTransferOptions _transferLimits = transferOptions.Value;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Handled =
    [
        PersonalReserveCapability,
        PersonalPrepareCapability,
        GitWorkspaceCapabilities.Sync,
        GitWorkspaceCapabilities.Prepare,
        GitWorkspaceCapabilities.Refresh,
        GitWorkspaceCapabilities.Inspect,
        GitWorkspaceCapabilities.History,
        GitWorkspaceCapabilities.Publish,
        GitWorkspaceCapabilities.Cleanup,
        GitWorkspaceCapabilities.ListLocks,
        GitWorkspaceCapabilities.LockFile,
        GitWorkspaceCapabilities.UnlockFile,
        GitMergeCapabilities.Review,
        GitMergeCapabilities.Authorize,
        SourceControlCapabilities.TeamRepositoryOptions,
        SourceControlCapabilities.ProvisionRepository
    ];

    public bool CanHandle(string capability) => Handled.Contains(capability);

    public async IAsyncEnumerable<CapabilityResult> HandleAsync(
        AgentSession session,
        RequestCapability request,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken)
    {
        if (!session.Grant.RequestedCapabilities.Contains(request.Capability))
        {
            yield return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                $"The installation capability grant does not include '{request.Capability}'.");
            yield break;
        }
        if (!Guid.TryParse(session.BusinessId, out var organizationId) ||
            !Guid.TryParse(session.InstallationId, out var installationId))
        {
            yield return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                "The authenticated runtime identity is invalid.");
            yield break;
        }

        CapabilityResult response;
        try
        {
            object value = request.Capability switch
            {
                PersonalReserveCapability => await ReservePersonalAsync(organizationId, installationId,
                    Read<ReservePersonalRepositoryRequest>(request), cancellationToken),
                PersonalPrepareCapability => await PreparePersonalAsync(organizationId, installationId,
                    Read<PersonalPrepareInput>(request), cancellationToken),
                GitWorkspaceCapabilities.Sync => await SyncWorkspaceAsync(organizationId, installationId, Read<GitWorkspaceSyncRequest>(request), cancellationToken, Guid.Parse(session.RuntimeInstanceId), session.Grant.Revision),
                GitWorkspaceCapabilities.Prepare => await PrepareAsync(
                    organizationId, installationId,
                    Read<PrepareGitWorkspaceRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.ListLocks => await ListLocksAsync(organizationId, installationId, Read<ListGitWorkspaceLocksRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.LockFile => await LockFileAsync(organizationId, installationId, Read<LockGitWorkspaceFileRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.UnlockFile => await UnlockFileAsync(organizationId, installationId, Read<UnlockGitWorkspaceFileRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.Refresh => await RefreshAsync(
                    organizationId, installationId,
                    Read<RefreshGitWorkspaceRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.History => await ReadGitHistoryAsync(organizationId, installationId,
                    session.Grant, Read<GitHistoryQuery>(request), cancellationToken),
                GitWorkspaceCapabilities.Inspect => await InspectAsync(
                    organizationId, installationId,
                    Read<InspectGitWorkspaceRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.Publish => await PublishAsync(
                    organizationId, installationId,
                    Read<PublishGitWorkspaceRequest>(request), cancellationToken),
                GitWorkspaceCapabilities.Cleanup => await CleanupAsync(
                    organizationId, installationId,
                    Read<CleanupGitWorkspaceRequest>(request), cancellationToken),
                GitMergeCapabilities.Review => await ReviewMergeAsync(
                    organizationId, installationId,
                    Read<ReviewGitMergeRequest>(request), cancellationToken),
                GitMergeCapabilities.Authorize => await AuthorizeMergeAsync(
                    organizationId, installationId,
                    Read<AuthorizeGitMergeRequest>(request), cancellationToken),
                SourceControlCapabilities.TeamRepositoryOptions => await ListTeamRepositoryOptionsAsync(
                    organizationId, installationId,
                    Read<TeamRepositoryOptionsRequest>(request), cancellationToken),
                SourceControlCapabilities.ProvisionRepository => await ProvisionRepositoryAsync(
                    organizationId, installationId,
                    Read<ProvisionSourceControlRepositoryRequest>(request), cancellationToken),
                _ => throw new KeyNotFoundException("The source-control capability is not implemented.")
            };
            response = Success(request.RequestId, value);
        }
        catch (JsonException)
        {
            response = Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed,
                "The capability payload is not valid JSON.");
        }
        catch (UnauthorizedAccessException exception)
        {
            response = Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            response = Failure(request.RequestId, PlatformCapabilityErrorCode.NotFound, exception.Message);
        }
        catch (ArgumentException exception)
        {
            response = Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed, exception.Message);
        }
        catch (WorkspaceOperationException exception)
        {
            response = WorkspaceFailure(request.RequestId, request.Capability, exception);
        }
        catch (InvalidOperationException exception)
        {
            response = Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, exception.Message);
        }
        yield return response;
    }

    internal static CapabilityResult WorkspaceFailure(string id, string capability, WorkspaceOperationException exception)
    {
        var code = exception.StatusCode switch
        {
            401 or 403 => PlatformCapabilityErrorCode.Denied,
            404 => PlatformCapabilityErrorCode.NotFound,
            400 or 422 => PlatformCapabilityErrorCode.ValidationFailed,
            >= 500 => PlatformCapabilityErrorCode.Unavailable,
            _ => PlatformCapabilityErrorCode.Conflict
        };
        var response = Failure(id, code, exception.Message);
        // Reads, verification and a journaled publication rejected before the first write can resume.
        // Never classify a changed tip or an authorization failure as busy.
        if (capability is GitWorkspaceCapabilities.Sync or GitWorkspaceCapabilities.Inspect or GitWorkspaceCapabilities.Publish or
                GitMergeCapabilities.Review or GitWorkspaceCapabilities.History &&
            WorkspaceOperationErrors.IsRepositoryBusy(exception))
        {
            response.FailureCode = exception.Failure.Code;
            response.Retryable = true;
        }
        return response;
    }

    internal static IReadOnlyList<GitValidationResult> ReadPassingQualityEvidence(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var envelope = root.ValueKind == JsonValueKind.Object ? root.Deserialize<QualityEvidenceEnvelope>(JsonOptions) : null;
        if (envelope?.Passed == false || envelope?.Verdict is { } verdict && !string.Equals(verdict, "Passed", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The stored QA verdict does not report a passing result.");
        var values = root.ValueKind == JsonValueKind.Array
            ? root.Deserialize<List<GitValidationResult>>(JsonOptions)
            : envelope?.Validations;
        if (values is not { Count: > 0 } || values.Any(x => x is null ||
                string.IsNullOrWhiteSpace(x.Command) || !x.Succeeded || x.ExitCode != 0))
            throw new InvalidOperationException("Passing QA evidence must include successful executed validation commands.");
        return values;
    }

    private sealed record QualityEvidenceEnvelope(IReadOnlyList<GitValidationResult>? Validations, bool? Passed, string? Verdict);

    internal static Guid ResolveDeliveryRepository(string? developmentJson, string? deliveryJson)
    {
        var development = JsonSerializer.Deserialize<SoftwareDevelopmentBrief>(developmentJson ?? "null", JsonOptions);
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(deliveryJson ?? "null", JsonOptions);
        if (development is not null && delivery is not null && development.RepositoryId != delivery.RepositoryId)
            throw new InvalidOperationException("The legacy and finalized repository assignments conflict; reconcile the ticket before execution.");
        var repositoryId = delivery?.RepositoryId ?? development?.RepositoryId;
        if (repositoryId is null || repositoryId == Guid.Empty)
            throw new InvalidOperationException("The work item has no finalized repository assignment.");
        return repositoryId.Value;
    }

    private async Task<IReadOnlyList<TeamRepositoryOption>> ListTeamRepositoryOptionsAsync(
        Guid organizationId,
        Guid installationId,
        TeamRepositoryOptionsRequest input,
        CancellationToken cancellationToken)
    {
        await RequireActiveTeamMemberAsync(
            organizationId, installationId, input.TeamId, cancellationToken);
        await RequireAuthorizationAsync(
            organizationId, installationId,
            SourceControlCapabilities.TeamRepositoryOptions,
            GrantScopeKind.Team, input.TeamId, cancellationToken);

        return await (
            from policy in db.TeamRepositoryPolicies.AsNoTracking()
            join repository in db.SourceControlRepositories.AsNoTracking()
                on new { policy.OrganizationId, Id = policy.RepositoryId }
                equals new { repository.OrganizationId, repository.Id }
            join connection in db.SourceControlConnections.AsNoTracking()
                on new { repository.OrganizationId, Id = repository.ConnectionId }
                equals new { connection.OrganizationId, connection.Id }
            where policy.OrganizationId == organizationId &&
                  policy.TeamId == input.TeamId &&
                  policy.DisabledAt == null &&
                  repository.Status == SourceControlRepositoryStatus.Ready &&
                  repository.ArchivedAt == null &&
                  connection.Status == SourceControlConnectionStatus.Connected
            orderby policy.IsPrimary descending, repository.Name
            select new TeamRepositoryOption(
                repository.Id,
                repository.Name,
                connection.Provider.ToString(),
                repository.CanonicalPath,
                repository.DefaultBranch,
                (connection.Provider == SourceControlProvider.GitHub || connection.Provider == SourceControlProvider.InternalGit)
                    ? GitDeliveryKinds.PullRequest
                    : GitDeliveryKinds.BranchOnly))
            .ToListAsync(cancellationToken);
    }

    private async Task<RepositoryProvisioningResult> ProvisionRepositoryAsync(
        Guid organizationId,
        Guid installationId,
        ProvisionSourceControlRepositoryRequest input,
        CancellationToken cancellationToken)
    {
        ValidateIdempotencyKey(input.IdempotencyKey);
        var requestedName = RequireBounded(input.ProjectDisplayName, 160, "project display name");
        if (input.Description?.Length > 350)
            throw new ArgumentException("The project description is too long.");
        if (input.ProductOrWorkstreamId == Guid.Empty)
            throw new ArgumentException("A workstream is required.");

        await RequireAuthorizationAsync(
            organizationId, installationId,
            SourceControlCapabilities.ProvisionRepository,
            GrantScopeKind.Organization, organizationId, cancellationToken);
        var caller = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.AgentInstallationId == installationId && x.IsActive,
            cancellationToken) ?? throw new UnauthorizedAccessException(
            "The installation has no active organization identity.");
        var projectName = await db.Workstreams.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == input.ProductOrWorkstreamId)
            .Select(x => x.Name).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("The requested workstream was not found.");
        projectName = projectName.Trim();
        var projectLabel = projectName.Length > 160
            ? projectName[..(char.IsHighSurrogate(projectName[159]) ? 159 : 160)].TrimEnd()
            : projectName;
        // Producer delivery uses a single provisioning key per project. Both its legacy placeholder
        // and the current project title can retrieve that receipt after an upgrade or a title change.
        var usesProjectTitle = input.TemplateId == Guid.Empty &&
            input.IdempotencyKey == $"producer-repository:{input.ProductOrWorkstreamId:N}" &&
            (requestedName == projectLabel || requestedName == $"game-{input.ProductOrWorkstreamId:N}");

        var replay = await db.RepositoryProvisioningRequests.AsNoTracking().Include(r => r.Connection)
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                                       x.IdempotencyKey == input.IdempotencyKey,
                cancellationToken);
        if (replay is not null)
        {
            if (replay.RequestedByAgentInstallationId != installationId || replay.WorkstreamId != input.ProductOrWorkstreamId ||
                (replay.ProjectDisplayName != requestedName && !usesProjectTitle) || replay.Description != (input.Description?.Trim() ?? "") ||
                (input.TemplateId != Guid.Empty && replay.TemplateId != input.TemplateId) ||
                (replay.UsedBusinessDefault is { } usedDefault ? usedDefault != (input.TemplateId == Guid.Empty) :
                    input.TemplateId == Guid.Empty && replay.Connection?.Provider != SourceControlProvider.InternalGit))
                throw new InvalidOperationException("The provisioning key was already used for a different request.");
            return ToProvisioningResult(replay);
        }
        var templateId = input.TemplateId == Guid.Empty
            ? await CSweet.Infrastructure.SourceControl.BusinessSourceControlDefaultResolver.ResolveAsync(db, organizationId, cancellationToken)
            : input.TemplateId;

        var template = await db.SourceControlRepositoryTemplates.AsNoTracking().Include(t => t.Connection)
            .SingleOrDefaultAsync(t => t.OrganizationId == organizationId && t.IsEnabled &&
                t.Id == templateId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The repository template is unavailable or disabled.");
        var policy = await db.RepositoryProvisioningPolicies.AsTracking().Include(p => p.Connection)
            .SingleOrDefaultAsync(p => p.OrganizationId == organizationId && p.ConnectionId == template.ConnectionId && p.IsEnabled &&
                p.Connection!.Status == SourceControlConnectionStatus.Connected, cancellationToken);
        if (policy is null) return new RepositoryProvisioningResult(Guid.Empty, "Blocked", null, null, "Repository creation is disabled for this connection.");
        var approvedTemplateIds = JsonSerializer.Deserialize<IReadOnlyList<Guid>>(policy.ApprovedTemplatesJson, JsonOptions) ?? [];
        if (!approvedTemplateIds.Contains(template.Id)) throw new UnauthorizedAccessException("The template is not approved by this business policy.");
        if (!CSweet.Infrastructure.SourceControl.BusinessSourceControlDefaultResolver.SupportsCreation(policy.Connection!))
            return new RepositoryProvisioningResult(Guid.Empty, "Blocked", null, null, "The selected connection is not ready for repository creation.");
        var createdCount = await db.SourceControlRepositories.AsNoTracking().CountAsync(x =>
            x.OrganizationId == organizationId && x.ConnectionId == policy.ConnectionId &&
            x.IsManaged && x.ArchivedAt == null,
            cancellationToken);
        var reservedCount = await db.RepositoryProvisioningRequests.AsNoTracking().CountAsync(r => r.OrganizationId == organizationId &&
            r.ConnectionId == policy.ConnectionId && r.RepositoryId == null && (r.Status == RepositoryProvisioningStatus.Pending ||
                r.Status == RepositoryProvisioningStatus.Provisioning || r.Status == RepositoryProvisioningStatus.AwaitingApproval), cancellationToken);
        if (createdCount + reservedCount >= policy.MaximumRepositories)
            return new RepositoryProvisioningResult(
                Guid.Empty, "Blocked", null, null,
                "The repository creation quota has been reached.");

        var assignmentTime = DateTimeOffset.UtcNow;
        var teamId = policy.DefaultTeamId;
        // Both providers require an active team for immediate agent handoff.
        {
            var teams = await (from membership in db.TeamMemberships.AsNoTracking()
                join team in db.OrganizationTeams.AsNoTracking() on membership.TeamId equals team.Id
                where membership.OrganizationId == organizationId && membership.OrganizationUserId == caller.Id && membership.EndedAt == null &&
                    team.OrganizationId == organizationId && team.ArchivedAt == null &&
                    db.WorkstreamTeamAssignments.Any(a => a.OrganizationId == organizationId &&
                        a.WorkstreamId == input.ProductOrWorkstreamId && a.TeamId == team.Id &&
                        a.StartsAt <= assignmentTime && (a.EndsAt == null || a.EndsAt > assignmentTime))
                select team.Id).Distinct().ToListAsync(cancellationToken);
            if (teamId is null && teams.Count == 1) teamId = teams[0];
            if (teamId is null || !teams.Contains(teamId.Value))
                return new RepositoryProvisioningResult(Guid.Empty, "Blocked", null, null, "Select a provisioning team assigned to this product that the requesting agent belongs to in Source Control settings.");
        }
        var slug = Slug(usesProjectTitle ? projectName : requestedName);
        var repositoryName = string.IsNullOrWhiteSpace(policy.NamePrefix)
            ? slug
            : $"{policy.NamePrefix.Trim().TrimEnd('-')}-{slug}";
        if (repositoryName.Length > 100)
            repositoryName = repositoryName[..100].TrimEnd('-');
        if (usesProjectTitle)
        {
            var normalizedName = repositoryName.ToLowerInvariant();
            var nameTaken = await db.SourceControlRepositories.AnyAsync(r => r.OrganizationId == organizationId &&
                r.ConnectionId == policy.ConnectionId && r.Name.ToLower() == normalizedName, cancellationToken) ||
                await db.RepositoryProvisioningRequests.AnyAsync(r => r.OrganizationId == organizationId &&
                    r.ConnectionId == policy.ConnectionId && r.RepositoryName.ToLower() == normalizedName &&
                    (r.Status == RepositoryProvisioningStatus.Pending || r.Status == RepositoryProvisioningStatus.Provisioning ||
                     r.Status == RepositoryProvisioningStatus.AwaitingApproval), cancellationToken);
            if (nameTaken)
            {
                var suffix = $"-{input.ProductOrWorkstreamId:N}";
                repositoryName = repositoryName[..Math.Min(repositoryName.Length, 100 - suffix.Length)].TrimEnd('-') + suffix;
            }
        }
        var now = DateTimeOffset.UtcNow;
        var provisioning = new RepositoryProvisioningRequest
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ConnectionId = policy.ConnectionId,
            PolicyId = policy.Id,
            RequestedByOrganizationUserId = caller.Id,
            RequestedByAgentInstallationId = installationId,
            WorkstreamId = input.ProductOrWorkstreamId,
            TeamId = teamId,
            TemplateId = template.Id,
            UsedBusinessDefault = input.TemplateId == Guid.Empty,
            PolicyRevision = policy.Revision,
            ProjectDisplayName = requestedName,
            Description = input.Description?.Trim() ?? string.Empty,
            RepositoryName = repositoryName,
            IdempotencyKey = input.IdempotencyKey,
            Status = policy.RequiresManagerApproval
                ? RepositoryProvisioningStatus.AwaitingApproval
                : RepositoryProvisioningStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        };
        policy.Connection!.Revision++; // Serialize quota reservations using the existing optimistic concurrency token.
        policy.Connection.UpdatedAt = now;
        db.RepositoryProvisioningRequests.Add(provisioning);
        if (policy.RequiresManagerApproval)
        {
            var approval = new SourceControlApproval
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                Kind = SourceControlApprovalKind.RepositoryProvisioning,
                Status = CSweet.Domain.Core.ApprovalStatus.Pending,
                RequestedByOrganizationUserId = caller.Id,
                RequestedByAgentInstallationId = installationId,
                ProvisioningRequestId = provisioning.Id,
                IdempotencyKey = $"provision-approval:{provisioning.Id:N}",
                CreatedAt = now,
                UpdatedAt = now
            };
            provisioning.ApprovalId = approval.Id;
            db.SourceControlApprovals.Add(approval);
            var approvers = await db.CoreOrganizationUsers.AsNoTracking()
                .Where(candidate => candidate.OrganizationId == organizationId &&
                                    candidate.IsActive &&
                                    candidate.EmployeeType == EmployeeType.Human &&
                                    candidate.PermissionLevel >= OrganizationPermissionLevel.Manager)
                .Select(candidate => candidate.Id)
                .ToListAsync(cancellationToken);
            foreach (var approverId in approvers)
            {
                db.UserNotifications.Add(new UserNotification
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RecipientOrganizationUserId = approverId,
                    OriginatingAgentOrganizationUserId = caller.Id,
                    Severity = NotificationSeverity.Important,
                    Category = "RepositoryProvisioningApproval",
                    Title = "New code project approval needed",
                    Body = $"Review the private code project {repositoryName} for {policy.Connection!.AccountLogin}.",
                    ActionUri = $"/organizations/{organizationId:D}/approvals",
                    DeduplicationKey = $"source-control-approval:{approval.Id:N}:{approverId:N}",
                    CreatedAt = now
                });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        return ToProvisioningResult(provisioning);
    }

    private async Task<GitWorkspaceResult> PrepareAsync(
        Guid organizationId,
        Guid installationId,
        PrepareGitWorkspaceRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRequest(input.WorkItemId, input.AssignmentRevision, input.IdempotencyKey);
        var context = await RequireAssignmentContextAsync(
            organizationId, installationId, input.WorkItemId,
            input.AssignmentRevision, GitWorkspaceCapabilities.Prepare, cancellationToken);

        var existing = await db.SourceControlWorkspaces.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.AgentInstallationId == installationId &&
            x.WorkItemId == input.WorkItemId &&
            x.AssignmentRevision == input.AssignmentRevision,
            cancellationToken);
        if (existing is not null && existing.Status == SourceControlWorkspaceStatus.Ready &&
            (context.ExpectedCommitSha is null || existing.BaseCommitSha == context.ExpectedCommitSha))
        {
            return ToWorkspaceResult(existing, context, AgentWorkspacePath(existing), true);
        }

        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(context.Item.DeliverySpecificationJson ?? "null", JsonOptions);
        if (context.ExpectedCommitSha is null && delivery?.DeliveryPlanId.HasValue == true)
        {
            // Preserve a previously prepared/published revision on reconnect. For a new
            // revision, carry forward the unintegrated candidate that was sent for rework.
            var reworkBase = !string.IsNullOrWhiteSpace(existing?.BaseCommitSha)
                ? ValidateCommitSha(existing.BaseCommitSha)
                : await ResolveReworkBaseAsync(db, organizationId, context.Repository.Id,
                    input.WorkItemId, input.AssignmentRevision,
                    delivery.BaseBranch is { Length: > 0 } targetBranch ? targetBranch : context.Repository.DefaultBranch,
                    cancellationToken);
            context = context with { ExpectedCommitSha = reworkBase };
        }

        var now = DateTimeOffset.UtcNow;
        var workspace = existing ?? new SourceControlWorkspace
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            TeamId = context.TeamId,
            RepositoryId = context.Repository.Id,
            AgentInstallationId = installationId,
            WorkItemId = input.WorkItemId,
            AssignmentRevision = input.AssignmentRevision,
            BranchName = DeterministicBranch(context.Item),
            IntegrationTargetBranch = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(context.Item.DeliverySpecificationJson ?? "null", JsonOptions)?.BaseBranch
                is { Length: > 0 } target ? target : context.Repository.DefaultBranch,
            Status = SourceControlWorkspaceStatus.Preparing,
            CreatedAt = now
        };
        if (existing is null) db.SourceControlWorkspaces.Add(workspace);
        // Reserve a distinct key even if materialization fails or an older failed row is retried.
        if (string.IsNullOrEmpty(workspace.WorkspaceKey))
            workspace.WorkspaceKey = $"pending:{workspace.Id:N}";
        workspace.Status = SourceControlWorkspaceStatus.Preparing;
        workspace.LastError = null;
        workspace.UpdatedAt = now;
        workspace.Revision++;
        await db.SaveChangesAsync(cancellationToken);

        TrustedWorkspaceMaterialization materialized;
        try
        {
            materialized = await gitHost.PrepareAsync(
                new TrustedWorkspacePrepareRequest(
                    organizationId, installationId, context.Repository.Id, workspace.Id,
                    input.WorkItemId, input.AssignmentRevision, workspace.BranchName,
                    context.ExpectedCommitSha,
                    input.IdempotencyKey),
                cancellationToken);
        }
        catch
        {
            workspace.Status = SourceControlWorkspaceStatus.Failed;
            workspace.LastError = "Trusted workspace materialization failed.";
            workspace.UpdatedAt = DateTimeOffset.UtcNow;
            workspace.Revision++;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        ValidateAgentWorkspacePath(materialized.AgentWorkspacePath, workspace.Id);
        workspace.WorkspaceKey = RequireBounded(materialized.WorkspaceKey, 256, "workspace key");
        workspace.BaseCommitSha = ValidateCommitSha(materialized.BaseCommitSha);
        if (context.ExpectedCommitSha is not null &&
            !FixedTimeEquals(workspace.BaseCommitSha, context.ExpectedCommitSha))
            throw new InvalidOperationException(
                "GitHost materialized a commit other than the exact assigned source commit.");
        workspace.Status = SourceControlWorkspaceStatus.Ready;
        workspace.LastError = null;
        workspace.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return ToWorkspaceResult(
            workspace, context, materialized.AgentWorkspacePath, materialized.Resumed);
    }

    private async Task<GitWorkspaceRefreshResult> RefreshAsync(
        Guid organizationId,
        Guid installationId,
        RefreshGitWorkspaceRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRevision(input.AssignmentRevision);
        ValidateIdempotencyKey(input.IdempotencyKey);
        var context = await RequireWorkspaceContextAsync(
            organizationId, installationId, input.WorkspaceId,
            input.AssignmentRevision, GitWorkspaceCapabilities.Refresh, cancellationToken);
        var result = await gitHost.RefreshAsync(
            Operation(context, input.IdempotencyKey), cancellationToken);
        context.Workspace.BaseCommitSha = ValidateCommitSha(result.BaseCommitSha);
        context.Workspace.UpdatedAt = DateTimeOffset.UtcNow;
        context.Workspace.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        return new GitWorkspaceRefreshResult(
            context.Workspace.Id, result.Status, result.BaseCommitSha,
            result.Conflicts.Take(100).ToList());
    }

    private Task<GitWorkspaceLockResult> ListLocksAsync(Guid business, Guid installation, ListGitWorkspaceLocksRequest request, CancellationToken ct) =>
        WorkspaceLocksAsync(business, installation, request.WorkspaceId, request.AssignmentRevision, GitWorkspaceCapabilities.ListLocks, "list", "list-locks", null, null, request.Cursor, ct);

    private Task<GitWorkspaceLockResult> LockFileAsync(Guid business, Guid installation, LockGitWorkspaceFileRequest request, CancellationToken ct) =>
        WorkspaceLocksAsync(business, installation, request.WorkspaceId, request.AssignmentRevision, GitWorkspaceCapabilities.LockFile, "create", request.IdempotencyKey, request.Path, null, null, ct);

    private Task<GitWorkspaceLockResult> UnlockFileAsync(Guid business, Guid installation, UnlockGitWorkspaceFileRequest request, CancellationToken ct) =>
        WorkspaceLocksAsync(business, installation, request.WorkspaceId, request.AssignmentRevision, GitWorkspaceCapabilities.UnlockFile, "unlock", request.IdempotencyKey, null, request.LockId, null, ct);

    private async Task<GitWorkspaceLockResult> WorkspaceLocksAsync(Guid business, Guid installation, Guid workspace, long revision,
        string capability, string operation, string key, string? path, string? id, string? cursor, CancellationToken ct)
    {
        ValidateAssignmentRevision(revision); ValidateIdempotencyKey(key);
        if (operation == "create") RequireBounded(path ?? "", 1024, "lock path");
        if (operation == "unlock" && !Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid file lock identity.");
        if (cursor is not null && !Guid.TryParseExact(cursor, "N", out _)) throw new ArgumentException("Invalid lock page cursor.");
        var context = await RequireWorkspaceContextAsync(business, installation, workspace, revision, capability, ct);
        return await gitHost.LocksAsync(Operation(context, key), operation, path, id, cursor, ct);
    }

    private async Task<GitWorkspaceInspection> InspectAsync(
        Guid organizationId,
        Guid installationId,
        InspectGitWorkspaceRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRevision(input.AssignmentRevision);
        if (input.HistoryOffset is < 0 or > 10000 || input.HistoryLimit is < 1 or > 100 ||
            !input.IncludeHistory && input.HistoryOffset != 0)
            throw new ArgumentException("Invalid Git history page bounds.");
        var context = await RequireWorkspaceContextAsync(
            organizationId, installationId, input.WorkspaceId,
            input.AssignmentRevision, GitWorkspaceCapabilities.Inspect, cancellationToken);
        if (context.IsQualityReview && input.PushedCommitSha is { } localHead &&
            !string.Equals(ValidateCommitSha(localHead), context.Workspace.BaseCommitSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The local Git HEAD differs from the assigned QA commit. Retry QA in a fresh runtime to download the assigned review snapshot.");
        return await gitHost.InspectAsync(
            Operation(context, $"inspect:{context.Workspace.Revision}") with
            {
                IncludeHistory = input.IncludeHistory, HistoryOffset = input.HistoryOffset, HistoryLimit = input.HistoryLimit,
                // Git delivery: inspect the commit the agent pushed instead of the uploaded snapshot.
                PushedCommitSha = input.PushedCommitSha is null ? null : ValidateCommitSha(input.PushedCommitSha)
            }, cancellationToken);
    }

    private async Task<GitWorkspacePublication> PublishAsync(
        Guid organizationId,
        Guid installationId,
        PublishGitWorkspaceRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRevision(input.AssignmentRevision);
        ValidateIdempotencyKey(input.IdempotencyKey);
        CSweet.Application.Common.AuthoredText.Required(input.CommitMessage, "commit message");
        CSweet.Application.Common.AuthoredText.Required(input.ProposedChangeTitle, "proposed change title");
        var validations = (input.Validations ?? []).Take(100).ToList();
        if (validations.Count == 0 || validations.Any(x => !x.Succeeded || x.ExitCode != 0))
            throw new InvalidOperationException("Publication requires successful validation evidence.");
        // Git delivery names the commit the agent pushed; snapshot delivery leaves it null.
        var pushedCommitSha = input.PushedCommitSha is null ? null : ValidateCommitSha(input.PushedCommitSha);

        var context = await RequireWorkspaceContextAsync(
            organizationId, installationId, input.WorkspaceId,
            input.AssignmentRevision, GitWorkspaceCapabilities.Publish, cancellationToken);
        var result = await PublishOnceAsync(context,
            new TrustedWorkspacePublishRequest(
                Operation(context, input.IdempotencyKey),
                input.CommitMessage,
                input.ProposedChangeTitle,
                input.ProposedChangeBody,
                validations,
                pushedCommitSha),
            cancellationToken);
        var commitSha = ValidateCommitSha(result.CommitSha);
        if (pushedCommitSha is not null && !FixedTimeEquals(commitSha, pushedCommitSha))
            throw new InvalidOperationException("GitHost published a commit other than the one the agent pushed.");
        if (!string.Equals(result.BranchName, context.Workspace.BranchName, StringComparison.Ordinal))
            throw new InvalidOperationException("GitHost returned a non-authorized branch.");
        if (result.DeliveryKind == GitDeliveryKinds.PullRequest && result.PullRequestUrl is null)
            throw new InvalidOperationException("GitHub publication did not return a proposed-change URL.");
        if (result.DeliveryKind == GitDeliveryKinds.BranchOnly && result.PullRequestUrl is not null)
            throw new InvalidOperationException("Branch-only publication returned an unexpected pull request.");

        var replay = await db.SourceControlPublications.AsNoTracking().SingleOrDefaultAsync(p =>
            p.OrganizationId == organizationId && p.WorkspaceId == context.Workspace.Id && p.CommitSha == commitSha, cancellationToken);
        if (replay is not null)
            return new(replay.Id, context.Workspace.Id, context.Repository.Id, result.Provider, result.DeliveryKind,
                result.BranchName, commitSha, result.PullRequestUrl, replay.Status.ToString());
        var now = DateTimeOffset.UtcNow;
        var superseded = await (
            from prior in db.SourceControlPublications
            join priorWorkspace in db.SourceControlWorkspaces.AsNoTracking()
                on new { prior.OrganizationId, Id = prior.WorkspaceId }
                equals new { priorWorkspace.OrganizationId, priorWorkspace.Id }
            where prior.OrganizationId == organizationId &&
                  priorWorkspace.WorkItemId == context.Workspace.WorkItemId &&
                  priorWorkspace.AssignmentRevision == context.Workspace.AssignmentRevision &&
                  prior.Status != SourceControlPublicationStatus.Merged &&
                  prior.Status != SourceControlPublicationStatus.BranchPublishedExternalMerge &&
                  prior.Status != SourceControlPublicationStatus.Superseded
            select prior)
            .AsTracking()
            .ToListAsync(cancellationToken);
        foreach (var prior in superseded)
        {
            prior.Status = SourceControlPublicationStatus.Superseded;
            prior.UpdatedAt = now;
            prior.Revision++;
        }
        if (superseded.Count > 0)
        {
            var supersededIds = superseded.Select(x => x.Id).ToArray();
            var priorValidations = await db.SourceControlValidations
                .Where(x => supersededIds.Contains(x.PublicationId) &&
                            x.Status != SourceControlValidationStatus.Superseded)
                .ToListAsync(cancellationToken);
            foreach (var priorValidation in priorValidations)
            {
                priorValidation.Status = SourceControlValidationStatus.Superseded;
                priorValidation.SupersededAt = now;
                priorValidation.UpdatedAt = now;
            }
        }
        var publication = new SourceControlPublication
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkspaceId = context.Workspace.Id,
            RepositoryId = context.Workspace.RepositoryId,
            CommitSha = commitSha,
            TargetBranch = string.IsNullOrWhiteSpace(context.Workspace.IntegrationTargetBranch) ? context.Repository.DefaultBranch : context.Workspace.IntegrationTargetBranch,
            TicketBranch = context.Workspace.BranchName,
            PullRequestUrl = result.PullRequestUrl?.ToString(),
            Status = result.DeliveryKind == GitDeliveryKinds.BranchOnly
                ? SourceControlPublicationStatus.BranchPublishedExternalMerge
                : SourceControlPublicationStatus.AwaitingValidation,
            ReviewPatch = result.DiffSummary,
            ChangedFilesJson = JsonSerializer.Serialize(result.ChangedFiles ?? [], JsonOptions),
            ValidationResultsJson = JsonSerializer.Serialize(validations, JsonOptions),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.SourceControlPublications.Add(publication);
        context.Workspace.Status = SourceControlWorkspaceStatus.Published;
        context.Workspace.BaseCommitSha = commitSha;
        context.Workspace.UpdatedAt = now;
        context.Workspace.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        return new GitWorkspacePublication(
            publication.Id,
            context.Workspace.Id,
            context.Repository.Id,
            result.Provider,
            result.DeliveryKind,
            result.BranchName,
            commitSha,
            result.PullRequestUrl,
            publication.Status.ToString());
    }

    private async Task<GitWorkspaceCleanupResult> CleanupAsync(
        Guid organizationId,
        Guid installationId,
        CleanupGitWorkspaceRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRevision(input.AssignmentRevision);
        var context = await RequireWorkspaceContextAsync(
            organizationId, installationId, input.WorkspaceId,
            input.AssignmentRevision, GitWorkspaceCapabilities.Cleanup, cancellationToken);
        var workspace = context.Workspace;
        var request = new TrustedWorkspaceCleanupRequest(
            Operation(context, $"cleanup:{workspace.Revision}"), input.RetainOnFailure);
        GitWorkspaceCleanupResult result;
        try
        {
            result = await gitHost.CleanupAsync(request, cancellationToken);
        }
        catch (Exception error) when (input.RetainOnFailure && !cancellationToken.IsCancellationRequested &&
            workspace.Status == SourceControlWorkspaceStatus.Published && CanRetainAfterCleanupFailure(error))
        {
            // Cleanup owns only the disposable checkout. A committed publication
            // must still reach its independent reviewer if removal cannot be confirmed.
            if (!await db.SourceControlPublications.AnyAsync(p => p.OrganizationId == organizationId &&
                p.WorkspaceId == workspace.Id && p.RepositoryId == workspace.RepositoryId &&
                p.TicketBranch == workspace.BranchName && p.CommitSha == workspace.BaseCommitSha &&
                (p.Status == SourceControlPublicationStatus.AwaitingValidation ||
                 p.Status == SourceControlPublicationStatus.BranchPublishedExternalMerge), cancellationToken)) throw;
            workspace.LastError = $"Cleanup deferred ({WorkspaceOperationErrors.Describe(error).Failure.Code}).";
            result = new(workspace.Id, false, DateTimeOffset.UtcNow.AddDays(7));
        }
        context.Workspace.Status = result.Removed
            ? SourceControlWorkspaceStatus.Removed
            : context.Workspace.Status;
        context.Workspace.RetainUntil = result.RetainUntil;
        if (result.Removed) context.Workspace.LastError = null;
        context.Workspace.UpdatedAt = DateTimeOffset.UtcNow;
        context.Workspace.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    private static bool CanRetainAfterCleanupFailure(Exception error) => error switch
    {
        WorkspaceOperationException { StatusCode: 401 or 403 } => false,
        WorkspaceOperationException operation => WorkspaceOperationErrors.IsRepositoryBusy(operation) ||
            operation is { Failure.Code: "workspace.http_failure", StatusCode: >= 500 or 408 or 429 } ||
            operation.Failure.Code is "workspace.storage_failed" or "workspace.service_unavailable" or
                "workspace.operation_failed" or "workspace.resource_missing" or "workspace.snapshot_invalid",
        HttpRequestException request => request.StatusCode is not (System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized),
        IOException or TimeoutException or OperationCanceledException or InvalidOperationException => true,
        _ => false
    };

    internal static string RequireReviewPatch(string? patch)
    {
        if (string.IsNullOrWhiteSpace(patch) || !patch.StartsWith("Review base: ", StringComparison.Ordinal) ||
            !patch.Contains("\ndiff --git ", StringComparison.Ordinal))
            throw new InvalidOperationException("This publication has no complete code review patch. Publish a new candidate before requesting review.");
        return patch;
    }

    private async Task<GitMergeReview> ReviewMergeAsync(
        Guid organizationId,
        Guid installationId,
        ReviewGitMergeRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRequest(input.WorkItemId, input.AssignmentRevision, input.IdempotencyKey);
        var lead = await RequireMergeReviewerAsync(
            organizationId, installationId, input.WorkItemId,
            input.AssignmentRevision, GitMergeCapabilities.Review, cancellationToken);
        var publication = await LatestPublicationAsync(
            organizationId, input.WorkItemId, input.AssignmentRevision, cancellationToken);
        string? sourceContext = null;
        GitValidationResult? preflight = null;
        string? targetCommit = null;
        var reviewedItem = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == input.WorkItemId && x.OrganizationId == organizationId, cancellationToken);
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(reviewedItem.DeliverySpecificationJson ?? "null", JsonOptions);
        if (delivery?.DeliveryPlanId.HasValue == true)
        {
            var (plan, story) = await CSweet.Infrastructure.WorkManagement.WorkDeliveryTaskAuthorization.RequireAsync(db, reviewedItem, cancellationToken);
            if (story is null || deliveryHost is null) throw new InvalidOperationException("Trusted task integration review is unavailable.");
            var repository = await db.SourceControlRepositories.AsNoTracking().Include(x => x.Connection).SingleAsync(x => x.Id == publication.RepositoryId && x.OrganizationId == organizationId, cancellationToken);
            var binding = new WorkDeliveryBranchBinding(repository.Id, WorkExecutionScopes.Task, reviewedItem.Id, publication.TicketBranch, publication.TargetBranch);
            if (publication.TargetBranch != story.SourceBranch) throw new UnauthorizedAccessException("The publication is outside its story target.");
            var refs = await deliveryHost.DeliveryBranchAsync(CSweet.Infrastructure.WorkManagement.WorkDeliveryService.Operation(plan, repository, binding,
                "inspect", "technical-review:" + publication.Id.ToString("N")), cancellationToken);
            if (refs.SourceCommitSha != publication.CommitSha) throw new InvalidOperationException("The task branch changed; publish and review its current commit.");
            targetCommit = refs.TargetCommitSha;
            if (input.IncludeSourceContext && input.DiffRead == null)
                sourceContext = await CSweet.Infrastructure.WorkManagement.RepositoryPipelineReview.SourceContextAsync(
                    deliveryHost, repository, publication, cancellationToken);
            if (input.DiffRead == null)
                preflight = await CSweet.Infrastructure.WorkManagement.RepositoryPipelineReview.CheckAsync(
                    db, deliveryHost, organizationId, plan.WorkstreamId, publication.RepositoryId,
                    publication.Id, publication.CommitSha, reviewedItem.PlanningSpecificationJson, cancellationToken);
        }
        var evidenceJson = await db.SourceControlValidations.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.PublicationId == publication.Id &&
                        x.CommitSha == publication.CommitSha &&
                        x.Status == SourceControlValidationStatus.Passed &&
                        x.SupersededAt == null)
            .Select(x => x.ResultsJson)
            .ToListAsync(cancellationToken);
        var evidence = evidenceJson
            .SelectMany(ReadPassingQualityEvidence)
            .Take(100)
            .ToList();
        var repositoryName = await db.SourceControlRepositories.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == publication.RepositoryId)
            .Select(x => x.Name)
            .SingleAsync(cancellationToken);
        var patch = RequireReviewPatch(publication.ReviewPatch);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));
        var files = JsonSerializer.Deserialize<string[]>(publication.ChangedFilesJson, JsonOptions) ?? [];
        if (files.Length > 4096) throw new InvalidOperationException("Split this publication into smaller reviewable changes.");
        var page = input.DiffRead is { } read
            ? ReadReviewDiffPage(read, publication.Id, publication.CommitSha, targetCommit, digest, patch) : null;
        return new GitMergeReview(
            publication.Id, publication.RepositoryId, input.WorkItemId,
            repositoryName, publication.CommitSha,
            Uri.TryCreate(publication.PullRequestUrl, UriKind.Absolute, out var pr) ? pr : null,
            input.IncludePatch && input.DiffRead is null ? patch : "",
            evidence, ["Passing QA for the exact candidate SHA"], publication.Status.ToString())
        { SourceContext = sourceContext, ImplementationEvidence = (JsonSerializer.Deserialize<GitValidationResult[]>(publication.ValidationResultsJson, JsonOptions) ?? [])
              .Where(result => result.Command != CSweet.Agent.SDK.RepositoryPipelinePreflight.Receipt)
              .Concat(preflight == null ? [] : new[] { preflight }).ToArray(),
          TargetCommitSha = targetCommit, TargetBranch = publication.TargetBranch, SourceBranch = publication.TicketBranch,
          ChangedFiles = files, PatchDigest = digest, DiffPage = page,
          RemovedFiles = files.Where(path => patch.Contains("\n--- a/" + path + "\n+++ /dev/null", StringComparison.Ordinal)).ToArray() };
    }

    internal static GitReviewDiffPage ReadReviewDiffPage(GitReviewDiffRead read, Guid publicationId,
        string source, string? target, string digest, string patch)
    {
        if (read.PublicationId != publicationId || read.CandidateCommitSha != source ||
            read.TargetCommitSha != target || read.PatchDigest != digest)
            throw new InvalidOperationException("The publication, source, target or review diff changed; restart review of the current reference.");
        if (read.Offset < 0 || read.Offset >= patch.Length || read.MaximumCharacters is < 1 or > 12000)
            throw new ArgumentException("A valid diff offset and a page size from 1 through 12000 characters are required.");
        var length = Math.Min(read.MaximumCharacters, patch.Length - read.Offset);
        if (read.Offset + length < patch.Length && char.IsHighSurrogate(patch[read.Offset + length - 1])) length--;
        if (length == 0) throw new ArgumentException("The diff page must accommodate a complete Unicode character.");
        var next = read.Offset + length;
        return new(digest, read.Offset, patch.Length, patch.Substring(read.Offset, length), next < patch.Length ? next : null);
    }

    private async Task<GitMergeAuthorizationResult> AuthorizeMergeAsync(
        Guid organizationId,
        Guid installationId,
        AuthorizeGitMergeRequest input,
        CancellationToken cancellationToken)
    {
        ValidateAssignmentRequest(input.WorkItemId, input.AssignmentRevision, input.IdempotencyKey);
        if (input.Decision is not (GitMergeDecisions.Approve or GitMergeDecisions.Reject))
            throw new ArgumentException("The merge decision must be Approve or Reject.");
        if (input.Decision == GitMergeDecisions.Reject && string.IsNullOrWhiteSpace(input.Feedback))
            throw new ArgumentException("A rejected merge requires feedback.");
        var lead = await RequireMergeReviewerAsync(
            organizationId, installationId, input.WorkItemId,
            input.AssignmentRevision, GitMergeCapabilities.Authorize, cancellationToken);
        var publication = await LatestPublicationAsync(
            organizationId, input.WorkItemId, input.AssignmentRevision, cancellationToken);
        if (publication.Id != input.PublicationId ||
            !FixedTimeEquals(publication.CommitSha, ValidateCommitSha(input.CandidateCommitSha)))
            throw new InvalidOperationException("The merge candidate changed; review the current exact SHA.");

        var policy = await db.TeamRepositoryPolicies.SingleAsync(x =>
            x.OrganizationId == organizationId && x.TeamId == lead.TeamId &&
            x.RepositoryId == publication.RepositoryId && x.DisabledAt == null,
            cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (input.Decision == GitMergeDecisions.Reject)
        {
            publication.Status = SourceControlPublicationStatus.Superseded;
            publication.UpdatedAt = now;
            publication.Revision++;
            await db.SaveChangesAsync(cancellationToken);
            return new GitMergeAuthorizationResult(
                publication.Id, publication.CommitSha, input.Decision,
                publication.Status.ToString(), now, null);
        }
        var hasPassingQa = await db.SourceControlValidations.AsNoTracking().AnyAsync(x =>
            x.OrganizationId == organizationId && x.PublicationId == publication.Id &&
            x.CommitSha == publication.CommitSha &&
            x.Status == SourceControlValidationStatus.Passed && x.SupersededAt == null,
            cancellationToken);
        if (!hasPassingQa)
            throw new InvalidOperationException("The exact candidate SHA does not have passing QA evidence.");
        var priorAuthorization = await db.SourceControlMergeAuthorizations.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.PublicationId == publication.Id &&
            x.AuthorizedByOrganizationUserId == lead.OrganizationUserId && x.CommitSha == publication.CommitSha,
            cancellationToken);
        if (priorAuthorization is not null)
        {
            if (priorAuthorization.RevokedAt is not null || priorAuthorization.ExpiresAt <= now ||
                priorAuthorization.TeamPolicyRevision != policy.Revision ||
                !decisionSigner.Verify(new SourceControlMergeDecision(organizationId, publication.Id, publication.CommitSha,
                    lead.OrganizationUserId, priorAuthorization.TeamPolicyRevision, priorAuthorization.AuthorizedAt,
                    priorAuthorization.ExpiresAt), priorAuthorization.DecisionSignature))
                throw new InvalidOperationException("The prior merge authorization is no longer valid; publish and review a new candidate.");
            if (publication.Status is not (SourceControlPublicationStatus.ReadyToMerge or
                SourceControlPublicationStatus.AwaitingAdministratorApproval or SourceControlPublicationStatus.Merged))
                throw new InvalidOperationException("The authorized publication requires reconciliation before retrying its decision.");
            return new GitMergeAuthorizationResult(publication.Id, publication.CommitSha, input.Decision,
                publication.Status.ToString(), priorAuthorization.AuthorizedAt, null);
        }
        var expiresAt = now.AddHours(24);
        var authorizationRecord = new SourceControlMergeAuthorization
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PublicationId = publication.Id,
            AuthorizedByOrganizationUserId = lead.OrganizationUserId,
            CommitSha = publication.CommitSha,
            TeamPolicyRevision = policy.Revision,
            AuthorizedAt = now,
            ExpiresAt = expiresAt
        };
        authorizationRecord.DecisionSignature = decisionSigner.Sign(
            new SourceControlMergeDecision(
                organizationId, publication.Id, publication.CommitSha,
                lead.OrganizationUserId, policy.Revision, now, expiresAt));
        db.SourceControlMergeAuthorizations.Add(authorizationRecord);
        publication.Status = policy.MergeApprovalMode == TeamMergeApprovalMode.LeadAuthorizedAutoMerge
            ? SourceControlPublicationStatus.ReadyToMerge
            : SourceControlPublicationStatus.AwaitingAdministratorApproval;
        publication.UpdatedAt = now;
        publication.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        return new GitMergeAuthorizationResult(
            publication.Id, publication.CommitSha, input.Decision,
            publication.Status.ToString(), now, null);
    }

    private async Task<AssignmentContext> RequireAssignmentContextAsync(
        Guid organizationId,
        Guid installationId,
        Guid workItemId,
        long assignmentRevision,
        string action,
        CancellationToken cancellationToken)
    {
        var item = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == workItemId,
            cancellationToken) ?? throw new KeyNotFoundException("The assigned work item was not found.");
        var review = await db.TaskDeliveryReviews.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.TaskId == workItemId && x.QaInstallationId == installationId && x.Status == "Testing", cancellationToken);
        if (review is not null)
        {
            if (item.ArchivedAt is not null || item.AssignmentRevision != assignmentRevision ||
                action is not (GitWorkspaceCapabilities.Prepare or GitWorkspaceCapabilities.Inspect or GitWorkspaceCapabilities.Sync or GitWorkspaceCapabilities.Cleanup))
                throw new UnauthorizedAccessException("QA can only inspect its assigned task revision.");
            var source = await db.SourceControlPublications.AsNoTracking().SingleAsync(x => x.Id == review.PublicationId && x.OrganizationId == organizationId, cancellationToken);
            var origin = await db.SourceControlWorkspaces.AsNoTracking().SingleAsync(x => x.Id == source.WorkspaceId && x.OrganizationId == organizationId, cancellationToken);
            var repo = await db.SourceControlRepositories.AsNoTracking().Include(x => x.Connection).SingleAsync(x => x.Id == review.RepositoryId && x.OrganizationId == organizationId && x.ArchivedAt == null && x.Status == SourceControlRepositoryStatus.Ready, cancellationToken);
            var access = await db.TeamRepositoryPolicies.AsNoTracking().SingleAsync(x => x.OrganizationId == organizationId && x.TeamId == origin.TeamId && x.RepositoryId == repo.Id && x.DisabledAt == null, cancellationToken);
            await RequireActiveTeamMemberAsync(organizationId, installationId, origin.TeamId, cancellationToken);
            return new AssignmentContext(item, origin.TeamId, repo, access, review.CommitSha, IsQualityReview: true);
        }
        var personalPlan = string.IsNullOrWhiteSpace(item.PlanningSpecificationJson) ? null :
            JsonSerializer.Deserialize<WorkItemPlanningSpecification>(item.PlanningSpecificationJson, JsonOptions)?.PersonalPlan;
        // Planned children use their coordinator's live claim. Resolve them through
        // the same personal authorization checks,
        // which validate the current child, coordinator, installation and project binding.
        var personalBoard = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == item.BoardId && x.OrganizationId == organizationId && (x.Kind == WorkBoardKind.Personal ||
                (x.WorkstreamId != null && ((item.SourceConversationId != null && item.ClaimEventId != null) || personalPlan != null))), cancellationToken);
        if (personalBoard is not null)
            return await RequirePersonalAssignmentAsync(organizationId, installationId, item, personalBoard,
                assignmentRevision, action, cancellationToken);
        if (item.AssignmentRevision != assignmentRevision)
            throw new UnauthorizedAccessException("The source-control assignment revision is stale.");
        var activeStageKey = await (
            from stage in db.WorkStageExecutions.AsNoTracking()
            join itemExecution in db.WorkItemExecutions.AsNoTracking()
                on stage.ItemExecutionId equals itemExecution.Id
            where itemExecution.WorkItemId == workItemId &&
                  stage.AgentInstallationId == installationId &&
                  (stage.Status == WorkStageExecutionStatus.Dispatching ||
                   stage.Status == WorkStageExecutionStatus.Running)
            orderby stage.CreatedAt descending
            select stage.StageKey)
            .FirstOrDefaultAsync(cancellationToken);
        if (item.AssignedAgentInstallationId != installationId && activeStageKey is null)
            throw new UnauthorizedAccessException(
                "The source-control assignment belongs to another installation.");
        var repositoryId = ResolveDeliveryRepository(item.DevelopmentBriefJson, item.DeliverySpecificationJson);
        var repository = await db.SourceControlRepositories.AsNoTracking()
            .Include(x => x.Connection)
            .SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == repositoryId &&
            x.Status == SourceControlRepositoryStatus.Ready && x.ArchivedAt == null,
            cancellationToken) ?? throw new InvalidOperationException("The assigned repository is not ready.");
        var teamId = await db.WorkBoards.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == item.BoardId)
            .Select(x => x.TeamId)
            .SingleAsync(cancellationToken)
            ?? throw new InvalidOperationException("The software board is not assigned to a team.");
        var policy = await db.TeamRepositoryPolicies.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.TeamId == teamId &&
            x.RepositoryId == repository.Id && x.DisabledAt == null,
            cancellationToken) ?? throw new InvalidOperationException("The team repository policy is unavailable.");
        await RequireActiveTeamMemberAsync(
            organizationId, installationId, teamId, cancellationToken);
        await RequireAuthorizationAsync(
            organizationId, installationId, action,
            GrantScopeKind.WorkItem, workItemId, cancellationToken);
        string? expectedCommitSha = null;
        var deliverySpec = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(item.DeliverySpecificationJson ?? "null", JsonOptions);
        if (deliverySpec?.DeliveryPlanId.HasValue == true)
            await CSweet.Infrastructure.WorkManagement.WorkDeliveryTaskAuthorization.RequireAsync(db, item, cancellationToken);
        if (activeStageKey is "quality" or ReviewVerification.Stage)
        {
            expectedCommitSha = await (
                from publication in db.SourceControlPublications.AsNoTracking()
                join workspace in db.SourceControlWorkspaces.AsNoTracking()
                    on new { publication.OrganizationId, Id = publication.WorkspaceId }
                    equals new { workspace.OrganizationId, workspace.Id }
                where publication.OrganizationId == organizationId &&
                      workspace.WorkItemId == workItemId &&
                      workspace.AssignmentRevision == assignmentRevision &&
                      publication.Status != SourceControlPublicationStatus.Superseded
                orderby publication.CreatedAt descending
                select publication.CommitSha)
                .FirstOrDefaultAsync(cancellationToken)
                ?? (deliverySpec?.DeliveryPlanId.HasValue == true
                    ? (await CSweet.Infrastructure.WorkManagement.IntegratedCandidateResubmission.CurrentPublicationAsync(db, item, cancellationToken))?.CommitSha : null)
                ?? throw new InvalidOperationException("QA cannot prepare a workspace until an exact source publication exists.");
            expectedCommitSha = ValidateCommitSha(expectedCommitSha);
            if (activeStageKey == "quality" && deliverySpec?.DeliveryPlanId.HasValue == true)
                expectedCommitSha = await db.WorkTaskIntegrationReceipts.AsNoTracking().Where(x => x.OrganizationId == organizationId && x.WorkItemId == item.Id &&
                    x.Status == "Completed" && db.SourceControlPublications.Any(p => p.Id == x.PublicationId && p.CommitSha == expectedCommitSha))
                    .OrderByDescending(x => x.CreatedAt).Select(x => x.CandidateCommitSha).FirstOrDefaultAsync(cancellationToken)
                    ?? throw new InvalidOperationException("QA requires the exact story commit confirmed by trusted task integration.");
        }
        return new AssignmentContext(item, teamId, repository, policy, expectedCommitSha, IsQualityReview: activeStageKey is "quality" or ReviewVerification.Stage);
    }

    private async Task<WorkspaceContext> RequireWorkspaceContextAsync(
        Guid organizationId,
        Guid installationId,
        Guid workspaceId,
        long assignmentRevision,
        string action,
        CancellationToken cancellationToken)
    {
        var workspace = await db.SourceControlWorkspaces.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == workspaceId &&
            x.AgentInstallationId == installationId,
            cancellationToken) ?? throw new KeyNotFoundException("The source-control workspace was not found.");
        if (workspace.AssignmentRevision != assignmentRevision)
            throw new UnauthorizedAccessException("The source-control workspace assignment is stale.");
        var assignment = await RequireAssignmentContextAsync(
            organizationId, installationId, workspace.WorkItemId,
            assignmentRevision, action, cancellationToken);
        if (workspace.RepositoryId != assignment.Repository.Id ||
            workspace.TeamId != assignment.TeamId)
            throw new UnauthorizedAccessException("The source-control workspace no longer matches its assignment.");
        if (assignment.IsQualityReview && !string.Equals(workspace.BaseCommitSha, assignment.ExpectedCommitSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The assigned QA commit changed. Prepare the current review snapshot before continuing.");
        return new WorkspaceContext(workspace, assignment.Repository, assignment.IsQualityReview);
    }

    internal async Task<TeamLeadContext> RequireMergeReviewerAsync(
        Guid organizationId,
        Guid installationId,
        Guid workItemId,
        long assignmentRevision,
        string action,
        CancellationToken cancellationToken)
    {
        var item = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == workItemId,
            cancellationToken) ?? throw new KeyNotFoundException("The work item was not found.");
        if (item.AssignmentRevision != assignmentRevision)
            throw new UnauthorizedAccessException("The merge review assignment is stale.");
        var teamId = await db.WorkBoards.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == item.BoardId)
            .Select(x => x.TeamId)
            .SingleAsync(cancellationToken)
            ?? throw new InvalidOperationException("The software board is not assigned to a team.");
        var caller = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == installationId && x.IsActive,
            cancellationToken) ?? throw new UnauthorizedAccessException("The installation has no active employee identity.");
        var leadId = await db.OrganizationTeams.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == teamId && x.ArchivedAt == null)
            .Select(x => x.LeadOrganizationUserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (leadId == Guid.Empty)
            throw new UnauthorizedAccessException("The repository team is unavailable.");
        if (leadId != caller.Id)
        {
            await RequireActiveTeamMemberAsync(organizationId, installationId, teamId, cancellationToken);
            // The dispatched stage is the resolved assignment snapshot. A planned future
            // assignment or an old completed review does not confer current authority.
            var assignedReview = await (
                from stage in db.WorkStageExecutions.AsNoTracking()
                join execution in db.WorkItemExecutions.AsNoTracking() on stage.ItemExecutionId equals execution.Id
                join sprint in db.WorkSprintExecutions.AsNoTracking() on execution.SprintExecutionId equals sprint.Id
                where sprint.OrganizationId == organizationId && sprint.BoardId == item.BoardId &&
                      sprint.Status == WorkSprintExecutionStatus.Active && execution.WorkItemId == workItemId &&
                      execution.Status == WorkItemExecutionStatus.Running &&
                      (execution.CurrentStageKey == "merge-decision" ||
                       (action == GitMergeCapabilities.Review && (execution.CurrentStageKey == "technical-review" || execution.CurrentStageKey == "quality"))) &&
                      stage.StageKey == execution.CurrentStageKey && stage.Traversal == execution.Traversal &&
                      stage.AgentInstallationId == installationId && stage.OrganizationUserId == caller.Id &&
                      (stage.Status == WorkStageExecutionStatus.Dispatching || stage.Status == WorkStageExecutionStatus.Running)
                select stage.Id).AnyAsync(cancellationToken);
            if (!assignedReview)
                throw new UnauthorizedAccessException("Only the team lead or the currently assigned merge reviewer may decide this merge.");
        }
        await RequireAuthorizationAsync(
            organizationId, installationId, action,
            GrantScopeKind.WorkItem, workItemId, cancellationToken);
        return new TeamLeadContext(teamId, caller.Id);
    }

    private async Task<SourceControlPublication> LatestPublicationAsync(
        Guid organizationId,
        Guid workItemId,
        long assignmentRevision,
        CancellationToken cancellationToken) =>
        await (
            from publication in db.SourceControlPublications
            join workspace in db.SourceControlWorkspaces.AsNoTracking()
                on new { publication.OrganizationId, Id = publication.WorkspaceId }
                equals new { workspace.OrganizationId, workspace.Id }
            where publication.OrganizationId == organizationId &&
                  workspace.WorkItemId == workItemId &&
                  workspace.AssignmentRevision == assignmentRevision &&
                  publication.Status != SourceControlPublicationStatus.Superseded
            orderby publication.CreatedAt descending
            select publication)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new KeyNotFoundException("No current publication exists for this assignment.");

    private async Task<Guid> RequireActiveTeamMemberAsync(
        Guid organizationId,
        Guid installationId,
        Guid teamId,
        CancellationToken cancellationToken)
    {
        var organizationUserId = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.AgentInstallationId == installationId && x.IsActive)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("The installation has no active employee identity.");
        if (!await db.TeamMemberships.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.TeamId == teamId &&
                x.OrganizationUserId == organizationUserId && x.EndedAt == null,
                cancellationToken))
            throw new UnauthorizedAccessException("The installation is not an active member of this team.");
        return organizationUserId;
    }

    private async Task RequireAuthorizationAsync(
        Guid organizationId,
        Guid installationId,
        string action,
        GrantScopeKind scope,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var decision = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.AgentInstallation, installationId,
            action, scope, scopeId, cancellationToken);
        if (!decision.Allowed)
            throw new UnauthorizedAccessException("The installation is not authorized for this source-control operation.");
    }

    private static TrustedWorkspaceOperationRequest Operation(
        WorkspaceContext context,
        string idempotencyKey) => new(
            context.Workspace.OrganizationId,
            context.Workspace.RepositoryId,
            context.Workspace.Id,
            context.Workspace.WorkspaceKey,
            context.Workspace.WorkItemId,
            context.Workspace.AssignmentRevision,
            idempotencyKey);

    private GitWorkspaceResult ToWorkspaceResult(
        SourceControlWorkspace workspace,
        AssignmentContext context,
        string path,
        bool resumed) => new(
            workspace.Id,
            workspace.WorkItemId,
            path,
            workspace.RepositoryId,
            context.Repository.Connection?.Provider.ToString() ?? SourceControlProvider.GenericGit.ToString(),
            context.Repository.Connection?.Provider is SourceControlProvider.GitHub or SourceControlProvider.InternalGit
                ? GitDeliveryKinds.PullRequest
                : GitDeliveryKinds.BranchOnly,
            workspace.BaseCommitSha,
            workspace.Status.ToString(),
            resumed)
        {
            // QA reviews an exact commit. Naming the author's task branch would make the SDK
            // resume that branch instead of downloading the prepared review snapshot.
            BranchName = _transferLimits.AgentGitDelivery && !context.IsQualityReview &&
                         context.Repository.Connection?.Provider is SourceControlProvider.InternalGit
                ? workspace.BranchName
                : null
        };

    private static string AgentWorkspacePath(SourceControlWorkspace workspace) =>
        $"/workspace/{workspace.WorkItemId:N}/{workspace.AssignmentRevision}";

    private static void ValidateAgentWorkspacePath(string path, Guid workspaceId)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            !path.StartsWith("/workspace/", StringComparison.Ordinal) ||
            path.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException($"GitHost returned an invalid agent workspace for {workspaceId:D}.");
    }

    private static string DeterministicBranch(WorkTask item)
    {
        if (JsonSerializer.Deserialize<WorkItemDeliverySpecification>(item.DeliverySpecificationJson ?? "null", JsonOptions)?.DeliveryPlanId.HasValue == true)
            return $"csweet/task/{item.Id:N}/r{item.AssignmentRevision}";
        var slug = new string(item.Title.ToLowerInvariant()
            .Select(x => char.IsAsciiLetterOrDigit(x) ? x : '-')
            .ToArray());
        while (slug.Contains("--", StringComparison.Ordinal))
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        slug = slug.Trim('-');
        if (slug.Length > 48) slug = slug[..48].TrimEnd('-');
        if (slug.Length == 0) slug = "work";
        return $"csweet/{item.Id:N}-{slug}";
    }

    private static void ValidateAssignmentRequest(
        Guid workItemId,
        long assignmentRevision,
        string idempotencyKey)
    {
        if (workItemId == Guid.Empty) throw new ArgumentException("A work item is required.");
        ValidateAssignmentRevision(assignmentRevision);
        ValidateIdempotencyKey(idempotencyKey);
    }

    private static void ValidateAssignmentRevision(long value)
    {
        if (value < 1) throw new ArgumentException("The authoritative assignment revision is required.");
    }

    private static RepositoryProvisioningResult ToProvisioningResult(
        RepositoryProvisioningRequest request) => new(
        request.Id,
        request.Status.ToString(),
        request.RepositoryId,
        request.ApprovalId,
        request.Status switch
        {
            RepositoryProvisioningStatus.AwaitingApproval =>
                "A manager or owner must approve this private code project.",
            RepositoryProvisioningStatus.Failed => request.FailureMessage,
            _ => null
        });

    private static string Slug(string value)
    {
        var slug = new string(value.Trim().ToLowerInvariant()
            .Select(x => char.IsAsciiLetterOrDigit(x) ? x : '-')
            .ToArray());
        while (slug.Contains("--", StringComparison.Ordinal))
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        slug = slug.Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? "project" : slug;
    }

    private static void ValidateIdempotencyKey(string value) =>
        RequireBounded(value, 160, "idempotency key");

    private static string ValidateCommitSha(string value)
    {
        value = RequireBounded(value, 64, "commit SHA");
        if (value.Length < 40 || value.Any(x => !Uri.IsHexDigit(x)))
            throw new ArgumentException("The commit SHA is invalid.");
        return value.ToLowerInvariant();
    }

    private static string RequireBounded(string value, int maximum, string label)
    {
        value = value?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Length > maximum)
            throw new ArgumentException($"The {label} must contain 1 to {maximum} characters.");
        return value;
    }

    private static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(left.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(right.ToLowerInvariant()));

    private static T Read<T>(RequestCapability request) =>
        request.Payload.ToElement().Deserialize<T>(JsonOptions)
        ?? throw new JsonException("Capability payload was empty.");

    private static CapabilityResult Success(string requestId, object value) => new()
    {
        RequestId = requestId,
        Succeeded = true,
        Payload = JsonPayload.From(value, JsonOptions)
    };

    private static CapabilityResult Failure(
        string requestId,
        PlatformCapabilityErrorCode code,
        string error) => new()
    {
        RequestId = requestId,
        Succeeded = false,
        Error = error,
        Payload = JsonPayload.From(new { code = code.ToString(), error }, JsonOptions)
    };

    private sealed record AssignmentContext(
        WorkTask Item,
        Guid TeamId,
        SourceControlRepository Repository,
        TeamRepositoryPolicy Policy,
        string? ExpectedCommitSha,
        bool IsQualityReview = false);

    private sealed record WorkspaceContext(
        SourceControlWorkspace Workspace,
        SourceControlRepository Repository,
        bool IsQualityReview);

    internal sealed record TeamLeadContext(Guid TeamId, Guid OrganizationUserId);
}
