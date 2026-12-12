using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Agent.Testing;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Sdk = CSweet.Agent.SDK;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class AgentWorkInboxTests
{
    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task Media_completion_passes_the_real_communication_schema()
    {
        var runtime = new Sdk.AgentTestRuntime();
        var id = Guid.NewGuid();
        var chat = Guid.NewGuid();
        var schema = McpToolCatalog.Registered.Single(t => t.Capability == Sdk.CommunicationCapabilities.MessageSend).InputSchema;
        var accepted = new HashSet<Guid>();
        runtime.RegisterCapability<JsonElement, Sdk.CommunicationMessage>(Sdk.CommunicationCapabilities.MessageSend, (value, _) =>
        {
            JsonSchemaValidator.Validate(value, schema);
            accepted.Add(value.GetProperty("attachmentMediaAssetIds")[0].GetGuid());
            return Task.FromResult(new Sdk.CommunicationMessage(Guid.NewGuid(), 1, chat, Guid.NewGuid(), "Artist",
                "Agent", "AI-generated", DateTimeOffset.UtcNow));
        });
        await runtime.CreateContext().Platform.Communication.SendMessageAsync(chat, "AI-generated", [id], $"media-result:{id:D}", default);
        Assert.Equal(id, Assert.Single(accepted));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public async Task Media_wait_releases_and_resumes_the_assigned_lease_once()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var installation = Installation(clock.GetUtcNow()); var runtime = Runtime(installation, clock.GetUtcNow());
        var org = Guid.NewGuid(); installation.BusinessId = org.ToString("D");
        var board = new CSweet.Domain.WorkManagement.WorkBoard { Id = Guid.NewGuid(), OrganizationId = org,
            Kind = CSweet.Domain.WorkManagement.WorkBoardKind.Standard };
        var ticket = new CSweet.Domain.Core.WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Board = board,
            Kind = CSweet.Domain.Core.WorkItemKind.Task, Status = CSweet.Domain.Core.WorkTaskStatus.Running };
        var policy = new CSweet.Domain.WorkManagement.WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(),
            OrganizationId = org, BoardId = board.Id, Stages = [new() { Id = Guid.NewGuid(), Key = "specialist", MaximumAttempts = 2 }] };
        var sprint = new CSweet.Domain.WorkManagement.WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org,
            BoardId = board.Id, PolicyRevisionId = policy.Id, Status = CSweet.Domain.WorkManagement.WorkSprintExecutionStatus.Active };
        var item = new CSweet.Domain.WorkManagement.WorkItemExecution { Id = Guid.NewGuid(), WorkItem = ticket,
            SprintExecution = sprint, CurrentStageKey = "specialist" };
        var stage = new CSweet.Domain.WorkManagement.WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = item,
            StageKey = "specialist", AgentInstallationId = installation.Id, Status = CSweet.Domain.WorkManagement.WorkStageExecutionStatus.Dispatching };
        db.AddRange(installation, runtime, ticket, policy, sprint, item, stage); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), clock);
        var work = await inbox.EnqueueAsync(installation.BusinessId, installation.Id, AgentWorkKind.Capability,
            "work.execution.run", Json("{}"), "stage-budget", clock.GetUtcNow().AddHours(1), maximumAttempts: 1,
            sourceType: "WorkStageExecution", sourceId: stage.Id.ToString("D"));
        db.WorkExecutionAttempts.Add(new() { Id = Guid.NewGuid(), StageExecution = stage, AgentWorkItemId = work.Id,
            Status = CSweet.Domain.WorkManagement.WorkExecutionAttemptStatus.Pending });
        await db.SaveChangesAsync();
        var session = Session(installation, runtime);
        var claim = (await inbox.ClaimAsync(session, default))!;
        Assert.Equal(work.Id, claim.WorkId);
        var job = new GenAiJob { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation.Id,
            AssignmentWorkId = work.Id, Status = GenAiJobStatus.Running };
        db.GenAiJobs.Add(job);
        await db.SaveChangesAsync();
        var wait = Sdk.AgentWorkResult.WaitForMedia(job.Id);
        var result = new AgentWorkCompletion(wait.Succeeded, wait.Value, wait.Error, wait.FailureCode, wait.Retryable);
        await inbox.CompleteAsync(session, work.Id, claim.Attempt, claim.LeaseToken, result, default);
        await inbox.CompleteAsync(session, work.Id, claim.Attempt, claim.LeaseToken, result, default);
        Assert.Null(await inbox.ClaimAsync(session, default));
        job.Status = GenAiJobStatus.Succeeded;
        job.CompletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await CSweet.Infrastructure.GenAi.GenAiJobWorker.ResumeAssignmentsAsync(db, clock.GetUtcNow(), default);
        var resumed = await inbox.ClaimAsync(session, default);
        Assert.NotNull(resumed);
        Assert.Equal(work.Id, resumed.WorkId);
        Assert.Equal(claim.Attempt + 1, resumed.Attempt);
        await CSweet.Infrastructure.GenAi.GenAiJobWorker.ResumeAssignmentsAsync(db, clock.GetUtcNow(), default);
        Assert.Null(await inbox.ClaimAsync(session, default));
    }
}
