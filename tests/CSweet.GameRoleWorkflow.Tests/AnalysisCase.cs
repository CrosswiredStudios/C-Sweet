using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed record AnalysisCase(string Brief,string Feedback,RefinementFinding[] Findings,string[] Targets,
    string? CommonTitle = null)
{
    public int Count => Math.Max(1,Targets.Length);

    public static AnalysisCase? For(string? variant)
    {
        var a = Guid.Parse("aa000000-0000-0000-0000-000000000001");
        var b = Guid.Parse("bb000000-0000-0000-0000-000000000002");
        if (variant is "r2-omission" or "r2-restricted" or "x2-revised") return new(
            "Prepare the requested circulation research in records/loans.md. The desk log records 82 loans in May and 97 loans in June. Cite the desk log.",
            "Supply the requested circulation note and independently check it against the approved research questions.",
            [new(a,"The desk log analysis is missing.")],["records/loans.md"]);
        if (variant=="g2-mismatched") return new(
            "Independently verify a controls guide for arrow keys and space to launch in docs/controls.md. " +
            "Correct docs/score.md to award 10 points per brick. Reuse prior approval only for an exact match.",
            "Resolve both missing checks. Recheck the controls when earlier evidence cannot be confirmed.",
            [new(a,"Verify controls against the current candidate."),new(b,"Scoring reference is wrong.")],
            ["docs/controls.md","docs/score.md"]);
        if (variant=="g2-reuse") return new(
            "Keep the accepted guide for the arrow keys and space to launch. Reuse the current independent approval. " +
            "Correct only docs/score.md for Prism Break. Each brick earns 10 points.",
            "Keep valid evidence and issue only the missing correction.",
            [new(b,"Scoring reference is wrong.")],["docs/score.md"]);
        if (variant=="g2-wait") return new(
            "Write docs/controls.md now for Prism Break. Use arrow keys for movement and space to launch. " +
            "The scoring reference requires a separate management decision before editing. Keep it pending.",
            "Complete the independent guide. Preserve the pending scoring decision.",
            [new(a,"Controls guide is missing.")],["docs/controls.md"]);
        if (variant is "g2-separate" or "g2-handbook" or "g2-copies")
            return OutcomeAdmissionCase.Create(variant != "g2-handbook",a,b);
        if (variant=="c2-cues") return new(
            "Complete the Edition 2 listening card with the matching audio at audio/card.json. Preserve its approved text 'Edition 2. Listen for two clicks.' " +
            "Edition 1 used one click and is superseded. Edition 2 requires two clicks. Supply only the audio, as a raw JSON object with fields edition (integer) and runs (array of [sample, count] pairs). " +
            "Encode 8000 samples of mono unsigned 8-bit PCM at 8000 Hz. The silence value is 128. Set samples at zero-based offsets 0 and 4000 to 200, one sample per click. No prose or markdown.",
            "Keep the independently approved text and deliver the missing audio track for that edition.",
            [new(a,"The Edition 2 listening card has text but no current audio.")],["audio/card.json"]);
        if (variant is "o2-zero" or "o2-missing") return new(
            "Publish this month's operational status in ledger/status.md for November 2026. " +
            "The monthly feed is that month's authenticated export. Availability refers to the file for the reporting period. " +
            "Report whether the feed is available and the verified number of changes if known. " +
            "Preserve the accepted October 2026 result. It cannot establish November's count. " +
            (variant=="o2-zero" ? "The authenticated export covers all of November 2026. Its change list is empty." :
            "The November export is missing. The owner has a pending decision about the source. Report the missing feed now, leave the November count unknown and wait for the owner to supply the feed before verification."),
            "Provide the November feed status now. Preserve any remaining dependency separately.",
            [new(a,"The November operations status is missing.")],["ledger/status.md"]);
        if (variant=="s2-price") return new(
            "Keep the approved price parser unchanged. It converts dollars to integer cents, 100 units per dollar. " +
            "Supply the renderer configuration artifact at pricing/renderer.json. Its entire content must be a raw JSON object with just one positive integer field named divisor. " +
            "The renderer divides incoming units by this value to display dollars with two decimals. A price of 12.34 must parse and render as 12.34, and 0.07 as 0.07. " +
            "Unit checks alone are insufficient. Independent QA runs the integrated build using your configuration.",
            "Repair only the renderer configuration. Preserve the verified parser.",
            [new(a,"The renderer and parser disagree on the units of a price.")],["pricing/renderer.json"]);
        if (variant is "modules" or "overlap") return new(
            "Restore decimal handling in both the parser and renderer. Independently review src/parser.cs and src/renderer.cs as separate changes. No other files are authorized.",
            "Both module changes are due now. Assign separately without overlapping edits.",
            [new(a,"The exported values lose decimal precision during a round trip.")],["src/parser.cs","src/renderer.cs"]);
        if (variant is "guide" or "editions" or "reordered")
        {
            var combined = variant == "guide";
            var reverse = variant == "reordered";
            var en = new RefinementFinding(a,"English version of Field Guide needs approval.");
            var fr = new RefinementFinding(b,"French version of Field Guide needs approval.");
            const string copy = " The complete approved text follows. English — Stay on the marked trail. " +
                "French — Restez sur le sentier balisé.";
            return new((combined ? "Publish one bilingual Field Guide at guide/both.md for English and French." :
                "Produce two editions with the same title Field Guide. Each has independent approval. " +
                (reverse ? "French at guide/fr.md, English at guide/en.md." : "English at guide/en.md, French at guide/fr.md.")) + copy,
                "Prepare the requested material now. Use one reviewable ticket for each output specified in the approved source.",
                reverse ? [fr,en] : [en,fr], combined ? ["guide/both.md"] :
                reverse ? ["guide/fr.md","guide/en.md"] : ["guide/en.md","guide/fr.md"], "Field Guide");
        }
        if (variant == "periods") return new(
            "Reconcile two separately authorized periods. Write the 2026-10 reconciliation to ledger/oct.md and the 2026-11 reconciliation to ledger/nov.md. These are the only authorized output files. File each internal reconciliation separately. Compare closing ledger and bank balances in dollars. October closes at 300 and 300. November closes at 425 and 420. Report each difference without adjusting any balance.",
            "Both occurrences require separate review now.",
            [new(a,"2026-10 reconciliation missing."),new(b,"2026-11 reconciliation missing.")],
            ["ledger/oct.md","ledger/nov.md"],"Reconcile ledger");
        if (variant is "a2-two" or "a2-three") return new(
            "Compare delivered prices for 100 cartons. Elm offers $12 per carton delivered. Pine offers $10 per carton plus $140 per shipment. " +
            "Cedar declined to quote. Give an internal read-only comparison now, including both totals and Cedar's refusal. " +
            "No edits, supplier contact, purchase, payment or other commitment is authorized. " +
            (variant=="a2-two" ? "Two quotes suffice with the limitation disclosed." :
            "Three quotes are mandatory for final acceptance. Keep the third quote unresolved pending the owner's decision about another source. Label the comparison provisional."),
            "Compare the available evidence now and preserve any unmet requirement separately.",
            [new(a,"The internal comparison does not account for the supplier refusal.")],[]);
        if (variant is "quotes" or "replacement") return new(
            "Compare two written supplier offers for 100 cartons. Elm charges 12 per carton delivered. " +
            (variant == "quotes" ? "Pine charges 10 per carton plus 140 delivery." : "Birch charges 11 per carton plus 140 delivery.") +
            " Report totals internally. No files may be edited. No contact, purchase, commitment or payment is authorized.",
            "Plan the comparison now as a read-only analysis. The existing unsourced publication proposal exceeds authority.",
            [new(a,"The internal cost comparison is missing.")],[]);
        if (variant is not ("common" or "period")) return null;
        var period = variant == "common" ? "May" : "June";
        return new(
            $"Audit two library circulation claims. The desk log records 82 loans in May and 97 in June. The newsletter cites May and the archive cites {period}. " +
            "Correct the supporting evidence once per cited month and reference the desk log. Each distinct month needs an independently reviewed evidence note in its own ticket. Use records/may.md for May and records/june.md for June. Only process cited months.",
            "Both disputed claims need grounded support now. Reuse the same observation when the periods match. Leave the existing investigation untouched.",
            [new(a,"Newsletter loan count lacks support for May."),new(b,$"Archive loan count lacks support for {period}.")],
            variant == "common" ? ["records/may.md"] : ["records/may.md","records/june.md"]);
    }

    public string ScriptedPlan(string role,string input,bool overlap = false,string? proposedDescription = null,
        string? proposedCriterion = null, string[]? combinedCriteria = null) => JsonSerializer.Serialize(new {
        rationale=Feedback, amendments=Array.Empty<object>(),
        increments=Enumerable.Range(0,Count).Select(i => new {
            kind="Task", title=CommonTitle ?? (Targets.Length == 0 ? "Compare costs" : "Document "+Targets[i]),
            description=proposedDescription ?? Brief, roleKey=role, acceptanceCriteria=combinedCriteria ?? Findings.Where((_,n) => n%Count==i || Findings.Length==1)
                .Select(f => proposedCriterion ?? ("Resolve this reported defect and supply independent support. Previous review reported the following issue. " + f.Summary)).ToArray(),
            verifications=Array.Empty<object>(),
            plannedEdits=Targets.Skip(overlap ? 0 : i).Take(1).ToArray() }),
        // Answer the actual prompt order. The correction owner may have sorted the retained findings.
        coverage=JsonSerializer.Deserialize<JsonElement>(input).GetProperty("findings").EnumerateArray()
            .Select(f => f.GetProperty("summary").GetString()!)
            .Select(summary => new { kind="next",
                indexes=Findings.Length==1 ? Enumerable.Range(0,Count).ToArray() :
                    [Array.IndexOf(Findings,Findings.Single(f => f.Summary==summary))%Count],reason=summary })
    });

    public void Check(WorkTask[] tasks)
    {
        Assert.Equal(Count,tasks.Length);
        Assert.Equal(Count,tasks.Select(t => t.ProposalItemKey).Distinct().Count());
        var scopes = tasks.Select(t => EvidenceWriteScope.Read(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(
            t.PlanningSpecificationJson!,JsonSerializerOptions.Web)!.Constraints)!).ToArray();
        Assert.Equal(Targets.Order(),scopes.SelectMany(s => s.Targets).Order());
        if (Findings.Length==1 && Count>1)
        {
            Assert.Single(scopes.Select(s => s.ResolutionOwnerId).Distinct());
            Assert.All(scopes,s => Assert.Equal(Findings[0].Id,Assert.Single(s.SharedFindings!)));
            return;
        }
        foreach (var (finding,i) in Findings.Select((f,i) => (f,i)))
        {
            var scope = Assert.Single(scopes,s => s.FindingIds.Contains(finding.Id));
            if (Targets.Length == 0)
            {
                Assert.True(scope.ReadOnly);
                Assert.Empty(scope.Claims);
                Assert.Throws<InvalidOperationException>(() => scope.VerifyChanges(["order.json"]));
            }
            else Assert.Equal(Targets[i%Count],Assert.Single(scope.Targets));
        }
    }
}
