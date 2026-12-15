namespace CSweet.UnitTests;

public sealed class AppHostExecutionGatewayWiringTests
{
    [Fact]
    public void ExecutionGateway_ReceivesTrustedGitHostForPrivateToolchainSnapshots()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src/CSweet.AppHost/Program.cs"));
        var start = source.IndexOf("executionGateway.WithReference(gitHost)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var registration = source[start..source.IndexOf(';', start)];
        Assert.Contains("CSweet__SourceControl__TrustedServiceKeyBase64\", trustedServiceKey)", registration);
        Assert.Contains("CSweet__SourceControl__TrustedServiceKeyId\", \"core\")", registration);
        Assert.Contains("CSweet__SourceControl__GitHostBaseUrl\", gitHostEndpoint)", registration);
        Assert.Contains(".WaitFor(gitHost)", registration);
        Assert.DoesNotContain("GitHubApp__", registration);
    }

    [Fact]
    public void AgentHost_ReceivesTrustedGitHostForDeliveryCapabilities()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src/CSweet.AppHost/Program.cs"));
        // Check the process that owns the real delivery handler, not VM ingress.
        Assert.Equal("CSweet.AgentHost.Broker", typeof(CSweet.AgentHost.Broker.WorkDeliveryCapabilityHandler).Namespace);
        var start = source.IndexOf("agentHost.WithReference(gitHost)", StringComparison.Ordinal);
        Assert.True(start >= 0, "Agent capability host must be connected to GitHost.");
        var registration = source[start..source.IndexOf(".WaitFor(gitHost);", start, StringComparison.Ordinal)];
        Assert.Contains("CSweet__SourceControl__TrustedServiceKeyBase64", registration);
        Assert.Contains("CSweet__SourceControl__TrustedServiceKeyId", registration);
        Assert.Contains("CSweet__SourceControl__GitHostBaseUrl", registration);
    }

    [Fact]
    public void ExecutionGateway_ReceivesAgentHostBrokerEndpoint()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src/CSweet.AppHost/Program.cs"));
        var gatewayStart = source.IndexOf(
            "builder.AddDotnetProject(\"executiongateway\", \"../CSweet.ExecutionGateway/CSweet.ExecutionGateway.csproj\"",
            StringComparison.Ordinal);
        Assert.True(gatewayStart >= 0, "ExecutionGateway AppHost registration was not found.");
        var gatewayEnd = source.IndexOf("var executionGatewayEndpoint", gatewayStart, StringComparison.Ordinal);

        Assert.True(gatewayEnd > gatewayStart, "ExecutionGateway endpoint was not found.");
        var registration = source[gatewayStart..gatewayEnd];
        Assert.Contains(".WithReference(agentHostEndpoint)", registration, StringComparison.Ordinal);
        Assert.Contains(
            ".WithEnvironment(\"CSweet__AgentRuntime__AgentHostBroker__BaseUrl\", agentHostEndpoint)",
            registration,
            StringComparison.Ordinal);
        Assert.Contains(".WaitFor(agentHost)", registration, StringComparison.Ordinal);
    }

    [Fact]
    public void ExecutionGateway_UsesAppHostOwnedCertificateAndPublishesItsPin()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src/CSweet.AppHost/Program.cs"));

        var gateway = source[source.IndexOf("var executionGateway =", StringComparison.Ordinal)..
            source.IndexOf("var executionGatewayEndpoint =", StringComparison.Ordinal)];
        Assert.Contains(".WithHttpsEndpoint(name: \"https\")", gateway, StringComparison.Ordinal);
        Assert.Contains(".WithoutHttpsCertificate()", gateway, StringComparison.Ordinal);
        Assert.Contains(
            ".WithEnvironment(\"ASPNETCORE_Kestrel__Certificates__Default__Path\", executionGatewayCertificate.Path)",
            gateway,
            StringComparison.Ordinal);
        Assert.Contains(
            ".WithEnvironment(\"CSweet__ExecutionGateway__PublicCertificateSha256\", executionGatewayCertificate.Sha256)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            ".WithEnvironment(\"CSweet__ExecutionGateway__BootstrapUrl\", executionGatewayBootstrapEndpoint)",
            source,
            StringComparison.Ordinal);
        Assert.Contains("development-execution-gateway.pfx", source, StringComparison.Ordinal);
        Assert.Contains("existing.HasPrivateKey", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ExecutionGateway_DevelopmentPortsAvoidTheWindowsEphemeralRange()
    {
        var launchSettings = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src/CSweet.ExecutionGateway/Properties/launchSettings.json"));

        Assert.Contains("https://localhost:47082;http://localhost:47083", launchSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("54782", launchSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("54783", launchSettings, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalOfficeSetup_UsesCurrentOfficeBootstrap()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src/CSweet.AppHost/Program.cs"));

        Assert.Contains(
            "\"CSweet.Office\", \"scripts\", \"windows\", \"Initialize-CSweetWindowsIsolationTest.ps1\"",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "\"CSweet.SatelliteOffice\", \"scripts\", \"windows\", \"Initialize-CSweetWindowsIsolationTest.ps1\"",
            source,
            StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CSweet.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
