using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task ChoosingLocalAfterBudgetStopWakesOriginalWorkOnOneFreshLease()
    {
        var root = new InMemoryDatabaseRoot(); var name = Guid.NewGuid().ToString();
        await using var db = CreateDb(name, root);
        var now = DateTimeOffset.UtcNow;
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetRevision = 1 };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var install = Installation(now); install.BusinessId = org.Id.ToString();
        var runtime = Runtime(install, now); var session = Session(install, runtime);
        var worker = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, AgentInstallationId = install.Id, EmployeeType = EmployeeType.Agent };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var paid = InferenceBudgetTests.Provider(); var price = InferenceBudgetTests.Price();
        var local = new LlmProviderProfile { Id = Guid.NewGuid(), Name = "Office", IsEnabled = true, SupportsToolCalling = true,
            BaseUrl = "http://office.invalid/v1", DefaultChatModel = "local" };
        db.AddRange(org, project, install, runtime, worker, ceo, paid, price, local, new LeadershipAssignment { Id = Guid.NewGuid(),
            OrganizationId = org.Id, OrganizationUserId = ceo.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = now.AddDays(-1) });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = local.BaseUrl }).Build();
        await db.SaveChangesAsync();
        var protection = new EphemeralDataProtectionProvider();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var eventId = Guid.NewGuid();
        var item = await inbox.EnqueueAsync(install.BusinessId, install.Id, CSweet.Domain.Setup.AgentWorkKind.Event, "work.ready", Json("{}"),
            "fallback-resume", now.AddMinutes(10), maximumAttempts: 1, sourceId: eventId.ToString());
        var first = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var platform = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, async (_, ct) =>
        {
            await using var send = CreateDb(name, root);
            var receipt = InferenceBudgetTests.Log(org.Id, project.Id, paid.Id);
            receipt.EmployeeId = worker.Id; receipt.AgentInstallationId = install.Id; receipt.AgentWorkItemId = first.WorkId;
            receipt.AgentWorkAttemptId = await send.AgentWorkAttempts.Where(x => x.AgentWorkItemId == first.WorkId &&
                x.Attempt == first.Attempt).Select(x => x.Id).SingleAsync(ct);
            send.Add(receipt); await send.SaveChangesAsync(ct);
            using var context = new BudgetFallbackAttempt(FallbackModelRequirements.Tools).Enter(receipt.Id);
            await new InferenceBudgetService(send, config).ReserveAsync(receipt.Id, paid, paid.DefaultChatModel, new(1, price.Id, now.AddDays(1)), ct);
            throw new InvalidOperationException("An unfunded paid request was admitted.");
        });
        var host = new AgentTestHost(new BudgetWorker(paid.Id), platform, businessId: install.BusinessId, installationId: install.Id.ToString());
        await Assert.ThrowsAsync<InferenceBudgetException>(() => host.DeliverEventAsync(first.Name, first.Payload, eventId));
        await using var restarted = CreateDb(name, root);
        var nextInbox = new AgentWorkInbox(restarted, protection, TimeProvider.System);
        Assert.Null(await nextInbox.ClaimAsync(session, default));
        var finance = new InferenceBudgetService(restarted, config);
        await finance.SaveFallbackAsync(org.Id, ceo.Id, new(worker.Id, "Local", local.Id, false, 0), default);
        await finance.SaveFallbackAsync(org.Id, ceo.Id, new(worker.Id, "Local", local.Id, true, 1), default);
        var resume = Assert.IsType<ClaimedAgentWork>(await nextInbox.ClaimAsync(session, default));
        Assert.Equal(item.Id, resume.WorkId);
        Assert.Equal(first.Attempt + 1, resume.Attempt);
        Assert.Single(await restarted.AgentPlatformEventOutbox.Where(x => x.EventType == "finance.inference-budget.changed").ToListAsync());
        Assert.Empty(await restarted.InferenceSpends.ToListAsync());
    }
}
