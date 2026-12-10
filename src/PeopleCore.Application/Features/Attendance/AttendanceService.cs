using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Application.Features.Attendance;

public interface IAttendanceService
{
    Task<AttendanceRecordDto> ClockInAsync(ClockRequest request, CancellationToken ct);
    Task<AttendanceRecordDto> ClockOutAsync(ClockRequest request, CancellationToken ct);
    Task<PagedResult<AttendanceRecordDto>> ListAsync(AttendanceQuery query, CancellationToken ct);
    Task<PagedResult<AttendanceRecordDto>> ListMineAsync(AttendanceQuery query, CancellationToken ct);
    Task<AttendanceCorrectionDto> RequestCorrectionAsync(CreateCorrectionRequest request, CancellationToken ct);
    Task<PagedResult<AttendanceCorrectionDto>> ListCorrectionsAsync(CorrectionQuery query, CancellationToken ct);
    Task<AttendanceCorrectionDto> ReviewCorrectionAsync(Guid correctionId, ReviewCorrectionRequest request, CancellationToken ct);
    Task<AttendanceRecordDto> AdjustAsync(AdjustAttendanceRequest request, CancellationToken ct);
    Task<DailyAttendanceSummaryDto> GetDailySummaryAsync(DateOnly date, Guid? departmentId, CancellationToken ct);
    Task<MonthlyAttendanceSummaryDto> GetMonthlySummaryAsync(int year, int month, Guid? employeeId, CancellationToken ct);
}

