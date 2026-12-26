using System.Text.Json;
using System.Text.Json.Serialization;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    internal IEnumerable<AgentCoordinationParticipant> SavedParticipants => people.Values;

    // PostgreSQL emits jsonb as objects and text JSON as strings. Restore only the
    // selected scalar columns. Relationships are fixed up by the isolated context.
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private void RestoreTables(JsonElement snapshot)
    {
        Assert.True(Db.Database.IsInMemory());
        Db.ChangeTracker.AutoDetectChangesEnabled = false;
        foreach (var relation in snapshot.EnumerateObject().Where(r => char.IsUpper(r.Name[0])))
        {
            var setType = Db.GetType().GetProperty(relation.Name)?.PropertyType.GenericTypeArguments.Single();
            var type = Db.Model.GetEntityTypes().SingleOrDefault(t => t.ClrType == setType || t.ClrType.Name == relation.Name)
                ?? throw new InvalidDataException(relation.Name);
            foreach (var row in relation.Value.EnumerateArray())
            {
                var entity = Activator.CreateInstance(type.ClrType)!;
                foreach (var column in type.GetProperties())
                {
                    if (!row.TryGetProperty(column.Name, out var value) || value.ValueKind == JsonValueKind.Null) continue;
                    var scalar = column.ClrType == typeof(DateTimeOffset?) && value.ValueKind == JsonValueKind.String &&
                        value.GetString() == "infinity" ? DateTimeOffset.MaxValue :
                        column.ClrType == typeof(string) && value.ValueKind != JsonValueKind.String
                        ? value.GetRawText() : value.Deserialize(column.ClrType, SnapshotJson);
                    Db.Entry(entity).Property(column.Name).CurrentValue = scalar;
                }
                Db.Add(entity);
            }
        }
        Db.ChangeTracker.AutoDetectChangesEnabled = true;
    }

    public async Task RestoreCloseoutAsync(JsonElement snapshot)
    {
        RestoreTables(snapshot);
        studio.Board = Db.WorkBoards.Local.Single();
        studio.Org = studio.Board.OrganizationId;
        studio.Project = studio.Board.WorkstreamId!.Value;
        ProfileDigest = Db.Workstreams.Local.Single().ProfileDefinitionDigest!;
        Db.CoreOrganizations.Add(new() { Id = Organization, Name = "Saved company" });
        var members = new List<AgentTeammate>();
        foreach (var row in snapshot.GetProperty("people").EnumerateArray())
        {
            var person = new OrganizationUser { Id = row.GetProperty("Id").GetGuid(), OrganizationId = Organization,
                EmployeeType = EmployeeType.Agent,
                AgentInstallationId = row.GetProperty("AgentInstallationId").GetGuid(), IsActive = row.GetProperty("IsActive").GetBoolean(),
                ReportsToOrganizationUserId = row.GetProperty("ReportsToOrganizationUserId").Deserialize<Guid?>() };
            Assert.True(row.GetProperty("IsEnabled").GetBoolean());
            Assert.Equal("Active", row.GetProperty("RevisionStatus").GetString());
            var role = row.GetProperty("AgentId").GetString()!.Replace("com.csweet.video-game-", "") switch
            {
                "producer" => "game-producer",
                "engineer" => "game-engineer",
                "technical-director" => "game-technical-director",
                "director" => "game-director",
                "qa" => "game-quality-assurance",
                "creative-director" => "creative-director",
                var unknown => throw new InvalidDataException(unknown)
            };
            Db.CoreOrganizationUsers.Add(person);
            AddParticipant(person, row.GetProperty("DisplayName").GetString()!, role, members);
            switch (role)
            {
                case "game-producer": studio.Manager = person; break;
                case "game-technical-director": studio.Technical = person; break;
                case "game-engineer": studio.Author = person; break;
                case "game-quality-assurance": studio.Qa = person; break;
            }
        }
        Assert.Equal(people.Values.Single(p => p.Role == "game-director").OrganizationUserId, studio.Manager.ReportsToOrganizationUserId);
        var repo = Db.WorkDeliveryPlans.Local.SelectMany(p => WorkDeliveryService.Branches(p))
            .Select(b => b.RepositoryId).Distinct().Single();
        var connection = new SourceControlConnection { Id = Guid.NewGuid(), OrganizationId = Organization,
            Provider = SourceControlProvider.InternalGit, Status = SourceControlConnectionStatus.Connected };
        studio.Repositories.Add(repo);
        Db.SourceControlRepositories.Add(new() { Id = repo, OrganizationId = Organization,
            Connection = connection, ConnectionId = connection.Id, Name = "Repository", DefaultBranch = "main",
            Status = SourceControlRepositoryStatus.Ready });
        Db.TeamRepositoryPolicies.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, TeamId = Team, RepositoryId = repo });
        await InitializeBrokersAsync(Db.OrganizationTeams.Local.Single(), members);
        Db.ChangeTracker.Clear();
    }

    public void ConnectCloseout(AgentTestRuntime runtime)
    {
        foreach (var action in new[] { PlatformCapabilities.TeamRosterReadV2, PlatformCapabilities.WorkstreamRead })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(Gabriel, action, input));
        runtime.RegisterCapability<W.CoordinateWorkDeliveryCorrectionRequest, W.WorkDeliveryPlanResponse>(
            W.WorkDeliveryCapabilities.Correct, (r, ct) => studio.Service.CoordinateCorrectionAsync(Organization, Gabriel.OrganizationUserId, r, ct));
    }

    private CSweet.Application.Setup.IAgentRuntimeManager? replayRuntime;

    public void UseConcurrentDispatch() => replayRuntime = new ConcurrentRuntime(this);

    // Unlike the single-ticket fixture, one installation may be woken for different tasks.
    // The orchestrator still enforces each policy limit and each stage may have one active attempt.
    private sealed class ConcurrentRuntime(FreshTeamSprintPlatform platform) : CSweet.Application.Setup.IAgentRuntimeManager
    {
        public async Task<bool> EnsureRuntimeQueuedAsync(Guid id, string reason, bool interactive = false, CancellationToken cancellationToken = default)
        {
            var active = await platform.Db.WorkExecutionAttempts.AsNoTracking().Where(a =>
                a.StageExecution!.AgentInstallationId == id && (a.Status == WorkExecutionAttemptStatus.Pending ||
                a.Status == WorkExecutionAttemptStatus.Running)).ToListAsync(cancellationToken);
            Assert.NotEmpty(active);
            Assert.All(active.GroupBy(a => a.StageExecutionId), group => Assert.Single(group));
            Assert.All(active.GroupBy(a => a.AgentWorkItemId), group => Assert.Single(group));
            return true;
        }

        public Task<bool> RestartRuntimeAsync(Guid id, string reason, bool interactive = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> EnsureAlwaysOnRuntimesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ProcessDueSchedulesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ReconcileAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    public async Task AssertNoSecondLeaseAsync(AgentCoordinationParticipant worker, bool live, Guid stageId, Guid workId)
    {
        var attempt = Assert.Single(await Db.WorkExecutionAttempts.AsNoTracking().Where(a =>
            a.StageExecutionId == stageId).ToArrayAsync());
        Assert.Equal(workId, attempt.AgentWorkItemId);
        if (replayRuntime != null) return; // A second claim could legitimately consume another task.
        var original = session;
        try { Assert.Null(await ClaimAsync(worker, useModelRuntime: live)); }
        finally { session = original; }
    }

    public async Task PulseCloseoutAsync()
    {
        Db.ChangeTracker.Clear();
        await Dispatcher(new(Db, protection, clock)).PulseAsync();
        Db.ChangeTracker.Clear();
    }
}
