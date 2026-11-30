using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.UnitTests;

/// <summary>Deterministic clock for tests.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class TestData
{
    // A Wednesday, so "today" is a working day and next week is predictable.
    public static readonly DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
    public static DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    public static Employee Employee(Guid orgId, string number = "E-1", EmploymentStatus status = EmploymentStatus.Active,
        Guid? managerId = null, Guid? departmentId = null) => new()
    {
        OrganizationId = orgId, EmployeeNumber = number, FirstName = "Test", LastName = number, WorkEmail = $"{number.ToLowerInvariant()}@test.dev",
        HireDate = Today.AddYears(-1), Status = status, ManagerId = managerId, DepartmentId = departmentId
    };

    public static OrganizationSettings Settings() => new()
    {
        TimeZoneId = "UTC", WorkdayStart = new TimeOnly(9, 0), WorkdayEnd = new TimeOnly(17, 0), LateGraceMinutes = 10, EarlyDepartureGraceMinutes = 10
    };

    public static (LeaveType Type, LeavePolicy Policy) AnnualLeave(Guid orgId, decimal allocation = 20m, int notice = 0)
    {
        var type = new LeaveType { OrganizationId = orgId, Name = "Annual", Code = "ANNUAL", Category = LeaveCategory.Annual };
        var policy = new LeavePolicy { OrganizationId = orgId, LeaveTypeId = type.Id, AnnualAllocationDays = allocation, MinNoticeDays = notice, EnforceBalance = true };
        type.Policy = policy;
        return (type, policy);
    }

    /// <summary>Next Monday on or after the given date.</summary>
    public static DateOnly NextMonday(DateOnly from)
    {
        var d = from.AddDays(1);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }
}
