namespace PeopleCore.Domain.Common;

/// <summary>Base type for every persisted entity. GUID keys are generated client-side so
/// aggregates can be wired together before SaveChanges.</summary>
public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>UTC creation timestamp (set by the persistence layer).</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>UTC last-update timestamp (set by the persistence layer).</summary>
    public DateTime? UpdatedAtUtc { get; set; }
}

/// <summary>Marks an entity that belongs to exactly one organization (tenant).
/// The persistence layer applies a global query filter and write guard to every implementer.</summary>
public interface ITenantEntity
{
    Guid OrganizationId { get; set; }
}

/// <summary>Convenience base class for tenant-owned entities.</summary>
public abstract class TenantEntity : BaseEntity, ITenantEntity
{
    public Guid OrganizationId { get; set; }
}
