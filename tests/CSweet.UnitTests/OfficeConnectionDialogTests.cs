using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Setup;

namespace CSweet.UnitTests;

public sealed class OfficeConnectionDialogTests
{
    private static readonly Guid OfficeId = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();
    private static ExecutionNodeSummaryResponse Office(bool online = false) =>
        new(OfficeId, Guid.NewGuid(), "Studio Office", "STUDIO-PC", "windows", "x64", "0.20.7", "1.0",
            online ? "draining" : "offline", "thumbprint", DateTimeOffset.UtcNow.AddDays(30),
            8, 16384, 122880, 4, DateTimeOffset.UtcNow.AddMinutes(online ? 0 : -12), [], new Dictionary<string, string>());

    [Fact]
    public async Task ReviewIsReadOnlyAndConfirmedRepairLaunchesOnceAcrossBackgroundAndReopen()
    {
        var api = new RepairApi();
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office(), 0);
            Assert.Contains("Office is offline", view.Html("check"));
            await view.Click("Review repair");
            Assert.Contains("Pause new jobs", view.Html("review"));
            await view.Click("Go back");
            Assert.Empty(api.Writes);
            await view.Click("Review repair");
            await view.Click("Start repair");
            Assert.Contains("Waiting for the Office computer", view.Html("waiting"));
            await view.Click("Run in background");
            await view.ShowRepairAsync(Office(), 0);
            Assert.DoesNotContain("Start repair", view.Html());
            Assert.Equal(["local-sessions", "launch"], api.Writes);
        }, repair: true);
    }

    [Theory]
    [InlineData(null, "Job status unavailable")]
    [InlineData(1, "Wait for active jobs")]
    public async Task RepairRequiresVerifiedIdleWork(int? jobs, string reason)
    {
        var api = new RepairApi();
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office(), jobs);
            Assert.Contains(reason, view.Html());
            Assert.DoesNotContain("Review repair", view.Html());
            await view.Click("Check again");
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    [Fact]
    public async Task APreviousSuccessDoesNotHideAnExpiredCertificate()
    {
        var api = new RepairApi { State = "ready" };
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office(true) with { CertificateExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) }, 0);
            Assert.Contains("Certificate expired", view.Html());
            Assert.Contains("Review repair", view.Html());
            Assert.DoesNotContain("Resume work", view.Html());
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    [Fact]
    public async Task NonWindowsOfficeOffersManualSetupOnly()
    {
        var api = new RepairApi();
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office() with { OperatingSystem = "linux" }, 0);
            Assert.Contains("signed installer", view.Html());
            Assert.DoesNotContain("Review repair", view.Html());
            Assert.DoesNotContain("repair-stages", view.Html());
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    [Fact]
    public async Task HealthyPausedOfficeOffersManualResumeWithoutStartingRepair()
    {
        var api = new RepairApi();
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            var resumes = 0;
            await view.ShowRepairAsync(Office(true), 0, () => resumes++);
            Assert.Contains("Connection looks good", view.Html());
            Assert.DoesNotContain("Review repair", view.Html());
            Assert.Equal(0, resumes);
            await view.Click("Resume work");
            Assert.Equal(1, resumes);
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    [Fact]
    public async Task FailedRepairRequiresSeparateReinstallConfirmation()
    {
        var api = new RepairApi { State = "failed" };
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office(), 0);
            Assert.Contains("Retry repair", view.Html("failed"));
            await view.Click("Review reinstall");
            Assert.Contains("remove local data", view.Html("reinstall"));
            await view.Click("Go back");
            await view.Click("Review reinstall");
            Assert.Empty(api.Writes);
            await view.Click("Confirm reinstall");
            Assert.Equal(["recovery"], api.Writes);
            Assert.Contains("Ready to reinstall", view.Html());
        }, repair: true);
    }

    [Theory]
    [InlineData("created", "Install Office again")]
    [InlineData("ready", "Open your reinstalled Office")]
    public async Task ReplacementRemainsReachableWhenThePreviousOfficeIsRevoked(string state, string expected)
    {
        var api = new RepairApi { State = state, Replacement = Guid.NewGuid() };
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office() with { Status = "revoked" }, 0);
            Assert.Contains(expected, view.Html());
            Assert.DoesNotContain("Review repair", view.Html());
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    [Theory]
    [InlineData("created", "Continue on the Office computer")]
    [InlineData("redeemed", "Repairing the connection")]
    [InlineData("connected", "Verifying the connection")]
    public async Task ReopeningInFlightSessionUsesConfirmedStageWithoutRelaunch(string state, string title)
    {
        var api = new RepairApi { State = state };
        await OfficeDialogHarness.RunAsync(api, async view =>
        {
            await view.ShowRepairAsync(Office(), 0);
            var html = view.Html();
            Assert.Contains(title, html);
            Assert.Contains("aria-current=\"step\"", html);
            Assert.DoesNotContain("Start repair", html);
            Assert.Empty(api.Writes);
        }, repair: true);
    }

    private sealed class RepairApi : HttpMessageHandler
    {
        public string? State { get; set; }
        public Guid? Replacement { get; init; }
        public List<string> Writes { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var action = request.RequestUri!.Segments.Last();
            if (request.Method == HttpMethod.Post)
            {
                Writes.Add(action);
                if (action == "local-sessions")
                {
                    var create = await request.Content!.ReadFromJsonAsync<CreateLocalOfficeSetupSessionRequest>(token);
                    Assert.True(create!.Repair);
                    Assert.Equal(OfficeId, create.UpgradeOfficeId);
                    Assert.False(create.AutomaticUpdate);
                }
                else if (action == "recovery")
                    Assert.Equal("remove", (await request.Content!.ReadFromJsonAsync<SelectLocalOfficeRecoveryRequest>(token))!.Action);
                State = "created";
            }
            LocalOfficeSetupSessionResponse? session = State is null ? null : new(SessionId, State, State, State, "", 0,
                DateTimeOffset.UtcNow.AddHours(1), 8, 16384, 122880, 4, null, "test:handoff", LaunchMethod: Replacement.HasValue ? "protocol" : "agent",
                AdministratorApprovalRequestedAt: Writes.Contains("launch") ? DateTimeOffset.UtcNow : null,
                RecoveryAction: Replacement.HasValue ? "removed" : Writes.Contains("recovery") ? "remove" : "repair",
                UpgradeOfficeId: OfficeId, ConnectedOfficeId: State == "ready" ? Replacement : null);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { succeeded = true, session }) };
        }
    }
}
