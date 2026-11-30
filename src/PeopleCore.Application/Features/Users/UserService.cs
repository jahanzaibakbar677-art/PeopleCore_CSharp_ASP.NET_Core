using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;

namespace PeopleCore.Application.Features.Users;

public sealed record UserDto(
    Guid Id,
    string Email,
    string FullName,
    Guid? OrganizationId,
    Guid? EmployeeId,
    bool IsActive,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    DateTime? LastLoginAtUtc);

public sealed record AssignRolesRequest(IReadOnlyList<string> Roles);

public sealed record SetPermissionRequest(string Permission, bool Granted);

public sealed class UserQuery : PageQuery
{
    public string? Search { get; set; }
    public string? Role { get; set; }
}

public sealed class AssignRolesRequestValidator : AbstractValidator<AssignRolesRequest>
{
    public AssignRolesRequestValidator()
    {
        RuleFor(x => x.Roles).NotEmpty();
        RuleForEach(x => x.Roles).Must(r => Roles.All.Contains(r)).WithMessage("Unknown role '{PropertyValue}'.");
    }
}

public sealed class SetPermissionRequestValidator : AbstractValidator<SetPermissionRequest>
{
    public SetPermissionRequestValidator() =>
        RuleFor(x => x.Permission).Must(p => Permissions.All.Contains(p)).WithMessage("Unknown permission.");
}

public interface IUserService
{
    Task<PagedResult<UserDto>> ListAsync(UserQuery query, CancellationToken ct);
    Task<UserDto> GetAsync(Guid userId, CancellationToken ct);
    Task<UserDto> AssignRolesAsync(Guid userId, AssignRolesRequest request, CancellationToken ct);
    Task<UserDto> SetPermissionAsync(Guid userId, SetPermissionRequest request, CancellationToken ct);
    Task<UserDto> SetActiveAsync(Guid userId, bool active, CancellationToken ct);
}

/// <summary>Account administration with tenant-aware rules:
/// HR admins manage accounts in their own organization and may only grant Manager/Employee;
/// only Super Admins can grant HRAdmin/SuperAdmin or touch other organizations.</summary>
public sealed class UserService(IIdentityService identity, ICurrentUser currentUser, IAuditService audit, IApplicationDbContext db)
    : IUserService
{
    public Task<PagedResult<UserDto>> ListAsync(UserQuery query, CancellationToken ct)
    {
        var org = currentUser.IsSuperAdmin() ? currentUser.OrganizationId : currentUser.RequireOrganizationId();
        return identity.ListUsersAsync(org, query.Search, query.Role, query.Page, query.PageSize, ct);
    }

    public async Task<UserDto> GetAsync(Guid userId, CancellationToken ct) => await LoadManageableAsync(userId, ct);

    public async Task<UserDto> AssignRolesAsync(Guid userId, AssignRolesRequest request, CancellationToken ct)
    {
        var target = await LoadManageableAsync(userId, ct);
        var roles = request.Roles.Distinct().ToList();
        if (!currentUser.IsSuperAdmin())
        {
            if (roles.Any(r => !Roles.AssignableByHr.Contains(r)) || target.Roles.Any(r => !Roles.AssignableByHr.Contains(r)))
                throw new ForbiddenAccessException("HR administrators can only assign the Manager and Employee roles.");
        }
        if (roles.Contains(Roles.SuperAdmin) && target.OrganizationId is not null)
            throw new AppValidationException("roles", "Super Administrator accounts cannot belong to an organization.");
        if (target.Id == currentUser.UserId)
            throw new ForbiddenAccessException("You cannot change your own roles.");

        await identity.SetRolesAsync(userId, roles, ct);
        audit.Record("user.roles_assigned", "User", userId, new { roles }, target.OrganizationId);
        await db.SaveChangesAsync(ct);
        return (await identity.GetUserAsync(userId, ct))!;
    }

    public async Task<UserDto> SetPermissionAsync(Guid userId, SetPermissionRequest request, CancellationToken ct)
    {
        var target = await LoadManageableAsync(userId, ct);
        await identity.SetPermissionAsync(userId, request.Permission, request.Granted, ct);
        audit.Record(request.Granted ? "user.permission_granted" : "user.permission_revoked", "User", userId,
            new { request.Permission }, target.OrganizationId);
        await db.SaveChangesAsync(ct);
        return (await identity.GetUserAsync(userId, ct))!;
    }

    public async Task<UserDto> SetActiveAsync(Guid userId, bool active, CancellationToken ct)
    {
        var target = await LoadManageableAsync(userId, ct);
        if (target.Id == currentUser.UserId) throw new ForbiddenAccessException("You cannot change the status of your own account.");
        if (!currentUser.IsSuperAdmin() && target.Roles.Any(r => r is Roles.SuperAdmin or Roles.HrAdmin))
            throw new ForbiddenAccessException("Only a Super Administrator can suspend or activate administrator accounts.");

        await identity.SetActiveAsync(userId, active, ct);
        audit.Record(active ? "user.activated" : "user.deactivated", "User", userId, null, target.OrganizationId);
        await db.SaveChangesAsync(ct);
        return (await identity.GetUserAsync(userId, ct))!;
    }

    private async Task<UserDto> LoadManageableAsync(Guid userId, CancellationToken ct)
    {
        var target = await identity.GetUserAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        if (currentUser.IsSuperAdmin()) return target;
        var org = currentUser.RequireOrganizationId();
        if (target.OrganizationId != org) throw new NotFoundException("User", userId);
        // HR may only manage users who are linked to an employee of their organization.
        if (target.EmployeeId is { } empId && !await db.Employees.AnyAsync(e => e.Id == empId, ct))
            throw new NotFoundException("User", userId);
        return target;
    }
}
