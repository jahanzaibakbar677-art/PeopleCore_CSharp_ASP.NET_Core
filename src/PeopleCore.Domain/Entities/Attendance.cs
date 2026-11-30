using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Domain.Entities;

/// <summary>
/// One attendance record per employee per organization-local work day.
/// Instants are stored in UTC; <see cref="WorkDate"/> is the calendar date in the organization's time zone.
/// </summary>
public class AttendanceRecord : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public DateOnly WorkDate { get; set; }
    public DateTime? ClockInUtc { get; set; }
    public DateTime? ClockOutUtc { get; set; }
    /// <summary>Total worked hours, rounded to 2 decimals. Null while clocked in.</summary>
    public decimal? TotalHours { get; set; }
    public AttendanceStatus Status { get; set; } = AttendanceStatus.Present;
    public bool IsLate { get; set; }
    public bool IsEarlyDeparture { get; set; }
    public string? Notes { get; set; }
    public bool IsAdjusted { get; set; }
    public byte[]? RowVersion { get; set; }

    public ICollection<AttendanceCorrection> Corrections { get; set; } = new List<AttendanceCorrection>();

    public bool IsOpen => ClockInUtc.HasValue && !ClockOutUtc.HasValue;

    public static AttendanceRecord ClockIn(Employee employee, DateTime nowUtc, DateOnly localDate, TimeOnly localTime,
        OrganizationSettings settings, string? notes)
    {
        if (!employee.IsCurrent)
            throw new DomainException("employee_not_active", "Only current employees can clock in.");
        var late = localTime > settings.WorkdayStart.AddMinutes(settings.LateGraceMinutes);
        return new AttendanceRecord
        {
            OrganizationId = employee.OrganizationId,
            EmployeeId = employee.Id,
            WorkDate = localDate,
            ClockInUtc = nowUtc,
            IsLate = late,
            Status = late ? AttendanceStatus.Late : AttendanceStatus.Present,
            Notes = notes
        };
    }

    public void ClockOut(DateTime nowUtc, TimeOnly localTime, OrganizationSettings settings, string? notes)
    {
        if (!IsOpen)
            throw new DomainException("no_active_clock_in", "There is no active clock-in to close.");
        if (nowUtc <= ClockInUtc!.Value)
            throw new DomainException("invalid_time_range", "Clock-out time must be after clock-in time.");

        ClockOutUtc = nowUtc;
        TotalHours = CalculateHours(ClockInUtc.Value, nowUtc);
        IsEarlyDeparture = localTime < settings.WorkdayEnd.AddMinutes(-settings.EarlyDepartureGraceMinutes);
        Status = ResolveStatus(IsLate, IsEarlyDeparture);
        if (!string.IsNullOrWhiteSpace(notes)) Notes = string.IsNullOrWhiteSpace(Notes) ? notes : $"{Notes} | {notes}";
    }

    /// <summary>Overwrites the times (HR adjustment or approved correction). Caller supplies the local wall-clock times.</summary>
    public void ApplyCorrection(DateTime clockInUtc, DateTime? clockOutUtc, TimeOnly localIn, TimeOnly? localOut,
        OrganizationSettings settings)
    {
        if (clockOutUtc.HasValue && clockOutUtc.Value <= clockInUtc)
            throw new DomainException("invalid_time_range", "Clock-out time must be after clock-in time.");
        if (clockOutUtc.HasValue && clockOutUtc.Value - clockInUtc > TimeSpan.FromHours(24))
            throw new DomainException("invalid_time_range", "A single attendance session cannot exceed 24 hours.");

        ClockInUtc = clockInUtc;
        ClockOutUtc = clockOutUtc;
        IsLate = localIn > settings.WorkdayStart.AddMinutes(settings.LateGraceMinutes);
        IsEarlyDeparture = localOut.HasValue && localOut.Value < settings.WorkdayEnd.AddMinutes(-settings.EarlyDepartureGraceMinutes);
        TotalHours = clockOutUtc.HasValue ? CalculateHours(clockInUtc, clockOutUtc.Value) : null;
        Status = ResolveStatus(IsLate, IsEarlyDeparture);
        IsAdjusted = true;
    }

    public static decimal CalculateHours(DateTime inUtc, DateTime outUtc)
    {
        if (outUtc <= inUtc) throw new DomainException("invalid_time_range", "Clock-out time must be after clock-in time.");
        var minutes = (decimal)(outUtc - inUtc).TotalMinutes;
        return Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);
    }

    private static AttendanceStatus ResolveStatus(bool late, bool early) => (late, early) switch
    {
        (true, true) => AttendanceStatus.LateAndEarlyDeparture,
        (true, false) => AttendanceStatus.Late,
        (false, true) => AttendanceStatus.EarlyDeparture,
        _ => AttendanceStatus.Present
    };
}

/// <summary>Employee-requested or HR-made correction to an attendance record. Keeps the original values as history.</summary>
public class AttendanceCorrection : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid? AttendanceRecordId { get; set; }
    public AttendanceRecord? AttendanceRecord { get; set; }
    public DateOnly WorkDate { get; set; }
    public DateTime? OriginalClockInUtc { get; set; }
    public DateTime? OriginalClockOutUtc { get; set; }
    public DateTime RequestedClockInUtc { get; set; }
    public DateTime? RequestedClockOutUtc { get; set; }
    public string Reason { get; set; } = string.Empty;
    public CorrectionStatus Status { get; set; } = CorrectionStatus.Pending;
    public bool IsAdministrativeAdjustment { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }

    public void Approve(Guid reviewerUserId, DateTime nowUtc, string? note)
    {
        EnsurePending();
        Status = CorrectionStatus.Approved;
        ReviewedByUserId = reviewerUserId;
        ReviewedAtUtc = nowUtc;
        ReviewNote = note;
    }

    public void Reject(Guid reviewerUserId, DateTime nowUtc, string? note)
    {
        EnsurePending();
        Status = CorrectionStatus.Rejected;
        ReviewedByUserId = reviewerUserId;
        ReviewedAtUtc = nowUtc;
        ReviewNote = note;
    }

    private void EnsurePending()
    {
        if (Status != CorrectionStatus.Pending)
            throw new DomainException("correction_already_reviewed", "This correction has already been reviewed.");
    }
}
