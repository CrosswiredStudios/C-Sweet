using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class DocumentDecisionToolContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongReviewPassesTheBrokerAndMapsToUnboundedText(bool structured)
    {
        var capability = structured ? ArtifactPlatformCapabilities.DecideV2 : ArtifactPlatformCapabilities.Decide;
        var tool = McpToolCatalog.Registered.Single(x => x.Capability == capability);
        var arguments = new Dictionary<string, object>
        {
            ["artifactId"] = Guid.NewGuid(), ["revisionId"] = Guid.NewGuid(), ["idempotencyKey"] = "review",
            ["comment"] = new string('x', 32000) + "\nFinal finding."
        };
        if (structured)
        {
            arguments["revisionDigest"] = new string('a', 64);
            arguments["rubricTypeKey"] = "production-review";
            arguments["disposition"] = "accepted";
            arguments["findings"] = Array.Empty<object>();
        }
        else arguments["decision"] = "accept";
        JsonSchemaValidator.Validate(JsonSerializer.SerializeToElement(arguments), tool.InputSchema);
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);
        var column = db.Model.FindEntityType(structured ? typeof(ArtifactReview) : typeof(Approval))!.FindProperty("Comment")!;
        Assert.Null(column.GetMaxLength());
        Assert.Equal("text", column.GetColumnType());
    }
}
