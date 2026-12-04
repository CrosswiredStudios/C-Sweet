using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace CSweet.UnitTests;

public sealed partial class InferenceBudgetTests
{
    [InferenceBudgetPostgresFact]
    public async Task EmployeeMonthlyLastDollarAdmitsOneAcrossOffices()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_BUDGET_TEST_POSTGRES"));
        Assert.True(connection.Host is "127.0.0.1" or "localhost");
        connection.Database = "csweet_budget_test_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new CSweetDbContext(options);
        try
        {
            await db.Database.EnsureCreatedAsync();
            var org = new Organization { Id = Guid.NewGuid(), Name = "Business", InferenceBudgetUsd = 100, InferenceBudgetMonthly = true };
            var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, Name = "Project", InferenceBudgetUsd = 40 };
            var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Worker",
                InferenceBudgetUsd = 10, InferenceBudgetMonthly = true };
            var officer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Finance" };
            var profile = Provider(); var price = Price(); var now = DateTimeOffset.UtcNow;
            db.AddRange(org, project, employee, officer, profile, price, new LeadershipAssignment { Id = Guid.NewGuid(),
                OrganizationId = org.Id, OrganizationUserId = officer.Id, PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer, StartsAt = now.AddMinutes(-1) });
            var logs = Enumerable.Range(0, 6).Select(_ => Log(org.Id, project.Id, profile.Id)).ToArray();
            foreach (var log in logs) log.EmployeeId = employee.Id;
            db.AddRange(logs);
            db.Add(new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeId = employee.Id, ProjectId = project.Id, RunLogId = logs[0].Id,
                Attempt = 1, PriceVersionId = price.Id, MaximumUsd = 7, SettledUsd = 7, ReservedAt = now });
            // A previous period's unresolved charge remains in the lifetime project.
            db.Add(new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeId = employee.Id, ProjectId = project.Id, RunLogId = logs[1].Id,
                Attempt = 1, PriceVersionId = price.Id, MaximumUsd = 5, ReservedAt = now.AddMonths(-1) });
            await db.SaveChangesAsync();
            using var wire = new Wire();
            await SendAsync(db, logs[2], profile, Guid.Empty, wire);
            await SendAsync(db, logs[3], profile, Guid.Empty, wire);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = logs.Skip(4).Select(async log =>
            {
                await using var other = new CSweetDbContext(options);
                var receipt = await other.AgentRunLogs.SingleAsync(x => x.Id == log.Id);
                await gate.Task;
                try { await SendAsync(other, receipt, profile, Guid.Empty, wire); return true; }
                catch (InferenceBudgetException) { return false; }
            }).ToArray();
            gate.SetResult();
            Assert.Single((await Task.WhenAll(calls)).Where(x => x));
            Assert.Equal(3, wire.Calls);
            var report = await new InferenceBudgetService(db).ReadAsync(org.Id, officer.Id, default);
            Assert.Equal(3, report.Scopes.Single(x => x.EmployeeId == employee.Id).HeldUsd);
            Assert.Equal(8, report.Scopes.Single(x => x.ProjectId == project.Id).HeldUsd);
            Assert.Single(await db.UserNotifications.Where(x => x.DeduplicationKey!.StartsWith("threshold:")).ToListAsync());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonthOpeningOnlyWakesWorkThatItsLifetimeProjectCanFund(bool exhaustedProject)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = DateTimeOffset.UtcNow;
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetUsd = 1, InferenceBudgetMonthly = true };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, InferenceBudgetUsd = exhaustedProject ? 1 : 2 };
        var job = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = org.Id.ToString(), Status = AgentWorkStatus.WaitingForBudget,
            BudgetWaitProjectId = project.Id, BudgetWaitMaximumUsd = 1, BudgetWaitStartedAt = now.AddMonths(-1), DeadlineAt = now, BudgetInterruptionCount = 1 };
        var old = new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id, ProjectId = project.Id, MaximumUsd = 1, ReservedAt = now.AddMonths(-1) };
        db.AddRange(org, project, job, old); await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        await finance.RecoverMonthAsync(now, default);
        await finance.RecoverMonthAsync(now, default);
        db.ChangeTracker.Clear();
        Assert.Equal(exhaustedProject ? AgentWorkStatus.WaitingForBudget : AgentWorkStatus.Pending, (await db.AgentWorkItems.SingleAsync()).Status);
        Assert.Equal(exhaustedProject ? 0 : 1, await db.AgentPlatformEventOutbox.CountAsync());
        Assert.Null((await db.InferenceSpends.SingleAsync()).SettledUsd);
    }

    [Theory]
    [InlineData("incompatible")]
    [InlineData("disabled")]
    [InlineData("unpriced")]
    [InlineData("uncertain")]
    [InlineData("override")]
    [InlineData("benchmark")]
    public async Task FallbackRequiresAnEligibleLocalRouteAndAnUnsentPaidAttempt(string scenario)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetRevision = 1 };
        var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, AgentInstallationId = Guid.NewGuid() };
        var paid = Provider(); var rate = Price();
        var local = new LlmProviderProfile { Id = Guid.NewGuid(), IsEnabled = scenario != "disabled", Name = "Office",
            ProviderType = LlmProviderType.Ollama, BaseUrl = "http://office.invalid/v1", DefaultChatModel = "office" };
        var receipt = Log(org.Id, null, paid.Id);
        receipt.EmployeeId = employee.Id; receipt.AgentInstallationId = employee.AgentInstallationId;
        if (scenario == "benchmark") receipt.BenchmarkTrialId = Guid.NewGuid();
        if (scenario == "unpriced") rate.TariffJson = null;
        if (scenario == "uncertain") db.Add(new InferenceSpend { Id = Guid.NewGuid(), RunLogId = receipt.Id, OrganizationId = org.Id,
            MaximumUsd = 1, Attempt = 1, PriceVersionId = rate.Id, ReservedAt = DateTimeOffset.UtcNow });
        var rule = new InferenceFallbackPreference { Id = Guid.NewGuid(), OrganizationId = org.Id, Revision = 1, Mode = "Local",
            ProviderId = local.Id, ProviderFingerprint = InferenceBudgetService.LocalRouteIdentity(local) };
        db.AddRange(org, employee, local, paid, rate, receipt, rule);
        if (scenario == "override") db.Add(new InferenceFallbackPreference { Id = Guid.NewGuid(), OrganizationId = org.Id,
            EmployeeId = employee.Id, Revision = 1, Mode = "Ask" });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = local.BaseUrl }).Build();
        var attempt = new BudgetFallbackAttempt(scenario == "incompatible" ? FallbackModelRequirements.Tools : FallbackModelRequirements.Text);
        using var request = attempt.Enter(receipt.Id);
        await Assert.ThrowsAsync<InferenceBudgetException>(() => new InferenceBudgetService(db, config).ReserveAsync(receipt.Id,
            paid, Model, new(1, rate.Id, DateTimeOffset.UtcNow.AddDays(1)), default));
        Assert.Null(attempt.Route);
        Assert.Equal(scenario == "uncertain" ? 1 : 0, await db.InferenceSpends.CountAsync());
    }

    [Theory]
    [InlineData("trusted")]
    [InlineData("quoted")]
    [InlineData("group")]
    [InlineData("wrong-officer")]
    [InlineData("out-of-order")]
    public async Task RememberedPreferenceRequiresTheOriginalPrivateCEODirection(string scenario)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid() };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeType = EmployeeType.Human };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeType = EmployeeType.Agent };
        var now = DateTimeOffset.UtcNow;
        var chat = new Conversation { Id = Guid.NewGuid(), OrganizationId = org.Id, Kind = ConversationKind.DirectHumanAgent };
        foreach (var member in new[] { ceo.Id, cfo.Id }) chat.Participants.Add(new() { Id = Guid.NewGuid(), OrganizationUserId = member });
        if (scenario == "group") chat.Participants.Add(new() { Id = Guid.NewGuid(), OrganizationUserId = Guid.NewGuid() });
        var message = new ConversationMessage { Id = Guid.NewGuid(), ConversationId = chat.Id, SenderOrganizationUserId = ceo.Id,
            Role = ConversationRole.User, CreatedAt = now.AddMinutes(-1), Content = (scenario == "quoted" ? "Example: " : "") +
                "Use a local model when the budget runs out and only notify me if work stops" };
        var turn = new ChatTurn { Id = Guid.NewGuid(), OrganizationId = org.Id, Conversation = chat, TargetAgentOrganizationUserId = cfo.Id,
            UserMessage = message, Status = ChatTurnStatus.Running };
        db.AddRange(org, ceo, cfo, turn, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id, OrganizationUserId = ceo.Id,
            PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = now.AddDays(-1) }, new LeadershipAssignment { Id = Guid.NewGuid(),
            OrganizationId = org.Id, OrganizationUserId = cfo.Id, PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer, StartsAt = now.AddDays(-1) });
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        Task<Guid> Remember() => finance.RememberExecutiveTurnAsync(org.Id, scenario == "wrong-officer" ? ceo.Id : cfo.Id, turn.Id, default);
        if (scenario == "quoted") await Assert.ThrowsAsync<ArgumentException>(Remember);
        else if (scenario is "group" or "wrong-officer") await Assert.ThrowsAsync<UnauthorizedAccessException>(Remember);
        else if (scenario == "out-of-order")
        {
            await finance.SaveFallbackAsync(org.Id, ceo.Id, new(null, "Ask", null, false, 0), default);
            await Assert.ThrowsAsync<InvalidOperationException>(Remember);
        }
        else
        {
            Assert.Equal(turn.Id, await Remember());
            Assert.Equal(turn.Id, await Remember());
            var saved = await db.InferenceFallbackPreferences.SingleAsync();
            Assert.False(saved.NotifyOnSwitch); Assert.Equal(ceo.Id, saved.ApprovedBy); Assert.Equal("Cfo", saved.Mode);
        }
    }

    [Fact]
    public async Task PreferenceNeedsCurrentCEOAndOwnedProviderAndCannotOverwriteANewerRevision()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid() };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var paid = Provider();
        db.AddRange(org, ceo, paid, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id, OrganizationUserId = ceo.Id,
            StartsAt = DateTimeOffset.UtcNow.AddMinutes(-1), PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = paid.BaseUrl }).Build();
        var finance = new InferenceBudgetService(db, config);
        await Assert.ThrowsAsync<ArgumentException>(() => finance.SaveFallbackAsync(org.Id, ceo.Id, new(null, "Local", paid.Id, false, 0), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.SaveFallbackAsync(org.Id, Guid.NewGuid(), new(null, "Cfo", null, false, 0), default));
        await finance.SaveFallbackAsync(org.Id, ceo.Id, new(null, "Cfo", null, false, 0), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.SaveFallbackAsync(org.Id, ceo.Id, new(null, "Ask", null, false, 0), default));
        var prefs = await finance.FallbackSettingsAsync(org.Id, ceo.Id, default);
        Assert.Empty(prefs.LocalProviders);
        Assert.Equal("Cfo", Assert.Single(prefs.Rules).Mode);
    }
}
