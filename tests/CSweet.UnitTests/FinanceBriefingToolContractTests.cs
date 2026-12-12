using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;

namespace CSweet.UnitTests;

public sealed class FinanceBriefingToolContractTests
{
    [Theory]
    [InlineData("""{"financeContacts":true}""", true)]
    [InlineData("""{"bankActivity":true,"reviewerId":"1492078f-736d-490f-b7f7-d77b71972fae"}""", false)]
    [InlineData("""{"bankActivity":true,"offset":0}""", true)]
    [InlineData("""{"bankActivity":true,"offset":100,"revision":"1492078f-736d-490f-b7f7-d77b71972fae"}""", true)]
    [InlineData("""{"bankActivity":true,"token":"invalid"}""", false)]
    [InlineData("""{"financialBriefing":true,"employeeBudgets":true}""", true)]
    [InlineData("""{"financialBriefing":true,"employeeBudgets":true,"afterAlertId":"1492078f-736d-490f-b7f7-d77b71972fae"}""", true)]
    [InlineData("""{"financialBriefing":true,"employeeBudgets":"true"}""", false)]
    [InlineData("""{"financialBriefing":true,"organizationId":"1492078f-736d-490f-b7f7-d77b71972fae"}""", false)]
    public void ValidatesPublishedCfoBriefingArguments(string json, bool valid)
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { PlatformCapabilities.FinanceProfileRead }));
        using var payload = JsonDocument.Parse(json);
        var error = Record.Exception(() => JsonSchemaValidator.Validate(payload.RootElement, tool.InputSchema));
        Assert.Equal(valid, error is null);
    }
}
