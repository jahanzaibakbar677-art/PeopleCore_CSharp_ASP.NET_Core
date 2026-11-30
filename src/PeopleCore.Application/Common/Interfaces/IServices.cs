using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Common.Interfaces;

/// <summary>Writes audit entries into the current unit of work (persisted by the caller's SaveChanges,
/// so the audit entry commits atomically with the change it describes).</summary>
public interface IAuditService
{
    /// <param name="metadata">Non-sensitive context only. Never pass passwords, tokens or salary amounts.</param>
    void Record(string action, string entityType, object? entityId, object? metadata = null, Guid? organizationId = null);
}

/// <summary>Creates in-app notifications (persisted with the caller's SaveChanges). Emails are sent by a background worker.</summary>
public interface INotificationService
{
    Task NotifyUserAsync(Guid userId, Guid? organizationId, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = true, CancellationToken ct = default);

    /// <summary>Notifies the user account linked to an employee (silently skipped when the employee has no account).</summary>
    Task NotifyEmployeeAsync(Guid employeeId, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = true, CancellationToken ct = default);

    /// <summary>Notifies every active user holding <paramref name="role"/> in the organization.</summary>
    Task NotifyRoleAsync(Guid organizationId, string role, NotificationType type, string title, string message,
        string? entityType = null, Guid? entityId = null, bool sendEmail = false, CancellationToken ct = default);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

/// <summary>Distributed cache for non-sensitive reference data (Redis in production, in-memory in tests).</summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken ct = default);
    Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct = default);
    Task RemoveAsync(string key, CancellationToken ct = default);
    Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan ttl, CancellationToken ct = default);
}

public static class CacheKeys
{
    public static string Departments(Guid orgId) => $"peoplecore:org:{orgId}:departments";
    public static string JobPositions(Guid orgId) => $"peoplecore:org:{orgId}:job-positions";
    public static string LeaveTypes(Guid orgId) => $"peoplecore:org:{orgId}:leave-types";
    public static string Organization(Guid orgId) => $"peoplecore:org:{orgId}:public";
}
