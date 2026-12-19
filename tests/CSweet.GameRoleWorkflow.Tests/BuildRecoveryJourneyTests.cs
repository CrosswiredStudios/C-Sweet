extern alias Technical;
extern alias Producer;

using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Gabriel = Producer::CSweet.Agent.Producer.VideoGame.SpecialistAgent;
using Victor = Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class BuildRecoveryJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("repair")]
    [InlineData("repository")]
    [InlineData("retained-standalone")]
    [InlineData("legacy-return")]
    [InlineData("approved-task")]
    [InlineData("retry")]
    public Task FailedCandidateReachesAssignedResponderOnce(string scenario) =>
        WorkDispatchRecoveryTests.ExerciseBuildRecovery(scenario, async (name, payload, snapshot) =>
        {
            var runtime = new AgentTestRuntime().RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(
                ProjectPipelineCapabilities.Read, (_, _) => Task.FromResult(snapshot));
            var host = name == ProjectPipelineCapabilities.Diagnose
                ? new AgentTestHost(new Victor(), runtime) : new AgentTestHost(new Gabriel(), runtime);
            var result = await host.ExecuteCapabilityAsync(name, payload);
            Assert.True(result.Succeeded, result.Error);
            return result.Value!.Value;
        });
}
