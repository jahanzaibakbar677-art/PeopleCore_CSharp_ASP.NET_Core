using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Users;
using PeopleCore.Infrastructure.Persistence;

namespace PeopleCore.Infrastructure.Identity;

public sealed class AppUrlOptions
{
    public const string Section = "App";
    /// <summary>Front-end page that accepts ?email=&amp;token= and calls POST /api/v1/auth/reset-password.</summary>
    public string PasswordResetUrl { get; set; } = "http://localhost:3000/reset-password";
}

public sealed class IdentityService(
    UserManager<ApplicationUser> users,
    AppDbContext db,
    IEmailSender email,
    IOptions<AppUrlOptions> urls,
    TimeProvider clock) : IIdentityService
{
    public async Task<Guid> CreateInvitedUserAsync(string emailAddress, string fullName, Guid? organizationId, Guid? employeeId,
        IEnumerable<string> roles, CancellationToken ct = default)
    {
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = emailAddress,
            Email = emailAddress,
            FullName = fullName,
            OrganizationId = organizationId,
            EmployeeId = employeeId,
            IsActive = true,
            LockoutEnabled = true
        };
        // No password: the account is activated when the invitee sets one through the emailed link.
        Throw(await users.CreateAsync(user));
        Throw(await users.AddToRolesAsync(user, roles));

        var token = await users.GeneratePasswordResetTokenAsync(user);
        await email.SendAsync(emailAddress, "Welcome to PeopleCore — set your password",
            $"Hello {fullName},\n\nAn account has been created for you. Set your password here:\n" +
            $"{BuildResetLink(urls.Value.PasswordResetUrl, emailAddress, token)}\n\nThis link expires in 24 hours.", ct);
        return user.Id;
    }

    public async Task<UserDto?> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        return user is null ? null : (await MapAsync([user], ct)).Single();
    }

    public async Task<UserDto?> FindByEmailAsync(string emailAddress, CancellationToken ct = default)
    {
        var normalized = users.NormalizeEmail(emailAddress);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        return user is null ? null : (await MapAsync([user], ct)).Single();
    }

    public async Task<PagedResult<UserDto>> ListUsersAsync(Guid? organizationId, string? search, string? role, int page, int pageSize, CancellationToken ct = default)
    {
        var q = db.Users.AsNoTracking();
        if (organizationId.HasValue) q = q.Where(u => u.OrganizationId == organizationId);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(u => u.Email!.Contains(search) || u.FullName.Contains(search));
        if (!string.IsNullOrWhiteSpace(role))
        {
            var roleId = await db.Roles.Where(r => r.Name == role).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            q = q.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == roleId));
        }
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(u => u.FullName).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<UserDto>(await MapAsync(items, ct), page, pageSize, total);
    }

    public async Task<IReadOnlyList<Guid>> GetActiveUserIdsInRoleAsync(Guid organizationId, string role, CancellationToken ct = default) =>
        await (from u in db.Users
               join ur in db.UserRoles on u.Id equals ur.UserId
               join r in db.Roles on ur.RoleId equals r.Id
               where r.Name == role && u.OrganizationId == organizationId && u.IsActive
               select u.Id).Distinct().ToListAsync(ct);

    public Task<string?> GetEmailAsync(Guid userId, CancellationToken ct = default) =>
        db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync(ct);

    public async Task SetRolesAsync(Guid userId, IEnumerable<string> roles, CancellationToken ct = default)
    {
        var user = await LoadAsync(userId);
        var desired = roles.ToHashSet(StringComparer.Ordinal);
        var current = await users.GetRolesAsync(user);
        Throw(await users.RemoveFromRolesAsync(user, current.Where(r => !desired.Contains(r))));
        Throw(await users.AddToRolesAsync(user, desired.Where(r => !current.Contains(r))));
        await users.UpdateSecurityStampAsync(user);
    }

    public async Task AddToRoleAsync(Guid userId, string role, CancellationToken ct = default)
    {
        var user = await LoadAsync(userId);
        if (!await users.IsInRoleAsync(user, role)) Throw(await users.AddToRoleAsync(user, role));
    }

    public async Task SetPermissionAsync(Guid userId, string permission, bool granted, CancellationToken ct = default)
    {
        var user = await LoadAsync(userId);
        var claims = await users.GetClaimsAsync(user);
        var existing = claims.FirstOrDefault(c => c.Type == Permissions.ClaimType && c.Value == permission);
        if (granted && existing is null) Throw(await users.AddClaimAsync(user, new Claim(Permissions.ClaimType, permission)));
        if (!granted && existing is not null) Throw(await users.RemoveClaimAsync(user, existing));
        await users.UpdateSecurityStampAsync(user); // forces re-login so the new permission set takes effect immediately
    }

    public async Task SetActiveAsync(Guid userId, bool active, CancellationToken ct = default)
    {
        var user = await LoadAsync(userId);
        if (user.IsActive == active) return;
        user.IsActive = active;
        Throw(await users.UpdateAsync(user));
        if (!active)
        {
            await users.UpdateSecurityStampAsync(user);
            await RevokeAllRefreshTokensAsync(db, userId, clock.GetUtcNow().UtcDateTime, "account_deactivated", ct);
        }
    }

    public async Task LinkEmployeeAsync(Guid userId, Guid employeeId, CancellationToken ct = default)
    {
        var user = await LoadAsync(userId);
        user.EmployeeId = employeeId;
        Throw(await users.UpdateAsync(user));
    }

    internal static async Task RevokeAllRefreshTokensAsync(AppDbContext db, Guid userId, DateTime now, string reason, CancellationToken ct)
    {
        var tokens = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var t in tokens) t.Revoke(now, reason);
        await db.SaveChangesAsync(ct);
    }

    internal static string BuildResetLink(string baseUrl, string emailAddress, string token) =>
        $"{baseUrl}?email={Uri.EscapeDataString(emailAddress)}&token={Uri.EscapeDataString(token)}";

    private async Task<ApplicationUser> LoadAsync(Guid userId) =>
        await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException("User", userId);

    private async Task<IReadOnlyList<UserDto>> MapAsync(IReadOnlyList<ApplicationUser> list, CancellationToken ct)
    {
        var ids = list.Select(u => u.Id).ToList();
        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ids.Contains(ur.UserId)
                           select new { ur.UserId, r.Name }).ToListAsync(ct);
        var perms = await db.UserClaims.Where(c => ids.Contains(c.UserId) && c.ClaimType == Permissions.ClaimType)
            .Select(c => new { c.UserId, c.ClaimValue }).ToListAsync(ct);
        return list.Select(u => new UserDto(u.Id, u.Email ?? string.Empty, u.FullName, u.OrganizationId, u.EmployeeId, u.IsActive,
            roles.Where(r => r.UserId == u.Id).Select(r => r.Name!).OrderBy(r => r).ToList(),
            perms.Where(p => p.UserId == u.Id).Select(p => p.ClaimValue!).ToList(),
            u.LastLoginAtUtc)).ToList();
    }

    internal static void Throw(IdentityResult result)
    {
        if (result.Succeeded) return;
        if (result.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail"))
            throw new ConflictException("A user with this email already exists.");
        throw new AppValidationException(result.Errors.GroupBy(e => e.Code)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()));
    }
}
