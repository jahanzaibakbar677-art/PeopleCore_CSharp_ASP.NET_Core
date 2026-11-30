namespace PeopleCore.Application.Common.Security;

public static class Roles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string HrAdmin = "HRAdmin";
    public const string Manager = "Manager";
    public const string Employee = "Employee";

    public static readonly string[] All = [SuperAdmin, HrAdmin, Manager, Employee];

    /// <summary>Roles an HR administrator may grant inside their own organization.</summary>
    public static readonly string[] AssignableByHr = [Manager, Employee];
}

/// <summary>Fine-grained permissions stored as "permission" claims on a user.</summary>
public static class Permissions
{
    public const string ClaimType = "permission";

    /// <summary>Explicit grant that lets a non-HR user (e.g. a manager) see salary/payroll data within their scope.</summary>
    public const string SalaryView = "salary.view";

    public static readonly string[] All = [SalaryView];
}

/// <summary>Authorization policy names used by the API layer.</summary>
public static class Policies
{
    public const string SuperAdminOnly = "SuperAdminOnly";
    public const string HrOrAbove = "HrOrAbove";
    public const string ManagerOrAbove = "ManagerOrAbove";
    public const string CanViewSalary = "CanViewSalary";
    public const string CanManagePayroll = "CanManagePayroll";
    public const string Authenticated = "Authenticated";
}

/// <summary>Custom JWT claim names.</summary>
/// <remarks>Tokens use short JWT claim names and inbound claim mapping is disabled, so these are the exact names
/// found on the authenticated principal.</remarks>
public static class AppClaims
{
    public const string Subject = "sub";
    public const string Email = "email";
    public const string Role = "role";
    public const string SecurityStamp = "sstamp";
    public const string OrganizationId = "org_id";
    public const string EmployeeId = "employee_id";
    public const string FullName = "name";
}
