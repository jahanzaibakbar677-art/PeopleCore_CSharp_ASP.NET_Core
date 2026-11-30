using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Policies;

public sealed record PolicyDto(Guid Id, string Title, string Code, string? Category, string Content, int Version, PolicyStatus Status,
    bool RequiresAcknowledgment, DateTime? PublishedAtUtc, DateOnly? AcknowledgmentDueDate, bool? AcknowledgedByMe);

public sealed record CreatePolicyRequest(string Title, string Code, string? Category, string Content, bool RequiresAcknowledgment = true);

public sealed record UpdatePolicyRequest(string Title, string? Category, string Content, bool RequiresAcknowledgment = true);

public sealed record PublishPolicyRequest(DateOnly? AcknowledgmentDueDate);

public sealed record PolicyAcknowledgmentStatusDto(Guid EmployeeId, string EmployeeName, string? DepartmentName, bool Acknowledged,
    DateTime? AcknowledgedAtUtc);

public sealed record PolicyAcknowledgmentSummaryDto(Guid PolicyId, int Version, int TotalEmployees, int Acknowledged, int Pending,
    IReadOnlyList<PolicyAcknowledgmentStatusDto> Employees);

public sealed class PolicyQuery : PageQuery
{
    public PolicyStatus? Status { get; set; }
    public string? Category { get; set; }
    public string? Search { get; set; }
}

public sealed class CreatePolicyRequestValidator : AbstractValidator<CreatePolicyRequest>
{
    public CreatePolicyRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(30).Matches("^[A-Z0-9_-]+$");
        RuleFor(x => x.Category).MaximumLength(100);
        RuleFor(x => x.Content).NotEmpty().MaximumLength(50_000);
    }
}

public sealed class UpdatePolicyRequestValidator : AbstractValidator<UpdatePolicyRequest>
{
    public UpdatePolicyRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Category).MaximumLength(100);
        RuleFor(x => x.Content).NotEmpty().MaximumLength(50_000);
    }
}

public interface IPolicyService
{
    Task<PolicyDto> CreateAsync(CreatePolicyRequest request, CancellationToken ct);
    Task<PolicyDto> UpdateAsync(Guid id, UpdatePolicyRequest request, CancellationToken ct);
    Task<PolicyDto> PublishAsync(Guid id, PublishPolicyRequest request, CancellationToken ct);
    Task<PolicyDto> ArchiveAsync(Guid id, CancellationToken ct);
    Task<PagedResult<PolicyDto>> ListAsync(PolicyQuery query, CancellationToken ct);
    Task<PolicyDto> GetAsync(Guid id, CancellationToken ct);
    Task<PolicyDto> AcknowledgeAsync(Guid id, CancellationToken ct);
    Task<PolicyAcknowledgmentSummaryDto> GetAcknowledgmentsAsync(Guid id, CancellationToken ct);
}

