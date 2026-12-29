using CSweet.Api.Auth;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Api.WorkManagement;

public static class WorkBoardEndpoints
{
    public static IEndpointRouteBuilder MapWorkBoardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/organizations/{organizationId:guid}/work/boards");
        group.MapWorkInstructionEndpoints();
        group.MapPost("/{boardId:guid}/consolidate-reviews", async (Guid organizationId, Guid boardId,
            ConsolidateWorkReviewsRequest request, HttpContext http, IWorkBoardService service, CancellationToken token) =>
        {
            var actor = http.User.GetApplicationUserId();
            if (!actor.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.ConsolidateReviewsAsync(organizationId, boardId, actor.Value, request, token)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DbUpdateConcurrencyException error) { return Results.Conflict(new { error = "revision_conflict", message = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = "consolidation_conflict", message = error.Message }); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = "invalid_consolidation", message = error.Message }); }
        });
        var organizationGrantGroup =
            endpoints.MapGroup("/api/organizations/{organizationId:guid}/work/grants");
        var repositoryGroup =
            endpoints.MapGroup("/api/organizations/{organizationId:guid}/source-control/repositories");
        var personalTodoGroup =
            endpoints.MapGroup("/api/organizations/{organizationId:guid}/work/personal-todos");
        var orchestrationGroup =
            endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/work/boards/{boardId:guid}/orchestration");

        personalTodoGroup.MapGet("/items/{itemId:guid}/activity", async (
            Guid organizationId, Guid itemId, HttpContext http, CSweetDbContext db,
            IPersonalTodoService service, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try
            {
                var directory = await service.ListAsync(organizationId, actor, true, cancellationToken);
                var item = directory.Boards.SelectMany(x => x.Items).SingleOrDefault(x => x.Id == itemId);
                if (item is null) return Results.NotFound();
                return Results.Ok(await new PersonalTodoActivityReader(db, protection, clock).ReadAsync(organizationId, item, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        personalTodoGroup.MapGet("/attention", async (
            Guid organizationId, HttpContext http, CSweetDbContext db,
            BlockedWorkAttentionReader reader, CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await reader.ReadAsync(organizationId, actor, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        personalTodoGroup.MapPost("/attention/retry", async (Guid organizationId, Wire.RequeuePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, BlockedWorkAttentionReader reader, CancellationToken ct) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, ct);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await reader.RetryAsync(organizationId, actor, request, ct)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception e) when (e is DbUpdateConcurrencyException or InvalidOperationException) { return Results.Conflict(); }
        });

        personalTodoGroup.MapGet("/issues", async (Guid organizationId, bool? history, HttpContext http, CSweetDbContext db,
            OverviewIssueReader reader, CancellationToken ct) => {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, ct);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await reader.ReadAsync(organizationId, actor, history ?? false, ct)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        personalTodoGroup.MapGet("/", async (
            Guid organizationId, bool? includeArchived, HttpContext http, CSweetDbContext db,
            IPersonalTodoService service, CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(
                organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.ListAsync(organizationId, actor, includeArchived ?? false, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        personalTodoGroup.MapPost("/items", async (
            Guid organizationId, Wire.AddPersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(
                organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.AddAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            { return Results.BadRequest(new { error = "invalid_personal_todo", message = exception.Message }); }
        });

        personalTodoGroup.MapPost("/items/reorder", async (
            Guid organizationId, Wire.ReorderPersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(
                organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.ReorderAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "invalid_personal_todo", message = exception.Message }); }
        });

        personalTodoGroup.MapPost("/items/activate", async (
            Guid organizationId, Wire.ActivatePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.ActivateAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "invalid_personal_task", message = exception.Message }); }
        });
        personalTodoGroup.MapPost("/items/requeue", async (
            Guid organizationId, Wire.RequeuePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(
                organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.RequeueAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
            catch (InvalidOperationException exception)
            { return Results.BadRequest(new { error = "invalid_personal_todo", message = exception.Message }); }
        });

        personalTodoGroup.MapPut("/items", async (
            Guid organizationId, Wire.UpdatePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.UpdateAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "invalid_personal_task", message = exception.Message }); }
        });

        personalTodoGroup.MapPost("/items/archive", async (
            Guid organizationId, Wire.ArchivePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.ArchiveAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
        });

        personalTodoGroup.MapPost("/items/restore", async (
            Guid organizationId, Wire.RestorePersonalTodoItemRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.RestoreAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
        });

        personalTodoGroup.MapPost("/items/status", async (
            Guid organizationId, Wire.SetHumanPersonalTodoStatusRequest request,
            HttpContext http, CSweetDbContext db, IPersonalTodoService service,
            CancellationToken cancellationToken) =>
        {
            var actor = await ResolvePersonalTodoActorAsync(organizationId, http, db, cancellationToken);
            if (actor is null) return Results.Unauthorized();
            try { return Results.Ok(await service.SetHumanStatusAsync(organizationId, actor, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "invalid_personal_task", message = exception.Message }); }
        });

        orchestrationGroup.MapGet("/policy", async (
            Guid organizationId,
            Guid boardId,
            HttpContext http,
            IWorkOrchestrationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var policy = await service.GetPolicyAsync(
                    organizationId, boardId, userId.Value, cancellationToken);
                return policy is null ? Results.NotFound() : Results.Ok(policy);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        orchestrationGroup.MapPost("/policy/preview", async (
            Guid organizationId, Guid boardId, SaveWorkOrchestrationPolicyRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            if (http.User.GetApplicationUserId() is not Guid userId) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.PreviewPolicyAsync(organizationId, boardId, userId, request, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (WorkBoardManagerRequiredException) { return Results.Conflict(new { error = "board_manager_required" }); }
        });

        orchestrationGroup.MapGet("/policy/audit", async (
            Guid organizationId, Guid boardId, Guid? afterExecutionId, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            if (http.User.GetApplicationUserId() is not Guid userId) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.AuditPolicyAsync(
                    organizationId, boardId, userId, afterExecutionId, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (WorkBoardManagerRequiredException) { return Results.Conflict(new { error = "board_manager_required" }); }
        });

        orchestrationGroup.MapPost("/executions/{executionId:guid}/repair-queue", async (
            Guid organizationId, Guid boardId, Guid executionId, RepairRetainedQueueRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            if (http.User.GetApplicationUserId() is not Guid userId) return Results.Unauthorized();
            try
            {
                var receipt = await service.RepairRetainedQueueAsync(organizationId, boardId, executionId, userId, request, cancellationToken);
                return Results.Ok(new { receipt });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (WorkBoardManagerRequiredException) { return Results.Conflict(new { error = "board_manager_required" }); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { return Results.Conflict(new { error = "execution_changed" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "queue_repair_unavailable" }); }
        });

        orchestrationGroup.MapPost("/policy/revisions", async (
            Guid organizationId,
            Guid boardId,
            SaveWorkOrchestrationPolicyRequest request,
            HttpContext http,
            IWorkOrchestrationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.SavePolicyRevisionAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken));
            }
            catch (WorkOrchestrationValidationException ex)
            {
                return Results.BadRequest(new { error = "invalid_orchestration_policy", message = ex.Message, errors = ex.Errors });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = "invalid_orchestration_policy", message = exception.Message });
            }
        });

        orchestrationGroup.MapPost("/policy/publish", async (
            Guid organizationId,
            Guid boardId,
            PublishWorkOrchestrationPolicyRequest request,
            HttpContext http,
            IWorkOrchestrationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.PublishPolicyRevisionAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken));
            }
            catch (WorkOrchestrationValidationException ex)
            {
                return Results.BadRequest(new { error = "invalid_orchestration_policy", message = ex.Message, errors = ex.Errors });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_orchestration_policy", message = exception.Message });
            }
        });

        orchestrationGroup.MapPost("/policy/software-template", async (
            Guid organizationId, Guid boardId,
            CreateSoftwareOrchestrationTemplateRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            if (request.MaximumQualityCycles is < 1 or > 10)
                return Results.BadRequest(new { error = "invalid_quality_cycles", message = "Maximum QA cycles must be between 1 and 10." });
            try
            {
                var (stages, transitions) = CSweet.WorkManagement.Contracts.HierarchicalWorkflows.Software(
                    request.ReadyColumnId, request.DevelopmentColumnId, request.DevCompleteColumnId,
                    request.QualityColumnId, request.DoneColumnId, request.MaximumQualityCycles);
                var revision = await service.SavePolicyRevisionAsync(
                    organizationId, boardId, userId.Value,
                    new("Software delivery", "ready", request.MergeMode,
                        new(100, 25, 10, 5, 1), stages, transitions, request.IdempotencyKey),
                    cancellationToken);
                return Results.Ok(await service.PublishPolicyRevisionAsync(
                    organizationId, boardId, userId.Value,
                    new(revision.RevisionId, $"{request.IdempotencyKey}:publish"), cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (WorkOrchestrationValidationException exception) { return Results.BadRequest(new { error = "invalid_orchestration_policy", errors = exception.Errors }); }
        });

        orchestrationGroup.MapGet("/sprints/{sprintId:guid}/preflight", async (
            Guid organizationId, Guid boardId, Guid sprintId, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.PreflightAsync(organizationId, boardId, sprintId, userId.Value, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        orchestrationGroup.MapGet("/sprints/{sprintId:guid}/execution", async (
            Guid organizationId, Guid boardId, Guid sprintId, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.GetExecutionAsync(organizationId, boardId, sprintId, userId.Value, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        orchestrationGroup.MapPost("/sprints/{sprintId:guid}/replan", async (
            Guid organizationId, Guid boardId, Guid sprintId,
            CSweet.WorkManagement.Contracts.ReplanWorkSprintRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            if (request.BoardId != boardId || request.SprintId != sprintId) return Results.BadRequest();
            try { return Results.Ok(await service.ReplanAsync(organizationId, userId.Value, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (WorkOrchestrationValidationException ex) { return Results.BadRequest(new { error = "sprint_preflight_failed", errors = ex.Errors }); }
            catch (DbUpdateConcurrencyException ex) { return Results.Conflict(new { error = "revision_conflict", message = ex.Message }); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "invalid_replan", message = ex.Message }); }
        });

        orchestrationGroup.MapPost("/sprints/{sprintId:guid}/start", async (
            Guid organizationId, Guid boardId, Guid sprintId,
            WorkOrchestrationControlRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.StartAsync(organizationId, boardId, sprintId, userId.Value, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (WorkOrchestrationValidationException exception) { return Results.BadRequest(new { error = "sprint_preflight_failed", errors = exception.Errors }); }
            catch (DbUpdateConcurrencyException exception) { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
        });

        orchestrationGroup.MapPost("/sprints/{sprintId:guid}/{action}", async (
            Guid organizationId, Guid boardId, Guid sprintId, string action,
            WorkOrchestrationControlRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            if (action is not ("pause" or "resume" or "cancel")) return Results.NotFound();
            try
            {
                var result = await service.ControlAsync(organizationId, boardId, sprintId, userId.Value, action, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "orchestration_conflict", message = exception.Message }); }
            catch (DbUpdateConcurrencyException exception) { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
        });

        orchestrationGroup.MapPost("/stages/{stageExecutionId:guid}/retry", async (
            Guid organizationId, Guid boardId, Guid stageExecutionId,
            WorkOrchestrationControlRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.RetryAsync(organizationId, boardId, stageExecutionId, userId.Value, request, cancellationToken)); }
            catch (UnauthorizedAccessException exception) { return Results.Json(new { error = "forbidden", message = exception.Message }, statusCode: StatusCodes.Status403Forbidden); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "orchestration_conflict", message = exception.Message }); }
            catch (DbUpdateConcurrencyException exception) { return Results.Conflict(new { error = "revision_conflict", message = exception.Message }); }
        });

        orchestrationGroup.MapPost("/stages/{stageExecutionId:guid}/manual-completion", async (
            Guid organizationId, Guid boardId, Guid stageExecutionId,
            CSweet.WorkManagement.Contracts.CompleteManualWorkStageRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.CompleteManualAsync(organizationId, boardId, stageExecutionId, userId.Value, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "orchestration_conflict", message = exception.Message }); }
        });

        orchestrationGroup.MapPost("/stages/{stageExecutionId:guid}/decision", async (
            Guid organizationId, Guid boardId, Guid stageExecutionId,
            CSweet.WorkManagement.Contracts.DecideWorkApprovalStageRequest request, HttpContext http,
            IWorkOrchestrationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try { return Results.Ok(await service.DecideApprovalAsync(organizationId, boardId, stageExecutionId, userId.Value, request, cancellationToken)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "orchestration_conflict", message = exception.Message }); }
        });

        repositoryGroup.MapGet("", async (
            Guid organizationId,
            HttpContext http,
            ISoftwareDevelopmentWorkService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.ListRepositoriesAsync(
                    organizationId, userId.Value, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        group.MapPut("/{boardId:guid}/items/{itemId:guid}/developer-assignment", async (
            Guid organizationId,
            Guid boardId,
            Guid itemId,
            AssignSoftwareDevelopmentWorkItemRequest request,
            HttpContext http,
            ISoftwareDevelopmentWorkService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.AssignAsync(
                    organizationId, boardId, itemId, userId.Value, request, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = "invalid_developer_assignment", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/developer-assignment/unassign", async (
            Guid organizationId,
            Guid boardId,
            Guid itemId,
            UnassignSoftwareDevelopmentWorkItemRequest request,
            HttpContext http,
            ISoftwareDevelopmentWorkService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.UnassignAsync(
                    organizationId, boardId, itemId, userId.Value, request, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = "invalid_developer_unassignment", message = exception.Message });
            }
        });

        organizationGrantGroup.MapGet("", async (
            Guid organizationId, HttpContext http,
            IWorkBoardGrantService grants, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await grants.ListOrganizationAsync(
                    organizationId, userId.Value, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        organizationGrantGroup.MapPut("", async (
            Guid organizationId, SetWorkBoardSubjectGrantsRequest request,
            HttpContext http, IWorkBoardGrantService grants, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await grants.SetOrganizationSubjectGrantsAsync(
                    organizationId, userId.Value, request, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_grant", message = exception.Message });
            }
        });

        group.MapGet("", async (
            Guid organizationId, string? search, Guid? workstreamId,
            bool? includeArchived, bool? favoritesOnly,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.ListDirectoryAsync(
                    organizationId, userId.Value,
                    new WorkBoardDirectoryQuery(
                        search, workstreamId, includeArchived ?? false, favoritesOnly ?? false),
                    cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        group.MapGet("/{boardId:guid}", async (
            Guid organizationId, Guid boardId, HttpContext http,
            IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.GetAsync(
                    organizationId, boardId, userId.Value, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        group.MapPost("", async (
            Guid organizationId, CreateWorkBoardRequest request, HttpContext http,
            IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.CreateAsync(
                    organizationId, userId.Value, request, cancellationToken);
                return Results.Created(
                    $"/api/organizations/{organizationId:D}/work/boards/{result.Board.Id:D}", result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_board", message = exception.Message });
            }
        });

        group.MapPut("/{boardId:guid}", async (
            Guid organizationId, Guid boardId, UpdateWorkBoardRequest request, HttpContext http,
            IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.UpdateAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_board", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "board_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/archive", (
            Guid organizationId, Guid boardId, HttpContext http,
            IWorkBoardService service, CancellationToken cancellationToken) =>
            ChangeArchiveStateAsync(organizationId, boardId, true, http, service, cancellationToken));

        group.MapPost("/{boardId:guid}/restore", (
            Guid organizationId, Guid boardId, HttpContext http,
            IWorkBoardService service, CancellationToken cancellationToken) =>
            ChangeArchiveStateAsync(organizationId, boardId, false, http, service, cancellationToken));

        group.MapPut("/{boardId:guid}/favorite", async (
            Guid organizationId, Guid boardId, SetWorkBoardFavoriteRequest request,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return await service.SetFavoriteAsync(
                    organizationId, boardId, userId.Value, request.IsFavorite, cancellationToken)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        group.MapPut("/{boardId:guid}/columns", async (
            Guid organizationId, Guid boardId, ConfigureWorkBoardColumnsRequest request,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.ConfigureColumnsAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_columns", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "column_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/items", async (
            Guid organizationId, Guid boardId, CreateBoardWorkItemRequest request,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.CreateItemAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken);
                return Results.Created(
                    $"/api/organizations/{organizationId:D}/work/boards/{boardId:D}/items/{result.Id:D}",
                    result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_work_item", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "work_item_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/move", async (
            Guid organizationId, Guid boardId, Guid itemId, MoveBoardWorkItemRequest request,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.MoveItemAsync(
                    organizationId, boardId, itemId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException exception)
            {
                return Results.Json(new { error = "forbidden", message = exception.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_move", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "wip_limit", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        IntegratedCandidateEndpoints.Map(group);

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/retry", async (
            Guid organizationId, Guid boardId, Guid itemId, RetryBoardWorkItemRequest request,
            HttpContext http, IWorkBoardService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.RetryItemAsync(
                    organizationId, boardId, itemId, userId.Value, request.ExpectedRevision, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            // An explicit body: a bare Forbid becomes a cookie redirect and the button would appear to do nothing.
            catch (UnauthorizedAccessException exception)
            {
                return Results.Json(new { error = "forbidden", message = exception.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "retry_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapGet("/{boardId:guid}/items/{itemId:guid}/collaboration", async (
            Guid organizationId, Guid boardId, Guid itemId, HttpContext http,
            IWorkItemCollaborationService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.GetAsync(
                    organizationId, boardId, itemId, userId.Value, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/comments", async (
            Guid organizationId, Guid boardId, Guid itemId, AddWorkItemCommentRequest request,
            HttpContext http, IWorkItemCollaborationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.AddCommentAsync(
                    organizationId, boardId, itemId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "question_changed", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "question_unavailable", message = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_comment", message = exception.Message });
            }
        });

        group.MapPut("/{boardId:guid}/items/{itemId:guid}/comments/{commentId:guid}", async (
            Guid organizationId, Guid boardId, Guid itemId, Guid commentId,
            UpdateWorkItemCommentRequest request,
            HttpContext http, IWorkItemCollaborationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.UpdateCommentAsync(
                    organizationId, boardId, itemId, commentId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_comment", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "comment_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/comments/{commentId:guid}/delete", async (
            Guid organizationId, Guid boardId, Guid itemId, Guid commentId,
            DeleteWorkItemCommentRequest request,
            HttpContext http, IWorkItemCollaborationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.DeleteCommentAsync(
                    organizationId, boardId, itemId, commentId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_comment", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "comment_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/items/{itemId:guid}/transfer", async (
            Guid organizationId, Guid boardId, Guid itemId, TransferWorkItemRequest request,
            HttpContext http, IWorkItemCollaborationService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.TransferAsync(
                    organizationId, boardId, itemId, userId.Value, request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_transfer", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "transfer_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapGet("/{boardId:guid}/sprints", async (
            Guid organizationId, Guid boardId, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await service.ListAsync(
                    organizationId, boardId, userId.Value, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        group.MapPost("/{boardId:guid}/sprints", async (
            Guid organizationId, Guid boardId, CreateWorkSprintRequest request,
            HttpContext http, IWorkSprintService service,
            CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.CreateAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken);
                return Results.Created(
                    $"/api/organizations/{organizationId:D}/work/boards/{boardId:D}/sprints/{result.Id:D}",
                    result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_sprint", message = exception.Message });
            }
        });

        group.MapPut("/{boardId:guid}/items/{itemId:guid}/sprint", async (
            Guid organizationId, Guid boardId, Guid itemId,
            SetWorkItemSprintRequest request, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.SetItemSprintAsync(
                    organizationId, boardId, itemId, userId.Value,
                    request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_sprint_scope", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "sprint_scope_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPut("/{boardId:guid}/items/{itemId:guid}/estimate", async (
            Guid organizationId, Guid boardId, Guid itemId,
            SetWorkItemEstimateRequest request, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.SetItemEstimateAsync(
                    organizationId, boardId, itemId, userId.Value,
                    request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_estimate", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "estimate_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPut("/{boardId:guid}/sprints/{sprintId:guid}/capacity", async (
            Guid organizationId, Guid boardId, Guid sprintId,
            SetWorkSprintCapacityRequest request, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.SetCapacityAsync(
                    organizationId, boardId, sprintId, userId.Value,
                    request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_capacity", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "capacity_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapPost("/{boardId:guid}/sprints/{sprintId:guid}/carryover", async (
            Guid organizationId, Guid boardId, Guid sprintId,
            CarryOverSprintRequest request, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var result = await service.CarryOverAsync(
                    organizationId, boardId, sprintId, userId.Value,
                    request, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_carryover", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "carryover_conflict", message = exception.Message });
            }
            catch (DbUpdateConcurrencyException exception)
            {
                return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
            }
        });

        group.MapGet("/{boardId:guid}/sprint-report", async (
            Guid organizationId, Guid boardId, bool? forecastOnly, HttpContext http,
            IWorkSprintService service, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                var report = await service.GetReportAsync(
                    organizationId, boardId, userId.Value, cancellationToken);
                if (forecastOnly == true) return Results.Ok(report.ActiveForecast);
                return Results.Ok(report);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        group.MapGet("/{boardId:guid}/grants", async (
            Guid organizationId, Guid boardId, HttpContext http,
            IWorkBoardGrantService grants, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await grants.ListAsync(
                    organizationId, boardId, userId.Value, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        group.MapPut("/{boardId:guid}/grants", async (
            Guid organizationId, Guid boardId, SetWorkBoardSubjectGrantsRequest request,
            HttpContext http, IWorkBoardGrantService grants, CancellationToken cancellationToken) =>
        {
            var userId = http.User.GetApplicationUserId();
            if (!userId.HasValue) return Results.Unauthorized();
            try
            {
                return Results.Ok(await grants.SetSubjectGrantsAsync(
                    organizationId, boardId, userId.Value, request, cancellationToken));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "invalid_grant", message = exception.Message });
            }
        });

        return endpoints;
    }

    private static async Task<IResult> ChangeSprintStateAsync(
        Guid organizationId,
        Guid boardId,
        Guid sprintId,
        string action,
        ChangeWorkSprintStateRequest request,
        HttpContext http,
        IWorkSprintService service,
        CancellationToken cancellationToken)
    {
        var userId = http.User.GetApplicationUserId();
        if (!userId.HasValue) return Results.Unauthorized();
        try
        {
            var result = await service.ChangeStateAsync(
                organizationId, boardId, sprintId, userId.Value,
                action, request, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = "invalid_sprint_state", message = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = "sprint_state_conflict", message = exception.Message });
        }
        catch (DbUpdateConcurrencyException exception)
        {
            return Results.Conflict(new { error = "revision_conflict", message = exception.Message });
        }
    }

    private static async Task<IResult> ChangeArchiveStateAsync(
        Guid organizationId, Guid boardId, bool archive, HttpContext http,
        IWorkBoardService service, CancellationToken cancellationToken)
    {
        var userId = http.User.GetApplicationUserId();
        if (!userId.HasValue) return Results.Unauthorized();
        try
        {
            var changed = archive
                ? await service.ArchiveAsync(
                    organizationId, boardId, userId.Value, cancellationToken)
                : await service.RestoreAsync(
                    organizationId, boardId, userId.Value, cancellationToken);
            return changed ? Results.NoContent() : Results.NotFound();
        }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = "board_conflict", message = exception.Message });
        }
    }

    private static async Task<PersonalTodoActor?> ResolvePersonalTodoActorAsync(
        Guid organizationId, HttpContext http, CSweetDbContext db,
        CancellationToken cancellationToken)
    {
        var applicationUserId = http.User.GetApplicationUserId();
        if (!applicationUserId.HasValue) return null;
        var organizationUserId = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId &&
                x.ApplicationUserId == applicationUserId && x.IsActive)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken);
        return organizationUserId.HasValue
            ? new PersonalTodoActor(organizationUserId.Value, null)
            : null;
    }
}
