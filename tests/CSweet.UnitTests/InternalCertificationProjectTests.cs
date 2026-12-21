using System.Reflection;
using System.Security.Claims;
using CSweet.Api.Core;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class InternalCertificationProjectTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HumanPortfolioAndDeepLinkExcludeFixturesButPreserveCertificationEvidence(bool includePortfolio)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid(); var appUser = Guid.NewGuid(); var owner = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new() { Id = owner, OrganizationId = org, ApplicationUserId = appUser,
            IsActive = true, EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner });
        var game = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Game", Status = WorkstreamStatus.Active };
        var fixture = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Toolchain certification",
            ProfileKey = WorkstreamPurpose.ToolchainCertificationProfile, Status = WorkstreamStatus.Active,
            AccountableManagerOrganizationUserId = owner };
        db.Workstreams.AddRange(game, fixture); await db.SaveChangesAsync();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, appUser.ToString()) }, "test")) };
        var portfolioMethod = typeof(WorkstreamInspectionEndpoints).GetMethod("InspectPortfolioAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var result = await (Task<IResult>)portfolioMethod.Invoke(null, [org, http, db, CancellationToken.None, includePortfolio, null])!;
        var portfolio = Assert.IsType<Ok<ProjectPortfolioResponse>>(result).Value!;
        Assert.Equal(1, portfolio.Total);
        Assert.Equal(game.Id, Assert.Single(portfolio.Projects).Id);
        Assert.Equal(includePortfolio, portfolio.Projects[0].CanChangeIcon);
        db.Workstreams.Add(new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Other project", Status = WorkstreamStatus.Active });
        await db.SaveChangesAsync();
        async Task<ProjectPortfolioResponse> Overview(Guid id) => Assert.IsType<Ok<ProjectPortfolioResponse>>(
            await (Task<IResult>)portfolioMethod.Invoke(null, [org, http, db, CancellationToken.None, includePortfolio, id])!).Value!;
        var selected = await Overview(game.Id);
        Assert.Equal(1, selected.Total);
        Assert.Equal(game.Id, Assert.Single(selected.Projects).Id);
        Assert.Empty((await Overview(fixture.Id)).Projects);
        var detailMethod = typeof(WorkstreamInspectionEndpoints).GetMethod("InspectAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.IsType<NotFound>(await (Task<IResult>)detailMethod.Invoke(null,
            new object[] { org, fixture.Id, http, db, CancellationToken.None })!);
        Assert.Equal(fixture.Id, (await db.Workstreams.SingleAsync(x => x.ProfileKey == WorkstreamPurpose.ToolchainCertificationProfile)).Id);
    }
}
