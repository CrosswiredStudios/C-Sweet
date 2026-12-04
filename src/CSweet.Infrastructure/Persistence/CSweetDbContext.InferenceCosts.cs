using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Persistence;

public sealed partial class CSweetDbContext
{
    private bool HasCompletedInferenceReceipts() => ChangeTracker.Entries<AgentRunLog>().Any(e =>
        e.State is EntityState.Added or EntityState.Modified && e.Entity.Status == "Completed" &&
        e.Entity.OrganizationId.HasValue && (e.Entity.FallbackPreferenceId.HasValue || e.Entity.ReportedInputTokens.HasValue && e.Entity.ReportedOutputTokens.HasValue));

    private async Task SettleInferenceAttemptAsync(AgentRunLog call, CancellationToken ct)
    {
        if (call.OrganizationId is not Guid org) return;
        await InferenceBudgetService.LockBusinessAsync(this, org, ct);
        var hold = await InferenceSpends.Where(x => x.OrganizationId == org && x.RunLogId == call.Id)
            .OrderByDescending(x => x.Attempt).FirstOrDefaultAsync(ct);
        if (hold == null) return;
        await Entry(hold).ReloadAsync(ct);
        await InferenceBudgetService.SettleRetainedAsync(this, hold, call, ct);
    }

    private async Task CaptureInferenceCostsAsync(CancellationToken ct)
    {
        if (ChangeTracker.Entries<CSweet.Domain.Core.InferenceSupplierReceipt>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Supplier usage receipts are append-only.");
        if (ChangeTracker.Entries<ModelPriceVersion>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Historical model prices are append-only.");
        foreach (var entry in ChangeTracker.Entries<AgentRunLog>().Where(e => e.State is EntityState.Added or EntityState.Modified)
            .OrderBy(e => e.Entity.OrganizationId).ThenBy(e => e.Entity.Id).ToArray())
        {
            var call = entry.Entity;
            if (call.InvocationKind == "llm-queue" || call.MeasurementKind == "Queue" ||
                (call.ProviderStartedAt is null && call.MeasurementKind != "Legacy")) continue;
            // Several writers merge a detached telemetry update. The original receipt owns its rate.
            var captured = entry.State == EntityState.Modified && entry.Property(x => x.PricingCaptured).OriginalValue;
            if (captured)
            {
                call.Model ??= entry.Property(x => x.Model).OriginalValue;
                call.ProviderProfileId = entry.Property(x => x.ProviderProfileId).OriginalValue;
                call.StartedAt = entry.Property(x => x.StartedAt).OriginalValue;
                call.ProviderStartedAt = entry.Property(x => x.ProviderStartedAt).OriginalValue ?? call.ProviderStartedAt;
                // A replay may complete an incomplete receipt. Preserve measurements already
                // recorded on a finished call, including reported zeroes.
                if (entry.Property(x => x.CompletedAt).OriginalValue is { } completed)
                {
                    call.CompletedAt = completed;
                    call.Model = entry.Property(x => x.Model).OriginalValue ?? call.Model;
                    call.ReportedInputTokens = entry.Property(x => x.ReportedInputTokens).OriginalValue ?? call.ReportedInputTokens;
                    call.ReportedOutputTokens = entry.Property(x => x.ReportedOutputTokens).OriginalValue ?? call.ReportedOutputTokens;
                    call.TokenInputCount = entry.Property(x => x.TokenInputCount).OriginalValue ?? call.TokenInputCount;
                    call.TokenOutputCount = entry.Property(x => x.TokenOutputCount).OriginalValue ?? call.TokenOutputCount;
                    call.TokenCachedInputCount = entry.Property(x => x.TokenCachedInputCount).OriginalValue ?? call.TokenCachedInputCount;
                    call.TokenReasoningCount = entry.Property(x => x.TokenReasoningCount).OriginalValue ?? call.TokenReasoningCount;
                }
            }
            if (call.Status == "Completed" && call.CompletedAt.HasValue &&
                call.ReportedInputTokens.HasValue && call.ReportedOutputTokens.HasValue)
                await SettleInferenceAttemptAsync(call, ct);
            if (call.FallbackPreferenceId.HasValue && call.Status == "Completed" && call.CompletedAt.HasValue &&
                (entry.State == EntityState.Added || entry.Property(x => x.CompletedAt).OriginalValue == null))
                await InferenceBudgetService.RecordSuccessfulLocalAsync(this, call, ct);
            var resolvedModel = captured && entry.Property(x => x.Model).IsModified && entry.Property(x => x.CompletedAt).OriginalValue is null;
            // Employee telemetry can begin before admission. On completion use the physical
            // attempt that supplied the usage, just as settlement does. Older retries retain their own holds.
            var completing = captured && call.CompletedAt.HasValue && entry.Property(x => x.CompletedAt).OriginalValue == null;
            ModelPriceVersion? reservedPrice = null;
            if (call.OrganizationId.HasValue && !call.FallbackFromReceiptId.HasValue && (!captured || completing || resolvedModel))
                reservedPrice = await (from hold in InferenceSpends.AsNoTracking()
                    join price in ModelPrices.AsNoTracking() on hold.PriceVersionId equals price.Id
                    where hold.RunLogId == call.Id && hold.OrganizationId == call.OrganizationId
                    orderby hold.Attempt descending select price).FirstOrDefaultAsync(ct);
            if (captured)
            {
                call.PricingCaptured = true;
                call.PricingProvider = entry.Property(x => x.PricingProvider).OriginalValue;
                call.ModelPriceVersionId = entry.Property(x => x.ModelPriceVersionId).OriginalValue;
                call.EstimatedCostLowUsd = entry.Property(x => x.EstimatedCostLowUsd).OriginalValue;
                call.EstimatedCostHighUsd = entry.Property(x => x.EstimatedCostHighUsd).OriginalValue;
                if (reservedPrice == null && !resolvedModel && !entry.Property(x => x.ReportedInputTokens).IsModified && !entry.Property(x => x.ReportedOutputTokens).IsModified &&
                    !entry.Property(x => x.TokenInputCount).IsModified && !entry.Property(x => x.TokenOutputCount).IsModified &&
                    !entry.Property(x => x.TokenCachedInputCount).IsModified && !entry.Property(x => x.TokenReasoningCount).IsModified) continue;
            }
            if (call.FallbackPreferenceId.HasValue && call.FallbackFromReceiptId.HasValue)
            {
                call.PricingCaptured = true;
                call.PricingProvider = "verified-local";
                call.EstimatedCostLowUsd = call.EstimatedCostHighUsd = 0m;
                continue;
            }
            ModelPriceVersion? version = null;
            if (reservedPrice != null || !captured || resolvedModel)
            {
                if (!captured)
                {
                    var profile = await LlmProviderProfiles.FindAsync([call.ProviderProfileId], ct);
                    call.PricingProvider = profile != null && InferenceChargeRoute.IsLocalPreset(profile.ProviderType, profile.BaseUrl)
                        ? "verified-local" : ModelsDevCatalog.Resolve(profile?.BaseUrl);
                    if (string.IsNullOrWhiteSpace(call.Model) && !string.IsNullOrWhiteSpace(profile?.DefaultChatModel))
                        call.Model = profile.DefaultChatModel;
                }
                var provider = call.PricingProvider;
                var at = call.ProviderStartedAt ?? call.StartedAt;
                version = reservedPrice;
                if (version == null && call.InvocationKind != ProviderRequestTestService.Invocation && provider is not null && call.Model is not null)
                    version = await ModelPrices.AsNoTracking().Where(x => x.Provider == provider && x.Model == call.Model && x.ObservedAt <= at)
                        .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct);
                call.ModelPriceVersionId = version?.Id;
                call.PricingCaptured = true;
            }
            else if (call.ModelPriceVersionId is Guid id)
                version = await ModelPrices.FindAsync([id], ct);
            (call.EstimatedCostLowUsd, call.EstimatedCostHighUsd) = call.PricingProvider == "verified-local" && reservedPrice == null
                ? (0m, 0m) : ModelsDevTariff.Read(version?.TariffJson)?.Estimate(call) ?? default;
        }
    }
}
