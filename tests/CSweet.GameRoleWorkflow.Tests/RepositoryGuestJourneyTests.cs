extern alias Technical;

using CSweet.UnitTests;
using Victor = Technical::CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class RepositoryGuestJourneyTests
{
    private sealed class GuestFactAttribute : FactAttribute
    {
        public GuestFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_TEST_PROJECT_VM") != "1")
                Skip = "Requires the isolated project-guest-verification image and an explicit VM test run.";
        }
    }

    [GuestFact, Trait("Category", "AgentHarness")]
    public Task TechnicalDirectorBuildsAndRunsAnExecutableWithoutToolchainPlugins() =>
        ProjectPipelineTests.ExerciseRepositoryAsync(() => new Victor(),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../scripts/project-guest-test/vm.py")));
}
