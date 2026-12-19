using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class NeonBreakerLiveFactAttribute : FactAttribute
{
    public NeonBreakerLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_NEON_BREAKER_MODE") != "live") Skip = "Select the live Neon Breaker checkpoint.";
    }
}

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category","AgentHarness")]
    public Task Neon_Breaker_ticket_lookup_and_estimation_reach_Adrians_scaffold_lease() => NeonBreakerAsync(false);

    [NeonBreakerLiveFact, Trait("Category","LiveModel")]
    public Task Neon_Breaker_live_Qwen_ticket_lookup_and_estimation_reach_Adrians_scaffold_lease() => NeonBreakerAsync(true);

    // Live run 2026-12-09: Gabriel's roadmap ownership review expanded every cited evidence entry into each
    // commitment and the resulting record exceeded the 128,000-character operating-state limit. The planning
    // task exhausted its retries and Sprint 2 was never planned. Operating state now pins a review document.
    [Fact, Trait("Category","AgentHarness")]
    public Task Neon_Breaker_oversized_ownership_review_is_saved_and_reused_after_restart() => NeonBreakerAsync(false, oversized: true);

    [NeonBreakerLiveFact, Trait("Category","LiveModel")]
    public Task Synthetic_counter_live_Qwen_ticket_lookup_and_estimation_reach_the_first_lease() => NeonBreakerAsync(true, synthetic: true);

    private static string SyntheticCounterFixture()
    {
        const string setup = "Opening the counter page displays Count 0 and one Add button.";
        const string input = "Clicking Add once displays Count 1 on the page.";
        var titles = new[] {"Serve the initial counter page", "Increment the visible count on click"};
        var descriptions = new[] {
            "Outcome: Commit the minimal Vite TypeScript counter page, package manifest, and lockfile. Context: This new browser fixture starts empty. Pseudocode: render Count 0 and an Add button. Assumptions: Node and Chromium are installed. Verification: npm ci, build, and serve from a clean checkout. Open the page in Chromium and assert Count 0 and a visible Add button. Button interaction belongs to the next ticket.",
            "Outcome: Increment the rendered count once for each Add click. Context: Use the page and button from the scaffold. Pseudocode: initialize count to zero, increment on click, update the count text. Assumptions: The scaffold is merged. Verification: Open the page in Chromium, click Add once and assert Count 1. Reload and verify Count 0."
        };
        return JsonSerializer.Serialize(new { story = new {Title="A browser counter", Description="Ship a small browser page with a visible counter and an Add button.", AcceptanceCriteria=new[] {setup,input}},
            tickets = titles.Select((title,i)=>new {Title=title, Description=descriptions[i], WorkItemTypeKey="video-game.task.v1", ProposalKey=$"counter-{i}",
                AcceptanceCriteria=new[]{i==0?setup:input}, BrowserVerification="page", InteractionCriteria=i==0?Array.Empty<int>():new[]{0},
                DependencyProposalKeys=i==0?Array.Empty<string>():new[]{"counter-0"}}) });
    }

    private const int OversizedCommitments = 90;
    private static string OversizedStatement(int index) =>
        $"Obligation {index:D2}: the shipped build keeps behaviour {index:D2} of the approved arcade loop intact across " +
        "restarts, resizes and input changes, with the same visual feedback the approved design describes for this case, " +
        "verified in Chromium from a clean checkout and recorded as evidence on the ticket that delivers it.";

    private static async Task NeonBreakerAsync(bool live, bool synthetic = false, bool oversized = false)
    {
        int ownershipJudgments = 0;
        using var doc = JsonDocument.Parse(synthetic ? SyntheticCounterFixture() :
            await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_NEON_BREAKER_FIXTURE") ??
                Path.Combine(AppContext.BaseDirectory,"Fixtures","scaffold-planning-recovery.json")));
        var story = doc.RootElement.GetProperty("story");
        var tickets = doc.RootElement.GetProperty("tickets").EnumerateArray().ToArray();
        var criteria = story.GetProperty("AcceptanceCriteria").Deserialize<string[]>()!;
        var model = new FirstSprintModel(true) { Outcome = criteria[^1], Pitch = (synthetic ? "" : "Neon Breaker. ") + story.GetProperty("Description").GetString(),
            EpicTitle = synthetic ? null : doc.RootElement.GetProperty("epic").GetProperty("Title").GetString(),
            EpicOutcome = synthetic ? null : doc.RootElement.GetProperty("epic").GetProperty("Description").GetString(),
            Stack = new(synthetic ? "DOM" : "Canvas 2D", "TypeScript", ["Vite","Vitest","Playwright"], "The setup must run in Chromium.", "Restore the committed lockfile with npm ci and serve the built page.", "package-lock.json") };
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        await platform.SeedReviewedWebPipelineAsync();
        var team = new PlanningTeam(platform, model);
        async Task<CheckpointModelEndpoint?> Endpoint(AgentCoordinationParticipant actor) => live
            ? await CheckpointModelEndpoint.OpenAsync(platform.Db,actor,platform.Organization,team.ProviderId,"CSWEET_NEON_BREAKER") : null;
        var producer = await Endpoint(platform.Gabriel);
        var engineer = await Endpoint(platform.Engineer);
        static object Reply(object value) => new {text = JsonSerializer.Serialize(value,JsonSerializerOptions.Web)};
        team.SetModel(platform.Victor,"retained-technical-briefs",(request,_) => {
            var messages = request.GetProperty("messages").EnumerateArray().ToArray();
            var phase = messages.LastOrDefault(m => string.Equals(m.GetProperty("role").GetString(),"system",StringComparison.OrdinalIgnoreCase));
            var prompt = phase.ValueKind == JsonValueKind.Object ? phase.GetProperty("text").GetString()! : "";
            object value;
            if (prompt.StartsWith("Split ONLY this approaching Epic")) value = new { runnableCriterionIndexes = new[] { 0 }, stories = new[] { new { title = story.GetProperty("Title"), outcome = model.Pitch,
                acceptanceCriteria = criteria, epicCriterionIndexes = new[] {0}, prerequisiteIndexes = Array.Empty<int>(), deliversRunnableBuild = true } } };
            else if (prompt.StartsWith("Plan the requested Story")) value = new {setupTaskIndex = 0, tasks = tickets.Select(t => {
                var ac = t.GetProperty("AcceptanceCriteria").Deserialize<string[]>()!;
                var ordered = ac.Where(criteria.Contains).Concat(ac.Where(c => !criteria.Contains(c))).ToArray();
                var interactive = t.TryGetProperty("InteractionCriteria", out var ic) && ic.ValueKind == JsonValueKind.Array
                    ? t.GetProperty("InteractionCriteria").Deserialize<int[]>()!.Select(i => Array.IndexOf(ordered, ac[i])).ToArray() : [];
                return new {title=t.GetProperty("Title"),description=t.GetProperty("Title"), workItemTypeKey=t.GetProperty("WorkItemTypeKey"),
                    accountableRoleKey="game-engineer", requiredSpecializationKeys=t.TryGetProperty("RequiredSpecializationKeys",out var required)?required.Deserialize<string[]>()!:[],
                    preferredSpecializationKeys=t.TryGetProperty("PreferredSpecializationKeys",out var preferred)?preferred.Deserialize<string[]>()!:[],
                    storyCriterionIndexes=ac.Where(criteria.Contains).Select(c=>Array.IndexOf(criteria,c)), additionalCriteria=ac.Where(c=>!criteria.Contains(c)),
                    browserVerification=t.GetProperty("BrowserVerification"),interactionCriteria=interactive,
                    earlierTaskIndexes=t.GetProperty("DependencyProposalKeys").EnumerateArray().Select(k=>Array.FindIndex(tickets,v=>v.GetProperty("ProposalKey").GetString()==k.GetString())),
                    priorTaskIndexes=Array.Empty<int>() }; }) };
            else if (prompt.StartsWith("Wire the reviewed outcomes")) value = new { routes = Array.Empty<object>(), checkOwners = Array.Empty<int>() };
            else if (prompt.StartsWith("Review the provisional task graph")) value = new {groups=tickets.Select(_=>Array.Empty<object>())};
            else if (prompt.StartsWith("Return ONLY") && prompt.Contains("Tasks on this page: ")) {
                var page=JsonDocument.Parse(prompt.Split("Tasks on this page: ")[^1]).RootElement;
                value=new {items=page.EnumerateArray().Select(t=>new {proposalKey=t.GetProperty("proposalKey"),description=tickets.Single(x=>x.GetProperty("Title").GetString()==t.GetProperty("title").GetString()).GetProperty("Description")})};
            } else value=model.Answer(platform.Victor,request);
            return Task.FromResult(Reply(value));
        });
        int hydrated=0, initial=0, notes=0;
        team.SetModel(platform.Gabriel,producer?.Model??"producer",async (request,ct)=>{
            var messages=request.GetProperty("messages");
            var data=JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement;
            if (oversized && data.TryGetProperty("existingObligations",out JsonElement existing)) {
                // Victor's outline is unchanged. Gabriel's review found many more obligations in the approved sources
                // than Victor proposed, and every commitment cites every supplied evidence entry, as the live review did.
                // A later pass keeps each retained obligation by its supplied reference.
                ownershipJudgments++;
                var evidence=Enumerable.Range(0,data.GetProperty("evidence").GetArrayLength()).ToArray();
                var retained=existing.EnumerateArray().ToDictionary(e=>e.GetProperty("Statement").GetString()!,e=>(int?)e.GetProperty("index").GetInt32());
                var accounted=data.GetProperty("proposed").EnumerateArray().Select(p=>(object)new {
                    statement=p.GetProperty("Statement").GetString(),sources=new[]{0},evidenceIndexes=evidence,
                    proposedIndexes=new[]{p.GetProperty("index").GetInt32()},existingObligationIndex=retained.GetValueOrDefault(p.GetProperty("Statement").GetString()!)});
                var found=Enumerable.Range(0,OversizedCommitments).Select(i=>(object)new {
                    statement=OversizedStatement(i),sources=new[]{0},evidenceIndexes=evidence,
                    proposedIndexes=Array.Empty<int>(),existingObligationIndex=retained.GetValueOrDefault(OversizedStatement(i))});
                return Reply(new {commitments=accounted.Concat(found),gaps=Array.Empty<object>()});
            }
            if (data.TryGetProperty("provisional",out var provisional) && provisional.ValueKind==JsonValueKind.Array) {
                var facts=data.GetProperty("evidence").EnumerateArray().ToArray();
                if (data.GetProperty("ticketComparisonsAvailable").GetBoolean()) {
                    // Historical failure shape: an otherwise valid judgment cites a compact board entry.
                    var cited=Array.FindIndex(facts,f=>f.TryGetProperty("BoardEntry",out _));
                    Assert.True(cited>=0);
                    return Reply(new {disposition="wait",nextGoal="Review current Story boundaries against the published Epic.",draftAhead=false,keepDraft=true,
                        revisitWhen="After reading the Epic.",feelSummary="Awaiting full evidence.",actions=new[]{new {kind="clarify-scope",rationale="Which Epic requirement applies to this setup increment?",evidenceIndexes=new[]{cited}}}});
                }
                Assert.Contains(facts,f=>f.TryGetProperty("Ticket",out _));
                hydrated++;
                if(producer!=null)return new {text=await producer.GenerateTextAsync(request,ct,TimeSpan.FromMinutes(10))};
            }
            if (messages[0].GetProperty("text").GetString()!.Contains("preventsScheduling") && producer!=null)
                return new {text=await producer.GenerateTextAsync(request,ct,TimeSpan.FromMinutes(10))};
            return Reply(model.Answer(platform.Gabriel,request));
        });
        team.SetModel(platform.Engineer,engineer?.Model??"engineer",async(request,ct)=>{
            bool risks=request.GetProperty("messages")[0].GetProperty("text").GetString()!.StartsWith("Review technical prerequisites");
            if(risks) notes++; else initial++;
            if(engineer!=null)return new {text=await engineer.GenerateTextAsync(request,ct,TimeSpan.FromMinutes(10))};
            if(risks)return Reply(new {assumptions=new[]{"Rechecked prerequisites."},blockers=Array.Empty<string>()});
            return Reply(new {estimates=tickets.Select(_=>new {points=3,confidence="medium",rationale="Scoped code and verification."}),assumptions=Array.Empty<string>(),blockers=Array.Empty<string>()});
        });
        await team.StartHostsAsync();
        Guid? reviewSession = oversized ? await team.RestartWithUndeliveredReviewAsync() : null;
        await team.PlanAsync(reachedWait: () => initial > 0);
        if (reviewSession is Guid session) await team.VerifyOneReviewReplyAsync(session);
        // The retained run requested the same seven estimates three times. Interleave each
        // revision after the owner's return and before the Producer accepts that return.
        int revisions = synthetic ? 1 : 2;
        for (int revision = 1; revision <= revisions; revision++)
        {
            Assert.DoesNotContain(await platform.Db.WorkSprints.ToListAsync(), s => s.Status.ToString()=="Active");
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            foreach (var ticket in await platform.Db.CoreWorkTasks.Where(t=>t.BoardId==platform.Board && t.IsExecutable).ToListAsync())
            { ticket.PlanningRevision++; ticket.Revision++; }
            await platform.Db.SaveChangesAsync();
            await team.StartHostsAsync();
            if (revision < revisions)
                await team.PlanAsync(reachedWait: () => notes >= revision);
        }
        await team.PlanAsync();
        Assert.True(hydrated>0);
        var sprint=Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        Assert.Equal("Active",sprint.Status.ToString());
        var published=await platform.Db.CoreWorkTasks.Where(t=>t.IsExecutable && t.SprintId==sprint.Id).ToListAsync();
        Assert.Contains(published,t=>t.Title==tickets[0].GetProperty("Title").GetString());
        Assert.Equal(tickets.Length,await platform.Db.CoreWorkTasks.CountAsync(t=>t.BoardId==platform.Board && t.IsExecutable));
        var lease=await platform.ClaimAsync(platform.Engineer);
        Assert.NotNull(lease);
        var assignment=lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(Assert.Single(published,t=>t.Title==tickets[0].GetProperty("Title").GetString()).Id,assignment.ItemId);
        Assert.Equal("specialist-execution",assignment.StageKey);
        Assert.Equal(1,initial);

        Assert.Equal(revisions,notes);
        if (!oversized) return;
        // The first judgment creates the obligations and the second confirms them against the registry, as in the
        // normal journey. Every later wake and host restart reused the saved review.
        Assert.Equal(2,ownershipJudgments);
        var writes=team.CallsOf(platform.Gabriel).Where(c=>c.Capability==PlatformCapabilities.AgentOperatingStateWrite && c.Succeeded)
            .Select(c=>c.Arguments).ToArray();
        Assert.All(writes,w=>Assert.True(w.GetProperty("payload").GetRawText().Length<=AgentOperatingStateValidation.MaximumPayloadCharacters));
        var pins = writes.Where(w => w.GetProperty("schemaId").GetString() == "game.review-document.v1")
            .Select(w => w.GetProperty("payload").GetProperty("document")
                .Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!).Distinct().ToArray();
        var reviews = new List<string>();
        foreach (var pin in pins)
        {
            var document = await platform.Db.CoreArtifacts.SingleAsync(a => a.Id == pin.DocumentId);
            if (document.DocumentType != "video-game.roadmap-ownership.v1") continue;
            var revision = await platform.Db.ArtifactRevisions.SingleAsync(r =>
                r.ArtifactId == pin.DocumentId && r.Id == pin.RevisionId);
            Assert.Equal(pin.ContentSha256, revision.ContentSha256);
            reviews.Add(revision.Content);
        }
        Assert.Contains(reviews, content => content.Length > AgentOperatingStateValidation.MaximumPayloadCharacters
            && content.Contains(OversizedStatement(OversizedCommitments - 1), StringComparison.Ordinal));
    }

    internal sealed partial class PlanningTeam
    {
        private (PersonalTodoAvailableEvent Wake, Guid Id) LastPlanningDelivery;

        public async Task<Guid> RestartWithUndeliveredReviewAsync()
        {
            AgentCoordinationSession? pending = null;
            await PlanAsync(reachedWait: () => pending is not null, deliverSession: session =>
            {
                if (session.Target != platform.Victor ||
                    session.Turns[0].Artifact?.Payload.TryGetProperty("storyReview", out _) != true) return true;
                pending = session;
                return false;
            });
            var sent = Assert.IsType<AgentCoordinationSession>(pending);
            var input = Assert.Single(sent.Turns).Artifact!.Payload;
            var pin = input.GetProperty("storyReview").Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web)!;
            Assert.Contains(input.GetProperty("documentReferences").EnumerateArray(),
                r => r.Deserialize<CollaborationDocumentReference>(JsonSerializerOptions.Web) == pin);
            var revision = await platform.Db.ArtifactRevisions.SingleAsync(r => r.Id == pin.RevisionId && r.ArtifactId == pin.DocumentId);
            Assert.Equal(pin.ContentSha256, FreshTeamSprintPlatform.Digest(revision.Content));
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            var original = LastPlanningDelivery;
            await StartHostsAsync();
            var replay = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, original.Wake, original.Id);
            Assert.True(replay.Succeeded, replay.Error);
            Assert.Equal(sent.Id, Assert.Single(sessions.Values, s => s.Turns[0].Artifact?.Payload.TryGetProperty("storyReview", out _) == true).Id);
            Assert.Single(await platform.Db.ArtifactRevisions.Where(r => r.ArtifactId == pin.DocumentId).ToListAsync());
            Assert.False(await platform.Db.WorkSprints.AnyAsync(s => s.Status == CSweet.Domain.WorkManagement.WorkSprintStatus.Active));
            return sent.Id;
        }

        public async Task VerifyOneReviewReplyAsync(Guid sessionId)
        {
            var (turn, eventId) = deliveries[sessionId];
            var accepted = Assert.Single(replies.Values, reply => reply.SessionId == sessionId);
            await StartHostsAsync();
            var replay = await hosts[platform.Victor.OrganizationUserId].DeliverCoordinationTurnAsync(turn, eventId);
            Assert.True(replay.Succeeded, replay.Error);
            var session = Assert.Single(sessions.Values, s => s.Id == sessionId);
            Assert.Equal("Completed", session.Status);
            Assert.Single(session.Turns, t => t.SpeakerOrganizationUserId == platform.Victor.OrganizationUserId);
            Assert.Equal(accepted.IdempotencyKey, Assert.Single(replies.Values, r => r.SessionId == sessionId).IdempotencyKey);
        }
    }
}
