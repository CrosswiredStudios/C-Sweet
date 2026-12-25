using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Setup;

namespace CSweet.UnitTests;

/// <summary>Use the claimed worker's identity for the same budget and provider checks as a queued inference job.</summary>
public static class LeasedInferenceScope
{
    public static IDisposable Enter(ClaimedAgentWork lease) =>
        new InferenceExecutionAttribution(lease.WorkId, Guid.NewGuid(), lease.Attempt).Enter();
}
