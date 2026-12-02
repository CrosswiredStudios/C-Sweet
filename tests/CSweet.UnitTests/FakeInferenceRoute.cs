using Microsoft.Extensions.Configuration;

namespace CSweet.UnitTests;

internal static class FakeInferenceRoute
{
    // The memory dispatch fixtures send only to their in-process wire handler.
    internal static IConfiguration Owned { get; } = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = "http://test-provider/v1",
            ["CSweet:InferenceBudgets:OwnedEndpoints:1"] = "https://provider.invalid/v1"
        }).Build();
}
