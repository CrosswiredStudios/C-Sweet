using System.Text.Json;
using CSweet.Application.Security;
using CSweet.Application.Setup;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkBoardService(
    CSweetDbContext db,
    IScopedActionAuthorizationService authorization,
    IAuditEventWriter audit,
    IWorkOrchestrationService? orchestration = null,
    IWorkDeliveryService? delivery = null) : IWorkBoardService
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public async Task<WorkBoardDirectoryResponse> ListDirectoryAsync(
        Guid organizationId,
        Guid applicationUserId,
        WorkBoardDirectoryQuery query,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        await WorkBoardProvisioning.EnsureLegacyGrantsAsync(db, organizationId, member, cancellationToken);
        var readGrants = await ActiveGrantsAsync(organizationId, member.Id, cancellationToken);
        if (!readGrants.Any(x => x.Action == WorkBoardActions.Read))
        {
            await WriteDeniedAsync(organizationId, member, WorkBoardActions.Read, null, cancellationToken);
            throw new UnauthorizedAccessException("The current user does not have a board read grant.");
        }

        await WorkBoardProvisioning.EnsureDefaultBoardAsync(db, organizationId, cancellationToken);

        var accessibleBoardIds = readGrants
            .Where(x => x.Action == WorkBoardActions.Read && x.ScopeKind == GrantScopeKind.Board && x.ScopeId.HasValue)
            .Select(x => x.ScopeId!.Value)
            .ToHashSet();
        var organizationRead = readGrants.Any(x =>
            x.Action == WorkBoardActions.Read && x.ScopeKind == GrantScopeKind.Organization);

        var boards = db.WorkBoards.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard)
            .Where(x => organizationRead || accessibleBoardIds.Contains(x.Id));
        if (!query.IncludeArchived)
            boards = boards.Where(x => x.ArchivedAt == null);
        if (query.WorkstreamId.HasValue)
            boards = boards.Where(x => x.WorkstreamId == query.WorkstreamId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLower();
            boards = boards.Where(x =>
                x.Name.ToLower().Contains(search) || x.Description.ToLower().Contains(search));
        }

        var boardRows = await boards
            .Select(x => new
            {
                Board = x,
                ActiveItemCount = db.CoreWorkTasks.Count(task => task.BoardId == x.Id &&
                    task.Status != WorkTaskStatus.Completed && task.Status != WorkTaskStatus.Cancelled),
                Preference = db.WorkBoardUserPreferences
                    .Where(preference => preference.BoardId == x.Id &&
                        preference.OrganizationUserId == member.Id)
                    .Select(preference => new { preference.IsFavorite, preference.LastVisitedAt })
                    .SingleOrDefault()
            })
            .ToListAsync(cancellationToken);

        if (query.FavoritesOnly)
            boardRows = boardRows.Where(x => x.Preference?.IsFavorite == true).ToList();

        var allOrganizationGrants = await ActiveOrganizationGrantsAsync(organizationId, cancellationToken);
        var summaries = boardRows
            .Select(x => ToSummary(
                x.Board,
                member.Id,
                readGrants,
                allOrganizationGrants,
                x.Preference?.IsFavorite ?? false,
                x.Preference?.LastVisitedAt,
                x.ActiveItemCount))
            .OrderByDescending(x => x.IsFavorite)
            .ThenByDescending(x => x.LastVisitedAt)
            .ThenByDescending(x => x.IsDefault)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var create = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.OrganizationUser, member.Id,
            WorkBoardActions.Create, GrantScopeKind.Organization, null, cancellationToken);
        if (!create.Allowed)
        {
            create = readGrants.Any(x =>
                x.Action == WorkBoardActions.Create &&
                x.ScopeKind == GrantScopeKind.Team &&
                x.ScopeId.HasValue)
                ? new ScopedAuthorizationDecision(true, WorkBoardActions.Create)
                : create;
        }
        await WriteAllowedAsync(
            organizationId, member, WorkBoardActions.Read, null,
            readGrants.First(x => x.Action == WorkBoardActions.Read).Id,
            new { count = summaries.Count, query.Search, query.WorkstreamId, query.IncludeArchived, query.FavoritesOnly },
            cancellationToken);
        return new WorkBoardDirectoryResponse(summaries, create.Allowed);
    }

    public async Task<WorkBoardDetailResponse?> GetAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, member, WorkBoardActions.Read, boardId, cancellationToken);
        var board = await db.WorkBoards
            .Include(x => x.Columns.OrderBy(column => column.Position))
            .SingleOrDefaultAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
                cancellationToken);
        if (board is null) return null;
        await WorkBoardProvisioning.EnsureTaskPlacementAsync(db, board, cancellationToken);
        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(cancellationToken);

        var preference = await db.WorkBoardUserPreferences.SingleOrDefaultAsync(x =>
            x.BoardId == boardId && x.OrganizationUserId == member.Id, cancellationToken);
        if (preference is null)
        {
            preference = new WorkBoardUserPreference
            {
                Id = Guid.NewGuid(),
                BoardId = boardId,
                OrganizationUserId = member.Id
            };
            db.WorkBoardUserPreferences.Add(preference);
        }
        preference.LastVisitedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var detail = await ToDetailAsync(board, member.Id, cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, WorkBoardActions.Read, boardId,
            decision.GrantId!.Value, new { boardId }, cancellationToken);
        return detail;
    }

    public async Task<WorkBoardDetailResponse> CreateAsync(
        Guid organizationId,
        Guid applicationUserId,
        CreateWorkBoardRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireCreateAsync(
            organizationId, member, request.TeamId, cancellationToken);
        await ValidateRequestAsync(
            organizationId, request.Name, request.WorkstreamId, request.TeamId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var managerId = request.ManagerOrganizationUserId ??
            (request.TeamId.HasValue
                ? await db.OrganizationTeams.Where(x => x.Id == request.TeamId.Value)
                    .Select(x => x.LeadOrganizationUserId).SingleAsync(cancellationToken)
                : member.Id);
        await ValidateManagerAsync(organizationId, managerId, cancellationToken);
        var profileKey = await RequireBoardProfileAsync(
            organizationId, request.WorkstreamId, request.ProfileKey, cancellationToken);
        var boardKey = await ResolveBoardKeyAsync(
            organizationId, request.Key, request.Name, null, cancellationToken);
        var board = new WorkBoard
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkstreamId = request.WorkstreamId,
            TeamId = request.TeamId,
            ProfileKey = profileKey,
            ManagerOrganizationUserId = managerId,
            Key = boardKey,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim() ?? string.Empty,
            CreatedAt = now,
            UpdatedAt = now,
            Columns =
            [
                NewColumn("To Do", WorkBoardColumnCategory.ToDo, 0),
                NewColumn("Done", WorkBoardColumnCategory.Done, 1)
            ]
        };
        // A project board starts with its accountable manager and earlier participants holding their access.
        await using var transaction = board.WorkstreamId.HasValue && db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System);
        if (board.WorkstreamId.HasValue) await projectPolicy.LockAsync(organizationId, cancellationToken);
        db.WorkBoards.Add(board);
        if (board.WorkstreamId.HasValue)
            await new CSweet.Infrastructure.Core.ProjectSetupService(db, TimeProvider.System, projectPolicy)
                .ReconcileProjectBoardAccessAsync(board, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, WorkBoardActions.Create, board.Id,
            decision.GrantId!.Value,
            new { board.Id, board.Name, board.WorkstreamId, board.TeamId },
            cancellationToken);
        return await ToDetailAsync(board, member.Id, cancellationToken);
    }

    private async Task<string> RequireBoardProfileAsync(
        Guid organizationId, Guid? workstreamId, string profileKey, CancellationToken cancellationToken)
    {
        if (!workstreamId.HasValue) return PlatformWorkTypeCatalog.RequireProfile(profileKey).Key;
        var expected = await (from workstream in db.Workstreams.AsNoTracking()
                join profile in db.WorkstreamProfileDefinitions.AsNoTracking()
                    on new { Key = workstream.ProfileKey!, Version = workstream.ProfileVersion!.Value, Digest = workstream.ProfileDefinitionDigest! }
                    equals new { profile.Key, profile.Version, Digest = profile.DefinitionDigest }
                where workstream.OrganizationId == organizationId && workstream.Id == workstreamId.Value
                select profile.DefaultBoardProfileKey).SingleOrDefaultAsync(cancellationToken);
        if (expected is null || !string.Equals(expected, profileKey, StringComparison.Ordinal))
            throw new ArgumentException("The board profile must match the Workstream profile's declared default board profile.");
        return expected;
    }

    public async Task<WorkBoardDetailResponse?> UpdateAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        UpdateWorkBoardRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, member, WorkBoardActions.Configure, boardId, cancellationToken);
        await ValidateRequestAsync(
            organizationId, request.Name, request.WorkstreamId, teamId: null, cancellationToken);
        var board = await db.WorkBoards
            .Include(x => x.Columns.OrderBy(column => column.Position))
            .SingleOrDefaultAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
                cancellationToken);
        if (board is null) return null;
        if (board.ArchivedAt.HasValue)
            throw new InvalidOperationException("Archived boards must be restored before they can be configured.");
        if (request.ExpectedRevision.HasValue && request.ExpectedRevision != board.Revision)
            throw new DbUpdateConcurrencyException("The board changed since it was loaded.");

        if (request.IsDefault && !board.IsDefault)
        {
            var defaults = await db.WorkBoards
                .Where(x => x.OrganizationId == organizationId && x.IsDefault && x.Id != boardId)
                .ToListAsync(cancellationToken);
            foreach (var current in defaults)
                current.IsDefault = false;
        }
        board.Name = request.Name.Trim();
        board.Description = request.Description?.Trim() ?? string.Empty;
        board.WorkstreamId = request.WorkstreamId;
        if (request.ManagerOrganizationUserId.HasValue)
        {
            await ValidateManagerAsync(
                organizationId, request.ManagerOrganizationUserId.Value, cancellationToken);
            board.ManagerOrganizationUserId = request.ManagerOrganizationUserId;
        }
        if (!string.IsNullOrWhiteSpace(request.Key))
            board.Key = await ResolveBoardKeyAsync(
                organizationId, request.Key, request.Name, board.Id, cancellationToken);
        board.IsDefault = request.IsDefault || board.IsDefault;
        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, WorkBoardActions.Configure, board.Id,
            decision.GrantId!.Value,
            new { board.Id, board.Name, board.WorkstreamId, board.IsDefault }, cancellationToken);
        return await ToDetailAsync(board, member.Id, cancellationToken);
    }

    public Task<bool> ArchiveAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default) =>
        SetArchiveStateAsync(organizationId, boardId, applicationUserId, archive: true, cancellationToken);

    public Task<bool> RestoreAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default) =>
        SetArchiveStateAsync(organizationId, boardId, applicationUserId, archive: false, cancellationToken);

    public async Task<bool> SetFavoriteAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        bool isFavorite,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        await RequireAsync(organizationId, member, WorkBoardActions.Read, boardId, cancellationToken);
        if (!await db.WorkBoards.AnyAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
                cancellationToken))
            return false;
        var preference = await db.WorkBoardUserPreferences.SingleOrDefaultAsync(x =>
            x.BoardId == boardId && x.OrganizationUserId == member.Id, cancellationToken);
        if (preference is null)
        {
            preference = new WorkBoardUserPreference
            {
                Id = Guid.NewGuid(),
                BoardId = boardId,
                OrganizationUserId = member.Id
            };
            db.WorkBoardUserPreferences.Add(preference);
        }
        preference.IsFavorite = isFavorite;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<WorkBoardDetailResponse?> ConfigureColumnsAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        ConfigureWorkBoardColumnsRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, member, WorkBoardActions.ConfigureColumns, boardId, cancellationToken);
        var board = await db.WorkBoards
            .Include(x => x.Columns)
            .SingleOrDefaultAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
                cancellationToken);
        if (board is null) return null;
        if (board.ArchivedAt.HasValue)
            throw new InvalidOperationException("Archived boards must be restored before their columns can be configured.");
        if (board.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The board changed since it was loaded.");
        if (request.Columns.Count == 0)
            throw new ArgumentException("At least one board column is required.");

        var parsed = request.Columns.Select((column, position) => new
        {
            column.Id,
            Name = column.Name.Trim(),
            Category = ParseEnum<WorkBoardColumnCategory>(column.Category, "column category"),
            WipPolicy = ParseEnum<WorkBoardWipPolicy>(column.WipPolicy, "WIP policy"),
            column.WipLimit,
            Position = position
        }).ToList();
        if (parsed.Any(x => string.IsNullOrWhiteSpace(x.Name)))
            throw new ArgumentException("Every board column requires a name.");
        if (parsed.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != parsed.Count)
            throw new ArgumentException("Board column names must be unique.");
        if (!parsed.Any(x => x.Category == WorkBoardColumnCategory.ToDo) ||
            !parsed.Any(x => x.Category == WorkBoardColumnCategory.Done))
            throw new ArgumentException("A board requires at least one To Do column and one Done column.");
        if (parsed.Any(x => x.WipPolicy != WorkBoardWipPolicy.Disabled &&
                            (!x.WipLimit.HasValue || x.WipLimit <= 0)))
            throw new ArgumentException("Warning and hard WIP policies require a positive limit.");

        var requestedIds = parsed.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToHashSet();
        if (requestedIds.Count != parsed.Count(x => x.Id.HasValue) ||
            requestedIds.Any(id => board.Columns.All(x => x.Id != id)))
            throw new ArgumentException("A column identifier is duplicated or does not belong to this board.");

        var removed = board.Columns.Where(x => !requestedIds.Contains(x.Id)).ToList();
        var occupiedRemovedIds = await db.CoreWorkTasks
            .Where(x => x.BoardId == boardId && x.BoardColumnId != null &&
                        removed.Select(column => column.Id).Contains(x.BoardColumnId.Value))
            .Select(x => x.BoardColumnId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (occupiedRemovedIds.Count > 0)
            throw new InvalidOperationException("Move all cards out of a column before removing it.");

        db.WorkBoardColumns.RemoveRange(removed);
        foreach (var input in parsed)
        {
            var column = input.Id.HasValue
                ? board.Columns.Single(x => x.Id == input.Id.Value)
                : new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board.Id };
            column.Name = input.Name;
            column.Category = input.Category;
            column.Position = input.Position;
            column.WipPolicy = input.WipPolicy;
            column.WipLimit = input.WipPolicy == WorkBoardWipPolicy.Disabled ? null : input.WipLimit;
            if (!input.Id.HasValue) db.WorkBoardColumns.Add(column);
        }

        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, WorkBoardActions.ConfigureColumns, board.Id,
            decision.GrantId!.Value,
            new { board.Id, board.Revision, columnCount = parsed.Count }, cancellationToken);
        return await GetDetailWithoutVisitAsync(board, member.Id, cancellationToken);
    }

    public async Task<WorkBoardItemResponse> CreateItemAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        CreateBoardWorkItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, member, WorkItemActions.Create, boardId, cancellationToken);
        var board = await db.WorkBoards
            .Include(x => x.Columns)
            .SingleOrDefaultAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId &&
                x.ArchivedAt == null && x.Kind == WorkBoardKind.Standard,
                cancellationToken)
            ?? throw new KeyNotFoundException("Board was not found.");
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("Work item title is required.");
        var parentTypeKey = request.ParentItemId.HasValue
            ? await db.CoreWorkTasks.Where(x => x.Id == request.ParentItemId &&
                    x.OrganizationId == organizationId && x.BoardId == boardId)
                .Select(x => x.TypeKey).SingleOrDefaultAsync(cancellationToken)
            : null;
        if (string.IsNullOrWhiteSpace(request.TypeKey))
            throw new ArgumentException("A registered work item type key is required.");
        var type = await RequireWorkItemTypeAsync(board, request.TypeKey, parentTypeKey, cancellationToken);
        var kind = ParseEnum<WorkItemKind>(type.Kind, "work item kind");
        if (!string.IsNullOrWhiteSpace(request.Kind) &&
            !request.Kind.Equals(type.Kind, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"Work item kind '{request.Kind}' does not match type '{type.Key}' ({type.Kind}).");
        var priority = ParseEnum<WorkTaskPriority>(request.Priority, "work item priority");
        var column = request.ColumnId.HasValue
            ? board.Columns.SingleOrDefault(x => x.Id == request.ColumnId.Value)
            : board.Columns.OrderBy(x => x.Position)
                .FirstOrDefault(x => x.Category == WorkBoardColumnCategory.ToDo);
        if (column is null)
            throw new ArgumentException("The selected column does not belong to this board.");
        await EnforceWipLimitAsync(boardId, column, null, cancellationToken);

        if (request.ParentItemId.HasValue && !await db.CoreWorkTasks.AnyAsync(x =>
                x.Id == request.ParentItemId &&
                x.OrganizationId == organizationId &&
                x.BoardId == boardId, cancellationToken))
            throw new ArgumentException("The parent work item must belong to the same board.");

        var executable = type.ExecutionMode == CSweet.WorkManagement.Contracts.WorkItemExecutionModes.Executable;
        if (executable && !request.AccountableOrganizationUserId.HasValue)
            throw new ArgumentException("Executable work items require an accountable organization user.");
        if (request.AccountableOrganizationUserId.HasValue)
            await ValidateManagerAsync(
                organizationId, request.AccountableOrganizationUserId.Value, cancellationToken);
        var published = await db.WorkOrchestrationPolicies.AsNoTracking()
            .Where(x => x.BoardId == boardId && x.PublishedRevisionId != null)
            .Select(x => x.PublishedRevisionId)
            .SingleOrDefaultAsync(cancellationToken);
        if (executable && !published.HasValue)
            throw new InvalidOperationException(
                "Publish an orchestration policy before creating executable work items.");
        var policyRevision = published.HasValue
            ? await db.WorkOrchestrationPolicyRevisions.AsNoTracking()
                .SingleAsync(x => x.Id == published.Value, cancellationToken)
            : null;
        var policyStages = published.HasValue
            ? await db.WorkOrchestrationStages.AsNoTracking()
                .Where(x => x.PolicyRevisionId == published.Value)
                .ToListAsync(cancellationToken)
            : [];
        ValidateStageAssignments(
            executable, policyRevision?.InitialStageKey, policyStages, request.StageAssignments);
        if (executable && CSweet.Agent.SDK.EvidenceWriteScope.Read(request.Planning?.Constraints) is { } scope)
        {
            if (scope.ResolutionOwnerId is Guid owner && (owner != member.Id || owner != board.ManagerOrganizationUserId))
                throw new UnauthorizedAccessException("Only the current resolution owner can publish shared contributions.");
            await WorkEvidenceOwnership.CheckAsync(db, organizationId, boardId, Guid.Empty, scope, cancellationToken,
                resolution: WorkEvidenceOwnership.Resolution.Read(request.ProposalProvenance?.CoordinationSessionId,
                    request.ProposalProvenance?.ArtifactDigest,request.ProposalProvenance?.ProposalItemKey,
                    scope.ResolutionOwnerId,JsonSerializer.Serialize(request.Planning,JsonOptions)));
        }

        if (request.Planning?.Workflow?.ProjectCompletionSource != null && board.WorkstreamId is Guid finalProject)
            request = request with { Planning = await WorkOutcomeService.WithApprovedCriteriaAsync(
                db, organizationId, finalProject, request.Planning, cancellationToken) };
        var normalized = await WorkItemMentionCodec.NormalizeAndValidateAsync(
            db, organizationId, request.Title, request.Description, request.Mentions,
            cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var item = new WorkTask
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = boardId,
            BoardColumnId = column.Id,
            AccountableOrganizationUserId = request.AccountableOrganizationUserId,
            IdentifierSequence = board.NextItemSequence,
            Identifier = $"{board.Key}-{board.NextItemSequence}",
            ParentWorkTaskId = request.ParentItemId,
            Kind = kind,
            TypeKey = type.Key,
            IsExecutable = executable,
            PlanningRevision = 1,
            Title = normalized.Title,
            Description = normalized.Description,
            StructuredMentionsJson = normalized.MentionsJson,
            PlanningSpecificationJson = request.Planning is null
                ? null
                : JsonSerializer.Serialize(request.Planning, JsonOptions),
            ProposalCoordinationSessionId = request.ProposalProvenance?.CoordinationSessionId,
            ProposalArtifactDigest = request.ProposalProvenance?.ArtifactDigest,
            ProposalItemKey = request.ProposalProvenance?.ProposalItemKey,
            Status = StatusFor(column.Category),
            Priority = priority,
            BoardRank = (await db.CoreWorkTasks
                .Where(x => x.BoardColumnId == column.Id)
                .MaxAsync(x => (long?)x.BoardRank, cancellationToken) ?? 0) + 1024,
            DueDate = request.DueDate,
            CreatedAt = now,
            UpdatedAt = now
        };
        board.NextItemSequence++;
        db.CoreWorkTasks.Add(item);
        var declaredDependencies = request.Planning?.DependencyItemIds ?? [];
        if (declaredDependencies.Count > 0)
        {
            var unique = declaredDependencies.Distinct().ToArray();
            if (unique.Contains(item.Id) || await db.CoreWorkTasks.CountAsync(t => t.OrganizationId == organizationId &&
                t.BoardId == boardId && t.ArchivedAt == null && unique.Contains(t.Id), cancellationToken) != unique.Length)
                throw new ArgumentException("Planning predecessors must be existing work on this board.");
            foreach (var dependency in unique) db.WorkItemDependencies.Add(new() { WorkItemId = item.Id, DependsOnWorkItemId = dependency });
        }
        foreach (var policyKey in type.RequiredApprovalPolicyKeys)
        {
            item.Approvals.Add(new WorkItemApproval
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, BoardId = boardId,
                WorkItemId = item.Id, PolicyKey = policyKey,
                Status = CSweet.WorkManagement.Contracts.WorkItemApprovalStatuses.Pending,
                PlanningRevision = item.PlanningRevision,
                RequiredRoleCategory = "software-architect",
                CreatedAt = now, UpdatedAt = now
            });
        }
        foreach (var assignment in request.StageAssignments)
        {
            db.WorkItemStageAssignments.Add(new WorkItemStageAssignment
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                BoardId = boardId,
                WorkItemId = item.Id,
                StageKey = assignment.StageKey,
                PrincipalKind = ParseEnum<WorkOrchestrationPrincipalKind>(
                    assignment.PrincipalKind, "stage assignment principal kind"),
                OrganizationUserId = assignment.OrganizationUserId,
                AgentInstallationId = assignment.AgentInstallationId,
                PlatformAction = assignment.PlatformAction,
                RequirementsJson = assignment.Requirements is null
                    ? null
                    : JsonSerializer.Serialize(assignment.Requirements, JsonOptions),
                SelectionEvidenceJson = assignment.SelectionEvidence is null
                    ? null
                    : JsonSerializer.Serialize(assignment.SelectionEvidence, JsonOptions),
                CreatedAt = now
            });
        }
        AddActivity(
            organizationId, boardId, item.Id, member, WorkItemActions.Create,
            "item.created", decision, new { columnId = column.Id }, now);
        await QueueRealtimeAsync(
            organizationId, boardId, item.Id, "item.created",
            item.Revision, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, WorkItemActions.Create, boardId,
            decision.GrantId!.Value,
            new { boardId, item.Id, item.Kind, item.BoardColumnId }, cancellationToken);
        return (await ResolveCardOwnersAsync(organizationId, boardId, [ToItemResponse(item)], cancellationToken))[0];
    }

    public async Task<WorkBoardItemResponse?> RetryItemAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid applicationUserId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        // Retry is "move the blocked card back to Ready": sprint cards retry their stopped stage, other cards
        // return to the board's ready column with their blocker cleared.
        var item = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId, cancellationToken);
        if (item is null) return null;
        if (item.Status is not (WorkTaskStatus.Blocked or WorkTaskStatus.Failed))
            throw new InvalidOperationException("This ticket is not blocked, so there is nothing to retry.");
        var ready = await db.WorkBoardColumns.AsNoTracking()
            .Where(x => x.BoardId == boardId && x.Category == WorkBoardColumnCategory.ToDo)
            .OrderByDescending(x => x.Position).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("This board has no ready column to return the ticket to.");
        return await MoveItemAsync(organizationId, boardId, itemId, applicationUserId,
            new MoveBoardWorkItemRequest(ready, null, expectedRevision), cancellationToken);
    }

    public async Task<WorkBoardItemResponse?> MoveItemAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid applicationUserId,
        MoveBoardWorkItemRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        if (!await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
                cancellationToken))
            return null;
        var item = await db.CoreWorkTasks.Include(x => x.Dependencies).SingleOrDefaultAsync(x =>
            x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
            cancellationToken);
        if (item is null) return null;
        if (item.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException("The work item changed since it was loaded.");
        if (delivery is not null && item.TypeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1)
        {
            // A declared delivery ticket's column follows its delivery plan. Moving a blocked one to a ready or
            // working column retries the check it stopped at, like a sprint card; other moves are refused.
            var deliveryTarget = await db.WorkBoardColumns.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.TargetColumnId && x.BoardId == boardId, cancellationToken);
            var retry = item.Status is WorkTaskStatus.Blocked or WorkTaskStatus.Failed &&
                deliveryTarget?.Category is WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress;
            if (await delivery.MoveDeclaredTicketAsync(organizationId, applicationUserId, itemId, retry, cancellationToken))
            {
                await db.Entry(item).ReloadAsync(cancellationToken);
                return (await ResolveCardOwnersAsync(organizationId, boardId, [ToItemResponse(item)], cancellationToken))[0];
            }
        }
        if (await db.WorkItemExecutions.AnyAsync(x =>
                x.WorkItemId == itemId &&
                (x.SprintExecution!.Status == WorkSprintExecutionStatus.Active ||
                 x.SprintExecution.Status == WorkSprintExecutionStatus.Paused),
                cancellationToken))
        {
            // Moving a blocked sprint card back to a ready or working column is how a person says
            // "try again": the orchestrator retries the stage the ticket stopped at.
            var retryTarget = await db.WorkBoardColumns.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.TargetColumnId && x.BoardId == boardId, cancellationToken);
            if (orchestration is not null &&
                item.Status is WorkTaskStatus.Blocked or WorkTaskStatus.Failed &&
                retryTarget?.Category is WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress)
            {
                await orchestration.RetryItemAsync(organizationId, boardId, itemId, applicationUserId,
                    new WorkOrchestrationControlRequest(request.ExpectedRevision,
                        $"board-move:{itemId:N}:{item.Revision}"), cancellationToken);
                return (await ResolveCardOwnersAsync(organizationId, boardId, [ToItemResponse(item)], cancellationToken))[0];
            }
            throw new InvalidOperationException(
                "Sprint cards are moved by the work orchestrator. To retry a blocked card, move it to a ready column or use Retry.");
        }

        var target = await db.WorkBoardColumns.SingleOrDefaultAsync(x =>
            x.Id == request.TargetColumnId && x.BoardId == boardId, cancellationToken)
            ?? throw new ArgumentException("The target column does not belong to this board.");
        var action = target.Category switch
        {
            WorkBoardColumnCategory.Done when item.Status != WorkTaskStatus.Completed =>
                WorkItemActions.Complete,
            WorkBoardColumnCategory.Cancelled when item.Status != WorkTaskStatus.Cancelled =>
                WorkItemActions.Cancel,
            WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress
                when item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled =>
                WorkItemActions.Reopen,
            _ => WorkItemActions.Move
        };
        if (target.Category == WorkBoardColumnCategory.Done)
            await WorkDeliveryTaskAuthorization.PreventManualCompletionAsync(db, item, cancellationToken);
        var decision = await RequireAsync(
            organizationId, member, action, boardId, cancellationToken);
        if (RequiresApprovedPlanning(target))
        {
            var approvalBlocked = await db.WorkItemApprovals.AnyAsync(x =>
                x.WorkItemId == item.Id &&
                ((x.Status != CSweet.WorkManagement.Contracts.WorkItemApprovalStatuses.Approved &&
                  x.Status != CSweet.WorkManagement.Contracts.WorkItemApprovalStatuses.Waived) ||
                 x.PlanningRevision != item.PlanningRevision),
                cancellationToken);
            if (approvalBlocked)
                throw new InvalidOperationException(
                    "This work item cannot enter a ready or executing column until its required planning approvals are current.");
        }
        await EnforceWipLimitAsync(boardId, target, item.Id, cancellationToken);

        var targetItems = await db.CoreWorkTasks
            .Where(x => x.BoardColumnId == target.Id && x.Id != item.Id)
            .OrderBy(x => x.BoardRank)
            .ToListAsync(cancellationToken);
        var sourceColumnId = item.BoardColumnId;
        var wasStopped = item.Status is WorkTaskStatus.Blocked or WorkTaskStatus.Failed;
        item.BoardRank = RankBefore(targetItems, request.BeforeItemId);
        item.BoardColumnId = target.Id;
        item.Status = StatusFor(target.Category);
        if (wasStopped && target.Category is WorkBoardColumnCategory.ToDo or WorkBoardColumnCategory.InProgress)
        {
            // Leaving Blocked clears the blocker so the owner treats the ticket as fresh, claimable work.
            item.BlockReason = null; item.ClaimEventId = null; item.ClaimExpiresAt = null;
            item.NextReviewAt = null; item.WaitingReason = null; item.WaitingDependencyJson = null; item.WaitingOnOrganizationUserId = null;
        }
        item.Revision++;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        AddActivity(
            organizationId, boardId, item.Id, member, action,
            EventTypeFor(action), decision,
            new { sourceColumnId, targetColumnId = target.Id, item.BoardRank },
            item.UpdatedAt);
        await QueueRealtimeAsync(
            organizationId, boardId, item.Id, EventTypeFor(action),
            item.Revision, cancellationToken);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, item.SprintId, EventTypeFor(action),
            item.UpdatedAt, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, action, boardId, decision.GrantId!.Value,
            new { boardId, item.Id, targetColumnId = target.Id, item.BoardRank, item.Revision },
            cancellationToken);
        return (await ResolveCardOwnersAsync(organizationId, boardId, [ToItemResponse(item)], cancellationToken))[0];
    }

    private async Task<WorkBoardDetailResponse> GetDetailWithoutVisitAsync(
        WorkBoard board,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var refreshed = await db.WorkBoards.AsNoTracking()
            .Include(x => x.Columns.OrderBy(column => column.Position))
            .SingleAsync(x => x.Id == board.Id, cancellationToken);
        return await ToDetailAsync(refreshed, memberId, cancellationToken);
    }

    private async Task EnforceWipLimitAsync(
        Guid boardId,
        WorkBoardColumn column,
        Guid? excludedItemId,
        CancellationToken cancellationToken)
    {
        if (column.WipPolicy != WorkBoardWipPolicy.HardLimit || !column.WipLimit.HasValue)
            return;
        var count = await db.CoreWorkTasks.CountAsync(x =>
            x.BoardId == boardId &&
            x.BoardColumnId == column.Id &&
            (!excludedItemId.HasValue || x.Id != excludedItemId), cancellationToken);
        if (count >= column.WipLimit.Value)
            throw new InvalidOperationException(
                $"Column '{column.Name}' has reached its WIP limit of {column.WipLimit.Value}.");
    }

    private static bool RequiresApprovedPlanning(WorkBoardColumn column) =>
        column.Category == WorkBoardColumnCategory.InProgress ||
        column.Name.Contains("ready", StringComparison.OrdinalIgnoreCase);

    private static long RankBefore(List<WorkTask> targetItems, Guid? beforeItemId)
    {
        if (!beforeItemId.HasValue)
            return (targetItems.LastOrDefault()?.BoardRank ?? 0) + 1024;
        var index = targetItems.FindIndex(x => x.Id == beforeItemId.Value);
        if (index < 0)
            throw new ArgumentException("The reference work item is not in the target column.");
        var before = targetItems[index].BoardRank;
        var previous = index == 0 ? 0 : targetItems[index - 1].BoardRank;
        if (before - previous > 1)
            return previous + ((before - previous) / 2);

        var now = DateTimeOffset.UtcNow;
        for (var position = 0; position < targetItems.Count; position++)
        {
            targetItems[position].BoardRank = (position + 1L) * 1024;
            targetItems[position].Revision++;
            targetItems[position].UpdatedAt = now;
        }
        before = targetItems[index].BoardRank;
        previous = index == 0 ? 0 : targetItems[index - 1].BoardRank;
        return previous + ((before - previous) / 2);
    }

    private static T ParseEnum<T>(string value, string label) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new ArgumentException($"The {label} '{value}' is invalid.");

    private static WorkTaskStatus StatusFor(WorkBoardColumnCategory category) => category switch
    {
        WorkBoardColumnCategory.ToDo => WorkTaskStatus.Ready,
        WorkBoardColumnCategory.InProgress => WorkTaskStatus.Running,
        WorkBoardColumnCategory.Done => WorkTaskStatus.Completed,
        WorkBoardColumnCategory.Cancelled => WorkTaskStatus.Cancelled,
        WorkBoardColumnCategory.Blocked => WorkTaskStatus.Blocked,
        _ => WorkTaskStatus.Ready
    };

    private static WorkBoardItemResponse ToItemResponse(WorkTask item) => new(
        item.Id,
        item.BoardId!.Value,
        item.BoardColumnId!.Value,
        item.ParentWorkTaskId,
        item.SprintId,
        item.Kind.ToString(),
        item.Title,
        item.Description,
        item.Status.ToString(),
        item.Priority.ToString(),
        item.EstimatePoints,
        item.BoardRank,
        item.Revision,
        item.DueDate,
        item.CreatedAt,
        item.UpdatedAt,
        AssignedWorkerId: item.AssignedWorkerId,
        AssignedEmployeeId: item.AssignedEmployeeId,
        AssignedInstallationId: item.AssignedAgentInstallationId,
        AssignedDisplayName: item.AssignedEmployee?.DisplayName ?? item.AssignedWorker?.Name,
        AssignmentRevision: item.AssignmentRevision)
    {
        TypeKey = item.TypeKey,
        ExecutionMode = item.IsExecutable
            ? CSweet.WorkManagement.Contracts.WorkItemExecutionModes.Executable
            : CSweet.WorkManagement.Contracts.WorkItemExecutionModes.Container,
        PlanningRevision = item.PlanningRevision,
        Identifier = item.Identifier,
        BlockReason = item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled ? null : item.BlockReason,
        InputWaitReason = item.WaitingReason,
        DependencyItemIds = item.Dependencies.Select(x => x.DependsOnWorkItemId).ToArray(),
        AccountableOrganizationUserId = item.AccountableOrganizationUserId,
        StageAssignments = item.StageAssignments.Select(ToAssignmentContract).ToList(),
        Mentions = WorkItemMentionCodec.Deserialize(item.StructuredMentionsJson),
        Planning = DeserializeJson<CSweet.WorkManagement.Contracts.WorkItemPlanningSpecification>(
            item.PlanningSpecificationJson),
        Delivery = DeserializeJson<CSweet.WorkManagement.Contracts.WorkItemDeliverySpecification>(
            item.DeliverySpecificationJson),
        ProposalProvenance = item.ProposalCoordinationSessionId.HasValue &&
                             !string.IsNullOrWhiteSpace(item.ProposalArtifactDigest) &&
                             !string.IsNullOrWhiteSpace(item.ProposalItemKey)
            ? new CSweet.WorkManagement.Contracts.WorkItemProposalProvenance(
                item.ProposalCoordinationSessionId.Value, item.ProposalArtifactDigest, item.ProposalItemKey)
            : null,
        EstimateProvenance = DeserializeJson<CSweet.WorkManagement.Contracts.WorkEstimateProvenance>(
            item.EstimateProvenanceJson),
        Approvals = item.Approvals.Select(ToApprovalContract).ToList()
    };

    private static CSweet.WorkManagement.Contracts.WorkItemApproval ToApprovalContract(
        WorkItemApproval approval) => new(
            approval.Id, approval.PolicyKey, approval.Status, approval.PlanningRevision,
            approval.ApproverEmployeeId, approval.ApproverInstallationId,
            approval.RequiredRoleCategory, approval.ArtifactDigest,
            approval.CoordinationSessionId, approval.Rationale,
            approval.CreatedAt, approval.UpdatedAt)
        { ManagerWaiverSource = approval.ManagerWaiverSource };

    private static T? DeserializeJson<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try { return JsonSerializer.Deserialize<T>(json, JsonOptions); }
        catch (JsonException) { return default; }
    }

    private static CSweet.WorkManagement.Contracts.WorkStageAssignment ToAssignmentContract(
        WorkItemStageAssignment assignment) => new(
            assignment.StageKey,
            assignment.PrincipalKind.ToString(),
            assignment.OrganizationUserId,
            assignment.AgentInstallationId,
            assignment.PlatformAction)
        {
            Requirements = DeserializeJson<CSweet.WorkManagement.Contracts.WorkAssignmentRequirements>(
                assignment.RequirementsJson),
            SelectionEvidence = DeserializeJson<CSweet.WorkManagement.Contracts.WorkAssignmentSelectionEvidence>(
                assignment.SelectionEvidenceJson)
        };

    private static void ValidateStageAssignments(
        bool executable,
        string? initialStageKey,
        IReadOnlyList<WorkOrchestrationStage> stages,
        IReadOnlyList<CSweet.WorkManagement.Contracts.WorkStageAssignment> assignments)
    {
        if (!executable)
        {
            if (assignments.Count > 0)
                throw new ArgumentException("Container work items cannot have execution-stage assignments.");
            return;
        }
        if (assignments.Select(x => x.StageKey).Distinct(StringComparer.Ordinal).Count() != assignments.Count)
            throw new ArgumentException("A stage may have only one assignment.");
        var stageByKey = stages.ToDictionary(x => x.Key, StringComparer.Ordinal);
        foreach (var assignment in assignments)
        {
            if (!stageByKey.TryGetValue(assignment.StageKey, out var stage))
                throw new ArgumentException($"Stage '{assignment.StageKey}' is not in the published policy.");
            var kind = ParseEnum<WorkOrchestrationPrincipalKind>(
                assignment.PrincipalKind, "stage assignment principal kind");
            if (kind == WorkOrchestrationPrincipalKind.Unassigned)
                throw new ArgumentException($"Stage '{assignment.StageKey}' must be omitted until it has an assignee.");
            if (stage.Type == WorkOrchestrationStageType.AgentExecution &&
                (kind != WorkOrchestrationPrincipalKind.AgentInstallation || !assignment.AgentInstallationId.HasValue))
                throw new ArgumentException($"Agent stage '{stage.Key}' requires an exact agent installation.");
            if (stage.Type == WorkOrchestrationStageType.ManualWork &&
                (kind != WorkOrchestrationPrincipalKind.Human || !assignment.OrganizationUserId.HasValue))
                throw new ArgumentException($"Manual stage '{stage.Key}' requires a human organization user.");
            if (stage.Type == WorkOrchestrationStageType.MemberExecution &&
                !((kind == WorkOrchestrationPrincipalKind.Human && assignment.OrganizationUserId.HasValue) ||
                  (kind == WorkOrchestrationPrincipalKind.AgentInstallation && assignment.AgentInstallationId.HasValue)))
                throw new ArgumentException($"Member stage '{stage.Key}' requires an exact human or agent assignee.");
            if (stage.Type == WorkOrchestrationStageType.ManagerApproval &&
                kind != WorkOrchestrationPrincipalKind.BoardManager)
                throw new ArgumentException($"Approval stage '{stage.Key}' must be assigned to the board manager.");
            if (stage.Type == WorkOrchestrationStageType.TrustedPlatformAction &&
                (kind != WorkOrchestrationPrincipalKind.PlatformAction || string.IsNullOrWhiteSpace(assignment.PlatformAction)))
                throw new ArgumentException($"Platform stage '{stage.Key}' requires a registered platform action.");
            if ((assignment.Requirements is null) != (assignment.SelectionEvidence is null))
                throw new ArgumentException($"Stage '{assignment.StageKey}' requires both assignment requirements and selection evidence.");
            if (assignment.SelectionEvidence is not null &&
                assignment.SelectionEvidence.AgentInstallationId != assignment.AgentInstallationId)
                throw new ArgumentException($"Stage '{assignment.StageKey}' selection evidence identifies a different installation.");
        }
        var initialStage = stages.SingleOrDefault(x => x.Key == initialStageKey)
            ?? throw new ArgumentException("The published work policy does not have a valid initial work stage.");
        if ((initialStage.Type is WorkOrchestrationStageType.AgentExecution or
                WorkOrchestrationStageType.ManualWork or WorkOrchestrationStageType.MemberExecution) &&
            assignments.All(x => !x.StageKey.Equals(initialStage.Key, StringComparison.Ordinal)))
            throw new ArgumentException(
                $"Initial stage '{initialStage.Key}' requires an exact assignment before work is executable.");
    }

    private async Task ValidateManagerAsync(
        Guid organizationId,
        Guid organizationUserId,
        CancellationToken cancellationToken)
    {
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.Id == organizationUserId && x.OrganizationId == organizationId && x.IsActive,
                cancellationToken))
            throw new ArgumentException("The selected organization user is not active in this organization.");
    }

    private async Task<string> ResolveBoardKeyAsync(
        Guid organizationId,
        string? requested,
        string name,
        Guid? excludedBoardId,
        CancellationToken cancellationToken)
    {
        var seed = string.IsNullOrWhiteSpace(requested)
            ? new string(name.Where(char.IsLetterOrDigit).Take(6).ToArray())
            : requested.Trim();
        seed = seed.ToUpperInvariant();
        if (seed.Length < 2) seed = $"B{seed}1";
        if (!Regex.IsMatch(seed, "^[A-Z][A-Z0-9]{1,11}$"))
            throw new ArgumentException("Board key must be 2-12 uppercase letters or digits and begin with a letter.");
        var candidate = seed;
        var suffix = 2;
        while (await db.WorkBoards.AsNoTracking().AnyAsync(x =>
                   x.OrganizationId == organizationId && x.Key == candidate &&
                   (!excludedBoardId.HasValue || x.Id != excludedBoardId.Value), cancellationToken))
        {
            var tail = suffix++.ToString();
            candidate = $"{seed[..Math.Min(seed.Length, 12 - tail.Length)]}{tail}";
        }
        return candidate;
    }

    private async Task<bool> SetArchiveStateAsync(
        Guid organizationId,
        Guid boardId,
        Guid applicationUserId,
        bool archive,
        CancellationToken cancellationToken)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var action = archive ? WorkBoardActions.Archive : WorkBoardActions.Restore;
        var decision = await RequireAsync(organizationId, member, action, boardId, cancellationToken);
        var board = await db.WorkBoards.SingleOrDefaultAsync(x =>
            x.Id == boardId && x.OrganizationId == organizationId && x.Kind == WorkBoardKind.Standard,
            cancellationToken);
        if (board is null) return false;
        if (archive && board.IsDefault)
            throw new InvalidOperationException("The default board cannot be archived.");
        board.ArchivedAt = archive ? DateTimeOffset.UtcNow : null;
        board.Revision++;
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await WriteAllowedAsync(
            organizationId, member, action, board.Id, decision.GrantId!.Value,
            new { board.Id, archived = archive }, cancellationToken);
        return true;
    }

    private void AddActivity(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        OrganizationUser member,
        string action,
        string eventType,
        ScopedAuthorizationDecision decision,
        object data,
        DateTimeOffset occurredAt) =>
        db.WorkItemActivities.Add(new WorkItemActivity
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = boardId,
            WorkItemId = itemId,
            EventType = eventType,
            Action = action,
            ActorKind = GrantSubjectKind.OrganizationUser,
            ActorSubjectId = member.Id,
            ActorDisplayName = member.DisplayName,
            AuthorizingGrantId = decision.GrantId,
            AuthorizingGrantRevision = decision.GrantRevision,
            DataJson = JsonSerializer.Serialize(data, JsonOptions),
            OccurredAt = occurredAt
        });

    private async Task QueueRealtimeAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        string changeType,
        long revision,
        CancellationToken cancellationToken)
    {
        var recipients = await ResolveRealtimeRecipientsAsync(
            organizationId, boardId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            RecipientOrganizationUserIdsJson =
                JsonSerializer.Serialize(recipients, JsonOptions),
            EventType = AppRealtimeEvents.WorkBoardChanged,
            Subject = $"organizations/{organizationId:D}/work/boards/{boardId:D}",
            DataJson = JsonSerializer.Serialize(new
            {
                boardId,
                itemId,
                changeType,
                revision
            }, JsonOptions),
            Status = ApplicationRealtimeOutboxStatus.Pending,
            NextAttemptAt = now,
            OccurredAt = now
        });
    }

    private async Task<IReadOnlyList<Guid>> ResolveRealtimeRecipientsAsync(
        Guid organizationId,
        Guid boardId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x =>
                x.OrganizationId == organizationId &&
                x.SubjectKind == GrantSubjectKind.OrganizationUser &&
                x.RevokedAt == null &&
                (!x.ExpiresAt.HasValue || x.ExpiresAt > now) &&
                (x.ScopeKind == GrantScopeKind.Organization ||
                 (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId)) &&
                (x.Action == WorkBoardActions.Read ||
                 x.Action == WorkItemActions.Read))
            .Select(x => new { x.SubjectId, x.Action })
            .ToListAsync(cancellationToken);
        var boardReaders = grants.Where(x => x.Action == WorkBoardActions.Read)
            .Select(x => x.SubjectId).ToHashSet();
        var itemReaders = grants.Where(x => x.Action == WorkItemActions.Read)
            .Select(x => x.SubjectId).ToHashSet();
        boardReaders.IntersectWith(itemReaders);
        return await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                boardReaders.Contains(x.Id) &&
                x.OrganizationId == organizationId &&
                x.EmployeeType == EmployeeType.Human &&
                x.IsActive)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    private static string EventTypeFor(string action) => action switch
    {
        WorkItemActions.Complete => "item.completed",
        WorkItemActions.Cancel => "item.cancelled",
        WorkItemActions.Reopen => "item.reopened",
        _ => "item.moved"
    };

    private async Task<OrganizationUser> ResolveMemberAsync(
        Guid organizationId,
        Guid applicationUserId,
        CancellationToken cancellationToken) =>
        await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.ApplicationUserId == applicationUserId &&
            x.EmployeeType == EmployeeType.Human &&
            x.IsActive, cancellationToken)
        ?? throw new UnauthorizedAccessException("The current user is not an active human member of this organization.");

    private async Task<ScopedAuthorizationDecision> RequireAsync(
        Guid organizationId,
        OrganizationUser member,
        string action,
        Guid? boardId,
        CancellationToken cancellationToken)
    {
        await WorkBoardProvisioning.EnsureLegacyGrantsAsync(db, organizationId, member, cancellationToken);
        var decision = await authorization.AuthorizeAsync(
            organizationId,
            GrantSubjectKind.OrganizationUser,
            member.Id,
            action,
            boardId.HasValue ? GrantScopeKind.Board : GrantScopeKind.Organization,
            boardId,
            cancellationToken);
        if (decision.Allowed) return decision;
        await WriteDeniedAsync(organizationId, member, action, boardId, cancellationToken);
        throw new UnauthorizedAccessException($"The current user does not have the required '{action}' grant.");
    }

    private async Task ValidateRequestAsync(
        Guid organizationId,
        string name,
        Guid? workstreamId,
        Guid? teamId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Board name is required.", nameof(name));
        if (workstreamId.HasValue && !await db.Workstreams.AnyAsync(x =>
                x.Id == workstreamId && x.OrganizationId == organizationId, cancellationToken))
            throw new ArgumentException("The selected workstream does not belong to this organization.", nameof(workstreamId));
        if (teamId.HasValue && !await db.OrganizationTeams.AnyAsync(x =>
                x.Id == teamId && x.OrganizationId == organizationId && x.ArchivedAt == null,
                cancellationToken))
            throw new ArgumentException("The selected team is not active in this organization.", nameof(teamId));
    }

    private async Task<ScopedAuthorizationDecision> RequireCreateAsync(
        Guid organizationId,
        OrganizationUser member,
        Guid? teamId,
        CancellationToken cancellationToken)
    {
        await WorkBoardProvisioning.EnsureLegacyGrantsAsync(db, organizationId, member, cancellationToken);
        var decision = await authorization.AuthorizeAsync(
            organizationId,
            GrantSubjectKind.OrganizationUser,
            member.Id,
            WorkBoardActions.Create,
            teamId.HasValue ? GrantScopeKind.Team : GrantScopeKind.Organization,
            teamId,
            cancellationToken);
        if (decision.Allowed) return decision;
        await WriteDeniedAsync(organizationId, member, WorkBoardActions.Create, null, cancellationToken);
        throw new UnauthorizedAccessException(
            teamId.HasValue
                ? "The current user does not have a create grant for the selected team."
                : "The current user does not have an organization board-create grant.");
    }

    private async Task<WorkBoardDetailResponse> ToDetailAsync(
        WorkBoard board,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var grants = await ActiveGrantsAsync(board.OrganizationId, memberId, cancellationToken);
        var all = await ActiveOrganizationGrantsAsync(board.OrganizationId, cancellationToken);
        var preference = await db.WorkBoardUserPreferences.AsNoTracking().SingleOrDefaultAsync(x =>
            x.BoardId == board.Id && x.OrganizationUserId == memberId, cancellationToken);
        var count = await db.CoreWorkTasks.CountAsync(x =>
            x.OrganizationId == board.OrganizationId && x.BoardId == board.Id && x.ArchivedAt == null &&
            x.Status != WorkTaskStatus.Completed &&
            x.Status != WorkTaskStatus.Cancelled, cancellationToken);
        var canReadItems = HasActionForBoard(grants, WorkItemActions.Read, board.Id);
        var itemRows = canReadItems
            ? await db.CoreWorkTasks.AsNoTracking()
                .Include(x => x.Approvals)
                .Include(x => x.Dependencies)
                .Include(x => x.StageAssignments)
                .Where(x => x.OrganizationId == board.OrganizationId && x.BoardId == board.Id &&
                    x.BoardColumnId != null && x.ArchivedAt == null)
                .OrderBy(x => x.BoardColumnId)
                .ThenBy(x => x.BoardRank)
                .ToListAsync(cancellationToken)
            : [];
        var items = await ResolveCardOwnersAsync(board.OrganizationId, board.Id,
            itemRows.Select(ToItemResponse).ToList(), cancellationToken);
        if (board.Kind == WorkBoardKind.Standard && board.ArchivedAt == null && board.WorkstreamId.HasValue)
        {
            var reviews = items.Where(i => i.Status == "Blocked" && i.TypeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1)
                .ToDictionary(i => i.Id, i => i.BoardId);
            var progress = await WorkCorrectionProgressReader.ReadAsync(db, board.OrganizationId, memberId, reviews, cancellationToken);
            if (progress.Count > 0)
                items = items.Select(i => i with { Correction = progress.GetValueOrDefault(i.Id) }).ToList();
        }
        return new WorkBoardDetailResponse(
            ToSummary(board, memberId, grants, all, preference?.IsFavorite ?? false,
                preference?.LastVisitedAt, count),
            board.Columns.OrderBy(x => x.Position)
                .Select(x => new WorkBoardColumnResponse(
                    x.Id, x.Name, x.Category.ToString(), x.Position, x.WipPolicy.ToString(), x.WipLimit))
                .ToList(),
            items)
        {
            History = canReadItems && HasActionForBoard(grants, WorkOrchestrationActions.Read, board.Id)
                ? await ProjectWorkflowHistory.ReadAsync(db, board, memberId, null, null, null, cancellationToken) : [],
            LinkedCommitments = await LinkedCommitmentsAsync(board, memberId, cancellationToken),
            PlanningContributions = canReadItems ? await PlanningContributionsAsync(board, itemRows, cancellationToken) : []
        };
    }

    private const int LinkedCommitmentScanLimit = 500;

    /// <summary>
    /// Reads the personal commitments bound to this team board through their work context. Personal boards are
    /// private to the reporting chain, so only a human manager or owner receives them here. The result is a
    /// read-only projection; it grants nothing and changes no card.
    /// </summary>
    private async Task<IReadOnlyList<WorkBoardLinkedCommitmentResponse>> LinkedCommitmentsAsync(
        WorkBoard board, Guid memberId, CancellationToken cancellationToken)
    {
        if (board.Kind != WorkBoardKind.Standard) return [];
        var viewer = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == memberId && x.OrganizationId == board.OrganizationId && x.IsActive, cancellationToken);
        if (viewer is null || viewer.EmployeeType != EmployeeType.Human ||
            viewer.PermissionLevel < OrganizationPermissionLevel.Manager) return [];
        // The stored context is a jsonb column, so it cannot be searched as text in the database. Read a bounded,
        // newest-first set of personal cards that carry a context; parsed equality below binds the board.
        var rows = await db.CoreWorkTasks.AsNoTracking().Where(x =>
                x.OrganizationId == board.OrganizationId && x.ArchivedAt == null &&
                x.Status != WorkTaskStatus.Cancelled && x.PersonalWorkContextJson != null &&
                x.Board != null && x.Board.Kind == WorkBoardKind.Personal && x.Board.ArchivedAt == null)
            .OrderByDescending(x => x.UpdatedAt).Take(LinkedCommitmentScanLimit).ToListAsync(cancellationToken);
        var linked = new List<(WorkTask Item, Guid? SessionId)>();
        foreach (var row in rows)
        {
            try
            {
                using var context = JsonDocument.Parse(row.PersonalWorkContextJson!);
                if (ContextGuid(context.RootElement, "boardId") != board.Id) continue;
                linked.Add((row, ContextGuid(context.RootElement, "coordinationSessionId")));
                if (linked.Count == 50) break;
            }
            catch (JsonException) { }
        }
        if (linked.Count == 0) return [];
        var ownerIds = linked.Where(x => x.Item.AssignedEmployeeId.HasValue)
            .Select(x => x.Item.AssignedEmployeeId!.Value).Distinct().ToArray();
        var owners = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == board.OrganizationId && ownerIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        var sessionIds = linked.Where(x => x.SessionId.HasValue).Select(x => x.SessionId!.Value).Distinct().ToArray();
        var sessions = sessionIds.Length == 0
            ? new List<CSweet.Domain.Communications.AgentCoordinationSession>()
            : await db.AgentCoordinationSessions.AsNoTracking()
                .Where(x => x.OrganizationId == board.OrganizationId && sessionIds.Contains(x.Id))
                .ToListAsync(cancellationToken);
        var conversations = sessions.ToDictionary(x => x.Id, x => x.ConversationId);
        var collaborations = sessions.ToDictionary(x => x.Id);
        return linked.Select(x => new WorkBoardLinkedCommitmentResponse(
            x.Item.Id,
            x.Item.AssignedEmployeeId,
            x.Item.AssignedEmployeeId is { } ownerId && owners.TryGetValue(ownerId, out var name) ? name : string.Empty,
            x.Item.Title,
            x.Item.Status.ToString(),
            x.Item.WaitingReason,
            x.Item.BlockReason,
            x.Item.NextReviewAt,
            x.SessionId,
            x.SessionId is { } sessionId && conversations.TryGetValue(sessionId, out var conversation) ? conversation : null,
            x.Item.UpdatedAt)
        {
            // The viewer is a human manager (checked above), which is what the retry and stop endpoints require.
            CoordinationRevision = x.SessionId is { } revisionOf && collaborations.TryGetValue(revisionOf, out var known)
                ? known.Revision : null,
            CanRetry = x.SessionId is { } retryOf && collaborations.TryGetValue(retryOf, out var stopped) &&
                stopped.Status is CSweet.Domain.Communications.AgentCoordinationStatus.Blocked
                    or CSweet.Domain.Communications.AgentCoordinationStatus.Failed,
            CanStop = x.SessionId is { } stopOf && collaborations.TryGetValue(stopOf, out var running) &&
                running.Status is CSweet.Domain.Communications.AgentCoordinationStatus.Active
                    or CSweet.Domain.Communications.AgentCoordinationStatus.Summarizing
        }).ToList();
    }

    private static Guid? ContextGuid(JsonElement context, string name)
    {
        if (context.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in context.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String && property.Value.TryGetGuid(out var value) ? value : null;
        return null;
    }

    private static WorkBoardSummaryResponse ToSummary(
        WorkBoard board,
        Guid memberId,
        IReadOnlyList<ScopedActionGrant> memberGrants,
        IReadOnlyList<ScopedActionGrant> allGrants,
        bool favorite,
        DateTimeOffset? lastVisitedAt,
        int activeItemCount)
    {
        var allowed = memberGrants
            .Where(x => x.ScopeKind == GrantScopeKind.Organization ||
                        (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == board.Id))
            .Select(x => x.Action)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        if (!HasActionForBoard(memberGrants, WorkItemActions.Read, board.Id))
            activeItemCount = 0;
        var grantedSubjects = allGrants
            .Where(x => x.Action == WorkBoardActions.Read &&
                        (x.ScopeKind == GrantScopeKind.Organization ||
                         (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == board.Id)))
            .Select(x => (x.SubjectKind, x.SubjectId))
            .Distinct()
            .Count();
        return new WorkBoardSummaryResponse(
            board.Id, board.OrganizationId, board.WorkstreamId,
            board.Name, board.Description, board.IsDefault, board.ArchivedAt.HasValue,
            favorite, lastVisitedAt, activeItemCount, grantedSubjects,
            board.Revision,
            board.CreatedAt, board.UpdatedAt, allowed)
        {
            TeamId = board.TeamId,
            ManagerOrganizationUserId = board.ManagerOrganizationUserId,
            Key = board.Key,
            ProfileKey = board.ProfileKey
        };
    }

    private static bool HasActionForBoard(
        IReadOnlyList<ScopedActionGrant> grants,
        string action,
        Guid boardId) =>
        grants.Any(x =>
            x.Action == action &&
            (x.ScopeKind == GrantScopeKind.Organization ||
             (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId)));

    private async Task<List<ScopedActionGrant>> ActiveGrantsAsync(
        Guid organizationId,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.ScopedActionGrants.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.SubjectKind == GrantSubjectKind.OrganizationUser &&
                        x.SubjectId == memberId &&
                        x.RevokedAt == null &&
                        (!x.ExpiresAt.HasValue || x.ExpiresAt > now))
            .ToListAsync(cancellationToken);
    }

    private async Task<List<ScopedActionGrant>> ActiveOrganizationGrantsAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.ScopedActionGrants.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                        x.RevokedAt == null &&
                        (!x.ExpiresAt.HasValue || x.ExpiresAt > now))
            .ToListAsync(cancellationToken);
    }

    private Task WriteDeniedAsync(
        Guid organizationId,
        OrganizationUser member,
        string action,
        Guid? boardId,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(new AuditEventWriteRequest(
            "work.authorization.denied",
            "WorkManagement",
            "Inbound",
            "Denied",
            organizationId,
            boardId.HasValue ? "WorkBoard" : "Organization",
            boardId ?? organizationId,
            $"Denied {action}.",
            MetadataJson: JsonSerializer.Serialize(new { action, boardId }),
            Actor: new AuditActor(
                "Human", true, member.ApplicationUserId, member.Id, member.DisplayName),
            ErrorCode: "grant_required"),
            cancellationToken);

    private Task WriteAllowedAsync(
        Guid organizationId,
        OrganizationUser member,
        string action,
        Guid? boardId,
        Guid grantId,
        object metadata,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(new AuditEventWriteRequest(
            action,
            "WorkManagement",
            "Inbound",
            "Completed",
            organizationId,
            boardId.HasValue ? "WorkBoard" : "Organization",
            boardId ?? organizationId,
            $"Completed {action}.",
            MetadataJson: JsonSerializer.Serialize(new { action, grantId, data = metadata }),
            Actor: new AuditActor(
                "Human", true, member.ApplicationUserId, member.Id, member.DisplayName)),
            cancellationToken);

    private async Task<CSweet.WorkManagement.Contracts.WorkItemTypeDefinition> RequireWorkItemTypeAsync(
        WorkBoard board,
        string typeKey,
        string? parentTypeKey,
        CancellationToken cancellationToken)
    {
        if (typeKey == CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1 && parentTypeKey is null)
            return PlatformWorkTypeCatalog.WorkflowTicketFor(board.ProfileKey);
        if (board.WorkstreamId.HasValue)
        {
            var workstream = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(
                x => x.Id == board.WorkstreamId.Value, cancellationToken);
            if (workstream?.ProfileKey is not null && workstream.ProfileVersion.HasValue &&
                workstream.ProfileDefinitionDigest is not null)
            {
                var definitionJson = await db.WorkstreamProfileDefinitions.AsNoTracking().Where(x =>
                        x.Key == workstream.ProfileKey && x.Version == workstream.ProfileVersion &&
                        x.DefinitionDigest == workstream.ProfileDefinitionDigest &&
                        x.DefaultBoardProfileKey == board.ProfileKey)
                    .Select(x => x.DefinitionJson).SingleOrDefaultAsync(cancellationToken);
                if (definitionJson is not null &&
                    WorkstreamProfileWorkTypeCatalog.Read(definitionJson, board.ProfileKey).Count > 0)
                    return WorkstreamProfileWorkTypeCatalog.RequireType(
                        definitionJson, board.ProfileKey, typeKey, parentTypeKey);
            }
        }
        return PlatformWorkTypeCatalog.RequireType(board.ProfileKey, typeKey, parentTypeKey);
    }

    private static WorkBoardColumn NewColumn(
        string name,
        WorkBoardColumnCategory category,
        int position) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Category = category,
            Position = position,
            WipPolicy = WorkBoardWipPolicy.Disabled
        };
}
