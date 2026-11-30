using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Administration;
using PeopleCore.Application.Features.Notifications;
using PeopleCore.Application.Features.Organizations;
using PeopleCore.Application.Features.Users;

namespace PeopleCore.API.Controllers;

[Route("api/v{version:apiVersion}/organizations")]
public sealed class OrganizationsController(IOrganizationService organizations) : ApiControllerBase
{
    [HttpPost]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    [ProducesResponseType<OrganizationDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<OrganizationDto>> Create(CreateOrganizationRequest request, CancellationToken ct)
    {
        var org = await organizations.CreateAsync(request, ct);
        return Created($"{Request.Path}/{org.Id}", org);
    }

    /// <summary>Super Admins see every organization; other users only their own.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<OrganizationDto>>> List([FromQuery] OrganizationQuery query, CancellationToken ct) =>
        Ok(await organizations.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrganizationDto>> Get(Guid id, CancellationToken ct) => Ok(await organizations.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<OrganizationDto>> Update(Guid id, UpdateOrganizationRequest request, CancellationToken ct) =>
        Ok(await organizations.UpdateAsync(id, request, ct));

    [HttpPut("{id:guid}/settings")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<OrganizationDto>> UpdateSettings(Guid id, OrganizationSettingsDto settings, CancellationToken ct) =>
        Ok(await organizations.UpdateSettingsAsync(id, settings, ct));

    [HttpPost("{id:guid}/activate")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<ActionResult<OrganizationDto>> Activate(Guid id, CancellationToken ct) => Ok(await organizations.SetActiveAsync(id, true, ct));

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<ActionResult<OrganizationDto>> Deactivate(Guid id, CancellationToken ct) => Ok(await organizations.SetActiveAsync(id, false, ct));

    /// <summary>Assigns (or invites) an HR administrator for the organization.</summary>
    [HttpPost("{id:guid}/administrators")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<ActionResult<object>> AssignAdministrator(Guid id, AssignOrganizationAdminRequest request, CancellationToken ct) =>
        Ok(new { userId = await organizations.AssignAdministratorAsync(id, request, ct) });
}

[Route("api/v{version:apiVersion}/users")]
[Authorize(Policy = Policies.HrOrAbove)]
public sealed class UsersController(IUserService users) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<UserDto>>> List([FromQuery] UserQuery query, CancellationToken ct) => Ok(await users.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UserDto>> Get(Guid id, CancellationToken ct) => Ok(await users.GetAsync(id, ct));

    [HttpPut("{id:guid}/roles")]
    public async Task<ActionResult<UserDto>> AssignRoles(Guid id, AssignRolesRequest request, CancellationToken ct) =>
        Ok(await users.AssignRolesAsync(id, request, ct));

    /// <summary>Grant or revoke a fine-grained permission (e.g. salary.view for a manager).</summary>
    [HttpPut("{id:guid}/permissions")]
    public async Task<ActionResult<UserDto>> SetPermission(Guid id, SetPermissionRequest request, CancellationToken ct) =>
        Ok(await users.SetPermissionAsync(id, request, ct));

    [HttpPost("{id:guid}/activate")]
    public async Task<ActionResult<UserDto>> Activate(Guid id, CancellationToken ct) => Ok(await users.SetActiveAsync(id, true, ct));

    [HttpPost("{id:guid}/deactivate")]
    public async Task<ActionResult<UserDto>> Deactivate(Guid id, CancellationToken ct) => Ok(await users.SetActiveAsync(id, false, ct));
}

[Route("api/v{version:apiVersion}/notifications")]
public sealed class NotificationsController(INotificationQueryService notifications) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<NotificationDto>>> List([FromQuery] NotificationQuery query, CancellationToken ct) =>
        Ok(await notifications.ListMineAsync(query, ct));

    [HttpGet("unread-count")]
    public async Task<ActionResult<object>> UnreadCount(CancellationToken ct) => Ok(new { count = await notifications.CountUnreadAsync(ct) });

    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<ActionResult<object>> MarkAllRead(CancellationToken ct) => Ok(new { updated = await notifications.MarkAllReadAsync(ct) });
}

[Route("api/v{version:apiVersion}/audit-logs")]
[Authorize(Policy = Policies.HrOrAbove)]
public sealed class AuditLogsController(IAuditLogQueryService auditLogs) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> List([FromQuery] AuditLogQuery query, CancellationToken ct) =>
        Ok(await auditLogs.ListAsync(query, ct));
}

[Route("api/v{version:apiVersion}/system/settings")]
[Authorize(Policy = Policies.SuperAdminOnly)]
public sealed class SystemSettingsController(ISystemSettingsService settings) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SystemSettingDto>>> List(CancellationToken ct) => Ok(await settings.ListAsync(ct));

    [HttpPut("{key}")]
    public async Task<ActionResult<SystemSettingDto>> Upsert(string key, UpsertSystemSettingRequest request, CancellationToken ct) =>
        Ok(await settings.UpsertAsync(key, request, ct));
}
