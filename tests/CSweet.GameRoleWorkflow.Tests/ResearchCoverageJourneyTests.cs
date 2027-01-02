using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using Microsoft.EntityFrameworkCore;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task R3_return_only_the_unsupported_month_to_the_author(bool alternate) =>
        RunRevisionJourneyAsync(false, alternate, variant:"period", challenge:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_R3_return_only_the_unsupported_month_to_the_author() =>
        RunRevisionJourneyAsync(false, variant:"period", challenge:true, liveCorrectionReview:true);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task X2_changed_research_brief_invalidates_the_first_verdict(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"x2-revised");

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_X2_recheck_the_changed_brief() => RunRevisionJourneyAsync(true,variant:"x2-revised");

    private const string OriginalQuestion = "A desk log citation and the May count are required.";
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task R2_review_reads_the_omitted_question_or_holds_for_access(bool restricted,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:restricted?"r2-restricted":"r2-omission");

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task R2_review_recovers_once_after_access_returns(bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"r2-omission",restoreAccess:true);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_R2_challenge_a_missing_research_question() =>
        RunRevisionJourneyAsync(true,variant:"r2-omission");

    private const string ResearchQuestion = "Also report June loans in the same note and calculate the increase from May to June.";
    private const string IncompleteResearch = "Publish the May loan count from the desk log in records/loans.md.";
}

internal sealed partial class FreshTeamSprintPlatform
{
    internal async Task ExtendBriefAsync(string first,string added)
    {
        Assert.False(await Db.CoreWorkTasks.AnyAsync(t=>t.ProposalCoordinationSessionId!=null));
        var project=await Db.Workstreams.SingleAsync(p=>p.Id==Project);
        var request=new WorkstreamChangeProposalRequest(Project,project.Revision,"Expand the research",
            JsonSerializer.SerializeToElement(new {successCriteria=new[]{first,added}}),"Add the second period","period-review");
        var authorized=new ActionProposal {Id=Guid.NewGuid(),OrganizationId=Organization,
            ActionType="workstream.change.v1",Status=ProposalStatus.Approved,
            PayloadJson=JsonSerializer.Serialize(new {profileDefinitionDigest=ProfileDigest,payload=request},JsonSerializerOptions.Web)};
        await new WorkstreamManagedActionExecutor(Db,clock).ExecuteAsync(authorized,
            await Db.CoreOrganizationUsers.SingleAsync(u=>u.Id==Gabriel.OrganizationUserId));
        await Db.SaveChangesAsync();
        Assert.Contains(added,project.SuccessCriteriaJson);
    }

    internal int LastPageReads { get; private set; }

    // Use genuine issued cursors. The authorization fault applies only to
    // the final page, after an apparently valid first page.
    internal void ConnectPagedInventory(AgentTestRuntime runtime,string required,Func<bool> restricted)
    {
        runtime.RegisterCapability<ReadWorkOutcomesRequest,WorkOutcomePage>(PlatformCapabilities.WorkstreamOutcomesRead,
            async (query,ct) =>
            {
                var first = query.Cursor==null;
                var current = first ? query with { PageSize=1 } : query;
                var response = await InvokeAsync(Gabriel,PlatformCapabilities.WorkstreamOutcomesRead,
                    JsonSerializer.SerializeToElement(current,JsonSerializerOptions.Web));
                var page = response.Deserialize<WorkOutcomePage>(JsonSerializerOptions.Web)!;
                if (first)
                {
                    Assert.NotNull(page.NextCursor);
                    Assert.DoesNotContain(page.Outcomes,r => r.Statement==required);
                    return page;
                }
                Assert.Null(page.NextCursor);
                Assert.Contains(page.Outcomes,r => r.Statement==required);
                LastPageReads++;
                return restricted() ? page with {
                    Outcomes=page.Outcomes.Where(r => r.Statement!=required).ToArray(),
                    IncompleteReasons=["coverage-restricted"] } : page;
            });
    }
}
