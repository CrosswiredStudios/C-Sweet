using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public void Artifact_read_accepts_optional_decision_flag_and_rejects_invalid_fields()
    {
        var schema = McpToolCatalog.Registered.Single(t => t.Capability == PlatformCapabilities.ArtifactRead).InputSchema;
        var artifactId = Guid.NewGuid();
        void Validate(object input) => JsonSchemaValidator.Validate(JsonSerializer.SerializeToElement(input), schema);

        Validate(new { artifactId, includeArchived = false });
        Validate(new { artifactId, includeArchived = false, includeAcceptedDecisions = true });
        Assert.Throws<InvalidOperationException>(() => Validate(new { artifactId, includeAcceptedDecisions = "true" }));
        Assert.Throws<InvalidOperationException>(() => Validate(new { artifactId, includeAllDecisions = true }));
    }

    private sealed class PlayableCaptureAttribute : FactAttribute
    {
        public PlayableCaptureAttribute(bool live = false)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_PLAYABLE_CAPTURE")) ||
                live && Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_MODE") != "live")
                Skip = "Requires private saved board evidence and, for the live case, the checkpoint model.";
        }
    }

    [PlayableCapture, Trait("Category", "AgentHarness")]
    public Task Saved_missing_pipeline_is_routed_once() => ReplayPipelineAsync(false);

    [PlayableCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_pipeline_repair_handoff() => ReplayPipelineAsync(true);

    private static async Task ReplayPipelineAsync(bool live)
    {
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_PLAYABLE_CAPTURE")!));
        var saved = file.RootElement;
        await using var platform = new FreshTeamSprintPlatform();
        await platform.RestoreCloseoutAsync(saved);
        var cards = saved.GetProperty("cards").EnumerateArray().Select(r => SavedCommitment(r, platform.Gabriel.OrganizationUserId)).ToArray();
        var team = new PlanningTeam(platform, new FirstSprintModel(false), planningCard: cards.First(),
            manager: platform.SavedParticipants.Single(p => p.Role == "game-director").OrganizationUserId, restoreTeam: true);
        team.RestoreRecovery(saved, cards);
        await team.ConnectSavedModelsAsync(live);
        await team.ReplayPipelineHintAsync(live);
    }

    [PlayableCapture, Trait("Category", "AgentHarness")]
    public Task Saved_approval_retry_leases_original_manager_once() => ReplayApprovalAsync(false);

    [PlayableCapture, Trait("Category", "AgentHarness")]
    public Task Saved_approval_with_unavailable_role_keeps_the_retry() => ReplayApprovalAsync(false, omitRole: true);

    [PlayableCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_owner_correction_through_release_acceptance() =>
        ReplayApprovalAsync(true, checkHold: true, correctReference: true, throughAcceptance: true);

    [PlayableCapture, Trait("Category", "AgentHarness")]
    public Task Saved_returned_approval_escalates_once() => ReplayApprovalAsync(false, checkHold: true);

    [PlayableCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_returned_approval_escalates_once() => ReplayApprovalAsync(true, checkHold: true);

    [PlayableCapture, Trait("Category", "AgentHarness")]
    public Task Saved_pitch_correction_returns_to_independent_QA() =>
        ReplayApprovalAsync(false, checkHold: true, correctReference: true);

    [PlayableCapture(true), Trait("Category", "AgentHarness"), Trait("Category", "LiveModel")]
    public Task Live_saved_pitch_correction_returns_to_independent_QA() =>
        ReplayApprovalAsync(true, checkHold: true, correctReference: true);

    private static async Task ReplayApprovalAsync(bool live, bool omitRole = false, bool checkHold = false, bool correctReference = false,
        bool throughAcceptance = false)
    {
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_PLAYABLE_CAPTURE")!));
        var saved = file.RootElement;
        await using var platform = new FreshTeamSprintPlatform();
        await platform.RestoreCloseoutAsync(saved);
        var db = platform.Db;
        var owner = saved.GetProperty("owners").EnumerateArray().Single();
        var role = saved.GetProperty("roles").EnumerateArray().Single();
        // Negative control: an unavailable role cannot establish the owner's current responsibility.
        if (!omitRole)
            db.CoreRoles.Add(new()
            {
                Id = role.GetProperty("Id").GetGuid(),
                Name = role.GetProperty("Name").GetString()!,
                OrganizationId = role.GetProperty("OrganizationId").GetGuid()
            });
        db.CoreOrganizationUsers.Add(new()
        {
            Id = owner.GetProperty("Id").GetGuid(),
            OrganizationId = platform.Organization,
            EmployeeType = Enum.Parse<EmployeeType>(owner.GetProperty("EmployeeType").GetString()!),
            PermissionLevel = Enum.Parse<OrganizationPermissionLevel>(owner.GetProperty("PermissionLevel").GetString()!),
            RoleId = owner.GetProperty("RoleId").GetGuid(),
            IsActive = owner.GetProperty("IsActive").GetBoolean()
        });
        await db.SaveChangesAsync();
        var held = await db.WorkItemExecutions.AsNoTracking().Include(x => x.Stages).SingleAsync(x => x.ItemIdentifier.EndsWith("-35"));
        var stage = held.Stages.Single(s => s.StageKey == held.CurrentStageKey);
        Assert.Equal("Blocked", stage.Status.ToString());
        Assert.Equal("agent-failure:v1;code=agent.rejected;retryable=false", stage.LastError);
        Assert.Equal(platform.Gabriel.AgentInstallationId, stage.AgentInstallationId);
        var cards = saved.GetProperty("cards").EnumerateArray().Select(r => SavedCommitment(r, platform.Gabriel.OrganizationUserId)).ToArray();
        var team = new PlanningTeam(platform, new FirstSprintModel(false), planningCard: cards.First(),
            manager: platform.SavedParticipants.Single(p => p.Role == "game-director").OrganizationUserId, restoreTeam: true);
        team.RestoreRecovery(saved, cards);
        await team.ConnectSavedModelsAsync(live);
        if (omitRole) team.WithoutOtherPortfolioWork();
        var classifications = 0;
        if (!live) team.SetModel(platform.Gabriel, "scripted", (request, _) =>
        {
            if (request.GetProperty("messages")[0].GetProperty("text").GetString()!.Contains("unresolved requirement"))
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                    question = "How should we resolve the discrepancy between the bundle and original pitch?",
                    blockingImpact = "Production and hiring remain on hold until the CEO's exact decision is verified.",
                    choices = new[] {
                        new { label = "Refer to CEO", consequences = "The team waits for the CEO.", impact = "Only the CEO can confirm the scope.",
                            followThrough = "Present both identifiers and wait for evidence before resuming the verification." },
                        new { label = "Review source mapping", consequences = "Clarifying the mapping takes extra review.", impact = "The gate stays open.",
                            followThrough = "Independently review both signed documents without assuming approval." }
                    }, recommendedChoice = 0 }) });
            if (++classifications == 1)
            {
                Assert.Contains("Return only a JSON object", request.GetProperty("messages")[0].GetProperty("text").GetString());
                // First line of the retained non-JSON reply. The SDK must request a corrected classification.
                return Task.FromResult<object>(new { text = "verifyReturnedDecision: true - reporting a missing returned record for independent validation." });
            }
            return Task.FromResult<object>(new { text = """{"verifyReturnedDecision":true}""" });
        });
        var wake = saved.GetProperty("wake")[0];
        var at = wake.GetProperty("CreatedAt").GetDateTimeOffset();
        var review = new AgentAttentionReviewDueEvent(wake.GetProperty("SourceId").GetGuid(), at, at.AddMinutes(5),
            AgentAttentionReasons.Recovered);
        Console.WriteLine($"Saved {saved.GetProperty("captured")} {held.ItemIdentifier}, stage {stage.Id}, owner {stage.AgentInstallationId}");
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(review);
        await team.StartHostsAsync();
        await team.DeliverStoppedAsync(review with { TriggerCategory = "work.stage-stopped", CorrelationId = stage.Id });
        var claimed = await platform.ClaimAsync(platform.Gabriel, live);
        if (omitRole)
        {
            Assert.Null(claimed);
            Assert.Equal(1, await db.WorkExecutionAttempts.CountAsync(x => x.StageExecutionId == stage.Id));
            Assert.Equal("Blocked", (await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id)).Status.ToString());
            return;
        }
        if (claimed is null)
        {
            var current = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == stage.Id);
            Console.WriteLine($"After replay {current.Status} {current.LastError} {current.LastSummary}");
            foreach (var call in team.CallsOf(platform.Gabriel).TakeLast(25)) Console.WriteLine(call.Capability);
            foreach (var work in db.AgentWorkItems.Where(w => w.AgentInstallationId == platform.Gabriel.AgentInstallationId))
                Console.WriteLine($"Work {work.Name} {work.Status} {work.LastError}");
        }
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(claimed);
        var retry = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(stage.Id, retry.StageExecutionId);
        Assert.Equal(held.WorkItemId, retry.TaskItemId);
        Assert.Equal(2, retry.Attempt);
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(x => x.StageExecutionId == stage.Id));
        var approvalCount = await db.CoreApprovals.CountAsync();
        var result = await team.ExecuteSavedAsync(platform.Gabriel, lease);
        Assert.True(result.Succeeded, result.Error);
        await platform.ReportExecutionAsync(lease, result);
        var delivery = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Console.WriteLine($"Author {delivery.Disposition} {delivery.Summary} {string.Join(" ", delivery.Diagnostics)}");
        if (delivery.Disposition != "Completed") Console.WriteLine(string.Join(" ", team.CallsOf(platform.Gabriel).TakeLast(15).Select(c => c.Capability)));
        Assert.Equal("Completed", delivery.Disposition);
        var artifact = await db.ArtifactRevisions.AsNoTracking().SingleAsync(x => x.Id == delivery.Output.GetProperty("revisionId").GetGuid());
        var receipt = await db.CoreApprovals.SingleAsync(a => a.DecidedByOrganizationUserId == owner.GetProperty("Id").GetGuid());
        Assert.Contains(receipt.Id.ToString("D"), artifact.Content);
        var direction = saved.GetProperty("WorkstreamDecisions").EnumerateArray()
            .Single(d => d.GetProperty("TypeDataJson").ValueKind == JsonValueKind.Object &&
                d.GetProperty("TypeDataJson").GetRawText().Contains(held.WorkItemId.ToString("D")) &&
                d.GetProperty("TypeDataJson").TryGetProperty("purpose", out var purpose) && purpose.GetString() == "work-capacity");
        Assert.Contains(direction.GetProperty("Id").GetString()!, artifact.Content);
        Assert.Contains("No matching CEO decision", artifact.Content);
        Assert.Contains("Hiring activation and production remain blocked", artifact.Content);
        Console.WriteLine($"Submitted mismatch report {artifact.Id} ({artifact.ContentSha256}).");
        Assert.Equal(approvalCount, await db.CoreApprovals.CountAsync());
        var quality = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Quality, live));
        var qaInput = quality.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(held.WorkItemId, qaInput.TaskItemId);
        Assert.Contains(qaInput.PriorOutcomes, previous => previous.AttemptId == delivery.AttemptId &&
            previous.Output.GetProperty("revisionId").GetGuid() == artifact.Id);
        if (!live)
        {
            Assert.Equal(2, classifications);
            if (!checkHold) return;
            var count = retry.Input.Deserialize<WorkExecutionInputV1>(JsonSerializerOptions.Web)!.Planning!.AcceptanceCriteria.Count;
            team.SetModel(platform.Quality, "scripted", (_, _) => Task.FromResult<object>(new {
                text = JsonSerializer.Serialize(new {
                    summary = "The returned record does not show a CEO decision for the package.",
                    criteria = Enumerable.Range(0, count).Select(i => new { satisfied = i != 0,
                        evidence = i == 0 ? "Only the original pitch has a human approval." : "The report retains the hold." }),
                    // Retained findings from the live review that received only the author's assertions.
                    findings = new[] {
                        "CEO recorder identity is asserted only by the artifact; no supplied platform record ties the cited decision to the claimed CEO identity.",
                        "The original approval record and original pitch text are not supplied, while the bundle pitch content field is empty, so the unchanged-pitch text match cannot be verified field-by-field."
                    }
                })
            }));
        }
        var qa = await team.ExecuteSavedAsync(platform.Quality, quality);
        Assert.True(qa.Succeeded, qa.Error);
        var verdict = qa.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Console.WriteLine($"Reviewer {verdict.OutcomeCode} {verdict.Summary}");
        foreach (var diagnostic in verdict.Diagnostics) Console.WriteLine("QA finding " + diagnostic);
        await platform.ReportExecutionAsync(quality, qa);
        if (checkHold)
        {
            Assert.Equal("changes_requested", verdict.OutcomeCode);
            var priorDecisions = await db.WorkstreamDecisions.Select(d => d.Id).ToArrayAsync();
            var revisionCount = await db.ArtifactRevisions.CountAsync();
            await team.StartHostsAsync();
            var rework = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Gabriel, live));
            var again = rework.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(held.WorkItemId, again.TaskItemId);
            Assert.Contains(again.PriorOutcomes, o => o.AttemptId == verdict.AttemptId);
            var rechecked = await team.ExecuteSavedAsync(platform.Gabriel, rework);
            Assert.True(rechecked.Succeeded, rechecked.Error);
            var outcome = rechecked.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Console.WriteLine($"Reassessment {outcome.Disposition} {string.Join(", ", outcome.Diagnostics)}");
            Assert.Equal(WorkExecutionDispositions.Blocked, outcome.Disposition);
            Assert.Contains(WorkExecutionDiagnostics.DecisionRequired, outcome.Diagnostics);
            await platform.ReportExecutionAsync(rework, rechecked);
            for (var replay = 0; replay < 2; replay++)
            {
                await team.StartHostsAsync();
                await team.DeliverStoppedAsync(review with { TriggerCategory = "work.stage-stopped", CorrelationId = again.StageExecutionId });
                var request = Assert.Single(await db.WorkstreamDecisions.AsNoTracking()
                    .Where(d => !priorDecisions.Contains(d.Id)).ToListAsync());
                Assert.Equal(platform.Project, request.WorkstreamId);
                Assert.Equal("Pending", request.Status.ToString());
                Console.WriteLine($"Decision requested {request.Id} {request.Summary}");
                Assert.Equal(revisionCount, await db.ArtifactRevisions.CountAsync());
                Assert.Equal(approvalCount, await db.CoreApprovals.CountAsync());
            }
            var pending = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => !priorDecisions.Contains(d.Id));
            if (!live)
            {
                var director = platform.SavedParticipants.Single(a => a.Role == "game-director");
                team.SetModel(director, "scripted", (input, _) =>
                {
                    object reply = input.GetRawText().Contains("selected immediate action")
                        ? new { change = (object?)null }
                        : new { optionId = pending.RecommendedOptionId, rationale = "Refer the discrepancy to the CEO. Retain the production hold." };
                    return Task.FromResult<object>(new { text = JsonSerializer.Serialize(reply) });
                });
            }
            await team.ReplayPlanningRequestAsync(pending);
            Assert.Equal(revisionCount, await db.ArtifactRevisions.CountAsync());
            Assert.Equal(approvalCount, await db.CoreApprovals.CountAsync());
            Assert.Equal("Blocked", (await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Id == again.StageExecutionId)).Status.ToString());
            if (!correctReference) return;

            // Explicit owner input is a separate intervention through the normal executive decision service.
            // Do not modify the captured approval, the criteria or the execution to simulate progress.
            var correction = await team.CorrectOriginalReferenceAsync(pending.Id, owner.GetProperty("Id").GetGuid());
            var pickup = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Gabriel, live));
            var input = pickup.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(held.WorkItemId, input.TaskItemId);
            Assert.Equal(again.StageExecutionId, input.StageExecutionId);
            Assert.Equal(again.Attempt + 1, input.Attempt);
            var filed = await team.ExecuteSavedAsync(platform.Gabriel, pickup);
            Assert.True(filed.Succeeded, filed.Error);
            var revised = filed.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Console.WriteLine($"Corrected evidence {revised.Disposition} {revised.Summary}");
            Assert.Equal("Completed", revised.Disposition);
            await platform.ReportExecutionAsync(pickup, filed);
            var record = await db.ArtifactRevisions.AsNoTracking().SingleAsync(r => r.Id == revised.Output.GetProperty("revisionId").GetGuid());
            Assert.Contains(correction.Id.ToString("D"), record.Content);
            Assert.Contains(receipt.Id.ToString("D"), record.Content);
            Assert.Contains(receipt.ArtifactRevisionId!.Value.ToString("D"), record.Content);
            Assert.Equal(revisionCount + 1, await db.ArtifactRevisions.CountAsync());
            Assert.Equal(approvalCount, await db.CoreApprovals.CountAsync());
            await team.StartHostsAsync();
            var independent = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Quality, live));
            var check = independent.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
            Assert.Equal(input.TaskItemId, check.TaskItemId);
            Assert.Contains(check.PriorOutcomes, o => o.AttemptId == revised.AttemptId && o.Output.GetProperty("revisionId").GetGuid() == record.Id);
            if (!live) team.SetModel(platform.Quality, "scripted", (request, _) =>
            {
                var prompt = request.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString())
                    .Single(t => t!.Contains("independent-pitch-decision"));
                using var review = JsonDocument.Parse(prompt!);
                var evidence = review.RootElement.GetProperty("reviewEvidence").EnumerateArray()
                    .Single(e => e.GetProperty("kind").GetString() == "independent-pitch-decision");
                using var proof = JsonDocument.Parse(evidence.GetProperty("value").GetString()!);
                var confirmed = proof.RootElement.GetProperty("returnedDecision");
                Assert.Equal(correction.Id, confirmed.GetProperty("id").GetGuid());
                Assert.Equal(owner.GetProperty("Id").GetGuid(), confirmed.GetProperty("decidedByOrganizationUserId").GetGuid());
                Assert.Equal(receipt.Id, proof.RootElement.GetProperty("originalApproval").GetProperty("id").GetGuid());
                Assert.True(proof.RootElement.GetProperty("embeddedPitchMatchesOriginalExactly").GetBoolean());
                Assert.False(string.IsNullOrWhiteSpace(proof.RootElement.GetProperty("originalPitchText").GetString()));
                var count = review.RootElement.GetProperty("acceptanceCriteria").GetArrayLength();
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new {
                    summary = "The original text and both independent records match.",
                    criteria = Enumerable.Range(0, count).Select(_ => new { satisfied = true, evidence = "Compared both platform records and the unchanged text." }),
                    findings = Array.Empty<string>()
                }) });
            });
            var inspected = await team.ExecuteSavedAsync(platform.Quality, independent);
            Assert.True(inspected.Succeeded, inspected.Error);
            var final = inspected.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
            Console.WriteLine($"Independent QA {final.OutcomeCode} {final.Summary}");
            foreach (var finding in final.Diagnostics) Console.WriteLine($"Remaining finding {finding}");
            await platform.ReportExecutionAsync(independent, inspected);
            var completed = await db.WorkItemExecutions.AsNoTracking().SingleAsync(e => e.Id == held.Id);
            Console.WriteLine($"After verification {completed.Status} {completed.CurrentStageKey}");
            Assert.Equal("passed", final.OutcomeCode);
            var verified = Assert.Single(final.Evidence, e => e.Kind == "pitch-confirmation-receipt");
            Assert.Contains(correction.Id.ToString("D"), verified.Value);
            Assert.Contains(receipt.Id.ToString("D"), verified.Value);
            Assert.DoesNotContain("originalPitchText", verified.Value);
            Assert.Equal("Completed", completed.Status.ToString());
            if (!throughAcceptance)
            {
                await platform.AdvanceDeliveryAsync();
                var reviewLease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor, live));
                var aggregate = reviewLease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Equal("technical-review", aggregate.StageKey);
                Assert.Equal(platform.Victor.AgentInstallationId, aggregate.AgentInstallationId);
                var candidate = Assert.Single(aggregate.Candidate!.Documents, d => d.ItemId == held.WorkItemId);
                Assert.Equal(record.Id, candidate.RevisionId);
                Assert.Equal(record.ContentSha256, candidate.Sha256);
                var evidence = await platform.RecoveryService.ReadEvidenceAsync(platform.Organization, platform.Victor.OrganizationUserId,
                    new(aggregate.DeliveryPlanId!.Value, aggregate.ExecutionId));
                Assert.Equal(record.Content, Assert.Single(evidence.Documents, d => d.RevisionId == record.Id).Content);
                Assert.Contains(verified, Assert.Single(evidence.Children, c => c.ItemId == held.WorkItemId).Quality!.Evidence);
                Console.WriteLine($"Release technical reviewer leased the corrected revision {candidate.RevisionId}.");
                return;
            }
        }
        Assert.Equal("Completed", (await db.WorkItemExecutions.AsNoTracking().SingleAsync(e => e.Id == held.Id)).Status.ToString());
        Console.WriteLine("Recovered " + held.ItemIdentifier);
        await VerifyAggregateDeliveryAsync(platform, team);
    }

    private static async Task VerifyAggregateDeliveryAsync(FreshTeamSprintPlatform platform, PlanningTeam team,
        Guid? selectedPlan = null, int remainingCorrections = 0)
    {
        var db = platform.Db;
        var planId = selectedPlan ?? (await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Status == "Active")).Id;
        for (int turn = 0; turn < 20; turn++)
        {
            await platform.AdvanceDeliveryAsync();
            var plan = await db.WorkDeliveryPlans.AsNoTracking().Include(p => p.Executions).SingleAsync(p => p.Id == planId);
            Console.WriteLine($"Aggregate {plan.Status} " + string.Join(", ", plan.Executions.Select(e => $"{e.Scope} {e.Status} {e.CurrentStageKey} {e.BlockedReason}")));
            if (remainingCorrections > 0 && CSweet.Infrastructure.WorkManagement.WorkDeliveryService.Corrections(plan)
                .SingleOrDefault(c => c.Status != "Completed") is { } rejection)
            {
                await team.VerifyCorrectiveDeliveryAsync(plan.Id, rejection, remainingCorrections - 1);
                return;
            }
            if (plan.Status != "Active") break;
            foreach (var actor in new[] { platform.Victor, platform.Quality, platform.Gabriel })
            {
                var work = await platform.ClaimAsync(actor, true);
                if (work is null) continue;
                Console.WriteLine($"Pickup {actor.Role} {work.Name}");
                Assert.Equal(WorkManagementCapabilityNames.ExecutionRun, work.Name);
                var decision = await team.ExecuteSavedAsync(actor, work);
                Assert.True(decision.Succeeded, decision.Error);
                var reviewResult = decision.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
                Console.WriteLine($"{reviewResult.OutcomeCode} {reviewResult.Summary}");
                await platform.ReportExecutionAsync(work, decision);
                break;
            }
        }
        Assert.Equal("Completed", (await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == planId)).Status);
    }

    internal sealed partial class PlanningTeam
    {
        public void WithoutOtherPortfolioWork()
        {
            // In the missing-role control only, normal attention continues to unrelated portfolio work.
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            runtime.RegisterCapability<JsonElement, JsonElement[]>("platform.project-approval.read.v1",
                (_, _) => Task.FromResult(Array.Empty<JsonElement>()));
            runtime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead,
                (_, _) => Task.FromResult(new PortfolioResponse([])));
            runtime.RegisterCapability<CreateCommunicationChat, CommunicationAction>(CommunicationCapabilities.ChatCreate,
                (_, _) => throw new PlatformCapabilityException(CommunicationCapabilities.ChatCreate,
                    PlatformCapabilityErrorCode.NotFound, "No portfolio contact in this control."));
        }

        public void RestoreRecovery(JsonElement saved, PersonalTodoItem[] cards)
        {
            reviewingRelease = true;
            foreach (var card in cards) queue.Track(card);
            var director = platform.SavedParticipants.Single(a => a.Role == "game-director");
            var directorRuntime = platforms[director.OrganizationUserId];
            new FreshTeamPlanningQueue(director.OrganizationUserId).Connect(directorRuntime, director.OrganizationUserId);
            platform.ConnectProjectReads(directorRuntime, director);
            RestoreOperatingStates(saved.GetProperty("directorStates"), new OperatingStateFixture(directorRuntime));
            RestoreOperatingStates(saved.GetProperty("states"), producerState);
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            platform.ConnectCloseout(runtime);
            platform.ConnectEvidence(runtime, platform.Gabriel);
            platform.ConnectEvidence(platforms[platform.Quality.OrganizationUserId], platform.Quality);
            foreach (var actor in new[] { platform.Victor, platform.Quality, platform.Gabriel })
                platforms[actor.OrganizationUserId].RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
                    WorkDeliveryCapabilities.Evidence, (r, ct) => platform.RecoveryService.ReadEvidenceAsync(
                        platform.Organization, actor.OrganizationUserId, r, ct));
        }

        private static void RestoreOperatingStates(JsonElement rows, OperatingStateFixture store)
        {
            foreach (var r in rows.EnumerateArray())
            {
                var state = JsonSerializer.Deserialize<AgentOperatingStateResponse>(r.GetProperty("PayloadJson").GetString()!, JsonSerializerOptions.Web)!;
                store.Seed(state with
                {
                    Id = r.GetProperty("Id").GetGuid(),
                    StateKey = r.GetProperty("ExternalKey").GetString()!,
                    Revision = r.GetProperty("Revision").GetInt64(),
                    CreatedAt = r.GetProperty("CreatedAt").GetDateTimeOffset(),
                    UpdatedAt = r.GetProperty("UpdatedAt").GetDateTimeOffset()
                });
            }
        }

        public async Task ReplayPlanningRequestAsync(WorkstreamDecisionRecord request)
        {
            var db = platform.Db;
            var director = platform.SavedParticipants.Single(a => a.Role == "game-director");
            var key = $"{WorkstreamEventNames.DecisionRequestedV1}:{request.Id:N}:{request.Revision}";
            var entry = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(x => x.IdempotencyKey == key);
            var notification = JsonSerializer.Deserialize<GenericResourceEvent>(entry.DataJson, JsonSerializerOptions.Web)!;
            Assert.Equal(request.Id, notification.AggregateId);
            for (int replay = 0; replay < 2; replay++)
            {
                await StartHostsAsync();
                var result = await hosts[director.OrganizationUserId].DeliverEventAsync(entry.EventType, notification, notification.EventId);
                Assert.True(result.Succeeded, result.Error);
                var response = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => d.Id == request.Id);
                Console.WriteLine($"Director {response.Status}: {response.Rationale}");
                Assert.Equal("Superseded", response.Status);
                var next = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => d.SupersedesDecisionId == request.Id);
                Assert.Equal(next.Id, response.SupersededByDecisionId);
                Assert.Equal(director.OrganizationUserId, next.RequestedByOrganizationUserId);
                Console.WriteLine($"Referred {next.Id} to {next.AuthorityRuleKey}: {next.Summary}");
                Assert.Equal("material-strategy-change", next.AuthorityRuleKey);
                Assert.Equal("Pending", next.Status);
                Assert.Null(next.DecidedByOrganizationUserId);
                Assert.Equal("hold", next.RecommendedOptionId);
                var question = JsonSerializer.Deserialize<JsonElement>(next.TypeDataJson!);
                Assert.Equal("video-game.pitch-binding-review.v1", question.GetProperty("kind").GetString());
                var source = question.GetProperty("source").Deserialize<ArtifactPackageMemberDigest>(JsonSerializerOptions.Web)!;
                var document = await db.CoreArtifacts.AsNoTracking().SingleAsync(d => d.Id == source.ArtifactId);
                Assert.Equal(document.AcceptedRevisionId, source.AcceptedRevisionId);
                Assert.Contains(source.ArtifactId.ToString("D"), next.Summary);
                Assert.Contains(source.AcceptedRevisionId.ToString("D"), next.Summary);
                Assert.Contains(source.Sha256, next.Summary);
                Assert.Contains("separately from planning", next.Summary);
                var requester = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(d => d.Id == director.OrganizationUserId);
                var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(u => u.Id == requester.ReportsToOrganizationUserId);
                Assert.Equal(EmployeeType.Human, owner.EmployeeType);
                Assert.Equal(OrganizationPermissionLevel.Owner, owner.PermissionLevel);
                var card = Assert.Single(await db.ExecutiveDecisions.AsNoTracking().ToArrayAsync());
                Assert.Equal(next.Summary, card.Prompt);
                Assert.Equal(ExecutiveDecisionStatus.Pending, card.Status);
                var service = new CSweet.Infrastructure.Communications.ExecutiveDecisionService(db,
                    new CSweet.Infrastructure.Core.ChatTurnService(db));
                var visible = Assert.Single(await service.ListPendingForUserAsync(platform.Organization, owner.Id));
                var choice = Assert.Single(visible.Decision.Options, o => o.Id == "use-original-pitch");
                Assert.Contains(source.Sha256, choice.Description);
                Assert.Contains("separate from planning approval", choice.Description);
                Console.WriteLine($"CEO inbox has one unanswered card {card.Id}.");
            }
        }

        public async Task<WorkstreamDecisionRecord> CorrectOriginalReferenceAsync(Guid previous, Guid owner)
        {
            var db = platform.Db;
            var card = await db.ExecutiveDecisions.AsNoTracking().SingleAsync();
            var service = new CSweet.Infrastructure.Communications.ExecutiveDecisionService(db,
                new CSweet.Infrastructure.Core.ChatTurnService(db));
            var result = await service.AnswerAsync(platform.Organization, card.ConversationId, card.Id, owner,
                new("use-original-pitch", null, $"correct-pitch-reference:{card.Id:N}"));
            Assert.True(result.Succeeded, result.Message);
            var correction = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => d.SupersedesDecisionId == previous);
            Assert.Equal(owner, correction.DecidedByOrganizationUserId);
            Assert.Equal("use-original-pitch", correction.SelectedOptionId);
            Console.WriteLine($"Owner intervention via executive decision {correction.Id} selected {correction.SelectedOptionId}.");
            var key = $"{WorkstreamEventNames.DecisionDecidedV1}:{correction.Id:N}:{correction.Revision}";
            var entry = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(x => x.IdempotencyKey == key);
            var notification = JsonSerializer.Deserialize<GenericResourceEvent>(entry.DataJson, JsonSerializerOptions.Web)!;
            for (var replay = 0; replay < 2; replay++)
            {
                await StartHostsAsync();
                var response = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(entry.EventType, notification, notification.EventId);
                Assert.True(response.Succeeded, response.Error);
            }
            return correction;
        }

        public async Task ReplayPipelineHintAsync(bool live, Guid? retainedAdvice = null)
        {
            var snapshot = await CSweet.Infrastructure.WorkManagement.ProjectPipelines.ReadAsync(platform.Db, platform.Organization, platform.Project, default);
            var failed = snapshot.Runs.First();
            Assert.Equal("Failed", failed.Status);
            Assert.Equal("Release", failed.Trigger);
            Assert.Null(snapshot.Development);
            Assert.False(await new CSweet.AgentHost.Broker.DeliveryEvidenceCapabilityHandler(platform.Db, TimeProvider.System)
                .IsDeployedSiteAsync(platform.Organization, platform.Project, failed.BuildId!.Value, default));
            Assert.Equal("AwaitingImplementation", snapshot.Readiness?.Status);
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            runtime.RegisterCapability<ReadEvaluationSessionRequest, IReadOnlyList<EvaluationSession>>(PlatformCapabilities.EvaluationRead,
                (_, _) => Task.FromResult<IReadOnlyList<EvaluationSession>>([]));
            runtime.RegisterCapability<ReadBuildV2Request, IReadOnlyList<DeliveryBuildV2>>(PlatformCapabilities.BuildRead,
                (_, _) => Task.FromResult<IReadOnlyList<DeliveryBuildV2>>([]));
            var db = platform.Db;
            var run = await db.Set<CSweet.Domain.WorkManagement.PipelineRun>().SingleAsync(r => r.Id == failed.Id);
            var pipeline = await db.Set<CSweet.Domain.WorkManagement.ProjectPipeline>().SingleAsync(p => p.Id == run.PipelineId);
            var project = await db.Workstreams.SingleAsync(p => p.Id == platform.Project);
            await new CSweet.AgentHost.Broker.DeliveryEvidenceCapabilityHandler(db, TimeProvider.System)
                .QueuePipelineNotificationsAsync(project, pipeline, run, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var events = await db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(e => e.EventType == ProjectPipelineCapabilities.Changed).ToArrayAsync();
            var queued = Assert.Single(events, e => e.TargetInstallationId == platform.Gabriel.AgentInstallationId);
            var builder = Assert.Single(events, e => e.TargetInstallationId == platform.Victor.AgentInstallationId);
            Assert.NotEqual(queued.IdempotencyKey, builder.IdempotencyKey);
            Assert.Equal(2, events.Length);
            var hint = JsonSerializer.Deserialize<GenericResourceEvent>(queued.DataJson, JsonSerializerOptions.Web)!;
            for (int i = 0; i < 2; i++)
            {
                await StartHostsAsync();
                var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(queued.EventType, hint, hint.EventId);
                Assert.True(result.Succeeded, result.Error);
            }
            var session = retainedAdvice is null ? Assert.Single(sessions.Values) :
                Assert.Single(sessions, s => s.Key.StartsWith("demo-repair:", StringComparison.Ordinal)).Value;
            if (retainedAdvice.HasValue)
            {
                Assert.Equal(retainedAdvice.Value, session.Id);
                Assert.Equal("Completed", session.Status);
                Assert.Empty(await db.EvaluationSessions.AsNoTracking().ToArrayAsync());
                Assert.Null((await CSweet.Infrastructure.WorkManagement.ProjectPipelines.ReadAsync(db,
                    platform.Organization, platform.Project, default)).Development);
            }
            Assert.Equal(platform.Victor, session.Target);
            Assert.Contains(failed.CommitSha, session.Objective);
            Assert.Contains(snapshot.Definitions.Single().Execution!.Path, session.Objective);
            Console.WriteLine($"Retained one repair request for build {failed.BuildId} at {failed.CommitSha}.");
            if (!live) return;
            var turn = new AgentCoordinationTurnRequest(session.Id, session.Revision, session.NextTurnOrdinal, session.Subject,
                session.Objective, session.SuccessCriteria, session.Target, session.Initiator, false, session.Turns)
            { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var answer = await hosts[session.Target.OrganizationUserId].DeliverCoordinationTurnAsync(turn, session.Id);
            Assert.True(answer.Succeeded, answer.Error);
            var completed = Assert.Single(sessions.Values);
            Console.WriteLine($"Technical response {completed.Status}, {completed.Turns.Count} turns.");
            Assert.Equal("Completed", completed.Status);
        }

        private CSweet.Infrastructure.Setup.ClaimedAgentWork? activeSavedLease;

        public async Task<AgentWorkResult> ExecuteSavedAsync(AgentCoordinationParticipant agent, CSweet.Infrastructure.Setup.ClaimedAgentWork lease)
        {
            using var attribution = new CSweet.AgentHost.Broker.InferenceExecutionAttribution(lease.WorkId, Guid.NewGuid(), lease.Attempt).Enter();
            activeSavedLease = lease;
            try { return await hosts[agent.OrganizationUserId].ExecuteCapabilityAsync(lease.Name, lease.Payload); }
            finally { activeSavedLease = null; }
        }
    }
}

