using CSweet.Application.Setup;
using CSweet.Office.Contracts.Workloads;
using CSweet.Contracts.Agents;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed partial class AgentRuntimeManagerTests
{
    [Fact]
    public async Task BrokerOnlyConnectorCannotQueueVmEvenWithALegacyScheduleAndPermissiveEligibility()
    {
        await using var db=CreateDb();var installation=await SeedAsync(db,due:false);
        installation.PackageVersion!.PluginKind=PluginKind.Connector;await db.SaveChangesAsync();
        var runner=new FakeRunner();var manager=CreateManager(db,runner);
        var error=await Assert.ThrowsAsync<AgentInstallationException>(()=>manager.EnsureRuntimeQueuedAsync(installation.Id,"manual"));
        Assert.Contains("Broker-only",error.Message);Assert.Empty(runner.Starts);Assert.Empty(await db.AgentRuntimeInstances.ToArrayAsync());
    }
    [Fact]
    public async Task InteractiveEnsure_ReusesRuntimeAndBecomesReadyAfterMcpSession()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);
        var interactive = new AgentInteractiveRuntimeService(db, manager);

        var starting = await interactive.EnsureReadyAsync(installation.Id);
        var reused = await interactive.EnsureReadyAsync(installation.Id);

        Assert.Equal(AgentRuntimeReadinessStages.WaitingForMcpSession, starting.Stage);
        Assert.Equal(starting.RuntimeInstanceId, reused.RuntimeInstanceId);
        Assert.Single(containers.Starts);
        Assert.Single(await db.AgentRuntimeInstances.ToListAsync());

        var request = Assert.Single(containers.Starts);
        await new AgentRuntimeSignalService(db).RecordMcpSessionEstablishedAsync(
            request.RuntimeInstanceId,
            request.TickId,
            request.InstallationId,
            request.WorkloadToken);

        var ready = await interactive.GetStatusAsync(installation.Id);

        Assert.True(ready.IsReady);
        Assert.Equal(AgentRuntimeReadinessStages.Ready, ready.Stage);

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        runtime.IdleDeadlineAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();

        var reusedReady = await interactive.EnsureReadyAsync(installation.Id);

        Assert.True(reusedReady.IsReady);
        Assert.True(runtime.IdleDeadlineAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task InteractiveEnsure_AfterFailedRuntime_StartsFreshAttempt()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var failed = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        failed.TransitionTo(AgentRuntimeStatus.Failed, DateTimeOffset.UtcNow.AddMinutes(-1), "Missing Docker network.");
        db.AgentRuntimeInstances.Add(failed);
        await db.SaveChangesAsync();
        var containers = new FakeRunner();

        var readiness = await new AgentInteractiveRuntimeService(
            db,
            CreateManager(db, containers)).EnsureReadyAsync(installation.Id);

        Assert.Equal(AgentRuntimeReadinessStages.WaitingForMcpSession, readiness.Stage);
        Assert.NotEqual(failed.Id, readiness.RuntimeInstanceId);
        Assert.Single(containers.Starts);
        Assert.Equal(2, await db.AgentRuntimeInstances.CountAsync());
    }

    [Fact]
    public async Task ScheduledActivation_DefersInteractiveRequestsUntilScheduleIsDue()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var manager = CreateManager(db, new FakeRunner());

        Assert.False(await manager.EnsureRuntimeQueuedAsync(
            installation.Id,
            "Direct message received.",
            interactive: true));
        Assert.Equal(0, await manager.ProcessDueSchedulesAsync());
        Assert.Empty(await db.AgentRuntimeInstances.ToListAsync());
    }

    [Fact]
    public async Task InteractiveStatus_PrefersActiveRuntimeOverNewerSkippedTick()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var running = RunningInstance(installation.Id);
        var skipped = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = running.QueuedAt.AddSeconds(1)
        };
        skipped.TransitionTo(AgentRuntimeStatus.Skipped, skipped.QueuedAt, "Skipped because a prior runtime is active.");
        db.AgentRuntimeInstances.AddRange(running, skipped);
        await db.SaveChangesAsync();

        var readiness = await new AgentInteractiveRuntimeService(
            db,
            CreateManager(db, new FakeRunner())).GetStatusAsync(installation.Id);

        Assert.Equal(running.Id, readiness.RuntimeInstanceId);
        Assert.Equal(AgentRuntimeReadinessStages.Ready, readiness.Stage);
        Assert.True(readiness.IsReady);
        Assert.False(readiness.IsTerminal);
    }

    [Fact]
    public async Task InteractiveStatus_TreatsBenignTerminalRuntimeAsOffline()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var skipped = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow
        };
        skipped.TransitionTo(AgentRuntimeStatus.Skipped, skipped.QueuedAt, "Skipped because a prior runtime is active.");
        db.AgentRuntimeInstances.Add(skipped);
        await db.SaveChangesAsync();

        var readiness = await new AgentInteractiveRuntimeService(
            db,
            CreateManager(db, new FakeRunner())).GetStatusAsync(installation.Id);

        Assert.Equal(AgentRuntimeReadinessStages.Offline, readiness.Stage);
        Assert.False(readiness.IsReady);
        Assert.True(readiness.IsTerminal);
    }

    [Fact]
    public async Task InteractiveStatus_DoesNotReportRunningRuntimeWithExpiredSessionAsReady()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var runtime = RunningInstance(installation.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        db.AgentRuntimeInstances.Add(runtime);
        db.McpAgentSessions.Add(SessionFor(runtime, installation, DateTimeOffset.UtcNow.AddSeconds(-1)));
        await db.SaveChangesAsync();

        var containers = new FakeRunner();
        var interactive = new AgentInteractiveRuntimeService(db, CreateManager(db, containers));
        var readiness = await interactive.GetStatusAsync(installation.Id);

        Assert.False(readiness.IsReady);
        Assert.Equal(AgentRuntimeReadinessStages.WaitingForMcpSession, readiness.Stage);
        Assert.Contains("lost its authenticated broker session", readiness.Reason);

        var recovered = await interactive.EnsureReadyAsync(installation.Id);

        Assert.Equal(AgentRuntimeStatus.Failed, runtime.Status);
        Assert.NotEqual(runtime.Id, recovered.RuntimeInstanceId);
        Assert.Equal(AgentRuntimeReadinessStages.WaitingForMcpSession, recovered.Stage);
        Assert.Single(containers.Starts);
    }

    [Fact]
    public async Task AlwaysOnReconciliation_StartsOneMissingRuntime()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        Assert.Equal(1, await manager.EnsureAlwaysOnRuntimesAsync());
        Assert.Equal(0, await manager.EnsureAlwaysOnRuntimesAsync());
        await manager.ReconcileAsync();

        Assert.Single(containers.Starts);
        Assert.Single(await db.AgentRuntimeInstances.ToListAsync());
    }

    [Fact]
    public async Task AlwaysOnReconciliation_IneligibleInstallationDoesNotBlockEligibleInstallation()
    {
        await using var db = CreateDb();
        var orphaned = await SeedAsync(db, "orphaned-business", due: false);
        orphaned.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        orphaned.Schedule.NextTickAt = null;
        var healthy = await SeedAsync(db, "healthy-business", due: false);
        healthy.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        healthy.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var eligibility = new DelegateRuntimeEligibility(id =>
            id == orphaned.Id
                ? new AgentRuntimeEligibility(false, "Agent runtimes require an active hired employee.")
                : new AgentRuntimeEligibility(true, null));

        var queued = await CreateManager(db, new FakeRunner(), eligibility)
            .EnsureAlwaysOnRuntimesAsync();

        Assert.Equal(1, queued);
        Assert.False(await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == orphaned.Id));
        Assert.True(await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == healthy.Id));
    }

    [Fact]
    public async Task OnDemandReconciliation_QueuesRuntimeForDurablePendingWork()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var now = DateTimeOffset.UtcNow;
        db.AgentWorkItems.Add(new AgentWorkItem
        {
            Id = Guid.NewGuid(), OrganizationId = installation.BusinessId,
            AgentInstallationId = installation.Id, Kind = AgentWorkKind.Event,
            Name = "test.event", ProtectedPayload = [1], PayloadHash = "hash",
            CorrelationId = Guid.NewGuid().ToString("N"), IdempotencyKey = "test-event",
            Status = AgentWorkStatus.Pending, AvailableAt = now.AddSeconds(-1),
            DeadlineAt = now.AddHours(1), CreatedAt = now
        });
        await db.SaveChangesAsync();
        var manager = CreateManager(db, new FakeRunner());

        Assert.Equal(1, await manager.EnsurePendingOnDemandRuntimesAsync());
        Assert.Equal(0, await manager.EnsurePendingOnDemandRuntimesAsync());
        Assert.Single(await db.AgentRuntimeInstances.ToListAsync());
    }

    [Fact]
    public async Task OnDemandReconciliation_QueuesReplacementForLeasedWorkOnceItsRuntimeIsLostOrItsLeaseExpires()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var now = DateTimeOffset.UtcNow;
        var priorRuntime = RunningInstance(installation.Id, now.AddMinutes(-5));
        var work = new AgentWorkItem
        {
            Id = Guid.NewGuid(), OrganizationId = installation.BusinessId,
            AgentInstallationId = installation.Id, Kind = AgentWorkKind.Event,
            Name = "test.event", ProtectedPayload = [1], PayloadHash = "hash",
            CorrelationId = Guid.NewGuid().ToString("N"), IdempotencyKey = "leased-event",
            Status = AgentWorkStatus.Leased, AvailableAt = now.AddMinutes(-5),
            DeadlineAt = now.AddHours(1), CreatedAt = now.AddMinutes(-5),
            AttemptCount = 1, MaximumAttempts = 3
        };
        var attempt = new AgentWorkAttempt
        {
            Id = Guid.NewGuid(), AgentWorkItemId = work.Id, RuntimeInstanceId = priorRuntime.Id,
            Attempt = 1, LeaseTokenHash = "lease", ClaimedAt = now.AddMinutes(-4),
            LeaseExpiresAt = now.AddMinutes(1)
        };
        work.Attempts.Add(attempt);
        db.AddRange(priorRuntime, work);
        await db.SaveChangesAsync();
        var manager = CreateManager(db, new FakeRunner());

        // The runtime holding the lease is alive: nothing to replace.
        Assert.Equal(0, await manager.EnsurePendingOnDemandRuntimesAsync());

        // Once that runtime is gone the work needs a replacement at once, without waiting out the work lease.
        priorRuntime.TransitionTo(AgentRuntimeStatus.Stopping, now, "Broker session ended.");
        priorRuntime.TransitionTo(AgentRuntimeStatus.Failed, now, "Broker session ended.");
        await db.SaveChangesAsync();

        Assert.Equal(1, await manager.EnsurePendingOnDemandRuntimesAsync());
        Assert.Equal(0, await manager.EnsurePendingOnDemandRuntimesAsync());
        Assert.Single(await db.AgentRuntimeInstances.Where(x => x.Status == AgentRuntimeStatus.Queued).ToListAsync());
    }

    [Fact]
    public async Task AlwaysOnReconciliation_StopsAfterThreeStartupFailuresAndRetainsDetails()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner
        {
            InspectStatus = new IsolationWorkloadStatus(
                new IsolationWorkloadHandle("test-vm", Guid.NewGuid(), "vm-1", WorkloadKind.Runtime),
                IsolationWorkloadState.Stopped,
                IsolationTerminationReason.ProviderFailure,
                1,
                null,
                null,
                "guest-exit",
                "The agent process exited during startup."),
            Logs = "Fatal: manifest version does not match the implementation version."
        };
        var manager = CreateManager(db, containers);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal(1, await manager.EnsureAlwaysOnRuntimesAsync());
            Assert.Equal(1, await manager.ReconcileAsync());
            Assert.Equal(1, await manager.ReconcileAsync());
            Assert.Equal(attempt, installation.Schedule.ConsecutiveStartupFailures);
        }

        Assert.NotNull(installation.Schedule.AutomaticStartSuppressedAt);
        Assert.Null(installation.Schedule.NextTickAt);
        Assert.Equal(0, await manager.EnsureAlwaysOnRuntimesAsync());
        Assert.Equal(3, containers.Starts.Count);
        var latest = await db.AgentRuntimeInstances.OrderByDescending(x => x.QueuedAt).FirstAsync();
        Assert.Equal(AgentRuntimeStatus.Failed, latest.Status);
        Assert.Contains("exited during startup", latest.Reason);
        Assert.Contains("manifest version", latest.LogExcerpt);
    }

    [Fact]
    public async Task AlwaysOnReconciliation_SuppressesImmediatelyForTerminalPackageBuildFailure()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        installation.Schedule.NextTickAt = null;
        installation.PackageVersion!.Status = AgentPackageVersionStatus.Failed;
        var failedBuild = new AgentBuildJob
        {
            Id = Guid.NewGuid(),
            PackageVersionId = installation.PackageVersion.Id,
            PackageVersion = installation.PackageVersion,
            Attempt = 3,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            FailureMessage = "Source fetch failed after automatic retries."
        };
        failedBuild.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow.AddSeconds(-30));
        failedBuild.TransitionTo(AgentBuildStatus.Failed, DateTimeOffset.UtcNow.AddSeconds(-20));
        db.AgentBuildJobs.Add(failedBuild);
        await db.SaveChangesAsync();
        var manager = CreateManager(db, new FakeRunner());

        Assert.Equal(1, await manager.EnsureAlwaysOnRuntimesAsync());
        Assert.Equal(1, await manager.ReconcileAsync());

        Assert.Equal(3, installation.Schedule.ConsecutiveStartupFailures);
        Assert.NotNull(installation.Schedule.AutomaticStartSuppressedAt);
        Assert.Null(installation.Schedule.NextTickAt);
        Assert.Equal(0, await manager.EnsureAlwaysOnRuntimesAsync());
        Assert.Single(await db.AgentRuntimeInstances.ToListAsync());
    }

    [Fact]
    public async Task McpSession_ResetsAlwaysOnStartupFailures()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        installation.Schedule.NextTickAt = null;
        installation.Schedule.ConsecutiveStartupFailures = 2;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        await manager.EnsureAlwaysOnRuntimesAsync();
        await manager.ReconcileAsync();
        var request = Assert.Single(containers.Starts);
        await new AgentRuntimeSignalService(db).RecordMcpSessionEstablishedAsync(
            request.RuntimeInstanceId,
            request.TickId,
            request.InstallationId,
            request.WorkloadToken);

        Assert.Equal(0, installation.Schedule.ConsecutiveStartupFailures);
        Assert.Null(installation.Schedule.AutomaticStartSuppressedAt);
    }

    [Fact]
    public async Task McpSession_ReconnectForSameRunningRuntime_IsAccepted()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);
        await new AgentInteractiveRuntimeService(db, manager).EnsureReadyAsync(installation.Id);
        var request = Assert.Single(containers.Starts);
        var signals = new AgentRuntimeSignalService(db);

        await signals.RecordMcpSessionEstablishedAsync(
            request.RuntimeInstanceId,
            request.TickId,
            request.InstallationId,
            request.WorkloadToken);
        await signals.RecordMcpSessionEstablishedAsync(
            request.RuntimeInstanceId,
            request.TickId,
            request.InstallationId,
            request.WorkloadToken);

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.Running, runtime.Status);
        Assert.Single(await db.AgentRuntimeEvents.Where(x => x.Status == AgentRuntimeStatus.Running).ToListAsync());
    }

    [Fact]
    public async Task McpSession_ReconnectStillValidatesWorkloadToken()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);
        await new AgentInteractiveRuntimeService(db, manager).EnsureReadyAsync(installation.Id);
        var request = Assert.Single(containers.Starts);
        var signals = new AgentRuntimeSignalService(db);
        await signals.RecordMcpSessionEstablishedAsync(
            request.RuntimeInstanceId,
            request.TickId,
            request.InstallationId,
            request.WorkloadToken);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            signals.RecordMcpSessionEstablishedAsync(
                request.RuntimeInstanceId,
                request.TickId,
                request.InstallationId,
                "invalid-token"));

        Assert.Equal("The runtime workload token is invalid.", exception.Message);
    }

    [Fact]
    public async Task DueScheduledActivation_StartsOneRuntimeAndSchedulesNextTick()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        Assert.Equal(1, await manager.ProcessDueSchedulesAsync());
        Assert.Equal(1, await manager.ReconcileAsync());

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, runtime.Status);
        Assert.Single(containers.Starts);
        Assert.True(installation.Schedule!.NextTickAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task RuntimeWorkload_IncludesEmployeeNameAndRoleForHostAdministration()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        var role = new Role
        {
            Id = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            Name = "Software Developer"
        };
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = role.OrganizationId,
            AgentInstallationId = installation.Id,
            DisplayName = "Ada Lovelace",
            EmployeeType = EmployeeType.Agent,
            IsActive = true,
            Role = role
        });
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        var manager = CreateManager(db, runner);
        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var identity = Assert.Single(runner.Starts).Workload.Identity;
        Assert.Equal("Ada Lovelace", identity.AgentDisplayName);
        Assert.Equal("Software Developer", identity.AgentRoleName);
    }

    [Fact]
    public async Task SkipOverlap_RecordsSkippedTickWithoutStartingSecondContainer()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        db.AgentRuntimeInstances.Add(RunningInstance(installation.Id));
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        Assert.Contains(await db.AgentRuntimeInstances.ToListAsync(), x => x.Status == AgentRuntimeStatus.Skipped);
        Assert.Empty(containers.Starts);
    }

    [Fact]
    public async Task AlwaysOnInitialTick_DoesNotRecordSkippedRuntimeWhenReconciliationAlreadyQueuedOne()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        db.AgentRuntimeInstances.Add(RunningInstance(installation.Id));
        await db.SaveChangesAsync();
        var manager = CreateManager(db, new FakeRunner());

        await manager.ProcessDueSchedulesAsync();

        var runtime = Assert.Single(await db.AgentRuntimeInstances.ToListAsync());
        Assert.Equal(AgentRuntimeStatus.Running, runtime.Status);
        Assert.Null(installation.Schedule.NextTickAt);
    }

    [Fact]
    public async Task ConcurrencyLimit_LeavesRuntimeQueued()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, globalLimit: 1);
        var other = await SeedAsync(db, businessId: "business-2", due: false);
        db.AgentRuntimeInstances.Add(RunningInstance(other.Id));
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var queued = Assert.Single(
            await db.AgentRuntimeInstances
                .Where(x => x.AgentInstallationId == installation.Id && x.Status == AgentRuntimeStatus.Queued)
                .ToListAsync());
        Assert.Contains("global 1/1", queued.Reason);
        Assert.Empty(containers.Starts);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 5, false)]
    [InlineData(5, 0, false)]
    public async Task OptionalConcurrencyCaps_AdmitBeyondOldDefaultsOnlyWhenDisabled(int global, int business, bool admitted)
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, globalLimit: global);
        var settings = await db.AgentRuntimeGlobalSettings.SingleAsync();
        settings.PerBusinessMaxActiveWorkloads = business;
        for (var i = 0; i < 11; i++)
        {
            var other = await SeedAsync(db, due: false);
            db.AgentRuntimeInstances.Add(RunningInstance(other.Id));
        }
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        var manager = CreateManager(db, runner);
        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();
        Assert.Equal(admitted ? 1 : 0, runner.Starts.Count);
        var runtime = await db.AgentRuntimeInstances.SingleAsync(x => x.AgentInstallationId == installation.Id);
        Assert.Equal(admitted ? AgentRuntimeStatus.WaitingForMcpSession : AgentRuntimeStatus.Queued, runtime.Status);
    }

    [Fact]
    public async Task ApprovedPackageBuild_KeepsRuntimeQueuedUntilBuildSucceeds()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        var package = installation.PackageVersion!;
        package.Status = AgentPackageVersionStatus.Approved;
        package.PackagePath = null;
        var build = new AgentBuildJob
        {
            Id = Guid.NewGuid(),
            PackageVersionId = package.Id,
            Attempt = 1,
            QueuedAt = DateTimeOffset.UtcNow
        };
        package.BuildJobs.Add(build);
        db.AgentBuildJobs.Add(build);
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.Queued, runtime.Status);
        Assert.Empty(containers.Starts);

        build.TransitionTo(AgentBuildStatus.Cloning, DateTimeOffset.UtcNow);
        build.TransitionTo(AgentBuildStatus.Building, DateTimeOffset.UtcNow);
        build.TransitionTo(AgentBuildStatus.Succeeded, DateTimeOffset.UtcNow);
        package.Status = AgentPackageVersionStatus.Built;
        package.PackagePath = "C:\\packages\\agent";
        await db.SaveChangesAsync();

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, runtime.Status);
        Assert.Single(containers.Starts);
    }

    [Fact]
    public async Task FailedPackageBuild_FailsRuntimeInsteadOfReportingPolicyDenied()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        var package = installation.PackageVersion!;
        package.Status = AgentPackageVersionStatus.Failed;
        package.PackagePath = null;
        var build = new AgentBuildJob
        {
            Id = Guid.NewGuid(),
            PackageVersionId = package.Id,
            Attempt = 1,
            QueuedAt = DateTimeOffset.UtcNow,
            FailureMessage = "Compilation failed."
        };
        build.TransitionTo(AgentBuildStatus.Failed, DateTimeOffset.UtcNow);
        package.BuildJobs.Add(build);
        db.AgentBuildJobs.Add(build);
        await db.SaveChangesAsync();
        var manager = CreateManager(db, new FakeRunner());

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.Failed, runtime.Status);
        Assert.Contains("Compilation failed", runtime.Reason);
    }

    [Fact]
    public async Task FailedVmStart_FailsClosedWithoutNetworkFallback()
    {
        await using var db = CreateDb();
        await SeedAsync(db);
        var containers = new FakeRunner
        {
            StartException = new AgentWorkloadException("RuntimeHost could not start the VM."),
            InspectStatus = null
        };
        var manager = CreateManager(db, containers);

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.StartFailed, runtime.Status);
        Assert.Null(runtime.ProviderInstanceId);
        Assert.Empty(containers.Removes);
    }

    [Fact]
    public async Task Fleet_without_a_slot_preserves_one_queue_record_across_restarts()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var installation = await SeedAsync(db);
        var pool = new ExecutionPool { Id = Guid.NewGuid(), Name = "waiting" };
        installation.ExecutionPoolId = pool.Id;
        db.ExecutionPools.Add(pool);
        await db.SaveChangesAsync();
        static AgentRuntimeManager Manager(CSweetDbContext context) => CreateManager(context,
            new FleetAgentWorkloadRunner(context, new ExecutionWorkloadOrchestrator(context, TimeProvider.System)));
        await Manager(db).ProcessDueSchedulesAsync();
        var queued = await db.AgentRuntimeInstances.SingleAsync();
        for (var replay = 0; replay < 3; replay++)
        {
            await using var restarted = new CSweetDbContext(options);
            await Manager(restarted).ReconcileAsync();
            var runtime = await restarted.AgentRuntimeInstances.Include(r => r.Events).SingleAsync();
            Assert.Equal(queued.Id, runtime.Id);
            Assert.Equal(queued.TickId, runtime.TickId);
            Assert.Equal(AgentRuntimeStatus.Queued, runtime.Status);
            Assert.Null(runtime.StartedAt);
            Assert.True(string.IsNullOrEmpty(runtime.BrokerTokenHash));
            Assert.All(runtime.Events, e => Assert.Equal(AgentRuntimeStatus.Queued, e.Status));
            Assert.Single(runtime.Events, e => e.Reason == runtime.Reason);
            Assert.Contains("certified Office capacity", runtime.Reason);
            Assert.False(await restarted.ExecutionWorkloadAssignments.AnyAsync());
        }
    }

    [Fact]
    public async Task ExhaustedOfficeCapacity_RemainsQueuedWithoutSuppressingAlwaysOnStartup()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        await db.SaveChangesAsync();
        var workloads = new FakeRunner
        {
            StartException = new AgentWorkloadCapacityUnavailableException(
                "Waiting for certified Office capacity. The agent will start automatically when a slot is available.")
        };
        var manager = CreateManager(db, workloads);

        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.Equal(AgentRuntimeStatus.Queued, runtime.Status);
        Assert.Contains("start automatically", runtime.Reason, StringComparison.Ordinal);
        Assert.Equal(0, installation.Schedule.ConsecutiveStartupFailures);
        Assert.Null(installation.Schedule.AutomaticStartSuppressedAt);
        Assert.Empty(workloads.Starts);
    }

    [Fact]
    public async Task CompletionSignal_StopsContainerAndCompletesRuntime()
    {
        await using var db = CreateDb();
        await SeedAsync(db);
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);
        await manager.ProcessDueSchedulesAsync();
        await manager.ReconcileAsync();
        var request = Assert.Single(containers.Starts);
        var signals = new AgentRuntimeSignalService(db);
        await signals.RecordMcpSessionEstablishedAsync(request.RuntimeInstanceId, request.TickId, request.InstallationId, request.WorkloadToken);
        await signals.RecordCompletionAsync(request.RuntimeInstanceId, request.TickId, request.InstallationId, "{\"succeeded\":true}");

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Completed, (await db.AgentRuntimeInstances.SingleAsync()).Status);
        Assert.Single(containers.Stops);
        Assert.Single(containers.Removes);
    }

    [Fact]
    public async Task ExpiredRunningRuntime_IsStoppedAsTimedOut()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var runtime = RunningInstance(installation.Id);
        runtime.ProviderInstanceId = "container-id";
        runtime.IsolationProviderId = "test-vm";
        runtime.RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner();

        await CreateManager(db, containers).ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.RuntimeTimedOut, runtime.Status);
        Assert.Single(containers.Stops);
    }

    [Fact]
    public async Task ExpiredMcpSession_StopsRunningRuntimeAndReleasesInstallationSlot()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var runtime = RunningInstance(installation.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        runtime.ProviderInstanceId = "expired-session-vm";
        db.AgentRuntimeInstances.Add(runtime);
        db.McpAgentSessions.Add(SessionFor(runtime, installation, DateTimeOffset.UtcNow.AddSeconds(-1)));
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        Assert.Equal(1, await manager.ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.Failed, runtime.Status);
        Assert.Contains("session expired", runtime.Reason);
        Assert.Single(containers.Stops);
        Assert.True(await manager.EnsureRuntimeQueuedAsync(
            installation.Id,
            "Retry after an expired MCP session.",
            interactive: true));
        Assert.Equal(2, await db.AgentRuntimeInstances.CountAsync());
    }

    [Fact]
    public async Task SlowVmBoot_DoesNotConsumeMcpSessionEstablishmentWindow()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            BrokerTokenHash = new string('0', 64),
            RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5),
            IsolationProviderId = "test-vm",
            ProviderInstanceId = "slow-boot-vm"
        };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow.AddMinutes(-2));
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow);
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner();

        Assert.Equal(0, await CreateManager(db, containers).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, runtime.Status);
        Assert.NotNull(runtime.McpSessionWaitingAt);
        Assert.Empty(containers.Stops);
        Assert.Empty(containers.Removes);
    }

    [Fact]
    public async Task ExpiredMcpSessionWindow_RetainsGuestLogsBeforeDestroyingVm()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            BrokerTokenHash = new string('0', 64),
            RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5),
            IsolationProviderId = "test-vm",
            ProviderInstanceId = "unresponsive-vm"
        };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow.AddMinutes(-2));
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow.AddSeconds(-31));
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner { Logs = "Chief of Staff startup diagnostics" };

        Assert.Equal(1, await CreateManager(db, containers).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.McpSessionTimedOut, runtime.Status);
        Assert.Null(runtime.McpSessionWaitingAt);
        Assert.Equal("Chief of Staff startup diagnostics", runtime.LogExcerpt);
        Assert.Equal("unresponsive-vm", Assert.Single(containers.Stops));
        Assert.Equal("unresponsive-vm", Assert.Single(containers.Removes));
    }

    [Fact]
    public async Task ExpiredMcpSessionWindow_DoesNotEraseBrokerDiagnosticsWhenProviderLogsAreEmpty()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            BrokerTokenHash = new string('0', 64),
            RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5),
            IsolationProviderId = "test-vm",
            ProviderInstanceId = "unresponsive-vm",
            LogExcerpt = "Authenticated guest diagnostic"
        };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow.AddMinutes(-2));
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow.AddSeconds(-31));
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner { Logs = string.Empty };

        Assert.Equal(1, await CreateManager(db, containers).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.McpSessionTimedOut, runtime.Status);
        Assert.Equal("Authenticated guest diagnostic", runtime.LogExcerpt);
    }

    [Fact]
    public async Task InterruptedStoppingRuntime_IsRecoveredAndReleasesInstallationSlot()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var stoppedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var runtime = RunningInstance(installation.Id);
        runtime.ProviderInstanceId = "missing-container";
        runtime.IsolationProviderId = "test-vm";
        runtime.TransitionTo(AgentRuntimeStatus.Stopping, stoppedAt, "MCP session establishment timed out.");
        runtime.Events.Add(new AgentRuntimeEvent
        {
            Id = Guid.NewGuid(),
            AgentRuntimeInstanceId = runtime.Id,
            Status = AgentRuntimeStatus.Stopping,
            Reason = runtime.Reason,
            OccurredAt = stoppedAt
        });
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner { InspectStatus = null };
        var manager = CreateManager(db, containers);

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Failed, runtime.Status);
        Assert.Null(runtime.ProviderInstanceId);
        Assert.Contains("fresh attempt", runtime.Reason);
        Assert.True(await manager.EnsureRuntimeQueuedAsync(installation.Id, "Retry chat.", interactive: true));
    }

    [Fact]
    public async Task Reconcile_IneligibleInterruptedStop_DoesNotBlockNewerQueuedRuntime()
    {
        await using var db = CreateDb();
        var firedInstallation = await SeedAsync(db, "fired-business", due: false);
        firedInstallation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        firedInstallation.Schedule.NextTickAt = null;
        var stoppedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        var stale = RunningInstance(firedInstallation.Id);
        stale.QueuedAt = stoppedAt.AddMinutes(-1);
        stale.ProviderInstanceId = "stale-vm";
        stale.TransitionTo(AgentRuntimeStatus.Stopping, stoppedAt,
            "Agent runtimes require an active hired employee.");
        stale.Events.Add(new AgentRuntimeEvent
        {
            Id = Guid.NewGuid(),
            AgentRuntimeInstanceId = stale.Id,
            Status = AgentRuntimeStatus.Stopping,
            Reason = stale.Reason,
            OccurredAt = stoppedAt
        });

        var activeInstallation = await SeedAsync(db, "active-business", due: false);
        activeInstallation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        activeInstallation.Schedule.NextTickAt = null;
        var queued = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = activeInstallation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        db.AgentRuntimeInstances.AddRange(stale, queued);
        await db.SaveChangesAsync();
        var runner = new FakeRunner { InspectStatus = null };
        var eligibility = new DelegateRuntimeEligibility(id =>
            id == firedInstallation.Id
                ? new AgentRuntimeEligibility(false, "Agent runtimes require an active hired employee.")
                : new AgentRuntimeEligibility(true, null));

        Assert.Equal(2, await CreateManager(db, runner, eligibility).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.Failed, stale.Status);
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession, queued.Status);
        Assert.Single(runner.Starts);
        Assert.Single(stale.Events, x => x.Status == AgentRuntimeStatus.Stopping);
    }

    [Fact]
    public async Task Reconcile_RunningRuntimeThatLosesEligibility_EndsAsPolicyDenied()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var runtime = RunningInstance(installation.Id);
        runtime.ProviderInstanceId = "revoked-vm";
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        var eligibility = new DelegateRuntimeEligibility(_ =>
            new AgentRuntimeEligibility(false, "The employee is no longer active."));

        Assert.Equal(1, await CreateManager(db, runner, eligibility).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.PolicyDenied, runtime.Status);
        Assert.NotNull(runtime.CompletedAt);
        Assert.Equal("revoked-vm", Assert.Single(runner.Stops));
    }

    [Fact]
    public async Task Reconcile_RuntimeFailure_DoesNotStarveLaterRuntime()
    {
        await using var db = CreateDb();
        var brokenInstallation = await SeedAsync(db, "broken-business", due: false);
        var healthyInstallation = await SeedAsync(db, "healthy-business", due: false);
        var broken = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = brokenInstallation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-2)
        };
        var healthy = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = healthyInstallation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        db.AgentRuntimeInstances.AddRange(broken, healthy);
        await db.SaveChangesAsync();
        var runner = new FakeRunner();
        var eligibility = new DelegateRuntimeEligibility(id =>
            id == brokenInstallation.Id
                ? throw new InvalidOperationException("Malformed historical runtime.")
                : new AgentRuntimeEligibility(true, null));

        Assert.Equal(1, await CreateManager(db, runner, eligibility).ReconcileAsync());

        Assert.Equal(AgentRuntimeStatus.Queued,
            await db.AgentRuntimeInstances.Where(x => x.Id == broken.Id).Select(x => x.Status).SingleAsync());
        Assert.Equal(AgentRuntimeStatus.WaitingForMcpSession,
            await db.AgentRuntimeInstances.Where(x => x.Id == healthy.Id).Select(x => x.Status).SingleAsync());
        Assert.Single(runner.Starts);
    }

    [Fact]
    public async Task InterruptedStartingRuntimeWithoutContainer_FailsAndReleasesInstallationSlot()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = startedAt
        };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, startedAt, "Starting runtime container.");
        runtime.Events.Add(new AgentRuntimeEvent
        {
            Id = Guid.NewGuid(),
            AgentRuntimeInstanceId = runtime.Id,
            Status = AgentRuntimeStatus.Starting,
            Reason = runtime.Reason,
            OccurredAt = startedAt
        });
        db.AgentRuntimeInstances.Add(runtime);
        await db.SaveChangesAsync();
        var containers = new FakeRunner { InspectStatus = null };
        var manager = CreateManager(db, containers);

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.StartFailed, runtime.Status);
        Assert.Contains("interrupted", runtime.Reason);
        Assert.True(await manager.EnsureRuntimeQueuedAsync(installation.Id, "Retry chat.", interactive: true));
    }

    [Fact]
    public async Task InteractiveRuntime_RefreshesIdleDeadlineAndStopsAfterExpiry()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);
        await manager.EnsureRuntimeQueuedAsync(installation.Id, "Interactive request.", interactive: true);
        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        runtime.IdleDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        Assert.False(await manager.EnsureRuntimeQueuedAsync(installation.Id, "Interactive reuse.", interactive: true));
        Assert.True(runtime.IdleDeadlineAt > DateTimeOffset.UtcNow);

        runtime.ProviderInstanceId = "container-id";
        runtime.IsolationProviderId = "test-vm";
        runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow);
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow);
        runtime.TransitionTo(AgentRuntimeStatus.Running, DateTimeOffset.UtcNow.AddMinutes(-6));
        runtime.LastInteractiveActivityAt = DateTimeOffset.UtcNow.AddMinutes(-6);
        runtime.IdleDeadlineAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();

        await manager.ReconcileAsync();

        Assert.Equal(AgentRuntimeStatus.Cancelled, runtime.Status);
        Assert.Single(containers.Stops);
    }

    [Fact]
    public async Task RestartRuntime_StopsExistingContainerAndQueuesFreshInteractiveInstance()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        var current = RunningInstance(installation.Id);
        current.ProviderInstanceId = "old-container";
        current.IsolationProviderId = "test-vm";
        current.AgentInstallation = installation;
        db.AgentRuntimeInstances.Add(current);
        await db.SaveChangesAsync();
        var containers = new FakeRunner();
        var manager = CreateManager(db, containers);

        var queued = await manager.RestartRuntimeAsync(
            installation.Id,
            "Organization assignment changed.",
            interactive: true);

        Assert.True(queued);
        Assert.Equal(AgentRuntimeStatus.Cancelled, current.Status);
        Assert.Equal("old-container", Assert.Single(containers.Stops));
        var replacement = Assert.Single(
            await db.AgentRuntimeInstances.Where(x => x.Status == AgentRuntimeStatus.Queued).ToListAsync());
        Assert.True(replacement.IsInteractive);
    }

    [Fact]
    public async Task AlwaysOnInteractiveRuntime_HasNoIdleDeadline()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        await db.SaveChangesAsync();

        await CreateManager(db, new FakeRunner()).EnsureRuntimeQueuedAsync(
            installation.Id,
            "Interactive request.",
            interactive: true);

        var runtime = await db.AgentRuntimeInstances.SingleAsync();
        Assert.True(runtime.IsInteractive);
        Assert.NotNull(runtime.LastInteractiveActivityAt);
        Assert.Null(runtime.IdleDeadlineAt);
    }

    [Fact]
    public async Task Reconcile_RestartsStrandedConfigurationRefreshWithoutActiveWork()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        installation.Schedule!.ActivationMode = ActivationMode.OnDemand;
        installation.Schedule.NextTickAt = null;
        installation.SetupState = PluginSetupState.Ready;
        installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Refreshing;
        installation.DesiredConfigurationRevision = 2;
        installation.AppliedConfigurationRevision = 1;
        installation.ConfigurationSyncLastAttemptAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        var runtime = RunningInstance(installation.Id);
        db.AgentRuntimeInstances.Add(runtime);
        db.AgentWorkItems.Add(new AgentWorkItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = installation.BusinessId,
            AgentInstallationId = installation.Id,
            Kind = AgentWorkKind.ConfigurationUpdate,
            Name = "configuration.update",
            ProtectedPayload = [1],
            PayloadHash = "expired",
            CorrelationId = Guid.NewGuid().ToString("N"),
            SourceType = "configuration-control-plane",
            SourceId = "2",
            IdempotencyKey = $"configuration:{installation.Id:N}:2",
            Status = AgentWorkStatus.DeadLetter,
            AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            DeadlineAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
        });
        await db.SaveChangesAsync();
        var runner = new FakeRunner();

        await CreateManager(db, runner).ReconcileAsync();

        await db.Entry(installation).ReloadAsync();
        Assert.NotEqual(AgentConfigurationSyncStatus.Refreshing, installation.ConfigurationSyncStatus);
        Assert.Contains("without an acknowledgment", installation.ConfigurationSyncLastError,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AgentRuntimeStatus.Cancelled, runtime.Status);
        Assert.NotEmpty(runner.Starts);
    }

    [Fact]
    public void RuntimeModel_HasUniqueActiveInstallationIndex()
    {
        using var db = CreateDb();

        var index = db.Model.FindEntityType(typeof(AgentRuntimeInstance))!
            .GetIndexes()
            .Single(index => index.GetDatabaseName() == "UX_AgentRuntimeInstances_ActiveInstallation");

        Assert.True(index.IsUnique);
        Assert.Contains("'Queued'", index.GetFilter());
        Assert.Contains("'Stopping'", index.GetFilter());
    }

    [Fact]
    public async Task MissingBuiltArtifact_FailsBeforeAllocatingVmAndAllowsRebuild()
    {
        await using var db = CreateDb();
        var installation = await SeedAsync(db, due: false);
        var runner = new FakeRunner();
        installation.Schedule!.ActivationMode = ActivationMode.AlwaysOn;
        await db.SaveChangesAsync();
        var manager = CreateManager(db, runner, artifactExists: false);
        await manager.EnsureRuntimeQueuedAsync(installation.Id, "Test missing package");
        await manager.ReconcileAsync();
        Assert.Empty(runner.Starts);
        Assert.Equal(AgentPackageVersionStatus.Failed, installation.PackageVersion!.Status);
        Assert.NotNull(installation.Schedule!.AutomaticStartSuppressedAt);
        Assert.Contains("missing from Headquarters artifact storage", (await db.AgentRuntimeInstances.SingleAsync()).Reason);
    }

    private sealed class TestArtifactStore(bool exists) : IAgentArtifactStore
    {
        public Task<bool> ExistsAsync(string digest, CancellationToken cancellationToken = default) => Task.FromResult(exists);
        public Task<Stream> OpenReadAsync(string digest, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AgentArtifactReference> ImportAsync(Stream content, ArtifactImportDescriptor descriptor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private static AgentRuntimeManager CreateManager(
        CSweetDbContext db,
        IAgentWorkloadRunner runner,
        IAgentRuntimeEligibilityService? eligibility = null, bool artifactExists = true, AgentWorkInbox? workInbox = null,
        CSweet.Infrastructure.Compute.ComputeDefaultsService? computeDefaults = null)
    {
        if (runner is FakeRunner fake) fake.Db = db;
        return new(db, runner, new StaticGuestImageRegistry(), new TestAuditEventWriter(), Options.Create(new AgentRuntimeManagerOptions
        {
            RuntimeGuestImageVersion = "1.0",
            RuntimeGuestImageDigest = "sha256:" + new string('d', 64)
        }), NullLogger<AgentRuntimeManager>.Instance, eligibility ?? new AllowAllRuntimeEligibility(), new TestArtifactStore(artifactExists), computeDefaults, workInbox);
    }

    private sealed class AllowAllRuntimeEligibility : IAgentRuntimeEligibilityService
    {
        public Task<AgentRuntimeEligibility> EvaluateAsync(
            Guid installationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentRuntimeEligibility(true, null));
    }

    private sealed class DelegateRuntimeEligibility(
        Func<Guid, AgentRuntimeEligibility> evaluate) : IAgentRuntimeEligibilityService
    {
        public Task<AgentRuntimeEligibility> EvaluateAsync(
            Guid installationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(evaluate(installationId));
    }

    private sealed class StaticGuestImageRegistry : IGuestImageRegistry
    {
        public Task<GuestImageReference> ResolveAsync(
            GuestImageResolutionRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new GuestImageReference(
                request.LogicalImageId,
                string.IsNullOrWhiteSpace(request.Version) ? "1.0" : request.Version,
                "sha256:" + new string('d', 64),
                request.OperatingSystem,
                request.Architecture));
    }

    private static CSweetDbContext CreateDb() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<AgentInstallation> SeedAsync(CSweetDbContext db, string businessId = "business-1", bool due = true, int globalLimit = 10)
    {
        if (!await db.AgentRuntimeGlobalSettings.AnyAsync())
            db.AgentRuntimeGlobalSettings.Add(new AgentRuntimeGlobalSettings { Id = Guid.NewGuid(), EnableImportedAgents = true, GlobalMaxActiveWorkloads = globalLimit, PerBusinessMaxActiveWorkloads = 5, PerInstallationMaxActiveWorkloads = 1, DefaultWorkloadProcessLimit = 100, McpSessionTimeoutSeconds = 30, WorkloadStopGraceSeconds = 1, RemoveWorkloadsAfterCompletion = true });
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), PackageSourceId = Guid.NewGuid(), CommitSha = new string('a', 40), ManifestDigest = new string('b', 64), ManifestJson = "{}", AgentId = "com.example.agent", AgentName = "Agent", Version = "1.0.0", PublisherId = "example", PublisherName = "Example", RuntimeType = "dotnet-project", ProjectPath = "src/Example.Agent.csproj", WarningsJson = "[]", Status = AgentPackageVersionStatus.Built, PackagePath = "artifact:agent", PackageDigest = new string('c', 64), ArtifactSignature = "test-signature", ImportedAt = DateTimeOffset.UtcNow };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), PackageVersionId = package.Id, BusinessId = businessId, IsEnabled = true, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, PackageVersion = package };
        installation.Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation.Id, MemoryMb = 512, CpuPercent = 50, MaxRuntimeSeconds = 60, ApprovedAt = DateTimeOffset.UtcNow };
        installation.Schedule = new AgentSchedule { Id = Guid.NewGuid(), AgentInstallationId = installation.Id, ActivationMode = ActivationMode.Scheduled, TickFrequencySeconds = 300, NextTickAt = due ? DateTimeOffset.UtcNow.AddSeconds(-1) : DateTimeOffset.UtcNow.AddHours(1), MaxRuntimeSeconds = 60, OverlapPolicy = OverlapPolicy.Skip, IsEnabled = true };
        db.AgentInstallations.Add(installation);
        await db.SaveChangesAsync();
        return installation;
    }

    private static AgentRuntimeInstance RunningInstance(
        Guid installationId,
        DateTimeOffset? establishedAt = null)
    {
        var sessionEstablishedAt = establishedAt ?? DateTimeOffset.UtcNow;
        var instance = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installationId, QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), BrokerTokenHash = new string('0', 64), RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5), IsolationProviderId = "test-vm" };
        instance.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow.AddMinutes(-1));
        instance.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow.AddMinutes(-1));
        instance.TransitionTo(AgentRuntimeStatus.Running, sessionEstablishedAt);
        return instance;
    }

    private static McpAgentSession SessionFor(
        AgentRuntimeInstance runtime,
        AgentInstallation installation,
        DateTimeOffset expiresAt) => new()
    {
        Id = Guid.NewGuid(),
        RuntimeInstanceId = runtime.Id,
        TickId = runtime.TickId,
        AgentInstallationId = installation.Id,
        OrganizationId = installation.BusinessId,
        PackageVersionId = installation.PackageVersionId,
        PackageDigest = installation.PackageVersion!.PackageDigest!,
        GrantRevision = 1,
        AccessTokenHash = new string('d', 64),
        EstablishedAt = expiresAt.AddMinutes(-10),
        LastRenewedAt = expiresAt.AddMinutes(-10),
        ExpiresAt = expiresAt
    };

    private sealed record StartedWorkload(
        RuntimeWorkloadSpecification Workload,
        Guid RuntimeInstanceId,
        Guid TickId,
        Guid InstallationId,
        string WorkloadToken);

    private sealed class FakeRunner : IAgentWorkloadRunner
    {
        public CSweetDbContext? Db { get; set; }
        public IsolationWorkloadStatus? InspectStatus { get; init; } = new(
            new IsolationWorkloadHandle("test-vm", Guid.NewGuid(), "vm-1", WorkloadKind.Runtime),
            IsolationWorkloadState.Running, IsolationTerminationReason.None, null, null, null, null, null);
        public Exception? StartException { get; init; }
        public Func<RuntimeWorkloadSpecification, Task>? BeforeStart { get; init; }
        public Func<Task<bool>>? HasSlot { get; init; }
        public async Task<IsolationWorkloadHandle> StartWhenReadyAsync(RuntimeWorkloadSpecification workload,
            AgentTrustLevel trustLevel, string? preferredProviderId, Func<Task> beginStart, CancellationToken cancellationToken)
        {
            if (HasSlot != null && !await HasSlot()) throw new AgentWorkloadCapacityUnavailableException("Office full");
            await beginStart();
            return await CreateAndStartAsync(workload, trustLevel, preferredProviderId, cancellationToken);
        }
        public Func<IsolationWorkloadHandle, Task>? BeforeStop { get; init; }
        public Exception? StopException { get; set; }
        public Exception? DestroyException { get; set; }
        public Exception? InspectException { get; set; }
        public bool ConfirmStop { get; set; } = true;
        public bool ConfirmDestroy { get; set; } = true;
        private readonly HashSet<string> stopped = [];
        private readonly HashSet<string> destroyed = [];
        public string Logs { get; init; } = string.Empty;
        public List<StartedWorkload> Starts { get; } = [];
        public List<string> Stops { get; } = [];
        public List<string> Removes { get; } = [];
        public async Task<IsolationWorkloadHandle> CreateAndStartAsync(RuntimeWorkloadSpecification workload, AgentTrustLevel trustLevel, string? preferredProviderId = null, CancellationToken cancellationToken = default)
        {
            if (BeforeStart is not null) await BeforeStart(workload);
            if (StartException is not null) throw StartException;
            var runtime = await (Db ?? throw new InvalidOperationException()).AgentRuntimeInstances
                .SingleAsync(x => x.Id == workload.WorkloadId, cancellationToken);
            Starts.Add(new StartedWorkload(
                workload, runtime.Id, runtime.TickId, runtime.AgentInstallationId, workload.BrokerLease.BootToken));
            return new IsolationWorkloadHandle("test-vm", workload.WorkloadId, "vm-1", WorkloadKind.Runtime);
        }
        public async Task StopAsync(IsolationWorkloadHandle handle, TimeSpan gracePeriod, CancellationToken cancellationToken = default)
        {
            Stops.Add(handle.ProviderInstanceId);
            if (BeforeStop is not null) await BeforeStop(handle);
            if (StopException is not null) throw StopException;
            if (ConfirmStop) stopped.Add(handle.ProviderInstanceId);
        }
        public Task<IsolationWorkloadStatus?> InspectAsync(IsolationWorkloadHandle handle, CancellationToken cancellationToken = default)
        {
            if (InspectException is not null) throw InspectException;
            return Task.FromResult(InspectStatus is null ? null : InspectStatus with { Handle = handle,
                State = destroyed.Contains(handle.ProviderInstanceId) ? IsolationWorkloadState.Destroyed :
                    stopped.Contains(handle.ProviderInstanceId) ? IsolationWorkloadState.Stopped : InspectStatus.State });
        }
        public Task DestroyAsync(IsolationWorkloadHandle handle, CancellationToken cancellationToken = default)
        {
            Removes.Add(handle.ProviderInstanceId);
            if (DestroyException is not null) throw DestroyException;
            if (ConfirmDestroy) destroyed.Add(handle.ProviderInstanceId);
            return Task.CompletedTask;
        }
        public Task<string> GetLogsAsync(IsolationWorkloadHandle handle, int maximumBytes, CancellationToken cancellationToken = default) => Task.FromResult(Logs);
    }
}
