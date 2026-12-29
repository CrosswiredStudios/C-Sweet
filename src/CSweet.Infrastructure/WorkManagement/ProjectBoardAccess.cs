using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class ProjectBoardAccess
{
    public static async Task<Func<Guid, string, bool>> ReadBoardPermissionsAsync(
        CSweetDbContext db, OrganizationUser actor, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x => x.OrganizationId == actor.OrganizationId &&
            x.SubjectKind == GrantSubjectKind.OrganizationUser && x.SubjectId == actor.Id && x.RevokedAt == null &&
            (x.ExpiresAt == null || x.ExpiresAt > now) &&
            (x.ScopeKind == GrantScopeKind.Organization || x.ScopeKind == GrantScopeKind.Board))
            .Select(x => new { x.Action, x.ScopeKind, x.ScopeId }).ToListAsync(token);
        return (board, action) => grants.Any(g => g.Action == action &&
            (g.ScopeKind == GrantScopeKind.Organization || g.ScopeId == board));
    }
}
