using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Notifications;

public sealed record NotificationDto(Guid Id, NotificationType Type, string Title, string Message, string? RelatedEntityType,
    Guid? RelatedEntityId, bool IsRead, DateTime CreatedAtUtc);

public sealed class NotificationQuery : PageQuery
{
    public bool? UnreadOnly { get; set; }
}

/// <summary>Writes notifications into the current unit of work. The <c>NotificationDispatchService</c>
/// background worker later emails those flagged <see cref="Notification.SendEmail"/>.</summary>
public sealed class NotificationWriter(IApplicationDbContext db, IIdentityService identity) : INotificationService
{
    public Task NotifyUserAsync(Guid userId, Guid? organizationId, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = true, CancellationToken ct = default)
    {
        db.Notifications.Add(new Notification
        {
            RecipientUserId = userId, OrganizationId = organizationId, Type = type, Title = title, Message = message,
            RelatedEntityType = entityType, RelatedEntityId = entityId, SendEmail = sendEmail
        });
        return Task.CompletedTask;
    }

    public async Task NotifyEmployeeAsync(Guid employeeId, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = true, CancellationToken ct = default)
    {
        var target = await db.Employees.AsNoTracking().Where(e => e.Id == employeeId)
            .Select(e => new { e.UserId, e.OrganizationId }).FirstOrDefaultAsync(ct);
        if (target?.UserId is null) return;
        await NotifyUserAsync(target.UserId.Value, target.OrganizationId, type, title, message, entityType, entityId, sendEmail, ct);
    }

    public async Task NotifyRoleAsync(Guid organizationId, string role, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = false, CancellationToken ct = default)
    {
        foreach (var userId in await identity.GetActiveUserIdsInRoleAsync(organizationId, role, ct))
            await NotifyUserAsync(userId, organizationId, type, title, message, entityType, entityId, sendEmail, ct);
    }
}

public interface INotificationQueryService
{
    Task<PagedResult<NotificationDto>> ListMineAsync(NotificationQuery query, CancellationToken ct);
    Task<int> CountUnreadAsync(CancellationToken ct);
    Task MarkReadAsync(Guid id, CancellationToken ct);
    Task<int> MarkAllReadAsync(CancellationToken ct);
}

public sealed class NotificationQueryService(IApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock) : INotificationQueryService
{
    public async Task<PagedResult<NotificationDto>> ListMineAsync(NotificationQuery query, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var q = db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == me);
        if (query.UnreadOnly == true) q = q.Where(n => !n.IsRead);
        return await q.OrderByDescending(n => n.CreatedAtUtc)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Title, n.Message, n.RelatedEntityType, n.RelatedEntityId, n.IsRead, n.CreatedAtUtc))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public Task<int> CountUnreadAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        return db.Notifications.CountAsync(n => n.RecipientUserId == me && !n.IsRead, ct);
    }

    public async Task MarkReadAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.RecipientUserId == me, ct)
                ?? throw new NotFoundException(nameof(Notification), id);
        if (n.IsRead) return;
        n.IsRead = true;
        n.ReadAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> MarkAllReadAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var unread = await db.Notifications.Where(n => n.RecipientUserId == me && !n.IsRead).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var n in unread)
        {
            n.IsRead = true;
            n.ReadAtUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return unread.Count;
    }
}
