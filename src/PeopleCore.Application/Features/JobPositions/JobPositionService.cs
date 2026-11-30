using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.JobPositions;

/// <summary>Salary range fields are null unless the caller is authorized to view salary information.</summary>
public sealed record JobPositionDto(
    Guid Id, string Title, string Code, string? Description, string? Level, Guid? DepartmentId, string? DepartmentName,
    bool IsActive, decimal? MinSalary, decimal? MaxSalary, int EmployeeCount);

public sealed record CreateJobPositionRequest(string Title, string Code, string? Description, string? Level, Guid? DepartmentId,
    decimal MinSalary, decimal MaxSalary);

public sealed record UpdateJobPositionRequest(string Title, string? Description, string? Level, Guid? DepartmentId,
    decimal MinSalary, decimal MaxSalary);

public sealed record AssignPositionRequest(Guid EmployeeId, DateOnly? EffectiveDate);

public sealed class CreateJobPositionRequestValidator : AbstractValidator<CreateJobPositionRequest>
{
    public CreateJobPositionRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(30).Matches("^[A-Z0-9-]+$");
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.MinSalary).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.MaxSalary).GreaterThanOrEqualTo(x => x.MinSalary).PrecisionScale(18, 2, true);
    }
}

public sealed class UpdateJobPositionRequestValidator : AbstractValidator<UpdateJobPositionRequest>
{
    public UpdateJobPositionRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.MinSalary).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.MaxSalary).GreaterThanOrEqualTo(x => x.MinSalary).PrecisionScale(18, 2, true);
    }
}

public interface IJobPositionService
{
    Task<IReadOnlyList<JobPositionDto>> ListAsync(bool includeInactive, CancellationToken ct);
    Task<JobPositionDto> GetAsync(Guid id, CancellationToken ct);
    Task<JobPositionDto> CreateAsync(CreateJobPositionRequest request, CancellationToken ct);
    Task<JobPositionDto> UpdateAsync(Guid id, UpdateJobPositionRequest request, CancellationToken ct);
    Task DeactivateAsync(Guid id, CancellationToken ct);
    Task AssignEmployeeAsync(Guid id, AssignPositionRequest request, CancellationToken ct);
}

public sealed class JobPositionService(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditService audit, ICacheService cache, TimeProvider clock)
    : IJobPositionService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<JobPositionDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        IReadOnlyList<JobPositionDto> all = currentUser.OrganizationId is { } orgId
            ? await cache.GetOrCreateAsync(CacheKeys.JobPositions(orgId), token => QueryAsync(token), CacheTtl, ct)
            : await QueryAsync(ct);
        var filtered = includeInactive ? all : all.Where(p => p.IsActive);
        return filtered.Select(Redact).ToList();
    }

    public async Task<JobPositionDto> GetAsync(Guid id, CancellationToken ct) =>
        Redact((await QueryAsync(ct, id)).FirstOrDefault() ?? throw new NotFoundException(nameof(JobPosition), id));

    public async Task<JobPositionDto> CreateAsync(CreateJobPositionRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.JobPositions.AnyAsync(p => p.Code == code, ct))
            throw new ConflictException($"Job position code '{code}' already exists.");
        await EnsureDepartmentAsync(request.DepartmentId, ct);

        var position = new JobPosition
        {
            OrganizationId = orgId, Title = request.Title.Trim(), Code = code, Description = request.Description,
            Level = request.Level, DepartmentId = request.DepartmentId
        };
        position.SetSalaryRange(request.MinSalary, request.MaxSalary);
        db.JobPositions.Add(position);
        audit.Record("job_position.created", nameof(JobPosition), position.Id, new { position.Title, position.Code });
        await db.SaveWithConflictCheckAsync($"Job position code '{code}' already exists.", ct);
        await cache.RemoveAsync(CacheKeys.JobPositions(orgId), ct);
        return await GetAsync(position.Id, ct);
    }

    public async Task<JobPositionDto> UpdateAsync(Guid id, UpdateJobPositionRequest request, CancellationToken ct)
    {
        var position = await LoadAsync(id, ct);
        await EnsureDepartmentAsync(request.DepartmentId, ct);
        position.Title = request.Title.Trim();
        position.Description = request.Description;
        position.Level = request.Level;
        position.DepartmentId = request.DepartmentId;
        position.SetSalaryRange(request.MinSalary, request.MaxSalary);
        audit.Record("job_position.updated", nameof(JobPosition), id, new { position.Title, salaryRangeChanged = true });
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.JobPositions(position.OrganizationId), ct);
        return await GetAsync(id, ct);
    }

    public async Task DeactivateAsync(Guid id, CancellationToken ct)
    {
        var position = await LoadAsync(id, ct);
        var holders = await db.Employees.CountAsync(e => e.JobPositionId == id && Employee.CurrentStatuses.Contains(e.Status), ct);
        if (holders > 0)
            throw new Domain.Exceptions.DomainException("position_in_use", $"{holders} current employee(s) still hold this position.");
        position.IsActive = false;
        audit.Record("job_position.deactivated", nameof(JobPosition), id);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.JobPositions(position.OrganizationId), ct);
    }

    public async Task AssignEmployeeAsync(Guid id, AssignPositionRequest request, CancellationToken ct)
    {
        var position = await LoadAsync(id, ct);
        if (!position.IsActive) throw new AppValidationException("position", "Cannot assign an inactive position.");
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        if (!employee.IsCurrent) throw new AppValidationException("employeeId", "Employee is not a current employee.");
        if (employee.JobPositionId == id) return;

        var effective = request.EffectiveDate ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        db.EmploymentHistories.Add(EmploymentHistory.For(employee, EmploymentChangeType.PositionChange, effective,
            employee.JobPositionId?.ToString(), id.ToString(), $"Assigned to {position.Title}", currentUser.UserId));
        employee.JobPositionId = id;
        audit.Record("job_position.employee_assigned", nameof(JobPosition), id, new { employeeId = employee.Id });
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.JobPositions(position.OrganizationId), ct);
    }

    private JobPositionDto Redact(JobPositionDto dto) =>
        currentUser.CanViewSalary() ? dto : dto with { MinSalary = null, MaxSalary = null };

    private async Task<IReadOnlyList<JobPositionDto>> QueryAsync(CancellationToken ct, Guid? id = null)
    {
        var q = db.JobPositions.AsNoTracking();
        if (id.HasValue) q = q.Where(p => p.Id == id.Value);
        return await q.OrderBy(p => p.Title)
            .Select(p => new JobPositionDto(p.Id, p.Title, p.Code, p.Description, p.Level, p.DepartmentId,
                p.Department != null ? p.Department.Name : null, p.IsActive, p.MinSalary, p.MaxSalary,
                db.Employees.Count(e => e.JobPositionId == p.Id && Employee.CurrentStatuses.Contains(e.Status))))
            .ToListAsync(ct);
    }

    private async Task<JobPosition> LoadAsync(Guid id, CancellationToken ct) =>
        await db.JobPositions.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException(nameof(JobPosition), id);

    private async Task EnsureDepartmentAsync(Guid? departmentId, CancellationToken ct)
    {
        if (departmentId is { } d && !await db.Departments.AnyAsync(x => x.Id == d && x.IsActive, ct))
            throw new AppValidationException("departmentId", "Department not found or inactive.");
    }
}
