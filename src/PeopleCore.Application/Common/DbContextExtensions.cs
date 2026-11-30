using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Application.Common;

public static class DbContextExtensions
{
    public static async Task<Organization> GetOrganizationAsync(this IApplicationDbContext db, Guid organizationId, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, ct)
                  ?? throw new NotFoundException(nameof(Organization), organizationId);
        if (!org.IsActive) throw new ForbiddenAccessException("This organization is deactivated.");
        return org;
    }

    public static async Task<OrganizationSettings> GetSettingsAsync(this IApplicationDbContext db, Guid organizationId, CancellationToken ct) =>
        (await db.GetOrganizationAsync(organizationId, ct)).Settings;

    /// <summary>Loads an employee by id (tenant filter applies) or throws 404.</summary>
    public static async Task<Employee> GetEmployeeAsync(this IApplicationDbContext db, Guid employeeId, CancellationToken ct) =>
        await db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct)
        ?? throw new NotFoundException(nameof(Employee), employeeId);

    /// <summary>Translates a unique-index violation into a 409 with a friendly message.</summary>
    public static async Task SaveWithConflictCheckAsync(this IApplicationDbContext db, string conflictMessage, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The record was modified by another request. Reload and try again.");
        }
        catch (DbUpdateException)
        {
            throw new ConflictException(conflictMessage);
        }
    }
}
