using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Employees;

public interface IEmployeeService
{
    Task<EmployeeDto> CreateAsync(CreateEmployeeRequest request, CancellationToken ct);
    Task<PagedResult<EmployeeSummaryDto>> ListAsync(EmployeeQuery query, CancellationToken ct);
    Task<EmployeeDto> GetAsync(Guid id, CancellationToken ct);
    Task<EmployeeDto> GetMeAsync(CancellationToken ct);
    Task<EmployeeDto> UpdateAsync(Guid id, UpdateEmployeeRequest request, CancellationToken ct);
    Task<EmployeeDto> UpdateMyProfileAsync(UpdateMyProfileRequest request, CancellationToken ct);
    Task<EmployeeDto> ChangeStatusAsync(Guid id, ChangeEmployeeStatusRequest request, CancellationToken ct);
    /// <summary>Soft-deactivates (suspends) the employee and disables their account. Records are preserved.</summary>
    Task DeactivateAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<EmploymentHistoryDto>> GetHistoryAsync(Guid id, CancellationToken ct);
}

public sealed class EmployeeService(
    IApplicationDbContext db,
    ICurrentUser currentUser,
    IAccessScope scope,
    IIdentityService identity,
    IAuditService audit,
    INotificationService notifications,
    ICacheService cache,
    TimeProvider clock) : IEmployeeService
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<Employee, object>>> SortFields =
        new Dictionary<string, Expression<Func<Employee, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["lastName"] = e => e.LastName,
            ["firstName"] = e => e.FirstName,
            ["employeeNumber"] = e => e.EmployeeNumber,
            ["hireDate"] = e => e.HireDate,
            ["status"] = e => e.Status,
            ["workEmail"] = e => e.WorkEmail,
            ["createdAt"] = e => e.CreatedAtUtc
        };

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<EmployeeDto> CreateAsync(CreateEmployeeRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        var org = await db.GetOrganizationAsync(orgId, ct);
        var number = request.EmployeeNumber.Trim().ToUpperInvariant();
        var email = request.WorkEmail.Trim().ToLowerInvariant();

        if (await db.Employees.AnyAsync(e => e.EmployeeNumber == number, ct))
            throw new ConflictException($"Employee number '{number}' already exists in this organization.");
        if (await db.Employees.AnyAsync(e => e.WorkEmail == email, ct))
            throw new ConflictException($"Work email '{email}' is already used by another employee in this organization.");
        await ValidateReferencesAsync(request.DepartmentId, request.JobPositionId, request.ManagerId, null, ct);
        if (request.SalaryStructureId is { } ssId && !await db.SalaryStructures.AnyAsync(s => s.Id == ssId && s.IsActive, ct))
            throw new AppValidationException("salaryStructureId", "Salary structure not found or inactive.");
        if (request.CreateUserAccount && await identity.FindByEmailAsync(email, ct) is not null)
            throw new ConflictException("A user account with this email already exists.");

        var employee = new Employee
        {
            OrganizationId = orgId,
            EmployeeNumber = number,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            WorkEmail = email,
            PhoneNumber = request.PhoneNumber,
            DateOfBirth = request.DateOfBirth,
            AddressLine = request.AddressLine,
            City = request.City,
            Country = request.Country,
            HireDate = request.HireDate,
            DepartmentId = request.DepartmentId,
            JobPositionId = request.JobPositionId,
            ManagerId = request.ManagerId,
            EmploymentType = request.EmploymentType,
            SalaryStructureId = request.SalaryStructureId,
            Status = request.StartOnboarding ? EmploymentStatus.Onboarding : EmploymentStatus.Active
        };
        employee.History.Add(EmploymentHistory.For(employee, EmploymentChangeType.Hired, request.HireDate, null,
            employee.Status.ToString(), "Employee record created", currentUser.UserId));

        OnboardingRecord? onboarding = null;
        if (request.StartOnboarding)
        {
            var start = request.HireDate > Today ? request.HireDate : Today;
            onboarding = new OnboardingRecord
            {
                OrganizationId = orgId, EmployeeId = employee.Id, StartDate = start,
                DueDate = request.OnboardingDueDate ?? start.AddDays(14), Status = OnboardingStatus.NotStarted
            };
            foreach (var title in OnboardingRecord.DefaultTasks) onboarding.AddTask(title, onboarding.DueDate);
            db.OnboardingRecords.Add(onboarding);
        }

        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        db.Employees.Add(employee);
        audit.Record("employee.created", nameof(Employee), employee.Id,
            new { employee.EmployeeNumber, employee.DepartmentId, employee.JobPositionId, onboarding = onboarding is not null });
        await db.SaveWithConflictCheckAsync("Employee number or work email already exists in this organization.", ct);

        if (request.CreateUserAccount)
        {
            // Invitation flow: the account has no password; a password-setup link is emailed.
            employee.UserId = await identity.CreateInvitedUserAsync(email, employee.FullName, orgId, employee.Id, [Roles.Employee], ct);
        }

        if (onboarding is not null)
        {
            await notifications.NotifyEmployeeAsync(employee.Id, NotificationType.Onboarding, $"Welcome to {org.Name}",
                $"Your onboarding checklist is ready. Please complete it by {onboarding.DueDate:yyyy-MM-dd}.",
                nameof(OnboardingRecord), onboarding.Id, sendEmail: true, ct);
            await notifications.NotifyRoleAsync(orgId, Roles.HrAdmin, NotificationType.Onboarding, "New hire onboarding started",
                $"{employee.FullName} ({employee.EmployeeNumber}) starts on {request.HireDate:yyyy-MM-dd}.",
                nameof(Employee), employee.Id, false, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await InvalidateReferenceCachesAsync(orgId, ct);

        return await GetAsync(employee.Id, ct);
    }

    public async Task<PagedResult<EmployeeSummaryDto>> ListAsync(EmployeeQuery query, CancellationToken ct)
    {
        var q = await scope.ScopeEmployeesAsync(db.Employees.AsNoTracking(), ct);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            q = q.Where(e => e.FirstName.Contains(term) || e.LastName.Contains(term) || e.WorkEmail.Contains(term)
                             || e.EmployeeNumber.Contains(term) || (e.FirstName + " " + e.LastName).Contains(term));
        }
        if (query.DepartmentId.HasValue) q = q.Where(e => e.DepartmentId == query.DepartmentId);
        if (query.JobPositionId.HasValue) q = q.Where(e => e.JobPositionId == query.JobPositionId);
        if (query.ManagerId.HasValue) q = q.Where(e => e.ManagerId == query.ManagerId);
        if (query.Status.HasValue) q = q.Where(e => e.Status == query.Status);
        if (query.EmploymentType.HasValue) q = q.Where(e => e.EmploymentType == query.EmploymentType);
        if (query.HiredFrom.HasValue) q = q.Where(e => e.HireDate >= query.HiredFrom);
        if (query.HiredTo.HasValue) q = q.Where(e => e.HireDate <= query.HiredTo);

        return await q.ApplySort(query, SortFields, "lastName")
            .Select(e => new EmployeeSummaryDto(e.Id, e.EmployeeNumber, e.FirstName + " " + e.LastName, e.WorkEmail,
                e.Department != null ? e.Department.Name : null, e.JobPosition != null ? e.JobPosition.Title : null,
                e.EmploymentType, e.Status, e.HireDate))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public async Task<EmployeeDto> GetAsync(Guid id, CancellationToken ct)
    {
        await scope.EnsureCanViewEmployeeAsync(id, ct);
        return await LoadDtoAsync(id, ct);
    }

    public async Task<EmployeeDto> GetMeAsync(CancellationToken ct) => await LoadDtoAsync(currentUser.RequireEmployeeId(), ct);

    public async Task<EmployeeDto> UpdateAsync(Guid id, UpdateEmployeeRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(id, ct);
        if (!employee.IsCurrent) throw new AppValidationException("status", "Former employees cannot be edited. Their records are preserved as history.");
        var email = request.WorkEmail.Trim().ToLowerInvariant();
        if (email != employee.WorkEmail && await db.Employees.AnyAsync(e => e.Id != id && e.WorkEmail == email, ct))
            throw new ConflictException($"Work email '{email}' is already used by another employee in this organization.");
        employee.EnsureNotSelfManaged(request.ManagerId);
        await ValidateReferencesAsync(request.DepartmentId, request.JobPositionId, request.ManagerId, id, ct);

        var today = Today;
        void Track(EmploymentChangeType type, Guid? from, Guid? to)
        {
            if (from != to)
                db.EmploymentHistories.Add(EmploymentHistory.For(employee, type, today, from?.ToString(), to?.ToString(), null, currentUser.UserId));
        }
        Track(EmploymentChangeType.DepartmentChange, employee.DepartmentId, request.DepartmentId);
        Track(EmploymentChangeType.PositionChange, employee.JobPositionId, request.JobPositionId);
        Track(EmploymentChangeType.ManagerChange, employee.ManagerId, request.ManagerId);

        employee.FirstName = request.FirstName.Trim();
        employee.LastName = request.LastName.Trim();
        employee.WorkEmail = email;
        employee.PhoneNumber = request.PhoneNumber;
        employee.DateOfBirth = request.DateOfBirth;
        employee.AddressLine = request.AddressLine;
        employee.City = request.City;
        employee.Country = request.Country;
        employee.EmergencyContactName = request.EmergencyContactName;
        employee.EmergencyContactPhone = request.EmergencyContactPhone;
        employee.DepartmentId = request.DepartmentId;
        employee.JobPositionId = request.JobPositionId;
        employee.ManagerId = request.ManagerId;
        employee.EmploymentType = request.EmploymentType;

        audit.Record("employee.updated", nameof(Employee), id,
            new { employee.DepartmentId, employee.JobPositionId, employee.ManagerId, employee.EmploymentType });
        await db.SaveWithConflictCheckAsync("Work email already exists in this organization.", ct);
        await InvalidateReferenceCachesAsync(employee.OrganizationId, ct);
        return await LoadDtoAsync(id, ct);
    }

    public async Task<EmployeeDto> UpdateMyProfileAsync(UpdateMyProfileRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        employee.PhoneNumber = request.PhoneNumber;
        employee.AddressLine = request.AddressLine;
        employee.City = request.City;
        employee.Country = request.Country;
        employee.EmergencyContactName = request.EmergencyContactName;
        employee.EmergencyContactPhone = request.EmergencyContactPhone;
        audit.Record("employee.self_profile_updated", nameof(Employee), employee.Id);
        await db.SaveChangesAsync(ct);
        return await LoadDtoAsync(employee.Id, ct);
    }

    public async Task<EmployeeDto> ChangeStatusAsync(Guid id, ChangeEmployeeStatusRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(id, ct);
        if (employee.Id == currentUser.EmployeeId) throw new ForbiddenAccessException("You cannot change your own employment status.");
        var from = employee.Status;
        employee.ChangeStatus(request.Status, request.EffectiveDate ?? Today, request.Reason, currentUser.UserId);

        if (employee.UserId is { } userId)
        {
            var shouldBeActive = request.Status is not (EmploymentStatus.Suspended or EmploymentStatus.Terminated or EmploymentStatus.Resigned);
            await identity.SetActiveAsync(userId, shouldBeActive, ct);
        }
        audit.Record("employee.status_changed", nameof(Employee), id, new { from, to = request.Status, request.Reason });
        await db.SaveChangesAsync(ct);
        await InvalidateReferenceCachesAsync(employee.OrganizationId, ct);
        return await LoadDtoAsync(id, ct);
    }

    public async Task DeactivateAsync(Guid id, CancellationToken ct) =>
        await ChangeStatusAsync(id, new ChangeEmployeeStatusRequest(EmploymentStatus.Suspended, Today, "Deactivated by HR"), ct);

    public async Task<IReadOnlyList<EmploymentHistoryDto>> GetHistoryAsync(Guid id, CancellationToken ct)
    {
        await scope.EnsureCanViewEmployeeAsync(id, ct);
        var canSeeSalaryChanges = currentUser.CanViewSalary();
        return await db.EmploymentHistories.AsNoTracking()
            .Where(h => h.EmployeeId == id && (canSeeSalaryChanges || h.ChangeType != EmploymentChangeType.SalaryStructureChange))
            .OrderByDescending(h => h.EffectiveDate).ThenByDescending(h => h.CreatedAtUtc)
            .Select(h => new EmploymentHistoryDto(h.Id, h.ChangeType, h.EffectiveDate, h.FromValue, h.ToValue, h.Reason, h.CreatedAtUtc))
            .ToListAsync(ct);
    }

    private async Task<EmployeeDto> LoadDtoAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Employees.AsNoTracking()
            .Where(e => e.Id == id)
            .Select(e => new
            {
                Employee = e,
                DepartmentName = e.Department != null ? e.Department.Name : null,
                JobTitle = e.JobPosition != null ? e.JobPosition.Title : null,
                ManagerName = e.Manager != null ? e.Manager.FirstName + " " + e.Manager.LastName : null,
                StructureName = e.SalaryStructure != null ? e.SalaryStructure.Name : null,
                Basic = e.SalaryStructure != null ? (decimal?)e.SalaryStructure.BasicSalary : null,
                Currency = e.SalaryStructure != null ? e.SalaryStructure.CurrencyCode : null
            })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Employee), id);

        var e = row.Employee;
        var isSelf = currentUser.EmployeeId == e.Id;
        // Salary is restricted: HR/Super Admin, explicitly authorized users, or the employee themself.
        var salary = currentUser.CanViewSalary() || isSelf
            ? new EmployeeSalaryDto(e.SalaryStructureId, row.StructureName, row.Basic, row.Currency)
            : null;
        // Date of birth and emergency contacts are private: visible to HR and the employee only.
        var privateVisible = currentUser.IsHrOrAbove() || isSelf;

        return new EmployeeDto(e.Id, e.OrganizationId, e.EmployeeNumber, e.FirstName, e.LastName, e.WorkEmail,
            e.PhoneNumber, privateVisible ? e.DateOfBirth : null, privateVisible ? e.AddressLine : null,
            e.City, e.Country, privateVisible ? e.EmergencyContactName : null, privateVisible ? e.EmergencyContactPhone : null,
            e.HireDate, e.ExitDate, e.DepartmentId, row.DepartmentName, e.JobPositionId, row.JobTitle, e.ManagerId, row.ManagerName,
            e.EmploymentType, e.Status, e.UserId.HasValue, salary, e.CreatedAtUtc, e.UpdatedAtUtc);
    }

    private async Task ValidateReferencesAsync(Guid? departmentId, Guid? positionId, Guid? managerId, Guid? selfId, CancellationToken ct)
    {
        // The tenant query filter guarantees these lookups only see the caller's organization,
        // so a foreign id from another tenant is rejected here ("Prevent invalid department assignments").
        if (departmentId is { } d && !await db.Departments.AnyAsync(x => x.Id == d && x.IsActive, ct))
            throw new AppValidationException("departmentId", "Department not found or inactive.");
        if (positionId is { } p && !await db.JobPositions.AnyAsync(x => x.Id == p && x.IsActive, ct))
            throw new AppValidationException("jobPositionId", "Job position not found or inactive.");
        if (managerId is { } m)
        {
            if (m == selfId) throw new AppValidationException("managerId", "An employee cannot be their own manager.");
            if (!await db.Employees.AnyAsync(x => x.Id == m && Employee.CurrentStatuses.Contains(x.Status), ct))
                throw new AppValidationException("managerId", "Manager not found or not a current employee.");
        }
    }

    private async Task InvalidateReferenceCachesAsync(Guid orgId, CancellationToken ct)
    {
        await cache.RemoveAsync(CacheKeys.Departments(orgId), ct);
        await cache.RemoveAsync(CacheKeys.JobPositions(orgId), ct);
    }
}
