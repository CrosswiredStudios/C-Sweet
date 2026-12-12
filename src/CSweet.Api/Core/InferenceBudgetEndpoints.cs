using CSweet.Api.Auth;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Finance;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

public static class InferenceBudgetEndpoints
{
    public static void MapInferenceBudgetEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/finance/receipts/{organizationId:guid}/{providerId:guid}/{holdId:guid}", ReceiveSupplierReceiptAsync).AllowAnonymous();
        var group = app.MapGroup("/api/core/organizations/{organizationId:guid}/inference-budgets").RequireAuthorization();
        var tests = group.MapGroup("/provider-tests").RequireAuthorization("PluginAdministration");
        var bank = group.MapGroup("/bank");
        var personal = bank.MapGroup("/personal");
        personal.MapGet("", (Guid organizationId, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.PersonalSettingsAsync(organizationId, actor, ct), ct));
        personal.MapPost("/connect/{year:int}", (Guid organizationId, int year, ConnectBank input, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.ConnectPersonalAsync(organizationId, actor, year, input, ct), ct));
        personal.MapPost("/refresh/{year:int}/{revision:guid}", (Guid organizationId, int year, Guid revision, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.RefreshPersonalAsync(organizationId, actor, year, revision, ct), ct));
        personal.MapPost("/grant", (Guid organizationId, PersonalBankGrant input, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.SharePersonalAsync(organizationId, actor, input, ct), ct));
        personal.MapPost("/import", (Guid organizationId, PersonalStatement input, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.ImportPersonalAsync(organizationId, actor, input, ct), ct));
        personal.MapPost("/disconnect/{revision:guid}", (Guid organizationId, Guid revision, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.DisconnectPersonalAsync(organizationId, actor, revision, ct), ct));
        bank.MapGet("", (Guid organizationId, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.SettingsAsync(organizationId, actor, ct), ct));
        bank.MapPost("/connect", (Guid organizationId, ConnectBank input, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.ConnectAsync(organizationId, actor, input, ct), ct));
        bank.MapPost("/grant", (Guid organizationId, BankConsent input, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.SelectAsync(organizationId, actor, input, ct), ct));
        bank.MapPost("/disconnect/{revision:guid}", (Guid organizationId, Guid revision, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.DisconnectAsync(organizationId, actor, revision, ct), ct));
        bank.MapPost("/refresh/{revision:guid}", (Guid organizationId, Guid revision, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.RefreshAsync(organizationId, actor, revision, ct), ct));
        bank.MapPost("/export/{revision:guid}", (Guid organizationId, Guid revision, HttpContext http, CSweetDbContext db, BankFeedService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.ExportAsync(organizationId, actor, revision, ct), ct));
        group.MapPost("/finance/purchases/{id:guid}", (Guid organizationId, Guid id, PurchaseReceipt receipt, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.ReconcilePurchaseAsync(organizationId, actor, id, receipt, ct), ct));
        group.MapGet("/finance", (Guid organizationId, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.BusinessFinanceAsync(organizationId, actor, ct), ct));
        group.MapPost("/finance/limits", (Guid organizationId, FinanceScopeUpdate request, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.SetFinanceScopeAsync(organizationId, actor, request, ct), ct));
        tests.MapGet("/projects", (Guid organizationId, HttpContext http, CSweetDbContext db, ProviderRequestTestService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.ProjectsAsync(organizationId, actor, ct), ct));
        tests.MapGet("/{provider:guid}/{project:guid}", (Guid organizationId, Guid provider, Guid project, HttpContext http, CSweetDbContext db, ProviderRequestTestService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.QuoteAsync(organizationId, actor, project, provider, ct), ct));
        tests.MapPost("/{provider:guid}/{project:guid}/approve", (Guid organizationId, Guid provider, Guid project, CSweet.Contracts.Llm.ProviderTestApproval approval, HttpContext http, CSweetDbContext db, ProviderRequestTestService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.RunAsync(organizationId, actor, project, provider, approval, ct), ct));
        tests.MapPost("/{provider:guid}/{project:guid}/plan", (Guid organizationId, Guid provider, Guid project, CSweet.Contracts.Llm.ProviderTestPlan plan, HttpContext http, CSweetDbContext db, ProviderRequestTestService service, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (_, actor) => service.PlanAsync(organizationId, actor, project, provider, plan, ct), ct));
        group.MapGet("/requests", (Guid organizationId, int? offset, Guid? task, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.WaitingRequestsAsync(organizationId, actor, offset ?? 0, task, ct), ct));
        group.MapPost("/requests/{id:guid}", (Guid organizationId, Guid id, SpendingChoice choice, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.DecideRequestAsync(organizationId, actor, id, choice, ct), ct));
        group.MapGet("/holds", (Guid organizationId, Guid? project, Guid? employee, bool? history, int? offset, bool? allPeriods,
            HttpContext http, CSweetDbContext db, CancellationToken ct) => AsMemberAsync(organizationId, http, db,
                (s, actor) => s.HoldsAsync(organizationId, actor, project, employee, history ?? false, offset ?? 0, ct, allPeriods ?? false), ct));
        group.MapGet("/holds/{id:guid}/history", (Guid organizationId, Guid id, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.CorrectionHistoryAsync(organizationId, actor, id, ct), ct));
        group.MapPost("/holds/{id:guid}/recheck", (Guid organizationId, Guid id, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, async (s, actor) => new { settledUsd = await s.RecheckHoldAsync(organizationId, actor, id, ct) }, ct));
        group.MapPost("/holds/{id:guid}/corrections", (Guid organizationId, Guid id, ProposeChargeCorrection change, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.ProposeCorrectionAsync(organizationId, actor, id, change, ct), ct));
        group.MapPost("/corrections/{id:guid}/decision", (Guid organizationId, Guid id, InferenceBudgetDecision decision, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.DecideCorrectionAsync(organizationId, actor, id, decision.Approve, ct), ct));
        group.MapGet("/fallback", (Guid organizationId, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.FallbackSettingsAsync(organizationId, actor, ct), ct));
        group.MapPost("/fallback", (Guid organizationId, InferenceFallbackChange request, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.SaveFallbackAsync(organizationId, actor, request, ct), ct));
        group.MapGet("", (Guid organizationId, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.ReadAsync(organizationId, actor, ct), ct));
        group.MapPost("/cfo/{employeeId:guid}", (Guid organizationId, Guid employeeId, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.AppointCfoAsync(organizationId, actor, employeeId, ct), ct));
        group.MapPost("/proposals", (Guid organizationId, InferenceBudgetChange request, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.ProposeAsync(organizationId, actor, request, ct), ct));
        group.MapPost("/proposals/{id:guid}/decision", (Guid organizationId, Guid id, InferenceBudgetDecision request,
            HttpContext http, CSweetDbContext db, CancellationToken ct) =>
            AsMemberAsync(organizationId, http, db, (s, actor) => s.DecideAsync(organizationId, actor, id, request.Approve, ct), ct));
    }

    private static async Task<IResult> ReceiveSupplierReceiptAsync(Guid organizationId, Guid providerId, Guid holdId,
        SupplierUsageReceipt receipt, HttpContext http, IConfiguration config, CSweetDbContext db, CancellationToken ct)
    {
        var digest = config[$"CSweet:InferenceBudgets:ReceiptSources:{organizationId:D}:{providerId:D}:TokenSha256"];
        var auth = http.Request.Headers.Authorization.ToString();
        if (digest?.Length != 64 || !digest.All(Uri.IsHexDigit) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            auth.Length is <= 7 or > 4096) return Results.Unauthorized();
        var actual = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(auth[7..]));
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest), actual)) return Results.Unauthorized();
        try { return Results.Ok(new { settledUsd = await new InferenceBudgetService(db, config).AcceptSupplierReceiptAsync(organizationId, providerId, holdId, receipt, ct) }); }
        catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
    }

    private static async Task<IResult> AsMemberAsync<T>(Guid org, HttpContext http, CSweetDbContext db,
        Func<InferenceBudgetService, Guid, Task<T>> action, CancellationToken ct)
    {
        var user = http.User.GetApplicationUserId();
        if (user is null) return Results.Forbid();
        var member = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.ApplicationUserId == user && x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (member is null) return Results.Forbid();
        try { return Results.Ok(await action(new(db, http.RequestServices.GetService<IConfiguration>(),
            http.RequestServices.GetService<DeepSeekAgentPricing>()), member.Value)); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "The budget changed. Refresh to review it." }); }
    }
}
