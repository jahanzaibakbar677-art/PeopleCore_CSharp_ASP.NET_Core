using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Payroll;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.UnitTests.Application;

public class PayrollServiceTests : ServiceTestBase
{
    private readonly Employee _manager;
    private readonly Employee _employee;
    private readonly Employee _colleague;
    private readonly PayrollPeriod _period;

    public PayrollServiceTests()
    {
        var dept = new Department { OrganizationId = OrgA, Name = "Eng", Code = "ENG" };
        var structure = new SalaryStructure { OrganizationId = OrgA, Name = "Professional", Code = "L2", BasicSalary = 5500m };
        void Component(string n, SalaryComponentType t, CalculationMethod m, decimal v) =>
            structure.Components.Add(new SalaryComponent { OrganizationId = OrgA, SalaryStructureId = structure.Id, Name = n, Type = t, Method = m, Value = v });
        Component("Housing", SalaryComponentType.Allowance, CalculationMethod.PercentageOfBasic, 15m);
        Component("Transport", SalaryComponentType.Allowance, CalculationMethod.FixedAmount, 150m);
        Component("Tax", SalaryComponentType.Deduction, CalculationMethod.PercentageOfGross, 10m);
        Component("Pension", SalaryComponentType.Deduction, CalculationMethod.PercentageOfBasic, 5m);

        _manager = NewEmployee(OrgA, "M-1", departmentId: dept.Id);
        dept.ManagerEmployeeId = _manager.Id;
        _employee = NewEmployee(OrgA, "E-1", managerId: _manager.Id, departmentId: dept.Id);
        _colleague = NewEmployee(OrgA, "E-2", managerId: _manager.Id, departmentId: dept.Id);
        foreach (var e in new[] { _manager, _employee, _colleague }) e.SalaryStructureId = structure.Id;

        _period = new PayrollPeriod { OrganizationId = OrgA, Name = "March 2026", StartDate = new(2026, 3, 1), EndDate = new(2026, 3, 31), PayDate = new(2026, 3, 31) };

        // Two days of approved unpaid leave inside the period for the employee.
        var unpaid = new LeaveType { OrganizationId = OrgA, Name = "Unpaid", Code = "UNPAID", Category = LeaveCategory.Unpaid, IsPaid = false };
        var leave = new LeaveRequest
        {
            OrganizationId = OrgA, EmployeeId = _employee.Id, LeaveTypeId = unpaid.Id, StartDate = new(2026, 3, 9), EndDate = new(2026, 3, 10),
            Days = 2m, Status = LeaveRequestStatus.APPROVED
        };
        Seed(dept, structure, _manager, _employee, _colleague, _period, unpaid, leave);
    }

    private PayrollService Service() => new(Db, User, Scope, Audit.Object, Notifications.Object, Clock);

    private async Task<PayrollGenerationResultDto> GenerateAsHr()
    {
        AsHr(OrgA);
        var result = await Service().GenerateAsync(new GeneratePayrollRequest(_period.Id, null), default);
        Db.ChangeTracker.Clear();
        return result;
    }

    private Task<PayrollRecord> RecordFor(Employee e) =>
        Db.PayrollRecords.IgnoreQueryFilters().Include(r => r.Deductions).SingleAsync(r => r.EmployeeId == e.Id);

    [Fact]
    public async Task Generation_calculates_gross_deductions_and_net_with_unpaid_leave()
    {
        var result = await GenerateAsHr();
        Assert.Equal(3, result.Calculated);

        var r = await RecordFor(_employee);
        Assert.Equal(PayrollStatus.CALCULATED, r.Status);
        Assert.Equal(5500m, r.BasicSalary);
        Assert.Equal(975m, r.TotalAllowances);
        Assert.Equal(6475m, r.GrossSalary);
        Assert.Equal(2m, r.UnpaidLeaveDays);
        Assert.Equal(1422.50m, r.TotalDeductions); // 647.50 tax + 275 pension + 500 unpaid (5500/22×2)
        Assert.Equal(5052.50m, r.NetSalary);
        Assert.Equal(3, r.Deductions.Count);

        var colleague = await RecordFor(_colleague);
        Assert.Equal(5552.50m, colleague.NetSalary);
    }

    [Fact]
    public async Task Regeneration_never_touches_approved_records()
    {
        await GenerateAsHr();
        var record = await RecordFor(_employee);
        AsHr(OrgA);
        await Service().ApproveAsync(record.Id, default);
        Db.ChangeTracker.Clear();

        var second = await GenerateAsHr();
        Assert.Equal(1, second.SkippedLocked);
        Assert.Equal(PayrollStatus.APPROVED, (await RecordFor(_employee)).Status);
    }

    [Fact]
    public async Task Approve_then_mark_paid_sets_simulated_payment_reference()
    {
        await GenerateAsHr();
        var record = await RecordFor(_employee);
        AsHr(OrgA);
        await Service().ApproveAsync(record.Id, default);
        var paid = await Service().MarkPaidAsync(record.Id, new MarkPaidRequest(null), default);
        Assert.Equal(PayrollStatus.PAID, paid.Status);
        Assert.StartsWith("SIM-", paid.PaymentReference);
    }

    [Fact]
    public async Task Employee_sees_own_payslip_only_after_approval()
    {
        await GenerateAsHr();
        var record = await RecordFor(_employee);

        AsEmployee(OrgA, _employee);
        Assert.Empty(await Service().GetMyPayslipsAsync(default));
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetPayslipAsync(record.Id, default)); // still CALCULATED

        AsHr(OrgA);
        await Service().ApproveAsync(record.Id, default);
        Db.ChangeTracker.Clear();

        AsEmployee(OrgA, _employee);
        Assert.Single(await Service().GetMyPayslipsAsync(default));
        var payslip = await Service().GetPayslipAsync(record.Id, default);
        Assert.Equal(5052.50m, payslip.NetSalary);
        Assert.Contains("Educational", payslip.Disclaimer);
    }

    [Fact]
    public async Task Employee_cannot_access_another_employees_payslip()
    {
        await GenerateAsHr();
        var colleagueRecord = await RecordFor(_colleague);
        AsEmployee(OrgA, _employee);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetRecordAsync(colleagueRecord.Id, default));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Service().ListRecordsAsync(new PayrollRecordQuery(), default));
    }

    [Fact]
    public async Task Manager_needs_explicit_permission_to_view_team_salaries()
    {
        await GenerateAsHr();
        var record = await RecordFor(_employee);

        AsManager(OrgA, _manager);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetRecordAsync(record.Id, default));

        User.Permissions.Add(Permissions.SalaryView);
        var visible = await Service().GetRecordAsync(record.Id, default);
        Assert.Equal(record.NetSalary, visible.NetSalary);
    }

    [Fact]
    public async Task Other_organization_cannot_read_payroll()
    {
        await GenerateAsHr();
        var record = await RecordFor(_employee);
        AsHr(OrgB);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetRecordAsync(record.Id, default));
        var page = await Service().ListRecordsAsync(new PayrollRecordQuery(), default);
        Assert.Empty(page.Items);
    }
}
