using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    internal WorkExecutionOutcomeV1 SeedRejectedRepair(JsonElement input, WorkTask ticket,
        WorkSprintExecution run, WorkItemExecution item, Guid dependency, bool live, JsonElement? earlier = null, JsonElement? held = null)
    {
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        var json = JsonSerializerOptions.Web;
        var question = live ? input.GetProperty("comments")[0].GetProperty("id").GetGuid() : Guid.NewGuid();
        WorkExecutionOutcomeV1 Read(string key, string code, params WorkExecutionEvidence[] evidence) =>
            live ? input.GetProperty(key).Deserialize<WorkExecutionOutcomeV1>(json)! :
            new(Guid.NewGuid(), Guid.NewGuid(), "Completed", code, code, JsonSerializer.SerializeToElement(new {}), evidence, []);

        void Completed(WorkItemExecution execution, string key, CSweet.Agent.SDK.AgentCoordinationParticipant who,
            WorkExecutionOutcomeV1 outcome)
        {
            var stage = new WorkStageExecution { Id = outcome.StageExecutionId, ItemExecutionId = execution.Id, StageKey = key,
                StageType = WorkOrchestrationStageType.AgentExecution, Status = WorkStageExecutionStatus.Completed,
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId = who.AgentInstallationId,
                OrganizationUserId = who.OrganizationUserId, CreatedAt = now, UpdatedAt = now, CompletedAt = now, LastSummary = outcome.Summary,
                LastOutcomeCode = outcome.OutcomeCode };
            stage.Attempts.Add(new() { Id = outcome.AttemptId, StageExecutionId = stage.Id, Attempt = 1, CreatedAt = now,
                CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = $"attempt:{stage.Id:N}",
                ResultJson = JsonSerializer.Serialize(outcome, json) });
            Db.Add(stage);
        }

        var commit = new WorkExecutionEvidence("commit", "Source", new string('a',40));
        var submitted = Read("publication", "code-published", commit);
        Completed(item, "specialist-execution", Engineer, submitted);
        for (var revision = 1; revision <= 2; revision++)
        {
            var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = Organization, TeamId = Team,
                RepositoryId = Repository, WorkItemId = ticket.Id, AgentInstallationId = Engineer.AgentInstallationId,
                AssignmentRevision = revision, WorkspaceKey = $"fixture:{ticket.Id:N}:{revision}", BranchName = $"ticket/{revision}",
                CreatedAt = now, UpdatedAt = now, Status = revision == 1 ? SourceControlWorkspaceStatus.Published : SourceControlWorkspaceStatus.Ready };
            Db.Add(workspace);
            if (revision == 1)
                Db.SourceControlPublications.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization,
                    WorkspaceId = workspace.Id, RepositoryId = Repository, CommitSha = submitted.Evidence.Single(e=>e.Kind == "commit").Value,
                    TicketBranch = workspace.BranchName, Status = SourceControlPublicationStatus.AwaitingValidation });
        }
        Completed(item, "technical-review", Victor, Read("rejection", "rejected", commit));
        var blocked = Read("stop", "blocked") with { Disposition = "Blocked", Diagnostics = [ClarifiedRepair.Waiting],
            Output = JsonSerializer.SerializeToElement(new ClarifiedRepair.Question(Board, ticket.Id, question, 1,
                Victor.AgentInstallationId, true), json) };
        foreach (var reply in new[] { false, true })
        {
            var row = live ? input.GetProperty("comments")[reply ? 1 : 0] : default;
            var author = reply ? Victor : Engineer;
            Db.WorkItemComments.Add(new() { Id = live ? row.GetProperty("id").GetGuid() : reply ? Guid.NewGuid() : question,
                OrganizationId = Organization, WorkItemId = ticket.Id, AuthorKind = GrantSubjectKind.AgentInstallation,
                AuthorSubjectId = author.AgentInstallationId, AuthorDisplayName = author.DisplayName, CreatedAt = now,
                Kind = reply ? "discussion.reply" : "discussion.request", IdempotencyKey = $"question:{reply}",
                CausationId = reply ? $"{question:D}:1" : $"{blocked.AttemptId:D}:{Victor.AgentInstallationId:D}",
                Body = live ? row.GetProperty("body").GetString()! : reply ?
                    "[task-revision:v1:clarify]\nConfirm permission and bind earlier evidence only to the earlier commit." :
                    "[task-revision-request:v1]\nAdrian asks which approved packages and historical results apply." });
        }
        var task = new WorkTask { Id = dependency, BoardId = Board, OrganizationId = Organization, Title = "Earlier checkout",
            SprintId = run.SprintId, Status = WorkTaskStatus.Completed, CreatedAt = now, UpdatedAt = now, PlanningRevision = 1,
            AssignmentRevision = 1, DeliverySpecificationJson = (earlier ?? input).GetProperty("delivery").GetRawText() };
        var prior = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = task.Id, SprintExecutionId = run.Id,
            CurrentStageKey = "quality", Status = WorkItemExecutionStatus.Completed, CreatedAt = now, UpdatedAt = now, CompletedAt = now };
        Db.Add(task);
        Db.Add(prior);
        var earlierDigest = earlier?.GetProperty("candidate").GetProperty("digest").GetString() ?? new string('c',64);
        var pass = Read("previous", "passed", new("commit","Source", new string('b',40)),
            new("retained-verification.v1", "lock", earlierDigest), new("qa-development-launch","result",
                JsonSerializer.Serialize(new { RequestId = Guid.NewGuid(), SourceCommitSha = new string('b', 40),
                    CandidateDigest = earlierDigest, Passed = true })));
        if (!live)
            pass = pass with { Output = JsonSerializer.SerializeToElement(new {
                validations = new[] { new CSweet.Agent.SDK.GitValidationResult("checkout", true, 0, "Earlier checkout outputs.") }
            }, json) };
        Completed(prior, "quality", Quality, pass);
        Db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), BoardId = Board, OrganizationId = Organization,
            SprintExecutionId = run.Id, ItemExecutionId = prior.Id, StageExecutionId = pass.StageExecutionId,
            EventType = RetainedCorrection.Event, OccurredAt = now, DataJson = JsonSerializer.Serialize(held is { } hold ?
                hold.GetProperty("priorBinding").Deserialize<RetainedVerification>(json)! with { Reviewer = Quality.AgentInstallationId } :
                new RetainedVerification(
                Guid.NewGuid(), 1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Quality.AgentInstallationId, 1, 1,
                pass.Evidence.Single(e => e.Kind == "retained-verification.v1").Value), json) });
        return blocked;
    }
}
