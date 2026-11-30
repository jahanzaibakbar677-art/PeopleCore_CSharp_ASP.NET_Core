using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.Services;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Application.Features.Payroll;

public interface IPayrollService
{
    Task<IReadOnlyList<SalaryStructureDto>> ListStructuresAsync(CancellationToken ct);
    Task<SalaryStructureDto> CreateStructureAsync(SaveSalaryStructureRequest request, CancellationToken ct);
    Task<SalaryStructureDto> UpdateStructureAsync(Guid id, SaveSalaryStructureRequest request, CancellationToken ct);
    Task AssignStructureAsync(AssignSalaryStructureRequest request, CancellationToken ct);
    Task<PayrollPeriodDto> CreatePeriodAsync(CreatePayrollPeriodRequest request, CancellationToken ct);
    Task<IReadOnlyList<PayrollPeriodDto>> ListPeriodsAsync(CancellationToken ct);
    Task<PayrollGenerationResultDto> GenerateAsync(GeneratePayrollRequest request, CancellationToken ct);
    Task<PagedResult<PayrollRecordDto>> ListRecordsAsync(PayrollRecordQuery query, CancellationToken ct);
    Task<PayrollRecordDto> GetRecordAsync(Guid id, CancellationToken ct);
    Task<PayrollRecordDto> ApproveAsync(Guid id, CancellationToken ct);
    Task<int> ApprovePeriodAsync(Guid periodId, CancellationToken ct);
    Task<PayrollRecordDto> MarkPaidAsync(Guid id, MarkPaidRequest request, CancellationToken ct);
    Task<PayrollRecordDto> CancelAsync(Guid id, CancelPayrollRequest request, CancellationToken ct);
    Task<IReadOnlyList<PayrollRecordDto>> GetMyPayslipsAsync(CancellationToken ct);
    Task<PayslipDto> GetPayslipAsync(Guid recordId, CancellationToken ct);
}

/// <summary>
/// Educational payroll workflow: DRAFT → CALCULATED → APPROVED → PAID (simulated), or CANCELLED.
/// Amounts are never cached and never written to the audit log.
/// </summary>
public sealed class PayrollService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    INotificationService notifications, TimeProvider clock) : IPayrollService
{
    public const string Disclaimer =
        "Educational payroll calculation. Not a statutory tax or payroll-compliance computation for any jurisdiction.";

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    // ----------------------------------------------------------------- salary structures

    public async Task<IReadOnlyList<SalaryStructureDto>> ListStructuresAsync(CancellationToken ct)
    {
        EnsureCanViewSalary();
        return await db.SalaryStructures.AsNoTracking().Include(s => s.Components).OrderBy(s => s.BasicSalary)
            .Select(s => new SalaryStructureDto(s.Id, s.Name, s.Code, s.BasicSalary, s.CurrencyCode, s.IsActive,
                s.Components.OrderBy(c => c.Type).ThenBy(c => c.Name)
                    .Select(c => new SalaryComponentDto(c.Id, c.Name, c.Type, c.Method, c.Value)).ToList(),
                db.Employees.Count(e => e.SalaryStructureId == s.Id && Employee.CurrentStatuses.Contains(e.Status))))
            .ToListAsync(ct);
    }

