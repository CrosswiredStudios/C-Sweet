using CSweet.Agent.SDK;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Plugins;
using CSweet.Infrastructure.Setup;

namespace CSweet.Infrastructure.Agents;

/// <summary>Platform-owned access policy. Match exact broker operations, never role, publisher,
/// catalog claims, model output, or a provider's self-declared RiskClass.</summary>
internal static class AgentAccessPolicy
{
    internal static AgentRiskSummary Summary(AgentAccessAssessment assessment) =>
        new(assessment.Risk.ToString(), assessment.Reason);

    internal static AgentAccessAssessment Requested(PluginManifest manifest) =>
        Assess(manifest, AgentImportPreviewService.GrantRequiredCapabilities(manifest),
            manifest.Events.Subscribes, AgentImportPreviewService.WebGrantTokens(manifest));

    internal static AgentAccessAssessment Assess(PluginManifest manifest, IReadOnlyList<string> capabilities,
        IReadOnlyList<string> subscriptions, IReadOnlyList<string> network)
    {
        // A provider binding needs owner review even if its name matches a rated platform operation.
        if (manifest.Requires.Any(x => x.Dependency is not null && capabilities.Contains(x.Name)))
            return new(AgentAccessRisk.Unclassified, "Provider-bound access");

        var result = new AgentAccessAssessment(AgentAccessRisk.Minimal, "Basic internal access");
        void Include(AgentAccessRisk risk, string reason)
        {
            if (result.Risk != AgentAccessRisk.Unclassified && (risk == AgentAccessRisk.Unclassified || risk > result.Risk))
                result = new(risk, reason);
        }

        // A read-only finance operation can include bank activity. Independent account approvals still apply.
        if (capabilities.Contains("platform.finance-profile.read.v1"))
            Include(AgentAccessRisk.High, "Financial records, including authorized bank activity");
        if (manifest.Credentials.Count > 0 || manifest.Connections.Count > 0 || manifest.Accounts is not null ||
            manifest.Configuration.Any(field => field.Secret))
            Include(AgentAccessRisk.High, "Credentials, secrets or connected accounts");
        if (capabilities.Contains("compute.execute.v1"))
            Include(AgentAccessRisk.Medium, capabilities.Contains("runtime.internet.public.v1")
                ? "Isolated code execution and public internet access" : "Isolated code execution");
        if (capabilities.Contains("platform.artifact.create.v1"))
            Include(AgentAccessRisk.Low, "Create and share project content");
        foreach (var key in capabilities.Order(StringComparer.Ordinal))
            Include(Capability(key), key);
        foreach (var subscription in subscriptions.Order(StringComparer.Ordinal))
            Include(Subscription(subscription), subscription);
        foreach (var grant in network.Order(StringComparer.Ordinal))
            Include(Network(grant), "Network access");

        if (capabilities.Contains("compute.execute.v1") && capabilities.Contains("web.request.v1"))
            Include(AgentAccessRisk.High, "Code execution combined with outbound web requests");
        return result;
    }

    // These exact read-only destinations are used for dependency restoration in isolated workspaces.
    // All other parseable web grants require High. An unfamiliar grant format always needs a human.
    private static AgentAccessRisk Network(string grant)
    {
        if (grant == "all-public") return AgentAccessRisk.High;
        if (grant is "http|https://api.nuget.org:443/|GET|||runtime" or
            "http|https://registry.npmjs.org:443/|GET|||runtime" or
            "http|https://pypi.org:443/|GET|||runtime" or
            "http|https://files.pythonhosted.org:443/|GET|||runtime")
            return AgentAccessRisk.Medium;
        return grant.Split('|') is ["http", var endpoint, _, _, _, "runtime" or "bootstrap"] &&
            Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? AgentAccessRisk.High : AgentAccessRisk.Unclassified;
    }

