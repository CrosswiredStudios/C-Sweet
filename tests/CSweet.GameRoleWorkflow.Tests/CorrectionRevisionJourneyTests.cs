extern alias Producer;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Communications;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;
using WorkEvidenceOwnership = CSweet.Infrastructure.WorkManagement.WorkEvidenceOwnership;
using Sprint = CSweet.Domain.WorkManagement.WorkSprint;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private sealed class SavedReviewFact : FactAttribute
    {
        public SavedReviewFact()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_REVIEW_INPUT") == null ||
                Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL") == null ||
                Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL") == null)
                Skip = "Supply the saved planning inputs and an explicitly authorized inference endpoint.";
        }
    }

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_returned_plan_starts_third_sprint_and_leases_only_new_work() => RunRevisionJourneyAsync(true);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Returned_plan_starts_third_sprint_and_leases_only_new_work_once(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_returned_plan_isolates_a_retained_queue_during_pickup() =>
        RunRevisionJourneyAsync(true, isolate: true);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task P2_returned_plan_leases_beside_a_retained_fault(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, isolate: true);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("linked", false)]
    [InlineData("linked", true)]
    [InlineData("documents", false)]
    public Task P7_reconciles_the_returned_register_without_duplicate_work(string variant, bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:variant);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task X1_owner_clarifies_only_the_unresolved_legacy_reference(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"legacy");

    [Fact, Trait("Category","AgentHarness")]
    public Task X1_reopen_only_the_ambiguous_reference_after_authorized_clarification() =>
        RunRevisionJourneyAsync(false,variant:"decision");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_X1_reopen_only_the_ambiguous_reference_after_authorized_clarification() =>
        RunRevisionJourneyAsync(true,variant:"decision");

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Large_return_repairs_one_missing_decision_and_replays_one_lease(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"batched");

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("documents", false)]
    [InlineData("documents", true)]
    [InlineData("batched", false)]
    [InlineData("batched", true)]
    public Task G3_repair_only_the_disputed_reference_before_sprint_three(string variant, bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:variant, repair:true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_G3_repair_an_invalid_document_amendment() =>
        RunRevisionJourneyAsync(true, variant:"documents", repair:true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_G3_repair_one_of_nineteen_findings() =>
        RunRevisionJourneyAsync(false, variant:"batched", repair:true, liveRepairOnly:true);

    private sealed class LocalHistoryFact : FactAttribute
    {
        public LocalHistoryFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_RETAINED_INPUT")))
                Skip = "Set CSWEET_RETAINED_INPUT to the local planning handoff snapshot.";
        }
    }

    [LocalHistoryFact, Trait("Category","AgentHarness")]
    public Task G3_repair_retained_history_without_external_inference() =>
        RunRevisionJourneyAsync(false, variant:"retained-batch", repair:true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_C3_repair_a_duplicate_in_reordered_editions() =>
        RunRevisionJourneyAsync(false, variant:"reordered", repair:true, liveRepairOnly:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData("editions",false)]
    [InlineData("editions",true)]
    [InlineData("reordered",false)]
    [InlineData("reordered",true)]
    public Task C3_repeated_edit_preserves_the_other_edition(string order,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:order,repair:true);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("translated", false)]
    [InlineData("translated", true)]
    [InlineData("stale-approval", false)]
    [InlineData("stale-approval", true)]
    [InlineData("foreign-owner", false)]
    [InlineData("foreign-owner", true)]
    [InlineData("cancelled", false)]
    [InlineData("cancelled", true)]
    public Task C4_return_uses_the_current_review_and_never_the_display_language(string recovery, bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"editions",returnCase:recovery);

    [SavedReviewFact, Trait("Category","AgentHarness"), Trait("Category","LiveModel")]
    public Task Live_C4_translated_return_revises_the_current_editions_once() =>
        RunRevisionJourneyAsync(true, alternate: true, variant: "editions", returnCase: "translated");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(1,false)]
    [InlineData(1,true)]
    [InlineData(2,false)]
    [InlineData(2,true)]
    [InlineData(6,false)]
    [InlineData(6,true)]
    public Task S4_lost_group_acknowledgment_preserves_published_keys_and_leases_only_missing_work(int after, bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"documents", interruptAfter:after);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public Task S4_review_after_full_publication_preserves_the_guide_and_commissions_only_the_omission(
        bool alternate, int lostCorrectionReceipt) =>
        RunRevisionJourneyAsync(false, alternate, variant:"s4-omission", interruptAfter:lostCorrectionReceipt);

    [SavedReviewFact, Trait("Category","AgentHarness"), Trait("Category","LiveModel")]
    public Task Live_S4_reconcile_a_reviewed_omission_without_reopening_the_guide() =>
        RunRevisionJourneyAsync(true, variant:"s4-omission", interruptAfter:2);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task X2_large_return_keeps_the_confirmed_reference_out_of_repair(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"batched", confirmLast:true);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P7_links_existing_work_without_an_empty_sprint() => RunRevisionJourneyAsync(true, variant:"linked");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G1_approved_passages_reach_independent_assignments_after_restart(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"documents");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_P7_plans_independent_document_increments() => RunRevisionJourneyAsync(true, variant:"documents");

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G1_one_finding_reaches_two_document_assignments_after_restart(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"shared");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_G1_one_complaint_needs_two_independent_documents() =>
        RunRevisionJourneyAsync(true,variant:"shared");

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("common", false)]
    [InlineData("common", true)]
    [InlineData("period", false)]
    [InlineData("period", true)]
    [InlineData("quotes", false)]
    [InlineData("quotes", true)]
    [InlineData("replacement", false)]
    [InlineData("replacement", true)]
    public Task Returned_analysis_keeps_the_source_period_and_edit_boundary(string variant,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:variant);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("modules",false)]
    [InlineData("overlap",false)]
    [InlineData("modules",true)]
    [InlineData("overlap",true)]
    public Task S1_module_contributions_exclude_competing_edits(string variant,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:variant);

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("guide",false)]
    [InlineData("editions",false)]
    [InlineData("reordered",false)]
    [InlineData("guide",true)]
    [InlineData("editions",true)]
    [InlineData("reordered",true)]
    [InlineData("periods",false)]
    [InlineData("periods",true)]
    public Task C1_O1_distinct_sources_survive_identical_titles_and_redelivery(string variant,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:variant);

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_R1_same_period_shares_one_observation() => RunRevisionJourneyAsync(true,variant:"common");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_R1_reuse_depends_on_the_observation_period() => RunRevisionJourneyAsync(true,variant:"period");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_A1_comparison_has_no_edit_or_purchase_authority() =>
        RunRevisionJourneyAsync(true,variant:"quotes");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_A1_replacement_preserves_analysis_boundary() =>
        RunRevisionJourneyAsync(true,variant:"replacement");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_S1_two_modules_share_one_defect() =>
        RunRevisionJourneyAsync(true,variant:"modules");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_C1_bilingual_guide() => RunRevisionJourneyAsync(true,variant:"guide");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_C1_independent_editions() => RunRevisionJourneyAsync(true,variant:"editions");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_C1_reordered_editions() => RunRevisionJourneyAsync(true,variant:"reordered");

    [SavedReviewFact, Trait("Category","LiveModel"), Trait("Category","AgentHarness")]
    public Task Live_O1_separate_reconciliations() => RunRevisionJourneyAsync(true,variant:"periods");

    [Fact]
    public void O1_saved_two_period_plan_misses_both_authorized_outputs()
    {
        var plan = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory,"Fixtures","qwen-unrequested-period-outputs.json")));
        var targets = AnalysisCase.For("periods")!.Targets;
        var edits = plan.GetProperty("increments").EnumerateArray()
            .SelectMany(i => i.GetProperty("plannedEdits").EnumerateArray()).Select(e => e.GetString()!).ToArray();
        Assert.Equal(targets.Length,edits.Length);
        Assert.Empty(targets.Intersect(edits));
        Assert.Throws<InvalidOperationException>(() => new EvidenceWriteScope(targets,[]).VerifyChanges(edits));
    }

    private sealed record BoardRow(Guid Id, string Title, string Identifier, string Status, string Description, string Kind, bool IsExecutable);
    private async Task RunRevisionJourneyAsync(bool live, bool alternate = false, bool isolate = false, string? variant = null,
        DbContextOptions<CSweet.Infrastructure.Persistence.CSweetDbContext>? database = null, bool challenge = false,
        bool repeatRejected = false, bool twoObjections = false, bool restoreAccess = false, string? recordedReport = null,
        bool confirmLast = false, bool brokerInstructions = false, bool liveCorrectionReview = false, bool ambiguousHold = false,
        bool repair = false, bool liveRepairOnly = false, string? returnCase = null, int interruptAfter = 0)
    {
        var json = JsonSerializerOptions.Web;
        var reviewedOmission = variant == "s4-omission";
        if (reviewedOmission) variant = "g2-reuse";
        var offline = variant == "retained-batch";
        if (offline) Assert.False(live || liveRepairOnly || liveCorrectionReview);
        T Load<T>(string name) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(
            Environment.GetEnvironmentVariable(offline ? "CSWEET_RETAINED_INPUT" : "CSWEET_REVIEW_INPUT")!, name + ".json")), json)!;
        var historical = offline || live && variant == null;
        var pitch = variant is "documents" or "shared" ? "Publish two separate deliverables for a brick game, each with its own author and review ticket. First, a standalone text guide in docs/controls.md for the arrow keys and space to launch. Second, an independent correction to the incorrect scoring reference in docs/score.md so each brick is worth 10 points. Keep them independently reviewable. Both are required now. No source code changes." :
            historical ? string.Join("\n\n", Load<JsonElement[]>("sources").Select(s => s.GetProperty("content").GetString())) :
            "Deliver a game with a score. Preserve results in the score display when the game ends. Keep earlier evidence intact.";
        var analysis = AnalysisCase.For(variant);
        if (analysis != null) pitch = analysis.Brief;
        var directReview = variant == "decision";
        if (directReview) variant = "legacy";
        if (variant == "legacy")
            pitch = "Reconcile the two historical capture references to existing investigations. Do not start new work or assume which investigation a missing reference means.";
        var model = new FirstSprintModel(false) { Pitch = pitch, SplitDelivery = true };
        var frozen = variant is "shared" or "legacy" or "linked" || analysis != null ||
            variant == "documents" && (Environment.GetEnvironmentVariable("CSWEET_PHASE1_CAPTURE") != null ||
                Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY") != null);
        await using var platform = frozen ? new FreshTeamSprintPlatform(useSoftwareDeveloper: alternate,database:database) {
            PitchId = Guid.Parse("14500000-0000-0000-0000-000000000010"),
            RevisionId = Guid.Parse("14500000-0000-0000-0000-000000000011"),
            PackageId = Guid.Parse("14500000-0000-0000-0000-000000000012")
        } : new FreshTeamSprintPlatform(useSoftwareDeveloper: alternate);
        var documentNumber = 0;
        if (frozen) platform.AllocateDocumentId = () =>
            Guid.Parse($"14500000-0000-0000-0001-{Interlocked.Increment(ref documentNumber):D12}");
        var guideHistory = variant is "g2-reuse" or "g2-mismatched";
        var monthly = variant is "o2-zero" or "o2-missing";
        var card = variant=="c2-cues";
        await platform.OpenAsync(pitch,managerId:frozen ? Guid.Parse("14500000-0000-0000-0000-000000000001") : null,
            successCriteria:card ? [CardCriterion] : guideHistory ? [FreshTeamSprintPlatform.GuideCriterion] : monthly ? [FreshTeamSprintPlatform.PriorPeriod] :
                variant=="x2-revised" ? [OriginalQuestion] :
                variant is "r2-omission" or "r2-restricted" ? [OriginalQuestion,ResearchQuestion] : null);
        await platform.SeedReviewedWebPipelineAsync();
        var now = DateTimeOffset.UtcNow;
        var old = historical ? Load<BoardRow[]>("history") : [
            new(frozen ? Guid.Parse("14500000-0000-0000-0000-000000000002") : Guid.NewGuid(), "Implement points", "G-1", "Completed", "Earlier points", "Task", true),
            new(frozen ? Guid.Parse("14500000-0000-0000-0000-000000000003") : Guid.NewGuid(), "Review capture", "G-2", "Ready", "Investigate tests/capture.json", "Task", false)];
        // Match the retained run's size without disclosing its board or source text.
        if (repair && variant == "batched")
            old = [..old, ..Enumerable.Range(3,22).Select(n => new BoardRow(Guid.NewGuid(), $"Prior delivery {n}",
                $"G-{n}", "Completed", $"Reviewed baseline {n}", "Task", true))];
        if (variant == "legacy")
            old = [.. old, new(Guid.Parse("14500000-0000-0000-0000-000000000004"),"Review capture","G-3","Ready",
                "Investigate tests/second.json","Task",false)];
        var sprints = Enumerable.Range(1,3).Select(n => new Sprint { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            BoardId = platform.Board, Name = "Production Sprint " + n, Sequence = n, CreatedAt = now, UpdatedAt = now,
            StartedAt = n < 3 ? now.AddDays(-3) : null, CompletedAt = n < 3 ? now.AddDays(-1) : null,
            Status = n < 3 ? WorkSprintStatus.Completed : WorkSprintStatus.Planned }).ToArray();
        platform.Db.WorkSprints.AddRange(sprints);
        var column = (await platform.Db.Set<CSweet.Domain.WorkManagement.WorkBoardColumn>().FirstAsync(c=>c.BoardId==platform.Board)).Id;
        var rows = old.Select((r,i) => new WorkTask { Id = r.Id, OrganizationId = platform.Organization, BoardId = platform.Board,
            BoardColumnId = column, Title = r.Title, Description = r.Description, Identifier = r.Identifier, IdentifierSequence = i+1,
            Status = Enum.Parse<WorkTaskStatus>(r.Status), Kind = Enum.Parse<WorkItemKind>(r.Kind),
            ParentWorkTaskId = !historical ? null : i is 7 or 9 ? old[0].Id : i is 8 or >= 10 and <= 16 ? old[7].Id : null,
            PlanningRevision = !historical ? 1 : i < 7 ? 2 : r.IsExecutable ? 3 : 1,
            IsExecutable = r.IsExecutable, SprintId = r.IsExecutable ? sprints[i is 8 or 11 ? 0 : 1].Id : null,
            CreatedAt = now, UpdatedAt = now }).ToArray();
        if (card)
        {
            rows[0].Title="Listening card edition 2";
            rows[0].Description=CardCriterion;
        }
        if (monthly)
        {
            rows[0].Title="October 2026 change count";
            rows[0].Description=FreshTeamSprintPlatform.PriorPeriod;
        }
        if (guideHistory)
        {
            rows[0].Title="Controls guide";
            rows[0].Description=FreshTeamSprintPlatform.GuideCriterion;
        }
        // All keys of the earlier plan exist. The independent guide verdict remains valid.
        // A later review discovers the missing scoring correction, outside that publication.
        var originalSession = reviewedOmission ? Guid.NewGuid() : Guid.Empty;
        var originalDigest = reviewedOmission ? FreshTeamSprintPlatform.Digest(JsonSerializer.Serialize(
            rows.Select(t => new { t.Identifier,t.Title,t.Description }),json)) : null;
        var originalAuthor = reviewedOmission ? Guid.NewGuid() : Guid.Empty;
        if (reviewedOmission)
        {
            foreach (var row in rows)
            {
                row.ProposalCoordinationSessionId = originalSession;
                row.ProposalArtifactDigest = originalDigest;
                row.ProposalItemKey = row.Identifier;
            }
            var guide = rows[0];
            guide.AssignmentRevision = 1;
            guide.StageAssignments.Add(new() { Id=originalAuthor, OrganizationId=platform.Organization,
                BoardId=platform.Board, WorkItemId=guide.Id, StageKey="specialist-execution",
                PrincipalKind=WorkOrchestrationPrincipalKind.AgentInstallation,
                OrganizationUserId=platform.Engineer.OrganizationUserId, AgentInstallationId=platform.Engineer.AgentInstallationId });
        }
        platform.Db.CoreWorkTasks.AddRange(rows);
        (await platform.Db.Set<WorkBoard>().SingleAsync(b=>b.Id == platform.Board)).NextItemSequence = old.Length + 1;
        await platform.Db.SaveChangesAsync();
        var prior = rows.ToDictionary(t => t.Id, t => (t.Status,t.SprintId,t.PlanningRevision,t.AssignmentRevision));
        var findings = variant == "linked" ? new RefinementFinding[] { new(Guid.Parse("14500000-0000-0000-0000-000000000005"), "Investigate tests/capture.json on the existing open ticket G-2. No new implementation is requested.") } :
            variant is "documents" or "shared" ? new RefinementFinding[] {
                new(Guid.Parse("00000000-0000-0000-0000-000000000001"), "Missing standalone controls guide in docs/controls.md. Needs an independent task."),
                new(Guid.Parse("00000000-0000-0000-0000-000000000002"), "Bug in the scoring reference docs/score.md. Correct on its own ticket.") } :
            historical ? Load<RefinementFinding[]>("findings") :
            [new(Guid.NewGuid(), "The score disappears at game over"), new(Guid.NewGuid(), "The capture needs investigation")];
        if (variant == "shared")
            findings = [new(findings[0].Id, "Prism Break lacks both an accurate scoring reference and a controls guide. Each needs its own ticket.")];
        if (variant == "legacy")
            findings = [new(Guid.Parse("aa000000-0000-0000-0000-000000000001"),"The approved first reference is G-2."),
                new(Guid.Parse("bb000000-0000-0000-0000-000000000002"),"The legacy entry says Review capture. Its identifier is missing.")];
        if (variant == "batched")
            findings = Enumerable.Range(1, repair ? 19 : 9).Select(i => new RefinementFinding(
                Guid.Parse($"00000000-0000-0000-0000-{i:D12}"),
                i == 1 ? "Restore the missing game-over score" : $"Check capture sample {i} in the ongoing investigation")).ToArray();
        var feedback = variant == "batched" ? "The retained refinement needs reconciliation with its owner: Preserve the investigation and restore the score." :
            offline ? Load<string>("feedback") :
            variant != null ? "The retained refinement needs reconciliation with its owner: " +
            (variant == "linked" ? "The proposal duplicates G-2. Link that investigation, do not issue another task." :
                "Both documents are independently required now. Use a separate increment per document with its own evidence. The controls guide is new work and the scoring reference is a bug.") :
            historical ? Load<string>("feedback") : "The retained refinement needs reconciliation with its owner: Keep the open investigation intact and restore the score display.";
        if (variant == "legacy") feedback = "The retained refinement needs reconciliation with its owner: Keep G-2. Ask the owner about the ambiguous entry.";
        var draft = historical ? Load<WorkRefinementDraft>("proposal") : new WorkRefinementDraft("Earlier draft", [
            new("Epic","Score","Score",["Record score"],null,[],null), new("Story","Display","Display",["Record score"],0,[],null),
            new("Task","Capture","Write tests/capture.json",["Record score"],1,[],platform.Engineer.Role) ]);
        if (variant is "documents" or "shared") draft = draft with { Items = draft.Items.Select(i => i with {
            Title="Merged draft", Description="Combine both documents into a single reference", AcceptanceCriteria=["Combined guide"] }).ToArray() };
        if (analysis != null)
        {
            feedback = "The retained refinement needs reconciliation with its owner: " + analysis.Feedback;
            findings = analysis.Findings;
            draft = new("Earlier draft",draft.Items.Select(i => i with {
                Title="Prior proposal", Description="Publish a single unsourced summary", AcceptanceCriteria=["One summary"] }).ToArray());
            if (repair && variant is "editions" or "reordered")
                draft=draft with { Items=[draft.Items[0],draft.Items[1],..analysis.Targets.Select(path =>
                    draft.Items[2] with {Title="Field Guide",Description=path,PlannedEdits=[path]})] };
        }
        var team = new PlanningTeam(platform,model,planningCard:JsonSerializer.Deserialize<PersonalTodoItem>("{}")! with {
            Id=Guid.NewGuid(), BoardId=Guid.NewGuid(), OwnerOrganizationUserId=platform.Gabriel.OrganizationUserId, Status="Completed",
            CorrelationId="earlier-planning" },includeQuality:true,restoreTeam:true) { BrokerInstructions = brokerInstructions };
        var input = historical ? Load<WorkRefinementRequest>("request") : new WorkRefinementRequest(platform.Project,platform.Board,
            "Restore the score and investigate the capture",new(platform.PitchId,platform.RevisionId,FreshTeamSprintPlatform.Digest(pitch)),
            [new("Epic","video-game.milestone.v1",false,null),new("Story","video-game.feature.v1",false,"Epic"),
             new("Task","video-game.task.v1",true,"Story")],[new(platform.Engineer.Role,"Code","specialist-execution")],[]);
        if (variant is "documents" or "shared") input = input with {
            Kinds = [.. input.Kinds, new("Bug","video-game.bug.v1",true,"Story")],
            Roles=[new(platform.Engineer.Role,"Artifact","specialist-execution")] };
        if (analysis != null) input = input with { Reason=analysis.Feedback,
            Roles=[new(platform.Engineer.Role,variant is "modules" or "overlap" ? "Code" : "Artifact","specialist-execution")] };
        var retainedProof = guideHistory || monthly || card ? await platform.ImportReviewHistoryAsync(rows[0].Id,pitch,rows[0].Description!,
            card ? CurrentCard : monthly ? "The complete October 2026 feed had zero changes." : "Move with the arrow keys. Press Space to launch.",
            rows[0].Title,variant=="g2-mismatched") : null;
        var baseline = await platform.ReadOutcomesAsync();
        var outcome = Assert.Single(baseline.Outcomes, x => x.Origin == "outcome");
        Assert.Equal(pitch.Trim(), outcome.Statement);
        Assert.Equal(platform.Gabriel.OrganizationUserId, outcome.AccountableOwnerId);
        if (card)
        {
            Assert.Equal("Unverified",outcome.Status);
            Assert.Empty(outcome.Evidence);
            Assert.Equal("Verified",Assert.Single(baseline.Outcomes,r=>r.Statement==CardCriterion).Status);
        }
        if (confirmLast)
            input = input with { ConfirmedReferences=new Dictionary<Guid,Guid> {
                [findings[^1].Id]=old.Single(t=>t.Identifier=="G-2").Id } };
        await team.ResumeReviewAsync(input,draft,findings,feedback,model,live,output.WriteLine,directReview ? "decision" : variant,restoreAccess,recordedReport,ambiguousHold,repair,liveRepairOnly,returnCase,interruptAfter);
        if (variant is "linked" or "legacy" or "r2-restricted" || returnCase is not (null or "translated"))
        {
            Assert.False(await platform.Db.WorkSprints.AnyAsync(s => s.Status == WorkSprintStatus.Active));
            Assert.Equal(prior.Count,await platform.Db.CoreWorkTasks.CountAsync(t => t.BoardId == platform.Board));
            return;
        }
        var sprint = Assert.Single(await platform.Db.WorkSprints.Where(s => s.Status == WorkSprintStatus.Active).ToArrayAsync());
        Assert.Equal(3,sprint.Sequence);
        var all = await platform.Db.CoreWorkTasks.AsNoTracking().Where(t=>t.BoardId == platform.Board).ToArrayAsync();
        foreach (var (id, unchanged) in prior)
        {
            var t = all.Single(x=>x.Id==id);
            Assert.Equal(unchanged,(t.Status,t.SprintId,t.PlanningRevision,t.AssignmentRevision));
        }
        var additions = all.Where(t => t.IsExecutable && !prior.ContainsKey(t.Id)).ToArray();
        Assert.Equal(analysis?.Count ?? (variant is "documents" or "shared" ? 2 : 1), additions.Length);
        var task = additions.First(t => t.SprintId == sprint.Id);
        Assert.Equal(sprint.Id,task.SprintId);
        Assert.NotNull(task.EstimateProvenanceJson);
        // Inject only the historical fault and its control in the isolated fixture.
        // Leave the producer's published task, policy and assignment unchanged.
        if (isolate) await platform.AddRetainedCursorsAsync(sprint.Id, column);
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.NotNull(assignment.ResultContract);
        Assert.Equal(WorkSchema.Version, assignment.ResultContract.Version);
        Assert.NotEmpty(assignment.PermittedOutcomes);
        if (variant is "documents" or "shared" || analysis != null)
            task = Assert.Single(additions,t => t.Id == assignment.ItemId);
        Assert.Equal(task.Id,assignment.ItemId);
        Assert.Equal(sprint.Id,assignment.SprintId);
        Assert.Equal(1,lease.Attempt);
        if (reviewedOmission)
        {
            var retained = all.Where(t => t.ProposalCoordinationSessionId == originalSession).ToArray();
            Assert.Equal(old.Select(t => (t.Id,t.Identifier,originalDigest!)).Order(),
                retained.Select(t => (t.Id,t.ProposalItemKey!,t.ProposalArtifactDigest!)).Order());
            var guide = rows[0];
            var author = await platform.Db.WorkItemStageAssignments.AsNoTracking()
                .SingleAsync(a => a.WorkItemId == guide.Id && a.StageKey == "specialist-execution");
            Assert.Equal(originalAuthor,author.Id);
            Assert.Equal(platform.Engineer.AgentInstallationId,author.AgentInstallationId);
            Assert.NotNull(retainedProof);
            Assert.Single(additions);
            Assert.Equal(3,all.Count(t => !prior.ContainsKey(t.Id) && t.ProposalItemKey != null));
            Assert.NotEqual(originalSession,task.ProposalCoordinationSessionId);
            var scope = Assert.IsType<EvidenceWriteScope>(await WorkEvidenceOwnership.ReadAsync(
                platform.Db,platform.Organization,task.Id,default));
            Assert.Equal("docs/score.md",Assert.Single(scope.Targets));
            var rival = new EvidenceWriteScope(scope.Targets,[Guid.NewGuid()]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => WorkEvidenceOwnership.CheckAsync(
                platform.Db,platform.Organization,platform.Board,rows[1].Id,rival,default));
            await WorkEvidenceOwnership.CheckAsync(platform.Db,platform.Organization,platform.Board,rows[1].Id,
                rival with { Targets=["docs/unrelated.md"] },default);
        }
        if (variant is "g2-separate" or "g2-copies")
        {
            Assert.Equal(2,additions.Length);
            Assert.DoesNotContain(additions,t => t.Description.Contains("docs/handbook.md"));
            Assert.Contains(additions,t => t.Id == assignment.ItemId);
        }
        if (variant is "modules" or "overlap")
        {
            // Each story can have a different integration branch. Probe the exact
            // repository, path and target assigned by the delivery workflow.
            var files = new List<WorkResourceClaim>();
            var unrelated = Guid.NewGuid();
            foreach (var member in additions)
            {
                var competitor = Assert.Single(additions,m => m.Id != member.Id).Id;
                var boundary = Assert.IsType<EvidenceWriteScope>(await WorkEvidenceOwnership
                    .ReadAsync(platform.Db,platform.Organization,member.Id,default));
                var file = Assert.Single(boundary.Claims,c => c.Kind == "file" && c.Access == ResourceAccess.Write);
                Assert.NotEqual(Guid.Empty,file.ResourceId);
                Assert.False(string.IsNullOrWhiteSpace(file.IntegrationTarget));
                boundary.VerifyChanges([file.Slot],file.ResourceId,file.IntegrationTarget);
                var other = Assert.Single(analysis!.Targets,t => t != file.Slot);
                var reserved = await WorkEvidenceOwnership.ReservedPathsAsync(
                    platform.Db,platform.Organization,competitor,file.ResourceId,file.IntegrationTarget!,default);
                Assert.Contains(file.Slot,reserved);
                var rival = new EvidenceWriteScope([],[unrelated]) { Claims = [file] };
                await Assert.ThrowsAsync<InvalidOperationException>(() => WorkEvidenceOwnership.CheckAsync(
                    platform.Db,platform.Organization,platform.Board,competitor,rival,default));
                await WorkEvidenceOwnership.CheckAsync(platform.Db,platform.Organization,platform.Board,competitor,
                    rival with { Claims = [file with { IntegrationTarget = "separate-integration" }] },default);
                Assert.Throws<InvalidOperationException>(() => boundary.VerifyChanges([other],file.ResourceId,file.IntegrationTarget));
                Assert.Throws<InvalidOperationException>(() => boundary.VerifyChanges([file.Slot],file.ResourceId,"unauthorized-target"));
                files.Add(file);
                output.WriteLine($"Publication boundary {member.Id} repository {file.ResourceId} integration {file.IntegrationTarget} path {file.Slot}");
            }
            Assert.Single(files.Select(c => c.ResourceId).Distinct());
            Assert.Equal(analysis!.Targets.Order(),files.Select(c => c.Slot).Order());
        }
        if (isolate) await platform.VerifyIsolatedPickupAsync(sprint.Id, task.Id, lease.WorkId);
        if (!isolate && variant == null) await ReviewIncompleteIncrementAsync(platform, team, lease, assignment, live);
        var remaining = await platform.ReadOutcomesAsync();
        Assert.True(remaining.IsComplete);
        if (variant=="x2-revised")
        {
            Assert.Equal(baseline.Basis.ApprovedRevision+1,remaining.Basis.ApprovedRevision);
            Assert.NotEqual(baseline.Basis.Digest,remaining.Basis.Digest);
            var latest=Assert.Single(remaining.Outcomes,r=>r.Statement==ResearchQuestion);
            var admission=await platform.Db.WorkOutcomeRecords.AsNoTracking().SingleAsync(r=>r.Key.StartsWith("$proposal:"));
            var mapping=JsonSerializer.Deserialize<ReviewedPlan>(admission.DataJson,json)!;
            Assert.Contains(mapping.Proposal.Results,r=>r.OutcomeKeys.Contains(latest.Key) && r.ProposalItemKeys.Length>0);
        }
        else Assert.Equal(baseline.Basis, remaining.Basis);
        Assert.Equal("Unverified", Assert.Single(remaining.Outcomes, x => x.Key == outcome.Key).Status);
        Assert.Equal(findings.OrderBy(f => f.Id).Select(f => (f.Id, f.Summary)),
            remaining.Outcomes.Where(x => x.FindingId != null).OrderBy(x => x.FindingId)
                .Select(x => (x.FindingId!.Value, x.Statement)));
        Assert.All(remaining.Outcomes.Where(x => x.Status!="Verified"), x => Assert.NotEmpty(x.Reasons));
        Assert.Equal(retainedProof==null ? 0 : 1,remaining.Outcomes.Count(x => x.Status=="Verified"));
        if (frozen)
        {
            var ids = additions.Select(t => t.Id).ToArray();
            var staffing = await platform.Db.WorkItemStageAssignments.AsNoTracking()
                .Where(a => ids.Contains(a.WorkItemId)).ToArrayAsync();
            foreach (var item in additions.Where(t => t.SprintId == sprint.Id))
            {
                var stages = staffing.Where(a => a.WorkItemId == item.Id).ToArray();
                var author = Assert.Single(stages,a => a.StageKey == "specialist-execution");
                var reviewer = Assert.Single(stages,a => a.StageKey == "quality");
                Assert.NotNull(reviewer.OrganizationUserId);
                Assert.NotNull(reviewer.AgentInstallationId);
                Assert.NotEqual(author.OrganizationUserId,reviewer.OrganizationUserId);
                Assert.NotEqual(author.AgentInstallationId,reviewer.AgentInstallationId);
            }
            foreach (var finding in remaining.Outcomes.Where(x => x.FindingId != null))
            {
                var members = additions.Where(t => EvidenceWriteScope.Read(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
                    t.PlanningSpecificationJson!,json)!.Constraints)!.FindingIds.Contains(finding.FindingId!.Value)).ToArray();
                Assert.NotEmpty(members);
                Assert.NotNull(finding.Coverage);
                Assert.Equal(members.Select(m => m.Id).Order(),finding.Coverage.WorkItemIds!.Order());
                Assert.Equal(members.Select(m => m.ProposalCoordinationSessionId!.Value).Distinct().Order(),
                    finding.Coverage.ProposalSessionIds!.Order());
                Assert.Empty(finding.Evidence);
                Assert.Equal("Unverified",finding.Status);
            }
        }
        output.WriteLine($"P6 outcome retained. {findings.Length} outstanding findings, no new proof from a lease.");
        output.WriteLine($"Sprint {sprint.Sequence} active, {task.Title}, attempt {lease.Attempt}. Preserved {old.Length} records, {findings.Length} findings.");
        if (frozen && DeliversDocuments(variant))
            await VerifyContributionsAsync(platform,team,lease,additions,live,variant!,challenge,repeatRejected,twoObjections,
                recordedReport != null,liveCorrectionReview, returnCase == null ? null : $"c4-{returnCase}-delivery");
        if (retainedProof != null)
        {
            var current = await platform.ReadOutcomesAsync();
            var guide = Assert.Single(current.Outcomes,x => x.Status=="Verified");
            var original = Assert.Single(baseline.Outcomes,x => x.Status=="Verified");
            Assert.Equal(original.Key,guide.Key);
            Assert.Equal(original.Coverage!.WorkItemIds!,guide.Coverage!.WorkItemIds!);
            Assert.Equal(retainedProof,Assert.Single(guide.Coverage.Proofs!));
            Assert.Equal(retainedProof.AttemptId,Assert.Single(guide.Evidence).AttemptId);
            var requested = Assert.Single(current.Outcomes,x => x.Key==outcome.Key);
            Assert.DoesNotContain(requested.Evidence,e=>e.AttemptId==retainedProof.AttemptId);
            Assert.DoesNotContain(retainedProof,requested.Coverage?.Proofs ?? []);
            var record = Assert.Single(await platform.Db.WorkOutcomeRecords.AsNoTracking()
                .Where(r => r.Key.StartsWith("$proposal:")).ToListAsync());
            var mapping = JsonSerializer.Deserialize<ReviewedPlan>(record.DataJson,json)!;
            var reused = Assert.Single(mapping.Proposal.Results,r => r.ReusedProofs is { Length: > 0 });
            Assert.Equal(retainedProof,Assert.Single(reused.ReusedProofs!));
            // A combined result can cite the earlier observation while requiring
            // the new revision. A retained result alone never needs another job.
            if (reused.ProposalItemKeys.Length>0)
            {
                Assert.Contains(outcome.Key,reused.OutcomeKeys);
                Assert.Equal(Assert.Single(additions).ProposalItemKey,Assert.Single(reused.ProposalItemKeys));
            }
            Assert.Contains(guide.Key,reused.OutcomeKeys);
            Assert.Equal(Assert.Single(additions).ProposalItemKey,Assert.Single(mapping.Proposal.Results
                .Where(r => r.OutcomeKeys.Contains(outcome.Key)).SelectMany(r => r.ProposalItemKeys)));
            Assert.Single(additions);
        }
        if (variant is "a2-two" or "o2-zero")
        {
            Assert.Empty(await platform.Db.WorkstreamDecisions.AsNoTracking().ToListAsync());
            var accepted = Assert.Single(await platform.Db.WorkOutcomeRecords.AsNoTracking()
                .Where(r => r.Key.StartsWith("$proposal:")).ToListAsync());
            Assert.All(JsonSerializer.Deserialize<ReviewedPlan>(accepted.DataJson,json)!.Proposal.Results,
                r => Assert.Null(r.AwaitingDecision));
        }
        if (variant is "g2-wait" or "a2-three" or "o2-missing")
        {
            var decision = Assert.Single(await platform.Db.WorkstreamDecisions.AsNoTracking().ToListAsync());
            Assert.Equal(DecisionStatuses.Pending,decision.Status);
            Assert.Equal("work-planning",decision.AuthorityRuleKey);
            var record = Assert.Single(await platform.Db.WorkOutcomeRecords.AsNoTracking()
                .Where(r => r.Key.StartsWith("$proposal:")).ToListAsync());
            Assert.Equal(platform.Gabriel.OrganizationUserId,record.ActorId);
            var mapping = JsonSerializer.Deserialize<ReviewedPlan>(record.DataJson,json)!;
            var pending = Assert.Single(mapping.Proposal.Results,r => r.AwaitingDecision != null);
            Assert.Equal(new WorkOutcomeDecision(decision.Id,decision.Revision),pending.AwaitingDecision);
            Assert.Empty(pending.ProposalItemKeys);
            if (monthly)
            {
                Assert.Contains(outcome.Key,pending.OutcomeKeys);
                Assert.Contains("pending-result-decision",remaining.Outcomes.Single(x=>x.Key==outcome.Key).Reasons);
                Assert.DoesNotContain(remaining.Outcomes.Single(x=>x.Status=="Verified").Key,pending.OutcomeKeys);
            }
            Assert.Equal(Assert.Single(additions).ProposalItemKey,
                Assert.Single(mapping.Proposal.Results.SelectMany(r => r.ProposalItemKeys)));
        }
    }

    private sealed record ReviewedPlan(WorkProposalReview Proposal);

    internal sealed partial class PlanningTeam
    {
        internal async Task ResumeReviewAsync(WorkRefinementRequest request, WorkRefinementDraft prior, RefinementFinding[] findings,
            string feedback, FirstSprintModel model, bool live, Action<string> log, string? variant, bool restoreAccess, string? recordedReport, bool ambiguousHold, bool repair = false, bool liveRepairOnly = false, string? returnCase = null, int interruptAfter = 0)
        {
            reviewingRelease = true;
            var now = DateTimeOffset.UtcNow;
            var manager = platform.Gabriel.OrganizationUserId;
            var producer = platforms[manager];
            queue.ConnectScheduling(producer);
            if (variant=="x2-revised") queue.FollowAutomaticRetries=true;
            var project = platform.Project;
            var board = platform.Board;
            var source = FreshTeamSprintPlatform.Digest(model.Pitch);
            platform.ConnectDecisions(producer,platform.Gabriel);
            bool restricted = variant=="r2-restricted" || restoreAccess;
            if (variant is "r2-omission" or "r2-restricted")
            {
                platform.ConnectPagedInventory(producer,ResearchQuestion,()=>restricted);
                queue.AllowBlock=restricted;
            }
            if (variant=="o2-missing")
            {
                var decision = await producer.CreateContext().Platform.RequestDecisionAsync(new(project,
                    "video-game.management-direction.v1","Which source can supply the missing November feed?","work-planning",
                    [new("supply","Supply November export","Owner supplies the November feed."),
                     new("hold","Leave result unknown","Wait for the verified November feed.")],"hold",
                    [new("artifact",platform.PitchId,platform.RevisionId,source,"video-game.vision.v1","Accepted"),
                     new("board",board,null,null,"work-board","Active")],null,"November cannot be verified without the export.",null,"november-source"));
                Assert.Equal(DecisionStatuses.Pending,decision.Status);
            }
            if (variant=="a2-three")
            {
                var decision = await producer.CreateContext().Platform.RequestDecisionAsync(new(project,
                    "video-game.management-direction.v1","Which alternative quote source should the owner authorize?","work-planning",
                    [new("supply","Provide another written quote","The owner supplies the missing evidence."),
                     new("hold","Keep the comparison provisional","No supplier contact.")],"hold",
                    [new("artifact",platform.PitchId,platform.RevisionId,source,"video-game.vision.v1","Accepted"),
                     new("board",board,null,null,"work-board","Active")],null,"Final approval requires three offers.",null,"supplier-direction"));
                Assert.Equal(DecisionStatuses.Pending,decision.Status);
            }
            if (variant=="g2-wait")
            {
                var decision = await producer.CreateContext().Platform.RequestDecisionAsync(new(project,
                    "video-game.management-direction.v1","Which scoring rule should the reference use?","work-planning",
                    [new("keep","Keep current scoring","Preserve the existing rule."),
                     new("revise","Change scoring","Revise the reference after approval.")],"keep",
                    [new("artifact",platform.PitchId,platform.RevisionId,source,"video-game.vision.v1","Accepted"),
                     new("board",board,null,null,"work-board","Active")],null,"Only scoring awaits authorization.",null,"score-direction"));
                Assert.Equal(DecisionStatuses.Pending,decision.Status);
            }
            var handoff = new GameProducer.ProducerAcceptedHandoff(project,platform.PitchId,platform.RevisionId,source,
                source,Guid.NewGuid(),platform.PackageId,1,now);
            var pkg = new ArtifactPackageMemberDigest(platform.PitchId,platform.RevisionId,"video-game.vision.v1",source);
            var digest = ArtifactPackageDigestCalculator.Calculate(platform.PackageId,1,[pkg]);
            request = request with { BoardId = board, WorkstreamId = project, Source = new(platform.PitchId,platform.RevisionId,source),
                Package = new(platform.PackageId,1,digest,variant == null ? now : DateTimeOffset.UnixEpoch.AddDays(20000),[pkg]) };
            var correction = new WorkDeliveryCorrection(Guid.NewGuid(),Guid.NewGuid(),new string('a',64),board,manager,
                "NeedsPlanning",2,findings.Select(f=>f.Id).ToArray());
            var plan = new WorkDeliveryPlanResponse(Guid.NewGuid(),project,"Release",manager,"Active",7,1,[],[],
                [new("Release",null,board,1,[],new(["Review"],["Review"]),[])],
                [new(correction.ExecutionId,"Release",null,board,"Blocked","technical-review",1,
                    new(correction.CandidateDigest,1,[],[]),"Missing outcomes",[],[])],now,now)
                { Corrections = [correction], Findings = findings.Select(f => new WorkDeliveryFindingResponse(f.Id,
                    correction.ExecutionId, correction.CandidateDigest, f.Summary,"Open",[],null)).ToArray() };
            platform.Db.WorkDeliveryPlans.Add(new WorkDeliveryPlan { Id = plan.Id, OrganizationId = platform.Organization,
                WorkstreamId = project, ManagerOrganizationUserId = manager, Name = plan.Name, Status = plan.Status, Revision = plan.Revision,
                CreatedAt = now, UpdatedAt = now, CorrectionsJson = JsonSerializer.Serialize(plan.Corrections,JsonSerializerOptions.Web),
                ScopesJson = JsonSerializer.Serialize(plan.Scopes,JsonSerializerOptions.Web),
                Executions = [new() { Id = correction.ExecutionId, PlanId=plan.Id, Scope = "Release", BoardId = board, ScopeRevision = 1,
                    Status="Blocked", CurrentStageKey="technical-review", BlockedReason="Missing outcomes",CreatedAt=now,UpdatedAt=now,
                    CandidateJson=JsonSerializer.Serialize(plan.Executions.Single().Candidate,JsonSerializerOptions.Web) }],
                Findings = findings.Select(f=>new WorkDeliveryFinding { Id=f.Id, OrganizationId=platform.Organization, PlanId=plan.Id,
                    ExecutionId=correction.ExecutionId, Summary=f.Summary, CandidateDigest=correction.CandidateDigest,
                    FindingDigest=FreshTeamSprintPlatform.Digest(f.Summary), CreatedAt=now }).ToArray()
            });
            await platform.Db.SaveChangesAsync();
            producer.RegisterCapability<ReadPortfolioRequest,PortfolioResponse>(PlatformCapabilities.PortfolioRead,(_,_)=>Task.FromResult(new PortfolioResponse([])));
            var key = AgentOperatingStateKey.Create("remaining-approved-work:v1", new { WorkstreamId = project, RevisionDigest = source,
                basis = $"correction:{correction.Id:N}:{correction.CandidateDigest}" });
            var sessionId = Guid.NewGuid();
            var answer = Store(new(ScopedWorkRefinement.AnswerType,"1.0",key,1,true,JsonSerializer.SerializeToElement(prior,JsonSerializerOptions.Web)));
            sessions[key] = new(sessionId,Guid.NewGuid(),Guid.Empty,Guid.Empty,Guid.Empty,platform.Gabriel,platform.Victor,
                "Plan","Propose",[],"Completed",3,2,null,true,"Returned",now,now,[
                    new(Guid.NewGuid(),1,platform.Victor.OrganizationUserId,"Completed","Proposed",now,answer)]) { BoardSource = new(board) };
            var items = (await producer.CreateContext().Platform.Work.ReadBoardAsync(board)).Items;
            log("Board " + items.Count + " Open " + RefinementRecovery.OpenWork(items).Length);
            var judgmentBasis = AgentOperatingStateKey.Create("refinement-current-planning:v1",
                items.OrderBy(i=>i.Id).Select(i=>new { i.Id,i.PlanningRevision,i.ParentItemId }));
            producerState!.Seed("video-game/producer/portfolio",new GameProducer.ProducerOperatingState {
                AcceptedHandoffs = new Dictionary<Guid,GameProducer.ProducerAcceptedHandoff> { [project]=handoff },
                PlanningCycles = new Dictionary<Guid,GameProducer.ProducerPlanningCycleState> {
                    [project]=new(project,board,platform.Team,source,platform.PackageId,null,null,null,null,digest,now)
                    { AdaptivePlanning=true,Progressive=new("retained",source,source,[]) } } });
            producerState.Seed(key,new { sessionId,key,request });
            producerState.Seed(AgentOperatingStateKey.Create("remaining-work-judgment:v1",new { key,answer.Digest,judgmentBasis }),
                new WorkRefinementJudgment(returnCase == "stale-approval",feedback.Split("owner: ",2)[1]));
            var blocked = queue.Add(new("Review proposal","Check work","High",null,"retained",
                CorrelationId:$"producer-corrective-planning:{correction.Id:N}:returned:{sessionId:N}")
                { WorkContext = new(project,platform.Team,board,SourceFingerprint:correction.Id.ToString("D")) });
            queue.Track(blocked with { Status = "Blocked", BlockReason=feedback });
            var original = blocked with { Id = Guid.NewGuid(), Status="Blocked",BlockReason=feedback,
                CorrelationId=$"producer-corrective-planning:{correction.Id:N}" };
            queue.Track(original);
            if (returnCase != null)
            {
                queue.Track(blocked with {
                    Title="Revoir les éditions", Description="Vérifier séparément les deux versions.",
                    Status=returnCase == "cancelled" ? "Cancelled" : "Blocked",
                    OwnerOrganizationUserId=returnCase == "foreign-owner" ? Guid.NewGuid() : manager,
                    BlockReason="Les modifications demandées restent à examiner." });
                queue.Track(original with { Title="Revisar el borrador", Description="Comprobar ambas versiones.",
                    BlockReason="Revisión pendiente." });
            }
            queue.Track(blocked with { Id = Guid.NewGuid(),Status="Completed",CorrelationId=$"producer-estimation:{board:N}:{digest}:3:sprint-v5",
                WorkContext=new(project,platform.Team,board,SourceFingerprint:digest) });
            await platform.EnableRevisionDocumentsAsync(platforms[platform.Victor.OrganizationUserId]);
            if (DeliversDocuments(variant))
                await platform.EnableRevisionDocumentsAsync(platforms[platform.Engineer.OrganizationUserId],platform.Engineer);
            platforms[platform.Victor.OrganizationUserId].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond,async (r,ct) => {
                    await CoordinationDocumentSharing.ShareAsync(platform.Db,platform.Organization,platform.Victor.OrganizationUserId,
                        platform.Victor.AgentInstallationId,platform.Gabriel.AgentInstallationId,r.Artifact,ct);
                    await platform.Db.SaveChangesAsync(ct);
                    return Respond(platform.Victor,r);
                });
            var http = RevisionInference;
            var analysis = AnalysisCase.For(variant);
            // Only an inference-backed planning step owns a planning stream.
            // A scripted setup can share a brief with another live scenario.
            var capture = liveRepairOnly || live && (analysis != null || variant is "shared" or "documents" or "decision" or "linked")
                ? new RefinementInferenceCapture(returnCase != null ? "c4-" + returnCase : repair ? "g3-" + variant : variant!) : null;
            int calls = 0;
            // The historical judgment already rejected the initial draft. Exercise the last
            // permitted revision on the alternate team and prove no rejected item was published.
            var withdrawn = !live && variant=="a2-three" && platform.Engineer.Role=="software-developer";
            var returnFirstRevision = withdrawn || !live && (variant is "legacy" or "r2-omission" || variant == null && platform.Engineer.Role == "software-developer");
            int managerReviews = 0;
            int changedReviews = 0;
            string? revisionPrompt = null;
            var conflict = !live && variant=="x2-revised" && platform.Engineer.Role == "game-engineer"
                ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","glimmer-conflicting-reviews.json")) : null;
            int reviewCorrections = 0;
            int riskChecks = 0;
            var glimmerEstimate = ambiguousHold || platform.Engineer.Role=="software-developer" && variant=="g2-wait" && !live;
            var estimateFixture=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                AppContext.BaseDirectory,"Fixtures",ambiguousHold ? "glimmer-ambiguous-hold.json" :
                    glimmerEstimate ? "glimmer-reserved-estimate.json" : "qwen-returned-estimate.json")));
            const string requiredSeparation = "The two distinct documents each require a separate assignment and review.";
            var staleRejection = !live && variant=="x2-revised" && platform.Engineer.Role == "software-developer"
                ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","glimmer-superseded-rejection.json")) : null;
            int plans = 0;
            int fieldRepairs = 0;
            var batches = new List<int[]>();
            var retainedBatch = variant == "retained-batch";
            // Scripted dispositions for the frozen incident in finding ID order.
            // The only new increment handles finding 14. Everything else stays
            // proposed for its owner. A proposal link is not proof of delivery.
            int[] proposalByFinding = [2,16,16,9,13,16,3,5,12,10,13,16,12,14,-1,3,5,3,3];
            if (retainedBatch)
            {
                Assert.Equal(24, items.Count);
                Assert.Equal(18, prior.Items.Count);
                Assert.Equal(19, findings.Length);
                Assert.Contains("sweep.ts", findings.OrderBy(f => f.Id).ElementAt(14).Summary);
            }
            foreach (var actor in platform.SavedParticipants.Where(p=>platforms.ContainsKey(p.OrganizationUserId)))
                SetModel(actor,live || liveRepairOnly ? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "fixture",async (r,ct) => {
                    var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                        role=m.GetProperty("role").GetString(),content=m.GetProperty("text").GetString()! }).ToList();
                    var first = messages[0].content;
                    if (variant is "o2-zero" or "o2-missing" && first.Contains("Revise the rejected"))
                    {
                        var input=JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        var preserved=Assert.Single(input.GetProperty("retainedApprovals").EnumerateArray());
                        Assert.Equal(FreshTeamSprintPlatform.PriorPeriod,preserved.GetString());
                        Assert.DoesNotContain("zero changes",preserved.GetString());
                    }
                    log($"{++calls} {actor.Role} {first[..Math.Min(72,first.Length)]}");
                    if (repair && variant is "editions" or "reordered" && first.Contains("Correct only the requested field"))
                    {
                        Assert.Equal(1,++fieldRepairs);
                        var patch=messages.Last().content;
                        Assert.Contains("amendments[2].index",patch);
                        Assert.Contains("duplicate edit",patch);
                        Assert.Contains("guide/fr.md",patch);
                        Assert.DoesNotContain("guide/en.md",patch);
                        Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalItemKey!=null,ct));
                        if (liveRepairOnly) return await InferAsync();
                        return new {text="""{"value":null}"""};
                    }
                    if (repair && variant == "documents" && first.Contains("Revise the rejected"))
                    {
                        Assert.Equal(1, ++plans);
                        var proposal = JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        Assert.Equal(2, Assert.Single(proposal.GetProperty("proposed").EnumerateArray()).GetProperty("index").GetInt32());
                        return new { text=JsonSerializer.Serialize(new {
                            rationale="Keep the two independent results and remove the obsolete combined proposal.",
                            amendments=new[] { new { index=0, title="Unrelated draft", description="Withdraw an unrelated outline.",
                                acceptanceCriteria=new[]{"Unrelated outline removed"} } },
                            increments=new[]{"controls","score"}.Select((name,n)=>new {
                                kind=n==0?"Task":"Bug", title="Publish "+name, roleKey=platform.Engineer.Role,
                                sourceParts=new[]{1+n,5}, plannedEdits=new[]{"docs/"+name+".md"},verifications=Array.Empty<object>() }),
                            coverage=findings.Select((f,index)=>new { kind="next",indexes=new[]{index},reason=f.Summary })
                        }) };
                    }
                    if (repair && first.Contains("Decide whether the proposed edit"))
                    {
                        Assert.Equal(1, ++fieldRepairs);
                        var patch = messages.Last().content;
                        Assert.Contains("amendments[0].index",patch);
                        Assert.Contains("Reference 0",patch);
                        Assert.DoesNotContain("increments",patch);
                        Assert.DoesNotContain("coverage",patch);
                        if (!live) return new {text="""{"value":false}"""};
                    }
                    if (variant is "o2-zero" or "o2-missing" && first.Contains("Review this proposed additive"))
                    {
                        var inventory=JsonSerializer.Deserialize<JsonElement>(messages[1].content).GetProperty("inventory");
                        var proof=Assert.Single(inventory.GetProperty("sources").EnumerateArray()
                            .SelectMany(s=>s.GetProperty("acceptedProofs").EnumerateArray()));
                        var index=Assert.Single(proof.GetProperty("existingIndexes").EnumerateArray()).GetInt32();
                        Assert.Equal("Completed",inventory.GetProperty("existingWork")[index].GetProperty("Status").GetString());
                        Assert.DoesNotContain("zero changes",proof.GetRawText());
                    }
                    if (!live && variant=="g2-reuse" && interruptAfter>0 && first.Contains("Review this proposed additive"))
                    {
                        var replies = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(
                            AppContext.BaseDirectory,"Fixtures","glimmer-reviewed-omission.json")))!;
                        Assert.Equal(items.Count,await platform.Db.CoreWorkTasks.CountAsync(t=>t.BoardId==board,ct));
                        if (messages.Count==2) return new { text=replies[0] };
                        Assert.Contains("current independent evidence",messages.Last().content);
                        reviewCorrections++;
                        return new { text=replies[1] };
                    }
                    if (withdrawn && first.Contains("Review this proposed additive") && managerReviews==0)
                    {
                        var replies=JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(
                            AppContext.BaseDirectory,"Fixtures","qwen-unresolved-and-incomplete.json")))!;
                        Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalItemKey!=null,ct));
                        if(messages.Count==2) return new {text=replies[0]};
                        Assert.Contains("results: []",messages.Last().content);
                        managerReviews++;
                        return new {text=replies[1]};
                    }
                    if (variant=="linked" && first.Contains("Review this proposed additive"))
                    {
                        var reviewInput=JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        var linked=Assert.Single(reviewInput.GetProperty("linkedWork").EnumerateArray());
                        Assert.False(reviewInput.GetProperty("inventory").TryGetProperty("existingWork",out _));
                        Assert.Equal("G-2",linked.GetProperty("Identifier").GetString());
                        Assert.Equal(Assert.Single(findings).Id,linked.GetProperty("FindingId").GetGuid());
                        Assert.Contains("Unverified",reviewInput.GetProperty("inventory").GetRawText());
                    }
                    if (recordedReport != null && (first.Contains("Revise the rejected") || first.Contains("Review this proposed additive")))
                    {
                        Assert.False(live);
                        var saved=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                            AppContext.BaseDirectory,"Fixtures",recordedReport+".json")));
                        if (first.Contains("Revise the rejected"))
                        {
                            plans++;
                            return new { text=saved.GetProperty("author").GetRawText() };
                        }
                        var recorded=saved.GetProperty("review").GetRawText();
                        if (variant=="o2-missing")
                        {
                            // Supply only the omitted review link. Production code must
                            // independently verify the earlier candidate at each lease.
                            var review=System.Text.Json.Nodes.JsonNode.Parse(recorded)!;
                            var mapped=review["results"]![0]!;
                            Assert.Empty(mapped["existingIndexes"]!.AsArray());
                            var source=JsonSerializer.Deserialize<JsonElement>(messages[1].content)
                                .GetProperty("inventory").GetProperty("sources").EnumerateArray()
                                .Single(s=>s.GetProperty("Status").GetString()=="Verified");
                            var proof=Assert.Single(source.GetProperty("acceptedProofs").EnumerateArray());
                            mapped["existingIndexes"]=System.Text.Json.Nodes.JsonNode.Parse(proof.GetProperty("existingIndexes").GetRawText());
                            managerReviews++;
                            reviewCorrections++;
                            return new {text=review.ToJsonString()};
                        }
                        if (messages.Count==2)
                        {
                            managerReviews++;
                            return new { text=recorded };
                        }
                        Assert.Contains("materialGaps",messages.Last().content);
                        Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalItemKey!=null,ct));
                        reviewCorrections++;
                        return new { text=CompleteHistoricalReview(recorded) };
                    }
                    if (variant is "r2-omission" or "x2-revised" && first.Contains("Revise the rejected") && plans==0)
                    {
                        plans++;
                        log("Injected a May-only proposal.");
                        var may=analysis!.ScriptedPlan(platform.Engineer.Role,messages[1].content,
                            proposedDescription:IncompleteResearch,
                            proposedCriterion: variant=="x2-revised" ? "Report 82 May loans in records/loans.md and cite the desk log." : null);
                        return new { text=may };
                    }
                    if (variant=="x2-revised" && first.Contains("Review this proposed additive"))
                    {
                        var input=JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        var evidence=input.GetProperty("inventory").GetRawText();
                        Assert.False(input.TryGetProperty("approvedSource", out _));
                        Assert.Equal(JsonValueKind.Null,input.GetProperty("supportingSource").ValueKind);
                        if (messages.Count>2)
                        {
                            reviewCorrections++;
                            if (!live) Assert.Contains("Separate review",messages.Last().content);
                        }
                        else if (++changedReviews==1)
                        {
                            Assert.DoesNotContain(ResearchQuestion,evidence);
                            await platform.ExtendBriefAsync(OriginalQuestion,ResearchQuestion);
                            if (staleRejection != null) return new {text=staleRejection};
                        }
                        else
                        {
                            Assert.Contains(ResearchQuestion,evidence);
                            Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalCoordinationSessionId!=null,ct));
                            if (!live && changedReviews==2)
                                return new {text=JsonSerializer.Serialize(new {withinApprovedScope=false,reason=ResearchQuestion,results=Array.Empty<object>()})};
                            if (changedReviews==3 && conflict!=null) return new {text=CompleteHistoricalReview(conflict)};
                        }
                    }
                    if (!live && variant=="g2-wait" && first.Contains("Review this proposed additive"))
                    {
                        if (++reviewCorrections==1)
                            return new {text=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","qwen-reviewer-wait.json"))};
                        Assert.Equal(2,reviewCorrections);
                        Assert.Contains("Only the reviewer",messages.Last().content);
                        Assert.Equal(1,plans);
                        Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalCoordinationSessionId!=null,ct));
                    }
                    if (variant=="x2-revised" && first.Contains("Revise the rejected"))
                    {
                        revisionPrompt ??= messages[1].content;
                    }
                    if (variant=="r2-omission" && first.Contains("Review this proposed additive"))
                    {
                        var input=JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        Assert.Contains(ResearchQuestion,input.GetProperty("inventory").GetRawText());
                        if (managerReviews==0 && !live) Assert.DoesNotContain("June",input.GetProperty("draft").GetProperty("assignments").GetRawText());
                    }
                    if (!live && variant is "g2-separate" or "g2-copies" &&
                        first.Contains("Review this proposed additive") && messages.Count>2)
                    {
                        reviewCorrections++;
                        Assert.Contains(variant=="g2-copies" ? "repeated result" : "Separate review",messages.Last().content);
                        Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalItemKey != null,ct));
                        return new {text=JsonSerializer.Serialize(new {withinApprovedScope=false,
                            reason=requiredSeparation,results=Array.Empty<object>()})};
                    }
                    // Supply the same first proposal in the two counterfactuals.
                    // The manager, any repair and all delivery judgments use the provider.
                    if (live && variant is "g2-handbook" or "g2-separate" &&
                        first.Contains("Revise the rejected") && plans++ == 0)
                    {
                        log("Injected first draft for the paired reviewer check.");
                        return new { text=(analysis! with { Targets=["docs/handbook.md"] }).ScriptedPlan(
                            platform.Engineer.Role,messages[1].content,proposedDescription:OutcomeAdmissionCase.Combined,
                            combinedCriteria:OutcomeAdmissionCase.CombinedCriteria) };
                    }
                    if (live) return await InferAsync();
                    async Task<object> InferAsync()
                    {
                        if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind==JsonValueKind.String)
                            messages.Insert(0,new { role=(string?)"system",content=instruction.GetString()! });
                        var body = new { messages, model=modelNames[actor.OrganizationUserId], response_format=ReviewFormat(r,true),
                                temperature=0.1, max_tokens=8192, chat_template_kwargs=new { enable_thinking=false } };
                        JsonElement value;
                        if (capture != null) value = await capture.SendAsync(http,actor.Role,body,ct);
                        else
                        {
                            using var response = await http.PostAsJsonAsync(Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL")!.TrimEnd('/')+"/chat/completions",body,ct);
                            response.EnsureSuccessStatusCode();
                            value = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                        }
                        var choice = value.GetProperty("choices")[0];
                        var text = choice.GetProperty("message").GetProperty("content").GetString()!;
                        var finish = choice.TryGetProperty("finish_reason",out var end) ? end.GetString() : null;
                        long? Tokens(string name) => value.TryGetProperty("usage",out var u) && u.ValueKind == JsonValueKind.Object &&
                            u.TryGetProperty(name,out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var count) ? count : null;
                        var inputTokenCount = Tokens("prompt_tokens");
                        var outputTokenCount = Tokens("completion_tokens");
                        log($"Inference {calls} model={modelNames[actor.OrganizationUserId]} input={inputTokenCount} output={outputTokenCount} limit=8192 finish={finish ?? "unknown"}");
                        if (Environment.GetEnvironmentVariable("CSWEET_REVIEW_TRACE") is { } trace)
                            await File.WriteAllTextAsync(Path.Combine(trace, $"response-{calls}.json"), text,ct);
                        return new { text, finishReason = finish, inputTokenCount, outputTokenCount };
                    }
                    if (variant=="g2-wait" && actor.AgentInstallationId==platform.Engineer.AgentInstallationId)
                    {
                        var estimate=model.Answer(actor,r);
                        Assert.True(JsonSerializer.SerializeToElement(estimate).TryGetProperty("estimates",out _));
                        var ticket = Assert.Single(JsonSerializer.Deserialize<JsonElement>(messages[1].content)
                            .GetProperty("work").EnumerateArray());
                        Assert.Contains(ticket.GetProperty("Constraints").EnumerateArray(),
                            c => c.GetString()!.Contains("Deliver the independent controls guide"));
                        Assert.DoesNotContain("Confirm scoring", ticket.GetRawText());
                        return new {text=estimateFixture.GetProperty("estimate").GetString()};
                    }
                    if (variant=="g2-wait" && first.Contains("preventsScheduling"))
                    {
                        var evidence = JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                        if (!ambiguousHold) Assert.Contains("scoring reference",messages[1].content);
                        var schema=r.GetProperty("responseSchema");
                        Assert.Equal("boolean",schema.GetProperty("properties").GetProperty("preventsScheduling").GetProperty("type").GetString());
                        Assert.Equal("preventsScheduling",Assert.Single(schema.GetProperty("required").EnumerateArray()).GetString());
                        Assert.Equal("Deliver the independent controls guide", Assert.Single(evidence.GetProperty("assignedScope").EnumerateArray()).GetString());
                        Assert.DoesNotContain("Confirm scoring", evidence.GetProperty("Description").GetString());
                        Assert.Equal("Confirm scoring", Assert.Single(evidence.GetProperty("reservedAtReview").EnumerateArray()).GetString());
                        if (glimmerEstimate)
                        {
                            // The recorded estimate overstated the hold. The corrected
                            // judgment here is scripted. Live inference must prove it separately.
                            Assert.True(JsonSerializer.Deserialize<JsonElement>(estimateFixture.GetProperty("risk").GetString()!)
                                .GetProperty("preventsScheduling").GetBoolean());
                            Assert.Contains("Separate management decision",messages[1].content);
                            riskChecks++;
                            return new {text="""{"preventsScheduling":false}"""};
                        }
                        if (++riskChecks==1) return new {text=estimateFixture.GetProperty("risk").GetString()};
                        Assert.Equal(2,riskChecks);
                        Assert.Contains("present impediment",messages.Last().content);
                        return new {text="""{"preventsScheduling":false}"""};
                    }
                    if (retainedBatch && first.Contains("Revise the rejected"))
                        return new { text = JsonSerializer.Serialize(new {
                            rationale="Address the collision boundary separately and retain the verification proposals.",
                            amendments=Array.Empty<object>(),
                            increments=new[] { new { title="Correct the lower collision boundary",
                                description="Handle a missed paddle at the lower boundary and test the transition.",
                                roleKey=platform.Engineer.Role, acceptanceCriteria=new[]{"A missed ball crosses the lower boundary without reflecting."},
                                plannedEdits=new[]{"src/core/simulation/sweep.ts"}, verifications=Array.Empty<object>(), findingNumbers=new[]{14} } }
                        }) };
                    if (variant == "batched" && first.Contains("Revise the rejected"))
                        return new { text = JsonSerializer.Serialize(new {
                            rationale="The capture investigation stays with its owner.", amendments = Array.Empty<object>(),
                            increments = new[] { new { title="Restore score display", description="Preserve the score at game over and verify by regression.",
                                roleKey=platform.Engineer.Role, acceptanceCriteria=new[] { "The final score remains visible at game over." },
                                plannedEdits=new[] { "src/score.ts" }, verifications=Array.Empty<object>(), findingNumbers = new[] { 0 } } }
                        }) };
                    if ((retainedBatch || variant == "batched") && first.Contains("Reconcile just"))
                    {
                        var ids = JsonSerializer.Deserialize<JsonElement>(messages.Last().content).GetProperty("requested")
                            .EnumerateArray().Select(x => x.GetProperty("item").GetInt32()).ToArray();
                        batches.Add(ids);
                        if (retainedBatch)
                        {
                            if (batches.Count == 2) Assert.Contains("p99",messages.Last().content);
                            return new { text = JsonSerializer.Serialize(new { decisions=ids.Select(item => new {
                                item, choice=batches.Count == 1 && item == 2 ? "p99" : $"p{proposalByFinding[item]}",
                                reason="Preserve the corresponding verification proposal for its owner."
                            }) }) };
                        }
                        if (liveRepairOnly && batches.Count == 2)
                        {
                            Assert.Equal([2], ids);
                            Assert.Contains("w99", messages.Last().content);
                            return await InferAsync();
                        }
                        return new { text = JsonSerializer.Serialize(new { decisions = ids
                            .Where(i => repair || batches.Count != 1 || i != 2)
                            .Select(item => new { item, choice=repair && batches.Count == 1 && item == 2 ? "w99" : "w0",
                                reason="Verify in the original capture investigation." }) }) };
                    }
                    if (first.Contains("Revise the rejected") && variant != null)
                    {
                        if (variant is "legacy" or "decision")
                        {
                            var evidence = JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                            var available = evidence.GetProperty("openWork").EnumerateArray()
                                .ToDictionary(w => w.GetProperty("identifier").GetString()!, w => w.GetProperty("index").GetInt32());
                            bool clarified = evidence.GetProperty("feedback").GetString()!.Contains("G-3");
                            Assert.Equal(plans++ == 1,clarified);
                            Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalItemKey != null,ct));
                            return new { text=JsonSerializer.Serialize(new {
                                rationale="Reconcile against the owner's references.",amendments=Array.Empty<object>(),increments=Array.Empty<object>(),
                                coverage=clarified && variant == "decision" ?
                                    new object[] { new {kind="existing",index=(int?)null,reason="Confirmed by the owner."} } :
                                    new object[] {
                                    new {kind="existing",index=available["G-2"],reason="Explicit first reference."},
                                    clarified ? new {kind="existing",index=available["G-3"],reason="Confirmed by the owner."} :
                                        new {kind="clarify",reason="Both investigations have this title. Await the owner's ticket reference."}
                                } }) };
                        }
                        if (analysis != null)
                        {
                            plans++;
                            if (repair && variant is "editions" or "reordered")
                            {
                                Assert.Equal(1,plans);
                                var proposal=System.Text.Json.Nodes.JsonNode.Parse(
                                    analysis.ScriptedPlan(platform.Engineer.Role,messages[1].content))!;
                                var edits=analysis.Targets.Select((path,n) => new {index=n+2,title="Field Guide",
                                    description="Preserve independent approval for "+path,acceptanceCriteria=new[]{path}}).ToArray();
                                proposal["amendments"]=JsonSerializer.SerializeToNode(edits.Reverse()
                                    .Append(edits.Single(e=>e.acceptanceCriteria[0]=="guide/fr.md")));
                                return new {text=proposal.ToJsonString()};
                            }
                            if (!live && variant is "c2-cues" or "o2-missing")
                            {
                                var input = JsonSerializer.Deserialize<JsonElement>(messages[1].content);
                                var current = Assert.Single(input.GetProperty("sourceParts").EnumerateArray());
                                Assert.Equal(analysis.Brief,current.GetProperty("text").GetString());
                                Assert.NotEqual(analysis.Brief,Assert.Single(input.GetProperty("retainedApprovals").EnumerateArray()).GetString());
                                var incidents = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(
                                    Path.Combine(AppContext.BaseDirectory,"Fixtures","retained-assignment-plans.json")))!;
                                var plan = System.Text.Json.Nodes.JsonNode.Parse(incidents[variant])!;
                                var increment = Assert.Single(plan["increments"]!.AsArray())!;
                                // Keep the conflicting instructions from 42b. Only the selected
                                // original brief should survive into the leased assignment.
                                increment["roleKey"] = platform.Engineer.Role;
                                increment["sourceParts"] = new System.Text.Json.Nodes.JsonArray(current.GetProperty("index").GetInt32());
                                return new { text=plan.ToJsonString() };
                            }
                            if (withdrawn)
                            {
                                var feedbackText=JsonSerializer.Deserialize<JsonElement>(messages[1].content).GetProperty("feedback").GetString();
                                if(plans==2) Assert.Contains("Three quotes are mandatory",feedbackText);
                                Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t=>t.ProposalItemKey!=null,ct));
                                const string basis="Compare available totals, disclose the refusal and mark the comparison provisional.";
                                var detail=plans==1 ? basis : basis+" Three quotes are mandatory for final acceptance. Keep the owner's decision pending.";
                                return new {text=analysis.ScriptedPlan(platform.Engineer.Role,messages[1].content,
                                    proposedDescription:detail,proposedCriterion:detail)};
                            }
                            if (variant is "r2-omission" or "x2-revised")
                            {
                                Assert.Contains(ResearchQuestion,messages[1].content);
                                return new { text=analysis.ScriptedPlan(platform.Engineer.Role,messages[1].content,
                                    proposedDescription:analysis.Brief+" "+ResearchQuestion) };
                            }
                            if (variant=="overlap" && plans==2)
                            {
                                Assert.Contains("write target", messages.Last().content);
                                Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalItemKey != null,ct));
                            }
                            if (variant is "g2-separate" or "g2-copies" && plans==2)
                            {
                                Assert.Equal(requiredSeparation,JsonSerializer.Deserialize<JsonElement>(messages[1].content)
                                    .GetProperty("feedback").GetString());
                                Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalItemKey != null,ct));
                            }
                            var merged = variant=="g2-handbook" || variant=="g2-separate" && plans==1;
                            var proposed = merged ? analysis with { Targets=["docs/handbook.md"] } : analysis;
                            if (variant=="g2-copies" && plans==1)
                            {
                                proposed = analysis with { Targets=["docs/controls.md","docs/controls-copy.md"] };
                                return new { text=proposed.ScriptedPlan(platform.Engineer.Role,messages[1].content,
                                    proposedDescription:"Document only the arrow keys and space to launch in the controls guide.")
                                    .Replace("Scoring reference is wrong.","Controls guide is missing.") };
                            }
                            return new { text=proposed.ScriptedPlan(platform.Engineer.Role,messages[1].content,variant=="overlap" && plans==1,
                                merged ? OutcomeAdmissionCase.Combined : null,
                                combinedCriteria:merged ? OutcomeAdmissionCase.CombinedCriteria : null) };
                        }
                        if (variant=="documents")
                        {
                            var parts=JsonSerializer.Deserialize<JsonElement>(messages[1].content).GetProperty("sourceParts");
                            Assert.Contains("docs/controls.md",parts[1].GetProperty("text").GetString());
                            Assert.Contains("docs/score.md",parts[2].GetProperty("text").GetString());
                            return new { text=JsonSerializer.Serialize(new {
                                rationale="Preserve the two requested results separately.", amendments=Array.Empty<object>(),
                                increments=new[]{"controls","score"}.Select((name,n)=>new {
                                    kind=n==0?"Task":"Bug", title="Publish "+name, roleKey=platform.Engineer.Role,
                                    description="A competing paraphrase must not redefine the selected result.",
                                    sourceParts=new[]{1+n,5}, plannedEdits=new[]{"docs/"+name+".md"},verifications=Array.Empty<object>() }),
                                coverage=findings.Select((f,index)=>new { kind="next",indexes=new[]{index},reason=f.Summary })
                            }) };
                        }
                        if (variant == "linked")
                        {
                            Assert.False(live);
                            var incident = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(
                                AppContext.BaseDirectory, "Fixtures", "link-review-inventory.json")))!;
                            // The old review rejected the open investigation, prompting a duplicate.
                            Assert.False(JsonSerializer.Deserialize<JsonElement>(incident[1]).GetProperty("withinApprovedScope").GetBoolean());
                            Assert.Single(JsonSerializer.Deserialize<JsonElement>(incident[2]).GetProperty("increments").EnumerateArray());
                            return new { text = incident[0] };
                        }
                        var increments = new[] { "controls", "score" }.Select((name,n) => (object)new { kind=n==0?"Task":"Bug",
                                title="Document "+name, description="Publish the approved "+name+" reference with independent review.",
                                roleKey=platform.Engineer.Role, acceptanceCriteria=new[]{ name+" guide is accurate" },
                                plannedEdits=new[]{ "docs/"+name+".md" }, verifications=Array.Empty<object>() }).ToArray();
                        return new { text=JsonSerializer.Serialize(new { rationale="Keep coverage explicit", amendments=Array.Empty<object>(),
                            increments, coverage=findings.Select((f,index)=>new { kind="next",index=(int?)(variant=="shared"?null:index),
                                indexes=variant=="shared"?new[]{0,1}:null,reason=f.Summary }) }) };
                    }
                    object responseObject = first.Contains("Revise the rejected") ? new {
                        rationale=managerReviews == 0 ? "Keep the investigation separate from the score repair." :
                            "Add a separate game-over score regression while leaving the investigation untouched.",
                        amendments = Array.Empty<object>(), next=new { title="Restore score display",description="Keep the final score visible after game over and test the result.",
                            roleKey=platform.Engineer.Role, acceptanceCriteria=new[]{"The final score remains visible at game over."},
                            plannedEdits=new[]{"src/score.ts"}, verifications=Array.Empty<object>() },
                        coverage=new object[]{new { kind="next",reason="Restore score" },new { kind="existing",index=0,reason="Investigation" }} } :
                        first.Contains("Review this proposed additive") ?
                            new { withinApprovedScope=++managerReviews > 1 || !returnFirstRevision, materialGaps=Array.Empty<string>(),
                                results=OutcomeAdmissionCase.Review(messages[1].content,variant),
                                waiting=OutcomeAdmissionCase.Pending(messages[1].content,variant),
                                reason=returnFirstRevision && managerReviews == 1 ?
                                    (variant=="r2-omission" ? ResearchQuestion :
                                     variant=="legacy" ? "I confirm the missing second reference is G-3. Preserve the first one." :
                                        "Give the scoring regression its own check.") : "Only missing work" }
                            : model.Answer(actor,r);
                    return new { text=JsonSerializer.Serialize(responseObject,JsonSerializerOptions.Web) };
                });
            var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(),now,now.AddMinutes(5),AgentAttentionReasons.Startup);
            await StartHostsAsync();
            if (variant == "decision")
            {
                await ClarifyReferenceAsync(request,prior,findings,feedback,() => calls);
                capture?.CheckReplay();
                return;
            }
            var writes = new Dictionary<string, Guid>();
            var interrupted = false;
            if (interruptAfter > 0)
            {
                queue.FollowAutomaticRetries = true;
                platform.AfterProposalWrite = item => {
                    Assert.True(writes.TryAdd(item.ProposalProvenance!.ProposalItemKey,item.Id), "Reissued a published key");
                    if (writes.Count != interruptAfter) return;
                    interrupted = true;
                    throw new IOException("Lost the proposal item receipt after commit.");
                };
            }
            await DeliverStoppedAsync(wake);
            if (interruptAfter > 0)
            {
                if (!interrupted) await PlanAsync(reachedWait: () => interrupted);
                Assert.True(interrupted);
                Assert.Equal(interruptAfter,writes.Count);
                Assert.False(await platform.Db.WorkSprints.AnyAsync(s => s.Status == WorkSprintStatus.Active));
                await StartHostsAsync();
                await DeliverStoppedAsync(wake);
                queue.FollowAutomaticRetries = false;
            }
            if (returnCase != null)
            {
                var reopened = queue.Get(blocked.Id);
                await StartHostsAsync();
                await DeliverStoppedAsync(wake);
                Assert.Equal(reopened, queue.Get(blocked.Id));
                if (returnCase != "translated")
                {
                    Assert.Equal(returnCase == "cancelled" ? "Cancelled" : "Blocked", reopened.Status);
                    Assert.Equal("Blocked", queue.Get(original.Id).Status);
                    Assert.Single(sessions);
                    Assert.Equal(0, calls);
                    return;
                }
                foreach (var card in new[] { reopened, queue.Get(original.Id) })
                    Assert.Contains(card.Status, new[] { "Ready", "Running", "Completed" });
            }
            bool AccessHeld()
            {
                if (!restricted) return false;
                var reviews = new[]{queue.Get(original.Id),queue.Get(blocked.Id)};
                return reviews.All(c => c.Status=="Blocked" && c.BlockReason?.Contains("provide access")==true && c.OwnerOrganizationUserId==manager);
            }
            if (restricted)
            {
                Assert.True(AccessHeld());
                var stopped = new[]{queue.Get(original.Id),queue.Get(blocked.Id)};
                await StartHostsAsync();
                await DeliverStoppedAsync(wake);
                Assert.Equal(stopped,new[]{queue.Get(original.Id),queue.Get(blocked.Id)});
                Assert.Equal(0,calls);
                Assert.Single(sessions);
                Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalCoordinationSessionId!=null));
                if (restoreAccess)
                {
                    restricted=false;
                    queue.AllowBlock=false;
                    await StartHostsAsync();
                    await DeliverStoppedAsync(wake);
                }
            }
            if (!AccessHeld()) await PlanAsync(reachedWait: () => AccessHeld() || variant is "linked" or "legacy" && queue.Get(original.Id).Status == "Completed" &&
                queue.Get(blocked.Id).Status == "Completed");
            var accepted = calls;
            static string CompleteHistoricalReview(string recorded)
            {
                // Script just the new omission check. Preserve all recorded mappings
                // including the historical conflict over separate approvals.
                var reply=System.Text.Json.Nodes.JsonNode.Parse(recorded)!.AsObject();
                reply.Add("materialGaps",new System.Text.Json.Nodes.JsonArray());
                return reply.ToJsonString();
            }
            if (!live && variant=="g2-wait")
            {
                Assert.Equal(2,reviewCorrections);
                Assert.Equal(glimmerEstimate ? 1 : 2,riskChecks);
            }
            if (recordedReport!=null || conflict!=null || !live && variant=="g2-reuse" && interruptAfter>0 ||
                !live && variant is "g2-separate" or "g2-copies")
                Assert.Equal(1,reviewCorrections);
            if (variant=="x2-revised")
            {
                Assert.Equal(3,changedReviews);
                Assert.Contains(ResearchQuestion,revisionPrompt);
            }
            var retained = await platform.RevisionReceiptsAsync(plan.Id);
            log("Before redelivery " + retained);
            await StartHostsAsync();
            await DeliverStoppedAsync(wake);
            if (firstWake != null)
            {
                var replay = await hosts[manager].DeliverEventAsync(PersonalTodoEvents.Available,firstWake,firstEvent);
                Assert.True(replay.Succeeded,replay.Error);
            }
            else Assert.True(AccessHeld());
            var observed = await platform.RevisionReceiptsAsync(plan.Id);
            log("After redelivery " + observed);
            Assert.Equal(retained,observed);
            Assert.Equal(accepted,calls);
            capture?.CheckReplay();
            if (variant is "r2-omission" or "r2-restricted") Assert.True(platform.LastPageReads>0);
            if (variant=="r2-restricted")
            {
                Assert.True(AccessHeld());
                Assert.Equal(0,calls);
                Assert.Empty(await platform.Db.WorkOutcomeRecords.ToArrayAsync());
                Assert.Single(sessions);
                return;
            }
            if (repair && variant == "documents") Assert.Equal(1, fieldRepairs);
            if (retainedBatch || variant == "batched")
            {
                Assert.Equal(repair ? 5 : 3,batches.Count);
                Assert.Equal([2],batches[1]);
                Assert.Equal(repair ? 18 : request.ConfirmedReferences == null ? 8 : 7,batches.SelectMany(x=>x).Distinct().Count());
                if (repair) Assert.Equal(19, batches.Sum(b => b.Length));
                if (request.ConfirmedReferences != null) Assert.DoesNotContain(8,batches.SelectMany(x=>x));
            }
            var directory = await producer.CreateContext().Platform.PersonalTodo.ListAsync();
            var estimates = directory.Boards.SelectMany(b=>b.Items).Where(card => card.CorrelationId?.StartsWith("producer-estimation:")==true &&
                card.WorkContext?.BoardId==board && card.CorrelationId!=$"producer-estimation:{board:N}:{digest}:3:sprint-v5").ToArray();
            Assert.Equal(variant is "linked" or "legacy" ? 0 : 1, estimates.Length);
            Assert.Equal("Completed",queue.Get(original.Id).Status);
            Assert.Equal("Completed",queue.Get(blocked.Id).Status);
            Assert.Equal(findings.Length,await platform.Db.Set<WorkDeliveryFinding>().CountAsync(f=>f.PlanId==plan.Id && f.Status=="Open"));
            var revisions = sessions.Values.Where(s=>s.Id!=sessionId && s.Turns[0].Artifact?.Type==ScopedWorkRefinement.RequestType).ToArray();
            Assert.InRange(revisions.Length,1,RefinementRecovery.RevisionLimit);
            if (variant=="g2-handbook") Assert.Single(revisions);
            if (returnFirstRevision || variant is "g2-separate" or "g2-copies" or "r2-omission" or "x2-revised")
            {
                Assert.Equal(RefinementRecovery.RevisionLimit,revisions.Length);
                var declined = revisions.First().Id;
                Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalCoordinationSessionId == declined));
            }
            var revised = revisions.Last();
            if (returnCase != null) Assert.Single(revisions);
            var returned = revised.Turns.Last().Artifact!;
            var bound = revised.Turns.First().Artifact!.Payload.Deserialize<WorkRefinementRequest>(JsonSerializerOptions.Web)!;
            var approved = await ScopedWorkRefinement.ReadDraftAsync(returned,bound,producer.CreateContext().Platform.Artifacts,default);
            Assert.Equal(findings.OrderBy(f => f.Id).Select(f=>f.Id),approved.Register!.Findings.Select(f=>f.FindingId));
            if (retainedBatch || repair && variant == "documents")
                Assert.Equal(JsonSerializer.Serialize(prior.Items), JsonSerializer.Serialize(approved.Register.Retained));
            if (repair && variant is "editions" or "reordered")
            {
                Assert.Equal(1,fieldRepairs);
                Assert.Equal(4,approved.Register.Retained.Count);
                foreach(var edition in approved.Register.Retained.Skip(2))
                {
                    var path=Assert.Single(edition.PlannedEdits!);
                    Assert.Equal("Preserve independent approval for "+path,edition.Description);
                    Assert.Equal(path,Assert.Single(edition.AcceptanceCriteria));
                }
            }
            var published = await platform.Db.CoreWorkTasks.Where(t=>t.ProposalCoordinationSessionId==revised.Id).ToListAsync();
            var manifest = await producer.CreateContext().Platform.ReadOperatingStateAsync<RefinementPublication>(
                RefinementPublication.Key(returned.Key + ":" + returned.Digest),default);
            Assert.NotNull(manifest);
            Assert.Equal(JsonSerializer.Serialize(approved.Register.Findings),JsonSerializer.Serialize(manifest.Payload.Links));
            if (retainedBatch)
            {
                for (int i = 0; i < proposalByFinding.Length; i++)
                {
                    var link = manifest.Payload.Links[i];
                    if (proposalByFinding[i] < 0)
                    {
                        Assert.Equal("next", link.Kind);
                        Assert.Equal("Correct the lower collision boundary", approved.Items[link.ProposedIndex!.Value].Title);
                    }
                    else
                    {
                        Assert.Equal("retained", link.Kind);
                        Assert.Equal(proposalByFinding[i], link.ProposedIndex);
                    }
                }
            }
            Assert.Equal(manager, manifest.Payload.OwnerId);
            Assert.Equal(approved.Items.Count,manifest.Payload.ItemKeys.Count);
            if (request.ConfirmedReferences != null)
                Assert.Equal(request.ConfirmedReferences[findings[^1].Id],manifest.Payload.Links.Last().ExistingId);
            Assert.Equal(manifest.Payload.ItemKeys.Order(),published.Select(t=>t.ProposalItemKey).Order());
            if (interruptAfter > 0)
            {
                Assert.Equal(published.Count,writes.Count);
                Assert.All(published,t=>Assert.Equal(t.Id,writes[t.ProposalItemKey!]));
                Assert.Single(revisions);
            }
            if (variant == "legacy")
            {
                var before = revisions.First();
                var held = await ScopedWorkRefinement.ReadDraftAsync(before.Turns.Last().Artifact!,
                    before.Turns.First().Artifact!.Payload.Deserialize<WorkRefinementRequest>(JsonSerializerOptions.Web)!,
                    producer.CreateContext().Platform.Artifacts,default);
                Assert.Empty(held.Items);
                var unresolved = Assert.Single(held.Register!.Findings,x => x.Kind=="clarify");
                Assert.Null(unresolved.ExistingId);
                Assert.Equal(manager,unresolved.OwnerId);
                Assert.Null(unresolved.DecisionId);
                Assert.Equal(held.Register.Findings[0],manifest.Payload.Links[0]);
                Assert.Equal(items.Single(t => t.Identifier=="G-2").Id,manifest.Payload.Links[0].ExistingId);
                Assert.Equal(items.Single(t => t.Identifier=="G-3").Id,manifest.Payload.Links[1].ExistingId);
                Assert.Empty(published);
                return;
            }
            if (variant == "linked") {
                Assert.Empty(published);
                Assert.Equal("existing",Assert.Single(approved.Register.Findings).Kind);
                Assert.Equal((await producer.CreateContext().Platform.Work.ReadBoardAsync(board)).Items
                    .Single(i=>i.Identifier=="G-2").Id,Assert.Single(manifest.Payload.Links).ExistingId);
                return;
            }
            Assert.All(published,t=>Assert.Equal(returned.Digest,t.ProposalArtifactDigest));
            if (analysis != null)
            {
                if (!live && analysis.CommonTitle != null)
                    Assert.All(published.Where(t => t.IsExecutable),t => Assert.Equal(analysis.CommonTitle,t.Title));
                if (!live) Assert.Equal(withdrawn || variant is "overlap" or "g2-separate" or "g2-copies" or "r2-omission" or "x2-revised" ? 2 : 1,plans);
                if (withdrawn)
                {
                    var corrected=Assert.Single(published,t=>t.IsExecutable);
                    var specificationAfterRepair=JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
                        corrected.PlanningSpecificationJson!,JsonSerializerOptions.Web)!;
                    Assert.Contains("Three quotes are mandatory",Assert.Single(specificationAfterRepair.AcceptanceCriteria));
                    Assert.Equal(2,managerReviews);
                }
                if (!live && recordedReport == null && variant is "c2-cues" or "o2-missing")
                {
                    var task = Assert.Single(published,t=>t.IsExecutable);
                    var selectedPlan = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
                        task.PlanningSpecificationJson!,JsonSerializerOptions.Web)!;
                    Assert.Equal(analysis.Brief,Assert.Single(selectedPlan.AcceptanceCriteria));
                    Assert.EndsWith(analysis.Brief,Assert.Single(selectedPlan.Requirements));
                }
                analysis.Check(published.Where(t => t.IsExecutable).ToArray());
                return;
            }
            Assert.Equal(variant is "documents" or "shared" ? 6 : 3,published.Count);
            if (variant is "documents" or "shared")
            {
                var leaves = published.Where(t => t.IsExecutable).ToArray();
                Assert.Equal(2,leaves.Length);
                var documents = leaves.Select(t => JsonSerializer.Deserialize<WorkItemPlanningSpecification>(t.PlanningSpecificationJson!,JsonSerializerOptions.Web)!).ToArray();
                Assert.All(documents,d => Assert.Equal("Artifact",d.DeliveryKind));
                Assert.Equal(new[]{"docs/controls.md","docs/score.md"},documents.SelectMany(d=>EvidenceWriteScope.Read(d.Constraints)!.Targets).Order());
                if (variant=="documents" && !live)
                {
                    var guide=documents.Single(d=>EvidenceWriteScope.Read(d.Constraints)!.Targets.Single()=="docs/controls.md");
                    Assert.Equal(new[]{"First, a standalone text guide in docs/controls.md for the arrow keys and space to launch.",
                        "No source code changes."},guide.AcceptanceCriteria);
                    Assert.DoesNotContain("paddle",string.Join(" ",guide.Requirements));
                    Assert.DoesNotContain("competing paraphrase",string.Join(" ",guide.Requirements));
                }
                var scopes = documents.Select(d => EvidenceWriteScope.Read(d.Constraints)!).ToArray();
                Assert.Equal(findings.Select(f => f.Id).Order(),scopes.SelectMany(s=>s.FindingIds).Distinct().Order());
                if (variant == "shared")
                {
                    Assert.Single(manifest.Payload.Links);
                    Assert.All(scopes,s => Assert.Equal(manager,s.ResolutionOwnerId));
                    Assert.All(scopes, s => Assert.Equal(findings[0].Id, Assert.Single(s.FindingIds)));
                    Assert.Equal(2, leaves.Select(t => t.ProposalItemKey).Distinct().Count());
                }
                return;
            }
            var selected = Assert.Single(published,t=>t.IsExecutable);
            var specification = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(selected.PlanningSpecificationJson!,JsonSerializerOptions.Web)!;
            Assert.Equal(approved.Register.PlannedEdits,EvidenceWriteScope.Read(specification.Constraints)!.Targets);
        }
    }
}

