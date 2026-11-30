using FluentValidation;
using PeopleCore.Application.Common;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Attendance;

public sealed record AttendanceRecordDto(
    Guid Id, Guid EmployeeId, string EmployeeName, DateOnly WorkDate, DateTime? ClockInUtc, DateTime? ClockOutUtc,
    decimal? TotalHours, AttendanceStatus Status, bool IsLate, bool IsEarlyDeparture, bool IsAdjusted, string? Notes);

public sealed record ClockRequest(string? Notes);

/// <summary>Times are organization-local wall-clock times for <see cref="WorkDate"/>.</summary>
public sealed record CreateCorrectionRequest(DateOnly WorkDate, TimeOnly ClockIn, TimeOnly? ClockOut, string Reason);

public sealed record ReviewCorrectionRequest(bool Approve, string? Note);

/// <summary>Direct HR adjustment (applied immediately, always audited).</summary>
public sealed record AdjustAttendanceRequest(Guid EmployeeId, DateOnly WorkDate, TimeOnly ClockIn, TimeOnly? ClockOut, string Reason);

public sealed record AttendanceCorrectionDto(
    Guid Id, Guid EmployeeId, string EmployeeName, DateOnly WorkDate, DateTime? OriginalClockInUtc, DateTime? OriginalClockOutUtc,
    DateTime RequestedClockInUtc, DateTime? RequestedClockOutUtc, string Reason, CorrectionStatus Status,
    bool IsAdministrativeAdjustment, DateTime? ReviewedAtUtc, string? ReviewNote, DateTime CreatedAtUtc);

public sealed record DailyAttendanceSummaryDto(
    DateOnly Date, int ExpectedEmployees, int Present, int Late, int EarlyDepartures, int OnLeave, int Absent, int StillClockedIn,
    decimal TotalHours, IReadOnlyList<AbsentEmployeeDto> AbsentEmployees);

public sealed record AbsentEmployeeDto(Guid EmployeeId, string EmployeeName, string? DepartmentName);

public sealed record MonthlyAttendanceSummaryDto(int Year, int Month, IReadOnlyList<EmployeeMonthlyAttendanceDto> Employees);

public sealed record EmployeeMonthlyAttendanceDto(
    Guid EmployeeId, string EmployeeName, int WorkingDays, int DaysPresent, int LateArrivals, int EarlyDepartures,
    int LeaveDays, int AbsentDays, decimal TotalHours, decimal AverageHours);

public sealed class AttendanceQuery : PageQuery
{
    public Guid? EmployeeId { get; set; }
    public Guid? DepartmentId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public AttendanceStatus? Status { get; set; }
    public bool? LateOnly { get; set; }
}

public sealed class CorrectionQuery : PageQuery
{
    public CorrectionStatus? Status { get; set; }
    public Guid? EmployeeId { get; set; }
}

public sealed class ClockRequestValidator : AbstractValidator<ClockRequest>
{
    public ClockRequestValidator() => RuleFor(x => x.Notes).MaximumLength(500);
}

public sealed class CreateCorrectionRequestValidator : AbstractValidator<CreateCorrectionRequest>
{
    public CreateCorrectionRequestValidator(TimeProvider clock)
    {
        RuleFor(x => x.WorkDate).LessThanOrEqualTo(_ => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .WithMessage("Corrections cannot be requested for future dates.");
        RuleFor(x => x.ClockOut).GreaterThan(x => x.ClockIn).When(x => x.ClockOut.HasValue)
            .WithMessage("Clock-out must be after clock-in.");
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class AdjustAttendanceRequestValidator : AbstractValidator<AdjustAttendanceRequest>
{
    public AdjustAttendanceRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.ClockOut).GreaterThan(x => x.ClockIn).When(x => x.ClockOut.HasValue)
            .WithMessage("Clock-out must be after clock-in.");
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class ReviewCorrectionRequestValidator : AbstractValidator<ReviewCorrectionRequest>
{
    public ReviewCorrectionRequestValidator()
    {
        RuleFor(x => x.Note).NotEmpty().When(x => !x.Approve).WithMessage("A note is required when rejecting a correction.");
        RuleFor(x => x.Note).MaximumLength(500);
    }
}