    // Compute lifecycle grants apply to the agent's own isolated work environments.
    // Infrastructure operations and broad internet access are rated separately.
    internal static AgentAccessRisk Capability(string key) => key switch
    {
        "agent.onboarding.complete.v1" or
        "communication.chat.read.v1" or
        "communication.coordination.read.v1" or
        "platform.agent-operating-state.read.v1" or
        "platform.agent-operating-state.write.v1" or
        "platform.llm.chat-stream.v1" or
        "work.calendar.read.v1" or
        "work.item.comments.read" or
        "work.item.read" or
        "work.personal-todo.read.v1" => AgentAccessRisk.Minimal,

        "business-affairs.filing-guide.v1" or
        "business-affairs.formation-checklist.v1" or
        "business-affairs.ip-inventory.v1" or
        "business-affairs.official-source.v1" or
        "business-affairs.record-checklist.v1" or
        "communication.chat.create.v1" or
        "communication.chat.modify.v1" or
        "communication.coordination.cancel.v1" or
        "communication.coordination.list.v1" or
        "communication.coordination.respond.v1" or
        "communication.coordination.resume.v1" or
        "communication.coordination.start-board.v1" or
        "communication.coordination.start-work.v1" or
        "communication.coordination.start.v1" or
        "communication.message.send.v1" or
        "creator.media.captions.v1" or
        "creator.tiktok.prepare.v1" or
        "generative-art.storyboard.v1" or
        "management.product-escalation.v1" or
        "management.product-plan.review.v1" or
        "management.product-role-brief.v1" or
        "platform.agent-catalog.search.v1" or
        "platform.approval.propose.v1" or
        "platform.artifact-package.create.v1" or
        "platform.artifact-package.decide.v1" or
        "platform.artifact-package.read.v1" or
        "platform.artifact-package.submit.v1" or
        "platform.artifact.create.v1" or
        "platform.artifact.decide.v1" or
        "platform.artifact.decide.v2" or
        "platform.artifact.read.v1" or
        "platform.artifact.request-access.v1" or
        "platform.artifact.revise.v1" or
        "platform.artifact.submit.v1" or
        "platform.build.read.v2" or
        "platform.business-pattern.search.v1" or
        "platform.business-profile.propose-update.v1" or
        "platform.business-profile.read.v1" or
        "platform.chief-leadership.assess.v1" or
        "platform.chief-leadership.capture-focus.v1" or
        "platform.chief-leadership.present-focus.v1" or
        "platform.chief-leadership.read.v1" or
        "platform.decision.read.v1" or
        "platform.decision.request.v1" or
        "platform.engagement-inbox.upsert.v1" or
        "platform.evaluation-session.plan.v1" or
        "platform.evaluation-session.read.v1" or
        "platform.evaluation-session.report.v1" or
        "platform.execution-checkpoint.read.v1" or
        "platform.execution-checkpoint.write.v1" or
        "platform.hiring-candidate.select.v1" or
        "platform.hiring-policy.read.v1" or
        "platform.hiring-recommendation.list.v1" or
        "platform.hiring-recommendation.upsert.v1" or
        "platform.hiring-recommendation.withdraw.v1" or
        "platform.management-cycle.read.v1" or
        "platform.management.incident.forward.v1" or
        "platform.management.incident.presentation.update.v1" or
        "platform.management.incident.read.v1" or
        "platform.management.incident.report.v1" or
        "platform.management.incident.resolution.read.v1" or
        "platform.management.portfolio.read.v1" or
        "platform.management.resource-change.propose.v1" or
        "platform.management.resource-change.read.v1" or
        "platform.management.staffing-replenishment.propose.v1" or
        "platform.management.staffing-replenishment.read.v1" or
        "platform.management.status-report.v1" or
        "platform.media-asset.reference.v1" or
        "platform.media-job.cancel.v1" or
        "platform.media-job.read.v1" or
        "platform.media-provider.catalog.read.v1" or
        "platform.metric-snapshot.write.v1" or
        "platform.organization.snapshot.read.v1" or
        "platform.pipeline.software.v1" or
        "platform.pipeline.propose.v1" or
        "platform.pipeline.qa-artifact.v1" or
        "platform.pipeline.read.v1" or
        "platform.preview.read.v2" or
        "platform.project-approval.read.v1" or
        "platform.project-assignment.read.v1" or
        "platform.project-health.diagnostics.read.v1" or
        "platform.project-health.read.v1" or
        "platform.release-readiness.read.v1" or
        "platform.release-readiness.submit.v1" or
        "platform.resource.read.v1" or
        "platform.resource.request.v1" or
        "platform.synchronization-checkpoint.v1" or
        "platform.team-roster.read.v1" or
        "platform.team-roster.read.v2" or
        "platform.toolchain.catalog.read.v2" or
        "platform.user-action.suggest.v1" or
        "platform.user-input.request.v1" or
        "platform.validation.read.v2" or
        "platform.workforce-plan.propose.v1" or
        "platform.workforce.search.v1" or
        "platform.workstream.change.propose.v1" or
        "platform.workstream.delivery.complete.v1" or
        "platform.workstream.lifecycle.advance.v1" or
        "platform.workstream.gate.read.v1" or
        "platform.workstream.gate.submit.v1" or
        "platform.workstream.plan.propose.v1" or
        "platform.workstream.plan.propose.v2" or
        "platform.workstream.read.v1" or
        "product-management.context.update.v1" or
        "product-management.plan.v1" or
        "software-architecture.design.v2" or
        "software-architecture.publish-plan.v2" or
        "software-architecture.publish-story-tasks.v1" or
        "work.board.columns.configure" or
        "work.board.configure" or
        "work.board.create" or
        "work.board.read" or
        "work.calendar.cancel.v1" or
        "work.calendar.create.v1" or
        "work.calendar.schedule.v1" or
        "work.calendar.update.v1" or
        "work.delegation.cancel.v1" or
        "work.delegation.create.v1" or
        "work.delegation.publish.v1" or
        "work.delegation.read.v1" or
        "work.delegation.respond.v1" or
        "work.delivery.accept.v1" or
        "work.delivery.configure.v1" or
        "work.delivery.correction.coordinate.v1" or
        "work.delivery.evidence.read.v1" or
        "work.delivery.read.v1" or
        "work.delivery.recover.v1" or
        "work.flow-metrics.read.v1" or
        "work.issues.commission.v1" or
        "work.issues.proposal.decide.v1" or
        "work.issues.propose.v1" or
        "work.issues.read.v1" or
        "work.issues.reconcile.v1" or
        "work.item.cancel" or
        "work.item.comment" or
        "work.item.comment.delete.v1" or
        "work.item.comment.update.v1" or
        "work.item.create" or
        "work.item.delivery.finalize" or
        "work.item.estimate" or
        "work.item.move" or
        "work.item.planning.change-set.v1" or
        "work.item.planning.revise.v1" or
        "work.item.types.read.v1" or
        "work.orchestration.cancel" or
        "work.orchestration.preflight" or
        "work.orchestration.profile.configure.v1" or
        "work.orchestration.read" or
        "work.orchestration.replan.v1" or
        "work.orchestration.retry" or
        "work.orchestration.software-template.configure" or
        "work.personal-plan.create.v1" or
        "work.personal-plan.report-task.v1" or
        "work.personal-todo.activate.v1" or
        "work.personal-todo.add.v1" or
        "work.personal-todo.archive.v1" or
        "work.personal-todo.block.v1" or
        "work.personal-todo.claim.v1" or
        "work.personal-todo.complete.v1" or
        "work.personal-todo.defer.v1" or
        "work.personal-todo.release.v1" or
        "work.personal-todo.reorder.v1" or
        "work.personal-todo.requeue.v1" or
        "work.personal-todo.update.v1" or
        "work.project-delivery.prepare.v1" or
        "work.project-intake.assistance-list.v1" or
        "work.project-intake.choose.v1" or
        "work.project-intake.discover.v1" or
        "work.project-intake.list.v1" or
        "work.project-intake.manager-request.v1" or
        "work.project-intake.manager-setup.v1" or
        "work.project-intake.read.v1" or
        "work.project-intake.retain.v1" or
        "work.project-intake.start.v1" or
        "work.recovery.read.v1" or
        "work.sprint.capacity.manage" or
        "work.sprint.carryover" or
        "work.sprint.create" or
        "work.sprint.read" or
        "work.sprint.report.read" or
        "work.sprint.scope.manage" or
        "work.tracking.follow.v1" or
        "work.tracking.pending.v1" or
        "work.tracking.processed.v1" or
        "work.tracking.progress.v1" or
        "work.tracking.read.v1" or
        "work.tracking.unfollow.v1" => AgentAccessRisk.Low,

        "compute.destroy.v1" or
        "compute.execute.v1" or
        "compute.list.v1" or
        "compute.local-test-links.v1" or
        "compute.provision.v1" or
        "compute.read.v1" or
        "compute.start.v1" or
        "compute.stop.v1" or
        "git.merge.review.v2" or
        "git.history.read.v1" or
        "git.workspace.cleanup.v2" or
        "git.workspace.inspect.v2" or
        "git.workspace.prepare.v2" or
        "git.workspace.publish.v2" or
        "git.workspace.refresh.v2" or
        "git.workspace.sync.v1" or
        "memory.business.propose.v1" or
        "memory.business.read.v1" or
        "network.inbound.v1" or
        "network.publish-port.v1" or
        "platform.budget.evaluate.v1" or
        "platform.build.request.v2" or
        "platform.connector.action.cancel.v1" or
        "platform.connector.action.read.v1" or
        "platform.management.resource-change.decide.v1" or
        "platform.media-job.request.v1" or
        "platform.memory.query.v1" or
        "platform.memory.write.v1" or
        "platform.preview.create.v2" or
        "platform.publication.propose.v1" or
        "platform.workstream.gate.decide.v1" or
        "runtime.internet.public.v1" or
        "source-control.merge-preference.change.v1" or
        "source-control.merge-preference.read.v1" or
        "source-control.personal-work.prepare.v1" or
        "source-control.personal-work.reserve.v1" or
        "source-control.repository.team-options.v2" or
        "source-control.task-review.decide.v1" or
        "source-control.task-review.list.v1" or
        "source-control.task-review.quality.v1" or
        "source-control.task-review.read.v1" or
        "source-control.task-review.submit.v1" or
        "web.fetch.v1" or
        "web.request.v1" or
        "web.research.read.v1" or
        "web.research.search.v1" or
        "work.delivery.control.v1" or
        "work.item.approval.decide.v1" or
        "work.orchestration.approval.decide" or
        "work.orchestration.start" or
        "work.project-intake.staffing.v1" => AgentAccessRisk.Medium,

        "git.merge.authorize.v2" or
        "memory.user.propose.v1" or
        "memory.user.read.v1" or
        "network.outbound.v1" or
        "platform.business-profile.update-explicit.v1" or
        "platform.chief-leadership.control.v1" or
        "platform.connector.action.request.v1" or
        "platform.decision.decide.v1" or
        "platform.finance-profile.propose-update.v1" or
        "platform.finance-profile.read.v1" or
        "platform.hiring-delegation.submit.v1" or
        "platform.hiring-policy.capture-decision.v1" or
        "platform.infrastructure.change.propose.v1" or
        "platform.infrastructure.change.read.v1" or
        "platform.infrastructure.deployment-contract.publish.v1" or
        "platform.infrastructure.environment.read.v1" or
        "platform.infrastructure.file-transfer.v1" or
        "platform.infrastructure.operation.execute.v1" or
        "platform.infrastructure.reconcile.v1" or
        "platform.infrastructure.state.write.v1" or
        "platform.managed-action.execute.v1" or
        "platform.media.transfer.v1" or
        "platform.project-approval.decide.v1" or
        "platform.publication.queue.v1" or
        "platform.resource.decide.v1" or
        "source-control.repository.provision.v2" or
        "youtube.api.analytics.summary.v1" or
        "youtube.api.caption.list.v1" or
        "youtube.api.channel.read.v1" or
        "youtube.api.comment-replies.list.v1" or
        "youtube.api.comment-threads.list.v1" or
        "youtube.api.comment.read.v1" or
        "youtube.api.comment.reply.v1" or
        "youtube.api.live-broadcast.read.v1" or
        "youtube.api.live-stream.read.v1" or
        "youtube.api.member.list.v1" or
        "youtube.api.membership-level.list.v1" or
        "youtube.api.playlist-items.list.v1" or
        "youtube.api.playlist.list.v1" or
        "youtube.api.video-category.list.v1" or
        "youtube.api.video.metadata.update.v1" or
        "youtube.api.video.read.v1" or
        "youtube.api.video.upload.v1" => AgentAccessRisk.High,

        _ => AgentAccessRisk.Unclassified
    };

