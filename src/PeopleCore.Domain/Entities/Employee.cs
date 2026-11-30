using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Entities;

public class Employee : TenantEntity
{
    /// <summary>Human-readable employee identifier, unique within the organization (e.g. "NWD-0007").</summary>
    public string EmployeeNumber { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string WorkEmail { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? AddressLine { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? EmergencyContactName { get; set; }
    public string? EmergencyContactPhone { get; set; }
    public DateOnly HireDate { get; set; }
    public DateOnly? ExitDate { get; set; }

    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public Guid? JobPositionId { get; set; }
    public JobPosition? JobPosition { get; set; }
    public Guid? ManagerId { get; set; }
    public Employee? Manager { get; set; }
    public Guid? SalaryStructureId { get; set; }
    public SalaryStructure? SalaryStructure { get; set; }

    public EmploymentType EmploymentType { get; set; } = EmploymentType.FullTime;
    public EmploymentStatus Status { get; set; } = EmploymentStatus.Onboarding;

    /// <summary>Linked Identity user account (null until an account is provisioned).</summary>
    public Guid? UserId { get; set; }

    public ICollection<EmploymentHistory> History { get; set; } = new List<EmploymentHistory>();

    public string FullName => $"{FirstName} {LastName}";

    /// <summary>Statuses in which the employee is still "on the books" (counts toward headcount, payroll, attendance).</summary>
    public static readonly EmploymentStatus[] CurrentStatuses =
    [
        EmploymentStatus.Onboarding, EmploymentStatus.Active, EmploymentStatus.OnLeave,
        EmploymentStatus.Suspended, EmploymentStatus.Offboarding
    ];

    public bool IsCurrent => CurrentStatuses.Contains(Status);

    private static readonly Dictionary<EmploymentStatus, EmploymentStatus[]> AllowedTransitions = new()
    {
        [EmploymentStatus.Onboarding] = [EmploymentStatus.Active, EmploymentStatus.Suspended, EmploymentStatus.Offboarding, EmploymentStatus.Terminated, EmploymentStatus.Resigned],
        [EmploymentStatus.Active] = [EmploymentStatus.OnLeave, EmploymentStatus.Suspended, EmploymentStatus.Offboarding, EmploymentStatus.Terminated, EmploymentStatus.Resigned],
        [EmploymentStatus.OnLeave] = [EmploymentStatus.Active, EmploymentStatus.Suspended, EmploymentStatus.Offboarding],
        [EmploymentStatus.Suspended] = [EmploymentStatus.Active, EmploymentStatus.Offboarding, EmploymentStatus.Terminated],
        [EmploymentStatus.Offboarding] = [EmploymentStatus.Active, EmploymentStatus.Terminated, EmploymentStatus.Resigned],
        [EmploymentStatus.Terminated] = [],
        [EmploymentStatus.Resigned] = []
    };

    public bool CanTransitionTo(EmploymentStatus next) => AllowedTransitions[Status].Contains(next);

    /// <summary>Changes the employment status and records the change in the employment history.</summary>
    public EmploymentHistory ChangeStatus(EmploymentStatus next, DateOnly effectiveDate, string? reason, Guid? changedByUserId)
    {
        if (next == Status) throw new DomainException("status_unchanged", $"Employee is already {Status}.");
        if (!CanTransitionTo(next)) throw new InvalidStatusTransitionException(nameof(Employee), Status.ToString(), next.ToString());

        var history = EmploymentHistory.For(this, EmploymentChangeType.StatusChange, effectiveDate,
            Status.ToString(), next.ToString(), reason, changedByUserId);
        Status = next;
        if (next is EmploymentStatus.Terminated or EmploymentStatus.Resigned) ExitDate ??= effectiveDate;
        History.Add(history);
        return history;
    }

    public void EnsureNotSelfManaged(Guid? managerId)
    {
        if (managerId.HasValue && managerId.Value == Id)
            throw new DomainException("invalid_manager", "An employee cannot be their own manager.");
    }
}

/// <summary>Immutable log of changes to an employee's employment (department, position, status ...).</summary>
public class EmploymentHistory : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public EmploymentChangeType ChangeType { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public string? FromValue { get; set; }
    public string? ToValue { get; set; }
    public string? Reason { get; set; }
    public Guid? ChangedByUserId { get; set; }

    public static EmploymentHistory For(Employee employee, EmploymentChangeType type, DateOnly effective,
        string? from, string? to, string? reason, Guid? changedBy) => new()
    {
        OrganizationId = employee.OrganizationId,
        EmployeeId = employee.Id,
        ChangeType = type,
        EffectiveDate = effective,
        FromValue = from,
        ToValue = to,
        Reason = reason,
        ChangedByUserId = changedBy
    };
}
