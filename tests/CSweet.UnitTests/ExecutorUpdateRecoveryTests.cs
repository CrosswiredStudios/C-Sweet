using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class ExecutorUpdateRecoveryTests
{
    [Theory]
    [InlineData("invalid", true)]
    [InlineData("decision", false)]
    [InlineData("evidence", false)]
    [InlineData("approval", false)]
    [InlineData("rejection", false)]
    [InlineData("verification", false)]
    [InlineData("other-error", false)]
    [InlineData("extra-diagnostic", false)]
    public void Response_recovery_requires_an_isolated_processing_failure(string scenario, bool expected)
    {
        var message = scenario == "decision" ? W.WorkExecutionDiagnostics.DecisionRequired : "Invalid response.";
        var fields = new Dictionary<string, object>
        {
            ["reviewProcessingError"] = message,
            ["reviewProcessingFailure"] = scenario == "other-error" ? "permission-denied" : "invalid-review-response"
        };
        if (scenario == "approval") fields["approved"] = true;
        if (scenario == "verification") fields["verificationRequest"] = new { criterionNumber = 1 };
        var outcome = new W.WorkExecutionOutcomeV1(Guid.NewGuid(), Guid.NewGuid(),
            W.WorkExecutionDispositions.Blocked, scenario == "rejection" ? "rejected" : "blocked", message,
            System.Text.Json.JsonSerializer.SerializeToElement(fields),
            scenario == "evidence" ? [new("commit", "Candidate", new string('a', 40))] : [],
            scenario == "extra-diagnostic" ? [message, "Open defect"] : [message]);
        Assert.Equal(expected, WorkOrchestrator.IsReviewResponseFailure(outcome));
        Assert.False(WorkOrchestrator.IsReviewResponseFailure(outcome, legacy: true));
    }

    [Theory]
    [InlineData("com.csweet.video-game-technical-director", "6.15.42", "6.15.43", true)]
    [InlineData("com.csweet.video-game-technical-director", "6.15.42", "6.15.43-rc.1", false)]
    [InlineData("com.csweet.video-game-technical-director", "6.15.43", "6.15.44", false)]
    [InlineData("com.csweet.video-game-technical-director", "6.15.42", "bad-version", false)]
    [InlineData("external.review", "6.15.42", "6.15.43", false)]
    public void Legacy_review_repair_requires_the_exact_package_crossing_its_fixed_release(
        string id, string prior, string installed, bool expected)
    {
        var repair = CSweet.Infrastructure.Profiles.BuiltInProfiles.Repairs.ReviewCompaction;
        Assert.Equal(expected, repair.AppliesTo(id, installed, prior));
    }

    [Theory]
    [InlineData("specialist-execution", false, true)]
    [InlineData("specialist-execution", true, false)]
    [InlineData("technical-review", false, false)]
    public void Legacy_proof_recovery_requires_an_isolated_developer_diagnostic(string stageKey, bool productFinding, bool expected)
    {
        const string summary = "Verifier - [application-validation-failed] regression R1.2 exited -1: The negative control must fail with the named behavioral assertion. A green control or an unrelated exit is insufficient.";
        string[] diagnostics = productFinding ? [summary, "The submitted game fails to initialize."] : [summary];
        var stage = new WorkStageExecution { StageKey = stageKey };
        var outcome = new CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1(Guid.NewGuid(), Guid.NewGuid(),
            CSweet.WorkManagement.Contracts.WorkExecutionDispositions.Blocked, "blocked", summary,
            System.Text.Json.JsonSerializer.SerializeToElement(new { }), [], diagnostics);
        stage.Attempts.Add(new() { Attempt = 1, ResultJson = System.Text.Json.JsonSerializer.Serialize(outcome, System.Text.Json.JsonSerializerOptions.Web) });
        Assert.Equal(expected, WorkOrchestrator.IsPackageRecoverable(stage));
    }

    [Theory]
    [InlineData("specialist-execution", "The MCP service rejected the request: Internal Server Error", true)]
    [InlineData("specialist-execution", "The MCP service rejected the request: Forbidden", false)]
    [InlineData("technical-review", "The MCP service rejected the request: Internal Server Error", false)]
    public void Package_recovery_does_not_generalize_a_transport_failure_to_other_errors_or_review_stages(string stageKey, string summary, bool expected)
    {
        var stage = new WorkStageExecution { StageKey = stageKey };
        stage.Attempts.Add(new() { Attempt = 1, ResultJson = System.Text.Json.JsonSerializer.Serialize(
            new CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1(Guid.NewGuid(), Guid.NewGuid(),
                CSweet.WorkManagement.Contracts.WorkExecutionDispositions.Blocked, "blocked", summary,
                System.Text.Json.JsonSerializer.SerializeToElement(new { }), [], []), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) });
        Assert.Equal(expected, WorkOrchestrator.IsPackageRecoverable(stage));
    }
    [Theory]
    [InlineData("updated", true)] [InlineData("same-version", false)]
    [InlineData("downgrade", false)] [InlineData("malformed-telemetry", false)]
    [InlineData("wrong-tenant", false)] [InlineData("disabled", false)]
    [InlineData("configuration-pending", false)] [InlineData("exhausted", true)]
    [InlineData("retryable-transport", true)]
    [InlineData("legacy-repository-lock", true)] [InlineData("legacy-other-conflict", false)]
    [InlineData("image-unrelated", false)]
    [InlineData("image-upgraded", true)] [InlineData("image-old-package", false)]
    [InlineData("image-product", false)] [InlineData("image-other-installation", false)]
    [InlineData("image-failed-check", false)] [InlineData("image-other-build", false)]
    [InlineData("idle-next-start", true)] [InlineData("old-runtime-next-start", false)]
    [InlineData("product-finding", false)] [InlineData("paused", false)]
    [InlineData("cancelled-ticket", false)] [InlineData("updated-before-failure", false)]
    public async Task Only_a_verified_new_executor_recovers_a_known_infrastructure_failure(string scenario, bool recovers)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = DateTimeOffset.UtcNow;
        var org = Guid.NewGuid();
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), Version = scenario switch {
            "same-version" => "5.4.10", "downgrade" => "5.4.9", _ => "5.4.11" } };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), PackageVersion = package,
            BusinessId = (scenario == "wrong-tenant" ? Guid.NewGuid() : org).ToString(),
            UpdatedAt = scenario == "updated-before-failure" ? now.AddHours(-2) : now,
            IsEnabled = scenario != "disabled", ConfigurationSyncStatus = scenario == "configuration-pending"
                ? AgentConfigurationSyncStatus.Restarting : scenario is "idle-next-start" or "old-runtime-next-start"
                    ? AgentConfigurationSyncStatus.PendingNextStart : AgentConfigurationSyncStatus.Current };
        if (scenario == "old-runtime-next-start")
        {
            var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation.Id };
            runtime.TransitionTo(AgentRuntimeStatus.Starting, now);
            runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, now);
            runtime.TransitionTo(AgentRuntimeStatus.Running, now);
            db.AgentRuntimeInstances.Add(runtime);
        }
        var execution = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org,
            BoardId = Guid.NewGuid(), Status = scenario == "paused" ? WorkSprintExecutionStatus.Paused : WorkSprintExecutionStatus.Active };
        var ticket = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, AssignmentRevision = 7,
            Status = scenario == "cancelled-ticket" ? WorkTaskStatus.Cancelled : WorkTaskStatus.Failed,
            BlockReason = "failure", WaitingReason = "failure", ClaimEventId = Guid.NewGuid(), ClaimExpiresAt = now.AddHours(1) };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItem = ticket, WorkItemId = ticket.Id,
            SprintExecution = execution, CurrentStageKey = "quality", Status = WorkItemExecutionStatus.Failed };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = item,
            StageKey = "quality", AgentInstallationId = installation.Id,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, Status = WorkStageExecutionStatus.Failed,
            LastError = scenario == "product-finding" ? "Required browser assertion failed." :
                scenario == "retryable-transport" ? "agent-failure:v1;code=runtime.transport;retryable=true" :
                "The QA compute operation is unavailable or its generation changed." };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), AgentWorkItemId = Guid.NewGuid(),
            Attempt = 38, Status = WorkExecutionAttemptStatus.Failed, CompletedAt = now.AddMinutes(-5),
            ResultJson = "{\"checkpoint\":\"retained\"}" };
        if (scenario.StartsWith("legacy-", StringComparison.Ordinal))
        {
            var message = scenario == "legacy-repository-lock"
                ? "Another trusted integration is using this repository; retry after it completes." : "The workspace assignment changed.";
            var reason = "QA could not invoke git.workspace.inspect.v2 (Conflict): " + System.Text.Json.JsonSerializer.Serialize(
                new { code = "Conflict", error = $"workspace.operation_failed: {message} Next step: inspect the diagnostic." });
            stage.StageType = WorkOrchestrationStageType.AgentExecution;
            stage.LastError = reason;
            attempt.ResultJson = System.Text.Json.JsonSerializer.Serialize(new CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1(
                stage.Id, attempt.Id, "Blocked", "blocked", reason, System.Text.Json.JsonSerializer.SerializeToElement(new { qaProcessingError = reason }), [], [reason]));
        }
        if (scenario.StartsWith("image-", StringComparison.Ordinal))
        {
            const string url = "http://127.0.0.1:51234/qa-card.png";
            const string console = "Failed to load resource: the server responded with a status of 404 (Not Found)";
            const string reason = "C-Sweet QA report validation exhausted three corrections. No QA verdict was accepted. Escalate this report-processing issue to management for code correction. The exact web build failed browser checks. Browser error: HTTP 404: " + url + "; Browser error: " + console + ". Report the unresolved evidence in a nonpassing QA report.";
            package.AgentId = scenario == "image-unrelated" ? "external.qa" : "com.csweet.video-game-qa";
            package.Version = scenario == "image-old-package" ? "5.10.7" : "5.10.8";
            stage.StageType = WorkOrchestrationStageType.AgentExecution; stage.LastError = reason;
            attempt.ResultJson = System.Text.Json.JsonSerializer.Serialize(new CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1(
                stage.Id, attempt.Id, "Blocked", "blocked", reason, System.Text.Json.JsonSerializer.SerializeToElement(new { qaProcessingError = reason }), [], [reason]));
            var script = scenario == "image-product" ? "await page.goto(origin);" : "const img = document.createElement('img'); img.src = '/qa-card.png';";
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script)));
            db.PluginOperationalStates.Add(new() { Id = Guid.NewGuid(), OrganizationId = org,
                AgentInstallationId = scenario == "image-other-installation" ? Guid.NewGuid() : installation.Id,
                Kind = "agent-operating-state", ExternalKey = $"qa-checks:{stage.Id:N}:source:local",
                PayloadJson = System.Text.Json.JsonSerializer.Serialize(new { schemaId = "video-game.qa-interactions.v1",
                    payload = new { Identity = "source", Complete = true, Commit = "commit", Script = script, BuildSha256 = "build",
                        Report = new { Passed = false, ScriptError = (string?)null, ScriptSha256 = hash, SourceCommitSha = "commit",
                            BuildSha256 = scenario == "image-other-build" ? "another" : "build", Errors = new[] { "HTTP 404: " + url, console },
                            Checks = new[] { new { Satisfied = scenario != "image-failed-check", Kind = "assertion", Evidence = url } } } } }) });
        }
        var retainedResult = attempt.ResultJson;
        stage.Attempts.Add(attempt); item.Stages.Add(stage); execution.Items.Add(item);
        var completedReview = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "technical-review",
            Status = WorkStageExecutionStatus.Completed, LastSummary = "Approved integrated Story commit" };
        item.Stages.Add(completedReview);
        db.AddRange(execution, installation, new AgentRunLog { Id = Guid.NewGuid(),
            AgentInstallationId = installation.Id, AgentWorkItemId = attempt.AgentWorkItemId,
            AgentPackageVersion = scenario == "malformed-telemetry" ? "legacy" : "5.4.10", StartedAt = now.AddMinutes(-10) });
        await db.SaveChangesAsync();
        var policy = new WorkOrchestrationPolicyRevision();
        policy.Stages.Add(new() { Key = "quality", MaximumAttempts = scenario == "exhausted" ? 1 : 5 });
        var orchestrator = new WorkOrchestrator(db, null!, null!, null!, [], TimeProvider.System, null!);
        await orchestrator.RecoverUpdatedExecutorsAsync(execution, policy, now, default);
        await db.SaveChangesAsync();
        Assert.Equal(recovers ? WorkStageExecutionStatus.Pending : WorkStageExecutionStatus.Failed, stage.Status);
        Assert.Equal(recovers ? 1 : 0, await db.WorkOrchestrationEvents.CountAsync());
        Assert.Equal(7, ticket.AssignmentRevision);
        Assert.Equal(retainedResult, attempt.ResultJson);
        Assert.Equal(WorkStageExecutionStatus.Completed, completedReview.Status);
        Assert.Single(stage.Attempts);
        if (!recovers) return;
        Assert.Equal(WorkTaskStatus.Ready, ticket.Status); Assert.Null(ticket.BlockReason);
        Assert.Null(ticket.ClaimEventId); Assert.Null(ticket.ClaimExpiresAt);
        // Repeated discovery and a repeated failure on the same attempt cannot spend another retry.
        stage.Status = WorkStageExecutionStatus.Failed; ticket.Status = WorkTaskStatus.Failed;
        await orchestrator.RecoverUpdatedExecutorsAsync(execution, policy, now.AddMinutes(1), default);
        await db.SaveChangesAsync();
        Assert.Equal(WorkStageExecutionStatus.Failed, stage.Status);
        Assert.Single(await db.WorkOrchestrationEvents.ToListAsync());
    }
}
