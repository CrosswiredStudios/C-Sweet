using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;

namespace CSweet.AgentHost.Broker;

public sealed class ComputeCapabilityHandler(IComputeBroker broker, IComputeDefaults? defaults = null) : IPlatformCapabilityHandler
{
    public bool CanHandle(string capability) => capability is InfrastructureActions.Provision or InfrastructureActions.Read or
        InfrastructureActions.List or InfrastructureActions.Start or InfrastructureActions.Stop or InfrastructureActions.Restart or InfrastructureActions.Destroy or InfrastructureActions.Execute or InfrastructureActions.PublishPort;

    public async IAsyncEnumerable<CapabilityResult> HandleAsync(AgentSession session, RequestCapability request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        CapabilityResult result;
        try
        {
            if (!CanHandle(request.Capability) || !session.Grant.RequiredCapabilities.Contains(request.Capability) ||
                !Guid.TryParse(session.BusinessId, out var organizationId) || organizationId == Guid.Empty ||
                !Guid.TryParse(session.InstallationId, out var installationId) || installationId == Guid.Empty)
                throw new UnauthorizedAccessException();
            if (request.ContentType != "application/json" || request.Payload.Length is < 1 or > 131072)
                throw new ArgumentException();
            object response;
            if (request.Capability == InfrastructureActions.Provision)
                response = await broker.RequestAsync(organizationId, installationId, Read<RequestComputeEnvironment>(request), token);
            else if (request.Capability == InfrastructureActions.Read)
            {
                var input = Read<ReadInput>(request);
                if ((input.RequiredOs != null || input.PreferredOs != null) && input.RequestWorkspace != true) throw new ArgumentException();
                if (input.RequestWorkspace == true)
                {
                    if (!session.Grant.RequiredCapabilities.Contains(InfrastructureActions.Provision)) throw new UnauthorizedAccessException();
                    if (input.Defaults != true || input.WorkstreamId is not { } project || project == Guid.Empty ||
                        input.OperationId != null || input.EnvironmentId != null || input.ArtifactId != null || input.Offset != null) throw new ArgumentException();
                    var service = defaults ?? throw new InvalidOperationException();
                    response = input.RequiredOs == null && input.PreferredOs == null
                        ? await service.RequestProjectWorkspaceAsync(organizationId, installationId, project, token)
                        : await service.RequestProjectWorkspaceAsync(organizationId, installationId, project, input.RequiredOs, input.PreferredOs, token);
                }
                else if (input.ArtifactId is { } artifactId && input.OperationId is null && input.EnvironmentId is null && input.Defaults is null && input.WorkstreamId is null)
                    response = await broker.ReadEvidencePageAsync(organizationId, installationId, artifactId, input.Offset ?? 0, token);
                else if (input.ArtifactId is not null || input.Offset is not null) throw new ArgumentException();
                else if (input.Defaults == true && input.OperationId is null && input.EnvironmentId is null)
                    response = input.WorkstreamId is { } projectId
                        ? await (defaults ?? throw new InvalidOperationException()).ReadProjectAsync(organizationId, installationId, projectId, token)
                        : await (defaults ?? throw new InvalidOperationException()).ReadAsync(organizationId, installationId, token);
                else if (input.Defaults is not null || input.WorkstreamId is not null) throw new ArgumentException();
                else if (input.OperationId is { } operationId && input.EnvironmentId is null)
                    response = await broker.ReadOperationAsync(organizationId, installationId, operationId, token);
                else if (input.EnvironmentId is { } environmentId && input.OperationId is null)
                    response = await broker.ReadAsync(organizationId, installationId, environmentId, token);
                else throw new ArgumentException("Choose an environment or operation.");
            }
            else if (request.Capability is InfrastructureActions.Execute or InfrastructureActions.PublishPort)
            {
                var input = Read<RequestComputeWorkload>(request);
                if (input.Workload is null || (input.Workload.EffectiveCommand is not null || input.Workload.EvidenceArchive is not null || input.Workload.BuildArchive is not null) != (request.Capability == InfrastructureActions.Execute)) throw new ArgumentException();
                if (input.Workload.NodeDependencies is not null && !session.Grant.RequiredCapabilities.Contains(InfrastructureActions.Outbound))
                    throw new UnauthorizedAccessException();
                response = await broker.SubmitWorkloadAsync(organizationId, installationId, input, token);
            }
            else if (request.Capability == InfrastructureActions.List)
            {
                var input = Read<ListInput>(request);
                response = await broker.ListAsync(organizationId, installationId, input.WorkstreamId, input.AfterId, input.Limit, token);
            }
            else
            {
                var input = Read<LifecycleInput>(request);
                response = await broker.ChangeLifecycleAsync(organizationId, installationId,
                    new(input.EnvironmentId, input.ExpectedGeneration, request.Capability, input.IdempotencyKey), token);
            }
            // Installed SDKs wait on Pending and interpret other non-success receipts
            // as failed tests. Preserve the broker's hold reason on both submit and read.
            if (response is ComputeOperationView { WaitingForSoftware: true } operation)
                response = operation with { Status = "Pending" };
            result = new() { RequestId = request.RequestId, Succeeded = true, Payload = JsonPayload.From(response, ComputeProtocol.Json) };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var code = error switch
            {
                UnauthorizedAccessException => "compute_authority_denied",
                JsonException or ArgumentException or InvalidDataException => "compute_request_invalid",
                InvalidOperationException when error.Message.StartsWith("project.required:", StringComparison.Ordinal) => "compute_project_board_required",
                InvalidOperationException when error.Message.StartsWith("project.assignment_required:", StringComparison.Ordinal) => "compute_project_assignment_required",
                InvalidOperationException when error.Message.StartsWith("project.board_selection_required:", StringComparison.Ordinal) => "compute_project_board_ambiguous",
                OfficeCapacityUnavailableException => "compute_capacity_unavailable",
                InvalidOperationException => "compute_conflict",
                _ => "compute_unavailable"
            };
            var recovery = code switch
            {
                "compute_project_board_required" => "Restore the agent's read access to the current project's delivery board, then read project compute defaults again.",
                "compute_project_assignment_required" => "Ask the project manager to verify active project participation and team membership before retrying.",
                "compute_project_board_ambiguous" => "Ask the project manager to resolve the project's multiple authorized delivery boards before retrying.",
                _ => null
            };
            result = new() { RequestId = request.RequestId, Succeeded = false, Error = code, FailureCode = code,
                Retryable = code is "compute_unavailable" or "compute_capacity_unavailable", Payload = recovery is null
                    ? JsonPayload.From(new { error = code }) : JsonPayload.From(new { error = code, recovery }) };
        }
        yield return result;
    }

    private static T Read<T>(RequestCapability request) => JsonSerializer.Deserialize<T>(request.Payload.Span, ComputeProtocol.Json)
        ?? throw new JsonException("Compute input is missing.");
    private sealed record ReadInput(Guid? EnvironmentId = null, Guid? OperationId = null, bool? Defaults = null, Guid? WorkstreamId = null, Guid? ArtifactId = null, int? Offset = null, bool? RequestWorkspace = null, string? RequiredOs = null, string? PreferredOs = null);
    private sealed record ListInput(Guid WorkstreamId, Guid? AfterId = null, int Limit = 50);
    private sealed record LifecycleInput(Guid EnvironmentId, long ExpectedGeneration, string IdempotencyKey);
}
