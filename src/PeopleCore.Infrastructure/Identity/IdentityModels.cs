using Microsoft.AspNetCore.Identity;

namespace PeopleCore.Infrastructure.Identity;

/// <summary>ASP.NET Core Identity user. Password hashing, lockout and security stamps come from Identity.</summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public string FullName { get; set; } = string.Empty;
    /// <summary>Owning organization. Null only for Super Administrators.</summary>
    public Guid? OrganizationId { get; set; }
    /// <summary>Linked employee profile (null for administrators without an employee record).</summary>
    public Guid? EmployeeId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastLoginAtUtc { get; set; }
}

public class ApplicationRole : IdentityRole<Guid>
{
    public ApplicationRole()
    {
    }

    public ApplicationRole(string roleName) : base(roleName)
    {
    }

    public string? Description { get; set; }
}