public sealed class PolicyService(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditService audit, INotificationService notifications, TimeProvider clock)
    : IPolicyService
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<PolicyDto> CreateAsync(CreatePolicyRequest request, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.CompanyPolicies.AnyAsync(p => p.Code == code, ct)) throw new ConflictException($"Policy '{code}' already exists.");
        var policy = new CompanyPolicy
        {
            OrganizationId = currentUser.RequireOrganizationId(), Title = request.Title.Trim(), Code = code, Category = request.Category,
            Content = request.Content, RequiresAcknowledgment = request.RequiresAcknowledgment
        };
        db.CompanyPolicies.Add(policy);
        audit.Record("policy.created", nameof(CompanyPolicy), policy.Id, new { policy.Code });
        await db.SaveWithConflictCheckAsync($"Policy '{code}' already exists.", ct);
        return await GetAsync(policy.Id, ct);
    }

    public async Task<PolicyDto> UpdateAsync(Guid id, UpdatePolicyRequest request, CancellationToken ct)
    {
        var policy = await LoadAsync(id, ct);
        var wasPublished = policy.Status == PolicyStatus.Published;
        policy.UpdateContent(request.Title.Trim(), request.Content, request.Category, request.RequiresAcknowledgment);
        audit.Record("policy.updated", nameof(CompanyPolicy), id, new { policy.Version, newVersionPublished = wasPublished });
        if (wasPublished && policy.RequiresAcknowledgment)
            await NotifyAllEmployeesAsync(policy, $"Policy updated: {policy.Title}",
                $"Version {policy.Version} of \"{policy.Title}\" was published. Please review and acknowledge it.", ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<PolicyDto> PublishAsync(Guid id, PublishPolicyRequest request, CancellationToken ct)
    {
        var policy = await LoadAsync(id, ct);
        var settings = await db.GetSettingsAsync(policy.OrganizationId, ct);
        var due = request.AcknowledgmentDueDate ?? DateOnly.FromDateTime(NowUtc).AddDays(settings.PolicyAcknowledgmentDays);
        policy.Publish(NowUtc, due);
        audit.Record("policy.published", nameof(CompanyPolicy), id, new { policy.Version, due });
        await NotifyAllEmployeesAsync(policy, $"New policy: {policy.Title}",
            policy.RequiresAcknowledgment
                ? $"Please read and acknowledge \"{policy.Title}\" by {due:yyyy-MM-dd}."
                : $"\"{policy.Title}\" has been published.", ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<PolicyDto> ArchiveAsync(Guid id, CancellationToken ct)
    {
        var policy = await LoadAsync(id, ct);
        policy.Archive(NowUtc);
        audit.Record("policy.archived", nameof(CompanyPolicy), id);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<PagedResult<PolicyDto>> ListAsync(PolicyQuery query, CancellationToken ct)
    {
        var q = db.CompanyPolicies.AsNoTracking();
        // Non-HR users only ever see published policies.
        if (!currentUser.IsHrOrAbove()) q = q.Where(p => p.Status == PolicyStatus.Published);
        else if (query.Status.HasValue) q = q.Where(p => p.Status == query.Status);
        if (!string.IsNullOrWhiteSpace(query.Category)) q = q.Where(p => p.Category == query.Category);
        if (!string.IsNullOrWhiteSpace(query.Search)) q = q.Where(p => p.Title.Contains(query.Search) || p.Code.Contains(query.Search));

        var me = currentUser.EmployeeId;
        return await q.OrderBy(p => p.Title)
            .Select(p => new PolicyDto(p.Id, p.Title, p.Code, p.Category, p.Content, p.Version, p.Status, p.RequiresAcknowledgment,
                p.PublishedAtUtc, p.AcknowledgmentDueDate,
                me == null ? (bool?)null : p.Acknowledgments.Any(a => a.EmployeeId == me && a.PolicyVersion == p.Version)))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public async Task<PolicyDto> GetAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.EmployeeId;
        var dto = await db.CompanyPolicies.AsNoTracking().Where(p => p.Id == id)
            .Select(p => new PolicyDto(p.Id, p.Title, p.Code, p.Category, p.Content, p.Version, p.Status, p.RequiresAcknowledgment,
                p.PublishedAtUtc, p.AcknowledgmentDueDate,
                me == null ? (bool?)null : p.Acknowledgments.Any(a => a.EmployeeId == me && a.PolicyVersion == p.Version)))
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(CompanyPolicy), id);
        if (dto.Status != PolicyStatus.Published && !currentUser.IsHrOrAbove()) throw new NotFoundException(nameof(CompanyPolicy), id);
        return dto;
    }

    public async Task<PolicyDto> AcknowledgeAsync(Guid id, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        var policy = await LoadAsync(id, ct);
        var already = await db.PolicyAcknowledgments.AnyAsync(a => a.PolicyId == id && a.EmployeeId == employee.Id && a.PolicyVersion == policy.Version, ct);
        var ack = policy.Acknowledge(employee, NowUtc, already);
        db.PolicyAcknowledgments.Add(ack);
        audit.Record("policy.acknowledged", nameof(CompanyPolicy), id, new { employee.Id, policy.Version });
        await db.SaveWithConflictCheckAsync("You have already acknowledged this policy version.", ct);
        return await GetAsync(id, ct);
    }

    public async Task<PolicyAcknowledgmentSummaryDto> GetAcknowledgmentsAsync(Guid id, CancellationToken ct)
    {
        var policy = await db.CompanyPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct)
                     ?? throw new NotFoundException(nameof(CompanyPolicy), id);
        var rows = await db.Employees.AsNoTracking()
            .Where(e => Employee.CurrentStatuses.Contains(e.Status))
            .OrderBy(e => e.LastName)
            .Select(e => new
            {
                e.Id, Name = e.FirstName + " " + e.LastName, Dept = e.Department != null ? e.Department.Name : null,
                AckAt = db.PolicyAcknowledgments.Where(a => a.PolicyId == id && a.EmployeeId == e.Id && a.PolicyVersion == policy.Version)
                    .Select(a => (DateTime?)a.AcknowledgedAtUtc).FirstOrDefault()
            })
            .ToListAsync(ct);
        var list = rows.Select(r => new PolicyAcknowledgmentStatusDto(r.Id, r.Name, r.Dept, r.AckAt.HasValue, r.AckAt)).ToList();
        var acked = list.Count(x => x.Acknowledged);
        return new PolicyAcknowledgmentSummaryDto(id, policy.Version, list.Count, acked, list.Count - acked, list);
    }

    private async Task<CompanyPolicy> LoadAsync(Guid id, CancellationToken ct) =>
        await db.CompanyPolicies.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException(nameof(CompanyPolicy), id);

    private async Task NotifyAllEmployeesAsync(CompanyPolicy policy, string title, string message, CancellationToken ct)
    {
        var userIds = await db.Employees.AsNoTracking()
            .Where(e => Employee.CurrentStatuses.Contains(e.Status) && e.UserId != null)
            .Select(e => e.UserId!.Value).ToListAsync(ct);
        foreach (var userId in userIds)
            await notifications.NotifyUserAsync(userId, policy.OrganizationId, NotificationType.PolicyAcknowledgment, title, message,
                nameof(CompanyPolicy), policy.Id, policy.RequiresAcknowledgment, ct);
    }
}
