namespace CSweet.Application.Setup;

/// <summary>Terminates the authenticated guest broker session in the control plane.</summary>
public interface IExecutionBrokerSessionRunner
{
    Task<ExecutionBrokerSessionOutcome> RunAsync(
        Guid assignmentId,
        Stream duplexStream,
        CancellationToken cancellationToken = default);
}

public enum ExecutionBrokerSessionOutcome { Completed, RuntimeNoLongerStarting }
