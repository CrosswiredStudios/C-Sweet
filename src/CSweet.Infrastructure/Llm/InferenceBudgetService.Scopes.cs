using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    private sealed record Limit(string Name, decimal? Amount, long Revision, bool Monthly, int Warning, Guid? Project = null, Guid? Employee = null);
    private static Limit Terms(Organization org) => new(org.Name, org.InferenceBudgetEndsAt <= DateTimeOffset.UtcNow ? 0 : org.InferenceBudgetUsd, org.InferenceBudgetRevision,
        org.InferenceBudgetMonthly, org.InferenceWarningPercent ?? 80);
    private static Limit Terms(Workstream project) => new(project.Name, project.InferenceBudgetEndsAt <= DateTimeOffset.UtcNow ? 0 : project.InferenceBudgetUsd, project.InferenceBudgetRevision,
        project.InferenceBudgetMonthly, project.InferenceWarningPercent ?? 80, Project: project.Id);
    private static Limit Terms(OrganizationUser employee) => new(employee.DisplayName, employee.InferenceBudgetUsd, employee.InferenceBudgetRevision,
        employee.InferenceBudgetMonthly, employee.InferenceWarningPercent ?? 80, Employee: employee.Id);
    private static DateTimeOffset MonthStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);

    public async Task RecoverMonthAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var reader = Open();
        var start = MonthStart(now);
        Guid? after = null;
        while (true)
        {
            var page = await reader.CoreOrganizations.AsNoTracking().Where(x => (after == null || x.Id.CompareTo(after.Value) > 0) &&
                (x.Status == OrganizationStatus.Active || x.Status == OrganizationStatus.Draft) && reader.AgentWorkItems.Any(w =>
                    w.OrganizationId == x.Id.ToString() && w.Status == AgentWorkStatus.WaitingForBudget && w.BudgetWaitStartedAt < start))
                .OrderBy(x => x.Id).Select(x => x.Id).Take(100).ToListAsync(ct);
            foreach (var org in page)
                await ChangeAsync(org, async db =>
                {
                    var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
                    if (business.Status is OrganizationStatus.Active or OrganizationStatus.Draft)
                        await ResumeAsync(db, org, null, business.InferenceBudgetUsd, now, ct);
                    return true;
                }, ct);
            if (page.Count < 100) return;
            after = page[^1];
        }
    }

    private static async Task<OrganizationUser?> EmployeeAsync(CSweetDbContext db, Guid org, Guid? id, CancellationToken ct) =>
        id is null ? null : await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct)
            ?? throw new InvalidOperationException("This employee is unavailable in this business.");

    private static Limit Terms(Organization org, Workstream? project, OrganizationUser? employee) =>
        employee != null ? Terms(employee) : project != null ? Terms(project) : Terms(org);

    private static IQueryable<InferenceSpend> Spending(CSweetDbContext db, Guid org, Limit limit, DateTimeOffset now)
    {
        var rows = db.InferenceSpends.Where(x => x.OrganizationId == org);
        if (limit.Project.HasValue) rows = rows.Where(x => x.ProjectId == limit.Project);
        if (limit.Employee.HasValue) rows = rows.Where(x => x.EmployeeId == limit.Employee);
        if (limit.Monthly)
        {
            var start = MonthStart(now);
            var end = start.AddMonths(1);
            rows = rows.Where(x => x.ReservedAt >= start && x.ReservedAt < end);
        }
        return rows;
    }

    private static Task<decimal> ExposureAsync(CSweetDbContext db, Guid org, Limit limit, DateTimeOffset now, CancellationToken ct) =>
        BudgetExposureAsync(Spending(db, org, limit, now), ct);

    // One-off authority covers only this attempt. Any charge above its approved maximum still counts against ongoing limits.
    private static Task<decimal> BudgetExposureAsync(IQueryable<InferenceSpend> rows, CancellationToken ct) => rows.SumAsync(x =>
        x.OneTimeDecisionId == null ? x.SettledUsd ?? x.MaximumUsd : x.SettledUsd > x.MaximumUsd ? x.SettledUsd.Value - x.MaximumUsd : 0m, ct);

    private static async Task WarnAsync(CSweetDbContext db, Guid org, Limit limit, decimal before, decimal maximum, DateTimeOffset now, CancellationToken ct)
    {
        if (limit.Amount is not > 0 || before + maximum < limit.Amount * limit.Warning / 100 || before >= limit.Amount * limit.Warning / 100) return;
        var preference = await EffectiveRuleAsync(db, org, limit.Employee, ct);
        if (preference is { Mode: "Cfo" or "Local", NotifyOnSwitch: false }) return;
        var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
            ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
        if (recipient == null) return;
        var period = limit.Monthly ? now.ToString("yyyyMM") : "lifetime";
        await NotifyAsync(db, org, recipient.Id, $"threshold:{limit.Project}:{limit.Employee}:{period}:{limit.Revision}",
            $"{limit.Name} reached its {limit.Warning}% budget warning",
            $"Spent and reserved funds now total {before + maximum:G29} USD against a {limit.Amount:G29} USD limit.", now, ct);
    }
}
