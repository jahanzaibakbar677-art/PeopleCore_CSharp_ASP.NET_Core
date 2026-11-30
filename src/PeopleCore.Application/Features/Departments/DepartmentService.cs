using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Departments;

public sealed record DepartmentDto(
    Guid Id, string Name, string Code, string? Description, bool IsActive,
    Guid? ManagerEmployeeId, string? ManagerName, int ActiveEmployeeCount);

public sealed record CreateDepartmentRequest(string Name, string Code, string? Description, Guid? ManagerEmployeeId);

public sealed record UpdateDepartmentRequest(string Name, string? Description);

public sealed record AssignManagerRequest(Guid EmployeeId);

public sealed record AssignEmployeesRequest(IReadOnlyList<Guid> EmployeeIds, DateOnly? EffectiveDate);

public sealed record DepartmentEmployeeDto(Guid Id, string EmployeeNumber, string FullName, string WorkEmail, string? JobTitle, EmploymentStatus Status);

public sealed class CreateDepartmentRequestValidator : AbstractValidator<CreateDepartmentRequest>
{
    public CreateDepartmentRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(20).Matches("^[A-Z0-9-]+$");
        RuleFor(x => x.Description).MaximumLength(1000);
    }
}

public sealed class UpdateDepartmentRequestValidator : AbstractValidator<UpdateDepartmentRequest>
{
    public UpdateDepartmentRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Description).MaximumLength(1000);
    }
}

public sealed class AssignEmployeesRequestValidator : AbstractValidator<AssignEmployeesRequest>
{
    public AssignEmployeesRequestValidator() => RuleFor(x => x.EmployeeIds).NotEmpty().Must(l => l.Count <= 200);
}

public interface IDepartmentService
{
    Task<IReadOnlyList<DepartmentDto>> ListAsync(bool includeInactive, CancellationToken ct);
    Task<DepartmentDto> GetAsync(Guid id, CancellationToken ct);
    Task<DepartmentDto> CreateAsync(CreateDepartmentRequest request, CancellationToken ct);
    Task<DepartmentDto> UpdateAsync(Guid id, UpdateDepartmentRequest request, CancellationToken ct);
    Task DeactivateAsync(Guid id, CancellationToken ct);
    Task<DepartmentDto> AssignManagerAsync(Guid id, AssignManagerRequest request, CancellationToken ct);
    Task<int> AssignEmployeesAsync(Guid id, AssignEmployeesRequest request, CancellationToken ct);
    Task<IReadOnlyList<DepartmentEmployeeDto>> ListEmployeesAsync(Guid id, CancellationToken ct);
}

