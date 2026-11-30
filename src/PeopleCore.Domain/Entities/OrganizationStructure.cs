using PeopleCore.Domain.Common;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Entities;

public class Department : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Employee who manages this department (optional).</summary>
    public Guid? ManagerEmployeeId { get; set; }
    public Employee? ManagerEmployee { get; set; }

    public ICollection<Employee> Employees { get; set; } = new List<Employee>();

    public void Deactivate(int activeEmployeeCount)
    {
        if (activeEmployeeCount > 0)
            throw new DomainException("department_not_empty",
                $"Department still has {activeEmployeeCount} active employee(s). Reassign them first.");
        IsActive = false;
    }
}

public class JobPosition : TenantEntity
{
    public string Title { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Level { get; set; }
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public decimal MinSalary { get; set; }
    public decimal MaxSalary { get; set; }
    public bool IsActive { get; set; } = true;

    public void SetSalaryRange(decimal min, decimal max)
    {
        if (min < 0 || max < 0) throw new DomainException("invalid_salary_range", "Salary values cannot be negative.");
        if (max < min) throw new DomainException("invalid_salary_range", "Maximum salary must be greater than or equal to minimum salary.");
        MinSalary = min;
        MaxSalary = max;
    }
}
