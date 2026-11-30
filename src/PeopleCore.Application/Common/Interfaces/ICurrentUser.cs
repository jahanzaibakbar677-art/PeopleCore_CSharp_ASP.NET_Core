using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Security;

namespace PeopleCore.Application.Common.Interfaces;

/// <summary>The authenticated caller plus the effective tenant for this request.</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }
    string? Email { get; }
    /// <summary>Effective organization (tenant). For a Super Administrator this comes from the optional
    /// X-Organization-Id header; for everyone else it is the organization claim in the JWT.</summary>
    Guid? OrganizationId { get; }
    Guid? EmployeeId { get; }
    IReadOnlyCollection<string> Roles { get; }
    bool IsAuthenticated { get; }
    /// <summary>True for background jobs (no HTTP request) — trusted code that may read across tenants.</summary>
    bool IsSystem { get; }
    string? IpAddress { get; }
    bool HasPermission(string permission);
}

public static class CurrentUserExtensions
{
    public static bool IsSuperAdmin(this ICurrentUser u) => u.Roles.Contains(Security.Roles.SuperAdmin);
    public static bool IsHrAdmin(this ICurrentUser u) => u.Roles.Contains(Security.Roles.HrAdmin);
    public static bool IsManager(this ICurrentUser u) => u.Roles.Contains(Security.Roles.Manager);

    /// <summary>Super Admin or HR Admin: organization-wide HR access.</summary>
    public static bool IsHrOrAbove(this ICurrentUser u) => u.IsSuperAdmin() || u.IsHrAdmin();

    public static bool CanViewSalary(this ICurrentUser u) => u.IsHrOrAbove() || u.HasPermission(Permissions.SalaryView);

    /// <summary>True when tenant filters are bypassed (Super Admin without a selected organization, or system jobs).</summary>
    public static bool BypassesTenantFilter(this ICurrentUser u) => u.IsSystem || (u.IsSuperAdmin() && u.OrganizationId is null);

    public static Guid RequireUserId(this ICurrentUser u) =>
        u.UserId ?? throw new ForbiddenAccessException("An authenticated user is required.");

    public static Guid RequireOrganizationId(this ICurrentUser u) =>
        u.OrganizationId ?? throw new AppValidationException("organization",
            "An organization context is required. Super Administrators must send the X-Organization-Id header for this operation.");

    public static Guid RequireEmployeeId(this ICurrentUser u) =>
        u.EmployeeId ?? throw new ForbiddenAccessException("This operation requires an employee profile linked to your account.");
}