public sealed class AttendanceService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    INotificationService notifications, TimeProvider clock) : IAttendanceService
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<AttendanceRecord, object>>> SortFields =
        new Dictionary<string, Expression<Func<AttendanceRecord, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["workDate"] = a => a.WorkDate,
            ["clockIn"] = a => a.ClockInUtc!,
            ["totalHours"] = a => a.TotalHours!,
            ["status"] = a => a.Status
        };

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<AttendanceRecordDto> ClockInAsync(ClockRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        var settings = await db.GetSettingsAsync(employee.OrganizationId, ct);
        var now = NowUtc;
        var localDate = OrgClock.LocalDate(now, settings);

        // Business rule: no duplicate active clock-ins (also enforced by a filtered unique index).
        var open = await db.AttendanceRecords.AsNoTracking()
            .FirstOrDefaultAsync(a => a.EmployeeId == employee.Id && a.ClockInUtc != null && a.ClockOutUtc == null, ct);
        if (open is not null)
            throw new DomainException("already_clocked_in",
                open.WorkDate == localDate
                    ? "You are already clocked in."
                    : $"You have an open clock-in from {open.WorkDate:yyyy-MM-dd}. Clock out or request a correction first.");
        if (await db.AttendanceRecords.AnyAsync(a => a.EmployeeId == employee.Id && a.WorkDate == localDate, ct))
            throw new DomainException("attendance_already_recorded", "Attendance for today is already recorded. Request a correction to change it.");

        var record = AttendanceRecord.ClockIn(employee, now, localDate, OrgClock.LocalTime(now, settings), settings, request.Notes);
        db.AttendanceRecords.Add(record);
        await db.SaveWithConflictCheckAsync("You are already clocked in.", ct);
        return ToDto(record, employee.FullName);
    }

    public async Task<AttendanceRecordDto> ClockOutAsync(ClockRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        var settings = await db.GetSettingsAsync(employee.OrganizationId, ct);
        var record = await db.AttendanceRecords
            .Where(a => a.EmployeeId == employee.Id && a.ClockInUtc != null && a.ClockOutUtc == null)
            .OrderByDescending(a => a.ClockInUtc)
            .FirstOrDefaultAsync(ct)
            ?? throw new DomainException("no_active_clock_in", "You are not clocked in.");

        var now = NowUtc;
        record.ClockOut(now, OrgClock.LocalTime(now, settings), settings, request.Notes);
        await db.SaveWithConflictCheckAsync("Attendance record was modified concurrently.", ct);
        return ToDto(record, employee.FullName);
    }

    public async Task<PagedResult<AttendanceRecordDto>> ListAsync(AttendanceQuery query, CancellationToken ct)
    {
        var q = db.AttendanceRecords.AsNoTracking();
        var visible = await scope.VisibleEmployeeIdsAsync(ct);
        if (visible is not null) q = q.Where(a => visible.Contains(a.EmployeeId));
        return await QueryAsync(q, query, ct);
    }

    public async Task<PagedResult<AttendanceRecordDto>> ListMineAsync(AttendanceQuery query, CancellationToken ct)
    {
        var me = currentUser.RequireEmployeeId();
        query.EmployeeId = null;
        query.DepartmentId = null;
        return await QueryAsync(db.AttendanceRecords.AsNoTracking().Where(a => a.EmployeeId == me), query, ct);
    }

    public async Task<AttendanceCorrectionDto> RequestCorrectionAsync(CreateCorrectionRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        var settings = await db.GetSettingsAsync(employee.OrganizationId, ct);
        if (await db.AttendanceCorrections.AnyAsync(c => c.EmployeeId == employee.Id && c.WorkDate == request.WorkDate
                                                         && c.Status == CorrectionStatus.Pending, ct))
            throw new ConflictException("A correction for this date is already pending review.");

        var record = await db.AttendanceRecords.AsNoTracking()
            .FirstOrDefaultAsync(a => a.EmployeeId == employee.Id && a.WorkDate == request.WorkDate, ct);
        var (inUtc, outUtc) = ToUtcRange(request.WorkDate, request.ClockIn, request.ClockOut, settings);

        var correction = new AttendanceCorrection
        {
            OrganizationId = employee.OrganizationId, EmployeeId = employee.Id, AttendanceRecordId = record?.Id,
            WorkDate = request.WorkDate, OriginalClockInUtc = record?.ClockInUtc, OriginalClockOutUtc = record?.ClockOutUtc,
            RequestedClockInUtc = inUtc, RequestedClockOutUtc = outUtc, Reason = request.Reason,
            RequestedByUserId = currentUser.RequireUserId()
        };
        db.AttendanceCorrections.Add(correction);
        if (employee.ManagerId is { } managerId)
            await notifications.NotifyEmployeeAsync(managerId, NotificationType.AttendanceCorrection, "Attendance correction requested",
                $"{employee.FullName} requested a correction for {request.WorkDate:yyyy-MM-dd}.", nameof(AttendanceCorrection), correction.Id, false, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(correction, employee.FullName);
    }

    public async Task<PagedResult<AttendanceCorrectionDto>> ListCorrectionsAsync(CorrectionQuery query, CancellationToken ct)
    {
        var q = db.AttendanceCorrections.AsNoTracking();
        var visible = await scope.VisibleEmployeeIdsAsync(ct);
        if (visible is not null) q = q.Where(c => visible.Contains(c.EmployeeId));
        if (query.Status.HasValue) q = q.Where(c => c.Status == query.Status);
        if (query.EmployeeId.HasValue) q = q.Where(c => c.EmployeeId == query.EmployeeId);
        return await q.OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => new AttendanceCorrectionDto(c.Id, c.EmployeeId, c.Employee!.FirstName + " " + c.Employee.LastName, c.WorkDate,
                c.OriginalClockInUtc, c.OriginalClockOutUtc, c.RequestedClockInUtc, c.RequestedClockOutUtc, c.Reason, c.Status,
                c.IsAdministrativeAdjustment, c.ReviewedAtUtc, c.ReviewNote, c.CreatedAtUtc))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public async Task<AttendanceCorrectionDto> ReviewCorrectionAsync(Guid correctionId, ReviewCorrectionRequest request, CancellationToken ct)
    {
        var correction = await db.AttendanceCorrections.Include(c => c.Employee)
            .FirstOrDefaultAsync(c => c.Id == correctionId, ct) ?? throw new NotFoundException(nameof(AttendanceCorrection), correctionId);
        // Employees can never review their own corrections; managers only within scope.
        if (!await scope.CanSuperviseEmployeeAsync(correction.EmployeeId, ct))
            throw new ForbiddenAccessException("You are not allowed to review this attendance correction.");

        var reviewer = currentUser.RequireUserId();
        var now = NowUtc;
        if (request.Approve)
        {
            correction.Approve(reviewer, now, request.Note);
            var settings = await db.GetSettingsAsync(correction.OrganizationId, ct);
            await ApplyToRecordAsync(correction.Employee!, correction.WorkDate, correction.RequestedClockInUtc, correction.RequestedClockOutUtc, settings, ct);
            audit.Record("attendance.correction_approved", nameof(AttendanceCorrection), correction.Id,
                new { correction.EmployeeId, correction.WorkDate, correction.OriginalClockInUtc, correction.OriginalClockOutUtc,
                      correction.RequestedClockInUtc, correction.RequestedClockOutUtc });
        }
        else
        {
            correction.Reject(reviewer, now, request.Note);
            audit.Record("attendance.correction_rejected", nameof(AttendanceCorrection), correction.Id, new { correction.EmployeeId, correction.WorkDate });
        }

        await notifications.NotifyEmployeeAsync(correction.EmployeeId, NotificationType.AttendanceCorrection,
            $"Attendance correction {(request.Approve ? "approved" : "rejected")}",
            $"Your correction for {correction.WorkDate:yyyy-MM-dd} was {(request.Approve ? "approved" : "rejected")}.",
            nameof(AttendanceCorrection), correction.Id, true, ct);
        await db.SaveWithConflictCheckAsync("Attendance was modified concurrently.", ct);
        return ToDto(correction, correction.Employee!.FullName);
    }

    public async Task<AttendanceRecordDto> AdjustAsync(AdjustAttendanceRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        if (employee.Id == currentUser.EmployeeId) throw new ForbiddenAccessException("You cannot adjust your own attendance.");
        var settings = await db.GetSettingsAsync(employee.OrganizationId, ct);
        var (inUtc, outUtc) = ToUtcRange(request.WorkDate, request.ClockIn, request.ClockOut, settings);
        if (inUtc > NowUtc) throw new DomainException("future_attendance", "Attendance cannot be recorded in the future.");

        var existing = await db.AttendanceRecords.AsNoTracking()
            .FirstOrDefaultAsync(a => a.EmployeeId == employee.Id && a.WorkDate == request.WorkDate, ct);
        var correction = new AttendanceCorrection
        {
            OrganizationId = employee.OrganizationId, EmployeeId = employee.Id, AttendanceRecordId = existing?.Id,
            WorkDate = request.WorkDate, OriginalClockInUtc = existing?.ClockInUtc, OriginalClockOutUtc = existing?.ClockOutUtc,
            RequestedClockInUtc = inUtc, RequestedClockOutUtc = outUtc, Reason = request.Reason,
            IsAdministrativeAdjustment = true, RequestedByUserId = currentUser.RequireUserId()
        };
        correction.Approve(currentUser.RequireUserId(), NowUtc, "Administrative adjustment");
        db.AttendanceCorrections.Add(correction);

        var record = await ApplyToRecordAsync(employee, request.WorkDate, inUtc, outUtc, settings, ct);
        correction.AttendanceRecordId = record.Id;
        // Administrative corrections are always written to the audit log with before/after values.
        audit.Record("attendance.adjusted", nameof(AttendanceRecord), record.Id,
            new { employee.Id, request.WorkDate, before = new { existing?.ClockInUtc, existing?.ClockOutUtc }, after = new { inUtc, outUtc }, request.Reason });
        await notifications.NotifyEmployeeAsync(employee.Id, NotificationType.AttendanceCorrection, "Attendance adjusted by HR",
            $"Your attendance for {request.WorkDate:yyyy-MM-dd} was adjusted: {request.Reason}", nameof(AttendanceRecord), record.Id, true, ct);
        await db.SaveWithConflictCheckAsync("Attendance was modified concurrently.", ct);
        return ToDto(record, employee.FullName);
    }

    public async Task<DailyAttendanceSummaryDto> GetDailySummaryAsync(DateOnly date, Guid? departmentId, CancellationToken ct)
    {
        var employees = await scope.ScopeEmployeesAsync(db.Employees.AsNoTracking(), ct);
        employees = employees.Where(e => Employee.CurrentStatuses.Contains(e.Status) && e.HireDate <= date);
        if (departmentId.HasValue) employees = employees.Where(e => e.DepartmentId == departmentId);
        var ids = employees.Select(e => e.Id);

        var records = await db.AttendanceRecords.AsNoTracking()
            .Where(a => a.WorkDate == date && ids.Contains(a.EmployeeId))
            .Select(a => new { a.EmployeeId, a.IsLate, a.IsEarlyDeparture, a.TotalHours, Open = a.ClockOutUtc == null })
            .ToListAsync(ct);
        var onLeave = await db.LeaveRequests.AsNoTracking()
            .Where(l => l.Status == LeaveRequestStatus.APPROVED && l.StartDate <= date && l.EndDate >= date && ids.Contains(l.EmployeeId))
            .Select(l => l.EmployeeId).Distinct().ToListAsync(ct);

        var isWorkingDay = date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;
        var present = records.Select(r => r.EmployeeId).Distinct().ToList();
        var leaveSet = onLeave;
        var absent = isWorkingDay
            ? await employees.Where(e => !present.Contains(e.Id) && !leaveSet.Contains(e.Id))
                .OrderBy(e => e.LastName)
                .Select(e => new AbsentEmployeeDto(e.Id, e.FirstName + " " + e.LastName, e.Department != null ? e.Department.Name : null))
                .ToListAsync(ct)
            : new List<AbsentEmployeeDto>();
        var expected = isWorkingDay ? await employees.CountAsync(ct) : 0;

        return new DailyAttendanceSummaryDto(date, expected, records.Count, records.Count(r => r.IsLate),
            records.Count(r => r.IsEarlyDeparture), leaveSet.Count, absent.Count, records.Count(r => r.Open),
            records.Sum(r => r.TotalHours ?? 0m), absent);
    }

    public async Task<MonthlyAttendanceSummaryDto> GetMonthlySummaryAsync(int year, int month, Guid? employeeId, CancellationToken ct)
    {
        if (month is < 1 or > 12 || year is < 2000 or > 2100) throw new AppValidationException("month", "Invalid year/month.");
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var today = DateOnly.FromDateTime(NowUtc);
        var countUntil = last < today ? last : today;

        var employees = await scope.ScopeEmployeesAsync(db.Employees.AsNoTracking(), ct);
        employees = employees.Where(e => e.HireDate <= last && (e.ExitDate == null || e.ExitDate >= first));
        if (employeeId.HasValue) employees = employees.Where(e => e.Id == employeeId);
        var people = await employees.Select(e => new { e.Id, Name = e.FirstName + " " + e.LastName, e.HireDate, e.ExitDate }).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();

        // Aggregation runs in the database.
        var stats = await db.AttendanceRecords.AsNoTracking()
            .Where(a => a.WorkDate >= first && a.WorkDate <= last && ids.Contains(a.EmployeeId))
            .GroupBy(a => a.EmployeeId)
            .Select(g => new
            {
                EmployeeId = g.Key,
                Days = g.Count(),
                Late = g.Count(a => a.IsLate),
                Early = g.Count(a => a.IsEarlyDeparture),
                Hours = g.Sum(a => a.TotalHours ?? 0m)
            })
            .ToDictionaryAsync(x => x.EmployeeId, ct);

        var leaves = await db.LeaveRequests.AsNoTracking()
            .Where(l => l.Status == LeaveRequestStatus.APPROVED && l.StartDate <= last && l.EndDate >= first && ids.Contains(l.EmployeeId))
            .Select(l => new { l.EmployeeId, l.StartDate, l.EndDate })
            .ToListAsync(ct);

        var monthRange = new DateRange(first, last);
        var rows = people.Select(p =>
        {
            var start = p.HireDate > first ? p.HireDate : first;
            var end = p.ExitDate is { } x && x < countUntil ? x : countUntil;
            DateRange? elapsed = end >= start ? new DateRange(start, end) : null;
            var working = elapsed?.CountWorkingDays() ?? 0;
            var approved = leaves.Where(l => l.EmployeeId == p.Id)
                .Select(l => new DateRange(l.StartDate, l.EndDate))
                .ToList();
            var leaveDays = approved.Sum(r => r.Intersect(monthRange)?.CountWorkingDays() ?? 0);
            // Only leave inside the days counted so far can explain an absence; later leave must not hide one.
            var elapsedLeaveDays = elapsed is { } window ? approved.Sum(r => r.Intersect(window)?.CountWorkingDays() ?? 0) : 0;
            stats.TryGetValue(p.Id, out var s);
            var days = s?.Days ?? 0;
            var hours = s?.Hours ?? 0m;
            return new EmployeeMonthlyAttendanceDto(p.Id, p.Name, working, days, s?.Late ?? 0, s?.Early ?? 0, leaveDays,
                Math.Max(0, working - days - elapsedLeaveDays), hours, days == 0 ? 0m : Math.Round(hours / days, 2, MidpointRounding.AwayFromZero));
        }).OrderBy(r => r.EmployeeName).ToList();

        return new MonthlyAttendanceSummaryDto(year, month, rows);
    }

    private async Task<AttendanceRecord> ApplyToRecordAsync(Employee employee, DateOnly workDate, DateTime inUtc, DateTime? outUtc,
        OrganizationSettings settings, CancellationToken ct)
    {
        var record = await db.AttendanceRecords.FirstOrDefaultAsync(a => a.EmployeeId == employee.Id && a.WorkDate == workDate, ct);
        if (record is null)
        {
            record = new AttendanceRecord { OrganizationId = employee.OrganizationId, EmployeeId = employee.Id, WorkDate = workDate };
            db.AttendanceRecords.Add(record);
        }
        record.ApplyCorrection(inUtc, outUtc, OrgClock.LocalTime(inUtc, settings),
            outUtc.HasValue ? OrgClock.LocalTime(outUtc.Value, settings) : null, settings);
        return record;
    }

    private static (DateTime In, DateTime? Out) ToUtcRange(DateOnly date, TimeOnly clockIn, TimeOnly? clockOut, OrganizationSettings settings)
    {
        var inUtc = OrgClock.ToUtc(date, clockIn, settings);
        DateTime? outUtc = clockOut.HasValue ? OrgClock.ToUtc(date, clockOut.Value, settings) : null;
        if (outUtc.HasValue && outUtc <= inUtc) throw new DomainException("invalid_time_range", "Clock-out time must be after clock-in time.");
        return (inUtc, outUtc);
    }

    private async Task<PagedResult<AttendanceRecordDto>> QueryAsync(IQueryable<AttendanceRecord> q, AttendanceQuery query, CancellationToken ct)
    {
        if (query.EmployeeId.HasValue) q = q.Where(a => a.EmployeeId == query.EmployeeId);
        if (query.DepartmentId.HasValue) q = q.Where(a => a.Employee!.DepartmentId == query.DepartmentId);
        if (query.From.HasValue) q = q.Where(a => a.WorkDate >= query.From);
        if (query.To.HasValue) q = q.Where(a => a.WorkDate <= query.To);
        if (query.Status.HasValue) q = q.Where(a => a.Status == query.Status);
        if (query.LateOnly == true) q = q.Where(a => a.IsLate);
        if (string.IsNullOrEmpty(query.SortBy)) query.SortDirection ??= "desc";

        return await q.ApplySort(query, SortFields, "workDate")
            .Select(a => new AttendanceRecordDto(a.Id, a.EmployeeId, a.Employee!.FirstName + " " + a.Employee.LastName, a.WorkDate,
                a.ClockInUtc, a.ClockOutUtc, a.TotalHours, a.Status, a.IsLate, a.IsEarlyDeparture, a.IsAdjusted, a.Notes))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    private static AttendanceRecordDto ToDto(AttendanceRecord a, string name) => new(a.Id, a.EmployeeId, name, a.WorkDate,
        a.ClockInUtc, a.ClockOutUtc, a.TotalHours, a.Status, a.IsLate, a.IsEarlyDeparture, a.IsAdjusted, a.Notes);

    private static AttendanceCorrectionDto ToDto(AttendanceCorrection c, string name) => new(c.Id, c.EmployeeId, name, c.WorkDate,
        c.OriginalClockInUtc, c.OriginalClockOutUtc, c.RequestedClockInUtc, c.RequestedClockOutUtc, c.Reason, c.Status,
        c.IsAdministrativeAdjustment, c.ReviewedAtUtc, c.ReviewNote, c.CreatedAtUtc);
}
