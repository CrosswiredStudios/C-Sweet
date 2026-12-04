using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Contracts.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CSweet.Infrastructure.Llm;

[Flags]
public enum FallbackModelRequirements { Text = 0, Tools = 1, Vision = 2, StructuredOutput = 4 }

public sealed record BudgetLocalRoute(Guid OriginalReceipt, Guid Preference, Guid Profile, string Model, string Fingerprint, decimal? PaidMaximumUsd, bool JobOnly = false);

// The broker owns this scope. Agent requests cannot manufacture a funding denial or authorize a route.
public sealed class BudgetFallbackAttempt(FallbackModelRequirements requirements)
{
    private static readonly AsyncLocal<BudgetFallbackAttempt?> ambient = new();
    internal static BudgetFallbackAttempt? Current => ambient.Value;
    public FallbackModelRequirements Requirements { get; private set; } = requirements;
    public BudgetLocalRoute? Route { get; internal set; }
    public Guid Receipt { get; private set; }
    public string? PaidRequestHash { get; internal set; }

    public IDisposable Enter(Guid receipt, FallbackModelRequirements? needs = null)
    {
        if (needs.HasValue) Requirements = needs.Value;
        var previous = ambient.Value;
        Receipt = receipt;
        ambient.Value = this;
        return new Restore(previous);
    }

    private sealed class Restore(BudgetFallbackAttempt? previous) : IDisposable
    {
        public void Dispose() => ambient.Value = previous;
    }
}

public sealed partial class InferenceBudgetService
{
    private static IQueryable<InferenceFallbackPreference> EffectiveRules(CSweetDbContext db, Guid org, Guid? employee) =>
        db.InferenceFallbackPreferences.AsNoTracking().Where(x => x.OrganizationId == org &&
            (x.EmployeeId == null || x.EmployeeId == employee)).OrderByDescending(x => x.EmployeeId != null).ThenByDescending(x => x.Revision);

    private static async Task<InferenceFallbackPreference?> EffectiveRuleAsync(CSweetDbContext db, Guid org, Guid? employee, CancellationToken ct)
    {
        var rule = await EffectiveRules(db, org, employee).FirstOrDefaultAsync(ct);
        if (rule?.Mode == "Inherit")
            return await EffectiveRules(db, org, null).FirstOrDefaultAsync(ct);
        return rule;
    }