internal sealed partial class FreshTeamSprintPlatform
{
    // Live inference uses wall time. Mirror the host's lease renewal before each inference
    // while keeping the deterministic replay clock fixed for timestamp collision coverage.
    private void SyncModelClock()
    {
        var elapsed = DateTimeOffset.UtcNow - clock.GetUtcNow();
        if (elapsed > TimeSpan.Zero) clock.Advance(elapsed);
    }

    internal async Task RenewSavedLeaseAsync(CSweet.Infrastructure.Setup.ClaimedAgentWork lease, CancellationToken ct)
    {
        SyncModelClock();
        var inbox = new CSweet.Infrastructure.Setup.AgentWorkInbox(Db, protection, clock);
        await inbox.RenewAsync(session, lease.WorkId, lease.Attempt, lease.LeaseToken, ct);
    }

    public async Task AdvanceDeliveryAsync()
    {
        Db.ChangeTracker.Clear();
        var inbox = new CSweet.Infrastructure.Setup.AgentWorkInbox(Db, protection, clock);
        await new CSweet.Infrastructure.WorkManagement.WorkDeliveryService(Db,
            new CSweet.Infrastructure.Security.ScopedActionAuthorizationService(Db), studio.Client, clock, inbox).PulseAsync();
        await Dispatcher(inbox).PulseAsync();
        Db.ChangeTracker.Clear();
    }

    internal void ConnectProjectReads(AgentTestRuntime runtime, AgentCoordinationParticipant actor)
    {
        foreach (var action in new[] { PlatformCapabilities.TeamRosterReadV2, PlatformCapabilities.WorkstreamRead })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(actor, action, input));
    }

    internal void ConnectEvidence(AgentTestRuntime runtime, AgentCoordinationParticipant actor)
    {
        foreach (var action in new[] { PlatformCapabilities.ArtifactSubmit, WorkManagementCapabilityNames.ItemComment })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (r, _) => InvokeAsync(actor, action, r));
    }
}
