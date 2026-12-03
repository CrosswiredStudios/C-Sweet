using System.Net;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CSweet.UnitTests;

public sealed partial class InferenceBudgetTests
{
    [InferenceBudgetPostgresFact]
    public async Task LateSupplierReceiptReleasesEightyCentsOnceAcrossRestartAndConcurrentReplay()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_BUDGET_TEST_POSTGRES"));
        Assert.True(settings.Host is "127.0.0.1" or "localhost");
        settings.Database = "csweet_charge_test_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(settings.ConnectionString).Options;
        await using var db = new CSweetDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            await VerifyLateReceiptAsync(db, options);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [Fact]
    public async Task LateSupplierReceiptReleasesOnlyTheOriginalReservation()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        await VerifyLateReceiptAsync(db, options);
    }

    private static async Task VerifyLateReceiptAsync(CSweetDbContext db, DbContextOptions<CSweetDbContext> options)
    {
        var business = new Organization { Id = Guid.NewGuid(), Name = "Studio", InferenceBudgetUsd = 1 };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = business.Id, Name = "Atlas", InferenceBudgetUsd = 1 };
        var provider = Provider(); var price = Price(); var call = Log(business.Id, project.Id, provider.Id);
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = business.Id };
        var source = new AgentPackageSource { Id = Guid.NewGuid() };
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), PackageSourceId = source.Id };
        var agent = new AgentInstallation { Id = Guid.NewGuid(), PackageVersionId = package.Id, BusinessId = business.Id.ToString() };
        db.AddRange(business, project, provider, price, call, source, package, agent, ceo,
            new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = business.Id, OrganizationUserId = ceo.Id,
                PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        using var failed = new Wire { Rejection = HttpStatusCode.BadRequest };
        await Assert.ThrowsAnyAsync<System.ClientModel.ClientResultException>(() => SendAsync(db, call, provider, price.Id, failed));
        Assert.Equal(1, failed.Calls);
        var hold = await db.InferenceSpends.AsNoTracking().SingleAsync();
        Assert.Null(hold.SettledUsd); Assert.Equal(1m, hold.MaximumUsd);
        call.Status = "Failed"; call.CompletedAt = DateTimeOffset.UtcNow;
        var now = DateTimeOffset.UtcNow;
        var waiting = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = business.Id.ToString(), AgentInstallationId = agent.Id,
            Status = AgentWorkStatus.WaitingForBudget, BudgetWaitMaximumUsd = .8m, BudgetWaitProjectId = project.Id,
            BudgetWaitStartedAt = now.AddHours(-2), DeadlineAt = now.AddHours(-1) };
        var laterRate = Price(); laterRate.ObservedAt = now; laterRate.TariffJson = Tariff.Replace("2", "4");
        var next = Log(business.Id, project.Id, provider.Id);
        db.AddRange(waiting, laterRate, next); await db.SaveChangesAsync();
        using var nextWire = new Wire();
        await Assert.ThrowsAsync<InferenceBudgetException>(() => SendAsync(db, next, provider, laterRate.Id, nextWire, .8m));
        Assert.Equal(0, nextWire.Calls);
        var evidence = new SupplierUsageReceipt("supplier-final-87", Model, 100_000, 50_000);
        var finance = new InferenceBudgetService(db);
        var open = Assert.Single((await finance.HoldsAsync(business.Id, ceo.Id, project.Id, null, false, 0, default)).Items);
        Assert.Equal(hold.Id, open.Id); Assert.Equal("Atlas", open.Project); Assert.True(open.CanReview);
        Assert.Null(await finance.RecheckHoldAsync(business.Id, ceo.Id, hold.Id, default));
        async Task<decimal?> Deliver()
        {
            await using var restarted = new CSweetDbContext(options);
            return await new InferenceBudgetService(restarted).AcceptSupplierReceiptAsync(business.Id, provider.Id, hold.Id, evidence, default);
        }
        Assert.All(await Task.WhenAll(Deliver(), Deliver(), Deliver()), x => Assert.Equal(.20m, x));
        await using var audit = new CSweetDbContext(options);
        var final = await audit.InferenceSpends.AsNoTracking().SingleAsync();
        Assert.Equal(.20m, final.SettledUsd); Assert.Equal(100_000, final.SettlementInputTokens);
        Assert.Equal(50_000, final.SettlementOutputTokens); Assert.Equal(price.Id, final.PriceVersionId);
        Assert.Equal("Supplier receipt", final.SettlementSource); Assert.NotNull(final.SettledAt);
        Assert.Single(await audit.InferenceSupplierReceipts.ToListAsync());
        var resumed = await audit.AgentWorkItems.AsNoTracking().SingleAsync();
        Assert.Equal(AgentWorkStatus.Pending, resumed.Status); Assert.True(resumed.DeadlineAt > now);
        Assert.Single(await audit.AgentPlatformEventOutbox.Where(x => x.EventType == "finance.inference-budget.changed").ToListAsync());
        var briefing = await finance.BriefingAsync(business.Id, ceo.Id, null, default);
        Assert.Equal(0, briefing.Charges!.OpenCount); Assert.Equal(.8m, briefing.Charges.RecentlyReleasedUsd);
        Assert.Equal(1, briefing.Charges.RecentlySettled);
        Assert.Equal(hold.Id, Assert.Single((await finance.HoldsAsync(business.Id, ceo.Id, null, null, true, 0, default, true)).Items).Id);
        Assert.Equal(1, failed.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.AcceptSupplierReceiptAsync(business.Id, provider.Id, hold.Id, evidence with { InputTokens = 1 }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => finance.AcceptSupplierReceiptAsync(business.Id, Guid.NewGuid(), hold.Id, evidence, default));
        await Assert.ThrowsAsync<ArgumentException>(() => finance.AcceptSupplierReceiptAsync(Guid.NewGuid(), provider.Id, hold.Id, evidence, default));
        Assert.Equal("Ready", await SendAsync(db, next, provider, laterRate.Id, nextWire, .8m));
        Assert.Equal(1, nextWire.Calls);
    }

    [Fact]
    public async Task EarlierRetryKeepsItsHoldAcrossMonthEndUntilItsOwnReceiptArrives()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetUsd = 2, InferenceBudgetMonthly = true };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var profile = Provider(); var price = Price(); var call = Log(org.Id, null, profile.Id);
        db.AddRange(org, ceo, profile, price, call, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id,
            OrganizationUserId = ceo.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        using var wire = new Wire { RetryFirst = true };
        Assert.Equal("Ready", await SendAsync(db, call, profile, price.Id, wire));
        var attempts = await db.InferenceSpends.OrderBy(x => x.Attempt).ToListAsync();
        Assert.Equal(2, attempts.Count);
        var earlier = attempts[0]; var final = attempts[1];
        Assert.Null(earlier.SettledUsd); Assert.Equal(.00014m, final.SettledUsd);
        // Simulate a previous period retained by a pre-upgrade ledger.
        earlier.ReservedAt = DateTimeOffset.UtcNow.AddMonths(-1);
        final.SettlementInputTokens = final.SettlementOutputTokens = null;
        final.SettlementSource = null; final.SettledAt = null;
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        Assert.Empty((await finance.HoldsAsync(org.Id, ceo.Id, null, null, false, 0, default)).Items);
        var open = Assert.Single((await finance.HoldsAsync(org.Id, ceo.Id, null, null, false, 0, default, true)).Items);
        Assert.Equal(earlier.Id, open.Id); Assert.Contains("earlier attempt", open.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(open.InputTokens);
        var oldSettlement = Assert.Single((await finance.HoldsAsync(org.Id, ceo.Id, null, null, true, 0, default)).Items);
        Assert.Equal(100L, oldSettlement.InputTokens); Assert.Equal(20L, oldSettlement.OutputTokens);
        Assert.Equal(1m, open.Price!.InputUsdPerMillion);
        Assert.Null(await finance.RecheckHoldAsync(org.Id, ceo.Id, earlier.Id, default));
        var receipt = new SupplierUsageReceipt("billing-record-for-first-send", Model, 100000, 50000);
        Assert.Equal(.2m, await finance.AcceptSupplierReceiptAsync(org.Id, profile.Id, earlier.Id, receipt, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.AcceptSupplierReceiptAsync(org.Id, profile.Id, final.Id, receipt, default));
        Assert.Equal(.00014m, await finance.RecheckHoldAsync(org.Id, ceo.Id, final.Id, default));
        Assert.Equal(2, wire.Calls);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("decline")]
    [InlineData("supplier")]
    [InlineData("dispute")]
    [InlineData("unverified")]
    public async Task CorrectionsRequireIndependentReviewAndCurrentEvidence(string scenario)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetUsd = 2 };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, ApplicationUserId = Guid.NewGuid() };
        var provider = Provider(); var price = Price(); var call = Log(org.Id, null, provider.Id);
        var hold = new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id, RunLogId = call.Id, Attempt = 1, MaximumUsd = 1,
            PriceVersionId = price.Id, ContractMatchesTariff = scenario != "unverified", ReservedAt = call.StartedAt };
        db.AddRange(org, ceo, cfo, provider, price, call, hold, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id,
            OrganizationUserId = ceo.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        await finance.AppointCfoAsync(org.Id, ceo.Id, cfo.Id, default);
        var terms = new ProposeChargeCorrection(Guid.NewGuid(), .2m, "Supplier invoice 87");
        Task<ChargeCorrectionView> Propose(Guid actor) => finance.ProposeCorrectionAsync(org.Id, actor, hold.Id, terms, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Propose(cfo.Id));
        call.Status = "Failed"; call.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Propose(ceo.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.HoldsAsync(Guid.NewGuid(), cfo.Id, null, null, false, 0, default));
        var proposal = await Propose(cfo.Id);
        Assert.Equal(proposal, await Propose(cfo.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.DecideCorrectionAsync(org.Id, cfo.Id, proposal.Id, true, default));
        var receipt = new SupplierUsageReceipt("invoice/final", Model, 0, 0);
        if (scenario is "supplier" or "unverified")
        {
            Assert.Equal(scenario == "supplier" ? 0m : (decimal?)null, await finance.AcceptSupplierReceiptAsync(org.Id, provider.Id, hold.Id, receipt, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => finance.DecideCorrectionAsync(org.Id, ceo.Id, proposal.Id, true, default));
            Assert.Equal("Cancelled", Assert.Single(await finance.CorrectionHistoryAsync(org.Id, ceo.Id, hold.Id, default)).Status);
            return;
        }
        var approved = scenario != "decline";
        var decision = await finance.DecideCorrectionAsync(org.Id, ceo.Id, proposal.Id, approved, default);
        Assert.Equal(decision, await finance.DecideCorrectionAsync(org.Id, ceo.Id, proposal.Id, approved, default));
        Assert.Equal(ceo.Id, decision.DecidedBy); Assert.Equal(cfo.Id, decision.ProposedBy);
        Assert.Equal(approved ? .2m : (decimal?)null, (await db.InferenceSpends.AsNoTracking().SingleAsync()).SettledUsd);
        if (scenario == "dispute")
        {
            Assert.Equal(.2m, await finance.AcceptSupplierReceiptAsync(org.Id, provider.Id, hold.Id, receipt, default));
            var disputed = Assert.Single((await finance.HoldsAsync(org.Id, ceo.Id, null, null, false, 0, default)).Items);
            Assert.Equal(0m, disputed.SupplierExactUsd); Assert.True(disputed.CanReview);
            var revised = await finance.ProposeCorrectionAsync(org.Id, cfo.Id, hold.Id, terms with { RequestId = Guid.NewGuid(), ChargeUsd = 0m }, default);
            await finance.DecideCorrectionAsync(org.Id, ceo.Id, revised.Id, true, default);
            Assert.Equal(2, (await finance.CorrectionHistoryAsync(org.Id, ceo.Id, hold.Id, default)).Count);
            Assert.Empty((await finance.HoldsAsync(org.Id, ceo.Id, null, null, false, 0, default)).Items);
        }
    }
}
