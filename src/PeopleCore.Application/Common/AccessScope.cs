using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Application.Common;

/// <summary>
/// Row-level access rules layered on top of tenant isolation:
/// <list type="bullet">
/// <item>Super Admin / HR Admin: every employee in the (effective) organization.</item>
/// <item>Manager: employees in departments they manage, plus their direct reports, plus themselves.</item>
/// <item>Employee: only themselves.</item>
/// </list>
/// </summary>
public interface IAccessScope
{
    Task<IReadOnlyList<Guid>> GetManagedDepartmentIdsAsync(CancellationToken ct = default);
    /// <summary>Restricts an employee query to what the caller may see.</summary>
    Task<IQueryable<Employee>> ScopeEmployeesAsync(IQueryable<Employee> query, CancellationToken ct = default);
    /// <summary>Returns the set of employee ids the caller may see, or null when unrestricted (HR / Super Admin).</summary>
    Task<IQueryable<Guid>?> VisibleEmployeeIdsAsync(CancellationToken ct = default);
    Task<bool> CanViewEmployeeAsync(Guid employeeId, CancellationToken ct = default);
    Task EnsureCanViewEmployeeAsync(Guid employeeId, CancellationToken ct = default);
    /// <summary>Whether the caller may act as approver for the employee (HR, or manager in scope — never themselves).</summary>
    Task<bool> CanSuperviseEmployeeAsync(Guid employeeId, CancellationToken ct = default);
}

public sealed class AccessScope(IApplicationDbContext db, ICurrentUser user) : IAccessScope
{
    private IReadOnlyList<Guid>? _managedDepartments;

    public async Task<IReadOnlyList<Guid>> GetManagedDepartmentIdsAsync(CancellationToken ct = default)
    {
        if (_managedDepartments is not null) return _managedDepartments;
        if (!user.IsManager() || user.EmployeeId is null)
            return _managedDepartments = [];
        var me = user.EmployeeId.Value;
        _managedDepartments = await db.Departments.AsNoTracking()
            .Where(d => d.ManagerEmployeeId == me && d.IsActive)
            .Select(d => d.Id)
            .ToListAsync(ct);
        return _managedDepartments;
    }

    public async Task<IQueryable<Employee>> ScopeEmployeesAsync(IQueryable<Employee> query, CancellationToken ct = default)
    {
        if (user.IsHrOrAbove() || user.IsSystem) return query;

        var me = user.EmployeeId;
        if (user.IsManager() && me.HasValue)
        {
            var depts = await GetManagedDepartmentIdsAsync(ct);
            return query.Where(e => e.Id == me.Value || e.ManagerId == me.Value
                                    || (e.DepartmentId.HasValue && depts.Contains(e.DepartmentId.Value)));
        }

        return me.HasValue ? query.Where(e => e.Id == me.Value) : query.Where(_ => false);
    }

    public async Task<IQueryable<Guid>?> VisibleEmployeeIdsAsync(CancellationToken ct = default)
    {
        if (user.IsHrOrAbove() || user.IsSystem) return null;
        var scoped = await ScopeEmployeesAsync(db.Employees, ct);
        return scoped.Select(e => e.Id);
    }

    public async Task<bool> CanViewEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        var scoped = await ScopeEmployeesAsync(db.Employees.AsNoTracking(), ct);
        return await scoped.AnyAsync(e => e.Id == employeeId, ct);
    }

    public async Task EnsureCanViewEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        // Same 404 for "other tenant", "outside scope" and "does not exist" to avoid leaking existence.
        if (!await CanViewEmployeeAsync(employeeId, ct)) throw new NotFoundException(nameof(Employee), employeeId);
    }

    public async Task<bool> CanSuperviseEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        if (user.EmployeeId == employeeId) return false;
        if (user.IsHrOrAbove()) return await db.Employees.AnyAsync(e => e.Id == employeeId, ct);
        if (!user.IsManager() || user.EmployeeId is null) return false;
        return await CanViewEmployeeAsync(employeeId, ct);
    }
}