    internal static AgentAccessRisk Subscription(string key) => key switch
    {
        "com.csweet.agent.configuration-choice.answered.v1" or
        "com.csweet.agent.onboarded.v1" or
        "com.csweet.calendar.reminder-due.v1" or
        "com.csweet.user.message.received.v1" or
        "com.csweet.work.personal-todo.available.v1" => AgentAccessRisk.Minimal,

        "com.csweet.action.completed.v1" or
        "com.csweet.action.rejected.v1" or
        "com.csweet.agent.attention.review-due.v1" or
        "com.csweet.agent.coordination.turn-requested.v1" or
        "com.csweet.approval.completed.v1" or
        "com.csweet.artifact.access-decision.v1" or
        "com.csweet.artifact.package.decided.v1" or
        "com.csweet.artifact.package.submitted.v1" or
        "com.csweet.artifact.revision.decided.v1" or
        "com.csweet.artifact.revision.submitted.v1" or
        "com.csweet.build.published.v1" or
        "com.csweet.chief-leadership.changed.v1" or
        "com.csweet.communication.message.mentioned.v1" or
        "com.csweet.decision.decided.v1" or
        "com.csweet.decision.requested.v1" or
        "com.csweet.evaluation-session.completed.v1" or
        "com.csweet.hiring-candidate.review-requested.v1" or
        "com.csweet.hiring-recommendation.fulfilled.v1" or
        "com.csweet.management.incident.changed.v1" or
        "com.csweet.management.incident.owner-report-requested.v1" or
        "com.csweet.management.resource-change.decided.v1" or
        "com.csweet.management.resource-change.requested.v1" or
        "com.csweet.management.review.due.v1" or
        "com.csweet.management.staffing-replenishment.decided.v1" or
        "com.csweet.management.status.reported.v1" or
        "com.csweet.media-job.completed.v1" or
        "com.csweet.plugin.setup.requested.v1" or
        "com.csweet.project-approval.decided.v1" or
        "com.csweet.project-approval.requested.v1" or
        "com.csweet.project-assignment.assigned.v1" or
        "com.csweet.project-health.review-due.v1" or
        "com.csweet.project-intake.changed.v1" or
        "com.csweet.publication.changed.v1" or
        "com.csweet.release-readiness.changed.v1" or
        "com.csweet.resource.changed.v1" or
        "com.csweet.runtime.resources.changed.v1" or
        "com.csweet.validation.completed.v1" or
        "com.csweet.work-delivery.changed.v1" or
        "com.csweet.work.delegation.received.v1" or
        "com.csweet.work.execution.changed.v1" or
        "com.csweet.work.item.approval-required.v1" or
        "com.csweet.work.item.changed.v1" or
        "com.csweet.work.item.discussion.changed.v1" or
        "com.csweet.work.sprint.changed.v1" or
        "com.csweet.work.tracking.changed.v1" or
        "com.csweet.workforce-plan.decided.v1" or
        "com.csweet.workforce.changed.v1" or
        "com.csweet.workstream.authority-envelope.changed.v1" or
        "com.csweet.workstream.changed.v1" or
        "com.csweet.workstream.changed.v2" or
        "com.csweet.workstream.gate.decided.v1" or
        "com.csweet.workstream.gate.requested.v1" or
        "com.csweet.workstream.project-setup.v1" or
        "com.csweet.workstream.supervision.changed.v1" or
        "com.csweet.workstream.team-assignment.changed.v1" or
        "sprint.completed" or
        "work.issues.changed.v1" or
        "work.recovery.changed.v1" => AgentAccessRisk.Low,

        "com.csweet.compute.available.v1" or
        "com.csweet.compute.changed.v1" or
        "com.csweet.connector.action.changed.v1" or
        "com.csweet.repository.provisioning.changed.v1" or
        "com.csweet.source-control.task-review.changed.v1" or
        "com.csweet.source-control.task-review.requested.v1" => AgentAccessRisk.Medium,

        "com.csweet.finance.attention-required.v1" => AgentAccessRisk.High,

        _ => AgentAccessRisk.Unclassified
    };
}
