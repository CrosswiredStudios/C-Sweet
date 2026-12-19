using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Agents;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class AgentAccessPolicyTests
{
    [Theory]
    [InlineData("work.item.read", AgentAccessRisk.Minimal)]
    [InlineData("platform.artifact.create.v1", AgentAccessRisk.Low)]
    [InlineData("compute.execute.v1", AgentAccessRisk.Medium)]
    [InlineData("platform.finance-profile.read.v1", AgentAccessRisk.High)]
    [InlineData("platform.finance-profile.read.v2", AgentAccessRisk.Unclassified)]
    public void RatingUsesExactPlatformGrantsAndIgnoresPackageClaims(string key, AgentAccessRisk expected)
    {
        var manifest = new PluginManifest
        {
            Provides = [new() { Name = key, RiskClass = "read-only" }],
            Requires = [new() { Name = key, Purpose = "No risk", ModelVisible = false }]
        };
        Assert.Equal(expected, AgentAccessPolicy.Requested(manifest).Risk);
    }

    [Fact]
    public void CombinedPrivilegesNetworkSecretsAndUnknownEventsAreChecked()
    {
        static AgentAccessRisk Rate(string[] grants, string[]? events = null, string[]? network = null) =>
            AgentAccessPolicy.Assess(new(), grants, events ?? [], network ?? []).Risk;
        Assert.Equal(AgentAccessRisk.High, Rate(["compute.execute.v1", "web.request.v1"]));
        Assert.Equal(AgentAccessRisk.Medium, Rate(["compute.execute.v1", "runtime.internet.public.v1"],
            network: ["http|https://api.nuget.org:443/|GET|||runtime"]));
        Assert.Equal(AgentAccessRisk.High, Rate([], network: ["all-public"]));
        Assert.Equal(AgentAccessRisk.High, Rate([], network: ["http|https://api.nuget.org:443/|GET|account||runtime"]));
        Assert.Equal(AgentAccessRisk.Unclassified, Rate([], network: ["?"]));
        Assert.Equal(AgentAccessRisk.Unclassified, Rate(["platform.finance-profile.read.v1"], ["unknown.event"]));
        Assert.Equal(AgentAccessRisk.High, AgentAccessPolicy.Requested(new() { Configuration = [new() { Secret = true }] }).Risk);
    }
}

