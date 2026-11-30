using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;

namespace PeopleCore.Infrastructure.Identity;

/// <summary>
/// Resolves the caller from the validated JWT. Outside an HTTP request (hosted services, startup seeding)
/// the caller is the trusted system context, which may read across tenants.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public const string OrganizationHeader = "X-Organization-Id";

    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsSystem => accessor.HttpContext is null;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId => ParseGuid(Principal?.FindFirstValue(AppClaims.Subject));

    public string? Email => Principal?.FindFirstValue(AppClaims.Email);

    public Guid? EmployeeId => ParseGuid(Principal?.FindFirstValue(AppClaims.EmployeeId));

    public IReadOnlyCollection<string> Roles =>
        Principal?.FindAll(AppClaims.Role).Select(c => c.Value).Distinct().ToArray() ?? [];

    public Guid? OrganizationId
    {
        get
        {
            if (!IsAuthenticated) return null;
            if (Roles.Contains(Application.Common.Security.Roles.SuperAdmin))
            {
                // Super Admins have no home tenant; they may scope a request to one organization via header.
                var header = accessor.HttpContext?.Request.Headers[OrganizationHeader].FirstOrDefault();
                return ParseGuid(header);
            }
            return ParseGuid(Principal?.FindFirstValue(AppClaims.OrganizationId));
        }
    }

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public bool HasPermission(string permission) =>
        Principal?.FindAll(Permissions.ClaimType).Any(c => c.Value == permission) == true;

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var g) ? g : null;
}

/// <summary>Trusted system identity used by design-time tooling and tests.</summary>
public sealed class SystemCurrentUser : ICurrentUser
{
    public Guid? UserId => null;
    public string? Email => "system";
    public Guid? OrganizationId => null;
    public Guid? EmployeeId => null;
    public IReadOnlyCollection<string> Roles => [];
    public bool IsAuthenticated => false;
    public bool IsSystem => true;
    public string? IpAddress => null;
    public bool HasPermission(string permission) => false;
}
