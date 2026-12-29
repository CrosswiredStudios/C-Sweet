using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;

namespace CSweet.UnitTests;

public sealed class WorkOrchestrationPolicyValidatorTests
{
    private static readonly WorkOrchestrationRetryPolicy Retry = new();

    [Theory]
    [InlineData("Queue", "other", "transition.missing_outcome")]
    [InlineData("ManagerApproval", "approved", "transition.missing_outcome")]
    [InlineData("ManagerApproval", "rejected", "transition.missing_outcome")]
    [InlineData("Terminal", "ready", "transition.terminal")]
    public void Fixed_stages_require_exactly_the_exits_the_runtime_can_take(string kind, string exit, string code)
    {
        var errors = WorkOrchestrationPolicyValidator.Validate("start", WorkMergeModes.ManagerApproval,
            new(4, 4, 2, 1, 1), [Stage("start", kind), Stage("done", "Terminal", successful: true)],
            [new("start", exit, "done")], new HashSet<Guid>());
        Assert.Contains(errors, error => error.Code == code && error.StageKey == "start");
    }

    [Fact]
    public void Bounded_and_unbounded_edges_are_independent_across_all_three_stage_graphs()
    {
        // Each pair can be absent, unlimited or bounded. The oracle enumerates simple cycles
        // of length two and three instead of calling the production graph traversal.
        string[] keys = ["author", "inspect", "review"];
        var pairs = (from a in keys from b in keys where a != b select (a, b)).ToArray();
        var stages = keys.Select(k => Stage(k, "AgentExecution")).Append(Stage("done", "Terminal", successful: true)).ToArray();
        for (var shape = 0; shape < 729; shape++)
        {
            var edges = keys.Select(k => new WorkOrchestrationTransitionDefinition(k, "finish", "done")).ToList();
            var unlimited = new HashSet<(string, string)>();
            var digits = shape;
            foreach (var (a, b) in pairs)
            {
                var mode = digits % 3;
                digits /= 3;
                if (mode == 0) continue;
                if (mode == 1) unlimited.Add((a, b));
                edges.Add(new(a, b, b, mode == 1 ? null : 2));
            }
            var expected = unlimited.Any(edge => unlimited.Contains((edge.Item2, edge.Item1)) ||
                keys.Any(k => unlimited.Contains((edge.Item2, k)) && unlimited.Contains((k, edge.Item1))));
            var errors = WorkOrchestrationPolicyValidator.Validate(keys[0], WorkMergeModes.ManagerApproval,
                new(4, 4, 2, 1, 1), stages, edges, new HashSet<Guid>());
            Assert.True(expected == errors.Any(e => e.Code == "transition.unbounded_cycle"), $"Graph {shape}");
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, false)]
    public void Self_loop_reports_the_exact_cycle_only_when_unbounded(int? limit, bool invalid)
    {
        var errors = WorkOrchestrationPolicyValidator.Validate("score", WorkMergeModes.ManagerApproval,
            new(4, 4, 2, 1, 1), [Stage("score", "AgentExecution"), Stage("done", "Terminal", successful: true)],
            [new("score", "inspect", "score", limit), new("score", "finish", "done")], new HashSet<Guid>());
        if (invalid) Assert.Contains("score -> score", Assert.Single(errors).Message);
        else Assert.Empty(errors);
    }

    [Fact]
    public void Assigned_task_policy_accepts_completion_from_one_agent_without_a_repository()
    {
        var working = Guid.NewGuid();
        var done = Guid.NewGuid();
        var policy = CSweet.Contracts.WorkManagement.AssignedTaskPolicy.Create(working, done, "assigned");
        Assert.Empty(WorkOrchestrationPolicyValidator.Validate(policy.InitialStageKey, policy.MergeMode,
            policy.Concurrency, policy.Stages, policy.Transitions, new HashSet<Guid> { working, done }));
        Assert.Equal("AgentExecution", policy.Stages.Single(s => s.Key == policy.InitialStageKey).StageType);
        Assert.Equal("completed", Assert.Single(policy.Transitions).OutcomeCode);
        Assert.Equal(done, policy.Stages.Single(s => s.IsSuccessfulTerminal).ColumnId);
    }

