using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;

namespace CSweet.Application.Compute;

/// <summary>Versioned policy attached to existing scoped grants; missing limits deny admission.</summary>
public sealed record ComputeGrantConstraints(
    int Version,
    ComputeResources MaximumResources,
    int MaximumConcurrentEnvironments,
    int MaximumLifetimeSeconds,
    HashSet<string> OperatingSystems,
    HashSet<string> Architectures,
    HashSet<string> Templates,
    bool AllowPersistent = false,
    bool AllowOutbound = false,
    bool AllowPublicEndpoint = false,
    HashSet<int>? AllowedPublishedPorts = null,
    Guid? EnvironmentId = null,
    HashSet<string>? AllowedDependencyRegistries = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DependencyManifestDigest { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromProjectPackages { get; init; }

    public static ComputeGrantConstraints ForRestore(ComputeSpecification spec, Guid environmentId, ComputeWorkload workload) =>
        new ComputeGrantConstraints(2, spec.Resources, 1, spec.LifetimeSeconds, [spec.OperatingSystem],
            [spec.Architecture], [spec.TemplateId], AllowOutbound: true, EnvironmentId: environmentId,
            AllowedDependencyRegistries: [ComputeNodeDependencies.Registry])
        { DependencyManifestDigest = RestoreDigest(workload.NodeDependencies!, workload.Command!) };

    public static string RestoreDigest(ComputeNodeDependencies dependencies, ComputeGuestCommand command)
    {
        var manifest = dependencies.Validate();
        return ComputeProtocol.Digest(System.Text.Json.JsonSerializer.Serialize(new
        {
            manifest.LockfileSha256, Packages = manifest.Packages.OrderBy(package => package.Url, StringComparer.Ordinal),
            command.Executable, command.WorkingDirectory, command.Arguments
        }, ComputeProtocol.Json));
    }

    public bool AllowsRestore(ComputeWorkload workload) => DependencyManifestDigest is null ||
        workload is { NodeDependencies: { } pins, Command: { } command } && RestoreDigest(pins, command) == DependencyManifestDigest;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRestoreScope => Version == 2 && EnvironmentId is { } id && id != Guid.Empty &&
        DependencyManifestDigest is { Length: 71 } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
        digest.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0 && AllowOutbound && !AllowPublicEndpoint &&
        AllowedPublishedPorts is not { Count: > 0 } && AllowedDependencyRegistries?.SetEquals([ComputeNodeDependencies.Registry]) == true;

    public bool Allows(ComputeSpecification specification, int activeEnvironments) =>
        (Version == 1 && DependencyManifestDigest is null || IsRestoreScope && specification.NetworkPolicy.Mode == ComputeNetworkMode.None) &&
        MaximumResources is { IsValid: true } &&
        MaximumConcurrentEnvironments > 0 && MaximumLifetimeSeconds >= 0 && specification.IsValid &&
        activeEnvironments >= 0 && activeEnvironments < MaximumConcurrentEnvironments &&
        specification.Resources.Fits(MaximumResources) &&
        (MaximumLifetimeSeconds == 0 || specification.LifetimeSeconds > 0 && specification.LifetimeSeconds <= MaximumLifetimeSeconds) &&
        OperatingSystems?.Contains(specification.OperatingSystem) == true &&
        Architectures?.Contains(specification.Architecture) == true && Templates?.Contains(specification.TemplateId) == true &&
        (specification.Persistence != ComputePersistence.Persistent || AllowPersistent) &&
        (!specification.NetworkPolicy.AllowOutbound || AllowOutbound && AllowedDependencyRegistries is null) &&
        (!specification.NetworkPolicy.PublicEndpoint || AllowPublicEndpoint) &&
        specification.NetworkPolicy.Ports.All(port => AllowedPublishedPorts?.Contains(port) == true);
}

/// <summary>Construct only from current authenticated scope and persisted scoped-action grants.</summary>
public sealed record ComputeAdmissionDecision(bool Allowed, string? FailureCode, IReadOnlyList<ComputeActionAuthorization> Authority);

public static class ComputePolicy
{
    public static IReadOnlyList<string> RequiredProvisionActions(ComputeSpecification specification)
    {
        var actions = new List<string> { InfrastructureActions.Provision };
        if (specification.Persistence == ComputePersistence.Persistent) actions.Add(InfrastructureActions.Persist);
        if (specification.NetworkPolicy.Mode == ComputeNetworkMode.Private) actions.Add(InfrastructureActions.PrivateNetwork);
        if (specification.NetworkPolicy.AllowOutbound) actions.Add(InfrastructureActions.Outbound);
        if (specification.NetworkPolicy.Mode == ComputeNetworkMode.Inbound) actions.Add(InfrastructureActions.Inbound);
        if (specification.NetworkPolicy.PublicEndpoint) actions.Add(InfrastructureActions.PublicEndpoint);
        if (specification.NetworkPolicy.Ports.Count > 0) actions.Add(InfrastructureActions.PublishPort);
        return actions;
    }

    public static ComputeAdmissionDecision Evaluate(ComputeSpecification specification, ComputeTemplate template,
        ComputeGrantConstraints constraints, IReadOnlyList<ComputeActionAuthorization> currentAuthority,
        int activeEnvironments, DateTimeOffset now)
    {
        if (!specification.IsValid) return Denied("InvalidSpecification");
        if (!template.Matches(specification)) return Denied("TemplateUnavailable");
        if (constraints.EnvironmentId is not null || !constraints.Allows(specification, activeEnvironments)) return Denied("ConstraintExceeded");
        DateTimeOffset expiry;
        try { expiry = specification.ExpiresAt(now); }
        catch (ArgumentOutOfRangeException) { return Denied("InvalidLifetime"); }
        var required = RequiredProvisionActions(specification);
        var selected = new List<ComputeActionAuthorization>();
        foreach (var action in required)
        {
            var grant = currentAuthority.FirstOrDefault(x => x.Action == action &&
                x.GrantId != Guid.Empty && x.Revision > 0 && x.ExpiresAt >= expiry);
            if (grant is null) return Denied("ActionGrantRequired");
            selected.Add(grant);
        }
        return new(true, null, selected);
    }

    private static ComputeAdmissionDecision Denied(string code) => new(false, code, []);
}
