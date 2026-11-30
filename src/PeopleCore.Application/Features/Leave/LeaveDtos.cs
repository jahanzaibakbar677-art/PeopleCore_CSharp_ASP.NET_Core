using FluentValidation;
using PeopleCore.Application.Common;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Leave;

public sealed record LeavePolicyDto(decimal AnnualAllocationDays, bool EnforceBalance, decimal MaxNegativeBalanceDays,
    decimal CarryForwardLimitDays, int MinNoticeDays, int? MaxConsecutiveDays, bool AllowCancellationOfApproved);

public sealed record LeaveTypeDto(Guid Id, string Name, string Code, LeaveCategory Category, bool IsPaid, string? Description,
    bool IsActive, LeavePolicyDto? Policy);

public sealed record CreateLeaveTypeRequest(string Name, string Code, LeaveCategory Category, bool IsPaid, string? Description,
    LeavePolicyDto Policy);

public sealed record LeaveBalanceDto(Guid Id, Guid EmployeeId, Guid LeaveTypeId, string LeaveTypeName, LeaveCategory Category, int Year,
    decimal AllocatedDays, decimal CarriedOverDays, decimal UsedDays, decimal PendingDays, decimal AvailableDays);

public sealed record AllocateBalancesRequest(int Year, bool CarryForward = true);

public sealed record AllocationResultDto(int Year, int Created, int Skipped);

public sealed record CreateLeaveRequestRequest(Guid LeaveTypeId, DateOnly StartDate, DateOnly EndDate, string? Reason);

public sealed record LeaveDecisionRequest(string? Note);

public sealed record CancelLeaveRequest(string? Reason);

public sealed record LeaveRequestDto(
    Guid Id, Guid EmployeeId, string EmployeeName, Guid LeaveTypeId, string LeaveTypeName, DateOnly StartDate, DateOnly EndDate,
    decimal Days, string? Reason, LeaveRequestStatus Status, Guid? ReviewedByEmployeeId, DateTime? ReviewedAtUtc,
    string? DecisionNote, DateTime? CancelledAtUtc, DateTime CreatedAtUtc);

public sealed class LeaveRequestQuery : PageQuery
{
    public LeaveRequestStatus? Status { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? LeaveTypeId { get; set; }
    public Guid? DepartmentId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>When true, only requests the caller may act on (pending, in scope, not their own).</summary>
    public bool? AwaitingMyApproval { get; set; }
}

public sealed class LeavePolicyDtoValidator : AbstractValidator<LeavePolicyDto>
{
    public LeavePolicyDtoValidator()
    {
        RuleFor(x => x.AnnualAllocationDays).InclusiveBetween(0, 366).PrecisionScale(5, 2, true);
        RuleFor(x => x.MaxNegativeBalanceDays).InclusiveBetween(0, 60);
        RuleFor(x => x.CarryForwardLimitDays).InclusiveBetween(0, 366);
        RuleFor(x => x.MinNoticeDays).InclusiveBetween(0, 365);
        RuleFor(x => x.MaxConsecutiveDays).InclusiveBetween(1, 366).When(x => x.MaxConsecutiveDays.HasValue);
    }
}

public sealed class CreateLeaveTypeRequestValidator : AbstractValidator<CreateLeaveTypeRequest>
{
    public CreateLeaveTypeRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(20).Matches("^[A-Z0-9_-]+$");
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Policy).NotNull().SetValidator(new LeavePolicyDtoValidator());
    }
}

public sealed class AllocateBalancesRequestValidator : AbstractValidator<AllocateBalancesRequest>
{
    public AllocateBalancesRequestValidator() => RuleFor(x => x.Year).InclusiveBetween(2000, 2100);
}

public sealed class CreateLeaveRequestRequestValidator : AbstractValidator<CreateLeaveRequestRequest>
{
    public CreateLeaveRequestRequestValidator()
    {
        RuleFor(x => x.LeaveTypeId).NotEmpty();
        RuleFor(x => x.EndDate).GreaterThanOrEqualTo(x => x.StartDate).WithMessage("End date must be on or after start date.");
        RuleFor(x => x.Reason).MaximumLength(1000);
    }
}

public sealed class LeaveDecisionRequestValidator : AbstractValidator<LeaveDecisionRequest>
{
    public LeaveDecisionRequestValidator() => RuleFor(x => x.Note).MaximumLength(1000);
}

public sealed class CancelLeaveRequestValidator : AbstractValidator<CancelLeaveRequest>
{
    public CancelLeaveRequestValidator() => RuleFor(x => x.Reason).MaximumLength(500);
}
