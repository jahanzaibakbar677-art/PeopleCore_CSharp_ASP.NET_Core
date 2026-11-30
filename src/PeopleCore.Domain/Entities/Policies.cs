using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Entities;

/// <summary>
/// A versioned company policy. Editing a published policy publishes a new version, which makes
/// earlier acknowledgments stale (employees must acknowledge the current version).
/// </summary>
public class CompanyPolicy : TenantEntity
{
    public string Title { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string Content { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public PolicyStatus Status { get; set; } = PolicyStatus.Draft;
    public bool RequiresAcknowledgment { get; set; } = true;
    public DateTime? PublishedAtUtc { get; set; }
    public DateOnly? AcknowledgmentDueDate { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }
    public ICollection<PolicyAcknowledgment> Acknowledgments { get; set; } = new List<PolicyAcknowledgment>();

    public void UpdateContent(string title, string content, string? category, bool requiresAck)
    {
        if (Status == PolicyStatus.Archived)
            throw new DomainException("policy_archived", "Archived policies cannot be edited.");
        Title = title;
        Content = content;
        Category = category;
        RequiresAcknowledgment = requiresAck;
        if (Status == PolicyStatus.Published) Version++;
    }

    public void Publish(DateTime nowUtc, DateOnly? acknowledgmentDueDate)
    {
        if (Status == PolicyStatus.Archived)
            throw new InvalidStatusTransitionException(nameof(CompanyPolicy), Status.ToString(), nameof(PolicyStatus.Published));
        Status = PolicyStatus.Published;
        PublishedAtUtc = nowUtc;
        AcknowledgmentDueDate = RequiresAcknowledgment ? acknowledgmentDueDate : null;
    }

    public void Archive(DateTime nowUtc)
    {
        if (Status != PolicyStatus.Published)
            throw new InvalidStatusTransitionException(nameof(CompanyPolicy), Status.ToString(), nameof(PolicyStatus.Archived));
        Status = PolicyStatus.Archived;
        ArchivedAtUtc = nowUtc;
    }

    public PolicyAcknowledgment Acknowledge(Employee employee, DateTime nowUtc, bool alreadyAcknowledgedCurrentVersion)
    {
        if (Status != PolicyStatus.Published)
            throw new DomainException("policy_not_published", "Only published policies can be acknowledged.");
        if (!RequiresAcknowledgment)
            throw new DomainException("ack_not_required", "This policy does not require acknowledgment.");
        if (alreadyAcknowledgedCurrentVersion)
            throw new DomainException("already_acknowledged", "You have already acknowledged the current version of this policy.");
        if (employee.OrganizationId != OrganizationId)
            throw new DomainException("cross_tenant", "Policy belongs to another organization.");
        return new PolicyAcknowledgment
        {
            OrganizationId = OrganizationId,
            PolicyId = Id,
            EmployeeId = employee.Id,
            PolicyVersion = Version,
            AcknowledgedAtUtc = nowUtc
        };
    }
}

public class PolicyAcknowledgment : TenantEntity
{
    public Guid PolicyId { get; set; }
    public CompanyPolicy? Policy { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int PolicyVersion { get; set; }
    public DateTime AcknowledgedAtUtc { get; set; }
}