    public async Task<SalaryStructureDto> CreateStructureAsync(SaveSalaryStructureRequest request, CancellationToken ct)
    {
        var org = await db.GetOrganizationAsync(currentUser.RequireOrganizationId(), ct);
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.SalaryStructures.AnyAsync(s => s.Code == code, ct)) throw new ConflictException($"Salary structure '{code}' already exists.");
        var structure = new SalaryStructure
        {
            OrganizationId = org.Id, Name = request.Name.Trim(), Code = code, BasicSalary = request.BasicSalary,
            CurrencyCode = request.CurrencyCode ?? org.Settings.CurrencyCode
        };
        SetComponents(structure, request.Components);
        ValidateStructure(structure);
        db.SalaryStructures.Add(structure);
        audit.Record("payroll.salary_structure_created", nameof(SalaryStructure), structure.Id, new { structure.Code });
        await db.SaveWithConflictCheckAsync($"Salary structure '{code}' already exists.", ct);
        return (await ListStructuresAsync(ct)).First(s => s.Id == structure.Id);
    }

    public async Task<SalaryStructureDto> UpdateStructureAsync(Guid id, SaveSalaryStructureRequest request, CancellationToken ct)
    {
        var structure = await db.SalaryStructures.Include(s => s.Components).FirstOrDefaultAsync(s => s.Id == id, ct)
                        ?? throw new NotFoundException(nameof(SalaryStructure), id);
        structure.Name = request.Name.Trim();
        structure.BasicSalary = request.BasicSalary;
        if (request.CurrencyCode is not null) structure.CurrencyCode = request.CurrencyCode;
        db.SalaryComponents.RemoveRange(structure.Components);
        structure.Components.Clear();
        SetComponents(structure, request.Components);
        ValidateStructure(structure);
        // Existing payroll records keep their snapshotted amounts; only future calculations use the new values.
        audit.Record("payroll.salary_structure_updated", nameof(SalaryStructure), id, new { structure.Code, components = request.Components.Count });
        await db.SaveChangesAsync(ct);
        return (await ListStructuresAsync(ct)).First(s => s.Id == id);
    }

    public async Task AssignStructureAsync(AssignSalaryStructureRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        if (!employee.IsCurrent) throw new AppValidationException("employeeId", "Employee is not a current employee.");
        if (!await db.SalaryStructures.AnyAsync(s => s.Id == request.SalaryStructureId && s.IsActive, ct))
            throw new AppValidationException("salaryStructureId", "Salary structure not found or inactive.");
        if (employee.SalaryStructureId == request.SalaryStructureId) return;

        db.EmploymentHistories.Add(EmploymentHistory.For(employee, EmploymentChangeType.SalaryStructureChange,
            request.EffectiveDate ?? DateOnly.FromDateTime(NowUtc), employee.SalaryStructureId?.ToString(),
            request.SalaryStructureId.ToString(), "Salary structure assigned", currentUser.UserId));
        employee.SalaryStructureId = request.SalaryStructureId;
        audit.Record("payroll.salary_structure_assigned", nameof(Employee), employee.Id, new { request.SalaryStructureId });
        await db.SaveChangesAsync(ct);
    }

    // ----------------------------------------------------------------- periods & generation

    public async Task<PayrollPeriodDto> CreatePeriodAsync(CreatePayrollPeriodRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        if (await db.PayrollPeriods.AnyAsync(p => p.StartDate <= request.EndDate && request.StartDate <= p.EndDate, ct))
            throw new ConflictException("This period overlaps an existing payroll period.");
        var period = new PayrollPeriod
        {
            OrganizationId = orgId, Name = request.Name.Trim(), StartDate = request.StartDate, EndDate = request.EndDate, PayDate = request.PayDate
        };
        db.PayrollPeriods.Add(period);
        audit.Record("payroll.period_created", nameof(PayrollPeriod), period.Id, new { period.Name, period.StartDate, period.EndDate });
        await db.SaveWithConflictCheckAsync("This payroll period already exists.", ct);
        return new PayrollPeriodDto(period.Id, period.Name, period.StartDate, period.EndDate, period.PayDate, period.Status, 0);
    }

    public async Task<IReadOnlyList<PayrollPeriodDto>> ListPeriodsAsync(CancellationToken ct)
    {
        EnsureCanViewSalary();
        return await db.PayrollPeriods.AsNoTracking().OrderByDescending(p => p.StartDate)
            .Select(p => new PayrollPeriodDto(p.Id, p.Name, p.StartDate, p.EndDate, p.PayDate, p.Status, p.Records.Count))
            .ToListAsync(ct);
    }

    public async Task<PayrollGenerationResultDto> GenerateAsync(GeneratePayrollRequest request, CancellationToken ct)
    {
        var period = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == request.PayrollPeriodId, ct)
                     ?? throw new NotFoundException(nameof(PayrollPeriod), request.PayrollPeriodId);
        if (period.Status == PayrollPeriodStatus.Closed) throw new DomainException("period_closed", "This payroll period is closed.");
        var settings = await db.GetSettingsAsync(period.OrganizationId, ct);

        var employeesQuery = db.Employees.AsNoTracking()
            .Include(e => e.SalaryStructure!).ThenInclude(s => s.Components)
            // Everyone employed for at least part of the period (former employees whose exit falls inside it included).
            .Where(e => e.HireDate <= period.EndDate && (e.ExitDate == null || e.ExitDate >= period.StartDate));
        if (request.EmployeeIds is { Count: > 0 })
            employeesQuery = employeesQuery.Where(e => request.EmployeeIds.Contains(e.Id));
        var employees = await employeesQuery.ToListAsync(ct);
        var employeeIds = employees.Select(e => e.Id).ToList();

        var unpaidLeave = await db.LeaveRequests.AsNoTracking()
            .Where(l => l.Status == LeaveRequestStatus.APPROVED && !l.LeaveType!.IsPaid
                        && l.StartDate <= period.EndDate && l.EndDate >= period.StartDate && employeeIds.Contains(l.EmployeeId))
            .Select(l => new { l.EmployeeId, l.StartDate, l.EndDate })
            .ToListAsync(ct);

        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var existing = await db.PayrollRecords.Include(r => r.Allowances).Include(r => r.Deductions)
            .Where(r => r.PayrollPeriodId == period.Id && employeeIds.Contains(r.EmployeeId))
            .ToDictionaryAsync(r => r.EmployeeId, ct);

        var periodRange = new DateRange(period.StartDate, period.EndDate);
        int calculated = 0, locked = 0, noStructure = 0;
        var warnings = new List<string>();
        foreach (var employee in employees)
        {
            var structure = employee.SalaryStructure;
            if (structure is null || !structure.IsActive)
            {
                noStructure++;
                warnings.Add($"{employee.EmployeeNumber}: no active salary structure assigned.");
                continue;
            }

            if (!existing.TryGetValue(employee.Id, out var record))
            {
                record = new PayrollRecord
                {
                    OrganizationId = employee.OrganizationId, PayrollPeriodId = period.Id, EmployeeId = employee.Id,
                    SalaryStructureId = structure.Id, CurrencyCode = structure.CurrencyCode
                };
                db.PayrollRecords.Add(record);
            }
            else if (record.Status is not (PayrollStatus.DRAFT or PayrollStatus.CALCULATED))
            {
                locked++; // approved / paid / cancelled records are never recalculated
                continue;
            }

            var unpaidDays = unpaidLeave.Where(l => l.EmployeeId == employee.Id)
                .Sum(l => new DateRange(l.StartDate, l.EndDate).Intersect(periodRange)?.CountWorkingDays() ?? 0);
            var input = BuildInput(structure, unpaidDays, settings);
            try
            {
                var result = PayrollCalculator.Calculate(input);
                record.SalaryStructureId = structure.Id;
                record.CurrencyCode = structure.CurrencyCode;
                record.ApplyCalculation(result, NowUtc);
                calculated++;
            }
            catch (DomainException ex)
            {
                warnings.Add($"{employee.EmployeeNumber}: {ex.Message}");
            }
        }

        period.Status = PayrollPeriodStatus.Processing;
        audit.Record("payroll.generated", nameof(PayrollPeriod), period.Id, new { calculated, locked, noStructure });
        await notifications.NotifyRoleAsync(period.OrganizationId, Roles.HrAdmin, NotificationType.PayrollGenerated,
            "Payroll generated", $"Payroll for {period.Name} was calculated for {calculated} employee(s) and awaits approval.",
            nameof(PayrollPeriod), period.Id, false, ct);
        await db.SaveWithConflictCheckAsync("Payroll was generated concurrently for this period. Retry.", ct);
        await tx.CommitAsync(ct);
        return new PayrollGenerationResultDto(period.Id, calculated, locked, noStructure, warnings);
    }

    internal static PayrollCalculationInput BuildInput(SalaryStructure structure, decimal unpaidDays, OrganizationSettings settings) => new(
        structure.BasicSalary,
        structure.Components.Select(c => new PayrollComponentInput(c.Name, c.Type, c.Method, c.Value)).ToList(),
        unpaidDays, settings.StandardWorkingDaysPerMonth, settings.DeductUnpaidLeaveInPayroll);

    // ----------------------------------------------------------------- records

    public async Task<PagedResult<PayrollRecordDto>> ListRecordsAsync(PayrollRecordQuery query, CancellationToken ct)
    {
        EnsureCanViewSalary();
        var q = db.PayrollRecords.AsNoTracking();
        // Users holding the explicit salary.view grant (e.g. a manager) are still limited to their own scope.
        var visible = await scope.VisibleEmployeeIdsAsync(ct);
        if (visible is not null) q = q.Where(r => visible.Contains(r.EmployeeId));
        if (query.PayrollPeriodId.HasValue) q = q.Where(r => r.PayrollPeriodId == query.PayrollPeriodId);
        if (query.EmployeeId.HasValue) q = q.Where(r => r.EmployeeId == query.EmployeeId);
        if (query.DepartmentId.HasValue) q = q.Where(r => r.Employee!.DepartmentId == query.DepartmentId);
        if (query.Status.HasValue) q = q.Where(r => r.Status == query.Status);

        var sort = new Dictionary<string, Expression<Func<PayrollRecord, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["employee"] = r => r.Employee!.LastName,
            ["netSalary"] = r => r.NetSalary,
            ["status"] = r => r.Status,
            ["period"] = r => r.PayrollPeriod!.StartDate
        };
        return await q.ApplySort(query, sort, "employee").Select(RecordProjection).ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public async Task<PayrollRecordDto> GetRecordAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.PayrollRecords.AsNoTracking().Where(r => r.Id == id).Select(RecordProjection).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(PayrollRecord), id);
        await EnsureCanReadRecordAsync(dto.EmployeeId, dto.Status, id, ct);
        return dto;
    }

    public async Task<PayrollRecordDto> ApproveAsync(Guid id, CancellationToken ct)
    {
        var record = await db.PayrollRecords.Include(r => r.Employee).Include(r => r.PayrollPeriod)
                         .FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(PayrollRecord), id);
        record.Approve(currentUser.RequireUserId(), record.Employee!.UserId, NowUtc);
        audit.Record("payroll.approved", nameof(PayrollRecord), id, new { record.EmployeeId, record.PayrollPeriodId });
        await notifications.NotifyEmployeeAsync(record.EmployeeId, NotificationType.PayrollApproved, "Payslip available",
            $"Your payslip for {record.PayrollPeriod!.Name} has been approved.", nameof(PayrollRecord), id, true, ct);
        await db.SaveWithConflictCheckAsync("This payroll record was already processed.", ct);
        return await GetRecordAsync(id, ct);
    }

    public async Task<int> ApprovePeriodAsync(Guid periodId, CancellationToken ct)
    {
        var period = await db.PayrollPeriods.FirstOrDefaultAsync(p => p.Id == periodId, ct) ?? throw new NotFoundException(nameof(PayrollPeriod), periodId);
        var records = await db.PayrollRecords.Include(r => r.Employee)
            .Where(r => r.PayrollPeriodId == periodId && r.Status == PayrollStatus.CALCULATED).ToListAsync(ct);
        var approver = currentUser.RequireUserId();
        var approved = 0;
        foreach (var r in records)
        {
            if (r.Employee!.UserId == approver) continue; // nobody approves their own payroll
            r.Approve(approver, r.Employee.UserId, NowUtc);
            await notifications.NotifyEmployeeAsync(r.EmployeeId, NotificationType.PayrollApproved, "Payslip available",
                $"Your payslip for {period.Name} has been approved.", nameof(PayrollRecord), r.Id, true, ct);
            approved++;
        }
        audit.Record("payroll.period_approved", nameof(PayrollPeriod), periodId, new { approved });
        await db.SaveWithConflictCheckAsync("Payroll records were modified concurrently.", ct);
        return approved;
    }

    public async Task<PayrollRecordDto> MarkPaidAsync(Guid id, MarkPaidRequest request, CancellationToken ct)
    {
        var record = await db.PayrollRecords.Include(r => r.PayrollPeriod).FirstOrDefaultAsync(r => r.Id == id, ct)
                     ?? throw new NotFoundException(nameof(PayrollRecord), id);
        // Simulated payment: no money moves; a reference is generated if none is supplied.
        var reference = string.IsNullOrWhiteSpace(request.PaymentReference)
            ? $"SIM-{NowUtc:yyyyMMdd}-{id.ToString("N")[..8].ToUpperInvariant()}"
            : request.PaymentReference.Trim();
        record.MarkPaid(reference, NowUtc);

        var stillOpen = await db.PayrollRecords.AnyAsync(r => r.PayrollPeriodId == record.PayrollPeriodId && r.Id != id
            && r.Status != PayrollStatus.PAID && r.Status != PayrollStatus.CANCELLED, ct);
        if (!stillOpen) record.PayrollPeriod!.Status = PayrollPeriodStatus.Closed;

        audit.Record("payroll.marked_paid", nameof(PayrollRecord), id, new { record.EmployeeId, reference });
        await db.SaveWithConflictCheckAsync("This payroll record was already processed.", ct);
        return await GetRecordAsync(id, ct);
    }

    public async Task<PayrollRecordDto> CancelAsync(Guid id, CancelPayrollRequest request, CancellationToken ct)
    {
        var record = await db.PayrollRecords.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(PayrollRecord), id);
        record.Cancel(request.Reason);
        audit.Record("payroll.cancelled", nameof(PayrollRecord), id, new { record.EmployeeId, request.Reason });
        await db.SaveWithConflictCheckAsync("This payroll record was already processed.", ct);
        return await GetRecordAsync(id, ct);
    }

    public async Task<IReadOnlyList<PayrollRecordDto>> GetMyPayslipsAsync(CancellationToken ct)
    {
        var me = currentUser.RequireEmployeeId();
        return await db.PayrollRecords.AsNoTracking()
            .Where(r => r.EmployeeId == me && (r.Status == PayrollStatus.APPROVED || r.Status == PayrollStatus.PAID))
            .OrderByDescending(r => r.PayrollPeriod!.StartDate)
            .Select(RecordProjection)
            .ToListAsync(ct);
    }

    public async Task<PayslipDto> GetPayslipAsync(Guid recordId, CancellationToken ct)
    {
        var r = await db.PayrollRecords.AsNoTracking()
            .Include(x => x.Allowances).Include(x => x.Deductions).Include(x => x.PayrollPeriod)
            .Include(x => x.Employee!).ThenInclude(e => e.Department)
            .Include(x => x.Employee!).ThenInclude(e => e.JobPosition)
            .FirstOrDefaultAsync(x => x.Id == recordId, ct) ?? throw new NotFoundException(nameof(PayrollRecord), recordId);
        await EnsureCanReadRecordAsync(r.EmployeeId, r.Status, recordId, ct);
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == r.OrganizationId).Select(o => o.Name).FirstAsync(ct);

        static PayrollLineDto Line(PayrollLineItem l) => new(l.Name, l.Method, l.Rate, l.Amount);
        return new PayslipDto(r.Id, org, r.Employee!.FullName, r.Employee.EmployeeNumber, r.Employee.Department?.Name, r.Employee.JobPosition?.Title,
            r.PayrollPeriod!.Name, r.PayrollPeriod.StartDate, r.PayrollPeriod.EndDate, r.PayrollPeriod.PayDate, r.CurrencyCode,
            r.BasicSalary, r.Allowances.OrderBy(a => a.Name).Select(Line).ToList(), r.TotalAllowances, r.GrossSalary,
            r.Deductions.OrderBy(d => d.Name).Select(Line).ToList(), r.TotalDeductions, r.NetSalary, r.UnpaidLeaveDays,
            r.Status, r.PaidAtUtc, Disclaimer);
    }

    // ----------------------------------------------------------------- helpers

    private void EnsureCanViewSalary()
    {
        if (!currentUser.CanViewSalary()) throw new ForbiddenAccessException("You are not authorized to view salary or payroll information.");
    }

    /// <summary>Own payslips (approved/paid only) or salary-authorized users within scope. Everyone else gets 404.</summary>
    private async Task EnsureCanReadRecordAsync(Guid employeeId, PayrollStatus status, Guid recordId, CancellationToken ct)
    {
        if (employeeId == currentUser.EmployeeId && !currentUser.IsHrOrAbove())
        {
            if (status is PayrollStatus.APPROVED or PayrollStatus.PAID) return;
            throw new NotFoundException(nameof(PayrollRecord), recordId);
        }
        if (currentUser.CanViewSalary() && await scope.CanViewEmployeeAsync(employeeId, ct)) return;
        throw new NotFoundException(nameof(PayrollRecord), recordId);
    }

    private static void SetComponents(SalaryStructure structure, IEnumerable<SalaryComponentDto> components)
    {
        foreach (var c in components)
        {
            structure.Components.Add(new SalaryComponent
            {
                OrganizationId = structure.OrganizationId, SalaryStructureId = structure.Id, Name = c.Name.Trim(),
                Type = c.Type, Method = c.Method, Value = c.Value
            });
        }
    }

    private static void ValidateStructure(SalaryStructure structure)
    {
        // Dry-run the calculator so a structure whose deductions exceed gross can never be saved.
        PayrollCalculator.Calculate(new PayrollCalculationInput(structure.BasicSalary,
            structure.Components.Select(c => new PayrollComponentInput(c.Name, c.Type, c.Method, c.Value)).ToList()));
    }

    private static readonly Expression<Func<PayrollRecord, PayrollRecordDto>> RecordProjection = r => new PayrollRecordDto(
        r.Id, r.PayrollPeriodId, r.PayrollPeriod!.Name, r.EmployeeId, r.Employee!.FirstName + " " + r.Employee.LastName,
        r.Employee.EmployeeNumber, r.Employee.Department != null ? r.Employee.Department.Name : null, r.CurrencyCode,
        r.BasicSalary, r.TotalAllowances, r.GrossSalary, r.TotalDeductions, r.NetSalary, r.UnpaidLeaveDays, r.Status,
        r.CalculatedAtUtc, r.ApprovedAtUtc, r.PaidAtUtc, r.PaymentReference);
}
