using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class AgentTicketFeedbackTests
{
    private const string Error = "agent-failure:v1;code=runtime.transport;exceptionType=IOException;diagnosticId=one";

    [Theory]
    [InlineData("workload-process-limit-observed", "couldn’t start more tasks")]
    [InlineData("workload-memory-limit-exceeded", "reached its memory limit")]
    [InlineData("process-exited", "reported that it ran out of memory")]
    public async Task Interruption_comments_distinguish_observations_without_disclosing_output(string code, string expected)
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = owner.AgentInstallationId!.Value,
            ResourceFailureCode = ExecutionBrokerSessionRunner.ResourceFailure(134, code),
            LogExcerpt = """{"log":"confidential.Out of memory."}""" };
        runtime.TransitionTo(AgentRuntimeStatus.Failed, now, "The isolated guest workload exited (process-exited, exit 134).");
        var attempt = new AgentWorkAttempt { RuntimeInstance = runtime, RuntimeInstanceId = runtime.Id, Attempt = 1,
            AgentWorkItemId = Guid.NewGuid(), LastConfirmedAt = now, LeaseExpiresAt = now.AddMinutes(3) };
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, runtime.AgentInstallationId,
            "abort", "The prior runtime lease expired.", false, now, default,
            evidence: AgentTicketFeedback.FailureEvidence.From(attempt, 2));
        await db.SaveChangesAsync();
        var body = Assert.Single(db.WorkItemComments).Body;
        Assert.Contains(expected, body);
        Assert.DoesNotContain("confidential", body);
        Assert.DoesNotContain("confidential", Assert.Single(db.WorkItemActivities).DataJson);
        Assert.DoesNotContain("automatically", body);
        Assert.DoesNotContain("saved copy", body);
        Assert.DoesNotContain("heartbeat", body);
        Assert.DoesNotContain(runtime.Id.ToString(), body);
        if (code != "workload-memory-limit-exceeded") Assert.DoesNotContain("reached its memory limit", body);
    }

    [Theory]
    [InlineData("The runtime assignment lease expired.", "{}", AgentTicketFeedback.Interruption.LostAssignment)]
    [InlineData("Runtime destroy requested.", "{}", AgentTicketFeedback.Interruption.Cancelled)]
    [InlineData("The isolated guest workload exited (process-exited, exit 134).", "{broken", AgentTicketFeedback.Interruption.ProgramStopped)]
    [InlineData("The isolated guest workload exited (process-exited, exit 134).", "{\"log\":123}", AgentTicketFeedback.Interruption.ProgramStopped)]
    [InlineData("The isolated guest workload exited (process-exited, exit 1).", "{\"log\":\"Out of memory.\"}", AgentTicketFeedback.Interruption.ProgramStopped)]
    [InlineData("Other failure", "{\"log\":\"workload-memory-limit-exceeded\"}", AgentTicketFeedback.Interruption.ProgramStopped)]
    public void Only_matching_evidence_explains_the_interruption(string reason, string excerpt, AgentTicketFeedback.Interruption expected)
    {
        var runtime = new AgentRuntimeInstance { LogExcerpt = excerpt };
        var attempt = new AgentWorkAttempt { RuntimeInstance = runtime };
        Assert.Equal(AgentTicketFeedback.Interruption.MissingUpdate, AgentTicketFeedback.FailureEvidence.From(attempt, null).Cause);
        runtime.TransitionTo(AgentRuntimeStatus.Failed, DateTimeOffset.UtcNow, reason);
        Assert.Equal(expected, AgentTicketFeedback.FailureEvidence.From(attempt, null).Cause);
        runtime.Events.Add(new() { Reason = AgentRuntimeStartupCleanupService.RestartCleanupReason });
        Assert.Equal(AgentTicketFeedback.Interruption.Restart, AgentTicketFeedback.FailureEvidence.From(attempt, null).Cause);
        Assert.Null(ExecutionBrokerSessionRunner.ResourceFailure(0, "workload-process-limit-observed"));
        Assert.Null(ExecutionBrokerSessionRunner.ResourceFailure(134, "out-of-memory"));
    }

    [Theory]
    [InlineData("platform.capability.validation_failed", "input", "work.item.estimate")]
    [InlineData("platform.capability.conflict", "conflicting state", "work.item.comment")]
    public void IntegrationFailuresNameTheOperationAndRequiredReconciliation(string code, string expected, string capability)
    {
        var sentence = AgentTicketFeedback.FailureSentence($"agent-failure:v1;code={code};capability={capability};diagnosticId=example");
        Assert.Contains(expected, sentence); Assert.Contains(capability, sentence);
        Assert.DoesNotContain("execution stopped unexpectedly", sentence);
    }

    [Theory]
    [InlineData("npm run verify -- --token private-value", "npm run verify -- --token private-value")]
    [InlineData("npm run build", "npm run verify:visual-loop")]
    public void TimeoutFeedbackOmitsUnsafeOrUnmatchedCommandText(string command, string actualOperation)
    {
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(actualOperation)));
        var sentence = AgentTicketFeedback.FailureSentence(
            $"agent-failure:v1;code=workspace.command.timeout;retryable=true;operation={digest};command={command}");
        Assert.Contains("The command name is unavailable for this attempt.", sentence);
        Assert.DoesNotContain(command, sentence);
    }

    [Theory]
    [InlineData("development.progress")]
    [InlineData("development.infrastructure")]
    [InlineData("runtime.lease_renewal")]
    public async Task Development_checkpoints_respect_bounded_platform_retry_without_repeated_issue_escalation(string code)
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        var error = $"agent-failure:v1;code={code};retryable=true";
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
                "checkpoint-" + attempt, error, true, now.AddMinutes(attempt), default));
            await db.SaveChangesAsync();
        }
        Assert.Equal(WorkTaskStatus.Running, ticket.Status);
        Assert.Empty(db.CoreConversationMessages);
        Assert.All(db.WorkItemComments, comment => Assert.DoesNotContain("stopped unexpectedly", comment.Body));
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "checkpoint-exhausted", error, false, now.AddMinutes(4), default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
    }

    [Fact]
    public async Task Ticket19_renewal_failure_discloses_only_the_verified_checkpoint_and_next_action()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        var installation = owner.AgentInstallationId!.Value;
        db.SourceControlWorkspaces.Add(new() { Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId,
            WorkItemId = ticket.Id, AssignmentRevision = ticket.AssignmentRevision, AgentInstallationId = installation,
            CheckpointAt = now, CheckpointDigest = new string('a', 40) });
        await db.SaveChangesAsync();
        const string error = "agent-failure:v1;code=runtime.lease_renewal;retryable=true;httpStatus=500;exceptionMessage=secret";
        for (var i = 0; i < 2; i++)
        {
            await AgentTicketFeedback.RecordFailureAsync(db, ticket, installation, "same-work", error, true, now, default);
            await db.SaveChangesAsync();
        }
        var body = Assert.Single(db.WorkItemComments).Body;
        Assert.Contains("couldn’t confirm", body);
        Assert.Contains("try again automatically", body);
        Assert.Contains("saved copy", body);
        Assert.DoesNotContain("HTTP", body);
        Assert.DoesNotContain("aaaaaaaaaaaa", body);
        Assert.DoesNotContain("secret", body);
        var activity = Assert.Single(db.WorkItemActivities.Where(a => a.EventType == "agent.ticket.failed"));
        Assert.Contains("\"httpStatus\":500", activity.DataJson);
        Assert.Contains(new string('a', 40), activity.DataJson);
        Assert.DoesNotContain("secret", activity.DataJson);
    }

    [Fact]
    public async Task Repeated_lease_expiry_uses_bounded_recovery_before_blocking()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
                $"runtime-{attempt}", "The prior runtime lease expired.", true, now.AddMinutes(attempt), default));
            await db.SaveChangesAsync();
            Assert.Equal(WorkTaskStatus.Running, ticket.Status);
        }
        Assert.Empty(db.CoreConversationMessages);
        Assert.All(db.WorkItemComments, comment => Assert.DoesNotContain("blocked the ticket", comment.Body));
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "runtime-exhausted", "The prior runtime lease expired.", false, now.AddMinutes(3), default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
        Assert.Single(db.CoreConversationMessages);
    }

    [Fact]
    public async Task ExpiredAttemptShowsEvidenceAndRecoveryClaimSupersedesItsFailureIdempotently()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        var workId = Guid.NewGuid(); var runtimeId = Guid.NewGuid();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "expired-one", "The prior runtime lease expired.", true, now, default,
            evidence: new(workId, 1, runtimeId, now.AddMinutes(-3), now, AgentTicketFeedback.Interruption.Cancelled, 2));
        await db.SaveChangesAsync();
        var failure = Assert.Single(db.WorkItemComments);
        Assert.Equal("Attempt 2 stopped. C-Sweet ended this run without recording a reason. C-Sweet will try again automatically.", failure.Body);
        var activity = Assert.Single(db.WorkItemActivities);
        Assert.Contains(workId.ToString("D"), activity.DataJson);
        Assert.Contains(runtimeId.ToString("D"), activity.DataJson);
        Assert.Contains("lastHeartbeatAt", activity.DataJson);
        Assert.Contains("leaseExpiresAt", activity.DataJson);
        Assert.DoesNotContain("needs attention before", failure.Body);
        await AgentTicketFeedback.RecordRecoveryAsync(db, ticket, owner.AgentInstallationId.Value, Guid.NewGuid(), now.AddMinutes(1), default);
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordRecoveryAsync(db, ticket, owner.AgentInstallationId.Value, Guid.NewGuid(), now.AddMinutes(2), default);
        await db.SaveChangesAsync();
        var recovery = Assert.Single(db.WorkItemComments.Where(x => x.Kind == "agent.recovery"));
        Assert.Contains("started working", recovery.Body);
        Assert.DoesNotContain("complete", recovery.Body);
        Assert.Equal(2, await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == CSweet.Contracts.Realtime.AppRealtimeEvents.WorkBoardChanged));
    }

    [Fact]
    public async Task OrchestratedRetryClaimClearsCurrentErrorAndPostsRecoveryWhilePreservingHistory()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        ticket.Board!.Kind = WorkBoardKind.Standard;
        var now = DateTimeOffset.UtcNow;
        var policy = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), BoardId = ticket.BoardId!.Value,
            OrganizationId = ticket.OrganizationId, Stages = [new() { Id = Guid.NewGuid(), Key = "specialist" }] };
        var sprint = new WorkSprintExecution { Id = Guid.NewGuid(), BoardId = ticket.BoardId.Value,
            OrganizationId = ticket.OrganizationId, PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItem = ticket, SprintExecution = sprint, CurrentStageKey = "specialist" };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = item, StageKey = "specialist",
            Status = WorkStageExecutionStatus.Dispatching, AgentInstallationId = owner.AgentInstallationId,
            LastError = "The prior runtime lease expired.", RetryAt = now.AddMinutes(-1) };
        var work = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId.ToString("D"),
            AgentInstallationId = owner.AgentInstallationId!.Value, SourceType = "WorkStageExecution", SourceId = stage.Id.ToString("D") };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecution = stage,
            AgentWorkItemId = work.Id, Status = WorkExecutionAttemptStatus.Pending };
        db.AddRange(policy, sprint, item, stage, work, attempt);
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value, "first", stage.LastError, true, now, default);
        await db.SaveChangesAsync();
        await WorkOrchestrationBoardState.RecordClaimAsync(db, work, now.AddMinutes(1), default);
        Assert.Equal(WorkStageExecutionStatus.Running, stage.Status);
        Assert.Null(stage.LastError); Assert.Null(stage.RetryAt);
        Assert.Single(db.WorkItemComments.Where(x => x.Kind == "agent.failure"));
        Assert.Single(db.WorkItemComments.Where(x => x.Kind == "agent.recovery"));
    }

    [Fact]
    public async Task StructuredDiagnosticIdentifiersAreRetainedWithoutRawExceptionText()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var id = Guid.NewGuid();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "diagnostic", $"agent-failure:v1;code=runtime.transport;diagnosticId={id:D};exceptionMessage=secret-token", true, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.DoesNotContain(id.ToString("D"), Assert.Single(db.WorkItemComments).Body);
        Assert.Contains(id.ToString("D"), Assert.Single(db.WorkItemActivities).DataJson);
        Assert.DoesNotContain("secret-token", Assert.Single(db.WorkItemActivities).DataJson);
        Assert.DoesNotContain("secret-token", Assert.Single(db.WorkItemComments).Body);
    }

    [Fact]
    public async Task ReportedBlockerPreservesEvidenceAndRecoveryStepsInPersistedComment()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        const string report = "Development is blocked: Task validation failed.\n\n### What failed\n\nnode --test exited 1: expected three lives, got two.\n\n### Next step\n\nCorrect the initial lives and move the ticket to To Do.";
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "reported-one", "reported:" + report, false, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        var comment = Assert.Single(db.WorkItemComments);
        Assert.Contains(report, comment.Body);
        Assert.Contains("### Next step", comment.Body);
        // Duplicate delivery must not post a second comment.
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "reported-one", "reported:" + report, false, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.Single(db.WorkItemComments);
    }

    [Fact]
    public void APlatformRefusalNamesTheMissingAccessInsteadOfAnUnexpectedStop()
    {
        var message = AgentTicketFeedback.FailureSentence(
            "agent-failure:v1;code=platform.capability.denied;retryable=false;capability=work.delivery.read.v1;diagnosticId=one");
        Assert.Contains("refused access to work.delivery.read.v1", message);
        Assert.Contains("platform correction may be required", message);
        Assert.DoesNotContain("Manage members", message);
        Assert.DoesNotContain("stopped unexpectedly", message);
        // A refused model call is an authority problem, not a model outage.
        Assert.Contains("refused access to platform.llm.complete",
            AgentTicketFeedback.FailureSentence("agent-failure:v1;code=platform.capability.denied;capability=platform.llm.complete;diagnosticId=two"));
        Assert.Contains("model service was unavailable",
            AgentTicketFeedback.FailureSentence("agent-failure:v1;code=platform.capability.unavailable;capability=platform.llm.complete;diagnosticId=three"));
    }

    [Fact]
    public void OversizedReportedBlockerIsBoundedAndPointsToTicket()
    {
        var message = AgentTicketFeedback.FailureSentence("reported:" + new string('x', 7000));
        Assert.True(message.Length < 6200);
        Assert.Contains("See the ticket blocker", message);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedFailureBlocksAndEscalatesExactlyOnce(bool agentManager)
    {
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, agentManager);
        var now = DateTimeOffset.UtcNow;
        Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "attempt-1", Error, true, now, default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Running, ticket.Status);
        Assert.Empty(db.CoreConversationMessages);
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-2", Error.Replace("diagnosticId=one", "diagnosticId=two"), true, now.AddMinutes(1), default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Blocked, ticket.Status);
        Assert.Null(ticket.ClaimEventId);
        Assert.Null(ticket.NextReviewAt);
        Assert.Equal(2, await db.WorkItemComments.CountAsync());
        var notification = Assert.Single(db.UserNotifications);
        Assert.Equal(manager.Id, notification.RecipientOrganizationUserId);
        Assert.Single(db.CoreConversationMessages);
        Assert.Equal(2, await db.ConversationParticipants.CountAsync());
        Assert.Equal(agentManager ? 1 : 0, await db.AgentPlatformEventOutbox.CountAsync());
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-2", Error, true, now.AddMinutes(2), default));
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.WorkItemComments.CountAsync());
        Assert.Single(db.CoreConversationMessages);
        Assert.Single(db.UserNotifications);
        Assert.Equal(2, await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == CSweet.Contracts.Realtime.AppRealtimeEvents.WorkBoardChanged));
        Assert.All(db.WorkItemComments, comment =>
        {
            Assert.True(comment.Body.Length < 400);
            Assert.DoesNotContain("diagnosticId", comment.Body);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterRepeatedFailureReusesExistingEscalationChannel(bool agentManager)
    {
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, agentManager);
        var now = DateTimeOffset.UtcNow;
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "attempt-1", Error, true, now, default);
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-2", Error, true, now.AddMinutes(1), default);
        await db.SaveChangesAsync();
        var original = Assert.Single(db.CoreConversations);

        ticket.Status = WorkTaskStatus.Running;
        ticket.BlockReason = null;
        await db.SaveChangesAsync();
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-3", Error, true, now.AddMinutes(2), default));
        await db.SaveChangesAsync();

        Assert.Equal(original.Id, Assert.Single(db.CoreConversations).Id);
        Assert.Equal(2, await db.CoreConversationMessages.CountAsync());
        Assert.Equal(2, await db.ConversationMessageMentions.CountAsync());
        Assert.Equal(2, await db.ConversationParticipants.CountAsync());
        Assert.Equal(agentManager ? 2 : 0, await db.AgentPlatformEventOutbox.CountAsync());
        Assert.Single(db.UserNotifications);
        Assert.All(db.UserNotifications, notification =>
        {
            Assert.Equal(manager.Id, notification.RecipientOrganizationUserId);
            Assert.EndsWith(original.Id.ToString("D"), notification.ActionUri);
        });
    }

    [Fact]
    public async Task SameTitleOnDifferentTicketsKeepsEscalationsSeparate()
    {
        await using var db = CreateDb();
        var (first, owner, _) = Seed(db, false);
        var second = new WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = first.OrganizationId, BoardId = first.BoardId,
            Kind = WorkItemKind.Task, Title = first.Title, Status = WorkTaskStatus.Running,
            AssignedEmployeeId = owner.Id, AssignedAgentInstallationId = owner.AgentInstallationId
        };
        db.CoreWorkTasks.Add(second);
        await db.SaveChangesAsync();
        var now = DateTimeOffset.UtcNow;
        foreach (var ticket in new[] { first, second })
        {
            await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
                $"{ticket.Id:N}-1", Error, true, now, default);
            await db.SaveChangesAsync();
            await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
                $"{ticket.Id:N}-2", Error, true, now.AddMinutes(1), default);
            await db.SaveChangesAsync();
        }
        Assert.Equal(2, await db.CoreConversations.CountAsync());
    }

    [Fact]
    public async Task ExistingDuplicateEscalationsContinueInTheNewestChannel()
    {
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, false);
        var now = DateTimeOffset.UtcNow;
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "attempt-1", Error, true, now, default);
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-2", Error, true, now.AddMinutes(1), default);
        await db.SaveChangesAsync();
        var older = Assert.Single(db.CoreConversations);
        var newer = new Conversation
        {
            Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId,
            Kind = ConversationKind.AgentChannel, IsPrivate = true,
            InitiatedByOrganizationUserId = owner.Id, Title = older.Title,
            CreatedAt = now.AddMinutes(2), UpdatedAt = now.AddMinutes(2)
        };
        foreach (var id in new[] { owner.Id, manager.Id })
            newer.Participants.Add(new ConversationParticipant
            {
                Id = Guid.NewGuid(), ConversationId = newer.Id, OrganizationUserId = id
            });
        newer.Messages.Add(new ConversationMessage
        {
            Id = Guid.NewGuid(), ConversationId = newer.Id, SenderOrganizationUserId = owner.Id,
            IdempotencyKey = $"ticket-repeat:historical:{ticket.Id:N}", CreatedAt = now.AddMinutes(2)
        });
        db.CoreConversations.Add(newer);
        await db.SaveChangesAsync();

        ticket.Status = WorkTaskStatus.Running;
        ticket.BlockReason = null;
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "attempt-3", Error, true, now.AddMinutes(3), default);
        await db.SaveChangesAsync();

        Assert.Equal(2, await db.CoreConversations.CountAsync());
        Assert.Equal(1, await db.CoreConversationMessages.CountAsync(x => x.ConversationId == older.Id));
        Assert.Equal(2, await db.CoreConversationMessages.CountAsync(x => x.ConversationId == newer.Id));
        Assert.Single(db.UserNotifications);
        Assert.EndsWith(newer.Id.ToString("D"), db.UserNotifications.OrderByDescending(x => x.CreatedAt).First().ActionUri);
    }

    [Fact]
    public async Task PlanFailureCommentsOnRunningTaskAndBlocksItsCoordinator()
    {
        await using var db = CreateDb();
        var (root, owner, _) = Seed(db, false);
        root.Kind = WorkItemKind.Epic;
        var child = new WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = root.OrganizationId, BoardId = root.BoardId,
            Kind = WorkItemKind.Task, Status = WorkTaskStatus.Running, Title = "Implement rules",
            PlanningSpecificationJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                personalPlan = new { rootItemId = root.Id }
            })
        };
        db.CoreWorkTasks.Add(child);
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, root, owner.AgentInstallationId!.Value,
            "one", Error, true, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.Equal(child.Id, Assert.Single(db.WorkItemComments).WorkItemId);
        Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, root, owner.AgentInstallationId.Value,
            "two", Error, true, DateTimeOffset.UtcNow.AddMinutes(1), default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Blocked, child.Status);
        Assert.Equal(WorkTaskStatus.Blocked, root.Status);
    }

    [Fact]
    public async Task StageContextRequiresTheAssignedInstallationAndActiveAttempt()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        ticket.Board!.Kind = WorkBoardKind.Standard;
        var work = new AgentWorkItem
        {
            Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId.ToString(),
            AgentInstallationId = owner.AgentInstallationId!.Value, SourceType = "WorkStageExecution"
        };
        var execution = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = ticket.Id };
        var stage = new WorkStageExecution
        {
            Id = Guid.NewGuid(), ItemExecution = execution, AgentInstallationId = work.AgentInstallationId
        };
        var attempt = new WorkExecutionAttempt
        {
            Id = Guid.NewGuid(), StageExecution = stage, AgentWorkItemId = work.Id,
            Status = WorkExecutionAttemptStatus.Running
        };
        work.SourceId = stage.Id.ToString();
        db.AddRange(execution, stage, attempt);
        await db.SaveChangesAsync();
        Assert.Equal(ticket.Id, (await AgentTicketFeedback.ResolveAsync(db, work, default))!.Id);
        work.AgentInstallationId = Guid.NewGuid();
        Assert.Null(await AgentTicketFeedback.ResolveAsync(db, work, default));
        work.AgentInstallationId = owner.AgentInstallationId.Value;
        attempt.Status = WorkExecutionAttemptStatus.Completed;
        await db.SaveChangesAsync();
        Assert.Null(await AgentTicketFeedback.ResolveAsync(db, work, default));
    }

    [Fact]
    public async Task DifferentFailureDoesNotEscalate()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "one", Error, true, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "two", "agent-failure:v1;code=agent.payload_invalid", true, DateTimeOffset.UtcNow.AddMinutes(1), default));
        await db.SaveChangesAsync();
        Assert.Equal(WorkTaskStatus.Running, ticket.Status);
        Assert.Empty(db.UserNotifications);
    }

    [Fact]
    public async Task ContextBoundsRecentMaterialCommentsAndRejectsOtherInstallationsAndTenants()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        var work = new AgentWorkItem
        {
            Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId.ToString("D"),
            AgentInstallationId = owner.AgentInstallationId!.Value, Kind = AgentWorkKind.Event,
            SourceId = ticket.ClaimEventId!.Value.ToString("D")
        };
        for (var i = 0; i < 250; i++)
            db.WorkItemComments.Add(new WorkItemComment
            {
                Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId, WorkItemId = ticket.Id,
                AuthorKind = GrantSubjectKind.OrganizationUser, AuthorSubjectId = owner.Id,
                AuthorDisplayName = "Reviewer", Body = $"Discussion entry {i}.",
                IdempotencyKey = i.ToString(), CreatedAt = DateTimeOffset.UtcNow.AddSeconds(i),
                DeletedAt = i == 17 ? DateTimeOffset.UtcNow : null
            });
        AgentTicketFeedback.RecordClaim(db, ticket, owner.AgentInstallationId.Value,
            ticket.ClaimEventId.Value, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        ticket.ClaimEventId = null; // Association survives the SDK releasing the claim before reporting failure.
        await db.SaveChangesAsync();
        var context = await AgentTicketFeedback.ReadContextAsync(db, work, default);
        Assert.DoesNotContain("Discussion entry 0.", context);
        Assert.Contains("Discussion entry 238.", context);
        Assert.DoesNotContain("Discussion entry 237.", context);
        Assert.Contains("Discussion entry 249.", context);
        Assert.DoesNotContain("Discussion entry 17.", context);
        work.AgentInstallationId = Guid.NewGuid();
        Assert.Null(await AgentTicketFeedback.ReadContextAsync(db, work, default));
        work.AgentInstallationId = owner.AgentInstallationId.Value;
        work.OrganizationId = Guid.NewGuid().ToString();
        Assert.Null(await AgentTicketFeedback.ReadContextAsync(db, work, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstBlockedStageEscalatesToTheBoardManagerImmediately(bool decisionRequired)
    {
        // Reproduces VG4CC32F61E0-22: a Blocked stage waits for its manager, so waiting for a repeat deadlocks.
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, true);
        ticket.Board!.Kind = WorkBoardKind.Standard;
        await db.SaveChangesAsync();
        const string reason = "Decision needed on VG-22: AC-2 desktop fps cannot be measured by any role. Options: defer it or provide a browser.";
        var now = DateTimeOffset.UtcNow;

        Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "outcome:one", "reported:" + reason, false, now, default,
            awaitingManager: true, decisionRequired: decisionRequired));
        await db.SaveChangesAsync();

        Assert.Equal(WorkTaskStatus.Running, ticket.Status); // The orchestrator owns the Blocked transition.
        Assert.Contains("waiting for a manager", Assert.Single(db.WorkItemComments).Body);
        var notification = Assert.Single(db.UserNotifications);
        Assert.Equal(manager.Id, notification.RecipientOrganizationUserId);
        Assert.Equal(decisionRequired ? "AgentTicketDecisionRequired" : "AgentTicketBlocked", notification.Category);
        Assert.StartsWith(decisionRequired ? "Decision needed: " : "Blocked: ", notification.Title);
        var message = Assert.Single(db.CoreConversationMessages);
        Assert.StartsWith("@Manager, ", message.Content);
        Assert.Contains(reason, message.Content);
        Assert.Contains(decisionRequired ? "needs your decision" : "waiting for you to retry or cancel", message.Content);
        Assert.StartsWith("ticket-blocked:", message.IdempotencyKey);
        Assert.Single(db.AgentPlatformEventOutbox); // The agent manager is woken by the mention.

        // Duplicate delivery of the same result must not escalate twice.
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "outcome:one", "reported:" + reason, false, now, default, awaitingManager: true, decisionRequired: decisionRequired);
        await db.SaveChangesAsync();
        Assert.Single(db.UserNotifications);
        Assert.Single(db.CoreConversationMessages);
    }

    [Fact]
    public async Task RepeatedDecisionRequestIsEscalatedAgainAsADecisionNotBlockedAsAFailure()
    {
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, false);
        ticket.Board!.Kind = WorkBoardKind.Standard;
        await db.SaveChangesAsync();
        const string error = "reported:Decision needed on VG-22: defer AC-2 or provide a browser.";
        foreach (var (key, offset) in new[] { ("outcome:one", 0), ("outcome:two", 1) })
            Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
                key, error, false, DateTimeOffset.UtcNow.AddMinutes(offset), default, awaitingManager: true, decisionRequired: true));
        await db.SaveChangesAsync();
        Assert.Null(ticket.BlockReason);
        Assert.Equal(2, await db.UserNotifications.CountAsync(x => x.Category == "AgentTicketDecisionRequired" && x.RecipientOrganizationUserId == manager.Id));
        Assert.DoesNotContain(db.UserNotifications, x => x.Category == "AgentTicketRepeatedFailure");
    }

    [Fact]
    public async Task BlockedEscalationPrefersTheBoardManagerAndNeverTheBlockedAgentItself()
    {
        await using var db = CreateDb();
        var (ticket, owner, manager) = Seed(db, false);
        var producer = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = ticket.OrganizationId, IsActive = true, DisplayName = "Producer",
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid()
        };
        db.CoreOrganizationUsers.Add(producer);
        ticket.Board!.Kind = WorkBoardKind.Standard;
        ticket.Board.ManagerOrganizationUserId = producer.Id;
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "outcome:one", "reported:Blocked.", false, DateTimeOffset.UtcNow, default, awaitingManager: true);
        await db.SaveChangesAsync();
        Assert.Equal(producer.Id, Assert.Single(db.UserNotifications).RecipientOrganizationUserId);

        // When the blocked agent manages the board itself, its own manager decides.
        ticket.Board.ManagerOrganizationUserId = owner.Id;
        await db.SaveChangesAsync();
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId.Value,
            "outcome:two", "reported:Blocked again differently.", false, DateTimeOffset.UtcNow.AddMinutes(1), default, awaitingManager: true);
        await db.SaveChangesAsync();
        Assert.Contains(db.UserNotifications, x => x.RecipientOrganizationUserId == manager.Id);
        Assert.DoesNotContain(db.UserNotifications, x => x.RecipientOrganizationUserId == owner.Id);
    }

    [Fact]
    public async Task NonBlockingFailureWithoutRepeatStillDoesNotEscalate()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "one", "reported:Failed once.", false, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.Empty(db.UserNotifications);
        Assert.Empty(db.CoreConversationMessages);
    }

    [Theory]
    [InlineData("agent-failure:v1;code=runtime.transport;httpStatus=503")]
    [InlineData("agent-failure:v1;code=platform.capability.denied;capability=work.item.read")]
    [InlineData("agent-failure:v1;code=llm.provider_unavailable;httpStatus=503")]
    [InlineData("agent-failure:v1;code=agent.unhandled;exceptionType=PrivateClass;exceptionMessage=secret")]
    [InlineData("agent-failure:v1;code=extension.unknown;httpStatus=503;httpStatus=404")]
    [InlineData("reported:Please review the delivery plan.")]
    public async Task Known_or_unsupported_failures_never_request_wording(string failure)
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "once", failure, true, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        var comment = Assert.Single(db.WorkItemComments);
        Assert.Null(comment.FailureExplanationRequest);
        Assert.DoesNotContain("secret", comment.Body);
    }

    [Theory]
    [InlineData("I couldn't finish this step because I could not find a file I needed.", true)]
    [InlineData("A file I needed could not be found, so I couldn't finish this step.", true)]
    [InlineData("I couldn't finish this step because the service was unavailable.", false)]
    [InlineData("I couldn't finish this step because I could not find a file I needed. I restarted it.", false)]
    [InlineData("The VM was out of memory. Increase the RAM.", false)]
    [InlineData("[click here](https://example.invalid/)", false)]
    [InlineData("", false)]
    public async Task Only_a_supported_explanation_can_replace_the_reason(string reply, bool accepted)
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        const string error = "agent-failure:v1;code=agent.unhandled;exceptionType=FileNotFoundException;exceptionMessage=secret";
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value,
            "once", error, false, DateTimeOffset.UtcNow, default, awaitingManager: true);
        await db.SaveChangesAsync();
        var original = Assert.Single(db.WorkItemComments).Body;
        using var client = new ExplanationClient(reply);
        Assert.True(await TicketFailureExplanationService.ProcessAsync(db,
            (_, request, ct) => TicketFailureLanguage.WriteAsync(client, request, 256, ct), default));
        db.ChangeTracker.Clear();
        var comment = Assert.Single(db.WorkItemComments);
        Assert.Equal(original, comment.Body);
        Assert.Null(comment.FailureExplanationRequest);
        Assert.Contains("could not find a file", original);
        Assert.Equal(accepted, comment.FailureExplanation is not null);
        Assert.Equal(accepted ? reply + " I’m waiting for a manager to decide how to proceed." : original,
            TicketFailureLanguage.Display(comment));
        Assert.Equal(accepted ? 1 : 0, db.ApplicationRealtimeOutbox.Count(x => x.DataJson.Contains("comment.updated")));
        Assert.False(await TicketFailureExplanationService.ProcessAsync(db, (_, _, _) => throw new Exception(), default));
    }

    [Fact]
    public async Task A_provider_failure_leaves_the_original_comment_without_rebilling_after_restart()
    {
        await using var db = CreateDb();
        var (ticket, owner, _) = Seed(db, false);
        await AgentTicketFeedback.RecordFailureAsync(db, ticket, owner.AgentInstallationId!.Value, "once",
            "agent-failure:v1;code=agent.unhandled;exceptionType=TimeoutException", true, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => TicketFailureExplanationService.ProcessAsync(db,
            (_, _, _) => throw new TimeoutException(), default));
        db.ChangeTracker.Clear();
        Assert.False(await TicketFailureExplanationService.ProcessAsync(db, (_, _, _) => throw new Exception(), default));
        var comment = Assert.Single(db.WorkItemComments);
        Assert.Null(comment.FailureExplanation);
        Assert.Contains("try again automatically", TicketFailureLanguage.Display(comment));
    }

    private sealed class ExplanationClient(string reply) : Microsoft.Extensions.AI.IChatClient
    {
        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Assert.DoesNotContain("secret", string.Join(" ", messages.Select(x => x.Text)));
            Assert.Equal(256, options!.MaxOutputTokens);
            return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new Microsoft.Extensions.AI.ChatMessage(
                Microsoft.Extensions.AI.ChatRole.Assistant, reply)));
        }
        public IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static (WorkTask, OrganizationUser, OrganizationUser) Seed(CSweetDbContext db, bool agentManager)
    {
        var org = Guid.NewGuid();
        var manager = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = org, IsActive = true, DisplayName = "Manager",
            EmployeeType = agentManager ? EmployeeType.Agent : EmployeeType.Human,
            AgentInstallationId = agentManager ? Guid.NewGuid() : null
        };
        var owner = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = org, IsActive = true, DisplayName = "Daniel",
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid(),
            ReportsToOrganizationUserId = manager.Id
        };
        var board = new WorkBoard
        {
            Id = Guid.NewGuid(), OrganizationId = org, Kind = WorkBoardKind.Personal,
            OwnerOrganizationUserId = owner.Id, ManagerOrganizationUserId = manager.Id
        };
        board.Columns.Add(new WorkBoardColumn
        {
            Id = Guid.NewGuid(), BoardId = board.Id, Category = WorkBoardColumnCategory.Blocked
        });
        var ticket = new WorkTask
        {
            Id = Guid.NewGuid(), OrganizationId = org, Board = board, BoardId = board.Id,
            Kind = WorkItemKind.Task, Title = "Build the game", Status = WorkTaskStatus.Running,
            AssignedEmployeeId = owner.Id, AssignedAgentInstallationId = owner.AgentInstallationId,
            ClaimEventId = Guid.NewGuid(), ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
            NextReviewAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        db.AddRange(owner, manager, board, ticket);
        db.SaveChanges();
        return (ticket, owner, manager);
    }

    private static CSweetDbContext CreateDb() => new(
        new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
