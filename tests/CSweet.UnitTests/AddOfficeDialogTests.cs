using System.Net;
using System.Net.Http.Json;
using static CSweet.UnitTests.OfficeDialogHarness;

namespace CSweet.UnitTests;

public sealed class AddOfficeDialogTests
{
    [Fact]
    public async Task SecondOfficeKeepsItsCodeAndWaitsForItsOwnApprovalAndReadiness()
    {
        var api = new SetupApi();
        await RunAsync(api, async view =>
        {
            await view.ShowAsync();
            Assert.Contains("Where will Office run?", view.Html("device"));
            await view.Click("Continue");
            Assert.Contains("Download installer", view.Html("install"));
            await view.Click("Office is open");
            Assert.Empty(api.Writes);
            Assert.Contains("Create code", view.Html("connect"));
            await view.Click("Create code");
            Assert.Equal(RequestId, view.Tracked);
            await view.Click("Check connection");
            Assert.Contains("TEST-ONE-USE", view.Html("code"));
            Assert.DoesNotContain("Office added", view.Html());

            api.State = "pendingapproval";
            await view.Click("Check connection");
            var approval = view.Html("approve");
            Assert.Contains("NEW-PC", approval);
            Assert.Contains("NEW-FINGERPRINT", approval);
            Assert.DoesNotContain("TEST-ONE-USE", approval);
            Assert.DoesNotContain("UNRELATED", approval);
            Assert.Single(api.Writes);

            await view.Click("Approve Office");
            Assert.Contains("Verifying Office", view.Html("verify"));
            Assert.DoesNotContain("Office added", view.Html());
            await view.Click("Run in background");
            Assert.False(view.Visible);
            await view.ShowAsync(false, RequestId);
            Assert.Contains("Verifying NEW-PC", view.Html());
            api.State = "qualified";
            await view.ShowAsync(true, RequestId);
            Assert.Contains("Office added", view.Html("ready"));
            await view.Click("View fleet");
            Assert.Equal(NodeId, view.Added);
            Assert.Null(view.Tracked);
            Assert.Equal(["POST enrollments", $"POST nodes/{NodeId:D}/approve"], api.Writes);
        });
    }

    [Fact]
    public async Task ClosingAndReopeningNeverReissuesOrRedisplaysTheCode()
    {
        var api = new SetupApi();
        await RunAsync(api, async view =>
        {
            await view.ShowAsync();
            await view.Click("Continue");
            await view.Click("Office is open");
            await view.Click("Create code");
            await view.Click("Close setup");
            Assert.Contains("Close setup?", view.Html());
            await view.Click("Close setup");
            Assert.False(view.Visible);
        });
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            Assert.Contains("Code already issued", view.Html());
            Assert.DoesNotContain("TEST-ONE-USE", view.Html());
            await view.Click("Revoke code");
            Assert.Single(api.Writes);
            await view.Click("Revoke code");
            Assert.Contains("Create code", view.Html());
            Assert.Null(view.Tracked);
            Assert.Equal(["POST enrollments", $"DELETE enrollments/{RequestId:D}"], api.Writes);
        });
    }

    [Fact]
    public async Task RejectNeedsConfirmationAndDoesNotTouchTheOtherPendingComputer()
    {
        var api = new SetupApi { State = "pendingapproval" };
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            await view.Click("Reject");
            Assert.Empty(api.Writes);
            await view.Click("Go back");
            Assert.Contains("Approve this computer?", view.Html());
            await view.Click("Reject");
            await view.Click("Reject computer");
            Assert.Equal([$"POST nodes/{NodeId:D}/reject"], api.Writes);
            Assert.Null(view.Tracked);
        });
    }

    [Theory]
    [InlineData("missing", "Connection request unavailable")]
    [InlineData("available", "Code already issued")]
    [InlineData("claimed", "Code accepted")]
    [InlineData("ready", "Verifying Office")]
    [InlineData("revoked", "Office access revoked")]
    public async Task ReloadChecksOnlyTheTrackedRequest(string state, string expected)
    {
        var api = new SetupApi { State = state };
        await RunAsync(api, async view =>
        {
            await view.ShowAsync(true, RequestId);
            Assert.Contains(expected, view.Html());
            Assert.DoesNotContain("Office added", view.Html());
            Assert.DoesNotContain("Approve Office", view.Html());
            Assert.Empty(api.Writes);
        });
    }

    private static readonly Guid RequestId = Guid.Parse("20000000-0000-0000-0000-000000000004");
    private static readonly Guid NodeId = Guid.Parse("10000000-0000-0000-0000-000000000004");

    private sealed class SetupApi : HttpMessageHandler
    {
        public string State { get; set; } = "missing";
        public List<string> Writes { get; } = [];
        private readonly DateTimeOffset _expires = DateTimeOffset.UtcNow.AddMinutes(15);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath["/api/setup/execution-capacity".Length..].TrimStart('/');
            var create = request.Method == HttpMethod.Post && path == "enrollments";
            if (request.Method != HttpMethod.Get)
            {
                Writes.Add($"{request.Method} {path}");
                State = create ? "available" : path.EndsWith("approve") ? "ready" : "missing";
            }
            var nodes = new List<object>
            {
                new { id = Guid.NewGuid(), machineName = "OLD-PC", status = "ready", isReadyForPlacement = true },
                new { id = Guid.NewGuid(), machineName = "UNRELATED", status = "pendingapproval", enrollmentId = Guid.NewGuid() }
            };
            if (State is "pendingapproval" or "qualified" or "ready" or "revoked")
                nodes.Add(new
                {
                    id = NodeId, enrollmentId = RequestId, machineName = "NEW-PC", operatingSystem = "windows",
                    architecture = "x64", nodeVersion = "0.20.7", certificateThumbprint = "NEW-FINGERPRINT",
                    status = State == "qualified" ? "ready" : State, isReadyForPlacement = State == "qualified",
                    providers = Array.Empty<object>()
                });
            var status = new
            {
                isReady = true, nodes, localOperatingSystem = "windows",
                activeEnrollment = State is "available" or "claimed" ? new { id = RequestId, status = State, expiresAt = _expires } : null,
                packages = new { controlPlaneUrl = "https://gateway.example.test:7443", windowsPackageOverrideUrl = "https://example.test/setup.exe" }
            };
            object body = request.Method == HttpMethod.Get ? status : new
            {
                succeeded = true, status,
                enrollment = create ? new { id = RequestId, status = "available", expiresAt = _expires, enrollmentToken = "TEST-ONE-USE" } : null
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }
}
