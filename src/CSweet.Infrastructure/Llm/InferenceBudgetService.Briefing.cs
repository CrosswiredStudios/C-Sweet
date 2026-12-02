using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    public const string AttentionEvent = "com.csweet.finance.attention-required.v1";

    public async Task<FinancialBriefing> BriefingAsync(Guid org, Guid actor, Guid? alertId, CancellationToken ct, Guid? afterAlertId = null, bool includeEmployeeBudgets = true)
    {
        var budget = await ReadAsync(org, actor, ct);
        if (!includeEmployeeBudgets) budget = budget with { Scopes = budget.Scopes.Where(x => x.EmployeeId == null).ToList(),
            Proposals = budget.Proposals.Where(x => x.EmployeeId == null).ToList() };
        var now = DateTimeOffset.UtcNow;
        await using var db = Open();
        var executives = await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now)
            .Select(x => x.Id).ToListAsync(ct);
        var since = now.AddDays(-30);
        var usage = await db.AgentRunLogs.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.StartedAt >= since && x.StartedAt <= now && x.ProviderStartedAt != null)
            .GroupBy(x => x.OrganizationId)
            .Select(g => new FinancialTokenUsage(g.Sum(x => x.ReportedInputTokens ?? 0),
                g.Sum(x => x.ReportedOutputTokens ?? 0),
                g.Count(x => x.ReportedInputTokens == null || x.ReportedOutputTokens == null)))
            .SingleOrDefaultAsync(ct);
        var inbox = db.UserNotifications.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.RecipientOrganizationUserId == actor && x.Category == "InferenceBudget" &&
                x.DeduplicationKey != null && !x.DeduplicationKey.StartsWith("appointed:") && x.DismissedAt == null && (alertId == null ? x.ReadAt == null : x.Id == alertId));
        if (!alertId.HasValue && afterAlertId.HasValue)
        {
            var previous = await db.UserNotifications.AsNoTracking().Where(x => x.OrganizationId == org &&
                x.RecipientOrganizationUserId == actor && x.Category == "InferenceBudget" && x.Id == afterAlertId)
                .Select(x => new { x.Id, x.CreatedAt }).SingleOrDefaultAsync(ct);
            if (previous != null) inbox = inbox.Where(x => x.CreatedAt > previous.CreatedAt ||
                x.CreatedAt == previous.CreatedAt && x.Id.CompareTo(previous.Id) > 0);
        }
        var alerts = await inbox.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(25)
            .Select(x => new FinancialAlert(x.Id, x.Title, x.Body, x.CreatedAt)).ToListAsync(ct);
        var instructions = await db.InferenceFallbackPreferences.AsNoTracking().Where(x => x.OrganizationId == org)
            .GroupBy(x => x.EmployeeId).Select(g => g.OrderByDescending(x => x.Revision).First()).ToListAsync(ct);
        var holds = db.InferenceSpends.AsNoTracking().Where(x => x.OrganizationId == org);
        var open = await holds.Where(x => x.SettledUsd == null).GroupBy(x => x.OrganizationId)
            .Select(g => new { Count = g.Count(), Reserved = g.Sum(x => x.MaximumUsd) }).SingleOrDefaultAsync(ct);
        var closed = await holds.Where(x => x.SettledAt >= since && x.SettledAt <= now).GroupBy(x => x.OrganizationId)
            .Select(g => new { Count = g.Count(), Released = g.Sum(x => x.MaximumUsd > x.SettledUsd ? x.MaximumUsd - x.SettledUsd!.Value : 0m) })
            .SingleOrDefaultAsync(ct);
        var sample = await ReadHoldsAsync(db, org, holds, false, 0, 8, ct);
        return new(now, since, budget, executives, usage ?? new(0, 0, 0), alerts)
        {
            WaitingRequests = includeEmployeeBudgets ? (await WaitingRequestsAsync(org, actor, 0, null, ct)).Items : [],
            Charges = new(open?.Count ?? 0, open?.Reserved ?? 0m, closed?.Count ?? 0, closed?.Released ?? 0m, sample.Items),
            FallbackInstructions = instructions.Select(x => new InferenceFallbackRule(x.EmployeeId, x.Mode, x.ProviderId, x.NotifyOnSwitch, x.Revision)).ToList()
        };
    }

    internal static async Task<bool> IsFundingRejectionAsync(System.ClientModel.Primitives.PipelineResponse response, CancellationToken ct)
    {
        if (response.Status == 402) return true;
        if (response.Status is not (403 or 429)) return false;
        if (response.Headers.TryGetValue("x-ratelimit-remaining-tokens", out var remaining) && remaining == "0") return true;
        // Some providers send chunked error responses. Preserve the body for the SDK's
        // exception handling and only parse small JSON envelopes.
        if (response.Headers.TryGetValue("Content-Length", out var length) &&
            long.TryParse(length, out var bytes) && bytes > 32768) return false;
        var content = await response.BufferContentAsync(ct);
        if (content is null || content.ToMemory().Length is 0 or > 32768) return false;
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(content.ToMemory());
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == System.Text.Json.JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == System.Text.Json.JsonValueKind.String &&
                code.GetString() is "insufficient_quota" or "billing_hard_limit_reached" or "insufficient_balance";
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    internal async Task RecordProviderFundingIssueAsync(Guid receipt, Guid provider, CancellationToken ct)
    {
        await using var lookup = Open();
        var org = await lookup.AgentRunLogs.Where(x => x.Id == receipt && x.ProviderProfileId == provider)
            .Select(x => x.OrganizationId).SingleOrDefaultAsync(ct);
        if (!org.HasValue) return;
        await ChangeAsync(org.Value, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var recipient = await Officers(db, org.Value, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
                ?? await Officers(db, org.Value, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
            if (recipient != null)
                await NotifyAsync(db, org.Value, recipient.Id, $"provider-quota:{provider:N}:{now:yyyyMMdd}",
                    "The inference provider reported a funding or token limit",
                    $"Review the credit balance and token allowance on provider {provider}. A business budget increase alone may not restore service.", now, ct);
            return true;
        }, ct);
    }

    public Task<FinancialAlert> RequestFundingAsync(Guid org, Guid actor, Guid requestId, string reason, CancellationToken ct, Guid? sourceTurnId = null) =>
        ChangeAsync(org, async db =>
        {
            if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
                throw new ArgumentException("Describe the work that needs funding in up to 1,000 characters.");
            if (sourceTurnId.HasValue)
            {
                var original = await db.ChatTurns.AsNoTracking().Where(x => x.OrganizationId == org &&
                        x.TargetAgentOrganizationUserId == actor && x.Id == sourceTurnId && x.UserMessage != null)
                    .Select(x => new { x.UserMessage!.SenderOrganizationUserId, x.UserMessage.Content }).SingleOrDefaultAsync(ct);
                if (original?.SenderOrganizationUserId is not { } sender)
                    throw new UnauthorizedAccessException("The original funding request could not be verified.");
                actor = sender;
                reason = original.Content.Trim();
                if (reason.Length is 0 or > 1000) throw new ArgumentException("Funding requests must fit in 1,000 characters.");
            }
            var requester = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == actor &&
                x.OrganizationId == org && x.IsActive && x.ArchivedAt == null, ct)
                ?? throw new UnauthorizedAccessException("An active business employee is required.");
            var now = DateTimeOffset.UtcNow;
            var key = $"request:{actor:N}:{requestId:N}";
            var existing = await db.UserNotifications.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org &&
                x.Category == "InferenceBudget" && x.DeduplicationKey == key, ct);
            if (existing != null) return new FinancialAlert(existing.Id, existing.Title, existing.Body, existing.CreatedAt);
            var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
                ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Appoint a financial or executive officer to review funding requests.");
            await NotifyAsync(db, org, recipient.Id, key, "An employee requested funding",
                $"{requester.DisplayName}: {reason.Trim()}", now, ct);
            var alert = db.UserNotifications.Local.Single(x => x.OrganizationId == org && x.DeduplicationKey == key);
            return new FinancialAlert(alert.Id, alert.Title, alert.Body, alert.CreatedAt);
        }, ct);
}
