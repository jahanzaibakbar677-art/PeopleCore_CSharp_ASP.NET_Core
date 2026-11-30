using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Reports;

public sealed record CountItem(string Key, int Count);

public sealed record DashboardDto(
    int TotalEmployees, int ActiveEmployees, int Onboarding, int OnLeave, int NewHiresThisMonth, int DepartmentCount,
    int PendingLeaveRequests, int PendingAttendanceCorrections, int OpenOnboardingRecords, int OpenOffboardingRecords,
    int ClockedInToday, int LateToday, int PendingPolicyAcknowledgments, decimal? LastPayrollNetTotal, string Scope);

public sealed record DepartmentHeadcountDto(Guid? DepartmentId, string DepartmentName, int Headcount, int Active, int OnLeave, int Onboarding);

public sealed record EmployeeReportDto(DateOnly From, DateOnly To, int HeadcountAtStart, int HeadcountAtEnd, int NewHires, int Exits,
    decimal TurnoverRatePercent, IReadOnlyList<DepartmentHeadcountDto> ByDepartment, IReadOnlyList<CountItem> ByStatus,
    IReadOnlyList<CountItem> ByEmploymentType);

public sealed record LateEmployeeDto(Guid EmployeeId, string EmployeeName, int LateCount);

public sealed record AttendanceReportDto(DateOnly From, DateOnly To, int Records, int LateArrivals, int EarlyDepartures, int Adjusted,
    decimal TotalHours, decimal AverageHoursPerRecord, IReadOnlyList<CountItem> ByStatus, IReadOnlyList<LateEmployeeDto> TopLateArrivals);

public sealed record LeaveUtilizationDto(Guid LeaveTypeId, string LeaveType, decimal AllocatedDays, decimal CarriedOverDays,
    decimal UsedDays, decimal PendingDays, decimal UtilizationPercent);

public sealed record LeaveReportDto(int Year, IReadOnlyList<LeaveUtilizationDto> Utilization, IReadOnlyList<CountItem> RequestsByStatus,
    int PendingRequests, decimal ApprovedDays);

public sealed record PayrollSummaryDto(Guid PayrollPeriodId, string PeriodName, DateOnly StartDate, DateOnly EndDate, int Records,
    decimal TotalGross, decimal TotalDeductions, decimal TotalNet, IReadOnlyList<CountItem> ByStatus);

public sealed record PerformanceCompletionDto(Guid CycleId, string CycleName, ReviewCycleStatus Status, int Total, int Approved,
    int AwaitingManager, int AwaitingSelf, decimal CompletionPercent, decimal? AverageRating);

public interface IReportService
{
    Task<DashboardDto> GetDashboardAsync(CancellationToken ct);
    Task<EmployeeReportDto> GetEmployeeReportAsync(DateOnly? from, DateOnly? to, CancellationToken ct);
    Task<IReadOnlyList<DepartmentHeadcountDto>> GetDepartmentHeadcountAsync(CancellationToken ct);
    Task<AttendanceReportDto> GetAttendanceReportAsync(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct);
    Task<LeaveReportDto> GetLeaveReportAsync(int? year, CancellationToken ct);
    Task<IReadOnlyList<PayrollSummaryDto>> GetPayrollReportAsync(Guid? periodId, CancellationToken ct);
    Task<IReadOnlyList<PerformanceCompletionDto>> GetPerformanceReportAsync(Guid? cycleId, CancellationToken ct);
}

