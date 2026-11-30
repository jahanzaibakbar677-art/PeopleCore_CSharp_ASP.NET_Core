using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Domain.Entities;

public class LeaveType : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public LeaveCategory Category { get; set; }
    public bool IsPaid { get; set; } = true;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public LeavePolicy? Policy { get; set; }
}

/// <summary>Configurable rules for one leave type within an organization.</summary>
public class LeavePolicy : TenantEntity
{
    public Guid LeaveTypeId { get; set; }
    public LeaveType? LeaveType { get; set; }
    public decimal AnnualAllocationDays { get; set; }
    /// <summary>When false (e.g. unpaid leave), requests are not limited by the balance; usage is still tracked.</summary>
    public bool EnforceBalance { get; set; } = true;
    /// <summary>How many days below zero the balance may go when <see cref="EnforceBalance"/> is true.</summary>
    public decimal MaxNegativeBalanceDays { get; set; }
    public decimal CarryForwardLimitDays { get; set; }
    public int MinNoticeDays { get; set; }
    public int? MaxConsecutiveDays { get; set; }
    /// <summary>Approved requests may be cancelled before their start date; the deducted days are restored.</summary>
    public bool AllowCancellationOfApproved { get; set; } = true;

    public void Validate()
    {
        if (AnnualAllocationDays < 0 || AnnualAllocationDays > 366)
            throw new DomainException("invalid_allocation", "Annual allocation must be between 0 and 366 days.");
        if (MaxNegativeBalanceDays < 0 || CarryForwardLimitDays < 0 || MinNoticeDays < 0)
            throw new DomainException("invalid_policy", "Policy limits cannot be negative.");
        if (MaxConsecutiveDays is <= 0)
            throw new DomainException("invalid_policy", "Maximum consecutive days must be positive.");
    }
}

/// <summary>
/// Per employee / leave type / year balance.
/// Available = Allocated + CarriedOver - Used - Pending. Pending days are reserved on submission so two
/// concurrent requests cannot both consume the same balance. Protected by an optimistic concurrency token.
/// </summary>
public class LeaveBalance : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid LeaveTypeId { get; set; }
    public LeaveType? LeaveType { get; set; }
    public int Year { get; set; }
    public decimal AllocatedDays { get; set; }
    public decimal CarriedOverDays { get; set; }
    public decimal UsedDays { get; set; }
    public decimal PendingDays { get; set; }
    public byte[]? RowVersion { get; set; }

    public decimal AvailableDays => AllocatedDays + CarriedOverDays - UsedDays - PendingDays;

    public void Reserve(decimal days, LeavePolicy policy)
    {
        EnsurePositive(days);
        if (policy.EnforceBalance && AvailableDays - days < -policy.MaxNegativeBalanceDays)
            throw new DomainException("insufficient_leave_balance",
                $"Insufficient leave balance: requested {days} day(s), available {AvailableDays} day(s).");
        PendingDays += days;
    }

    /// <summary>Pending days become used days (request approved).</summary>
    public void ConfirmReserved(decimal days)
    {
        EnsurePositive(days);
        if (PendingDays < days) throw new DomainException("balance_inconsistent", "Pending balance is lower than the request.");
        PendingDays -= days;
        UsedDays += days;
    }

    /// <summary>Pending days are returned (request rejected or pending request cancelled).</summary>
    public void ReleaseReserved(decimal days)
    {
        EnsurePositive(days);
        if (PendingDays < days) throw new DomainException("balance_inconsistent", "Pending balance is lower than the request.");
        PendingDays -= days;
    }

    /// <summary>Used days are returned (approved request cancelled before it started).</summary>
    public void RestoreUsed(decimal days)
    {
        EnsurePositive(days);
        if (UsedDays < days) throw new DomainException("balance_inconsistent", "Used balance is lower than the request.");
        UsedDays -= days;
    }

    private static void EnsurePositive(decimal days)
    {
        if (days <= 0) throw new DomainException("invalid_days", "Leave days must be positive.");
    }
}

