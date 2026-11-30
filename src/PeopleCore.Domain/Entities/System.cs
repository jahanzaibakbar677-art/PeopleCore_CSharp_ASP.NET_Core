using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Domain.Entities;

/// <summary>In-app notification. Scoped to a recipient user, optionally emailed by a background worker.</summary>
public class Notification : BaseEntity
{
    public Guid? OrganizationId { get; set; }
    public Guid RecipientUserId { get; set; }
    public NotificationType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? RelatedEntityType { get; set; }
    public Guid? RelatedEntityId { get; set; }
    public bool IsRead { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public bool SendEmail { get; set; }
    public DateTime? EmailSentAtUtc { get; set; }
    public int EmailAttempts { get; set; }
}

/// <summary>Append-only audit trail. Metadata must never contain secrets or salary figures.</summary>
public class AuditLog
{
    public long Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string? ActorEmail { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? MetadataJson { get; set; }
    public string? IpAddress { get; set; }
    public DateTime TimestampUtc { get; set; }
}

/// <summary>Refresh token. Only a SHA-256 hash of the token is stored.</summary>
public class RefreshToken : BaseEntity
{
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    /// <summary>All tokens produced by rotating one login share a family id; reuse of a revoked token revokes the family.</summary>
    public Guid FamilyId { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public string? CreatedByIp { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? RevokedReason { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && ExpiresAtUtc > nowUtc;

    public void Revoke(DateTime nowUtc, string reason, string? replacedBy = null)
    {
        RevokedAtUtc ??= nowUtc;
        RevokedReason ??= reason;
        ReplacedByTokenHash ??= replacedBy;
    }
}

/// <summary>System-wide key/value setting managed by the Super Administrator.</summary>
public class SystemSetting : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Description { get; set; }
}