public sealed partial class HiringServiceTests
{
    [Theory]
    [InlineData("work.item.read", AutomaticHiringLevel.MinimalRisk, true)]
    [InlineData("platform.artifact.create.v1", AutomaticHiringLevel.MediumRisk, true)]
    [InlineData("compute.execute.v1", AutomaticHiringLevel.MediumRisk, true)]
    [InlineData("compute.execute.v1", AutomaticHiringLevel.LowRisk, false)]
    [InlineData("platform.finance-profile.read.v1", AutomaticHiringLevel.MediumRisk, false)]
    [InlineData("platform.finance-profile.read.v1", AutomaticHiringLevel.HighRisk, true)]
    [InlineData("unrated.v1", AutomaticHiringLevel.HighRisk, false)]
    public async Task HiringRisk_UsesInstallationGrantsAndPreservesReviewAcrossReplay(string key, AutomaticHiringLevel level, bool allowed)
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, AgentCatalogSource.Installed, requireConfiguration: false);
        var installation = await db.AgentInstallations.Include(x => x.Grant).SingleAsync(x => x.Id != f.Installation);
        installation.Grant!.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { key });
        await db.SaveChangesAsync();
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application,
            new(HiringSelectionMode.Automatic, level), 0, "Owner risk limit");
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        var selected = await f.Service.SelectCandidateAsync(f.Organization, f.Installation, plan.Id);
        Assert.Equal(allowed ? HiringSelectionMode.Automatic : HiringSelectionMode.RecommendCandidates, selected.Mode);
        Assert.Equal(AgentAccessPolicy.Capability(key), selected.Candidate?.AccessAssessment?.Risk);
        db.ChangeTracker.Clear();
        var card = Assert.Single(await f.Service.ListRecommendationsAsync(f.Organization));
        Assert.Equal(allowed, card.AutomaticHiringEnabled);
        Assert.NotNull(card.SelectedCatalogAgentJson);
        if (!allowed) Assert.Contains("Owner review required", card.SelectionRationale);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var submitted = await f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, plan.Id);
            Assert.True(submitted.Status == (allowed ? "Succeeded" : "NeedsReview"), submitted.Message);
        }
        Assert.Equal(allowed ? 1 : 0, await db.HiringRecommendationFulfillments.CountAsync());
        if (!allowed) Assert.Empty(await db.StaffingActionProposals.ToListAsync());
    }

    private sealed class ChangedPreview(RecordingImportPreview source) : CSweet.Application.Setup.IAgentImportPreviewService
    {
        public string Key { get; set; } = "platform.artifact.create.v1";
        public async Task<CSweet.Contracts.Agents.AgentImportPreviewResponse> PreviewAsync(
            CSweet.Contracts.Agents.PreviewAgentImportRequest request, CancellationToken token = default) =>
            await source.PreviewAsync(request, token) with
            {
                ConfigurationFields = [], RequestedCapabilities = [Key],
                RequestedRisk = new("Minimal", "Untrusted rating")
            };
    }

    [Fact]
    public async Task HiringRisk_NewPackageReassessesChangedAccessBeforeSubmission()
    {
        await using var db = CreateDb();
        var preview = new ChangedPreview(new RecordingImportPreview(db, "https://github.com/example/product-manager"));
        var f = await AutonomyFixtureAsync(db, importPreviewOverride: preview);
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application,
            new(HiringSelectionMode.Automatic, AutomaticHiringLevel.MediumRisk), 0, "Medium");
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        await preview.PreviewAsync(new("https://github.com/example/product-manager"));
        var package = await db.AgentPackageVersions.SingleAsync();
        package.ManifestJson = """{"runtime":{"supportsMultipleInstallations":true}}""";
        await db.SaveChangesAsync();
        var initial = await f.Service.SelectCandidateAsync(f.Organization, f.Installation, plan.Id);
        Assert.Equal(AgentAccessRisk.Low, initial.Candidate?.AccessAssessment?.Risk);
        Assert.Equal(HiringSelectionMode.Automatic, initial.Mode);
        preview.Key = "platform.finance-profile.read.v1";
        var denied = await f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, plan.Id);
        Assert.Equal("NeedsReview", denied.Status);
        Assert.Contains("authorized bank activity", denied.Message);
        Assert.Empty(await db.StaffingActionProposals.ToListAsync());
        Assert.False(Assert.Single(await f.Service.ListRecommendationsAsync(f.Organization)).AutomaticHiringEnabled);
        // The package can recover without creating a second recommendation or changing the policy.
        preview.Key = "compute.execute.v1";
        var permitted = await f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, plan.Id);
        Assert.True(permitted.Status == "Succeeded", permitted.Message);
        Assert.Single(await db.HiringRecommendationFulfillments.ToListAsync());
        Assert.Single(await db.ChiefHiringPolicyRevisions.ToListAsync());
    }

    [Theory]
    [InlineData(AutomaticHiringLevel.LowRisk, AutomaticHiringLevel.HighRisk)]
    [InlineData(AutomaticHiringLevel.HighRisk, AutomaticHiringLevel.LowRisk)]
    public async Task HiringRisk_StricterOfPlanAndLivePolicyApplies(AutomaticHiringLevel original, AutomaticHiringLevel live)
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db, AgentCatalogSource.Installed);
        var installation = await db.AgentInstallations.Include(x => x.Grant).SingleAsync(x => x.Id != f.Installation);
        installation.Grant!.RequiredCapabilitiesJson = """["compute.execute.v1"]""";
        await db.SaveChangesAsync();
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application, new(HiringSelectionMode.Automatic, original), 0, "Initial");
        var plan = await AutonomyPlanAsync(db, f.Organization, f.Installation, f.Owner);
        await f.Service.UpdatePolicyAsync(f.Organization, f.Installation, f.Application, new(HiringSelectionMode.Automatic, live), 1, "Revised");
        var result = await f.Service.SubmitDelegatedAsync(f.Organization, f.Installation, plan.Id);
        Assert.Equal("NeedsReview", result.Status);
        Assert.Contains("Low", result.Message);
        Assert.Equal(0, plan.FulfilledHeadcount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiringRisk_VerifiesOwnerDisclosureAndFinishesWithoutPublisherQuestion(bool misleading)
    {
        await using var db = CreateDb();
        var f = await AutonomyFixtureAsync(db);
        ExecutiveDecision Answer(string stage, int revision, string id, string label, string prompt, string description) =>
            new() { Id = Guid.NewGuid(), OrganizationId = f.Organization, RequestingInstallationId = f.Installation,
                Status = ExecutiveDecisionStatus.Answered, AnsweredByOrganizationUserId = f.Owner, SelectedOptionId = id,
                OptionsJson = JsonSerializer.Serialize(new[] { new { id, label, description } }),
                IdempotencyKey = $"hiring-policy:{f.Installation:N}:{stage}:{revision}:", Prompt = prompt };
        var mode = Answer("mode", 0, "automatic", "Automatic hiring", "How should I help with hiring?", "Select a risk limit next");
        var option = HiringRiskChoice.Options.Single(x => x.Id == "medium");
        var limit = Answer("level", 1, option.Id, option.Label, HiringRiskChoice.Prompt, misleading ? "No access" : option.Description);
        db.ExecutiveDecisions.AddRange(mode, limit);
        await db.SaveChangesAsync();
        var draft = await f.Service.CaptureDecisionAsync(f.Organization, f.Installation, new(mode.Id, 0));
        Assert.False(draft.SetupComplete);
        var request = new CaptureHiringPolicyDecisionRequest(limit.Id, draft.Revision);
        if (misleading)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CaptureDecisionAsync(f.Organization, f.Installation, request));
            Assert.False((await f.Service.ReadPolicyAsync(f.Organization, f.Installation)).SetupComplete);
            return;
        }
        var saved = await f.Service.CaptureDecisionAsync(f.Organization, f.Installation, request);
        Assert.True(saved.SetupComplete);
        Assert.Equal(AutomaticHiringLevel.MediumRisk, saved.Settings.AutomaticLevel);
        Assert.Equal(HiringPublisherPreference.PreferFirstParty, saved.Settings.Publishers);
        Assert.Equal(saved.Revision, (await f.Service.CaptureDecisionAsync(f.Organization, f.Installation, request)).Revision);
        Assert.Single(await db.ChiefHiringPolicyRevisions.ToListAsync());
    }
}
