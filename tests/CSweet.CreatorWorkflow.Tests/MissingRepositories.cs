namespace CSweet.CreatorWorkflow.Tests;

[Trait("Category","AgentHarness")]
public sealed class MissingRepositories
{
    [Fact(Skip="Set CSweetCreatorRepositoriesRoot to the common parent of the creator projects and Kai.")]
    public void Creator_sources_required_for_workflow() { }
}
