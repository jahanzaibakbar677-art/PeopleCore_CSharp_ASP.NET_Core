using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Auth;
using PeopleCore.Domain.Entities;
using PeopleCore.Infrastructure.Persistence;

namespace PeopleCore.Infrastructure.Identity;

/// <summary>
/// Login and token lifecycle.
/// Refresh tokens are opaque random values stored as SHA-256 hashes and <b>rotated</b> on every use.
/// Presenting an already-rotated (revoked) token is treated as theft: the whole token family is revoked.
/// </summary>
public sealed class AuthService(
    UserManager<ApplicationUser> users,
    AppDbContext db,
    IJwtTokenService tokens,
    ICurrentUser currentUser,
    IAuditService audit,
    IEmailSender email,
    IOptions<JwtOptions> jwtOptions,
    IOptions<AppUrlOptions> urls,
    TimeProvider clock,
    ILogger<AuthService> logger) : IAuthService
{
    private const string InvalidCredentials = "Invalid email or password.";
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null)
        {
            logger.LogInformation("Login failed: unknown account");
            throw new UnauthorizedException(InvalidCredentials);
        }
        if (await users.IsLockedOutAsync(user))
            throw new UnauthorizedException("Account temporarily locked after repeated failed attempts. Try again later.");
        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            logger.LogInformation("Login failed for user {UserId}", user.Id);
            throw new UnauthorizedException(InvalidCredentials);
        }
        await EnsureCanSignInAsync(user, ct);

        await users.ResetAccessFailedCountAsync(user);
        user.LastLoginAtUtc = NowUtc;
        await users.UpdateAsync(user);

        var response = await IssueTokensAsync(user, Guid.NewGuid(), ct);
        audit.Record("auth.login", "User", user.Id, null, user.OrganizationId);
        await db.SaveChangesAsync(ct);
        return response;
    }

    public async Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
                     ?? throw new UnauthorizedException("Invalid refresh token.");
        var now = NowUtc;

        if (stored.RevokedAtUtc is not null)
        {
            // Reuse of a rotated token → assume compromise and revoke every token in the family.
            var family = await db.RefreshTokens.Where(t => t.FamilyId == stored.FamilyId && t.RevokedAtUtc == null).ToListAsync(ct);
            foreach (var t in family) t.Revoke(now, "reuse_detected");
            audit.Record("auth.refresh_token_reuse_detected", "User", stored.UserId);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Refresh token reuse detected for user {UserId}; token family revoked", stored.UserId);
            throw new UnauthorizedException("Invalid refresh token.");
        }
        if (stored.ExpiresAtUtc <= now) throw new UnauthorizedException("Refresh token expired.");

        var user = await users.FindByIdAsync(stored.UserId.ToString()) ?? throw new UnauthorizedException("Invalid refresh token.");
        await EnsureCanSignInAsync(user, ct);

        var response = await IssueTokensAsync(user, stored.FamilyId, ct);
        stored.Revoke(now, "rotated", tokens.HashToken(response.RefreshToken));
        await db.SaveChangesAsync(ct);
        return response;
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null) return;
        if (currentUser.UserId is { } me && stored.UserId != me) return; // never revoke someone else's session
        stored.Revoke(NowUtc, "logout");
        audit.Record("auth.logout", "User", stored.UserId);
        await db.SaveChangesAsync(ct);
    }

    public async Task<CurrentUserDto> GetCurrentUserAsync(CancellationToken ct = default)
    {
        var id = currentUser.RequireUserId();
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new UnauthorizedException("User no longer exists.");
        return await BuildUserDtoAsync(user, ct);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        var id = currentUser.RequireUserId();
        var user = await users.FindByIdAsync(id.ToString()) ?? throw new UnauthorizedException();
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "PasswordMismatch"))
                throw new AppValidationException("currentPassword", "Current password is incorrect.");
            IdentityService.Throw(result);
        }
        audit.Record("auth.password_changed", "User", id, null, user.OrganizationId);
        await IdentityService.RevokeAllRefreshTokensAsync(db, id, NowUtc, "password_changed", ct);
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        // Always behaves the same (no account enumeration).
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null || !user.IsActive) return;
        var token = await users.GeneratePasswordResetTokenAsync(user);
        await email.SendAsync(user.Email!, "PeopleCore password reset",
            $"A password reset was requested for your account. Use this link within 24 hours:\n" +
            $"{IdentityService.BuildResetLink(urls.Value.PasswordResetUrl, user.Email!, token)}\n\nIf you did not request this, ignore this email.", ct);
        audit.Record("auth.password_reset_requested", "User", user.Id, null, user.OrganizationId);
        await db.SaveChangesAsync(ct);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var user = await users.FindByEmailAsync(request.Email) ?? throw new AppValidationException("token", "Invalid or expired reset token.");
        var result = await users.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "InvalidToken")) throw new AppValidationException("token", "Invalid or expired reset token.");
            IdentityService.Throw(result);
        }
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true; // completing the invitation proves control of the mailbox
            await users.UpdateAsync(user);
        }
        await users.ResetAccessFailedCountAsync(user);
        audit.Record("auth.password_reset", "User", user.Id, null, user.OrganizationId);
        await IdentityService.RevokeAllRefreshTokensAsync(db, user.Id, NowUtc, "password_reset", ct);
    }

    private async Task EnsureCanSignInAsync(ApplicationUser user, CancellationToken ct)
    {
        if (!user.IsActive) throw new UnauthorizedException("This account is deactivated.");
        if (user.OrganizationId is { } orgId)
        {
            var orgActive = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.IsActive).FirstOrDefaultAsync(ct);
            if (!orgActive) throw new UnauthorizedException("This organization is deactivated.");
        }
    }

    private async Task<AuthResponse> IssueTokensAsync(ApplicationUser user, Guid familyId, CancellationToken ct)
    {
        var roles = await users.GetRolesAsync(user);
        var permissions = (await users.GetClaimsAsync(user)).Where(c => c.Type == Permissions.ClaimType).Select(c => c.Value).ToList();
        var (access, accessExpires) = tokens.CreateAccessToken(user, roles, permissions);

        var refresh = tokens.GenerateRefreshToken();
        var refreshExpires = NowUtc.AddDays(jwtOptions.Value.RefreshTokenDays);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = tokens.HashToken(refresh), FamilyId = familyId, ExpiresAtUtc = refreshExpires,
            CreatedByIp = currentUser.IpAddress
        });

        return new AuthResponse(access, accessExpires, refresh, refreshExpires, "Bearer", await BuildUserDtoAsync(user, ct, roles, permissions));
    }

    private async Task<CurrentUserDto> BuildUserDtoAsync(ApplicationUser user, CancellationToken ct,
        IList<string>? roles = null, IReadOnlyList<string>? permissions = null)
    {
        roles ??= await users.GetRolesAsync(user);
        permissions ??= (await users.GetClaimsAsync(user)).Where(c => c.Type == Permissions.ClaimType).Select(c => c.Value).ToList();
        string? orgName = null;
        if (user.OrganizationId is { } orgId)
            orgName = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.Name).FirstOrDefaultAsync(ct);
        return new CurrentUserDto(user.Id, user.Email ?? string.Empty, user.FullName, user.OrganizationId, orgName, user.EmployeeId,
            roles.OrderBy(r => r).ToList(), permissions.ToList());
    }
}
