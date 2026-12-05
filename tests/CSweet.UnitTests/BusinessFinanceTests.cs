using CSweet.Agent.SDK;
using CSweet.Application.Infrastructure;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.UnitTests;

public sealed class BusinessFinanceTests
{
    private static CSweetDbContext Store() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static OrganizationUser Owner(CSweetDbContext db, Guid org)
    {
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = Guid.NewGuid() };
        db.AddRange(new Organization { Id = org }, owner, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org,
            OrganizationUserId = owner.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow.AddDays(-1) });
        return owner;
    }

    [Fact]
    public async Task OneAccountSharesExposureAcrossAgentsButNotBusinessesOrOtherProviders()
    {
        await using var db = Store();
        var org = Guid.NewGuid(); var owner = Owner(db, org);
        var another = Guid.NewGuid(); Owner(db, another);
        var a = InferenceBudgetTests.Provider(); var b = InferenceBudgetTests.Provider();
        var price = InferenceBudgetTests.Price();
        var daniel = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Agent, DisplayName = "Daniel" };
        var maya = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Agent, DisplayName = "Maya" };
        db.AddRange(a, b, price, daniel, maya);
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        await finance.SetFinanceScopeAsync(org, owner.Id, new("Provider", a.Id, 1, 0), default);
        await finance.SetFinanceScopeAsync(org, owner.Id, new("Agent", daniel.Id, 2, 0), default);
        async Task Send(Guid organization, Guid? employee, CSweet.Domain.Setup.LlmProviderProfile provider, bool allowed)
        {
            var log = InferenceBudgetTests.Log(organization, null, provider.Id);
            log.EmployeeId = employee;
            db.Add(log); await db.SaveChangesAsync();
            using var wire = new InferenceBudgetTests.Wire();
            if (allowed) await InferenceBudgetTests.SendAsync(db, log, provider, price.Id, wire);
            else await Assert.ThrowsAsync<InferenceBudgetException>(() => InferenceBudgetTests.SendAsync(db, log, provider, price.Id, wire));
            Assert.Equal(allowed ? 1 : 0, wire.Calls);
        }
        await Send(org, daniel.Id, a, true);
        await Send(org, maya.Id, a, false);
        await Send(org, daniel.Id, b, true);
        await Send(another, null, a, true);
        var view = await finance.BusinessFinanceAsync(org, owner.Id, default);
        Assert.Equal(2, view.Spending.Count);
        Assert.All(view.Spending, row => Assert.Equal(daniel.Id, row.AgentId));
        Assert.Equal(.00028m, view.Spending.Sum(x => x.Spent));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.BusinessFinanceAsync(org, maya.Id, default));
    }

    [Fact]
    public async Task PurchaseAllowanceReservesOnceAndCountsOnlyReconciledChargesAsSpend()
    {
        await using var db = Store();
        var org = Guid.NewGuid(); var owner = Owner(db, org); var installation = Guid.NewGuid();
        db.Add(new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Agent, AgentInstallationId = installation, DisplayName = "Buyer" });
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        async Task<ActionProposal> Propose(string key, decimal? verified)
        {
            var request = new InfrastructureChangeProposalRequest(Guid.NewGuid(), null, null, "Domain checkout", [],
                new(true, 20, 20, "USD", false, null, "WithinBudget"), "", DateTimeOffset.UtcNow.AddMinutes(20), key);
            var envelope = new InfrastructureChangeEnvelope("", "infrastructure.change", "", key, null, null, true, request, []);
            return await finance.SavePurchaseProposalAsync(new() { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation,
                IdempotencyKey = key, Summary = request.Summary, Status = ProposalStatus.Pending, PayloadJson = JsonSerializer.Serialize(envelope) }, envelope, verified, default);
        }
        Assert.Equal(ProposalStatus.Pending, (await Propose("default",20)).Status);
        db.Add(new Budget { Id = Guid.NewGuid(), OrganizationId = org, MonthlyPurchaseAllowance = true, LimitAmount = 30 });
        await db.SaveChangesAsync();
        Assert.Equal(ProposalStatus.Pending, (await Propose("unverified",null)).Status);
        var first = await Propose("first",20);
        Assert.Equal(ProposalStatus.Approved, first.Status);
        Assert.Equal(first.Id, (await Propose("first",20)).Id);
        Assert.Equal(ProposalStatus.Pending, (await Propose("over",20)).Status);
        var before = await finance.BusinessFinanceAsync(org, owner.Id, default);
        Assert.Equal(10m, before.PurchaseAvailable);
        Assert.Equal(0m, Assert.Single(before.Spending).Spent);
        Assert.Equal(20m, Assert.Single(before.Spending).Reserved);
        await finance.ReconcilePurchaseAsync(org, owner.Id, first.Id, new(15,"supplier receipt"), default);
        await finance.ReconcilePurchaseAsync(org, owner.Id, first.Id, new(15,"supplier receipt"), default);
        var after = await finance.BusinessFinanceAsync(org, owner.Id, default);
        Assert.Equal(15m, after.PurchaseAvailable);
        Assert.Equal("Buyer", Assert.Single(after.Spending).Agent);
        Assert.Equal(15m, after.Spending.Single().Spent);
        Assert.Empty(after.OpenPurchases);
    }
}
