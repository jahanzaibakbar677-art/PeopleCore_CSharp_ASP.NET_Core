using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PeopleCore.API.Extensions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Features.Auth;
using PeopleCore.Application.Features.Employees;

namespace PeopleCore.API.Controllers;

/// <summary>Common base: versioned route prefix, JSON, authenticated by default.</summary>
[ApiController]
[ApiVersion("1.0")]
[Authorize]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public abstract class ApiControllerBase : ControllerBase { }
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController(IAuthService auth, IEmployeeService employees) : ApiControllerBase
{
    /// <summary>Authenticate with email and password. Returns a short-lived JWT access token and a rotating refresh token.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(ApiServiceExtensions.AuthRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest request, CancellationToken ct) =>
        Ok(await auth.LoginAsync(request, ct));

    /// <summary>Exchange a refresh token for a new token pair. The presented refresh token is revoked (rotation).</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(ApiServiceExtensions.AuthRateLimitPolicy)]
    public async Task<ActionResult<AuthResponse>> Refresh(RefreshRequest request, CancellationToken ct) =>
        Ok(await auth.RefreshAsync(request.RefreshToken, ct));

    /// <summary>Revoke a refresh token (logout).</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        await auth.LogoutAsync(request.RefreshToken, ct);
        return NoContent();
    }

    /// <summary>The authenticated user's identity, organization, roles and permissions.</summary>
    [HttpGet("me")]
    public async Task<ActionResult<CurrentUserDto>> Me(CancellationToken ct) => Ok(await auth.GetCurrentUserAsync(ct));

    /// <summary>The authenticated user's own employee profile.</summary>
    [HttpGet("me/profile")]
    public async Task<ActionResult<EmployeeDto>> MyProfile(CancellationToken ct) => Ok(await employees.GetMeAsync(ct));

    /// <summary>Update the permitted personal fields of the caller's own profile (phone, address, emergency contact).</summary>
    [HttpPut("me/profile")]
    public async Task<ActionResult<EmployeeDto>> UpdateMyProfile(UpdateMyProfileRequest request, CancellationToken ct) =>
        Ok(await employees.UpdateMyProfileAsync(request, ct));

    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(request, ct);
        return NoContent();
    }

    /// <summary>Always returns 202 (no account enumeration). Sends a reset link if the account exists.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting(ApiServiceExtensions.AuthRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        await auth.ForgotPasswordAsync(request, ct);
        return Accepted();
    }

    /// <summary>Completes a password reset or an onboarding invitation (sets the first password).</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting(ApiServiceExtensions.AuthRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        await auth.ResetPasswordAsync(request, ct);
        return NoContent();
    }
}