    [Fact]
    public void ValidSoftwareGraph_WithBoundedQaReturn_IsAccepted()
    {
        var column = Guid.NewGuid();
        var errors = WorkOrchestrationPolicyValidator.Validate(
            "ready", WorkMergeModes.ManagerApproval,
            new(100, 25, 10, 5, 1),
            [
                Stage("ready", WorkOrchestrationStageTypes.Queue, column),
                Stage("development", WorkOrchestrationStageTypes.AgentExecution, column),
                Stage("quality", WorkOrchestrationStageTypes.AgentExecution, column),
                Stage("done", WorkOrchestrationStageTypes.Terminal, column, true)
            ],
            [
                new("ready", "ready", "development"),
                new("development", "completed", "quality"),
                new("quality", "changes_requested", "development", 3),
                new("quality", "passed", "done")
            ],
            new HashSet<Guid> { column });

        Assert.Empty(errors);
    }

    [Fact]
    public void BrokerSoftwareTemplate_IsAccepted()
    {
        var ready = Guid.NewGuid();
        var development = Guid.NewGuid();
        var devComplete = Guid.NewGuid();
        var quality = Guid.NewGuid();
        var readyToMerge = Guid.NewGuid();
        var done = Guid.NewGuid();
        var columns = new HashSet<Guid>
        {
            ready, development, devComplete, quality, readyToMerge, done
        };
        var errors = WorkOrchestrationPolicyValidator.Validate(
            "ready", WorkMergeModes.ManagerApproval,
            new(100, 25, 10, 5, 1),
            [
                Stage("ready", WorkOrchestrationStageTypes.Queue, ready),
                Stage("development", "MemberExecution", development),
                Stage("dev-complete", WorkOrchestrationStageTypes.Queue, devComplete),
                Stage("quality", "MemberExecution", quality),
                Stage("merge-decision", WorkOrchestrationStageTypes.ManagerApproval, readyToMerge),
                new("governed-merge", "Governed merge", WorkOrchestrationStageTypes.TrustedPlatformAction,
                    readyToMerge, "", "{}", "{}", 300, 1, Retry, GovernedMergeWorkActionExecutor.ActionName),
                Stage("done", WorkOrchestrationStageTypes.Terminal, done, true),
                Stage("cancelled", WorkOrchestrationStageTypes.Terminal, done)
            ],
            [
                new("ready", "ready", "development"),
                new("development", "completed", "dev-complete"),
                new("dev-complete", "ready", "quality"),
                new("quality", "passed", "merge-decision"),
                new("quality", "changes_requested", "development", 3),
                new("merge-decision", "approved", "governed-merge"),
                new("merge-decision", "rejected", "cancelled"),
                new("governed-merge", "merged", "done")
            ],
            columns);

        Assert.True(errors.Count == 0,
            string.Join(Environment.NewLine, errors.Select(x => $"{x.Code}: {x.Message}")));
    }

    [Theory]
    [InlineData("git.governed-merge.v1", "merged", "stage.platform_action")]
    [InlineData(GovernedMergeWorkActionExecutor.ActionName, "unavailable", "transition.missing_outcome")]
    public void Unregistered_and_impossible_trusted_actions_fail_before_dispatch(string action, string exit, string expected)
    {
        var errors = WorkOrchestrationPolicyValidator.Validate("merge", WorkMergeModes.ManagerApproval,
            new(2, 2, 2, 1, 1), [Stage("merge", "TrustedPlatformAction") with { PlatformAction = action },
                Stage("done", "Terminal", successful: true)], [new("merge", exit, "done")], new HashSet<Guid>());
        Assert.Contains(errors, e => e.Code == expected && e.StageKey == "merge");
    }

    [Fact]
    public void UnboundedCycle_IsRejectedDeterministically()
    {
        var errors = WorkOrchestrationPolicyValidator.Validate(
            "a", WorkMergeModes.ManagerApproval,
            new(1, 1, 1, 1, 1),
            [
                Stage("a", WorkOrchestrationStageTypes.Queue),
                Stage("b", WorkOrchestrationStageTypes.AgentExecution),
                Stage("done", WorkOrchestrationStageTypes.Terminal, successful: true)
            ],
            [new("a", "ready", "b"), new("b", "again", "a"), new("b", "done", "done")],
            new HashSet<Guid>());

        Assert.Contains(errors, x => x.Code == "transition.unbounded_cycle");
    }

