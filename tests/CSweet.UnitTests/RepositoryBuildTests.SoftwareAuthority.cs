using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class RepositoryBuildTests
{
    [Fact]
    public void OwnerReviewFilterRunsInPostgresBeforePaging()
    {
        using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_script_only").Options);
        var authority = new SoftwareReviewAuthority(new(1, installation, true, false, false, now.AddDays(2)),
            [new(installation, "Reviewer")], now);
        var pending = db.Set<ProjectSoftware>().Where(x => x.OrganizationId == org &&
            x.WorkstreamId == project && x.State == "Pending");
        var sql = authority.Resolve(pending).Where(x => x.Reviewer == null).Select(x => x.Request)
            .OrderBy(x => x.Id).Take(10).Select(x => x.Id).ToQueryString();
        Assert.Contains("PolicyRevision", sql);
        Assert.Contains("UpdatedAt", sql);
        Assert.Contains("LIMIT", sql);
    }

    private sealed class Reviewer : CSweetAgentBase
    {
        public override string AgentId => "test.independent-reviewer";
        public override string Version => "1.0.0";
        public override Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken ct) =>
            context.Platform.Pipelines.ReviewSoftwareAsync(message, context, new(Guid.NewGuid(), "scripted"), ct);
    }

    private sealed class ReviewClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Approved")]
    [InlineData("Refer")]
    [InlineData("Revoked")]
    [InlineData("Timeout")]
    public async Task IndependentReviewerRespectsOwnerScopeAcrossRestart(string scenario)
    {
        GenericResourceEvent wake;
        await using (var db = new CSweetDbContext(options))
        {
            var reviews = await ArrangeAsync(db);
            var stream = await db.Workstreams.AsTracking().SingleAsync();
            stream.Status = WorkstreamStatus.Active;
            stream.AccountableManagerOrganizationUserId = owner;
            var team = Guid.NewGuid();
            db.AddRange(new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team,
                    OrganizationUserId = agent, ExclusiveAgentEmployeeId = agent, JoinedAt = now },
                new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                    TeamId = team, StartsAt = now });
            await db.SaveChangesAsync();

            await reviews.SetPolicyAsync(owner, new(0, installation, true, false, false, now.AddDays(2)), default);
            await reviews.RequireAsync(requester, Guid.NewGuid(), [Tool, Library], default);
            await db.SaveChangesAsync();
            var notification = await db.AgentPlatformEventOutbox.SingleAsync(x =>
                x.TargetInstallationId == installation && x.IdempotencyKey.StartsWith("software:"));
            Assert.Equal(ProjectPipelineCapabilities.Changed, notification.EventType);
            wake = WorkDeliveryService.Decode<GenericResourceEvent>(notification.DataJson);
            var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default, now));
            Assert.Equal(Library, Assert.Single(card.SoftwareReview!.Requests).Item);
            if (scenario == "Revoked")
                await reviews.SetPolicyAsync(owner, new(1, null, false, false, false, null), default);
        }

        var clock = new ReviewClock(scenario == "Timeout" ? now.AddHours(24) : now);
        var judgments = 0;
        for (var i = 0; i < 2; i++)
        {
            var reviewer = new Reviewer();
            var session = new AgentSession("session", reviewer.AgentId, installation.ToString(), org.ToString(),
                Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), new(new HashSet<string>(),
                    new HashSet<string> { ProjectPipelineCapabilities.Changed },
                    new HashSet<string> { ProjectPipelineCapabilities.Software }, 1));
            var runtime = new AgentTestRuntime()
                .RegisterCapability<SoftwareRequest, SoftwarePage>(ProjectPipelineCapabilities.Software, async (input, ct) =>
                {
                    Assert.Equal(wake.AggregateId, input.ItemId);
                    await using var db = new CSweetDbContext(options);
                    var broker = new DeliveryEvidenceCapabilityHandler(db, clock);
                    var call = new RequestCapability { RequestId = Guid.NewGuid().ToString(),
                        Capability = ProjectPipelineCapabilities.Software,
                        Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input, JsonSerializerOptions.Web)) };
                    await foreach (var result in broker.HandleAsync(session, call, ct))
                    {
                        Assert.True(result.Succeeded, result.ToString());
                        return JsonSerializer.Deserialize<SoftwarePage>(result.Payload.Span, JsonSerializerOptions.Web)!;
                    }
                    throw new InvalidOperationException("Missing software review response.");
                })
                .RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (_, _) =>
                {
                    judgments++;
                    return Task.FromResult<object>(new { text = scenario + "\nReviewed for this project." });
                });
            var host = new CSweet.Agent.Testing.AgentTestHost(reviewer, runtime,
                businessId: org.ToString(), installationId: installation.ToString());
            var delivery = await host.DeliverEventAsync(ProjectPipelineCapabilities.Changed, wake, wake.EventId);
            Assert.True(delivery.Succeeded, delivery.Error);
        }

        await using var fresh = new CSweetDbContext(options);
        var service = new SoftwareReviews(fresh, org, project, clock.GetUtcNow());
        var queue = (await service.ReadAsync(null, default)).Reviews.Items;
        var tool = queue.Single(x => x.Item == Tool);
        Assert.Equal(wake.AggregateId, tool.Id);
        Assert.Null(tool.Reviewer);
        Assert.Equal(scenario == "Approved" ? "Approved" : "Pending", tool.State);
        Assert.Null(queue.Single(x => x.Item == Library).DecidedBy);
        var decided = scenario is "Approved" or "Refer";
        Assert.Equal(decided ? 1 : 0, judgments);
        Assert.Equal(decided ? agent : (Guid?)null, tool.DecidedBy);
        Assert.Equal(decided ? 1 : 0, await fresh.Set<SoftwareAudit>().CountAsync(x =>
            x.SubjectId == tool.Id && x.ActorId == agent));
        Assert.Equal(decided ? 1 : 0, await fresh.AgentPlatformEventOutbox.CountAsync(x =>
            x.IdempotencyKey == $"software:{tool.Id:N}:2" && x.TargetInstallationId == requester));
        var ownerCard = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(fresh, org, owner, default, clock.GetUtcNow()));
        Assert.Equal(scenario != "Approved", ownerCard.SoftwareReview!.Requests.Any(x => x.Choice.Id == tool.Id));
    }
}
