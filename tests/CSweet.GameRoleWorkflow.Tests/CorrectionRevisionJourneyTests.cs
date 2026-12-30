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

    private sealed record BoardRow(Guid Id, string Title, string Identifier, string Status, string Description, string Kind, bool IsExecutable);
    private async Task RunRevisionJourneyAsync(bool live, bool alternate = false, bool isolate = false)
    {
        var json = JsonSerializerOptions.Web;
        T Load<T>(string name) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(
            Environment.GetEnvironmentVariable("CSWEET_REVIEW_INPUT")!, name + ".json")), json)!;
        var pitch = live ? string.Join("\n\n", Load<JsonElement[]>("sources").Select(s => s.GetProperty("content").GetString())) :
            "Deliver a game with a score. Preserve results in the score display when the game ends. Keep earlier evidence intact.";
        var model = new FirstSprintModel(false) { Pitch = pitch, SplitDelivery = true };
        await using var platform = new FreshTeamSprintPlatform(useSoftwareDeveloper: alternate);
        await platform.OpenAsync(pitch);
        await platform.SeedReviewedWebPipelineAsync();
        var now = DateTimeOffset.UtcNow;
        var old = live ? Load<BoardRow[]>("history") : [
            new(Guid.NewGuid(), "Implement points", "G-1", "Completed", "Earlier points", "Task", true),
            new(Guid.NewGuid(), "Review capture", "G-2", "Ready", "Investigate tests/capture.json", "Task", false)];
        var sprints = Enumerable.Range(1,3).Select(n => new Sprint { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            BoardId = platform.Board, Name = "Production Sprint " + n, Sequence = n, CreatedAt = now, UpdatedAt = now,
            StartedAt = n < 3 ? now.AddDays(-3) : null, CompletedAt = n < 3 ? now.AddDays(-1) : null,
            Status = n < 3 ? WorkSprintStatus.Completed : WorkSprintStatus.Planned }).ToArray();
        platform.Db.WorkSprints.AddRange(sprints);
        var column = (await platform.Db.Set<CSweet.Domain.WorkManagement.WorkBoardColumn>().FirstAsync(c=>c.BoardId==platform.Board)).Id;
        var rows = old.Select((r,i) => new WorkTask { Id = r.Id, OrganizationId = platform.Organization, BoardId = platform.Board,
            BoardColumnId = column, Title = r.Title, Description = r.Description, Identifier = r.Identifier, IdentifierSequence = i+1,
            Status = Enum.Parse<WorkTaskStatus>(r.Status), Kind = Enum.Parse<WorkItemKind>(r.Kind),
            ParentWorkTaskId = !live ? null : i is 7 or 9 ? old[0].Id : i is 8 or >= 10 and <= 16 ? old[7].Id : null,
            PlanningRevision = !live ? 1 : i < 7 ? 2 : r.IsExecutable ? 3 : 1,
            IsExecutable = r.IsExecutable, SprintId = r.IsExecutable ? sprints[i is 8 or 11 ? 0 : 1].Id : null,
            CreatedAt = now, UpdatedAt = now }).ToArray();
        platform.Db.CoreWorkTasks.AddRange(rows);
        (await platform.Db.Set<WorkBoard>().SingleAsync(b=>b.Id == platform.Board)).NextItemSequence = old.Length + 1;
        await platform.Db.SaveChangesAsync();
        var prior = rows.ToDictionary(t => t.Id, t => (t.Status,t.SprintId,t.PlanningRevision,t.AssignmentRevision));
        var findings = live ? Load<RefinementFinding[]>("findings") :
            [new(Guid.NewGuid(), "The score disappears at game over"), new(Guid.NewGuid(), "The capture needs investigation")];
        var feedback = live ? Load<string>("feedback") : "The retained refinement needs reconciliation with its owner: Keep the open investigation intact and restore the score display.";
        var draft = live ? Load<WorkRefinementDraft>("proposal") : new WorkRefinementDraft("Earlier draft", [
            new("Epic","Score","Score",["Record score"],null,[],null), new("Story","Display","Display",["Record score"],0,[],null),
            new("Task","Capture","Write tests/capture.json",["Record score"],1,[],platform.Engineer.Role) ]);
        var team = new PlanningTeam(platform,model,planningCard:JsonSerializer.Deserialize<PersonalTodoItem>("{}")! with {
            Id=Guid.NewGuid(), BoardId=Guid.NewGuid(), OwnerOrganizationUserId=platform.Gabriel.OrganizationUserId, Status="Completed",
            CorrelationId="earlier-planning" },includeQuality:true,restoreTeam:true);
        var input = live ? Load<WorkRefinementRequest>("request") : new WorkRefinementRequest(platform.Project,platform.Board,
            "Restore the score and investigate the capture",new(platform.PitchId,platform.RevisionId,FreshTeamSprintPlatform.Digest(pitch)),
            [new("Epic","video-game.milestone.v1",false,null),new("Story","video-game.feature.v1",false,"Epic"),
             new("Task","video-game.task.v1",true,"Story")],[new(platform.Engineer.Role,"Code","specialist-execution")],[]);
        var baseline = await platform.ReadOutcomesAsync();
        var outcome = Assert.Single(baseline.Outcomes, x => x.Origin == "outcome");
        Assert.Equal(pitch.Trim(), outcome.Statement);
        Assert.Equal(platform.Gabriel.OrganizationUserId, outcome.AccountableOwnerId);
        await team.ResumeReviewAsync(input,draft,findings,feedback,model,live,output.WriteLine);
        var sprint = Assert.Single(await platform.Db.WorkSprints.Where(s => s.Status == WorkSprintStatus.Active).ToArrayAsync());
        Assert.Equal(3,sprint.Sequence);
        var all = await platform.Db.CoreWorkTasks.AsNoTracking().Where(t=>t.BoardId == platform.Board).ToArrayAsync();
        foreach (var (id, unchanged) in prior)
        {
            var t = all.Single(x=>x.Id==id);
            Assert.Equal(unchanged,(t.Status,t.SprintId,t.PlanningRevision,t.AssignmentRevision));
        }
        var task = Assert.Single(all,t => t.IsExecutable && !prior.ContainsKey(t.Id));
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
        Assert.Equal(task.Id,assignment.ItemId);
        Assert.Equal(sprint.Id,assignment.SprintId);
        Assert.Equal(1,lease.Attempt);
        if (isolate) await platform.VerifyIsolatedPickupAsync(sprint.Id, task.Id, lease.WorkId);
        var remaining = await platform.ReadOutcomesAsync();
        Assert.True(remaining.IsComplete);
        Assert.Equal(baseline.Basis, remaining.Basis);
        Assert.Equal("Unverified", Assert.Single(remaining.Outcomes, x => x.Key == outcome.Key).Status);
        Assert.Equal(findings.OrderBy(f => f.Id).Select(f => (f.Id, f.Summary)),
            remaining.Outcomes.Where(x => x.FindingId != null).OrderBy(x => x.FindingId)
                .Select(x => (x.FindingId!.Value, x.Statement)));
        Assert.All(remaining.Outcomes, x => Assert.NotEmpty(x.Reasons));
        output.WriteLine($"P6 outcome retained. {findings.Length} outstanding findings, no new proof from a lease.");
        output.WriteLine($"Sprint {sprint.Sequence} active, {task.Title}, attempt {lease.Attempt}. Preserved {old.Length} records, {findings.Length} findings.");
    }

    internal sealed partial class PlanningTeam
    {
        internal async Task ResumeReviewAsync(WorkRefinementRequest request, WorkRefinementDraft prior, RefinementFinding[] findings,
            string feedback, FirstSprintModel model, bool live, Action<string> log)
        {
            reviewingRelease = true;
            var now = DateTimeOffset.UtcNow;
            var manager = platform.Gabriel.OrganizationUserId;
            var producer = platforms[manager];
            queue.ConnectScheduling(producer);
            var project = platform.Project;
            var board = platform.Board;
            var source = FreshTeamSprintPlatform.Digest(model.Pitch);
            var handoff = new GameProducer.ProducerAcceptedHandoff(project,platform.PitchId,platform.RevisionId,source,
                source,Guid.NewGuid(),platform.PackageId,1,now);
            var pkg = new ArtifactPackageMemberDigest(platform.PitchId,platform.RevisionId,"video-game.vision.v1",source);
            var digest = ArtifactPackageDigestCalculator.Calculate(platform.PackageId,1,[pkg]);
            request = request with { BoardId = board, WorkstreamId = project, Source = new(platform.PitchId,platform.RevisionId,source),
                Package = new(platform.PackageId,1,digest,now,[pkg]) };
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
                new WorkRefinementJudgment(false,feedback.Split("owner: ",2)[1]));
            var blocked = queue.Add(new("Review proposal","Check work","High",null,"retained",
                CorrelationId:$"producer-corrective-planning:{correction.Id:N}:returned:{sessionId:N}")
                { WorkContext = new(project,platform.Team,board,SourceFingerprint:correction.Id.ToString("D")) });
            queue.Track(blocked with { Status = "Blocked", BlockReason=feedback });
            var original = blocked with { Id = Guid.NewGuid(), Status="Blocked",BlockReason=feedback,
                CorrelationId=$"producer-corrective-planning:{correction.Id:N}" };
            queue.Track(original);
            queue.Track(blocked with { Id = Guid.NewGuid(),Status="Completed",CorrelationId=$"producer-estimation:{board:N}:{digest}:3:sprint-v5",
                WorkContext=new(project,platform.Team,board,SourceFingerprint:digest) });
            await platform.EnableRevisionDocumentsAsync(platforms[platform.Victor.OrganizationUserId]);
            platforms[platform.Victor.OrganizationUserId].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond,async (r,ct) => {
                    await CoordinationDocumentSharing.ShareAsync(platform.Db,platform.Organization,platform.Victor.OrganizationUserId,
                        platform.Victor.AgentInstallationId,platform.Gabriel.AgentInstallationId,r.Artifact,ct);
                    await platform.Db.SaveChangesAsync(ct);
                    return Respond(platform.Victor,r);
                });
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
            int calls = 0;
            foreach (var actor in platform.SavedParticipants.Where(p=>platforms.ContainsKey(p.OrganizationUserId)))
                SetModel(actor,live ? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL")! : "fixture",async (r,ct) => {
                    var messages = r.GetProperty("messages").EnumerateArray().Select(m => new {
                        role=m.GetProperty("role").GetString(),content=m.GetProperty("text").GetString()! }).ToList();
                    var first = messages[0].content;
                    log($"{++calls} {actor.Role} {first[..Math.Min(72,first.Length)]}");
                    if (live)
                    {
                        if (r.TryGetProperty("instructions",out var instruction) && instruction.ValueKind==JsonValueKind.String)
                            messages.Insert(0,new { role=(string?)"system",content=instruction.GetString()! });
                        var response = await http.PostAsJsonAsync(Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL")!.TrimEnd('/')+"/chat/completions",
                            new { messages, model=modelNames[actor.OrganizationUserId], response_format=new { type="json_object" },
                                temperature=0.1, max_tokens=8192, chat_template_kwargs=new { enable_thinking=false } },ct);
                        response.EnsureSuccessStatusCode();
                        var value = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                        var text = value.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;
                        if (Environment.GetEnvironmentVariable("CSWEET_REVIEW_TRACE") is { } trace)
                            await File.WriteAllTextAsync(Path.Combine(trace, $"response-{calls}.json"), text,ct);
                        return new { text };
                    }
                    object responseObject = first.Contains("Revise the rejected") ? new {
                        rationale="Keep the investigation separate from the score repair.",
                        amendments = Array.Empty<object>(), next=new { title="Restore score display",description="Keep the final score visible after game over and test the result.",
                            roleKey=platform.Engineer.Role, acceptanceCriteria=new[]{"The final score remains visible at game over."},
                            plannedEdits=new[]{"src/score.ts"}, verifications=Array.Empty<object>() },
                        coverage=new object[]{new { kind="next",reason="Restore score" },new { kind="existing",index=0,reason="Investigation" }} } :
                        first.Contains("Review this proposed additive") ? new { withinApprovedScope=true,reason="Only missing work" } : model.Answer(actor,r);
                    return new { text=JsonSerializer.Serialize(responseObject,JsonSerializerOptions.Web) };
                });
            var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(),now,now.AddMinutes(5),AgentAttentionReasons.Startup);
            await StartHostsAsync();
            await DeliverStoppedAsync(wake);
            await PlanAsync();
            var accepted = calls;
            await StartHostsAsync();
            await DeliverStoppedAsync(wake);
            var replay = await hosts[manager].DeliverEventAsync(PersonalTodoEvents.Available,firstWake,firstEvent);
            Assert.True(replay.Succeeded,replay.Error);
            Assert.Equal(accepted,calls);
            var directory = await producer.CreateContext().Platform.PersonalTodo.ListAsync();
            Assert.Single(directory.Boards.SelectMany(b=>b.Items),card => card.CorrelationId?.StartsWith("producer-estimation:")==true &&
                card.WorkContext?.BoardId==board && card.CorrelationId!=$"producer-estimation:{board:N}:{digest}:3:sprint-v5");
            Assert.Equal("Completed",queue.Get(original.Id).Status);
            Assert.Equal("Completed",queue.Get(blocked.Id).Status);
            Assert.Equal(findings.Length,await platform.Db.Set<WorkDeliveryFinding>().CountAsync(f=>f.PlanId==plan.Id && f.Status=="Open"));
            var revisions = sessions.Values.Where(s=>s.Id!=sessionId && s.Turns[0].Artifact?.Type==ScopedWorkRefinement.RequestType).ToArray();
            Assert.InRange(revisions.Length,1,RefinementRecovery.RevisionLimit);
            var revised = revisions.Last();
            var returned = revised.Turns.Last().Artifact!;
            var bound = revised.Turns.First().Artifact!.Payload.Deserialize<WorkRefinementRequest>(JsonSerializerOptions.Web)!;
            var approved = await ScopedWorkRefinement.ReadDraftAsync(returned,bound,producer.CreateContext().Platform.Artifacts,default);
            Assert.Equal(findings.OrderBy(f => f.Id).Select(f=>f.Id),approved.Register!.Findings.Select(f=>f.FindingId));
            var published = await platform.Db.CoreWorkTasks.Where(t=>t.ProposalCoordinationSessionId==revised.Id).ToListAsync();
            Assert.Equal(3,published.Count);
            Assert.All(published,t=>Assert.Equal(returned.Digest,t.ProposalArtifactDigest));
            var selected = Assert.Single(published,t=>t.IsExecutable);
            var specification = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(selected.PlanningSpecificationJson!,JsonSerializerOptions.Web)!;
            Assert.Equal(approved.Register.PlannedEdits,EvidenceWriteScope.Read(specification.Constraints)!.Targets);
        }
    }
}

internal sealed partial class FreshTeamSprintPlatform
{
    internal async Task<WorkOutcomePage> ReadOutcomesAsync()
    {
        var runtime = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(
            PlatformCapabilities.WorkstreamOutcomesRead,
            (request, _) => InvokeAsync(Gabriel, PlatformCapabilities.WorkstreamOutcomesRead, request));
        return await runtime.CreateContext().Platform.ReadAllWorkOutcomesAsync(Project);
    }

    internal async Task EnableRevisionDocumentsAsync(AgentTestRuntime runtime)
    {
        Grant(Victor.AgentInstallationId,CSweet.Contracts.Core.ArtifactActions.Create,GrantScopeKind.Organization,Organization);
        await Db.SaveChangesAsync();
        runtime.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.ArtifactCreate,
            (input,_)=>InvokeAsync(Victor,PlatformCapabilities.ArtifactCreate,input));
    }
}
