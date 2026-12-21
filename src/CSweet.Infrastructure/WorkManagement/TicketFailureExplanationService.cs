using System.Text.Json;
using CSweet.AI.Providers;
using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed class TicketFailureExplanationService(CSweetDbContext db,
    IAgentInstallationConfigurationService configurations, ILlmProviderFactory providers)
{
    public Task<bool> ProcessNextAsync(CancellationToken token) => ProcessAsync(db, GenerateAsync, token);

    internal static async Task<bool> ProcessAsync(CSweetDbContext db,
        Func<WorkItemComment, string, CancellationToken, Task<string?>> generate, CancellationToken token)
    {
        var comment = await db.WorkItemComments.Where(c => c.FailureExplanationRequest != null)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).FirstOrDefaultAsync(token);
        if (comment?.FailureExplanationRequest is not { } request) return false;

        // This optional operation is at most once. Claim with an optimistic concurrency
        // check before inference. A crash or a provider failure leaves the original text.
        comment.FailureExplanationRequest = null;
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return false; }
        var eligible = db.WorkItemComments.AsNoTracking().Where(c => c.Id == comment.Id &&
            c.OrganizationId == comment.OrganizationId && c.WorkItemId == comment.WorkItemId &&
            c.AuthorKind == GrantSubjectKind.AgentInstallation && c.AuthorSubjectId == comment.AuthorSubjectId &&
            c.Kind == "agent.failure" && c.DeletedAt == null && c.EditedAt == null &&
            c.IdempotencyKey.StartsWith("ticket-failure:") && c.Body == comment.Body && c.FailureExplanation == null);
        var reason = TicketFailureLanguage.ImmediateReason(request);
        if (!comment.Body.StartsWith(reason, StringComparison.Ordinal) || !await eligible.AnyAsync(token))
            return true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var wording = await generate(comment, request, deadline.Token);
        if (wording is null || !await eligible.AnyAsync(token)) return true;
        var ticket = await db.CoreWorkTasks.AsNoTracking().Where(t => t.Id == comment.WorkItemId &&
                t.OrganizationId == comment.OrganizationId && t.ArchivedAt == null && t.BoardId != null)
            .Select(t => new { t.BoardId, t.Revision }).SingleOrDefaultAsync(token);
        if (ticket?.BoardId is not { } boardId) return true;
        // Only the explanation can change. Copy the original retry/manager status verbatim.
        comment.FailureExplanation = wording + comment.Body[reason.Length..];
        await WorkItemCollaborationService.QueueRealtimeAsync(db, comment.OrganizationId, boardId,
            comment.WorkItemId, "comment.updated", ticket.Revision, token);
        await db.SaveChangesAsync(token);
        return true;
    }

    private async Task<string?> GenerateAsync(WorkItemComment comment, string request, CancellationToken token)
    {
        var installation = comment.AuthorSubjectId;
        var organization = comment.OrganizationId;
        var access = from employee in db.CoreOrganizationUsers.AsNoTracking()
                     join agent in db.AgentInstallations on employee.AgentInstallationId equals agent.Id
                     where employee.OrganizationId == organization && employee.EmployeeType == EmployeeType.Agent &&
                           employee.IsActive && employee.ArchivedAt == null && agent.Id == installation &&
                           agent.BusinessId == organization.ToString() && agent.IsEnabled &&
                           agent.RevisionStatus == PluginRevisionStatus.Active && agent.SetupState == PluginSetupState.Ready &&
                           agent.Grant != null
                     select new { employee.Id, agent.Grant!.RequiredCapabilitiesJson, agent.Grant.GrantRevision,
                         agent.DesiredConfigurationRevision };
        var owner = await access.SingleOrDefaultAsync(token);
        if (owner == null || JsonSerializer.Deserialize<string[]>(owner.RequiredCapabilitiesJson)?
            .Contains(CSweet.Agent.SDK.PlatformCapabilities.LlmChatStream, StringComparer.Ordinal) != true) return null;
        var config = await configurations.GetAsync(installation, token);
        if (config == null || !config.Settings.TryGetValue("llmProviderId", out var id) ||
            id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var provider)) return null;
        var model = config.Settings.TryGetValue("llmModel", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() : null;
        var limit = AgentTokenBudget.ResolveOutput(config.Settings);
        using var client = await providers.CreateAgentChatClientAsync(provider, model, config.ReasoningDefaults, token);
        var log = new AgentRunLog { OrganizationId = organization, WorkItemId = comment.WorkItemId, EmployeeId = owner.Id,
            AgentInstallationId = installation, ProviderProfileId = provider, Model = model,
            AgentKey = "csweet.ticket-explanation", InvocationKind = "ticket-explanation", MeasurementKind = "ProviderAttempt" };
        var measured = new UsageCapturingChatClient(client, async call =>
        {
            if (call.CompletedAt is null)
            {
                log.Id = call.Id;
                await Analytics.InferenceAttribution.CaptureAsync(db, log, null, token);
                db.AgentRunLogs.Add(log);
            }
            log.StartedAt = call.StartedAt;
            log.CompletedAt = call.CompletedAt;
            log.ProviderStartedAt = call.ProviderStartedAt;
            log.ReportedInputTokens = call.Usage?.InputTokenCount;
            log.ReportedOutputTokens = call.Usage?.OutputTokenCount;
            InferenceTokenDetails.Capture(log, call.Usage);
            log.Status = call.Status;
            if (call.CompletedAt is { } end) log.DurationMs = (long)(end - call.StartedAt).TotalMilliseconds;
            call.StageEvidence(db, log);
            if (log.EvidenceDigest != null) await ModelEvidenceCodec.CommitAsync(db, log);
            else await db.SaveChangesAsync(CancellationToken.None);
        }, async ct =>
        {
            if (!await access.AnyAsync(a => a.Id == owner.Id && a.GrantRevision == owner.GrantRevision &&
                a.DesiredConfigurationRevision == owner.DesiredConfigurationRevision, ct))
                throw new ProviderDispatchDeniedException();
        });
        return await TicketFailureLanguage.WriteAsync(measured, request, limit, token);
    }
}