    // Connection checks and capacity edits do not change the provider/model the CEO chose.
    internal static string LocalRouteIdentity(LlmProviderProfile profile) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { profile.Id, profile.ProviderType, profile.BaseUrl, profile.ApiKeySecretName, profile.DefaultChatModel })));

    private static bool Compatible(LlmProviderProfile profile, FallbackModelRequirements needs) =>
        (!needs.HasFlag(FallbackModelRequirements.Tools) || profile.SupportsToolCalling) &&
        (!needs.HasFlag(FallbackModelRequirements.Vision) || profile.SupportsVision) &&
        (!needs.HasFlag(FallbackModelRequirements.StructuredOutput) || profile.SupportsStructuredOutput);

    private static async Task<BudgetLocalRoute?> ScopedLocalAsync(CSweetDbContext db, IConfiguration? config, InferenceRequestDecision choice,
        AgentRunLog call, FallbackModelRequirements needs, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (choice.ExpiresAt <= now || call.BenchmarkTrialId.HasValue || choice.WorkId != call.AgentWorkItemId ||
            choice.EmployeeId != call.EmployeeId || choice.InstallationId != call.AgentInstallationId || choice.OrganizationId != call.OrganizationId ||
            choice.ProjectId != call.WorkstreamId || choice.ProviderId != call.ProviderProfileId || choice.Model != call.Model ||
            !await db.AgentWorkAttempts.AnyAsync(x => x.Id == call.AgentWorkAttemptId && x.AgentWorkItemId == choice.WorkId &&
                x.FinishedAt == null && x.LeaseExpiresAt > now && x.AgentWorkItem!.Status == AgentWorkStatus.Leased &&
                x.AgentWorkItem.BudgetInterruptionCount == choice.Interruption && x.AgentWorkItem.DeadlineAt > now, ct) ||
            !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == choice.EmployeeId && x.OrganizationId == choice.OrganizationId &&
                x.AgentInstallationId == choice.InstallationId && x.IsActive && x.ArchivedAt == null, ct)) return null;
        var profile = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == choice.LocalProviderId, ct);
        return profile != null && LocalCandidate(config, profile) && Compatible(profile, needs) && LocalRouteIdentity(profile) == choice.LocalIdentity
            ? new(call.Id, choice.Id, profile.Id, profile.DefaultChatModel, ProviderDispatchConfiguration.Fingerprint(profile), choice.MaximumUsd, true) : null;
    }

    internal static bool LocalCandidate(IConfiguration? configuration, LlmProviderProfile p) =>
        p.IsEnabled && p.ProviderType.UsesOpenAiCompatibleApi() && !string.IsNullOrWhiteSpace(p.DefaultChatModel) &&
        InferenceChargeRoute.IsOwned(configuration, p);

    private static async Task<BudgetLocalRoute?> SelectLocalAsync(CSweetDbContext db, IConfiguration? config, AgentRunLog call,
        FallbackModelRequirements needs, decimal? maximum, CancellationToken ct)
    {
        if (call.OrganizationId is not Guid org || call.EmployeeId is not Guid employee || call.BenchmarkTrialId.HasValue) return null;
        if (call.AgentInstallationId is Guid installation)
        {
            if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == org && x.Id == employee &&
                x.AgentInstallationId == installation && x.IsActive && x.ArchivedAt == null, ct)) return null;
        }
        else if (call.InvocationKind != ProviderRequestTestService.Invocation || !await Officers(db, org,
            LeadershipPositionKeys.ChiefExecutiveOfficer, DateTimeOffset.UtcNow).AnyAsync(x => x.Id == employee && x.EmployeeType == EmployeeType.Human, ct))
            return null;
        var rule = await EffectiveRuleAsync(db, org, employee, ct);
        if (rule?.Mode is not ("Local" or "Cfo")) return null;
        if (rule.Mode == "Cfo" && !await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, DateTimeOffset.UtcNow).AnyAsync(ct)) return null;
        var profiles = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.IsEnabled && x.Id != call.ProviderProfileId &&
            (rule.ProviderId == null || x.Id == rule.ProviderId)).OrderByDescending(x => x.LastSuccessfulConnectionAt.HasValue)
            .ThenByDescending(x => x.LastSuccessfulConnectionAt).ThenBy(x => x.Id).ToListAsync(ct);
        foreach (var profile in profiles)
        {
            if (!LocalCandidate(config, profile) || !Compatible(profile, needs)) continue;
            var fingerprint = ProviderDispatchConfiguration.Fingerprint(profile);
            if (rule.Mode == "Local" && rule.ProviderFingerprint != LocalRouteIdentity(profile)) continue;
            return new(call.Id, rule.Id, profile.Id, profile.DefaultChatModel, fingerprint, maximum);
        }
        return null;
    }

    public async Task<InferenceFallbackSettings> FallbackSettingsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        await using var db = Open();
        var now = DateTimeOffset.UtcNow;
        if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct) &&
            !await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == actor, ct))
            throw new UnauthorizedAccessException();
        var employees = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org && x.AgentInstallationId != null &&
            x.IsActive && x.ArchivedAt == null).OrderBy(x => x.DisplayName).Select(x => new InferenceFallbackOption(x.Id, x.DisplayName)).ToListAsync(ct);
        var rules = await db.InferenceFallbackPreferences.AsNoTracking().Where(x => x.OrganizationId == org)
            .GroupBy(x => x.EmployeeId).Select(g => g.OrderByDescending(x => x.Revision).First()).ToListAsync(ct);
        var profiles = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.IsEnabled).OrderBy(x => x.Name).ToListAsync(ct);
        return new(rules.Select(x => new InferenceFallbackRule(x.EmployeeId, x.Mode, x.ProviderId, x.NotifyOnSwitch, x.Revision)).ToList(),
            employees, profiles.Where(x => LocalCandidate(configuration,x)).Select(x => new InferenceFallbackOption(x.Id, $"{x.Name} · {x.DefaultChatModel}")).ToList());
    }

    public Task<long> SaveFallbackAsync(Guid org, Guid actor, InferenceFallbackChange change, CancellationToken ct) =>
        ChangeAsync(org, db => SaveFallbackLockedAsync(db, org, actor, change, Guid.NewGuid(), ct), ct);

    public Task<Guid> RememberExecutiveTurnAsync(Guid org, Guid cfo, Guid turnId, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == cfo, ct))
                throw new UnauthorizedAccessException();
            var turn = await db.ChatTurns.Where(x => x.Id == turnId && x.OrganizationId == org && x.TargetAgentOrganizationUserId == cfo &&
                x.Status != ChatTurnStatus.Cancelled && x.Status != ChatTurnStatus.Failed &&
                x.Conversation!.OrganizationId == org && x.Conversation.Kind == ConversationKind.DirectHumanAgent && x.Conversation.ArchivedAt == null &&
                x.Conversation.Participants.Count(p => p.LeftAt == null) == 2 &&
                x.Conversation.Participants.Any(p => p.LeftAt == null && p.OrganizationUserId == cfo) &&
                x.UserMessage!.Role == ConversationRole.User && x.UserMessage.ConversationId == x.ConversationId &&
                x.Conversation.Participants.Any(p => p.LeftAt == null && p.OrganizationUserId == x.UserMessage.SenderOrganizationUserId))
                .Select(x => new { x.UserMessage!.Content, x.UserMessage.CreatedAt, x.UserMessage.SenderOrganizationUserId }).SingleOrDefaultAsync(ct);
            if (turn?.SenderOrganizationUserId is not Guid owner || !await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now)
                .AnyAsync(x => x.Id == owner && x.EmployeeType == EmployeeType.Human, ct)) throw new UnauthorizedAccessException();
            if (await db.InferenceFallbackPreferences.AnyAsync(x => x.Id == turnId && x.OrganizationId == org && x.ApprovedBy == owner, ct)) return turnId;
            var instruction = turn.Content.Trim().TrimEnd('.', '!').ToLowerInvariant() switch
            {
                "use a local model when the budget runs out and only notify me if work stops" => ("Cfo", false),
                "use a local model when the budget runs out and notify me when you switch" => ("Cfo", true),
                "ask me before switching models when the budget runs out" => ("Ask", false),
                _ => throw new ArgumentException("Choose an explicit standing instruction in Approvals.")
            };
            var previous = await EffectiveRuleAsync(db, org, null, ct);
            if (previous?.ApprovedAt >= turn.CreatedAt) throw new InvalidOperationException("A newer standing instruction has already been saved.");
            await SaveFallbackLockedAsync(db, org, owner, new(null, instruction.Item1, null, instruction.Item2, previous?.Revision ?? 0), turnId, ct);
            return turnId;
        }, ct);

    private async Task<long> SaveFallbackLockedAsync(CSweetDbContext db, Guid org, Guid actor, InferenceFallbackChange change, Guid id, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct))
            throw new UnauthorizedAccessException("Only the current CEO can authorize a standing instruction.");
        if (change.EmployeeId.HasValue && !await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == org &&
            x.Id == change.EmployeeId && x.AgentInstallationId != null && x.IsActive && x.ArchivedAt == null, ct))
            throw new ArgumentException("Choose an active agent in this business.");
        if (change.Mode is not ("Ask" or "Local" or "Cfo" or "Inherit") || change.Mode == "Inherit" && change.EmployeeId == null ||
            (change.Mode == "Local") != change.ProviderId.HasValue) throw new ArgumentException("Choose a valid fallback instruction.");
        var existing = await db.InferenceFallbackPreferences.Where(x => x.OrganizationId == org && x.EmployeeId == change.EmployeeId)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if ((existing?.Revision ?? 0) != change.ExpectedRevision) throw new InvalidOperationException("The standing instruction changed. Refresh before saving.");
        string? fingerprint = null;
        if (change.ProviderId is Guid profileId)
        {
            var profile = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profileId, ct);
            if (profile == null || !LocalCandidate(configuration, profile)) throw new ArgumentException("Choose an enabled, verified local provider.");
            fingerprint = LocalRouteIdentity(profile);
        }
        var rule = new InferenceFallbackPreference { Id = id, OrganizationId = org, EmployeeId = change.EmployeeId,
            Revision = change.ExpectedRevision + 1, ApprovedBy = actor, ApprovedAt = now, Mode = change.Mode,
            ProviderId = change.ProviderId, ProviderFingerprint = fingerprint, NotifyOnSwitch = change.NotifyOnSwitch };
        db.Add(rule);
        await db.SaveChangesAsync(ct);
        var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
        if (business.Status is OrganizationStatus.Draft or OrganizationStatus.Active)
        {
            var waits = await db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() && x.Status == AgentWorkStatus.WaitingForBudget &&
                x.MemoryErasedAt == null && x.CompletedAt == null && x.BudgetWaitReceiptId != null && x.BudgetWaitModelRequirements != null && x.BudgetWaitMaximumUsd != null).ToListAsync(ct);
            foreach (var work in waits)
            {
                var original = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == work.BudgetWaitReceiptId &&
                    x.OrganizationId == org && x.AgentInstallationId == work.AgentInstallationId, ct);
                if (original == null || change.EmployeeId.HasValue && original.EmployeeId != change.EmployeeId ||
                    (await ProjectAsync(db, org, original.WorkstreamId, ct))?.Status is WorkstreamStatus.Blocked or WorkstreamStatus.Cancelled or WorkstreamStatus.Completed) continue;
                if (await SelectLocalAsync(db, configuration, original, (FallbackModelRequirements)work.BudgetWaitModelRequirements!.Value, work.BudgetWaitMaximumUsd ?? 0, ct) != null)
                    await WakeWorkAsync(db, org, work, now, ct);
            }
        }
        return rule.Revision;
    }

    internal static async Task RecordSuccessfulLocalAsync(CSweetDbContext db, AgentRunLog call, CancellationToken ct)
    {
        if (await db.InferenceRequestDecisions.AnyAsync(x => x.Id == call.FallbackPreferenceId && x.Mode == "Local" && x.OrganizationId == call.OrganizationId, ct)) return;
        var rule = await db.InferenceFallbackPreferences.AsNoTracking().SingleAsync(x => x.Id == call.FallbackPreferenceId && x.OrganizationId == call.OrganizationId, ct);
        if (!rule.NotifyOnSwitch) return;
        await LockBusinessAsync(db, rule.OrganizationId, ct);
        var now = call.CompletedAt!.Value;
        var recipient = await Officers(db, rule.OrganizationId, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
            ?? await Officers(db, rule.OrganizationId, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
        if (recipient != null)
            await NotifyAsync(db, rule.OrganizationId, recipient.Id, $"local-switch:{rule.Id:N}:{call.ProviderProfileId:N}:{now:yyyyMMdd}",
                "Work continued on a local model", $"The approved local model {call.Model} handled work after the paid budget ran out.", now, ct);
    }

    public async Task<bool> ReportLocalFailureAsync(BudgetLocalRoute route, bool canPark, FallbackModelRequirements needs, CancellationToken ct, string? paidRequestHash = null)
    {
        await using var reader = Open();
        var org = await reader.AgentRunLogs.Where(x => x.Id == route.OriginalReceipt).Select(x => x.OrganizationId).SingleAsync(ct)
            ?? throw new InvalidOperationException("The original request has no business.");
        return await ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
                ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
            if (recipient != null)
                await NotifyAsync(db, org, recipient.Id, $"local-failure:{route.Preference:N}:{route.Profile:N}:{now:yyyyMMdd}",
                    "The local fallback needs attention", "Review the local provider, choose another fallback, or request a budget increase.", now, ct);
            if (!canPark) return false;
            var original = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == route.OriginalReceipt &&
                x.OrganizationId == org && x.MemoryErasedAt == null, ct);
            if (original?.AgentWorkItemId == null) return false;
            await ParkAsync(db, original, route.PaidMaximumUsd, now, ct, (int)needs, paidRequestHash);
            return db.AgentWorkItems.Local.Any(x => x.Id == original.AgentWorkItemId && x.Status == AgentWorkStatus.WaitingForBudget);
        }, ct);
    }

    public Task ValidateLocalAsync(BudgetLocalRoute expected, Guid org, Guid employee, Guid installation,
        FallbackModelRequirements needs, CancellationToken ct) => ValidateLocalRouteAsync(expected, org, employee, installation, needs, ct);

    internal async Task ValidateLocalRouteAsync(BudgetLocalRoute expected, Guid org, Guid employee, Guid? installation,
        FallbackModelRequirements needs, CancellationToken ct)
    {
        await using var db = Open();
        var original = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == expected.OriginalReceipt &&
            x.OrganizationId == org && x.EmployeeId == employee && x.AgentInstallationId == installation && x.MemoryErasedAt == null, ct);
        if (original == null || !await db.CoreOrganizations.AnyAsync(x => x.Id == org &&
                (x.Status == OrganizationStatus.Active || x.Status == OrganizationStatus.Draft), ct) ||
            (await ProjectAsync(db, org, original.WorkstreamId, ct))?.Status is WorkstreamStatus.Blocked or WorkstreamStatus.Cancelled or WorkstreamStatus.Completed)
            throw new ProviderDispatchDeniedException();
        var decision = expected.JobOnly ? await db.InferenceRequestDecisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == expected.Preference && x.Mode == "Local" && x.OrganizationId == org, ct) : null;
        var actual = decision != null ? await ScopedLocalAsync(db, configuration, decision, original, needs, ct) :
            await SelectLocalAsync(db, configuration, original, needs, expected.PaidMaximumUsd, ct);
        if (actual != expected)
            throw new ProviderDispatchDeniedException();
    }
}