/// <summary>
/// Reporting with database-side aggregation (COUNT/SUM/GROUP BY). Tenant filters restrict every query to the
/// caller's organization; managers are further restricted to their own scope. A Super Admin without an
/// X-Organization-Id header receives system-wide figures.
/// </summary>
public sealed class ReportService(IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, TimeProvider clock) : IReportService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private async Task<IQueryable<Employee>> EmployeesAsync(CancellationToken ct) =>
        await scope.ScopeEmployeesAsync(db.Employees.AsNoTracking(), ct);

    private string ScopeLabel => currentUser.IsHrOrAbove()
        ? (currentUser.OrganizationId is null ? "system" : "organization")
        : "department";

    public async Task<DashboardDto> GetDashboardAsync(CancellationToken ct)
    {
        var employees = await EmployeesAsync(ct);
        var ids = employees.Select(e => e.Id);
        var today = Today;
        var monthStart = new DateOnly(today.Year, today.Month, 1);

        var statusCounts = await employees.GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int CountOf(EmploymentStatus s) => statusCounts.FirstOrDefault(x => x.Key == s)?.Count ?? 0;
        var current = statusCounts.Where(x => Employee.CurrentStatuses.Contains(x.Key)).Sum(x => x.Count);

        decimal? lastNet = null;
        if (currentUser.CanViewSalary())
        {
            var lastPeriod = await db.PayrollPeriods.AsNoTracking().OrderByDescending(p => p.StartDate).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
            if (lastPeriod is { } pid)
                lastNet = await db.PayrollRecords.Where(r => r.PayrollPeriodId == pid && r.Status != PayrollStatus.CANCELLED && ids.Contains(r.EmployeeId))
                    .SumAsync(r => r.NetSalary, ct);
        }

        var publishedVersions = db.CompanyPolicies.Where(p => p.Status == PolicyStatus.Published && p.RequiresAcknowledgment);
        var pendingAcks = await employees.Where(e => Employee.CurrentStatuses.Contains(e.Status) && e.UserId != null)
            .SelectMany(e => publishedVersions, (e, p) => new { e.Id, PolicyId = p.Id, p.Version })
            .CountAsync(x => !db.PolicyAcknowledgments.Any(a => a.EmployeeId == x.Id && a.PolicyId == x.PolicyId && a.PolicyVersion == x.Version), ct);

        return new DashboardDto(
            current, CountOf(EmploymentStatus.Active), CountOf(EmploymentStatus.Onboarding), CountOf(EmploymentStatus.OnLeave),
            await employees.CountAsync(e => e.HireDate >= monthStart && e.HireDate <= today, ct),
            await db.Departments.CountAsync(d => d.IsActive, ct),
            await db.LeaveRequests.CountAsync(l => l.Status == LeaveRequestStatus.PENDING && ids.Contains(l.EmployeeId), ct),
            await db.AttendanceCorrections.CountAsync(c => c.Status == CorrectionStatus.Pending && ids.Contains(c.EmployeeId), ct),
            await db.OnboardingRecords.CountAsync(o => (o.Status == OnboardingStatus.NotStarted || o.Status == OnboardingStatus.InProgress) && ids.Contains(o.EmployeeId), ct),
            await db.OffboardingRecords.CountAsync(o => (o.Status == OffboardingStatus.Initiated || o.Status == OffboardingStatus.InProgress) && ids.Contains(o.EmployeeId), ct),
            await db.AttendanceRecords.CountAsync(a => a.WorkDate == today && ids.Contains(a.EmployeeId), ct),
            await db.AttendanceRecords.CountAsync(a => a.WorkDate == today && a.IsLate && ids.Contains(a.EmployeeId), ct),
            pendingAcks, lastNet, ScopeLabel);
    }

    public async Task<EmployeeReportDto> GetEmployeeReportAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var end = to ?? Today;
        var start = from ?? end.AddYears(-1);
        if (start > end) throw new AppValidationException("from", "'from' must be on or before 'to'.");
        var employees = await EmployeesAsync(ct);

        var atStart = await employees.CountAsync(e => e.HireDate <= start && (e.ExitDate == null || e.ExitDate > start), ct);
        var atEnd = await employees.CountAsync(e => e.HireDate <= end && (e.ExitDate == null || e.ExitDate > end), ct);
        var hires = await employees.CountAsync(e => e.HireDate >= start && e.HireDate <= end, ct);
        var exits = await employees.CountAsync(e => e.ExitDate != null && e.ExitDate >= start && e.ExitDate <= end, ct);
        var avg = (atStart + atEnd) / 2m;
        var turnover = avg == 0 ? 0m : Math.Round(exits / avg * 100m, 2, MidpointRounding.AwayFromZero);

        var byStatus = await employees.GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byType = await employees.Where(e => Employee.CurrentStatuses.Contains(e.Status))
            .GroupBy(e => e.EmploymentType).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        return new EmployeeReportDto(start, end, atStart, atEnd, hires, exits, turnover, await GetDepartmentHeadcountAsync(ct),
            byStatus.Select(x => new CountItem(x.Key.ToString(), x.Count)).OrderByDescending(x => x.Count).ToList(),
            byType.Select(x => new CountItem(x.Key.ToString(), x.Count)).OrderByDescending(x => x.Count).ToList());
    }

    public async Task<IReadOnlyList<DepartmentHeadcountDto>> GetDepartmentHeadcountAsync(CancellationToken ct)
    {
        var employees = await EmployeesAsync(ct);
        var rows = await employees.Where(e => Employee.CurrentStatuses.Contains(e.Status))
            .GroupBy(e => e.DepartmentId)
            .Select(g => new
            {
                DepartmentId = g.Key,
                Headcount = g.Count(),
                Active = g.Count(e => e.Status == EmploymentStatus.Active),
                OnLeave = g.Count(e => e.Status == EmploymentStatus.OnLeave),
                Onboarding = g.Count(e => e.Status == EmploymentStatus.Onboarding)
            })
            .ToListAsync(ct);
        var names = await db.Departments.AsNoTracking().Select(d => new { d.Id, d.Name }).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        return rows.Select(r => new DepartmentHeadcountDto(r.DepartmentId,
                r.DepartmentId is { } id && names.TryGetValue(id, out var n) ? n : "Unassigned", r.Headcount, r.Active, r.OnLeave, r.Onboarding))
            .OrderByDescending(r => r.Headcount).ToList();
    }

    public async Task<AttendanceReportDto> GetAttendanceReportAsync(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct)
    {
        var end = to ?? Today;
        var start = from ?? end.AddDays(-30);
        var employees = await EmployeesAsync(ct);
        if (departmentId.HasValue) employees = employees.Where(e => e.DepartmentId == departmentId);
        var ids = employees.Select(e => e.Id);
        var q = db.AttendanceRecords.AsNoTracking().Where(a => a.WorkDate >= start && a.WorkDate <= end && ids.Contains(a.EmployeeId));

        var records = await q.CountAsync(ct);
        var late = await q.CountAsync(a => a.IsLate, ct);
        var early = await q.CountAsync(a => a.IsEarlyDeparture, ct);
        var adjusted = await q.CountAsync(a => a.IsAdjusted, ct);
        var hours = await q.SumAsync(a => a.TotalHours ?? 0m, ct);
        var byStatus = await q.GroupBy(a => a.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var topLate = await q.Where(a => a.IsLate).GroupBy(a => a.EmployeeId)
            .Select(g => new { EmployeeId = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).Take(10).ToListAsync(ct);
        var lateIds = topLate.Select(x => x.EmployeeId).ToList();
        var lateNames = await db.Employees.AsNoTracking().Where(e => lateIds.Contains(e.Id))
            .Select(e => new { e.Id, Name = e.FirstName + " " + e.LastName }).ToDictionaryAsync(e => e.Id, e => e.Name, ct);

        return new AttendanceReportDto(start, end, records, late, early, adjusted, hours,
            records == 0 ? 0m : Math.Round(hours / records, 2, MidpointRounding.AwayFromZero),
            byStatus.Select(x => new CountItem(x.Key.ToString(), x.Count)).ToList(),
            topLate.Select(x => new LateEmployeeDto(x.EmployeeId, lateNames.GetValueOrDefault(x.EmployeeId, "?"), x.Count)).ToList());
    }

    public async Task<LeaveReportDto> GetLeaveReportAsync(int? year, CancellationToken ct)
    {
        var y = year ?? Today.Year;
        var ids = (await EmployeesAsync(ct)).Select(e => e.Id);
        var utilization = await db.LeaveBalances.AsNoTracking().Where(b => b.Year == y && ids.Contains(b.EmployeeId))
            .GroupBy(b => new { b.LeaveTypeId, b.LeaveType!.Name })
            .Select(g => new
            {
                g.Key.LeaveTypeId, g.Key.Name,
                Allocated = g.Sum(b => b.AllocatedDays), Carried = g.Sum(b => b.CarriedOverDays),
                Used = g.Sum(b => b.UsedDays), Pending = g.Sum(b => b.PendingDays)
            })
            .ToListAsync(ct);
        var requests = db.LeaveRequests.AsNoTracking().Where(r => r.StartDate.Year == y && ids.Contains(r.EmployeeId));
        var byStatus = await requests.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count(), Days = g.Sum(r => r.Days) }).ToListAsync(ct);

        return new LeaveReportDto(y,
            utilization.Select(u =>
            {
                var entitlement = u.Allocated + u.Carried;
                var pct = entitlement == 0 ? 0m : Math.Round(u.Used / entitlement * 100m, 2, MidpointRounding.AwayFromZero);
                return new LeaveUtilizationDto(u.LeaveTypeId, u.Name, u.Allocated, u.Carried, u.Used, u.Pending, pct);
            }).OrderBy(u => u.LeaveType).ToList(),
            byStatus.Select(x => new CountItem(x.Key.ToString(), x.Count)).ToList(),
            byStatus.FirstOrDefault(x => x.Key == LeaveRequestStatus.PENDING)?.Count ?? 0,
            byStatus.FirstOrDefault(x => x.Key == LeaveRequestStatus.APPROVED)?.Days ?? 0m);
    }

    public async Task<IReadOnlyList<PayrollSummaryDto>> GetPayrollReportAsync(Guid? periodId, CancellationToken ct)
    {
        if (!currentUser.CanViewSalary()) throw new ForbiddenAccessException("You are not authorized to view payroll reports.");
        var ids = (await EmployeesAsync(ct)).Select(e => e.Id);
        var records = db.PayrollRecords.AsNoTracking().Where(r => ids.Contains(r.EmployeeId));
        if (periodId.HasValue) records = records.Where(r => r.PayrollPeriodId == periodId);

        var totals = await records.Where(r => r.Status != PayrollStatus.CANCELLED).GroupBy(r => r.PayrollPeriodId)
            .Select(g => new { PeriodId = g.Key, Count = g.Count(), Gross = g.Sum(r => r.GrossSalary), Ded = g.Sum(r => r.TotalDeductions), Net = g.Sum(r => r.NetSalary) })
            .ToListAsync(ct);
        var statuses = await records.GroupBy(r => new { r.PayrollPeriodId, r.Status })
            .Select(g => new { g.Key.PayrollPeriodId, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
        var periodIds = totals.Select(t => t.PeriodId).Union(statuses.Select(s => s.PayrollPeriodId)).ToList();
        var periods = await db.PayrollPeriods.AsNoTracking().Where(p => periodIds.Contains(p.Id)).ToListAsync(ct);

        return periods.OrderByDescending(p => p.StartDate).Select(p =>
        {
            var t = totals.FirstOrDefault(x => x.PeriodId == p.Id);
            return new PayrollSummaryDto(p.Id, p.Name, p.StartDate, p.EndDate, t?.Count ?? 0, t?.Gross ?? 0m, t?.Ded ?? 0m, t?.Net ?? 0m,
                statuses.Where(s => s.PayrollPeriodId == p.Id).Select(s => new CountItem(s.Status.ToString(), s.Count)).ToList());
        }).ToList();
    }

    public async Task<IReadOnlyList<PerformanceCompletionDto>> GetPerformanceReportAsync(Guid? cycleId, CancellationToken ct)
    {
        var ids = (await EmployeesAsync(ct)).Select(e => e.Id);
        var cycles = db.PerformanceReviewCycles.AsNoTracking();
        if (cycleId.HasValue) cycles = cycles.Where(c => c.Id == cycleId);
        var rows = await cycles.OrderByDescending(c => c.StartDate).Select(c => new
        {
            c.Id, c.Name, c.Status,
            Total = c.Reviews.Count(r => ids.Contains(r.EmployeeId)),
            Approved = c.Reviews.Count(r => ids.Contains(r.EmployeeId) && r.Status == PerformanceReviewStatus.Approved),
            AwaitingManager = c.Reviews.Count(r => ids.Contains(r.EmployeeId) && r.Status == PerformanceReviewStatus.SelfAssessmentSubmitted),
            AwaitingSelf = c.Reviews.Count(r => ids.Contains(r.EmployeeId) && r.Status == PerformanceReviewStatus.Assigned),
            Avg = c.Reviews.Where(r => ids.Contains(r.EmployeeId) && r.Status == PerformanceReviewStatus.Approved).Average(r => r.OverallRating)
        }).ToListAsync(ct);

        return rows.Select(r => new PerformanceCompletionDto(r.Id, r.Name, r.Status, r.Total, r.Approved, r.AwaitingManager, r.AwaitingSelf,
            r.Total == 0 ? 0m : Math.Round(r.Approved * 100m / r.Total, 2, MidpointRounding.AwayFromZero),
            r.Avg.HasValue ? Math.Round(r.Avg.Value, 2, MidpointRounding.AwayFromZero) : null)).ToList();
    }
}
