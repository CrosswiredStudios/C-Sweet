extern alias EngineerTests;
extern alias DeveloperTests;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.TrustedServices;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Fixture = CSweet.UnitTests.HierarchicalDeliveryServiceTests.Fixture;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;
using QaAgent = CSweet.Agent.QA.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

/// <summary>Real Git, production agent callbacks and orchestration; scripted model/broker transport.
/// Human completion is the dispatch boundary, so this does not claim live grants or provider certification.</summary>
public sealed partial class AgentDeliveryJourneyTests(Xunit.Abstractions.ITestOutputHelper log)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static JsonElement Element(object value)=>JsonSerializer.SerializeToElement(value,Json);
    private static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone(bool playableDemo)
    {
        await using var f=await Fixture.Create(false);
        var root=Path.Combine(Path.GetTempPath(),"csweet-agent-journey",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root,".csweet-git-store"),"journey");
        var store=new InternalGitRepositoryStore(Options.Create(new InternalGitStorageOptions {
            RepositoryRoot=root,ExpectedStoreId="journey",TemporaryRoot=Path.Combine(root,"operations")}));
        var artifacts=new WorkspaceArtifactValidator(); var localQaPaths=new List<string>();
        var previous = SetWorkspaceLimits();
        try
        {
            var submitted = playableDemo
                ? await EngineerTests::CSweet.Agent.Engineer.VideoGame.Tests.ShatterpointExecutionTests.PublishRetainedFixtureAsync(log)
                : await DeveloperTests::CSweet.Agents.SoftwareDeveloper.Tests.ShatterpointExecutionTests.PublishRetainedFixtureAsync(log);
            Assert.Equal("code-published", submitted.Outcome.OutcomeCode);
            await store.ExecuteAsync(new(f.Org,f.Repositories[0],"create","main"));
            f.Client=DispatchProxy.Create<ITrustedSourceControlHostClient,Host>(); ((Host)f.Client).Store=store;
            var package=Guid.NewGuid(); var members=new[]{new ArtifactPackageMemberDigest(Guid.NewGuid(),Guid.NewGuid(),"brief",Hash("brief"))};
            var planning=JsonSerializer.Deserialize<WorkItemPlanningSpecification>(f.Task.PlanningSpecificationJson!,Json)! with {
                ArtifactPackageDigest=new(package,1,ArtifactPackageDigestCalculator.Calculate(package,1,members),DateTimeOffset.UtcNow,members)};
            f.Task.PlanningSpecificationJson=JsonSerializer.Serialize(planning,Json); f.Task.AssignmentRevision=1; await f.Db.SaveChangesAsync();
            var cycle=0; var reviewedPages=0; string? malformedPage=null; var correctedPage=false; var qaRuns=0;
            async Task<T> WhileRepositoryBusy<T>(Func<Task<T>> operation)
            {
                var lockPath = Path.Combine(root, f.Org.ToString("N"), f.Repositories[0].ToString("N") + ".git.lock");
                Task<T> pending;
                using (File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    pending = operation();
                    Assert.False(pending.IsCompleted, "The Git operation must wait for the repository lock.");
                }
                return await pending;
            }
            async Task<DeliveryBranchResult> Publish(Fixture current,string branch)
            {
                var workspace=Guid.NewGuid(); var source=await store.PrepareAsync(new(f.Org,f.Repositories[0],workspace,"csweet/story/one",branch,null,"prepare"),artifacts);
                // The developer checkpoint starts a smart-HTTP push by requesting receive-pack's advertisement.
                var advertisement = await WhileRepositoryBusy(() => store.ExchangeAsync(new(f.Org, f.Repositories[0],
                    "git-receive-pack", true, [], ["main"]) { AgentBranch = branch, AgentBaseCommitSha = source.BaseCommitSha, AgentMaximumBlobBytes = 1_048_576 }));
                Assert.NotEmpty(advertisement.Body);
                var path=Path.Combine(root,"author-"+cycle); await artifacts.ExtractZipAsync(new MemoryStream(source.Archive),path);
                // Carry the developer's actual validated files into the Git fixture.
                // The separate gameplay failure below still requires a QA/rework cycle.
                if (cycle == 0)
                {
                    using var files = new ZipArchive(new MemoryStream(submitted.Archive));
                    Directory.CreateDirectory(Path.Combine(path, "scripts"));
                    foreach (var file in new[] { "player.py", "probe.py", "restart.txt", "scripts/verify-docblock-accuracy.mjs" })
                        files.GetEntry(file)!.ExtractToFile(Path.Combine(path, file));
                }
                await File.WriteAllTextAsync(Path.Combine(path,"state.json"),JsonSerializer.Serialize(new {works=cycle++>0}));
                // Authored fixture, never a fetched project's script executed on the host.
                await File.WriteAllTextAsync(Path.Combine(path,"verify.cjs"),"const s=require('./state.json'); console.log('works='+s.works); process.exit(s.works?0:1);");
                if (playableDemo)
                {
                    var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "StarCollector");
                    foreach (var name in new[] { "index.html", "game.js", "verify.cjs" })
                    {
                        var content = await File.ReadAllTextAsync(Path.Combine(fixture, name));
                        // First candidate has a real movement defect. Reviewed rework repairs the shipped source.
                        if (name == "game.js" && cycle == 1) content = content.Replace("SPEED = 5", "SPEED = 0");
                        await File.WriteAllTextAsync(Path.Combine(path, name), content);
                    }
                }
                // Span at least fifteen model review sections, independent of transport page boundaries.
                await File.WriteAllTextAsync(Path.Combine(path,"design.txt"),new string('x',360001));
                using var archive=new MemoryStream(); var manifest=await artifacts.CreateZipAsync(path,archive);
                await store.ApplySnapshotAsync(new(f.Org,f.Repositories[0],workspace,"publish",source.BaseCommitSha,branch,"csweet/story/one",
                    "publish-"+cycle,archive.ToArray(),manifest.Sha256,manifest.FileCount,manifest.TotalBytes,"Fixture implementation"),artifacts);
                return await f.Client.DeliveryBranchAsync(new(f.Org,f.Repositories[0],"InternalGit",null,"","","inspect",branch,"csweet/story/one","inspect"));
            }
            async Task<WorkExecutionOutcomeV1> Review(Fixture current,SourceControlPublication publication,DeliveryBranchResult refs)
            {
                var failures = 0;
                var interrupt = cycle == 1;
                var inspection=await store.ExecuteAsync(new(f.Org,f.Repositories[0],"compare",Name:publication.TargetBranch,ExpectedSha:publication.CommitSha));
                var patch=inspection.Content!; Assert.NotEmpty(patch);
                var reference=new GitMergeReview(publication.Id,publication.RepositoryId,f.Task.Id,"Fixture",publication.CommitSha,null,"",[],[],"AwaitingValidation") {
                    SourceBranch=publication.TicketBranch,TargetBranch=publication.TargetBranch,TargetCommitSha=refs.TargetCommitSha,
                    PatchDigest=Hash(patch),ChangedFiles=inspection.Files};
                var runtime=StateRuntime().RegisterCapability<WorkItemReference,WorkItem>(WorkManagementCapabilityNames.ItemRead,(_,_)=>Task.FromResult(Current("technical-review")))
                    .RegisterCapability<ReviewGitMergeRequest,GitMergeReview>(GitMergeCapabilities.Review,(r,_)=>{
                        DeliveryWorkflowBridge.ValidateReview(r);
                        if (r.IncludePatch)
                        {
                            Assert.Null(r.DiffRead);
                            return Task.FromResult(reference with { DiffSummary = patch });
                        }
                        if(r.DiffRead is not {} read) return Task.FromResult(reference);
                        var text=patch.Substring(read.Offset,Math.Min(12000,patch.Length-read.Offset));
                        return Task.FromResult(reference with {DiffPage=new(reference.PatchDigest!,read.Offset,patch.Length,text,
                            read.Offset+text.Length<patch.Length?read.Offset+text.Length:null)});
                    }).RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,(r,token)=>{
                        var user=r.GetProperty("messages").EnumerateArray().First(m=>m.GetProperty("role").GetString()=="user");
                        var input=JsonDocument.Parse(user.GetProperty("text").GetString()!).RootElement;
                        if (input.TryGetProperty("candidateSourceIndex", out _))
                        {
                            if (!r.GetProperty("messages").EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool"))
                                return Task.FromResult(Element(new { role = "assistant", finishReason = "tool_calls",
                                    contents = new[] { new { kind = "function_call", callId = "fixture-source", name = "read_candidate_evidence",
                                        arguments = new { path = "scripts/verify-docblock-accuracy.mjs", literal = "stale-restart-docstring", startLine = 1 } } } }));
                            return Task.FromResult(Element(new { role = "assistant", text = "Fixture source inspected." }));
                        }
                        Assert.Equal(JsonValueKind.Object,r.GetProperty("responseSchema").ValueKind);
                        object response;
                        if(input.TryGetProperty("page",out var page))
                        {
                            reviewedPages++;
                            if(reviewedPages==4)
                            {
                                malformedPage=page.GetRawText();
                                return Task.FromResult(Element(new {text="{\"summary\":\"bad fourth page\"]}}",finishReason="stop"}));
                            }
                            if(reviewedPages==5) correctedPage=page.GetRawText()==malformedPage;
                            response=new {summary="Inspected authored source; runtime checks follow independently.",blockingFindings=Array.Empty<object>(),observations=Array.Empty<string>(),questions=Array.Empty<string>()};
                        }
                        else if (input.TryGetProperty("advisories", out var advisories) && advisories.GetArrayLength() == 1)
                            response = new { reviews = new[] { new { confirmedDefect = false, withinScope = false,
                                unresolvedContradiction = true, separatelyAssigned = false,
                                reason = "The unrelated counter has undocumented initial values. No required observation depends on them." } } };
                        else if (interrupt && failures < 3)
                        {
                            failures++;
                            throw new HttpRequestException("Review queue unavailable", null, System.Net.HttpStatusCode.ServiceUnavailable);
                        }
                        else response=new {summary="Complete source review; integration and independent checks must follow.",additionalFindings=Array.Empty<object>(),
                            advisories = new[] { "Unrelated counter starts at one." },
                            resolutions=Array.Empty<object>(),criteria=new[]{new {satisfied=true,evidence="Implementation and test are present in the reviewed source.",evidenceOffsets=new[]{0}}}};
                        return Task.FromResult(Element(new {text=JsonSerializer.Serialize(response,Json),finishReason="stop"}));
                    });
                var review = Assignment("technical-review","game-technical-director");
                if (!interrupt) return await Execute(runtime, new TechnicalAgent(), review);
                var stopped = await Execute(runtime, new TechnicalAgent(), review, allowBlocked: true);
                Assert.True(failures == 3, $"After {reviewedPages} sections and {failures} simulated outages, review returned {stopped.OutcomeCode}: {stopped.Summary}");
                Assert.Equal("blocked", stopped.OutcomeCode);
                Assert.Contains("reviewProcessingError", stopped.Output.GetRawText());
                var completed = reviewedPages;
                Assert.True(completed > 5);
                var recovered = await Execute(runtime, new TechnicalAgent(), review with { Attempt = 2, AttemptId = Guid.NewGuid() });
                Assert.Equal(completed, reviewedPages);
                Assert.Equal("approved", recovered.OutcomeCode);
                Assert.Equal(publication.CommitSha, recovered.Output.GetProperty("sourceCommitSha").GetString());
                return recovered;
            }
            async Task<WorkExecutionOutcomeV1> Quality(Fixture current,string commit,bool expectedPass)
            {
                var receipt = await f.Db.WorkTaskIntegrationReceipts.SingleAsync(x => x.WorkItemId == f.Task.Id && x.CandidateCommitSha == commit);
                var publication = await f.Db.SourceControlPublications.SingleAsync(x => x.Id == receipt.PublicationId);
                Assert.NotEqual(publication.CommitSha, commit);
                var workspace=Guid.NewGuid(); var snapshot=await store.PrepareAsync(new(f.Org,f.Repositories[0],workspace,publication.TargetBranch,publication.TicketBranch,commit,"qa"),artifacts);
                var local=PlatformGitWorkspaceClient.LocalWorkspacePath(workspace); localQaPaths.Add(local); var calls=0;
                var comments = new List<CommentOnWorkItemRequest>();
                bool holdInspectionLock = false;
                int qaInspections = 0;
                var runtime=StateRuntime().RegisterCapability<WorkItemReference,WorkItem>(WorkManagementCapabilityNames.ItemRead,(_,_)=>Task.FromResult(Current("quality")))
                    .RegisterCapability<GitWorkspaceSyncRequest,GitWorkspaceSyncResult>(PlatformGitWorkspaceClient.SyncCapability,(_,_)=>Task.FromResult(new GitWorkspaceSyncResult(snapshot.Archive)))
                    .RegisterCapability<InspectGitWorkspaceRequest,GitWorkspaceInspection>(GitWorkspaceCapabilities.Inspect,async (request,ct) => {
                        Assert.Equal(workspace, request.WorkspaceId);
                        Assert.Null(request.PushedCommitSha);
                        // Exercise both report submission and #17's final source check after the first inspection succeeded.
                        using var competingPublish = holdInspectionLock && ++qaInspections == (playableDemo ? 1 : 2) ? File.Open(
                            Path.Combine(root, f.Org.ToString("N"), publication.RepositoryId.ToString("N") + ".git.lock"),
                            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
                        try
                        {
                            var inspection = await store.ApplySnapshotAsync(new(f.Org, publication.RepositoryId, workspace, "inspect",
                                commit, publication.TicketBranch, publication.TargetBranch, "qa-inspect", snapshot.Archive,
                                snapshot.Manifest.Sha256, snapshot.Manifest.FileCount, snapshot.Manifest.TotalBytes), artifacts, ct);
                            Assert.Empty(inspection.ChangedFiles);
                            return new GitWorkspaceInspection(workspace, inspection.Status, false, inspection.ChangedFiles, []);
                        }
                        catch (InvalidOperationException error) when (holdInspectionLock)
                        {
                            var (failure, status) = WorkspaceOperationErrors.Describe(error);
                            Assert.Equal("workspace.repository_busy", failure.Code);
                            var forwarded = new WorkspaceOperationException(failure, status);
                            throw new PlatformCapabilityException(GitWorkspaceCapabilities.Inspect, PlatformCapabilityErrorCode.Conflict,
                                JsonSerializer.Serialize(new { code = "Conflict", error = forwarded.Message }));
                        }
                    })
                    .RegisterCapability<CleanupGitWorkspaceRequest,GitWorkspaceCleanupResult>(GitWorkspaceCapabilities.Cleanup,(_,_)=>Task.FromResult(new GitWorkspaceCleanupResult(workspace,true,null)))
                    .RegisterCapability<CommentOnWorkItemRequest,JsonElement>(WorkManagementCapabilityNames.ItemComment,(comment,_)=>{
                        comments.Add(comment);
                        return Task.FromResult(Element(new {}));
                    })
                    .RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,async (prompt,token)=>{
                        if (prompt.GetRawText().Contains("Audit the proposed QA pass", StringComparison.Ordinal))
                        {
                            Assert.True(expectedPass);
                            Assert.True(calls > 0);
                            return Element(new { text = """{"assessments":[{"supported":true,"requiresJourney":false,"reason":"The integrated fixture passed node verify.cjs."}]}""" });
                        }
                        if(calls++>0) return Element(new {text="Evidence submitted.",finishReason="stop"});
                        var info=new ProcessStartInfo("node") {WorkingDirectory=local,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                        info.ArgumentList.Add("scripts/verify-docblock-accuracy.mjs");
                        using (var probe = Process.Start(info)!)
                        {
                            await probe.WaitForExitAsync(token);
                            Assert.Equal(0, probe.ExitCode);
                        }
                        info.ArgumentList.Clear();
                        info.ArgumentList.Add("verify.cjs"); using var process=Process.Start(info)!;
                        var output=await process.StandardOutput.ReadToEndAsync(token); var error=await process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token);
                        qaRuns++; Assert.Equal(expectedPass?0:1,process.ExitCode);
                        var passed=process.ExitCode==0;
                        var report=new {summary="Executed the exact integrated fixture test.",passed,
                            validations=new[]{new {command="node verify.cjs",succeeded=passed,exitCode=process.ExitCode,diagnosticExcerpt=output+error}},
                            findings=passed?Array.Empty<string>():new[]{"The integrated implementation fails its executable acceptance test."},
                            criteria=new[]{new {criterion="Requirement works",satisfied=passed,evidence=output+error}}};
                        return Element(new {contents=new[]{new {kind="function_call",callId="report",name="submit_qa_report",arguments=report}},finishReason="tool_calls"});
                    });
                var assignment = Assignment("quality","game-quality-assurance");
                async Task<TrustedWorkspaceMaterialization> PrepareDuringContention(TrustedWorkspacePrepareRequest request, CancellationToken ct)
                {
                    snapshot = await WhileRepositoryBusy(() => store.PrepareAsync(new(f.Org, publication.RepositoryId, request.WorkspaceId,
                        publication.TargetBranch, request.DeterministicBranch, request.ExpectedCommitSha, request.IdempotencyKey), artifacts, ct));
                    workspace = request.WorkspaceId;
                    local = PlatformGitWorkspaceClient.LocalWorkspacePath(workspace);
                    localQaPaths.Add(local);
                    return new(snapshot.WorkspaceKey, $"/workspace/{workspace:N}", snapshot.BaseCommitSha, snapshot.Resumed);
                }
                return await RunWithQaWorkspaceAsync(f, runtime, workspace, publication, commit, assignment, async () =>
                {
                    WorkExecutionOutcomeV1 outcome;
                    if (expectedPass)
                    {
                        WorkExecutionOutcomeV1? resumed = null;
                        await WorkDispatchRecoveryTests.VerifyQaRetryAsync(async (stage, attempt) =>
                        {
                            assignment = assignment with { StageExecutionId = stage, AttemptId = attempt };
                            holdInspectionLock = true;
                            try { return await Execute(runtime, new QaAgent(), assignment, allowBlocked: true); }
                            finally { holdInspectionLock = false; }
                        }, true, async (stage, attempt) =>
                        {
                            assignment = assignment with { StageExecutionId = stage, AttemptId = attempt };
                            calls = 0;
                            resumed = await Execute(runtime, new QaAgent(), assignment);
                        });
                        outcome = Assert.IsType<WorkExecutionOutcomeV1>(resumed);
                    }
                    else outcome = await Execute(runtime, new QaAgent(), assignment);
                    var replay = await Execute(runtime, new QaAgent(), assignment);
                    Assert.Equal(outcome.Output.GetRawText(), replay.Output.GetRawText());
                    var comment = Assert.Single(comments);
                    Assert.Equal(f.Task.Id, comment.ItemId);
                    Assert.Contains(commit[..12], comment.Body);
                    Assert.Equal(commit, outcome.Output.Deserialize<WorkDeliveryReviewResult>(Json)!.CandidateDigest);
                    return outcome;
                }, expectedPass ? PrepareDuringContention : null);
            }
            WorkItem Current(string stage)=>JsonSerializer.Deserialize<WorkItem>("{}")! with {
                Id=f.Task.Id,PlanningRevision=f.Task.PlanningRevision,Planning=planning,
                Delivery=JsonSerializer.Deserialize<WorkItemDeliverySpecification>(f.Task.DeliverySpecificationJson!,Json),
                StageAssignments=[new(stage,"AgentInstallation",AgentInstallationId:Guid.Parse("00000000-0000-0000-0000-000000000001")),
                    new("development","AgentInstallation",AgentInstallationId:Guid.NewGuid())]};
            WorkExecutionAssignment Assignment(string stage,string role)
            {
                var input=new WorkExecutionInputV1(f.Project,f.Board.TeamId!.Value,f.Task.PlanningRevision,planning) {
                    AssignmentRequirements=new(role,[],[],[WorkManagementCapabilityNames.ExecutionRun]),
                    AssignmentSelection=new(Guid.Parse("00000000-0000-0000-0000-000000000001"),1,Hash("profile"),[],Hash("decision"),DateTimeOffset.UtcNow)};
                return JsonSerializer.Deserialize<WorkExecutionAssignment>("{}")! with {
                    Scope="Task",OrganizationId=f.Org,ItemId=f.Task.Id,BoardId=f.Board.Id,SprintId=Guid.NewGuid(),SprintExecutionId=Guid.NewGuid(),PolicyRevisionId=Guid.NewGuid(),
                    ExecutionId=Guid.NewGuid(),StageExecutionId=Guid.NewGuid(),AttemptId=Guid.NewGuid(),Attempt=1,AssignmentRevision=f.Task.AssignmentRevision,
                    PlanningRevision=f.Task.PlanningRevision,DeliveryPlanId=f.PlanId,Deadline=DateTimeOffset.UtcNow.AddMinutes(10),StageKey=stage,Evidence=[],
                    Item=Element(new {id=f.Task.Id,deliverySpecificationJson=f.Task.DeliverySpecificationJson}),Input=Element(input)};
            }
            ((Host)f.Client).BusyCandidateOnce = true;
            await HierarchicalTaskRuntimeTests.RunJourney(f,false,publishCandidate:Publish,technicalReview:Review,qualityReview:Quality,
                reviewRetryHistory:true,busyIntegration:true);
            Assert.True(reviewedPages>=15, $"Reviewed {reviewedPages} pages.");
            Assert.True(correctedPage, "The reviewer must correct the malformed fourth page.");
            Assert.Equal(3,qaRuns); // rejected candidate, interrupted QA pass, and a fresh verification after release
            var separate = await f.Db.WorkItemComments.SingleAsync(c => c.WorkItemId == f.Task.Id && c.Kind == "review.follow-up");
            Assert.Contains("Unrelated counter starts at one.", separate.Body);
            Assert.Single(await f.Db.WorkItemActivities.Where(a => a.IdempotencyKey == separate.IdempotencyKey).ToListAsync());
            Assert.Equal("Completed",(await f.Db.CoreWorkTasks.SingleAsync(x=>x.Id==f.Task.Id)).Status.ToString());
        }
        finally
        {
            foreach(var limit in previous) Environment.SetEnvironmentVariable(limit.Key,limit.Value);
            foreach(var path in localQaPaths)
                if(Path.GetFullPath(path).StartsWith(Path.GetFullPath(PlatformGitWorkspaceClient.LocalWorkspaceRoot)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) && Directory.Exists(path)) Directory.Delete(path,true);
            if(Directory.Exists(root)) {foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal); Directory.Delete(root,true);}
        }
    }

    private static Dictionary<string, string?> SetWorkspaceLimits()
    {
        var limits = new Dictionary<string,string> { ["CSWEET_WORKSPACE_MAXIMUM_ARCHIVE_BYTES"]="16777216",
            ["CSWEET_WORKSPACE_MAXIMUM_EXPANDED_BYTES"]="268435456", ["CSWEET_WORKSPACE_MAXIMUM_FILE_COUNT"]="20000" };
        var previous = limits.ToDictionary(p => p.Key, p => Environment.GetEnvironmentVariable(p.Key));
        foreach (var limit in limits) Environment.SetEnvironmentVariable(limit.Key, limit.Value);
        return previous;
    }

    private static AgentTestRuntime StateRuntime()
    {
        var runtime = new AgentTestRuntime();
        _ = new OperatingStateFixture(runtime);
        return runtime;
    }
    private static async Task<WorkExecutionOutcomeV1> Execute(AgentTestRuntime runtime,ICSweetAgent agent,WorkExecutionAssignment assignment, bool allowBlocked = false)
    {
        var config=await runtime.ExecuteCapabilityAsync(agent,AgentConfigurationCapabilities.Update,new {settings=new {llmProviderId=Guid.NewGuid(),llmModel="scripted-test"}});
        Assert.True(config.Succeeded,config.Error);
        var host = new AgentTestHost(agent, runtime, businessId: assignment.OrganizationId.ToString());
        var result=await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun,assignment);
        Assert.True(result.Succeeded,result.Error);
        var outcome=result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
        if (!allowBlocked) Assert.True(outcome.OutcomeCode!="blocked",outcome.Summary);
        return outcome;
    }
    public class Host:DispatchProxy
    {
        public InternalGitRepositoryStore Store=null!;
        public bool BusyCandidateOnce;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if (method!.Name != nameof(ITrustedSourceControlHostClient.DeliveryBranchAsync)) throw new NotSupportedException(method.Name);
            var operation = (DeliveryBranchOperation)args![0]!;
            if (BusyCandidateOnce && operation.Operation == "candidate" && operation.IdempotencyKey.StartsWith("task-integration:", StringComparison.Ordinal))
            {
                BusyCandidateOnce = false;
                throw new WorkspaceOperationException(new("workspace.repository_busy", "Repository lock busy.",
                    "Retry after the competing operation completes.", Guid.NewGuid().ToString("N")), 409);
            }
            return Store.DeliveryBranchAsync(operation);
        }
    }
}
