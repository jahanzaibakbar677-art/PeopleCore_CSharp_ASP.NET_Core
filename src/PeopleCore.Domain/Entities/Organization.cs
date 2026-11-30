using PeopleCore.Domain.Common;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Domain.Entities;

/// <summary>A tenant. Every HR record belongs to exactly one organization.</summary>
public class Organization : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Short unique code, e.g. "NWD". Used in employee numbers and URLs.</summary>
    public string Code { get; set; } = string.Empty;
    public string? Industry { get; set; }
    public string? ContactEmail { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; } = true;
    public OrganizationSettings Settings { get; set; } = new();

    public void Activate() => IsActive = true;

    public void Deactivate()
    {
        if (!IsActive) throw new DomainException("already_inactive", "Organization is already inactive.");
        IsActive = false;
    }
}
