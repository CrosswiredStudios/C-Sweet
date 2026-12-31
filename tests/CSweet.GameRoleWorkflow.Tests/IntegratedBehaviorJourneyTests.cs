using System.Globalization;
using System.Text.Json;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task S2_unit_checks_do_not_substitute_for_the_integrated_price(bool mismatch,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"s2-price",challenge:mismatch);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_S2_repair_only_the_renderer() =>
        RunRevisionJourneyAsync(true,variant:"s2-price",challenge:true);

    // Two separately configured software components. Run them together on
    // each immutable submission, without executing model-generated source.
    private sealed class PriceBuild
    {
        private const string ParserConfiguration = """{"unitsPerDollar":100}""";
        private static int Parse(decimal amount) => checked((int)(amount *
            JsonSerializer.Deserialize<JsonElement>(ParserConfiguration).GetProperty("unitsPerDollar").GetInt32()));
        private static string Render(int units,int divisor) =>
            ((decimal)units/divisor).ToString("0.00",CultureInfo.InvariantCulture);

        private readonly Dictionary<string,WorkExecutionEvidence> parserChecks = [];
        private readonly Dictionary<string,bool> observations = [];
        public int Attempts => observations.Count;

        public (bool Matched,WorkExecutionEvidence[] Evidence) Run(WorkArtifactDelivery submitted,string configuration)
        {
            var digest=FreshTeamSprintPlatform.Digest(configuration);
            Assert.Equal(submitted.Sha256,digest);
            var parser=FreshTeamSprintPlatform.Digest(ParserConfiguration);
            if (!parserChecks.TryGetValue(parser,out var prior))
            {
                Assert.Equal(101,Parse(1.01m));
                parserChecks.Add(parser,prior=new("unit","Parser", $"Parser {parser} returned 101 for 1.01."));
            }
            Assert.Single(parserChecks);
            var settings=JsonSerializer.Deserialize<JsonElement>(configuration);
            var divisor=Assert.Single(settings.EnumerateObject());
            Assert.Equal("divisor",divisor.Name);
            var factor=divisor.Value.GetInt32();
            Assert.InRange(factor,1,10000);
            Assert.Equal("1.00",Render(factor,factor));
            var build=FreshTeamSprintPlatform.Digest(parser+"|"+digest);
            var results=new[]{12.34m,0.07m,0m,91.10m}.Select(input=>new {
                expected=input.ToString("0.00",CultureInfo.InvariantCulture),
                output=Render(Parse(input),factor)
            }).ToArray();
            var passed=results.All(r=>r.expected==r.output);
            observations.Add(build,passed);
            return (passed,[prior,new("unit","Renderer",$"Renderer {digest} rendered its own unit as 1.00."),
                new("integration","Parse then render",JsonSerializer.Serialize(new {
                    build,parser,renderer=digest,submitted.RevisionId,results
                }),"application/json")]);
        }
    }
}
