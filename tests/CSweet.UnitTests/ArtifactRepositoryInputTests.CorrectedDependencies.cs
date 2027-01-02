using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class ArtifactRepositoryInputTests
{
    [Theory]
    [InlineData("requirements")]
    [InlineData("criteria")]
    [InlineData("dependencies")]
    public async Task Captured_correction_does_not_excuse_changed_reviewed_assignment_content(string field)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var proof = AcceptedCorrection(f);
        var consumer = AddConsumer(f, plan, proof.Source.Id);
        await f.Db.SaveChangesAsync();
        Assert.True(await AcceptedDocumentDependencies.BindAsync(f.Db, plan, consumer.Task, DateTimeOffset.UtcNow, default));
        await f.Db.SaveChangesAsync();
        var current = WorkDeliveryService.Decode<WorkItemPlanningSpecification>(consumer.Task.PlanningSpecificationJson!);
        current = field switch { "requirements" => current with { Requirements = ["Unreviewed scope"] },
            "criteria" => current with { AcceptanceCriteria = ["Different gate"] },
            _ => current with { DependencyItemIds = [Guid.NewGuid()] } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => AcceptedDocumentDependencies.DeclaredPlanningAsync(f.Db, consumer.Task, current, default));
    }

    [Fact]
    public async Task Accepted_document_binding_preserves_a_code_consumers_repository_and_staffing()
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var proof = AcceptedCorrection(f);
        var consumer = AddConsumer(f, plan, proof.Source.Id);
        var code = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(f.Task.DeliverySpecificationJson!);
        var acceptedCode = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(consumer.Task.DeliverySpecificationJson!) with {
            DeliveryKind = "Code", RepositoryId = code.RepositoryId, BaseBranch = code.BaseBranch };
        consumer.Task.DeliverySpecificationJson = WorkDeliveryService.Encode(acceptedCode);
        consumer.Task.PlanningSpecificationJson = WorkDeliveryService.Encode(
            WorkDeliveryService.Decode<WorkItemPlanningSpecification>(consumer.Task.PlanningSpecificationJson!) with { DeliveryKind = "Code" });
        var scopes = WorkDeliveryService.Scopes(plan).ToArray();
        for (var i = 0; i < scopes.Length; i++)
            if (scopes[i].ChildDeliveryDigests.ContainsKey(consumer.Task.Id)) scopes[i] = scopes[i] with {
                ChildDeliveryDigests = new Dictionary<Guid, string>(scopes[i].ChildDeliveryDigests) { [consumer.Task.Id] =
                    WorkDeliveryService.TaskDeliveryDigest(consumer.Task, f.Db.WorkItemStageAssignments.Local.Where(a => a.WorkItemId == consumer.Task.Id).ToArray()) } };
        plan.ScopesJson = WorkDeliveryService.Encode(scopes);
        await f.Db.SaveChangesAsync();
        Assert.True(await AcceptedDocumentDependencies.BindAsync(f.Db, plan, consumer.Task, DateTimeOffset.UtcNow, default));
        var changed = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(consumer.Task.DeliverySpecificationJson!);
        Assert.Equal(WorkDeliveryService.Encode(acceptedCode with { DependencyItemIds = changed.DependencyItemIds }), WorkDeliveryService.Encode(changed));
        Assert.Equal(proof.Repair.Id, Assert.Single(changed.DependencyItemIds));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("publication")]
    [InlineData("recovery")]
    [InlineData("chain")]
    [InlineData("sequential")]
    [InlineData("clock-regression")]
    [InlineData("two-inputs")]
    [InlineData("release-only")]
    [InlineData("direct-release")]
    public async Task Accepted_corrections_bind_new_plans_and_recover_the_original_consumer_once(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        var configured = await f.Configure();
        if (scenario != "publication") await f.Activate(configured);
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var first = AcceptedCorrection(f);
        var other = scenario == "two-inputs" ? AddSecondMappedInput(f, first) : null;
        if (scenario is "release-only" or "direct-release") first.Plan.ScopesJson = WorkDeliveryService.Encode(
            WorkDeliveryService.Scopes(first.Plan).Select(s => s with { Scope = "Release", ItemId = null }).ToArray());
        var last = scenario == "chain" ? AcceptedCorrection(f, first.Repair, first.Revision) : first;
        var retainedSource = first.Source.DeliverySpecificationJson;
        var retainedAccepted = last.Plan.ScopesJson;
        var consumer = AddConsumer(f, plan, scenario == "direct-release" ? [first.Repair.Id] :
            other is null ? [first.Source.Id] : [first.Source.Id, other.Source.Id]);
        f.Task.Status = WorkTaskStatus.Completed;
        if (scenario == "publication")
        {
            f.Task.StageAssignments.Single(a => a.StageKey == "development").OrganizationUserId = f.Manager.Id;
            f.Task.AccountableOrganizationUserId = f.Manager.Id;
        }
        await f.Db.SaveChangesAsync();
        var sequential = scenario is "sequential" or "clock-regression";
        if (sequential)
        {
            var sameTime = DateTimeOffset.UtcNow;
            Assert.True(await AcceptedDocumentDependencies.BindAsync(f.Db, plan, consumer.Task, sameTime, default));
            await f.Db.SaveChangesAsync();
            last = AcceptedCorrection(f, first.Repair, first.Revision);
            retainedAccepted = last.Plan.ScopesJson;
            await f.Db.SaveChangesAsync();
            var later = scenario == "clock-regression" ? sameTime.AddMinutes(-1) : sameTime;
            Assert.True(await AcceptedDocumentDependencies.BindAsync(f.Db, plan, consumer.Task, later, default));
            await f.Db.SaveChangesAsync();
        }
        if (scenario == "publication")
        {
            await f.Service.ControlAsync(f.Org, f.Manager.Id, new(plan.Id, plan.Revision, "activate", "with-current-inputs"));
            f.Db.ChangeTracker.Clear();
        }
        var protection = new EphemeralDataProtectionProvider();
        async Task Pulse()
        {
            await using var fresh = new CSweetDbContext(options);
            await new WorkOrchestrator(fresh, new AgentWorkInbox(fresh, protection, TimeProvider.System), null!,
                new WorkDispatchRecoveryTests.Runtime(fresh), [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
        }
        await Pulse();
        await Pulse(); // Fresh scheduler over retained platform state; no duplicate dispatch/binding.
        await using var db = new CSweetDbContext(options);
        var current = await db.CoreWorkTasks.Include(t => t.Dependencies).SingleAsync(t => t.Id == consumer.Task.Id);
        Assert.Equal(consumer.Task.Id, current.Id);
        Assert.Equal(consumer.Task.AssignmentRevision, current.AssignmentRevision);
        Assert.Equal(consumer.Task.PlanningRevision, current.PlanningRevision);
        Guid[] expectedInputs = other is null ? [last.Repair.Id] : [last.Repair.Id, other.Repair.Id];
        Assert.Equal(expectedInputs, WorkDeliveryService.Decode<WorkItemPlanningSpecification>(current.PlanningSpecificationJson!).DependencyItemIds);
        Assert.Equal(expectedInputs, WorkDeliveryService.Decode<WorkItemDeliverySpecification>(current.DeliverySpecificationJson!).DependencyItemIds);
        Assert.Equal(expectedInputs.Order(), current.Dependencies.Select(d => d.DependsOnWorkItemId).Order());
        var declared = await AcceptedDocumentDependencies.DeclaredPlanningAsync(db, current,
            WorkDeliveryService.Decode<WorkItemPlanningSpecification>(current.PlanningSpecificationJson!), default);
        Assert.Equal(scenario == "direct-release" ? new[] { first.Repair.Id } :
            other is null ? [first.Source.Id] : [first.Source.Id, other.Source.Id], declared!.DependencyItemIds);
        var bindingCount = scenario == "direct-release" ? 0 : sequential ? 2 : 1;
        Assert.Equal(bindingCount,
            await db.WorkItemActivities.CountAsync(a => a.WorkItemId == current.Id && a.EventType == AcceptedDocumentDependencies.Event));
        var keyPrefix = $"{AcceptedDocumentDependencies.Event}:{current.Id:N}:";
        Assert.Equal(bindingCount,
            await db.AgentPlatformEventOutbox.CountAsync(a => a.IdempotencyKey.StartsWith(keyPrefix)));
        Assert.Equal(retainedSource, (await db.CoreWorkTasks.SingleAsync(t => t.Id == first.Source.Id)).DeliverySpecificationJson);
        Assert.Equal(retainedAccepted, (await db.WorkDeliveryPlans.SingleAsync(p => p.Id == last.Plan.Id)).ScopesJson);
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = consumer.Installation.Id,
            TickId = Guid.NewGuid(), RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        db.Add(runtime); await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(),
            AgentInstallationId = consumer.Installation.Id, RuntimeInstanceId = runtime.Id, TickId = runtime.TickId };
        var lease = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(current.Id, assignment.TaskItemId);
        Assert.Equal(consumer.Stage.Id, assignment.StageExecutionId);
        Assert.Equal(consumer.Installation.Id, assignment.AgentInstallationId);
        Assert.Equal(1, assignment.Attempt);
        var provenance = assignment.Evidence.Where(e => e.Kind == "dependency-correction.v1").ToArray();
        Assert.Equal(bindingCount, provenance.Length);
        if (sequential)
        {
            var hops = provenance.Select(e => Assert.Single(JsonSerializer.Deserialize<AcceptedDocumentDependencies.Binding[]>(
                e.Value, JsonSerializerOptions.Web)!)).ToArray();
            Assert.Equal((first.Source.Id, first.Repair.Id), (hops[0].SourceItemId, hops[0].ReplacementItemId));
            Assert.Equal((first.Repair.Id, last.Repair.Id), (hops[1].SourceItemId, hops[1].ReplacementItemId));
        }
        var inputs = assignment.Evidence.Where(e => e.Kind == "dependency-document.v1").ToArray();
        Assert.Equal(expectedInputs.Length, inputs.Length);
        Assert.Contains(inputs, input => JsonSerializer.Deserialize<JsonElement>(input.Value).GetProperty("revisionId").GetGuid() == last.Revision.Id);
        if (other is not null) Assert.Contains(inputs, input => JsonSerializer.Deserialize<JsonElement>(input.Value).GetProperty("revisionId").GetGuid() == other.Revision.Id);
        Assert.Equal(runtime.Id, (await db.AgentWorkAttempts.SingleAsync()).RuntimeInstanceId);
        var output = new Artifact { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            TeamId = f.Board.TeamId, OriginWorkItemId = current.Id, CreatedByOrganizationUserId = f.Author.Id };
        var revision = new CSweet.Domain.Core.ArtifactRevision { Id = Guid.NewGuid(), ArtifactId = output.Id,
            OrganizationId = f.Org, CreatedByOrganizationUserId = f.Author.Id, CreatedByAgentInstallationId = consumer.Installation.Id,
            Content = "Retained input assembled.", ContentSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("Retained input assembled."))) };
        db.AddRange(output, revision); await db.SaveChangesAsync();
        var delivered = new WorkArtifactDelivery(output.Id, revision.Id, revision.ContentSha256);
        var worker = new AgentTestHost(new CorrectedConsumer(delivered), new AgentTestRuntime());
        var result = await worker.ExecuteCapabilityAsync(lease.Name, lease.Payload);
        Assert.True(result.Succeeded, result.Error);
        await inbox.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken,
            new(true, result.Value, null), default);
        await Pulse();
        var replay = new AgentTestHost(new CorrectedConsumer(delivered), new AgentTestRuntime());
        var replayed = await replay.ExecuteCapabilityAsync(lease.Name, lease.Payload);
        await inbox.CompleteAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, replayed.Value, null), default);
        await Pulse();
        db.ChangeTracker.Clear();
        Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == consumer.Stage.Id).ToListAsync());
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "attempt.result.accepted" && e.StageExecutionId == consumer.Stage.Id).ToListAsync());
        Assert.Equal(WorkItemExecutionStatus.Completed, (await db.WorkItemExecutions.SingleAsync(e => e.WorkItemId == current.Id)).Status);
        Assert.Null(await inbox.ClaimAsync(session, default));
    }

    [Fact]
    public async Task Release_only_document_without_accepted_corrective_lineage_cannot_supply_Story_inputs()
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var proof = AcceptedCorrection(f);
        proof.Original.CorrectionsJson = "[]";
        proof.Plan.ScopesJson = WorkDeliveryService.Encode(WorkDeliveryService.Scopes(proof.Plan)
            .Select(s => s with { Scope = "Release", ItemId = null }).ToArray());
        var consumer = AddConsumer(f, plan, proof.Repair.Id);
        await f.Db.SaveChangesAsync();
        var evidence = await WorkOrchestrator.ReadDependencyEvidenceAsync(f.Db, f.Org, f.Board, [proof.Repair.Id], default,
            includeCode: false, includeQualityReceipts: true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WorkArtifactRepositoryInput.PreflightDocumentsAsync(f.Db, consumer.Task,
            WorkDeliveryService.Decode<WorkItemDeliverySpecification>(consumer.Task.DeliverySpecificationJson!), [proof.Repair.Id], evidence, default));
        Assert.Empty(f.Db.AgentWorkItems);
    }

    [Theory]
    [InlineData("unreviewed")]
    [InlineData("wrong-revision")]
    [InlineData("open-finding")]
    [InlineData("pending")]
    [InlineData("wrong-manager")]
    [InlineData("wrong-project")]
    [InlineData("changed-pin")]
    [InlineData("changed-obligation")]
    [InlineData("ambiguous")]
    [InlineData("cycle")]
    [InlineData("started")]
    [InlineData("approval")]
    [InlineData("aggregate-captured")]
    public async Task Superseded_dependency_is_not_inherited_without_current_accepted_authority(string scenario)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var proof = AcceptedCorrection(f);
        var consumer = AddConsumer(f, plan, proof.Source.Id);
        var link = WorkDeliveryService.Corrections(proof.Original).Single();
        switch (scenario)
        {
            case "unreviewed": f.Db.WorkStageExecutions.Local.Single(s => s.ItemExecution?.WorkItemId == proof.Repair.Id && s.StageKey == "quality").LastOutcomeCode = "rejected"; break;
            case "wrong-revision": proof.Accepted.CandidateJson = WorkDeliveryService.Encode(new WorkDeliveryCandidate("other", proof.Plan.ScopeRevision, [],
                [new(proof.Repair.Id, proof.Revision.ArtifactId, Guid.NewGuid(), proof.Revision.ContentSha256!)])); break;
            case "open-finding": proof.Finding.Status = "Open"; break;
            case "pending": link = link with { Status = "Assigned" }; break;
            case "wrong-manager": proof.Plan.ManagerOrganizationUserId = f.Qa.Id; break;
            case "wrong-project": proof.Plan.WorkstreamId = Guid.NewGuid(); break;
            case "changed-pin": proof.Repair.PlanningRevision++; break;
            case "changed-obligation": proof.Repair.DeliverySpecificationJson = WorkDeliveryService.Encode(
                WorkDeliveryService.Decode<WorkItemDeliverySpecification>(proof.Repair.DeliverySpecificationJson!) with { Requirements = ["Different"] }); break;
            case "ambiguous": proof.Original.CorrectionsJson = WorkDeliveryService.Encode(new[] { link, link with { Id = Guid.NewGuid() } }); break;
            case "cycle": link = link with { FollowUpPlanId = proof.Original.Id }; break;
            case "started": f.Db.WorkExecutionAttempts.Add(new() { Id = Guid.NewGuid(), StageExecutionId = consumer.Stage.Id, Attempt = 1 }); break;
            case "approval": f.Db.WorkItemApprovals.Add(new() { Id = Guid.NewGuid(), WorkItemId = consumer.Task.Id, OrganizationId = f.Org, Status = "Approved" }); break;
            case "aggregate-captured": f.Db.WorkDeliveryExecutions.Local.First(e => e.PlanId == plan.Id).CandidateJson = "{}"; break;
        }
        if (scenario != "ambiguous") proof.Original.CorrectionsJson = WorkDeliveryService.Encode(new[] { link });
        await f.Db.SaveChangesAsync();
        var original = consumer.Task.DeliverySpecificationJson;
        var error = await Record.ExceptionAsync(() => AcceptedDocumentDependencies.BindAsync(f.Db, plan, consumer.Task, DateTimeOffset.UtcNow, default));
        Assert.True(error is InvalidOperationException or UnauthorizedAccessException, error?.ToString() ?? "Invalid corrective authority was accepted.");
        Assert.Equal(original, consumer.Task.DeliverySpecificationJson);
        Assert.DoesNotContain(f.Db.WorkItemActivities.Local, a => a.EventType == AcceptedDocumentDependencies.Event);
    }

    private sealed record CorrectionProof(WorkTask Source, WorkTask Repair, CSweet.Domain.Core.ArtifactRevision Revision,
        WorkDeliveryPlan Original, WorkDeliveryPlan Plan, WorkDeliveryExecution Accepted, WorkDeliveryFinding Finding);
    private static CorrectionProof AcceptedCorrection(HierarchicalDeliveryServiceTests.Fixture f, WorkTask? source = null,
        CSweet.Domain.Core.ArtifactRevision? sourceRevision = null)
    {
        if (source is null) (source, sourceRevision) = AddPriorSpecification(f, "retained-cancelled");
        var original = f.Db.WorkDeliveryPlans.Local.Single(p => p.Id == WorkDeliveryService.Decode<WorkItemDeliverySpecification>(source.DeliverySpecificationJson!).DeliveryPlanId);
        var (repair, revision) = AddPriorSpecification(f, "retained-cancelled");
        var next = f.Db.WorkDeliveryPlans.Local.Single(p => p.Id == WorkDeliveryService.Decode<WorkItemDeliverySpecification>(repair.DeliverySpecificationJson!).DeliveryPlanId);
        repair.ParentWorkTaskId = source.ParentWorkTaskId;
        repair.DeliverySpecificationJson = WorkDeliveryService.Encode(WorkDeliveryService.Decode<WorkItemDeliverySpecification>(repair.DeliverySpecificationJson!)
            with { DependencyItemIds = [source.Id] });
        var scope = WorkDeliveryService.Scopes(next).Single();
        next.ScopesJson = WorkDeliveryService.Encode(new[] { scope with { ItemId = repair.ParentWorkTaskId,
            ChildDeliveryDigests = new Dictionary<Guid, string> { [repair.Id] = WorkDeliveryService.TaskDeliveryDigest(repair,
                f.Db.WorkItemStageAssignments.Local.Where(a => a.WorkItemId == repair.Id).ToArray()) } } });
        original.Status = "Cancelled";
        var rejected = f.Db.WorkDeliveryExecutions.Local.SingleOrDefault(e => e.PlanId == original.Id && e.Scope == "Release") ??
            new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = original.Id, BoardId = f.Board.Id,
            ScopeRevision = original.ScopeRevision, Scope = "Release", Status = "Superseded", CandidateJson = WorkDeliveryService.Encode(
                new WorkDeliveryCandidate("rejected", original.ScopeRevision, [], [new(source.Id, sourceRevision!.ArtifactId, sourceRevision.Id, sourceRevision.ContentSha256!)])) };
        rejected.Status = "Superseded";
        var rejectedDigest = WorkDeliveryService.Candidate(rejected)!.Digest;
        var finding = new WorkDeliveryFinding { Id = Guid.NewGuid(), PlanId = original.Id, OrganizationId = f.Org,
            ExecutionId = rejected.Id, CandidateDigest = rejectedDigest, Status = "Resolved" };
        original.CorrectionsJson = WorkDeliveryService.Encode(new[] { new WorkDeliveryCorrection(Guid.NewGuid(), rejected.Id, rejectedDigest, f.Board.Id,
            f.Manager.Id, "Completed", 3, [finding.Id], source.Id, next.Id, [repair.Id]) });
        var accepted = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = next.Id, BoardId = f.Board.Id,
            ScopeRevision = next.ScopeRevision, Scope = "Release", Status = "Completed", CandidateJson = WorkDeliveryService.Encode(
                new WorkDeliveryCandidate("accepted", next.ScopeRevision, [], [new(repair.Id, revision.ArtifactId, revision.Id, revision.ContentSha256!)])) };
        if (f.Db.Entry(rejected).State == EntityState.Detached) f.Db.Add(rejected);
        f.Db.AddRange(finding, accepted);
        return new(source, repair, revision, original, next, accepted, finding);
    }

    private static CorrectionProof AddSecondMappedInput(HierarchicalDeliveryServiceTests.Fixture f, CorrectionProof first)
    {
        var (source, originalRevision) = AddPriorSpecification(f, "retained-cancelled");
        var (repair, revision) = AddPriorSpecification(f, "retained-cancelled");
        source.ParentWorkTaskId = repair.ParentWorkTaskId = first.Source.ParentWorkTaskId;
        source.DeliverySpecificationJson = WorkDeliveryService.Encode(WorkDeliveryService.Decode<WorkItemDeliverySpecification>(source.DeliverySpecificationJson!)
            with { DeliveryPlanId = first.Original.Id });
        repair.DeliverySpecificationJson = WorkDeliveryService.Encode(WorkDeliveryService.Decode<WorkItemDeliverySpecification>(repair.DeliverySpecificationJson!)
            with { DeliveryPlanId = first.Plan.Id, DependencyItemIds = [source.Id] });
        void Pin(WorkDeliveryPlan plan, WorkTask task)
        {
            var scope = WorkDeliveryService.Scopes(plan).Single();
            plan.ScopesJson = WorkDeliveryService.Encode(new[] { scope with { ChildIds = [.. scope.ChildIds, task.Id],
                ChildPlanningRevisions = new Dictionary<Guid, long>(scope.ChildPlanningRevisions) { [task.Id] = task.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid, string>(scope.ChildDeliveryDigests) { [task.Id] = WorkDeliveryService.TaskDeliveryDigest(task,
                    f.Db.WorkItemStageAssignments.Local.Where(a => a.WorkItemId == task.Id).ToArray()) } } });
        }
        Pin(first.Original, source); Pin(first.Plan, repair);
        var rejected = f.Db.WorkDeliveryExecutions.Local.Single(e => e.PlanId == first.Original.Id && e.Scope == "Release");
        var before = WorkDeliveryService.Candidate(rejected)!;
        rejected.CandidateJson = WorkDeliveryService.Encode(before with { Documents = [.. before.Documents,
            new(source.Id, originalRevision.ArtifactId, originalRevision.Id, originalRevision.ContentSha256!)] });
        var accepted = WorkDeliveryService.Candidate(first.Accepted)!;
        first.Accepted.CandidateJson = WorkDeliveryService.Encode(accepted with { Documents = [.. accepted.Documents,
            new(repair.Id, revision.ArtifactId, revision.Id, revision.ContentSha256!)] });
        var link = WorkDeliveryService.Corrections(first.Original).Single();
        first.Original.CorrectionsJson = WorkDeliveryService.Encode(new[] { link with {
            SourceItemIds = [first.Source.Id, source.Id], RemediationTaskIds = [first.Repair.Id, repair.Id] } });
        return new(source, repair, revision, first.Original, first.Plan, first.Accepted, first.Finding);
    }

    private static (WorkTask Task, AgentInstallation Installation, WorkStageExecution Stage) AddConsumer(
        HierarchicalDeliveryServiceTests.Fixture f, WorkDeliveryPlan plan, params Guid[] sources)
    {
        var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            ParentWorkTaskId = f.Story.Id, Identifier = "ASSEMBLY-34", IsExecutable = true, Kind = WorkItemKind.Task,
            Status = WorkTaskStatus.Ready, PlanningRevision = 1, AssignmentRevision = 1,
            PlanningSpecificationJson = WorkDeliveryService.Encode(new WorkItemPlanningSpecification(["Assemble"], ["Traceable"])
                { DeliveryKind = "Artifact", DependencyItemIds = sources }),
            DeliverySpecificationJson = WorkDeliveryService.Encode(new WorkItemDeliverySpecification(Guid.Empty, ["Assemble"], ["Traceable"])
                { DeliveryKind = "Artifact", DeliveryPlanId = plan.Id, DependencyItemIds = sources }) };
        foreach (var source in sources) task.Dependencies.Add(new() { WorkItemId = task.Id, DependsOnWorkItemId = source }); f.Db.Add(task);
        var (installation, assignment, stage) = AddReportStage(f, task);
        f.Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation, SubjectId = installation.Id,
            ScopeKind = CSweet.Domain.Security.GrantScopeKind.Board, ScopeId = f.Board.Id,
            Action = CSweet.Contracts.WorkManagement.WorkItemActions.Read });
        var scopes = WorkDeliveryService.Scopes(plan).ToArray();
        var story = scopes.Single(s => s.Scope == "Story");
        scopes[Array.IndexOf(scopes, story)] = story with { ChildIds = [.. story.ChildIds, task.Id],
            ChildPlanningRevisions = new Dictionary<Guid, long>(story.ChildPlanningRevisions) { [task.Id] = task.PlanningRevision },
            ChildDeliveryDigests = new Dictionary<Guid, string>(story.ChildDeliveryDigests) { [task.Id] = WorkDeliveryService.TaskDeliveryDigest(task, [assignment]) } };
        plan.ScopesJson = WorkDeliveryService.Encode(scopes);
        var policy = f.Db.WorkOrchestrationPolicyRevisions.Local.Single(p => p.Stages.Any(s => s.Key == "specialist-execution"));
        policy.Stages.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, Key = "done",
            Type = WorkOrchestrationStageType.Terminal, IsSuccessfulTerminal = true });
        policy.Transitions.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, FromStageKey = "specialist-execution", OutcomeCode = "completed", ToStageKey = "done" });
        return (task, installation, stage);
    }

    private sealed class CorrectedConsumer(WorkArtifactDelivery delivery) : CSweetAgentBase
    {
        public override string AgentId => "example.accepted-input-consumer";
        public override string Version => "1.0.0";
        protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken ct)
        {
            var assignment = request.Arguments.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            return Task.FromResult(AgentWorkResult.Success(new WorkExecutionOutcomeV1(assignment.StageExecutionId,
                assignment.AttemptId, "Completed", "completed", "Assembled retained accepted input", delivery.ToOutput(), [], [])));
        }
    }
}