    [Fact]
    public void InvalidSchemaAndForeignColumn_AreRejected()
    {
        var errors = WorkOrchestrationPolicyValidator.Validate(
            "run", WorkMergeModes.Automatic,
            new(1, 1, 1, 1, 1),
            [
                new("run", "Run", WorkOrchestrationStageTypes.AgentExecution, Guid.NewGuid(),
                    "", "{", "{}", 60, null, Retry),
                Stage("done", WorkOrchestrationStageTypes.Terminal, successful: true)
            ],
            [new("run", "completed", "done")],
            new HashSet<Guid>());

        Assert.Contains(errors, x => x.Code == "stage.schema");
        Assert.Contains(errors, x => x.Code == "stage.column");
    }

    [Fact]
    public void MemberExecution_UsesTheExactAssigneeTypeForRuntimeState()
    {
        var humanItem = new WorkItemExecution { Id = Guid.NewGuid() };
        var agentItem = new WorkItemExecution { Id = Guid.NewGuid() };
        var humanId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var stage = new WorkOrchestrationStage
        {
            Id = Guid.NewGuid(),
            Key = "delivery",
            Name = "Delivery",
            Type = WorkOrchestrationStageType.MemberExecution
        };

        WorkOrchestrationService.CreateStageExecution(
            humanItem, stage,
            [new CSweet.Domain.WorkManagement.WorkItemStageAssignment
            {
                StageKey = "delivery",
                PrincipalKind = WorkOrchestrationPrincipalKind.Human,
                OrganizationUserId = humanId
            }], Guid.NewGuid(), DateTimeOffset.UtcNow);
        WorkOrchestrationService.CreateStageExecution(
            agentItem, stage,
            [new CSweet.Domain.WorkManagement.WorkItemStageAssignment
            {
                StageKey = "delivery",
                PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                AgentInstallationId = installationId
            }], Guid.NewGuid(), DateTimeOffset.UtcNow);

        Assert.Equal(WorkStageExecutionStatus.WaitingForHuman, Assert.Single(humanItem.Stages).Status);
        Assert.Equal(humanId, Assert.Single(humanItem.Stages).OrganizationUserId);
        Assert.Equal(WorkStageExecutionStatus.Pending, Assert.Single(agentItem.Stages).Status);
        Assert.Equal(installationId, Assert.Single(agentItem.Stages).AgentInstallationId);
    }

    [Fact]
    public void FutureStaffStageWithoutAssignment_BlocksWithExplicitStaffingReason()
    {
        var workTask = new WorkTask { Id = Guid.NewGuid() };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), WorkItem = workTask };
        var stage = new WorkOrchestrationStage
        {
            Id = Guid.NewGuid(),
            Key = "quality",
            Name = "Quality",
            Type = WorkOrchestrationStageType.AgentExecution
        };

        WorkOrchestrationService.CreateStageExecution(
            item, stage, [], Guid.NewGuid(), DateTimeOffset.UtcNow);

        var execution = Assert.Single(item.Stages);
        Assert.Equal(WorkStageExecutionStatus.Blocked, execution.Status);
        Assert.Equal(WorkOrchestrationPrincipalKind.Unassigned, execution.PrincipalKind);
        Assert.Equal("staffing.assignment_missing", execution.LastError);
        Assert.Equal("staffing.assignment_missing", item.BlockedReason);
        Assert.Equal(WorkTaskStatus.Blocked, workTask.Status);
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"detail":{"type":"string","pattern":"x"}}}""")]
    [InlineData("""{"type":"array","items":{"$ref":"#/unknown"}}""")]
    public void Unsupported_nested_constraints_prevent_a_publishable_definition(string schema)
    {
        var start = Stage("start", "AgentExecution") with { OutputSchemaJson = schema };
        var analysis = WorkOrchestrationPolicyValidator.Analyze("start", WorkMergeModes.ManagerApproval,
            new(4, 4, 2, 1, 1), [start, Stage("done", "Terminal", successful: true)],
            [new("start", "completed", "done")], new HashSet<Guid>());
        Assert.False(analysis.IsValid);
        Assert.Null(analysis.Definition);
        Assert.Contains(analysis.Errors, error => error.Code == "stage.schema" && error.StageKey == "start");
    }

    private static WorkOrchestrationStageDefinition Stage(
        string key, string type, Guid? column = null, bool successful = false) =>
        new(key, key, type, column, "", "{}", "{}", 60, null, Retry, null, successful);
}