public sealed class DepartmentService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    ICacheService cache, IIdentityService identity, TimeProvider clock) : IDepartmentService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<DepartmentDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        IReadOnlyList<DepartmentDto> all;
        if (currentUser.OrganizationId is { } orgId)
        {
            // Department list is non-sensitive reference data → cached per tenant in Redis.
            all = await cache.GetOrCreateAsync(CacheKeys.Departments(orgId), token => QueryAsync(token), CacheTtl, ct);
        }
        else
        {
            all = await QueryAsync(ct); // Super Admin across tenants: not cached
        }
        return includeInactive ? all : all.Where(d => d.IsActive).ToList();
    }

    public async Task<DepartmentDto> GetAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync(ct, id)).FirstOrDefault() ?? throw new NotFoundException(nameof(Department), id);

    public async Task<DepartmentDto> CreateAsync(CreateDepartmentRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Departments.AnyAsync(d => d.Code == code || d.Name == request.Name.Trim(), ct))
            throw new ConflictException("A department with this name or code already exists.");

        var dept = new Department { OrganizationId = orgId, Name = request.Name.Trim(), Code = code, Description = request.Description };
        if (request.ManagerEmployeeId is { } managerId)
        {
            var manager = await RequireCurrentEmployeeAsync(managerId, ct);
            dept.ManagerEmployeeId = manager.Id;
            await PromoteToManagerAsync(manager, ct);
        }
        db.Departments.Add(dept);
        audit.Record("department.created", nameof(Department), dept.Id, new { dept.Name, dept.Code });
        await db.SaveWithConflictCheckAsync("A department with this name or code already exists.", ct);
        await InvalidateAsync(orgId, ct);
        return await GetAsync(dept.Id, ct);
    }

    public async Task<DepartmentDto> UpdateAsync(Guid id, UpdateDepartmentRequest request, CancellationToken ct)
    {
        var dept = await LoadAsync(id, ct);
        if (await db.Departments.AnyAsync(d => d.Id != id && d.Name == request.Name.Trim(), ct))
            throw new ConflictException("A department with this name already exists.");
        dept.Name = request.Name.Trim();
        dept.Description = request.Description;
        audit.Record("department.updated", nameof(Department), id, new { dept.Name });
        await db.SaveChangesAsync(ct);
        await InvalidateAsync(dept.OrganizationId, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeactivateAsync(Guid id, CancellationToken ct)
    {
        var dept = await LoadAsync(id, ct);
        var active = await db.Employees.CountAsync(e => e.DepartmentId == id && Employee.CurrentStatuses.Contains(e.Status), ct);
        dept.Deactivate(active);
        audit.Record("department.deactivated", nameof(Department), id);
        await db.SaveChangesAsync(ct);
        await InvalidateAsync(dept.OrganizationId, ct);
    }

    public async Task<DepartmentDto> AssignManagerAsync(Guid id, AssignManagerRequest request, CancellationToken ct)
    {
        var dept = await LoadAsync(id, ct);
        if (!dept.IsActive) throw new AppValidationException("department", "Cannot assign a manager to an inactive department.");
        var manager = await RequireCurrentEmployeeAsync(request.EmployeeId, ct);
        var previous = dept.ManagerEmployeeId;
        dept.ManagerEmployeeId = manager.Id;
        await PromoteToManagerAsync(manager, ct);
        audit.Record("department.manager_assigned", nameof(Department), id, new { previousManager = previous, newManager = manager.Id });
        await db.SaveChangesAsync(ct);
        await InvalidateAsync(dept.OrganizationId, ct);
        return await GetAsync(id, ct);
    }

    public async Task<int> AssignEmployeesAsync(Guid id, AssignEmployeesRequest request, CancellationToken ct)
    {
        var dept = await LoadAsync(id, ct);
        if (!dept.IsActive) throw new AppValidationException("department", "Cannot assign employees to an inactive department.");
        var ids = request.EmployeeIds.Distinct().ToList();
        var employees = await db.Employees.Where(e => ids.Contains(e.Id)).ToListAsync(ct);
        if (employees.Count != ids.Count)
            throw new AppValidationException("employeeIds", "One or more employees were not found in this organization.");
        if (employees.Any(e => !e.IsCurrent))
            throw new AppValidationException("employeeIds", "Former employees cannot be assigned to a department.");

        var effective = request.EffectiveDate ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var changed = 0;
        foreach (var e in employees.Where(e => e.DepartmentId != id))
        {
            db.EmploymentHistories.Add(EmploymentHistory.For(e, EmploymentChangeType.DepartmentChange, effective,
                e.DepartmentId?.ToString(), id.ToString(), "Department assignment", currentUser.UserId));
            e.DepartmentId = id;
            changed++;
        }
        audit.Record("department.employees_assigned", nameof(Department), id, new { count = changed });
        await db.SaveChangesAsync(ct);
        await InvalidateAsync(dept.OrganizationId, ct);
        return changed;
    }

    public async Task<IReadOnlyList<DepartmentEmployeeDto>> ListEmployeesAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Departments.AnyAsync(d => d.Id == id, ct)) throw new NotFoundException(nameof(Department), id);
        if (!currentUser.IsHrOrAbove())
        {
            var managed = await scope.GetManagedDepartmentIdsAsync(ct);
            if (!managed.Contains(id)) throw new ForbiddenAccessException("You can only view employees of departments you manage.");
        }
        return await db.Employees.AsNoTracking()
            .Where(e => e.DepartmentId == id)
            .OrderBy(e => e.LastName).ThenBy(e => e.FirstName)
            .Select(e => new DepartmentEmployeeDto(e.Id, e.EmployeeNumber, e.FirstName + " " + e.LastName, e.WorkEmail,
                e.JobPosition != null ? e.JobPosition.Title : null, e.Status))
            .ToListAsync(ct);
    }

    private async Task<IReadOnlyList<DepartmentDto>> QueryAsync(CancellationToken ct, Guid? id = null)
    {
        var q = db.Departments.AsNoTracking();
        if (id.HasValue) q = q.Where(d => d.Id == id.Value);
        return await q.OrderBy(d => d.Name)
            .Select(d => new DepartmentDto(d.Id, d.Name, d.Code, d.Description, d.IsActive, d.ManagerEmployeeId,
                d.ManagerEmployee != null ? d.ManagerEmployee.FirstName + " " + d.ManagerEmployee.LastName : null,
                d.Employees.Count(e => Employee.CurrentStatuses.Contains(e.Status))))
            .ToListAsync(ct);
    }

    private async Task<Department> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Departments.FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException(nameof(Department), id);

    private async Task<Employee> RequireCurrentEmployeeAsync(Guid employeeId, CancellationToken ct)
    {
        var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == employeeId, ct)
                ?? throw new AppValidationException("employeeId", "Employee not found in this organization.");
        if (!e.IsCurrent) throw new AppValidationException("employeeId", "Employee is not a current employee.");
        return e;
    }

    private async Task PromoteToManagerAsync(Employee manager, CancellationToken ct)
    {
        if (manager.UserId is { } userId) await identity.AddToRoleAsync(userId, Roles.Manager, ct);
    }

    private Task InvalidateAsync(Guid orgId, CancellationToken ct) => cache.RemoveAsync(CacheKeys.Departments(orgId), ct);
}