public class LeaveRequest : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid LeaveTypeId { get; set; }
    public LeaveType? LeaveType { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    /// <summary>Charged working days (weekends excluded).</summary>
    public decimal Days { get; set; }
    public string? Reason { get; set; }
    public LeaveRequestStatus Status { get; set; } = LeaveRequestStatus.PENDING;
    public Guid? ReviewedByEmployeeId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string? DecisionNote { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public string? CancellationReason { get; set; }
    public byte[]? RowVersion { get; set; }

    public DateRange Range => new(StartDate, EndDate);

    public static LeaveRequest Create(Employee employee, LeaveType type, LeavePolicy policy, DateOnly start, DateOnly end,
        string? reason, DateOnly today)
    {
        var range = new DateRange(start, end);
        if (!employee.IsCurrent) throw new DomainException("employee_not_active", "Only current employees can request leave.");
        if (!type.IsActive) throw new DomainException("leave_type_inactive", "This leave type is not active.");
        if (start.Year != end.Year)
            throw new DomainException("leave_spans_years", "A leave request cannot span two calendar years. Submit one request per year.");
        if (policy.MinNoticeDays > 0 && start < today.AddDays(policy.MinNoticeDays))
            throw new DomainException("insufficient_notice", $"This leave type requires at least {policy.MinNoticeDays} day(s) notice.");
        var days = range.CountWorkingDays();
        if (days == 0) throw new DomainException("no_working_days", "The selected range contains no working days.");
        if (policy.MaxConsecutiveDays.HasValue && days > policy.MaxConsecutiveDays.Value)
            throw new DomainException("too_many_days", $"This leave type allows at most {policy.MaxConsecutiveDays} consecutive working days.");

        return new LeaveRequest
        {
            OrganizationId = employee.OrganizationId,
            EmployeeId = employee.Id,
            LeaveTypeId = type.Id,
            StartDate = start,
            EndDate = end,
            Days = days,
            Reason = reason
        };
    }

    public void Approve(Guid reviewerEmployeeId, Guid reviewerUserId, DateTime nowUtc, string? note)
    {
        EnsureReviewable(reviewerEmployeeId);
        Status = LeaveRequestStatus.APPROVED;
        SetReview(reviewerEmployeeId, reviewerUserId, nowUtc, note);
    }

    public void Reject(Guid reviewerEmployeeId, Guid reviewerUserId, DateTime nowUtc, string? note)
    {
        EnsureReviewable(reviewerEmployeeId);
        if (string.IsNullOrWhiteSpace(note))
            throw new DomainException("rejection_reason_required", "A reason is required when rejecting a leave request.");
        Status = LeaveRequestStatus.REJECTED;
        SetReview(reviewerEmployeeId, reviewerUserId, nowUtc, note);
    }

    /// <summary>Cancels the request. Returns the status it had before cancellation so the caller can restore the right balance bucket.</summary>
    public LeaveRequestStatus Cancel(LeavePolicy policy, DateOnly today, DateTime nowUtc, string? reason)
    {
        var previous = Status;
        switch (Status)
        {
            case LeaveRequestStatus.PENDING:
                break;
            case LeaveRequestStatus.APPROVED:
                if (!policy.AllowCancellationOfApproved)
                    throw new DomainException("cancellation_not_allowed", "Approved requests of this leave type cannot be cancelled.");
                if (StartDate <= today)
                    throw new DomainException("leave_already_started", "Approved leave can only be cancelled before it starts.");
                break;
            default:
                throw new InvalidStatusTransitionException(nameof(LeaveRequest), Status.ToString(), nameof(LeaveRequestStatus.CANCELLED));
        }

        Status = LeaveRequestStatus.CANCELLED;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason;
        return previous;
    }

    private void EnsureReviewable(Guid reviewerEmployeeId)
    {
        if (Status != LeaveRequestStatus.PENDING)
            throw new DomainException("leave_already_reviewed", $"Leave request is already {Status}.");
        if (reviewerEmployeeId == EmployeeId)
            throw new DomainException("self_approval", "Employees cannot review their own leave requests.");
    }

    private void SetReview(Guid reviewerEmployeeId, Guid reviewerUserId, DateTime nowUtc, string? note)
    {
        ReviewedByEmployeeId = reviewerEmployeeId == Guid.Empty ? null : reviewerEmployeeId;
        ReviewedByUserId = reviewerUserId;
        ReviewedAtUtc = nowUtc;
        DecisionNote = note;
    }
}