internal sealed partial class FreshTeamSprintPlatform
{
    internal async Task<string> RevisionReceiptsAsync(Guid planId)
    {
        var items = await Db.CoreWorkTasks.AsNoTracking().Where(t => t.BoardId == Board).OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.ParentWorkTaskId, t.Revision, t.PlanningRevision, t.AssignmentRevision,
                t.Status, t.SprintId, t.ProposalCoordinationSessionId, t.ProposalItemKey, t.ProposalArtifactDigest,
                t.CreationIdempotencyKey, t.PlanningSpecificationJson }).ToArrayAsync();
        var assignments = await Db.WorkItemStageAssignments.AsNoTracking().Where(s => s.BoardId == Board)
            .OrderBy(s => s.Id).Select(s => new { s.Id, s.WorkItemId, s.StageKey, s.PrincipalKind,
                s.OrganizationUserId, s.AgentInstallationId, s.PlatformAction, s.RequirementsJson }).ToArrayAsync();
        var findings = await Db.Set<WorkDeliveryFinding>().AsNoTracking().Where(f => f.PlanId == planId)
            .OrderBy(f => f.Id).Select(f => new { f.Id, f.ExecutionId, f.CandidateDigest, f.FindingDigest,
                f.Status, f.RemediationTaskIdsJson, f.ResolutionEvidence, f.ResolvedByOrganizationUserId }).ToArrayAsync();
        var sprints = await Db.WorkSprints.AsNoTracking().Where(s => s.BoardId == Board).OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Sequence, s.Status }).ToArrayAsync();
        return JsonSerializer.Serialize(new { items, assignments, findings, sprints }, JsonSerializerOptions.Web);
    }

    internal async Task<WorkOutcomePage> ReadOutcomesAsync()
    {
        var runtime = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(
            PlatformCapabilities.WorkstreamOutcomesRead,
            (request, _) => InvokeAsync(Gabriel, PlatformCapabilities.WorkstreamOutcomesRead, request));
        return await runtime.CreateContext().Platform.ReadAllWorkOutcomesAsync(Project);
    }

    internal async Task EnableRevisionDocumentsAsync(AgentTestRuntime runtime,AgentCoordinationParticipant? actor = null)
    {
        actor ??= Victor;
        Grant(actor.AgentInstallationId,CSweet.Contracts.Core.ArtifactActions.Create,GrantScopeKind.Organization,Organization);
        await Db.SaveChangesAsync();
        foreach (var action in new[] { PlatformCapabilities.ArtifactCreate,PlatformCapabilities.ArtifactSubmit,PlatformCapabilities.ArtifactRevise })
            runtime.RegisterCapability<JsonElement,JsonElement>(action,(input,_) =>
            {
                if (action == PlatformCapabilities.ArtifactCreate && input.TryGetProperty("originWorkItemId",out var id) &&
                    id.ValueKind == JsonValueKind.String) DocumentCreates[id.GetGuid()] = input.Clone();
                if (action == PlatformCapabilities.ArtifactRevise)
                    DocumentRevisions[input.GetProperty("artifactId").GetGuid()] = input.Clone();
                return InvokeAsync(actor,action,input);
            });
    }
}
