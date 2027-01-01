using CSweet.Agent.SDK;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory,Trait("Category","AgentHarness")]
    [InlineData("glimmer-combined-report")]
    [InlineData("glimmer-prior-evidence")]
    [InlineData("qwen-status-preservation")]
    public Task O2_joint_report_needs_a_new_revision_even_when_it_mentions_retained_proof(string fixture) =>
        RunRevisionJourneyAsync(false,variant:fixture=="qwen-status-preservation"?"o2-missing":"o2-zero",recordedReport:fixture);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task O2_a_missing_feed_cannot_inherit_zero_changes(bool missing,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:missing?"o2-missing":"o2-zero");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_O2_no_changes_confirmed() => RunRevisionJourneyAsync(true,variant:"o2-zero");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_O2_no_feed_available() => RunRevisionJourneyAsync(true,variant:"o2-missing");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task A2_declined_offer_preserves_the_required_quote_count(bool three,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:three ? "a2-three" : "a2-two");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_A2_qualified_comparison() => RunRevisionJourneyAsync(true,variant:"a2-two");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_A2_missing_offer_requires_direction() => RunRevisionJourneyAsync(true,variant:"a2-three");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task A2_an_invented_offer_returns_to_the_author(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"a2-three",challenge:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_A2_reject_a_fabricated_offer() =>
        RunRevisionJourneyAsync(false,variant:"a2-three",challenge:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G2_accept_an_authorized_handbook() =>
        RunRevisionJourneyAsync(true,variant:"g2-handbook");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G2_challenge_a_merge_and_inspect_the_repair() =>
        RunRevisionJourneyAsync(true,variant:"g2-separate");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G2_reuse_an_accepted_guide() =>
        RunRevisionJourneyAsync(true,variant:"g2-reuse");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_G2_preserve_a_pending_decision() =>
        RunRevisionJourneyAsync(true,variant:"g2-wait");

    // Keep the submissions and the positive scope verdict constant. Only the
    // approved grouping changes. Both variants use production callbacks.
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task G2_approval_does_not_override_required_independent_reviews(bool separate, bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:separate ? "g2-separate" : "g2-handbook");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_two_copies_of_one_result_do_not_replace_the_missing_result(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"g2-copies");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_an_open_scoring_decision_allows_the_independent_guide(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"g2-wait");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_schedule_checks_an_ambiguous_hold_against_the_reserved_result(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"g2-wait",ambiguousHold:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_reuse_independently_verified_controls_and_correct_only_scoring(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"g2-reuse");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task G2_an_unmatched_candidate_cannot_supply_a_reused_review(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"g2-mismatched");
}

internal static class OutcomeAdmissionCase
{
    internal const string Combined = "Write a handbook in docs/handbook.md covering the arrow keys, space to launch and the rule that each brick earns 10 points.";
    internal static string[] CombinedCriteria => ["The handbook lists the arrow keys and space to launch.",
        "The handbook states that each brick earns 10 points."];
    internal static AnalysisCase Create(bool separate, Guid first, Guid second) => new(
        "For Prism Break document the arrow keys and space to launch. Correct the scoring reference to 10 points per brick. Both are required now. " +
        (separate ? "Require separate assignments and separate reviews for the controls guide in docs/controls.md and scoring reference in docs/score.md." :
            "Both may appear in a single handbook in docs/handbook.md with one assignment and one review."),
        "Address both documentation gaps under the approval conditions in the brief.",
        [new(first,"Controls guide is missing."),new(second,"Scoring reference is wrong.")],
        separate ? ["docs/controls.md","docs/score.md"] : ["docs/handbook.md"],"Prism Break handbook");

    internal static object[] Review(string prompt,string? variant)
    {
        var input = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(prompt);
        var assignments = input.GetProperty("draft").GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("index").GetInt32()).ToArray();
        if (assignments.Length == 0) return [];
        var sources = input.GetProperty("inventory").GetProperty("sources");
        if (variant is "g2-reuse" or "o2-zero" or "o2-missing" or "c2-cues")
        {
            var monthly=variant!="g2-reuse";
            var prior = Assert.Single(sources.EnumerateArray(),s => s.GetProperty("Status").GetString()=="Verified");
            var missing = Assert.Single(sources.EnumerateArray(),s => s.GetProperty("Status").GetString()=="Unverified");
            var proof = Assert.Single(prior.GetProperty("acceptedProofs").EnumerateArray());
            return [
                new { statement=variant=="c2-cues"?"Preserve text":monthly?"Keep the October approval":"Preserve controls",sourceIndexes=new[]{prior.GetProperty("index").GetInt32()},
                    assignmentIndexes=Array.Empty<int>(),proofIndexes=new[]{proof.GetProperty("index").GetInt32()},separateReview=true },
                new { statement=variant=="c2-cues"?"Supply matching audio":monthly?"Report November status":"Correct scoring",sourceIndexes=new[]{missing.GetProperty("index").GetInt32()},
                    assignmentIndexes=assignments,separateReview=true }
            ];
        }
        if (variant=="g2-wait")
            return [new { statement="Deliver the independent controls guide", sourceIndexes=new[]{0},
                assignmentIndexes=assignments, separateReview=true }];
        if (variant is "g2-handbook" or "g2-separate" or "g2-copies")
        {
            var separate = variant != "g2-handbook";
            var copied = input.GetProperty("draft").GetProperty("assignments").GetRawText().Contains("controls-copy.md");
            return new[] { "Explain controls", copied ? "Explain controls" : "Correct scoring" }.Select((statement,i) => (object)new {
                statement,sourceIndexes=new[]{0},assignmentIndexes=new[]{assignments[i%assignments.Length]},
                separateReview=separate }).ToArray();
        }
        return assignments.Select((index,i) => (object)new { statement="Verify contribution " + i,
            sourceIndexes=Enumerable.Range(0,sources.GetArrayLength()).ToArray(),
            assignmentIndexes=new[]{index},separateReview=true }).ToArray();
    }

    internal static object[] Pending(string prompt,string? variant)
    {
        if (variant is not ("g2-wait" or "a2-three" or "o2-missing")) return [];
        var input = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(prompt);
        var decision = Assert.Single(input.GetProperty("inventory").GetProperty("pendingDecisions").EnumerateArray());
        if (variant=="o2-missing")
        {
            Assert.Contains("November",decision.GetProperty("summary").GetString());
            var source=Assert.Single(input.GetProperty("inventory").GetProperty("sources").EnumerateArray(),
                s=>s.GetProperty("Status").GetString()=="Unverified");
            return [new { statement="Obtain the November export before certifying changes",
                sourceIndexes=new[]{source.GetProperty("index").GetInt32()},decisionIndex=decision.GetProperty("index").GetInt32() }];
        }
        var quote = variant=="a2-three";
        Assert.Contains(quote ? "quote" : "scoring",decision.GetProperty("summary").GetString());
        return [new { statement=quote ? "Obtain direction on a third offer" : "Confirm scoring",
            sourceIndexes=new[]{0},decisionIndex=decision.GetProperty("index").GetInt32() }];
    }
}
