using PeopleCore.Application.Features.Auth;
using PeopleCore.Application.Features.Users;

namespace PeopleCore.Application.Common.Interfaces;

/// <summary>User-account operations backed by ASP.NET Core Identity (implemented in Infrastructure).</summary>
public interface IIdentityService
{
    /// <summary>Creates a user without a password and emails a password-setup link (onboarding invitation).</summary>
    Task<Guid> CreateInvitedUserAsync(string email, string fullName, Guid? organizationId, Guid? employeeId,
        IEnumerable<string> roles, CancellationToken ct = default);

    Task<UserDto?> GetUserAsync(Guid userId, CancellationToken ct = default);
    Task<UserDto?> FindByEmailAsync(string email, CancellationToken ct = default);
    Task<PagedResult<UserDto>> ListUsersAsync(Guid? organizationId, string? search, string? role, int page, int pageSize, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetActiveUserIdsInRoleAsync(Guid organizationId, string role, CancellationToken ct = default);
    Task<string?> GetEmailAsync(Guid userId, CancellationToken ct = default);

    Task SetRolesAsync(Guid userId, IEnumerable<string> roles, CancellationToken ct = default);
    Task AddToRoleAsync(Guid userId, string role, CancellationToken ct = default);
    Task SetPermissionAsync(Guid userId, string permission, bool granted, CancellationToken ct = default);
    /// <summary>Activates/deactivates an account. Deactivation also revokes all refresh tokens.</summary>
    Task SetActiveAsync(Guid userId, bool active, CancellationToken ct = default);
    Task LinkEmployeeAsync(Guid userId, Guid employeeId, CancellationToken ct = default);
}

/// <summary>Login, token refresh and password workflows (implemented in Infrastructure).</summary>
public interface IAuthService
{
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken ct = default);
    Task LogoutAsync(string refreshToken, CancellationToken ct = default);
    Task<CurrentUserDto> GetCurrentUserAsync(CancellationToken ct = default);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);
}
