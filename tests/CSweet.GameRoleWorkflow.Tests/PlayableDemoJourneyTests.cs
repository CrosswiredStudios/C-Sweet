extern alias Director;
extern alias Producer;
extern alias Creative;
extern alias Technical;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Marcus = Director::CSweet.Agent.Director.VideoGame;
using Gabriel = Producer::CSweet.Agent.Producer.VideoGame;
using Delivery = CSweet.Domain.WorkManagement;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class PlayableDemoJourneyTests
{
    private const string Nomination = "video-game.demo.nomination.v1";
    private const string Feedback = "video-game.demo.feedback.v1";
    private const string Assessed = "video-game.demo.assessed.v1";

    private sealed class DemoDatabaseFactAttribute : FactAttribute
    {
        public DemoDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_DEMO_TEST_POSTGRES")))
                Skip = "Set CSWEET_DEMO_TEST_POSTGRES to a PostgreSQL test instance with database creation privileges.";
        }
    }

    [DemoDatabaseFact, Trait("Category", "AgentHarness")]
    public async Task Rejected_change_set_rolls_back_earlier_tickets_receipts_and_notifications_in_Postgres()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_DEMO_TEST_POSTGRES"))
        { Database = $"demo_revision_test_{Guid.NewGuid():N}", Pooling = false };
        var options = new DbContextOptionsBuilder<CSweet.Infrastructure.Persistence.CSweetDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var platform = new FreshTeamSprintPlatform(database: options);
        try
        {
            await platform.Db.Database.EnsureCreatedAsync();
            var journey = await OpenAsync(platform);
            await journey.AcceptedBriefAsync();
            var graph = await journey.BacklogAsync();
            var before = await platform.Db.ApplicationRealtimeOutbox.CountAsync();
            var receipts = await platform.Db.WorkItemMutationReceipts.CountAsync();
            // The first retirement is valid. The second still supplies the drop ticket and must abort the whole batch.
            var client = journey.ProducerRuntime.CreateContext().Platform;
            var invalid = new ApplyPlanningChangeSet(platform.Project, [], [
                new(platform.Board, graph.Level.Id, graph.Level.Revision, "first"),
                new(platform.Board, graph.Collision.Id, graph.Collision.Revision, "second")], "rollback-demo-pivot");
            var error = await Assert.ThrowsAsync<PlatformCapabilityException>(() =>
                client.InvokeAsync<ApplyPlanningChangeSet, PlanningChangeSetResult>(WorkManagementCapabilityNames.PlanningChangeSetV1, invalid));
            Assert.Contains("Reconcile surviving children", error.Message);
            await using var fresh = new CSweet.Infrastructure.Persistence.CSweetDbContext(options);
            Assert.Equal(graph.Level.Revision, (await fresh.CoreWorkTasks.SingleAsync(i => i.Id == graph.Level.Id)).Revision);
            Assert.Equal(before, await fresh.ApplicationRealtimeOutbox.CountAsync());
            Assert.Equal(receipts, await fresh.WorkItemMutationReceipts.CountAsync());
        }
        finally { await platform.Db.Database.EnsureDeletedAsync(); }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("interaction", true)]
    [InlineData("repository", true)]
    [InlineData("HTTP", false)]
    [InlineData("stale commit", false)]
    [InlineData("QA rejected", false)]
    public async Task Producer_reads_late_delivery_pages_and_materializes_only_independent_exact_gameplay_checks(string evidence, bool invite)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        var build = journey.Build;
        var runtime = journey.ProducerRuntime;
        if (evidence == "repository") journey.UseRepositorySite();
        journey.Evaluation = journey.Evaluation with { Status = "Planned", Evidence = [] };
        var template = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with { WorkstreamId = platform.Project, Scopes = [], Executions = [] };
        var page = Enumerable.Range(0, 100).Select(_ => template with { Id = Guid.NewGuid() }).OrderBy(p => p.Id).ToArray();
        var stage = JsonSerializer.Deserialize<WorkStageExecutionResponse>("{}")! with { Id = Guid.NewGuid(), StageKey = "quality",
            Status = "Completed", LastOutcomeCode = "approved" };
        var hash = evidence == "stale commit" ? new string('c', 40) : build.SourceRevision;
        var review = new WorkDeliveryReviewResult("candidate", evidence != "QA rejected", "Observed tile movement.",
            [new("The tile moves", true, "Observed offset +1")], []) { Validations = [new(build.RepositoryId, hash,
                evidence == "HTTP" ? "curl game" : "node .csweet/browser-scenarios.cjs dist", 0, true, "Observed offset +1")] };
        stage = stage with { LatestOutcome = new(stage.Id, Guid.NewGuid(), "Completed", "approved", review.Summary,
            JsonSerializer.SerializeToElement(review, JsonSerializerOptions.Web), [], []) };
        var repo = new WorkDeliveryRepositoryCandidate(build.RepositoryId, "source", "target", hash, hash, hash);
        var plan = template with { Id = Guid.NewGuid(), Scopes = [new("Release", null, platform.Board, 1, [],
            new(["Gameplay"], ["The tile moves"]), [])], Executions = [new(Guid.NewGuid(), "Release", null, platform.Board,
            "Completed", "quality", 2, new("candidate", 1, [repo], []), null, [stage], [])] };
        var cursors = new List<Guid?>();
        runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read, (r, _) =>
        {
            cursors.Add(r.AfterId);
            return Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>(r.AfterId == null ? page : [plan]);
        });
        var reports = new List<ReportEvaluationSessionRequest>();
        runtime.RegisterCapability<PlanEvaluationSessionRequest, EvaluationSession>(PlatformCapabilities.EvaluationPlan, (r, _) =>
        {
            Assert.Equal(build.Id, r.BuildId);
            return Task.FromResult(journey.Evaluation);
        });
        runtime.RegisterCapability<ReportEvaluationSessionRequest, EvaluationSession>(PlatformCapabilities.EvaluationReport, (r, _) =>
        {
            reports.Add(r);
            return Task.FromResult(journey.Evaluation = journey.Evaluation with { Status = "Completed", Report = r.Report, Evidence = r.Evidence });
        });
        await journey.PublishAsync();
        Assert.Equal(new Guid?[] { null, page[^1].Id }, cursors);
        Assert.Equal(invite ? 1 : 0, reports.Count);
        if (invite)
        {
            await journey.DeliverAsync(Nomination);
            Assert.Contains(build.Id.ToString("D"), Assert.Single(journey.Messages.Values).Content);
        }
        else Assert.Empty(journey.Artifacts);
    }

    [Fact]
    public async Task Repository_evaluation_requires_the_current_approved_deployment()
    {
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync("Build a small browser game.");
        await platform.SeedReviewedWebPipelineAsync();
        var db = platform.Db;
        var pipeline = await db.Set<Delivery.ProjectPipeline>().AsTracking().SingleAsync();
        pipeline.Engine = CSweet.Infrastructure.WorkManagement.ProjectPipelines.RepositoryEngine;
        pipeline.Specification = JsonSerializer.Serialize(new RepositoryExecution(), JsonSerializerOptions.Web);
        pipeline.WebRoot = ".";
        var run = new Delivery.PipelineRun
        {
            Id = Guid.NewGuid(), PipelineId = pipeline.Id, RepositoryId = pipeline.RepositoryId, WorkstreamId = platform.Project,
            BuildId = Guid.NewGuid(), Status = "Succeeded", CommitSha = new string('a', 40), Trigger = "Release"
        };
        var build = run.BuildId.Value;
        db.AddRange(run, new Delivery.PipelineSite { BuildId = build, Content = [1], Sha256 = new string('e', 64) },
            new Delivery.ProjectBuildAttempt { Id = build, RunId = run.Id, CompletedAt = DateTimeOffset.UtcNow,
                Status = "Succeeded", Declaration = JsonSerializer.Serialize(new ProjectDeclaration(1, [],
                    [new("site", "static-site", ".")]), JsonSerializerOptions.Web) });
        var env = await db.Set<Delivery.ProjectEnvironments>().AsTracking().SingleAsync();
        env.DevelopmentRunId = run.Id;
        await db.SaveChangesAsync();
        var broker = new CSweet.AgentHost.Broker.DeliveryEvidenceCapabilityHandler(db, TimeProvider.System);
        Task<bool> Eligible(Guid id) => broker.IsDeployedSiteAsync(platform.Organization, platform.Project, id, default);
        Assert.True(await Eligible(build));
        Assert.False(await Eligible(run.Id));
        Assert.False(await broker.IsDeployedSiteAsync(Guid.NewGuid(), platform.Project, build, default));
        Assert.False(await broker.IsDeployedSiteAsync(platform.Organization, Guid.NewGuid(), build, default));
        pipeline.Status = "Paused";
        await db.SaveChangesAsync();
        Assert.False(await Eligible(build));
        pipeline.Status = "Active";
        env.DevelopmentRunId = null;
        await db.SaveChangesAsync();
        Assert.False(await Eligible(build));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("failed")]
    [InlineData("unrelated")]
    [InlineData("stale")]
    [InlineData("redeployed")]
    public async Task Repository_invitation_rechecks_deployment_and_successful_run(string invalid)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        journey.UseRepositorySite(invalid == "redeployed" ? null : invalid);
        await journey.PublishAsync();
        if (invalid == "redeployed")
        {
            journey.UseRepositorySite("redeployed");
            await journey.DeliverAsync(Nomination);
        }
        else Assert.Empty(journey.Artifacts);
        Assert.Empty(journey.Messages);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("sender")]
    [InlineData("board manager")]
    [InlineData("late failed validation")]
    public async Task Director_rechecks_authority_and_evidence_at_invitation_delivery(string changed)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        var board = await platform.Db.WorkBoards.SingleAsync(b => b.Id == platform.Board);
        if (changed == "sender") journey.UnrelatedSender = true;
        if (changed == "board manager") { board.ManagerOrganizationUserId = platform.Victor.OrganizationUserId; await platform.Db.SaveChangesAsync(); }
        if (changed == "late failed validation") journey.FailedValidation = true;
        await journey.DeliverAsync(Nomination);
        Assert.Empty(journey.Messages);
        Assert.Empty(journey.Questions);
        Assert.Single(journey.Artifacts);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Distinct_observations_keep_separate_dispositions_and_replay_once()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        journey.Points = [new("The movement is good", "continue", "Keep the current input."),
            new("The sounds are loud", "enhance", "Review the effects mix.")];
        var id = await journey.ReplyAsync("The movement is good but the sounds are loud.");
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        await journey.StartAsync();
        await journey.ReplyAsync("The movement is good but the sounds are loud.", id);
        await journey.DeliverAsync(Feedback);
        var report = Assert.Single(journey.Messages.Values, m => m.Content.Contains("Gabriel reviewed"));
        Assert.Contains("The movement is good (continue)", report.Content);
        Assert.Contains("The sounds are loud (enhance)", report.Content);
        Assert.Single(journey.Assessments);
    }

    private sealed record Point(string Observation, string Disposition, string NextStep);

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Restored_board_authority_recovers_saved_feedback_on_the_next_wake()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var board = await platform.Db.WorkBoards.SingleAsync(b => b.Id == platform.Board);
        board.ManagerOrganizationUserId = platform.Victor.OrganizationUserId;
        await platform.Db.SaveChangesAsync();
        var id = await journey.ReplyAsync("The tile skips when I hold the key.");
        Assert.DoesNotContain(journey.Artifacts, a => a.Type == Feedback);
        board.ManagerOrganizationUserId = platform.Gabriel.OrganizationUserId;
        await platform.Db.SaveChangesAsync();
        await journey.StartAsync();
        await journey.DeliverAsync(Nomination);
        await journey.DeliverAsync(Nomination);
        var recovered = Assert.Single(journey.Artifacts, a => a.Type == Feedback);
        Assert.Equal(id, recovered.Payload.GetProperty("MessageId").GetGuid());
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        Assert.Equal(2, journey.Messages.Count);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("build")]
    [InlineData("gameplay")]
    public async Task Technical_director_receives_one_source_bound_repair_before_a_demo(string failure)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        var brief = await journey.AcceptedBriefAsync();
        var original = journey.Build;
        if (failure == "build") journey.Build = original with { Status = "Failed" };
        else journey.FailedValidation = true;
        await journey.PublishAsync();
        await journey.StartAsync();
        await journey.PublishAsync();
        var repair = Assert.Single(journey.Artifacts);
        Assert.Equal(WorkContributions.RequestType, repair.Type);
        var request = repair.Payload.Deserialize<WorkContributionRequest>()!;
        Assert.Equal(brief, Assert.Single(request.Sources).DocumentId);
        Assert.Contains(original.SourceRevision, request.Question);
        Assert.Equal(platform.Victor.OrganizationUserId, journey.Recipient(repair.Key));
        Assert.Empty(journey.Messages);
        journey.Build = original;
        journey.FailedValidation = false;
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Contains(original.Id.ToString("D"), Assert.Single(journey.Messages.Values).Content);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Weekly")]
    [InlineData("OnRequest")]
    public async Task Confirmed_reporting_cadence_consolidates_multiple_verified_candidates(string cadence)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        journey.SetReportingCadence(cadence);
        await journey.ChatAsync("consolidate demo invitations");
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var first = journey.Build.Id;
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Empty(journey.Messages);
        if (cadence == "Weekly") await journey.DeliverWeeklyReportAsync();
        else
        {
            var report = await journey.ChatAsync("report now");
            await journey.ChatAsync("report now", report);
        }
        Assert.Equal(2, journey.Messages.Count);
        Assert.Contains(journey.Build.Id.ToString("D"), Assert.Single(journey.Messages.Values, m => m.Content.Contains("Open playable demo")).Content);
        Assert.DoesNotContain(journey.Messages.Values, m => m.Content.Contains(first.ToString("D")));
        Assert.Single(journey.Questions);
    }

    private static async Task<DemoStudio> OpenAsync(FreshTeamSprintPlatform platform)
    {
        await platform.OpenAsync("Move the tile using the keyboard.");
        var journey = new DemoStudio(platform, await platform.AddProjectDirectorAsync());
        await journey.StartAsync();
        return journey;
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("failed build")]
    [InlineData("commit mismatch")]
    [InlineData("missing web package")]
    [InlineData("HTTP only")]
    [InlineData("failed QA")]
    [InlineData("wrong build evidence")]
    [InlineData("wrong project evaluation")]
    [InlineData("pending evaluation")]
    [InlineData("routine merge")]
    public async Task Readiness_requires_a_playable_candidate_and_recovers_on_verified_evidence(string failure)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        var build = journey.Build;
        var evaluation = journey.Evaluation;
        switch (failure)
        {
            case "failed build": journey.Build = build with { Status = "Failed" }; break;
            case "commit mismatch": journey.Build = build with { SourceRevision = new string('f', 40) }; break;
            case "missing web package": journey.Build = build with { Outputs = [] }; break;
            case "HTTP only": journey.Evaluation = evaluation with { Evidence = [] }; break;
            case "failed QA": journey.FailedValidation = true; break;
            case "wrong build evidence": journey.Evaluation = evaluation with { Evidence = [evaluation.Evidence[0] with { ResourceId = Guid.NewGuid() }] }; break;
            case "wrong project evaluation": journey.Evaluation = evaluation with { WorkstreamId = Guid.NewGuid() }; break;
            case "pending evaluation": journey.Evaluation = evaluation with { Status = "Planned" }; break;
            case "routine merge": journey.Invite = false; break;
        }
        await journey.PublishAsync();
        Assert.Empty(journey.Artifacts);
        Assert.Empty(journey.Messages);
        journey.NextBuild();
        journey.Addressed = [];
        journey.Invite = true;
        journey.FailedValidation = false;
        await journey.PublishAsync();
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.StartAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Single(journey.Artifacts);
        var invitation = Assert.Single(journey.Messages.Values);
        Assert.Contains(journey.Build.Id.ToString("D"), invitation.Content);
        Assert.Contains("Keyboard controls only", invitation.Content);
        Assert.Equal(invitation.Id, Assert.Single(journey.Questions.Values).ConversationMessageId);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("continue", "The tile moves perfectly now.")]
    [InlineData("clarify", "It feels a little odd.")]
    [InlineData("defer", "Could we try a different color later?")]
    [InlineData("enhance", "Can the tile move sooner?")]
    public async Task Disposition_and_original_words_survive_duplicate_feedback_and_a_fresh_host(string disposition, string words)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        journey.Assessment = disposition;
        var message = await journey.ReplyAsync(words);
        await journey.DeliverAsync(Feedback);
        await journey.StartAsync();
        await journey.ReplyAsync(words, message);
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        await journey.DeliverAsync(Assessed);
        Assert.Equal(words, Assert.Single(journey.Assessments).GetProperty("Words").GetString());
        Assert.Equal(3, journey.Artifacts.Count());
        Assert.Equal(2, journey.Messages.Count);
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains(disposition));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Reply_to_an_older_invitation_keeps_the_original_candidate_after_a_new_build()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var first = Assert.Single(journey.Questions.Values);
        var original = journey.Build.Id;
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.ReplyAsync("I played the earlier version and the tile stuck.", question: first);
        await journey.DeliverAsync(Feedback);
        var handoff = Assert.Single(journey.Artifacts, x => x.Type == Feedback);
        Assert.Equal(original, handoff.Payload.GetProperty("BuildId").GetGuid());
        Assert.Equal(original, Assert.Single(journey.Assessments).GetProperty("demo").GetProperty("BuildId").GetGuid());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task A_defect_report_from_an_older_demo_links_the_verified_fix_without_duplicate_work()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var question = Assert.Single(journey.Questions.Values);
        var old = journey.Build.Id;
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var count = await platform.Db.CoreWorkTasks.CountAsync();
        journey.Assessment = "continue";
        journey.FixedInLaterDemo = 0;
        await journey.ReplyAsync("The tile never moved when I pressed the key.", question: question);
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains("verified newer demo") && m.Content.Contains(journey.Build.Id.ToString("D")));
        Assert.Equal(old, Assert.Single(journey.Artifacts, a => a.Type == Feedback).Payload.GetProperty("BuildId").GetGuid());
        Assert.Equal(count, await platform.Db.CoreWorkTasks.CountAsync());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Completed_setup_sprint_reports_progress_before_the_first_verified_gameplay_invitation()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        var sprint = await journey.ProducerRuntime.CreateContext().Platform.Work.CreateSprintAsync(new(platform.Board, "Toolchain setup",
            "Configure the build tools", null, null, "setup-only-sprint"));
        var ended = await platform.Db.WorkSprints.SingleAsync(s => s.Id == sprint.Id);
        ended.Status = CSweet.Domain.WorkManagement.WorkSprintStatus.Completed;
        ended.CompletedAt = DateTimeOffset.UtcNow;
        await platform.Db.SaveChangesAsync();
        await journey.ReportSetupSprintAsync(sprint.Id);
        await journey.DeliverAsync("video-game.sprint.review.v1");
        Assert.Contains("The build tools are ready", Assert.Single(journey.Messages.Values).Content);
        Assert.DoesNotContain("Open playable demo", journey.Messages.Values.Single().Content);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.StartAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Single(journey.Messages.Values, m => m.Content.Contains(journey.Build.Id.ToString("D")) && m.Content.Contains("Open playable demo"));
        Assert.Equal(2, journey.Messages.Count);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Reopening_an_old_demo_revalidates_and_delivers_the_original_build_once()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var first = journey.Build.Id;
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        journey.Intent = "request";
        journey.RequestedVersion = 0;
        const string request = "Can I play the first version again? My preview expired.";
        var message = await journey.ChatAsync(request);
        await journey.StartAsync();
        await journey.ChatAsync(request, message);
        Assert.Equal(3, journey.Messages.Count);
        Assert.Contains(first.ToString("D"), journey.Messages[$"demo-request:{message:N}"].Content);
        Assert.DoesNotContain(journey.Artifacts, a => a.Type == Feedback);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Late_delivery_page_with_an_unreadable_board_blocks_assessment_until_visibility_returns()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var id = await journey.ReplyAsync("Drop the feature if the next level can still be played.");
        var template = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with { WorkstreamId = platform.Project, Scopes = [], Executions = [] };
        var page = Enumerable.Range(0, 100).Select(_ => template with { Id = Guid.NewGuid() }).OrderBy(p => p.Id).ToArray();
        var hidden = true;
        var visits = new List<Guid?>();
        journey.ProducerRuntime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read, (read, _) =>
        {
            visits.Add(read.AfterId);
            var scope = new WorkDeliveryScopeSnapshot("Release", null, hidden ? Guid.NewGuid() : platform.Board, 1, [],
                new(["Play the level"], ["The level opens"]), []);
            return Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>(read.AfterId == null ? page : [template with { Id = Guid.NewGuid(), Scopes = [scope] }]);
        });
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        Assert.Contains(page[^1].Id, visits);
        Assert.Empty(journey.Assessments);
        Assert.Empty(await platform.Db.WorkstreamDecisions.ToArrayAsync());
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains("access to the project board"));
        hidden = false;
        await journey.StartAsync();
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        Assert.Single(journey.Assessments);
        Assert.Equal(id, Assert.Single(journey.Artifacts, a => a.Type == Feedback).Payload.GetProperty("MessageId").GetGuid());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambiguous_standalone_comment_is_retained_until_the_CEO_selects_a_version(bool differentGame)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var original = journey.Build.Id;
        if (differentGame) await journey.AddSecondGameAsync();
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var id = await journey.ChatAsync("I don't like the movement.");
        Assert.DoesNotContain(journey.Artifacts, x => x.Type == Feedback);
        var pick = journey.Questions.Values.Last();
        Assert.Contains(id.ToString("D"), pick.Prompt);
        await journey.StartAsync();
        await journey.ReplyAsync($"Tile {original:D}", question: pick);
        var handoff = Assert.Single(journey.Artifacts, x => x.Type == Feedback);
        Assert.Equal(original, handoff.Payload.GetProperty("BuildId").GetGuid());
        Assert.Equal(id, handoff.Payload.GetProperty("MessageId").GetGuid());
        Assert.Equal(platform.Project, handoff.Payload.GetProperty("ProjectId").GetGuid());
        Assert.Equal("I don't like the movement.", handoff.Payload.GetProperty("Words").GetString());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Retained_demo_is_available_on_request_while_proactive_invitations_are_held()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.ChatAsync("hold demo invitations");
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Empty(journey.Messages);
        journey.Intent = "request";
        await journey.ChatAsync("Can I play it now?");
        Assert.Contains(journey.Build.Id.ToString("D"), Assert.Single(journey.Messages.Values).Content);
        await journey.ChatAsync("resume demo invitations");
        journey.NextBuild();
        journey.Addressed = [];
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Equal(2, journey.Messages.Count);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Failed_revision_recovers_then_further_dissatisfaction_gets_its_own_assessment()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var first = await journey.ReplyAsync("Movement feels sluggish.");
        await journey.DeliverAsync(Feedback);
        journey.NextBuild();
        journey.FailedValidation = true;
        await journey.PublishAsync();
        Assert.Single(journey.Questions);
        Assert.Single(journey.Artifacts, a => a.Type == Nomination);
        journey.FailedValidation = false;
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        var second = await journey.ReplyAsync("I tried the change and it still feels slow.");
        await journey.DeliverAsync(Feedback);
        Assert.NotEqual(first, second);
        Assert.Equal(2, journey.Assessments.Count);
        Assert.Equal(first, journey.Assessments[1].GetProperty("earlierFeedback")[0].GetProperty("MessageId").GetGuid());
        Assert.Equal(journey.Build.Id, journey.Assessments[1].GetProperty("demo").GetProperty("BuildId").GetGuid());
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Active_sprint_feedback_reaches_the_assigned_engineer_and_Marcus_delivers_the_revised_demo()
    {
        await using var studio = new FreshTeamSprintPlatform(withCreative: true);
        var model = new FirstSprintModel(false);
        await studio.OpenAsync(model.Pitch);
        var director = await studio.AddProjectDirectorAsync();
        var team = new FreshTeamSprintJourneyTests.PlanningTeam(studio, model, manager: director.OrganizationUserId);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var ticket = await studio.Db.CoreWorkTasks.SingleAsync(t => t.BoardId == studio.Board && t.IsExecutable && t.SprintId.HasValue);
        var journey = new DemoStudio(studio, director) { Ticket = ticket.Identifier!, RequestAdvice = true };
        await journey.StartAsync();
        await journey.AcceptedBriefAsync();
        await journey.BuildFirstPlayableAsync();
        var original = journey.Build.Id;
        await journey.PublishAsync();
        await journey.DeliverAsync("video-game.demo.nomination.v1");
        const string words = "The tile feels sluggish. Can it respond as soon as I press the key?";
        var message = await journey.ReplyAsync(words);
        await journey.DeliverAsync("video-game.demo.feedback.v1");
        await journey.DeliverAsync("video-game.demo.assessed.v1");
        await journey.DeliverAdviceAsync(studio.Victor);
        await journey.DeliverAdviceAsync(studio.Creative!);
        var lease = await studio.ClaimAsync();
        Assert.NotNull(lease);
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(ticket.Id, assignment.ItemId);
        Assert.Equal(studio.Engineer.OrganizationUserId, assignment.OrganizationUserId);
        var comments = await journey.ProducerRuntime.CreateContext().Platform.Work.ReadCommentsAsync(new(studio.Board, ticket.Id));
        Assert.Contains(comments.Items, c => c.Body.Contains(words) && c.Body.Contains(original.ToString("D")));
        Assert.Contains(comments.Items, c => c.Body.Contains("Measure input latency independently"));
        Assert.Contains(comments.Items, c => c.Body.Contains("Preserve the sense of immediate response"));
        await studio.ReportPlanningEvidenceAsync(lease, "Keyboard input now moves the tile on the first frame.");
        journey.NextBuild();
        await journey.StartAsync();
        await journey.PublishAsync();
        await journey.DeliverAsync("video-game.demo.nomination.v1");
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains(journey.Build.Id.ToString("D")) && m.Content.Contains(words));
        Assert.Contains(journey.Artifacts, a => a.Type == "video-game.demo.nomination.v1" &&
            a.Payload.GetProperty("FeedbackIds").EnumerateArray().Any(i => i.GetGuid() == message));
        Assert.Equal(2, journey.Questions.Count);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("approve-change")]
    [InlineData("keep-requirement")]
    [InlineData("approve-change", "newer ticket")]
    [InlineData("approve-change", "board transferred")]
    [InlineData("approve-change", "superseded feedback")]
    [InlineData("approve-change", "leased task")]
    [InlineData("approve-change", "activated topology")]
    [InlineData("approve-change", "promoted release")]
    [InlineData("approve-change", "pinned planning package")]
    [InlineData("approve-change", "lost acknowledgment")]
    [InlineData("approve-change", "retire feature hierarchy")]
    public async Task Pivot_waits_for_the_owners_exact_decision_and_replays_one_scope_result(string option, string? intervening = null)
    {
        await using var platform = new FreshTeamSprintPlatform();
        var model = new FirstSprintModel(false);
        await platform.OpenAsync(model.Pitch);
        var manager = await platform.AddProjectDirectorAsync();
        var team = new FreshTeamSprintJourneyTests.PlanningTeam(platform, model, manager: manager.OrganizationUserId);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var lease = await platform.ClaimAsync();
        Assert.NotNull(lease);
        var journey = new DemoStudio(platform, manager);
        await journey.StartAsync();
        var source = await journey.AcceptedBriefAsync(intervening == "pinned planning package");
        var graph = await journey.BacklogAsync();
        WorkDeliveryPlanResponse? predecessor = null;
        WorkItem? originalGate = null;
        if (intervening is "activated topology" or "promoted release")
        {
            var planning = journey.ProducerRuntime.CreateContext().Platform.Work;
            var qa = platform.Roster.Members.Single(m => m.DeclaredRoleKeys.Contains("game-quality-assurance"));
            var steps = new[] { new WorkDeliveryTicketStep("quality", "quality", new("quality", "AgentInstallation", Guid.Parse(qa.EmployeeId), qa.AgentInstallationId)) };
            var spec = new WorkItemWorkflowDefinition(steps);
            var gate = await planning.CreateItemAsync(new(platform.Board, "Review power-up gameplay", "Validate the old feature.", "Task",
                WorkPriorities.Medium, null, null, null, "power-up-release-review") { TypeKey = WorkItemTypeKeys.WorkflowTicketV1,
                Planning = new(["Review power-ups"], ["The player collects a drop."]) { Workflow = spec, DependencyItemIds = [graph.Drop.Id] } });
            originalGate = gate;
            predecessor = await planning.ConfigureDeliveryPlanAsync(new(platform.Project, "Power-up release", platform.Gabriel.OrganizationUserId, [],
                [], [], "power-up-workflow") { TicketWorkflows = [new(gate.Id, steps)] });
            predecessor = await planning.ControlDeliveryPlanAsync(new(predecessor.Id, predecessor.Revision, "activate", "start-power-up-release"));
            if (intervening == "promoted release")
            {
                // Retain the provider's historical release state before the CEO submits new direction.
                var prior = await platform.Db.WorkDeliveryPlans.SingleAsync(p => p.Id == predecessor.Id);
                prior.Status = "Completed";
                await platform.Db.SaveChangesAsync();
            }
        }
        journey.Retire = [graph.Drop.Identifier!];
        journey.DependencyEdits = [new(graph.Level.Identifier!, graph.Drop.Identifier!, graph.Collision.Identifier!)];
        journey.Affected = [graph.Drop.Identifier!, graph.Level.Identifier!, graph.Collision.Identifier!];
        WorkItem[] containers = [];
        if (intervening == "retire feature hierarchy")
        {
            var planning = journey.ProducerRuntime.CreateContext().Platform.Work;
            var parent = await planning.ReadItemAsync(new(platform.Board, graph.Drop.ParentItemId!.Value));
            var milestone = await planning.ReadItemAsync(new(platform.Board, parent.ParentItemId!.Value));
            containers = [parent, milestone];
            journey.Retire = [milestone.Identifier!, parent.Identifier!, graph.Drop.Identifier!];
            journey.Affected = [.. journey.Affected, parent.Identifier!, milestone.Identifier!];
        }
        if (originalGate != null)
        {
            journey.Affected = [.. journey.Affected, originalGate.Identifier!];
            journey.DependencyEdits = [.. journey.DependencyEdits, new(originalGate.Identifier!, graph.Drop.Identifier!, graph.Collision.Identifier!)];
        }
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        var leasedItem = await journey.ProducerRuntime.CreateContext().Platform.Work.ReadItemAsync(new(platform.Board, assignment.ItemId!.Value));
        if (intervening == "leased task")
        {
            // A sprint assignment can outlive its aggregate plan. The separate activated-topology case retains that plan.
            var planning = journey.ProducerRuntime.CreateContext().Platform.Work;
            foreach (var plan in (await planning.ReadDeliveryPlansAsync(new(platform.Project))).Where(p => p.Status == "Active"))
                await planning.ControlDeliveryPlanAsync(new(plan.Id, plan.Revision, "cancel", $"retained-sprint:{plan.Id:N}", "Close the prior aggregate review."));
            var boardItems = (await journey.ProducerRuntime.CreateContext().Platform.Work.ReadBoardAsync(platform.Board)).Items;
            var dependents = boardItems.Where(i => i.Status is not ("Done" or "Completed" or "Cancelled") &&
                i.Planning?.DependencyItemIds.Contains(leasedItem.Id) == true).ToArray();
            journey.Retire = [leasedItem.Identifier!];
            var obsoleteGates = dependents.Where(i => i.TypeKey == WorkItemTypeKeys.WorkflowTicketV1).ToArray();
            journey.Retire = [.. journey.Retire, .. obsoleteGates.Select(i => i.Identifier!)];
            journey.Affected = [leasedItem.Identifier!, graph.Collision.Identifier!, .. dependents.Select(i => i.Identifier!)];
            journey.DependencyEdits = dependents.Except(obsoleteGates).Select(i => new Edge(i.Identifier!, leasedItem.Identifier!, graph.Collision.Identifier!)).ToArray();
        }
        journey.Assessment = "pivot";
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.ReplyAsync("Drop power-ups but keep the shared collision behavior.");
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        var proposal = await platform.Db.WorkstreamDecisions.SingleAsync();
        await journey.RequestedAsync(proposal.Id);
        var decision = await platform.Db.WorkstreamDecisions.SingleAsync(d => d.SupersedesDecisionId == proposal.Id);
        Assert.Equal("material-strategy-change", decision.AuthorityRuleKey);
        var card = await platform.Db.ExecutiveDecisions.SingleAsync();
        var owner = await platform.Db.CoreOrganizationUsers.SingleAsync(u => u.DisplayName == "Business owner");
        var service = new CSweet.Infrastructure.Communications.ExecutiveDecisionService(platform.Db,
            new CSweet.Infrastructure.Core.ChatTurnService(platform.Db));
        Assert.Single((await journey.ProducerRuntime.CreateContext().Platform.Artifacts.GetAsync(source)).Revisions);
        Assert.True((await service.AnswerAsync(platform.Organization, card.ConversationId, card.Id, owner.Id,
            new(option, null, "demo-owner-answer"))).Succeeded);
        var work = journey.ProducerRuntime.CreateContext().Platform.Work;
        if (intervening == "newer ticket")
        {
            var old = await work.ReadItemAsync(new(platform.Board, graph.Level.Id));
            await work.RevisePlanningAsync(new(platform.Board, old.Id, old.Title, old.Description, old.ParentItemId,
                old.Planning! with { AcceptanceCriteria = [.. old.Planning!.AcceptanceCriteria, "Keep the alternative level entry."] },
                old.Revision, old.PlanningRevision, "level-revision-during-owner-review"));
        }
        if (intervening == "board transferred")
        {
            (await platform.Db.WorkBoards.SingleAsync(b => b.Id == platform.Board)).ManagerOrganizationUserId = platform.Victor.OrganizationUserId;
            await platform.Db.SaveChangesAsync();
        }
        if (intervening == "superseded feedback")
        {
            journey.Assessment = "continue";
            journey.Affected = []; journey.DependencyEdits = []; journey.Retire = []; journey.Replaces = 0;
            await journey.ReplyAsync("I changed my mind. Keep power-ups.");
            await journey.DeliverAsync(Feedback);
        }
        await journey.StartAsync();
        await journey.DecisionAsync(decision.Id);
        if (intervening is "newer ticket" or "board transferred" or "superseded feedback")
        {
            Assert.Single((await journey.ProducerRuntime.CreateContext().Platform.Artifacts.GetAsync(source)).Revisions);
            Assert.NotEqual("Cancelled", (await platform.Db.CoreWorkTasks.SingleAsync(i => i.Id == graph.Drop.Id)).Status.ToString());
            Assert.Equal(CSweet.Domain.Setup.AgentWorkStatus.Leased, (await platform.Db.AgentWorkItems.SingleAsync(w => w.Id == lease.WorkId)).Status);
            if (intervening == "newer ticket")
            {
                await journey.DeliverAsync(Assessed);
                Assert.Equal(2, journey.Assessments.Count);
                Assert.Equal(2, await platform.Db.WorkstreamDecisions.CountAsync(d => d.RequestedByOrganizationUserId == platform.Gabriel.OrganizationUserId));
                Assert.Contains(journey.Messages.Values, m => m.Content.Contains("requested the owner's direction"));
            }
            return;
        }
        await journey.DeliverAsync(Assessed);
        var document = await journey.ProducerRuntime.CreateContext().Platform.Artifacts.GetAsync(source);
        Assert.Equal(option == "approve-change" ? 2 : 1, document.Revisions.Count);
        Assert.Equal(document.Revisions.Single(r => r.Number == (option == "approve-change" ? 2 : 1)).Id, document.AcceptedRevisionId);
        if (option == "approve-change") Assert.Contains(decision.Id.ToString("D"), document.Revisions.Single(r => r.Number == 2).Content);
        Assert.Equal(3, journey.Messages.Count);
        if (option == "approve-change")
        {
            if (intervening == "lost acknowledgment")
            {
                platform.LoseNextChangeSetReply = true;
                await Assert.ThrowsAsync<IOException>(() => journey.BriefAcceptedAsync(document.AcceptedRevisionId!.Value));
                Assert.False(platform.LoseNextChangeSetReply);
                Assert.Equal(1, await platform.Db.WorkItemMutationReceipts.CountAsync(r => r.Action == WorkManagementCapabilityNames.PlanningChangeSetV1));
                await journey.StartAsync();
            }
            await journey.BriefAcceptedAsync(document.AcceptedRevisionId!.Value);
            await journey.DeliverAsync(Assessed);
            if (intervening == "pinned planning package")
            {
                var successorPackage = await platform.Db.ArtifactPackages.Include(p => p.Members)
                    .SingleAsync(p => p.Members.Any(m => m.AcceptedRevisionId == document.AcceptedRevisionId));
                Assert.Equal("Approved", successorPackage.Status.ToString());
                Assert.Equal(document.AcceptedRevisionId, successorPackage.Members.Single().AcceptedRevisionId);
                await journey.BriefAcceptedAsync(document.AcceptedRevisionId.Value);
                await journey.DeliverAsync(Assessed);
            }
            if (predecessor != null)
            {
                await journey.StartAsync();
                await journey.BriefAcceptedAsync(document.AcceptedRevisionId.Value);
                var plans = await work.ReadDeliveryPlansAsync(new(platform.Project));
                var successor = Assert.Single(plans, p => p.Name == "Revised playable demo");
                var ticket = await work.ReadItemAsync(new(platform.Board, successor.Scopes.Single().TicketWorkflow!.TicketId));
                Assert.Contains(predecessor.Id.ToString("D"), ticket.Description);
                Assert.Contains(decision.Id.ToString("D"), ticket.Description);
                Assert.DoesNotContain(graph.Drop.Id, ticket.Planning!.DependencyItemIds);
                Assert.Contains(graph.Collision.Id, ticket.Planning.DependencyItemIds);
                Assert.Empty(ticket.Planning.Workflow!.EvidenceItemIds);
                Assert.Equal("Draft", successor.Status);
                Assert.Equal(intervening == "promoted release" ? "Completed" : "Active", plans.Single(p => p.Id == predecessor.Id).Status);
                // Time moves past the predecessor and the completion of its surviving implementation.
                var priorPlan = await platform.Db.WorkDeliveryPlans.SingleAsync(p => p.Id == predecessor.Id);
                priorPlan.Status = "Completed";
                foreach (var item in await platform.Db.CoreWorkTasks.Where(t => ticket.Planning.DependencyItemIds.Contains(t.Id)).ToArrayAsync())
                    item.Status = CSweet.Domain.Core.WorkTaskStatus.Completed;
                await platform.Db.SaveChangesAsync();
                journey.NextBuild();
                await journey.PublishAsync();
                await journey.DeliverAsync(Nomination);
                var review = await platform.ClaimDeliveryReviewAsync();
                Assert.NotNull(review);
                var authorizedReview = review.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Equal(successor.Id, authorizedReview.DeliveryPlanId);
                Assert.Equal("quality", authorizedReview.StageKey);
                Assert.Contains((await work.ReadCommentsAsync(new(platform.Board, ticket.Id))).Items, c => c.Body.Contains(journey.Build.Id.ToString("D")));
                return;
            }
            if (intervening == "leased task")
            {
                var job = await platform.Db.AgentWorkItems.Include(w => w.Attempts).SingleAsync(w => w.Id == lease.WorkId);
                var assignmentVersion = await platform.Db.CoreWorkTasks.Where(i => i.Id == leasedItem.Id).Select(i => i.AssignmentRevision).SingleAsync();
                Assert.Equal(CSweet.Domain.Setup.AgentWorkStatus.Leased, job.Status);
                var checkpoint = new CSweet.Domain.Setup.SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                    TeamId = platform.Team, RepositoryId = platform.Repository, WorkItemId = leasedItem.Id,
                    AgentInstallationId = platform.Engineer.AgentInstallationId, AssignmentRevision = assignmentVersion,
                    CheckpointRuntimeId = job.Attempts.Single().RuntimeInstanceId, CheckpointAt = job.Attempts.Single().ClaimedAt.AddSeconds(1),
                    CheckpointDigest = new string('a', 64), WorkspaceKey = $"demo:{leasedItem.Id:N}", BaseCommitSha = journey.Build.SourceRevision };
                platform.Db.SourceControlWorkspaces.Add(checkpoint);
                await platform.Db.SaveChangesAsync();
                await journey.StartAsync();
                await journey.BriefAcceptedAsync(document.AcceptedRevisionId.Value);
                await journey.DeliverAsync(Assessed);
                var retired = await work.ReadItemAsync(new(platform.Board, leasedItem.Id));
                Assert.True(retired.Status == "Cancelled", string.Join("\n", journey.Messages.Values.Select(m => m.Content)));
                Assert.True(await platform.Db.CoreWorkTasks.AnyAsync(i => i.Id == retired.Id && i.AssignmentRevision > assignmentVersion));
                Assert.Equal(checkpoint.CheckpointDigest, (await platform.Db.SourceControlWorkspaces.SingleAsync(w => w.Id == checkpoint.Id)).CheckpointDigest);
                await Assert.ThrowsAsync<InvalidOperationException>(() => platform.ReportPlanningEvidenceAsync(lease, "Late result for superseded scope."));
                Assert.NotEqual("Cancelled", (await work.ReadItemAsync(new(platform.Board, graph.Collision.Id))).Status);
                return;
            }
            await journey.StartAsync();
            await journey.DecisionAsync(decision.Id);
            await journey.DeliverAsync(Assessed);
            var board = await work.ReadBoardAsync(platform.Board);
            Assert.Equal("Cancelled", board.Items.Single(w => w.Id == graph.Drop.Id).Status);
            Assert.All(containers, item => Assert.Equal("Cancelled", board.Items.Single(w => w.Id == item.Id).Status));
            Assert.Equal(1, await platform.Db.WorkItemMutationReceipts.CountAsync(r => r.Action == WorkManagementCapabilityNames.PlanningChangeSetV1));
            Assert.Equal([graph.Collision.Id], board.Items.Single(w => w.Id == graph.Level.Id).Planning!.DependencyItemIds);
            Assert.NotEqual("Cancelled", board.Items.Single(w => w.Id == graph.Collision.Id).Status);
            Assert.Equal(4, journey.Messages.Count);
            Assert.Equal(CSweet.Domain.Setup.AgentWorkStatus.Leased, (await platform.Db.AgentWorkItems.SingleAsync(w => w.Id == lease.WorkId)).Status);
            await platform.ReportPlanningEvidenceAsync(lease, "The shared input setup remains usable.");
            journey.NextBuild();
            await journey.PublishAsync();
            await journey.DeliverAsync(Nomination);
            Assert.Contains(journey.Messages.Values, m => m.Content.Contains(journey.Build.Id.ToString("D")) &&
                m.Content.Contains("Drop power-ups but keep the shared collision behavior."));
        }
        else Assert.Equal([graph.Drop.Id], (await work.ReadItemAsync(new(platform.Board, graph.Level.Id))).Planning!.DependencyItemIds);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Full_sprint_keeps_its_assignment_and_schedules_the_enhancement_in_the_next_sprint()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var model = new FirstSprintModel(false);
        await platform.OpenAsync(model.Pitch);
        var director = await platform.AddProjectDirectorAsync();
        var team = new FreshTeamSprintJourneyTests.PlanningTeam(platform, model, manager: director.OrganizationUserId);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var journey = new DemoStudio(platform, director);
        await journey.StartAsync();
        var work = journey.ProducerRuntime.CreateContext().Platform.Work;
        var active = (await work.ListSprintsAsync(platform.Board)).Single(s => s.Status == "Active");
        Assert.True(active.PlannedPoints > 0);
        await work.SetSprintCapacityAsync(new(platform.Board, active.Id, active.PlannedPoints, active.Revision, "capacity-at-commitment"));
        var graph = await journey.BacklogAsync();
        var gameplay = await work.ReadItemAsync(new(platform.Board, graph.Level.ParentItemId!.Value));
        var parent = await work.CreateItemAsync(new(platform.Board, "Input settings", "Let the player choose the input speed.",
            "Story", WorkPriorities.Medium, null, gameplay.ParentItemId, null, "input-settings-story") {
            TypeKey = "video-game.feature.v1", Planning = new(["Choose input speed"], ["Speed selection changes the input response."]) });
        var currentAuthor = Assert.Single((await work.ReadBoardAsync(platform.Board)).Items, i =>
            i.SprintId == active.Id && i.Planning?.DelegationRecommendations.Any(r => r.StageKey == "specialist-execution") == true);
        team.ConnectFeedbackPlanning(journey.ProducerRuntime);
        journey.Ticket = parent.Identifier!;
        journey.FollowUp = new { Story = parent.Identifier, StaffingExample = currentAuthor.Identifier, Title = "Offer a second input speed", Requirement = "Offer a second input speed",
            AcceptanceCriterion = "With quick input selected the tile responds in the first frame." };
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.ReplyAsync("Could I choose a quicker input speed?");
        await journey.DeliverAsync(Feedback);
        await journey.StartAsync();
        await journey.DeliverAsync(Feedback);
        await journey.DeliverAsync(Assessed);
        var next = Assert.Single(await work.ListSprintsAsync(platform.Board), s => s.Status == "Planned");
        var enhancement = Assert.Single((await work.ReadBoardAsync(platform.Board)).Items, i => i.Title == "Offer a second input speed");
        Assert.Equal(next.Id, enhancement.SprintId);
        Assert.Equal(parent.Id, enhancement.ParentItemId);
        Assert.Equal(platform.Engineer.AgentInstallationId, enhancement.StageAssignments.Single(a => a.StageKey == "specialist-execution").AgentInstallationId);
        Assert.NotNull(enhancement.ProposalProvenance);
        Assert.Equal(active.PlannedPoints, (await work.ListSprintsAsync(platform.Board)).Single(s => s.Id == active.Id).PlannedPoints);
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains(next.Name) && m.Content.Contains(enhancement.Identifier!));
        var lease = await platform.ClaimAsync();
        Assert.NotNull(lease);
        Assert.NotEqual(enhancement.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        await platform.ReportPlanningEvidenceAsync(lease, "The original sprint's input setup works.");
        // Resume at the next sprint boundary. The previous sprint's remaining review and integration
        // results are historical fixture state; the new estimate, admission and lease run below.
        var previous = await platform.Db.WorkSprints.SingleAsync(s => s.Id == active.Id);
        previous.Status = CSweet.Domain.WorkManagement.WorkSprintStatus.Completed;
        previous.CompletedAt = DateTimeOffset.UtcNow;
        var execution = await platform.Db.WorkSprintExecutions.Include(e => e.Items).SingleAsync(e => e.SprintId == active.Id);
        execution.Status = CSweet.Domain.WorkManagement.WorkSprintExecutionStatus.Completed;
        execution.CompletedAt = previous.CompletedAt;
        foreach (var delivered in await platform.Db.WorkDeliveryPlans.Where(p => p.WorkstreamId == platform.Project && p.Status == "Active").ToArrayAsync())
            delivered.Status = "Completed";
        foreach (var completed in execution.Items)
        {
            completed.Status = CSweet.Domain.WorkManagement.WorkItemExecutionStatus.Completed;
            (await platform.Db.CoreWorkTasks.SingleAsync(t => t.Id == completed.WorkItemId)).Status = CSweet.Domain.Core.WorkTaskStatus.Completed;
        }
        await platform.Db.SaveChangesAsync();
        Assert.DoesNotContain(await work.ListSprintsAsync(platform.Board), s => s.Status == "Active");
        team.SetModel(platform.Engineer, "input-speed-estimate", (request, _) =>
        {
            Assert.Contains("Offer a second input speed", request.GetRawText());
            return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                estimates = new[] { new { points = 2, confidence = "high", rationale = "One option and one input timing check." } },
                capacityAssessment = new { offeredPoints = 3, rationale = "Available next sprint." },
                assumptions = Array.Empty<string>(), blockers = Array.Empty<string>() }) });
        });
        await team.PlanScheduledSprintAsync();
        var secondLease = await platform.ClaimAsync();
        Assert.NotNull(secondLease);
        var assigned = secondLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(enhancement.Id, assigned.ItemId);
        Assert.Equal(next.Id, assigned.SprintId);
        Assert.Equal(platform.Engineer.AgentInstallationId, assigned.AgentInstallationId);
        await platform.ReportPlanningEvidenceAsync(secondLease, "Quick input selection responds on the first frame.");
        journey.NextBuild();
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        Assert.Contains(journey.Messages.Values, m => m.Content.Contains(journey.Build.Id.ToString("D")) && m.Content.Contains("Could I choose a quicker input speed?"));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task In_scope_enhancement_revises_the_existing_draft_and_preserves_its_dependencies()
    {
        await using var platform = new FreshTeamSprintPlatform();
        var journey = await OpenAsync(platform);
        var graph = await journey.BacklogAsync();
        journey.Ticket = graph.Level.Identifier!;
        journey.Criterion = "The next level accepts tile input on the first frame.";
        await journey.PublishAsync();
        await journey.DeliverAsync(Nomination);
        await journey.ReplyAsync("Please make the tile respond faster in the next level.");
        await journey.DeliverAsync(Feedback);
        await journey.StartAsync();
        await journey.DeliverAsync(Feedback);
        var level = await journey.ProducerRuntime.CreateContext().Platform.Work.ReadItemAsync(new(platform.Board, graph.Level.Id));
        Assert.Equal(graph.Level.PlanningRevision + 1, level.PlanningRevision);
        Assert.Contains(journey.Criterion, level.Planning!.AcceptanceCriteria);
        Assert.Equal(graph.Level.Planning!.DependencyItemIds, level.Planning.DependencyItemIds);
    }

    private sealed record Edge(string Ticket, string Remove, string ReplaceWith);

    private sealed class DemoStudio
    {
        private readonly FreshTeamSprintPlatform studio;
        private readonly AgentCoordinationParticipant marcus;
        private readonly Guid ceo, chat = Guid.NewGuid();
        private Guid buildProject;
        private readonly Dictionary<Guid, Guid> boardProjects = [];
        private readonly AgentTestRuntime directorRuntime = new();
        private readonly OperatingStateFixture producerState, directorState;
        public readonly AgentTestRuntime ProducerRuntime = new();
        private AgentTestHost producer = null!, director = null!;
        private readonly Dictionary<string, AgentCoordinationSession> sessions = [];
        public readonly Dictionary<string, CommunicationMessage> Messages = [];
        public readonly Dictionary<string, AskUserRequest> Questions = [];
        public IEnumerable<AgentCoordinationArtifact> Artifacts => sessions.Values.Select(s => s.Turns[0].Artifact!);
        public DeliveryBuildV2 Build = null!;
        public EvaluationSession Evaluation = null!;
        private readonly List<DeliveryBuildV2> priorBuilds = [];
        private readonly List<EvaluationSession> priorEvaluations = [];
        public int? RequestedVersion;
        public int? FixedInLaterDemo;
        private int generation;
        public string Ticket = "";
        public string Assessment = "enhance";
        public bool Invite = true;
        public string Intent = "feedback";
        public bool FailedValidation;
        public bool UnrelatedSender;
        public Point[] Points = [];
        public string[] Retire = [], Affected = [];
        public Edge[] DependencyEdits = [];
        public string? Criterion;
        public int? Replaces;
        public object? FollowUp;
        public bool RequestAdvice;
        private readonly Dictionary<Guid, AgentTestHost> advisors = [];
        public int[] Addressed = [];
        public readonly List<JsonElement> Assessments = [];

        public DemoStudio(FreshTeamSprintPlatform studio, AgentCoordinationParticipant marcus)
        {
            this.studio = studio;
            this.marcus = marcus;
            buildProject = studio.Project;
            boardProjects.Add(studio.Board, studio.Project);
            ceo = studio.Db.CoreOrganizationUsers.Single(u => u.Id == marcus.OrganizationUserId).ReportsToOrganizationUserId!.Value;
            producerState = new OperatingStateFixture(ProducerRuntime);
            directorState = new OperatingStateFixture(directorRuntime);
            directorState.Seed($"video-game-direction:workstream:{studio.Project:N}", new Marcus.GameDirectorOperatingState {
                WorkstreamId = studio.Project, TeamId = studio.Team, BoardId = studio.Board, WorkingTitle = "Tile",
                ProducerEmployeeId = studio.Gabriel.OrganizationUserId, AcceptedVision = new(1, "scope", "Move a tile",
                    studio.PitchId, studio.RevisionId, "scope", chat, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow) });
            studio.Connect(ProducerRuntime, studio.Gabriel);
            studio.ConnectLifecycle(ProducerRuntime);
            studio.Connect(directorRuntime, marcus);
            ProducerRuntime.RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(PlatformCapabilities.TeamRosterReadV2,
                (_, _) => Task.FromResult(new TeamRosterV2Response(studio.Roster, studio.Project)));
            ProducerRuntime.RegisterCapability<ReadWorkstreamRequest, WorkstreamDetail>(PlatformCapabilities.WorkstreamRead, (_, _) =>
                Task.FromResult(new WorkstreamDetail(studio.Project, "Tile", "Play the tile", ["Move the tile"], "prototype", "Approved",
                    marcus.OrganizationUserId, null, null, null, "video-game-production.v2", 8, null, studio.ProfileDigest, 1)));
            foreach (var (runtime, actor) in new[] { (ProducerRuntime, studio.Gabriel), (directorRuntime, marcus) })
            {
                runtime.RegisterCapability<ReadBuildV2Request, IReadOnlyList<DeliveryBuildV2>>(PlatformCapabilities.BuildRead,
                    (r, _) => Task.FromResult<IReadOnlyList<DeliveryBuildV2>>(priorBuilds.Append(Build).Where(b =>
                        (r.BuildId == null || b.Id == r.BuildId) && (r.WorkstreamId == null || b.WorkstreamId == r.WorkstreamId)).ToArray()));
                runtime.RegisterCapability<ReadEvaluationSessionRequest, IReadOnlyList<EvaluationSession>>(PlatformCapabilities.EvaluationRead,
                    (r, _) => Task.FromResult<IReadOnlyList<EvaluationSession>>(priorEvaluations.Append(Evaluation).Where(e =>
                        (r.EvaluationSessionId == null || e.Id == r.EvaluationSessionId) && (r.WorkstreamId == null || e.WorkstreamId == r.WorkstreamId)).ToArray()));
                runtime.RegisterCapability<ReadValidationRequest, IReadOnlyList<DeliveryValidation>>(PlatformCapabilities.ValidationRead,
                    (_, _) => Task.FromResult<IReadOnlyList<DeliveryValidation>>(FailedValidation ? [new(Guid.NewGuid(), studio.Project,
                        Build.Id, "game-test", "Failed", "Interaction did not respond", [], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)] : []));
                runtime.RegisterCapability<StartBoardCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationStartBoard,
                    (r, _) => Task.FromResult(StartSession(r, actor)));
                runtime.RegisterCapability<ReadAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRead,
                    (r, _) => Task.FromResult(sessions.Values.Single(s => s.Id == r.SessionId)));
                runtime.RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond,
                    (r, _) => {
                        var session = sessions.Values.Single(s => s.Id == r.SessionId);
                        Assert.Contains(r.Disposition, new[] { "Completed", "Blocked" });
                        return Task.FromResult(session with { Status = r.Disposition });
                    });
                runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (args, _) => {
                    var msgs = args.GetProperty("messages");
                    var prompt = msgs[0].GetProperty("text").GetString()!;
                    object answer;
                    if (prompt.Contains("Decide whether this exact"))
                        answer = new { Invite, Activity = $"Move the tile in version {generation}.", Question = "How does the input feel?",
                            Limitations = "Keyboard controls only.", Reason = Invite ? "Verified player-facing interaction." : "Routine merge.", AddressedFeedback = Addressed };
                    else if (prompt.Contains("Classify the current message")) answer = new { Kind = Intent, Version = RequestedVersion };
                    else if (prompt.Contains("Assess the CEO"))
                    {
                        Assessments.Add(JsonDocument.Parse(msgs[1].GetProperty("text").GetString()!).RootElement.Clone());
                        answer = new { Disposition = Assessment, Observations = Points, Reason = "The input task covers keyboard timing.",
                            NextStep = Assessment == "pivot" ? "Remove the power-up drops and retain the shared collision work in the next level." :
                                "Check the input timing with the assigned engineer.", Tickets = Ticket.Length > 0 ? new[] { Ticket } : Affected,
                            DraftCriteria = Criterion is null ? [] : new[] { new { Ticket, Criterion } }, Retire, Dependencies = DependencyEdits,
                            ReplacesEarlierFeedback = Replaces, FollowUp, FixedInLaterDemo,
                            CreativeQuestion = RequestAdvice ? "Which player response feels immediate?" : null,
                            TechnicalQuestion = RequestAdvice ? "How should we check input latency?" : null };
                    }
                    else throw new InvalidOperationException(prompt);
                    return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer) });
                });
            }
            directorRuntime.RegisterCapability<CreateCommunicationChat, CommunicationAction>(CommunicationCapabilities.ChatCreate,
                (r, _) => { Assert.Equal(ceo, Assert.Single(r.ParticipantOrganizationUserIds)); return Task.FromResult(new CommunicationAction(true, null, "",
                    new(chat, "Marcus", null, true, true, false, true, DateTimeOffset.UtcNow, [], null, null, 0))); });
            directorRuntime.RegisterCapability<JsonElement, CommunicationMessage>(CommunicationCapabilities.MessageSend, (r, _) => {
                var key = r.GetProperty("idempotencyKey").GetString()!;
                if (!Messages.ContainsKey(key)) Messages[key] = new(Guid.NewGuid(), Messages.Count, chat, marcus.OrganizationUserId, "Marcus",
                    "Agent", r.GetProperty("content").GetString()!, DateTimeOffset.UtcNow);
                return Task.FromResult(Messages[key]);
            });
            directorRuntime.RegisterCapability<AskUserRequest, UserQuestionResponse>(PlatformCapabilities.UserInputRequest, (r, _) => {
                Questions.TryAdd(r.IdempotencyKey, r);
                return Task.FromResult(new UserQuestionResponse(Guid.NewGuid(), r.Prompt, "Pending", [], "", null, null, DateTimeOffset.UtcNow, null));
            });
            NextBuild();
        }

        public void NextBuild()
        {
            if (generation > 0)
            {
                priorBuilds.Add(Build);
                priorEvaluations.Add(Evaluation);
            }
            generation++;
            Addressed = generation == 1 ? [] : [0];
            var sha = new string(generation == 1 ? 'a' : 'b', 40);
            Build = JsonSerializer.Deserialize<DeliveryBuildV2>("{}")! with { Id = Guid.NewGuid(), WorkstreamId = buildProject,
                TeamId = studio.Team, RepositoryId = studio.Repository, Status = "Succeeded", SourceRevision = sha,
                Outputs = [new("index.html", new string('e', 64), 82, "text/html", "web")], Configuration = JsonSerializer.SerializeToElement(new { }),
                Provenance = new("node", "1", "d", "image", JsonSerializer.SerializeToElement(new { }), "lock", ["build"], sha, "manifest", []),
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            var report = JsonSerializer.SerializeToElement(new { observation = "Moved the tile once using the keyboard.", generation });
            Evaluation = new(Guid.NewGuid(), buildProject, Build.Id, "video-game.playtest.v1", report, "team", "Completed", report,
                [new("build", Build.Id, null, sha, "game", "Passed")], 2, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        }
        private AgentCoordinationSession StartSession(StartBoardCoordinationRequest r, AgentCoordinationParticipant sender)
        {
            if (sessions.TryGetValue(r.IdempotencyKey, out var saved)) return saved;
            var target = r.Artifact?.Type == WorkContributions.RequestType ?
                (r.TargetOrganizationUserId == studio.Creative?.OrganizationUserId ? studio.Creative! : studio.Victor) : sender == marcus ? studio.Gabriel : marcus;
            Assert.Equal(target.OrganizationUserId, r.TargetOrganizationUserId);
            Assert.Contains(r.BoardId, boardProjects.Keys);
            var now = DateTimeOffset.UtcNow;
            var a = r.Artifact!;
            return sessions[r.IdempotencyKey] = new(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Guid.Empty, Guid.Empty,
                sender, target, r.Subject, r.Objective, r.SuccessCriteria, "Active", 1, 1, target.OrganizationUserId, false, null, now, now,
                [new(Guid.NewGuid(), 0, sender.OrganizationUserId, "Continue", r.InitialMessage, now,
                    new(a.Type, a.SchemaVersion, a.Key, a.PageOrdinal, a.IsFinalPage, a.Payload, FreshTeamSprintPlatform.Digest(a.Payload.GetRawText())))])
                { SourceKind = "Board", BoardSource = new(r.BoardId), WorkContext = Scope(r.BoardId) };
        }
        private AgentWorkContext Scope(Guid? board = null)
        {
            var selected = board ?? boardProjects.Single(b => b.Value == buildProject).Key;
            return new(studio.Organization, boardProjects[selected], studio.Team, selected, null, null, null,
                boardProjects[selected], null, "video-game-production.v2");
        }

        public async Task AddSecondGameAsync()
        {
            buildProject = Guid.NewGuid();
            var board = Guid.NewGuid();
            boardProjects.Add(board, buildProject);
            studio.Db.Workstreams.Add(new() { Id = buildProject, Name = "Orbit", OrganizationId = studio.Organization,
                AccountableManagerOrganizationUserId = marcus.OrganizationUserId, ProfileKey = "video-game-production.v2", ProfileVersion = 8 });
            studio.Db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = studio.Organization,
                WorkstreamId = buildProject, TeamId = studio.Team, StartsAt = DateTimeOffset.UtcNow });
            studio.Db.WorkBoards.Add(new() { Id = board, OrganizationId = studio.Organization, WorkstreamId = buildProject,
                TeamId = studio.Team, ManagerOrganizationUserId = studio.Gabriel.OrganizationUserId, Name = "Orbit" });
            await studio.Db.SaveChangesAsync();
            directorState.Seed($"video-game-direction:workstream:{buildProject:N}", new Marcus.GameDirectorOperatingState {
                WorkstreamId = buildProject, TeamId = studio.Team, BoardId = board, WorkingTitle = "Orbit",
                ProducerEmployeeId = studio.Gabriel.OrganizationUserId, AcceptedVision = new(1, "scope", "Orbit the moon",
                    Guid.NewGuid(), Guid.NewGuid(), "scope", chat, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow) });
        }

        public Guid Recipient(string key) => sessions.Values.Single(s => s.Turns[0].Artifact?.Key == key).Target.OrganizationUserId;
        private static readonly DateTimeOffset WeeklyDue = new(2020, 1, 3, 9, 0, 0, TimeSpan.Zero);
        public void SetReportingCadence(string cadence) => directorState.Seed("director-ceo-reporting",
            new { ConversationId = chat, Cadence = cadence, Format = "Messages", TimeZone = "UTC", LocalTime = "09:00",
                NextDue = cadence == "Weekly" ? WeeklyDue : (DateTimeOffset?)null });

        public async Task DeliverWeeklyReportAsync()
        {
            var due = WeeklyDue;
            var queue = new FreshTeamPlanningQueue(marcus.OrganizationUserId);
            queue.Connect(directorRuntime, marcus.OrganizationUserId);
            var key = $"director-ceo-report:{due:O}";
            queue.Add(new("Send CEO portfolio update", "Weekly update", WorkPriorities.Medium, due, key, CorrelationId: key));
            var wake = queue.NextWake();
            var result = await director.DeliverEventAsync(PersonalTodoEvents.Available, wake, Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
            Assert.Contains("Completed", queue.Describe());
            Assert.Equal(2, queue.Describe().Split('\n').Length);
        }

        public async Task ReportSetupSprintAsync(Guid sprintId)
        {
            ProducerRuntime.RegisterCapability<ReadManagementIncidents, ManagementIncidentPage>(ProjectHealthCapabilities.Incidents,
                (_, _) => Task.FromResult(new ManagementIncidentPage([], null)));
            new FreshTeamPlanningQueue(studio.Gabriel.OrganizationUserId).Connect(ProducerRuntime, studio.Gabriel.OrganizationUserId);
            new FreshTeamPlanningQueue(marcus.OrganizationUserId).Connect(directorRuntime, marcus.OrganizationUserId);
            SetReportingCadence("Milestones");
            directorState.Seed(Marcus.VideoGameDirectorAgent.PortfolioStateKey, new Marcus.GameDirectorPortfolioIndex {
                Projects = [new($"video-game-direction:workstream:{studio.Project:N}", studio.Project, chat, studio.Team, studio.Board,
                    "Tile", Marcus.GameDirectorPhase.Discovery, DateTimeOffset.UtcNow)] });
            directorRuntime.RegisterCapability<ReadWorkstreamRequest, WorkstreamDetail>(PlatformCapabilities.WorkstreamRead, (r, ct) =>
                ProducerRuntime.CreateContext().Platform.ReadWorkstreamAsync(r, ct));
            producerState.Seed($"game-sprint-review-v2:{studio.Project:N}:{sprintId:N}", new {
                Digest = "setup", Decision = new { NextGoal = "Verify the first keyboard interaction.", DraftAhead = false, KeepDraft = false,
                    RevisitWhen = "After the gameplay check", FeelSummary = "The build tools are ready. The first playable interaction awaits verification.",
                    Actions = Array.Empty<object>() }, Evidence = Array.Empty<object>(), Roles = Array.Empty<string>(), ReviewedAt = DateTimeOffset.UtcNow,
                Basis = "toolchain setup", Outcomes = Array.Empty<object>() });
            ProducerRuntime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead,
                (_, _) => Task.FromResult(new PortfolioResponse([])));
            var hint = new GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, Scope(), "Sprint", sprintId, 2, "work-sprint", "completed",
                JsonSerializer.SerializeToElement(new { }));
            var delivery = await producer.DeliverEventAsync(WorkstreamEventNames.SprintChangedV1, hint, hint.EventId);
            Assert.True(delivery.Succeeded, delivery.Error);
        }

        public async Task<Guid> AcceptedBriefAsync(bool pin = false)
        {
            const string scope = "Build power-ups and shared collision for the tile game.";
            var source = await studio.AddProductionBriefAsync(scope, marcus);
            var packageId = studio.PackageId;
            await studio.ConnectBriefRevisionAsync(ProducerRuntime, directorRuntime, marcus, source.Document);
            if (pin)
            {
                var documents = ProducerRuntime.CreateContext().Platform.Artifacts;
                var original = await documents.CreatePackageAsync(new("Accepted production scope", "video-game.production-planning-input.v1",
                    [new(source.Document, 0, "video-game.production-plan.v1", source.Revision)], "original-demo-inputs"));
                await documents.SubmitPackageAsync(original.Id, "original-demo-submit");
                await directorRuntime.CreateContext().Platform.Artifacts.DecidePackageAsync(original.Id, "original-demo-accept");
                packageId = original.Id;
            }
            var digest = FreshTeamSprintPlatform.Digest(scope);
            producerState.Seed("video-game/producer/portfolio", new Gabriel.ProducerOperatingState {
                AcceptedHandoffs = new Dictionary<Guid, Gabriel.ProducerAcceptedHandoff> { [studio.Project] = new(
                    studio.Project, source.Document, source.Revision, digest, digest, Guid.NewGuid(), packageId, 1, DateTimeOffset.UtcNow) } });
            studio.ConnectDecisions(ProducerRuntime, studio.Gabriel);
            studio.ConnectDecisions(directorRuntime, marcus);
            return source.Document;
        }

        public async Task<(WorkItem Drop, WorkItem Collision, WorkItem Level)> BacklogAsync()
        {
            var work = ProducerRuntime.CreateContext().Platform.Work;
            Task<WorkItem> Create(string title, string kind, string type, Guid? parent, params Guid[] deps) =>
                work.CreateItemAsync(new(studio.Board, title, title, kind, WorkPriorities.High, null, parent, null, "seed-demo:" + title) {
                    TypeKey = type, Planning = new WorkItemPlanningSpecification([title], [title + " works."]) { DependencyItemIds = deps } });
            var epic = await Create("Arcade gameplay", "Epic", "video-game.milestone.v1", null);
            var story = await Create("Player interaction", "Story", "video-game.feature.v1", epic.Id);
            var collision = await Create("Shared collision", "Task", "video-game.task.v1", story.Id);
            var powerUps = await Create("Power-ups", "Epic", "video-game.milestone.v1", null);
            var pickups = await Create("Collectible pickups", "Story", "video-game.feature.v1", powerUps.Id);
            var drop = await Create("Power-up drops", "Task", "video-game.task.v1", pickups.Id, collision.Id);
            var level = await Create("Next level", "Task", "video-game.task.v1", story.Id, drop.Id);
            return (drop, collision, level);
        }

        public async Task DecisionAsync(Guid id)
        {
            var result = await producer.DeliverEventAsync(WorkstreamEventNames.DecisionDecidedV1,
                new GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, Scope(), "Decision", id, 2,
                    "video-game.management-direction.v1", "decided", JsonSerializer.SerializeToElement(new { })), Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task BriefAcceptedAsync(Guid revision)
        {
            var result = await producer.DeliverEventAsync(WorkstreamEventNames.ArtifactRevisionDecidedV1,
                new GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, Scope(), "ArtifactRevision", revision, 2,
                    "video-game.production-plan.v1", "accepted", JsonSerializer.SerializeToElement(new { })), Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task RequestedAsync(Guid id)
        {
            var result = await director.DeliverEventAsync(WorkstreamEventNames.DecisionRequestedV1,
                new GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, Scope(), "Decision", id, 1,
                    "video-game.management-direction.v1", "requested", JsonSerializer.SerializeToElement(new { })), Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
        }
        public async Task StartAsync()
        {
            async Task<AgentTestHost> Host(ICSweetAgent agent, AgentCoordinationParticipant actor, Guid manager, AgentTestRuntime runtime)
            {
                var host = new AgentTestHost(agent, runtime, new(actor.OrganizationUserId.ToString(), actor.DisplayName, null, actor.Role,
                    null, [], null, manager.ToString(), null), studio.Organization.ToString(), actor.AgentInstallationId.ToString());
                var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid()),
                    ["llmModel"] = JsonSerializer.SerializeToElement("fixture") };
                var result = await host.ApplyConfigurationAsync(new(actor.AgentInstallationId, "1", settings, settings.Keys.ToArray(), 1, "fixture"));
                Assert.True(result.Succeeded, result.Error);
                return host;
            }
            producer = await Host(new Gabriel.SpecialistAgent(), studio.Gabriel, marcus.OrganizationUserId, ProducerRuntime);
            director = await Host(new Marcus.VideoGameDirectorAgent(), marcus, ceo, directorRuntime);
            if (studio.Creative != null)
                foreach (var actor in new[] { studio.Creative, studio.Victor })
                {
                    var runtime = new AgentTestRuntime();
                    _ = new OperatingStateFixture(runtime);
                    studio.Connect(runtime, actor);
                    runtime.RegisterCapability<JsonElement, object>(PlatformCapabilities.LlmChatStream, (_, _) => Task.FromResult<object>(
                        new { text = JsonSerializer.Serialize(new WorkContributionAnswer(actor == studio.Victor ?
                            "Measure input latency independently." : "Preserve the sense of immediate response.", "Tune the first frame.", "Play the revised tile.")) }));
                    runtime.RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond, (r, _) =>
                    {
                        var original = sessions.Single(s => s.Value.Id == r.SessionId);
                        var a = Assert.IsType<AgentCoordinationArtifactSubmission>(r.Artifact);
                        var turn = new AgentCoordinationTurn(Guid.NewGuid(), 1, actor.OrganizationUserId, r.Disposition, r.Content,
                            DateTimeOffset.UtcNow, new(a.Type, a.SchemaVersion, a.Key, a.PageOrdinal, a.IsFinalPage, a.Payload, FreshTeamSprintPlatform.Digest(a.Payload.GetRawText())));
                        return Task.FromResult(sessions[original.Key] = original.Value with { Turns = [original.Value.Turns[0], turn] });
                    });
                    advisors[actor.OrganizationUserId] = await Host(actor == studio.Victor ?
                        new Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent() :
                        new Creative::CSweet.Agent.CreativeDirector.VideoGame.VideoGameCreativeDirectorAgent(), actor, marcus.OrganizationUserId, runtime);
                }
        }
        public async Task DeliverAdviceAsync(AgentCoordinationParticipant actor)
        {
            var key = sessions.Single(s => s.Value.Target == actor && s.Value.Turns[0].Artifact!.Key.StartsWith("demo-advice:")).Key;
            var session = sessions[key];
            var result = await advisors[actor.OrganizationUserId].DeliverCoordinationTurnAsync(new(session.Id, 1, 1, session.Subject, session.Objective,
                session.SuccessCriteria, actor, studio.Gabriel, false, session.Turns) { BoardSource = session.BoardSource, SourceKind = "Board", WorkContext = Scope() }, session.Id);
            Assert.True(result.Succeeded, result.Error);
            var answer = sessions[key];
            Assert.Equal(WorkContributions.AnswerType, answer.Turns.Last().Artifact!.Type);
            result = await producer.DeliverCoordinationTurnAsync(new(session.Id, 2, 2, session.Subject, session.Objective,
                session.SuccessCriteria, studio.Gabriel, actor, true, answer.Turns) { BoardSource = session.BoardSource, SourceKind = "Board", WorkContext = Scope() }, session.Id);
            Assert.True(result.Succeeded, result.Error);
            await DeliverAsync(Assessed);
        }
        public void UseRepositorySite(string? invalid = null)
        {
            var build = Build;
            var run = new PipelineRunSummary(Guid.NewGuid(), build.RepositoryId,
                invalid == "stale" ? new string('c', 40) : build.SourceRevision,
                "Release", invalid == "failed" ? "Failed" : "Succeeded", build.Id, null, build.CreatedAt);
            var site = new EnvironmentDeployment(build.RepositoryId, invalid == "redeployed" ? Guid.NewGuid() : build.Id,
                build.SourceRevision, new string('e', 64), 1, "/test");
            var snapshot = new ProjectPipelineSnapshot(build.WorkstreamId,
                [new PipelineDefinition(invalid == "unrelated" ? Guid.NewGuid() : build.RepositoryId, 1, "Active", null,
                    "site") { Execution = new() }], [run], site, null, null, 0);
            foreach (var runtime in new[] { ProducerRuntime, directorRuntime })
            {
                runtime.RegisterCapability<ReadBuildV2Request, IReadOnlyList<DeliveryBuildV2>>(PlatformCapabilities.BuildRead,
                    (_, _) => Task.FromResult<IReadOnlyList<DeliveryBuildV2>>([]));
                runtime.RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read,
                    (_, _) => Task.FromResult(snapshot));
            }
        }

        public async Task PublishAsync()
        {
            var result = await producer.DeliverEventAsync(WorkstreamEventNames.EvaluationCompletedV1,
                new GenericResourceEvent(Evaluation.Id, DateTimeOffset.UtcNow, Scope(), "evaluation", Evaluation.Id, 2,
                    Evaluation.TypeKey, "completed", Evaluation.Report), Evaluation.Id);
            Assert.True(result.Succeeded, result.Error);
        }

        public async Task BuildFirstPlayableAsync()
        {
            var sha = Build.SourceRevision;
            var candidate = new WorkDeliveryCandidate(new string('a', 64), 1,
                [new(studio.Repository, "release", "main", sha, sha, sha)], []);
            var stage = JsonSerializer.Deserialize<WorkStageExecutionResponse>("{}")! with { Id = Guid.NewGuid(),
                AgentInstallationId = studio.Victor.AgentInstallationId, OrganizationUserId = studio.Victor.OrganizationUserId, StageKey = "build-readiness" };
            var execution = JsonSerializer.Deserialize<WorkDeliveryExecutionResponse>("{}")! with { Id = Guid.NewGuid(), Scope = "Release",
                CurrentStageKey = stage.StageKey, Candidate = candidate, Stages = [stage] };
            var spec = new WorkDeliveryBuildSpecification(Guid.NewGuid(), Guid.NewGuid(), "package", "browser", JsonSerializer.SerializeToElement(new { }));
            var plan = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with { Id = Guid.NewGuid(), WorkstreamId = studio.Project,
                Status = "Active", ScopeRevision = 1, Executions = [execution], Branches = [new(studio.Repository, "Release", null, "release", "main") { Build = spec }] };
            var requests = new List<DeliveryBuildV2>();
            var runtime = new AgentTestRuntime();
            runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]));
            runtime.RegisterCapability<RequestBuildV2Request, DeliveryBuildV2>(PlatformCapabilities.BuildRequest, (r, _) =>
            {
                var pending = Build with { Id = Guid.NewGuid(), WorkstreamId = r.WorkstreamId, RepositoryId = r.RepositoryId,
                    SourceRevision = r.SourceRevision, ToolchainDefinitionId = r.ToolchainDefinitionId, ProviderInstallationId = r.ProviderInstallationId,
                    RecipeKey = r.RecipeKey, TargetKey = r.TargetKey, Configuration = r.Configuration, Status = "Queued", Outputs = [], Provenance = null };
                requests.Add(pending);
                return Task.FromResult(pending);
            });
            var assignment = new WorkExecutionAssignment(execution.Id, stage.Id, Guid.NewGuid(), studio.Organization, studio.Project, studio.Board,
                null, "Release", plan.Id, 1, null, null, 1, "Release", null, stage.StageKey, 0, 1, DateTimeOffset.UtcNow.AddHours(1),
                "Build the first playable", spec.Configuration, spec.Configuration, [], [], candidate) {
                OrganizationUserId = studio.Victor.OrganizationUserId, AgentInstallationId = studio.Victor.AgentInstallationId,
                PlanningRevision = 1, PermittedOutcomes = ["approved", "changes_requested", "awaiting-build"] };
            var host = new AgentTestHost(new Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent(), runtime,
                businessId: studio.Organization.ToString(), installationId: studio.Victor.AgentInstallationId.ToString());
            var response = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(response.Succeeded, response.Error);
            var outcome = response.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Assert.Equal("awaiting-build", outcome.OutcomeCode);
            var queued = Assert.Single(requests);
            Assert.Contains(queued.Id, outcome.Output.Deserialize<WorkDeliveryBuildPending>(JsonSerializerOptions.Web)!.BuildIds);
            Assert.Equal(sha, queued.SourceRevision);
            Build = queued with { Status = "Succeeded", Outputs = Build.Outputs, Provenance = Build.Provenance };
            Evaluation = Evaluation with { BuildId = queued.Id, Evidence = [new("build", queued.Id, null, sha, "game", "Passed")] };
        }
        public async Task DeliverAsync(string type)
        {
            var session = sessions.Values.Last(s => s.Turns[0].Artifact!.Type == type);
            var host = session.Target == marcus ? director : producer;
            var result = await host.DeliverCoordinationTurnAsync(new(session.Id, 1, 1, session.Subject, session.Objective,
                session.SuccessCriteria, session.Target, UnrelatedSender ? studio.Victor : session.Initiator, false, session.Turns)
                { BoardSource = session.BoardSource, SourceKind = "Board", WorkContext = session.WorkContext }, session.Id);
            Assert.True(result.Succeeded, result.Error);
        }
        public Task<Guid> ReplyAsync(string words, Guid? message = null, AskUserRequest? question = null) =>
            ChatAsync($"Decision: {(question ?? Questions.Values.Last()).Prompt}\nAnswer: {words}", message);

        public async Task<Guid> ChatAsync(string words, Guid? message = null)
        {
            var id = message ?? Guid.NewGuid();
            var incoming = new CommunicationMessageReceivedEvent(Guid.NewGuid(), chat.ToString(), ceo.ToString(),
                words,
                new Dictionary<string,string> { [CommunicationMessageContextKeys.SenderOrganizationUserId] = ceo.ToString() },
                id, 1, id);
            var result = await director.DeliverEventAsync(CommunicationEvents.MessageReceived, incoming, id);
            Assert.True(result.Succeeded, result.Error);
            return id;
        }
    }
}
