using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class WorkIssueAuthorizationTests
{
    [Theory]
    [InlineData(OrganizationPermissionLevel.Owner, true, true)]
    [InlineData(OrganizationPermissionLevel.Manager, true, true)]
    [InlineData(OrganizationPermissionLevel.Contributor, true, false)]
    [InlineData(OrganizationPermissionLevel.Owner, false, false)]
    public async Task OverviewUsesHumanDocumentVisibilityAndStillRequiresBoardAccess(
        OrganizationPermissionLevel level, bool boardReadable, bool visible)
    {
        await using var f = new WorkIssueLifecycleTests.Fixture();
        await f.SeedAsync();
        var saved = Assert.Single((await f.Save("Check the spike results", "new-check")).Issues);
        var viewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Org, DisplayName = "Viewer",
            EmployeeType = EmployeeType.Human, ApplicationUserId = Guid.NewGuid(), PermissionLevel = level };
        f.Db.CoreOrganizations.Add(new Organization { Id = f.Org, Name = "Studio" });
        f.Db.CoreOrganizationUsers.Add(viewer);
        if (boardReadable)
            f.Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.OrganizationUser,
                SubjectId = viewer.Id, Action = WorkBoardActions.Read, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id,
                GrantedAt = DateTimeOffset.UtcNow });
        await f.Db.SaveChangesAsync();

        var authorization = new ScopedActionAuthorizationService(f.Db);
        var issues = new WorkIssueService(f.Db, authorization, TimeProvider.System);
        var todos = new PersonalTodoService(f.Db, TimeProvider.System);
        var reader = new OverviewIssueReader(f.Db, todos, new(f.Db, todos, TimeProvider.System, new(f.Db, todos, authorization, issues)),
            new CSweet.Infrastructure.Communications.ExecutiveDecisionService(f.Db, new CSweet.Infrastructure.Core.ChatTurnService(f.Db)),
            new(f.Db, new(f.Db, TimeProvider.System), TimeProvider.System), issues);
        Assert.False(await issues.CanReadSourceAsync(f.Org, viewer.Id, f.Source, default));
        var overview = await reader.ReadAsync(f.Org, new PersonalTodoActor(viewer.Id, null), false, default);
        Assert.Empty(overview.UserActions);
        Assert.Equal(visible, overview.Team.Any(card => card.IssueId == saved.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CurrentHumanOrInstalledAgentAuthorityCanReadAndReconcile(bool human)
    {
        await using var f = new WorkIssueLifecycleTests.Fixture(); await f.SeedAsync();
        if (human) { f.Manager.AgentInstallationId = null; await f.Db.SaveChangesAsync(); }
        await GrantAsync(f, WorkBoardActions.Read, GrantScopeKind.Board, f.Board.Id);
        await GrantAsync(f, WorkItemActions.RevisePlanning, GrantScopeKind.Board, f.Board.Id);
        await GrantAsync(f, ArtifactActions.Read, GrantScopeKind.Artifact, f.Source.DocumentId);
        var service = new WorkIssueService(f.Db, new ScopedActionAuthorizationService(f.Db), TimeProvider.System);
        Assert.Empty((await service.ReadAsync(f.Org, f.Manager.Id, new(f.Board.Id), default)).Issues);
        Assert.Single((await service.ReconcileAsync(f.Org, f.Manager.Id, Request(f), default)).Issues);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("other-board")]
    [InlineData("other-organization")]
    [InlineData("old-installation")]
    [InlineData("not-accountable")]
    [InlineData("inactive")]
    public async Task PermissionResolutionDoesNotBroadenAuthority(string condition)
    {
        await using var f = new WorkIssueLifecycleTests.Fixture(); await f.SeedAsync();
        var grant = await GrantAsync(f, WorkItemActions.RevisePlanning, GrantScopeKind.Board, f.Board.Id);
        await GrantAsync(f, ArtifactActions.Read, GrantScopeKind.Artifact, f.Source.DocumentId);
        switch (condition)
        {
            case "revoked": grant.RevokedAt = DateTimeOffset.UtcNow; break;
            case "expired": grant.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1); break;
            case "other-board": grant.ScopeId = Guid.NewGuid(); break;
            case "other-organization": grant.OrganizationId = Guid.NewGuid(); break;
            case "old-installation": f.Manager.AgentInstallationId = Guid.NewGuid(); break;
            case "not-accountable": f.Board.ManagerOrganizationUserId = f.Specialist.Id; break;
            case "inactive": f.Manager.IsActive = false; break;
        }
        await f.Db.SaveChangesAsync();
        var service = new WorkIssueService(f.Db, new ScopedActionAuthorizationService(f.Db), TimeProvider.System);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReconcileAsync(f.Org, f.Manager.Id, Request(f), default));
        Assert.Empty(await f.Db.WorkIssueCases.ToListAsync());
    }

    [Fact]
    public async Task APreviouslyDeniedReconciliationRecoversAndReplaysWithoutDuplicatingIssues()
    {
        await using var f = new WorkIssueLifecycleTests.Fixture(); await f.SeedAsync();
        var service = new WorkIssueService(f.Db, new ScopedActionAuthorizationService(f.Db), TimeProvider.System);
        var request = Request(f);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReconcileAsync(f.Org, f.Manager.Id, request, default));
        await GrantAsync(f, WorkItemActions.RevisePlanning, GrantScopeKind.Board, f.Board.Id);
        await GrantAsync(f, ArtifactActions.Read, GrantScopeKind.Artifact, f.Source.DocumentId);
        var first = await service.ReconcileAsync(f.Org, f.Manager.Id, request, default);
        var replay = await service.ReconcileAsync(f.Org, f.Manager.Id, request, default);
        Assert.Equal(Assert.Single(first.Issues).Id, Assert.Single(replay.Issues).Id);
        Assert.Single(await f.Db.WorkIssueCases.ToListAsync());
    }

    [Fact]
    public async Task AuthorityChangesWakeTheCurrentManagerAtomicallyWithoutGrantingACommand()
    {
        await using var f = new WorkIssueLifecycleTests.Fixture(); await f.SeedAsync();
        f.Specialist.ReportsToOrganizationUserId = f.Manager.Id; await f.Db.SaveChangesAsync();
        var grant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = f.Specialist.AgentInstallationId!.Value, Action = WorkBoardActions.Read, ScopeKind = GrantScopeKind.Team, ScopeId = Guid.NewGuid() };
        f.Db.ScopedActionGrants.Add(grant); await f.Db.SaveChangesAsync();
        var wake = Assert.Single(await f.Db.AgentPlatformEventOutbox.Where(e => e.EventType == Wire.WorkRecoveryEvents.Changed).ToArrayAsync());
        Assert.Equal(f.Manager.AgentInstallationId, wake.TargetInstallationId);
        await f.Db.SaveChangesAsync();
        Assert.Single(await f.Db.AgentPlatformEventOutbox.Where(e => e.EventType == Wire.WorkRecoveryEvents.Changed).ToArrayAsync());
        grant.RevokedAt = DateTimeOffset.UtcNow; await f.Db.SaveChangesAsync();
        Assert.Equal(2, await f.Db.AgentPlatformEventOutbox.CountAsync(e => e.EventType == Wire.WorkRecoveryEvents.Changed));
        Assert.Empty(await f.Db.CoreWorkTasks.ToArrayAsync()); // wake hints are not execution grants
    }

    private static Wire.ReconcileWorkIssuesRequest Request(WorkIssueLifecycleTests.Fixture f) =>
        new(f.Board.Id, f.Source, [new("future-content", "Own the future content outcome", "Retained evidence", ["content"])], "recover-existing");

    private static async Task<ScopedActionGrant> GrantAsync(WorkIssueLifecycleTests.Fixture f, string action, GrantScopeKind scope, Guid id)
    {
        var grant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = f.Manager.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser,
            SubjectId = f.Manager.AgentInstallationId ?? f.Manager.Id, Action = action, ScopeKind = scope, ScopeId = id,
            GrantedAt = DateTimeOffset.UtcNow };
        f.Db.ScopedActionGrants.Add(grant); await f.Db.SaveChangesAsync(); return grant;
    }
}
