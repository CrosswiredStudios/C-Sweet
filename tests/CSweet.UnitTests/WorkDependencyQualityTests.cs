using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class WorkDependencyQualityTests
{
    [Theory]
    [InlineData("current")]
    [InlineData("other-author")]
    [InlineData("other-task")]
    [InlineData("deleted")]
    [InlineData("edited")]
    [InlineData("replanned")]
    [InlineData("new-scope")]
    [InlineData("new-manager")]
    [InlineData("inactive")]
    public async Task Only_the_active_managers_matching_draft_note_reaches_its_assignee(string variant)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(),
            AgentInstallationId = Guid.NewGuid(), IsActive = variant != "inactive" };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = manager.OrganizationId,
            WorkstreamId = Guid.NewGuid(), ManagerOrganizationUserId = manager.Id };
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = board.OrganizationId,
            WorkstreamId = board.WorkstreamId.Value, ManagerOrganizationUserId = manager.Id, Status = "Active" };
        var task = new WorkTask { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = board.OrganizationId };
        var note = new CSweet.Domain.WorkManagement.WorkItemComment {
            Id = Guid.NewGuid(), OrganizationId = board.OrganizationId, WorkItemId = task.Id,
            Kind = "delivery.draft-guidance.v1", CausationId = $"{plan.Id:N}:{plan.ScopeRevision}:{task.PlanningRevision}",
            Body = "Keep the same unit throughout.", AuthorKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation,
            AuthorSubjectId = manager.AgentInstallationId!.Value };
        if (variant == "other-author") note.AuthorSubjectId = Guid.NewGuid();
        if (variant == "other-task") note.WorkItemId = Guid.NewGuid();
        if (variant == "deleted") note.DeletedAt = DateTimeOffset.UtcNow;
        if (variant == "edited") note.Revision++;
        if (variant == "replanned") task.PlanningRevision++;
        if (variant == "new-scope") plan.ScopeRevision++;
        if (variant == "new-manager") board.ManagerOrganizationUserId = Guid.NewGuid();
        db.AddRange(manager, note);
        await db.SaveChangesAsync();
        var result = await WorkOrchestrator.DocumentGuidanceAsync(db, board, plan, task, default);
        if (variant == "current") Assert.Equal(note.Body, result!.Value);
        else Assert.Null(result);
        Assert.Empty(db.ScopedActionGrants);
    }

    [Theory]
    [InlineData("retained")]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("wrong source")]
    public void Corrected_candidate_retains_only_unchanged_reviewed_inputs(string variant)
    {
        static W.WorkDeliveryDocumentCandidate Document() =>
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64));
        var source = Document();
        var consumer = Document();
        var unchanged = Document();
        var replacement = Document();
        var integrated = Document();
        var previous = new W.WorkDeliveryCandidate("prior", 1, [], [source, unchanged, consumer]);
        var link = new W.WorkDeliveryCorrection(Guid.NewGuid(), Guid.NewGuid(), previous.Digest, Guid.NewGuid(),
            Guid.NewGuid(), "Assigned", 2, [Guid.NewGuid()], RemediationTaskIds: [replacement.ItemId, integrated.ItemId])
            { SourceItemIds = [source.ItemId, variant == "wrong source" ? Guid.NewGuid() : consumer.ItemId] };
        W.WorkDeliveryDocumentCandidate[] current = variant switch
        {
            "missing" => [replacement],
            "foreign" => [replacement, Document()],
            "duplicate" => [replacement, replacement],
            "stale" => [source, integrated],
            _ => [replacement, integrated]
        };
        if (variant == "retained")
            Assert.Equal(unchanged, Assert.Single(WorkDeliveryService.UnchangedDocuments(previous, link, current)));
        else Assert.Throws<InvalidOperationException>(() => WorkDeliveryService.UnchangedDocuments(previous, link, current));
    }

    [Theory]
    [InlineData("retained")]
    [InlineData("removed-predecessor")]
    [InlineData("removed-evidence")]
    [InlineData("other-board")]
    [InlineData("other-document")]
    [InlineData("changed-revision")]
    [InlineData("changed-source")]
    [InlineData("changed-content")]
    [InlineData("no-evidence")]
    [InlineData("cycle")]
    [InlineData("repository")]
    public void Document_correction_requires_the_retained_release_path_and_exact_source(string variant)
    {
        var board = Guid.NewGuid();
        var task = Guid.NewGuid();
        var story = Guid.NewGuid();
        var epic = Guid.NewGuid();
        var source = new W.WorkDeliveryDocumentCandidate(task, Guid.NewGuid(), Guid.NewGuid(), new string('a', 64));
        var candidate = new W.WorkDeliveryCandidate("rejected", 1, [], [source]);
        if (variant == "repository") candidate = candidate with {
            Repositories = [new(Guid.NewGuid(), "branch", "main", "source", "target", "candidate")] };
        W.WorkDeliveryScopeSnapshot Input(string scope, Guid ticket, Guid input) =>
            new(scope, scope == "Release" ? null : Guid.NewGuid(), board, 1, [input], new(["report"], ["verified"]), [])
            { TicketWorkflow = new(ticket, []) { Scope = scope }, PredecessorItemIds = [input] };
        var original = Input("Release", Guid.NewGuid(), epic);
        var next = original with { ChildIds = [epic, Guid.NewGuid()], PredecessorItemIds = [epic, Guid.NewGuid()] };
        if (variant == "removed-predecessor") next = next with { PredecessorItemIds = [] };
        if (variant == "removed-evidence") next = next with { ChildIds = [] };
        var producer = Input("Story", story, variant == "cycle" ? epic : task);
        if (variant == "other-board") producer = producer with { BoardId = Guid.NewGuid() };
        var data = JsonSerializer.Serialize(new {
            sourceWorkItemId = variant == "changed-source" ? Guid.NewGuid() : task,
            artifactId = variant == "other-document" ? Guid.NewGuid() : source.ArtifactId,
            revisionId = variant == "changed-revision" ? Guid.NewGuid() : source.RevisionId,
            sha256 = variant == "changed-content" ? new string('b', 64) : source.Sha256
        });
        var saved = new W.WorkExecutionEvidence("dependency-document.v1", "original", data, "application/json");
        Assert.Equal(variant == "retained", WorkArtifactRepositoryInput.RetainsDocument(
            [producer, Input("Epic", epic, story), original], next, candidate, task, variant == "no-evidence" ? [] : [saved]));
    }

    [Theory]
    [InlineData("current")]
    [InlineData("old-attempt")]
    [InlineData("foreign-stage")]
    [InlineData("foreign-document")]
    [InlineData("different-revision")]
    [InlineData("different-content")]
    [InlineData("changes-requested")]
    [InlineData("same-installation")]
    [InlineData("legacy")]
    public async Task Receipt_is_separate_and_only_attests_the_exact_independent_verdict(string variant)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org,
            WorkstreamId = Guid.NewGuid(), TeamId = Guid.NewGuid() };
        var item = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Status = WorkTaskStatus.Completed, Identifier = "SOURCE",
            DeliverySpecificationJson = JsonSerializer.Serialize(new { deliveryKind = "Artifact", deliveryPlanId = Guid.NewGuid() }) };
        var sprint = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id };
        var execution = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = sprint.Id,
            WorkItemId = item.Id, Status = WorkItemExecutionStatus.Completed };
        sprint.Items.Add(execution);
        WorkStageExecution Stage(string key, string outcome)
        {
            var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = execution.Id,
                StageKey = key, Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = outcome,
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                AgentInstallationId = Guid.NewGuid(), OrganizationUserId = Guid.NewGuid() };
            execution.Stages.Add(stage);
            return stage;
        }
        static void Record(WorkStageExecution stage, JsonElement output, bool old = false, bool foreign = false)
        {
            var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id,
                Status = WorkExecutionAttemptStatus.Completed, Attempt = 1 };
            attempt.ResultJson = JsonSerializer.Serialize(new W.WorkExecutionOutcomeV1(
                foreign ? Guid.NewGuid() : stage.Id, old ? Guid.NewGuid() : attempt.Id,
                "Completed", stage.LastOutcomeCode!, "Review", output, [], []), JsonSerializerOptions.Web);
            stage.Attempts.Add(attempt);
        }
        var author = Stage("specialist-execution", "completed");
        var quality = Stage("quality", "passed");
        if (variant == "same-installation") quality.AgentInstallationId = author.AgentInstallationId;
        var document = new Artifact { Id = Guid.NewGuid(), OrganizationId = org, OriginWorkItemId = item.Id,
            CreatedByOrganizationUserId = author.OrganizationUserId, WorkstreamId = board.WorkstreamId,
            TeamId = board.TeamId, Title = "Draft" };
        const string body = "Section prepared for review";
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        var revision = new ArtifactRevision { Id = Guid.NewGuid(), OrganizationId = org, ArtifactId = document.Id,
            CreatedByOrganizationUserId = author.OrganizationUserId, CreatedByAgentInstallationId = author.AgentInstallationId,
            Content = body, ContentSha256 = digest, Status = ArtifactRevisionStatus.Submitted };
        Record(author, new W.WorkArtifactDelivery(document.Id, revision.Id, digest).ToOutput());
        if (variant != "legacy")
        {
            var result = new W.WorkArtifactQualityResult(variant == "foreign-document" ? Guid.NewGuid() : document.Id,
                variant == "different-revision" ? Guid.NewGuid() : revision.Id,
                variant == "different-content" ? new string('a', 64) : digest, variant != "changes-requested",
                "Private reviewer text", [], []);
            Record(quality, JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web),
                variant == "old-attempt", variant == "foreign-stage");
        }
        db.AddRange(board, item, sprint, document, revision);
        await db.SaveChangesAsync();
        var original = Assert.Single(await WorkOrchestrator.ReadDependencyEvidenceAsync(
            db, org, board, [item.Id], default, includeCode: false));
        var inputs = await WorkOrchestrator.ReadPrerequisitesAsync(db, board, null, [item.Id], false, default);
        Assert.Equal(original, Assert.Single(inputs, e => e.Kind == "dependency-document.v1"));
        var receipt = inputs.SingleOrDefault(e => e.Kind == "dependency-quality.v1");
        Task Authorize(IReadOnlyList<W.WorkExecutionEvidence> supplied) =>
            WorkArtifactRepositoryInput.RequireReviewedInputAsync(db, board, item.Id, supplied, default);
        if (variant != "current")
        {
            Assert.Null(receipt);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Authorize(inputs));
        }
        else
        {
            Assert.NotNull(receipt);
            await Authorize(inputs);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Authorize([original]));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Authorize([receipt]));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Authorize([original, receipt with { Value = "{}" }]));
            var data = JsonSerializer.Deserialize<JsonElement>(receipt.Value);
            Assert.Equal(quality.Id, data.GetProperty("stageExecutionId").GetGuid());
            Assert.Equal(quality.Attempts.Single().Id, data.GetProperty("attemptId").GetGuid());
            Assert.Equal(revision.Id, data.GetProperty("revisionId").GetGuid());
            Assert.DoesNotContain("Private reviewer text", receipt.Value);
        }
        Assert.Empty(db.ScopedActionGrants);
    }
}
