using System.Text;
using CSweet.Api.Auth;
using CSweet.Application.Analytics;
using CSweet.Contracts.Analytics;
using CSweet.Infrastructure.Analytics;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Analytics;

public static class WorkEfficiencyEndpoints
{
    public static IEndpointRouteBuilder MapWorkEfficiencyEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/organizations/{organizationId:guid}/analytics/efficiency");
        group.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User.GetApplicationUserId();
            if (!user.HasValue) return Results.Unauthorized();
            var organizationId = Guid.Parse(context.HttpContext.Request.RouteValues["organizationId"]!.ToString()!);
            var db = context.HttpContext.RequestServices.GetRequiredService<CSweetDbContext>();
            if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == organizationId &&
                    x.ApplicationUserId == user && x.IsActive && x.EmployeeType == EmployeeType.Human &&
                    (x.PermissionLevel == OrganizationPermissionLevel.Owner || x.PermissionLevel == OrganizationPermissionLevel.Manager),
                    context.HttpContext.RequestAborted)) return Results.Forbid();
            try { return await next(context); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        });
        group.MapGet("", async (Guid organizationId, DateTimeOffset? from, DateTimeOffset? to,
            IWorkEfficiencyService service, CancellationToken ct) => Results.Ok(await service.GetAsync(organizationId, from, to, ct)));
        group.MapGet("/activity", async (Guid organizationId, Guid? workItemId, Guid? workstreamId, int? offset,
            int? limit, bool? subtree, DateTimeOffset? from, DateTimeOffset? to, IWorkEfficiencyService service, CancellationToken ct) =>
            Results.Ok(await service.GetActivityAsync(organizationId, workItemId, workstreamId, offset ?? 0, limit ?? 50, ct, subtree, from, to)));
        group.MapGet("/price-receipts", async (Guid organizationId, Guid? employeeId, Guid? callId, Guid? jobId, Guid? trialId, int? offset,
            DateTimeOffset? from, DateTimeOffset? to, CSweetDbContext db, CancellationToken ct) =>
        {
            if (offset < 0 || from >= to) return Results.BadRequest();
            var calls = db.AgentRunLogs.AsNoTracking().ProviderCalls().Where(x => x.OrganizationId == organizationId &&
                (!trialId.HasValue || x.BenchmarkTrialId == trialId) && (!employeeId.HasValue || x.EmployeeId == employeeId) && (!callId.HasValue || x.Id == callId) &&
                (!jobId.HasValue || x.AgentWorkItemId == jobId) && (!from.HasValue || x.StartedAt >= from) && (!to.HasValue || x.StartedAt < to));
            var page = await (from call in calls
                join price in db.ModelPrices on call.ModelPriceVersionId equals price.Id into versions
                from version in versions.DefaultIfEmpty()
                orderby call.StartedAt descending, call.Id
                select new InferencePriceReceipt(call.Id, call.ProviderStartedAt ?? call.StartedAt, call.ProviderProfileId,
                    call.Model, call.EmployeeId, db.CoreOrganizationUsers.Where(x => x.OrganizationId == organizationId && x.Id == call.EmployeeId).Select(x => x.DisplayName).FirstOrDefault(),
                    call.WorkstreamId, db.Workstreams.Where(x => x.OrganizationId == organizationId && x.Id == call.WorkstreamId).Select(x => x.Name).FirstOrDefault(),
                    call.WorkItemId, db.CoreWorkTasks.Where(x => x.OrganizationId == organizationId && x.Id == call.WorkItemId).Select(x => x.Title).FirstOrDefault()
                        ?? (call.InvocationKind == CSweet.Infrastructure.Llm.ProviderRequestTestService.Invocation ? "Provider test" : null),
                    call.ReportedInputTokens ?? call.TokenInputCount, call.ReportedOutputTokens ?? call.TokenOutputCount, call.TokenCachedInputCount, call.TokenReasoningCount,
                    call.EstimatedCostLowUsd, call.EstimatedCostHighUsd, call.ModelPriceVersionId,
                    call.PricingProvider, version == null ? null : version.ObservedAt, version == null ? null : version.TariffJson, call.Status)
                    { FallbackFromReceiptId = call.FallbackFromReceiptId, FallbackPreferenceId = call.FallbackPreferenceId,
                        ProviderName = db.LlmProviderProfiles.Where(x => x.Id == call.ProviderProfileId).Select(x => x.Name).FirstOrDefault(),
                        IsCeoProviderTest = call.InvocationKind == CSweet.Infrastructure.Llm.ProviderRequestTestService.Invocation,
                        LocalForThisJob = call.FallbackPreferenceId != null && db.InferenceRequestDecisions.Any(x => x.OrganizationId == organizationId && x.Id == call.FallbackPreferenceId && x.Mode == "Local") })
                .Skip(offset ?? 0).Take(51).ToListAsync(ct);
            var ids = page.Select(x => x.CallId).ToArray();
            var attempts = await db.InferenceSpends.AsNoTracking().Where(x => x.OrganizationId == organizationId && ids.Contains(x.RunLogId))
                .OrderBy(x => x.Attempt).Select(x => new { x.RunLogId, Charge = new ProviderAttemptCharge(x.Attempt, x.MaximumUsd, x.SettledUsd, x.SettlementSource, x.PriceVersionId, x.OneTimeDecisionId)
                    { SupplierReference = db.InferenceSupplierReceipts.Where(r => r.OrganizationId == organizationId && r.Id == x.Id).Select(r => r.SupplierReference).FirstOrDefault() } }).ToListAsync(ct);
            var charges = attempts.ToLookup(x => x.RunLogId, x => x.Charge);
            return Results.Ok(page.Select(receipt => receipt with
            {
                Charges = charges[receipt.CallId].ToList(),
                BaseRates = receipt.RateObservedAt is { } observed
                    ? CSweet.Infrastructure.Llm.ModelsDevTariff.Read(receipt.TariffJson)?.Preview(observed) : null
            }));
        });
        group.MapGet("/export", async (Guid organizationId, DateTimeOffset? from, DateTimeOffset? to,
            IWorkEfficiencyService service, CancellationToken ct) =>
        {
            var report = await service.GetAsync(organizationId, from, to, ct);
            var csv = new StringBuilder("Kind,Title,Status,Direct tokens,Total tokens,Model calls,Reported calls,Legacy calls,Lifetime lead time ms,Lifetime cycle time ms,Lifetime elapsed time ms,Direct active agent ms,Total active agent ms,Timing coverage,Attribution coverage,Timing state,Window from UTC,Window to UTC,Partial,Pending calls,Unknown usage calls,Input reported calls,Output reported calls,Direct estimated USD low,Direct estimated USD high,Total estimated USD low,Total estimated USD high,Unpriced calls\r\n");
            foreach (var r in report.Projects.Concat(report.WorkItems))
                csv.AppendLine($"{r.Kind},{Csv(r.Title)},{r.Status},{ReportedTokens(r.Direct)},{ReportedTokens(r.Total)},{r.Total.ModelCalls},{r.Total.FullyReportedCalls},{r.Total.LegacyCalls},{r.Lifecycle.LeadTimeMs},{r.Lifecycle.CycleTimeMs},{r.Lifecycle.ElapsedTimeMs},{r.Direct.ActiveAgentTimeMs},{r.Total.ActiveAgentTimeMs},{r.TimingCoverage},{r.AttributionCoverage},{r.Lifecycle.TimingState},{report.From:O},{report.To:O},{report.Truncated},{r.Total.PendingCalls},{r.Total.UnknownUsageCalls},{r.Total.InputReportedCalls},{r.Total.OutputReportedCalls},{ExportCost(r.Direct.Cost)},{ExportCost(r.Total.Cost)},{r.Total.Cost.UnpricedCalls}");
            return Results.File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", "work-efficiency.csv");
        });
        return routes;
    }

    internal static string ExportCost(InferenceCostSummary cost) => cost.PricedCalls == 0 ? "," :
        FormattableString.Invariant($"{cost.LowUsd},{cost.HighUsd}");

    private static long? ReportedTokens(CSweet.Contracts.Analytics.EfficiencyUsage usage) =>
        usage.InputReportedCalls + usage.OutputReportedCalls > 0 ? usage.TotalTokens : null;

    internal static string Csv(string value) => "\"" + (value.Length > 0 && "=+-@\t\r".Contains(value[0]) ? "'" : "") + value.Replace("\"", "\"\"") + "\"";
}
