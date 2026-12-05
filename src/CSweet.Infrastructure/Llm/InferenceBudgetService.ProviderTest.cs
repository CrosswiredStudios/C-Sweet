using CSweet.Contracts.Llm;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    internal static async Task RequireTestCeoAsync(CSweetDbContext db, Guid org, Guid actor, CancellationToken ct)
    {
        if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, DateTimeOffset.UtcNow)
            .AnyAsync(x => x.Id == actor && x.EmployeeType == EmployeeType.Human, ct)) throw new UnauthorizedAccessException();
    }

    internal async Task<ProviderTestQuote> TestQuoteAsync(Guid org, Guid actor, Guid project, LlmProviderProfile profile,
        ModelPriceVersion price, decimal maximum, CancellationToken ct)
    {
        await using var db = Open();
        return await ReadTestQuoteAsync(db, org, actor, project, profile, price, maximum, ct);
    }

    private async Task<ProviderTestQuote> ReadTestQuoteAsync(CSweetDbContext db, Guid org, Guid actor, Guid project,
        LlmProviderProfile profile, ModelPriceVersion price, decimal maximum, CancellationToken ct)
    {
        await RequireTestCeoAsync(db, org, actor, ct);
        var company = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var allocation = await db.Workstreams.BusinessProjects().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == project, ct)
            ?? throw new ArgumentException("Choose a project in this business.");
        if (company.Status is not (OrganizationStatus.Active or OrganizationStatus.Draft) ||
            allocation.Status is WorkstreamStatus.Blocked or WorkstreamStatus.Cancelled or WorkstreamStatus.Completed)
            throw new InvalidOperationException("Choose an open business and project.");
        var now = DateTimeOffset.UtcNow;
        var businessTerms = Terms(company);
        var projectTerms = Terms(allocation);
        var rule = await EffectiveRuleAsync(db, org, actor, ct);
        var example = new AgentRunLog { OrganizationId = org, EmployeeId = actor, ProviderProfileId = profile.Id, InvocationKind = ProviderRequestTestService.Invocation };
        var fallback = await SelectLocalAsync(db, configuration, example, FallbackModelRequirements.Text, maximum, ct);
        var localName = fallback == null ? null : await db.LlmProviderProfiles.Where(x => x.Id == fallback.Profile).Select(x => x.Name).SingleAsync(ct);
        var employee = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(x => x.OrganizationId == org && x.Id == actor, ct);
        var businessAvailable = businessTerms.Amount - await ExposureAsync(db, org, businessTerms, now, ct);
        var projectAvailable = projectTerms.Amount - await ExposureAsync(db, org, projectTerms, now, ct);
        decimal? employeeAvailable = employee.InferenceBudgetUsd.HasValue
            ? employee.InferenceBudgetUsd - await ExposureAsync(db, org, Terms(employee), now, ct) : null;
        // If another request changes the route, the CEO must see the new destination before a send.
        var providerLimit = await ProviderTermsAsync(db, org, profile.Id, ct);
        var providerAvailable = providerLimit == null ? null : providerLimit.Amount - await ExposureAsync(db, org, providerLimit, now, ct);
        var paid = !(businessAvailable < maximum || projectAvailable < maximum || employeeAvailable < maximum || providerAvailable < maximum);
        var key = Digest(new { org, actor, project, Account = LocalRouteIdentity(profile), price.Id, maximum, paid, businessTerms.Revision,
            employee.InferenceBudgetRevision, ProjectRevision = projectTerms.Revision, ProviderRevision = providerLimit?.Revision, Rule = rule?.Id, Local = fallback?.Fingerprint,
            Day = now.UtcDateTime.Date, DeepSeekTestTariff.Prompt, DeepSeekTestTariff.OutputTokens });
        return new(company.Name, allocation.Name, profile.Name, price.Model, maximum, businessAvailable ?? 0, projectAvailable ?? 0, localName, key, DeepSeekTestTariff.Prompt)
        { BusinessLimit = businessTerms.Amount ?? 0, ProjectLimit = projectTerms.Amount ?? 0, EmployeeAvailable = employeeAvailable,
            BusinessHasLimit = businessTerms.Amount.HasValue, ProjectHasLimit = projectTerms.Amount.HasValue };
    }

    internal Task SetTestPlanAsync(Guid org, Guid actor, Guid projectId, LlmProviderProfile profile, ModelPriceVersion price,
        decimal max, ProviderTestPlan plan, CancellationToken ct) => ChangeAsync(org, async db =>
    {
        var quote = await ReadTestQuoteAsync(db, org, actor, projectId, profile, price, max, ct);
        if (quote.ReviewKey != plan.ReviewKey) throw new InvalidOperationException("The budget or model changed. Review the new amounts.");
        if ((!quote.BusinessHasLimit || quote.BusinessAvailable >= max) && (!quote.ProjectHasLimit || quote.ProjectAvailable >= max))
            throw new InvalidOperationException("Existing funds already cover this test.");
        var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
        var project = await ProjectAsync(db, org, projectId, ct);
        var now = DateTimeOffset.UtcNow;
        var endsAt = MonthStart(now).AddMonths(1);
        await ApplyFirstPlanAsync(db, business, project, plan.BusinessLimit, plan.ProjectLimit, endsAt, now, ct);
        db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org, ActorOrganizationUserId = actor,
            EventType = "finance.provider-test.plan-approved", EntityType = "Project", EntityId = projectId, CreatedAt = now,
            Summary = "CEO approved a first-spend budget plan.",
            MetadataJson = JsonSerializer.Serialize(new { plan.BusinessLimit, plan.ProjectLimit, endsAt, actor, price.Model, price.Id, MaximumUsd = max }) });
        await db.SaveChangesAsync(ct);
        await ResumeAsync(db, org, null, plan.BusinessLimit, now, ct);
        return true;
    }, ct);

    internal Task<bool> StartTestAsync(Guid org, Guid actor, Guid project, LlmProviderProfile profile, ModelPriceVersion price,
        decimal max, ProviderTestApproval approval, CancellationToken ct) => ChangeAsync(org, async db =>
    {
        var review = await ReadTestQuoteAsync(db, org, actor, project, profile, price, max, ct);
        if (approval.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(approval.ReviewKey)) throw new ArgumentException("Review this request first.");
        if (await db.AgentRunLogs.AsNoTracking().AnyAsync(x => x.Id == approval.RequestId, ct))
        {
            if (!await db.AgentRunLogs.AsNoTracking().AnyAsync(x => x.Id == approval.RequestId && x.OrganizationId == org && x.EmployeeId == actor &&
                x.WorkstreamId == project && x.InvocationKind == ProviderRequestTestService.Invocation && x.ProviderProfileId == profile.Id &&
                x.ConfigurationDigest == approval.ReviewKey, ct)) throw new InvalidOperationException("This request identifier is already used.");
            return false;
        }
        if (approval.ReviewKey != review.ReviewKey) throw new InvalidOperationException("The price, budget or fallback changed. Review this request again.");
        var now = DateTimeOffset.UtcNow;
        db.AgentRunLogs.Add(new AgentRunLog { Id = approval.RequestId, OrganizationId = org, EmployeeId = actor, WorkstreamId = project,
            ProviderProfileId = profile.Id, Model = price.Model, StartedAt = now, Status = "Pending", MeasurementKind = "ProviderAttempt",
            AttributionKind = "Project", InvocationKind = ProviderRequestTestService.Invocation, ConfigurationDigest = approval.ReviewKey,
            InferenceSettingsJson = JsonSerializer.Serialize(new { approval.RequestId, ApprovedBy = actor, ApprovedAt = now, MaximumUsd = max, PriceVersion = price.Id,
                InputLimit = DeepSeekTestTariff.ContextTokens, OutputLimit = DeepSeekTestTariff.OutputTokens,
                PricingSource = DeepSeekTestTariff.PricingUrl, review.Prompt, review.Fallback }) });
        return true;
    }, ct);
}
