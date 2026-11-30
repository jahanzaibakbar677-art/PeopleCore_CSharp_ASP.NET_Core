using Microsoft.EntityFrameworkCore;
using Moq;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Features.Employees;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.UnitTests.Application;

public class EmployeeServiceTests : ServiceTestBase
{
    private readonly Department _engA;
    private readonly Department _deptB;
    private readonly Employee _manager;
    private readonly Employee _employee;
    private readonly Employee _outsider;

    public EmployeeServiceTests()
    {
        _engA = new Department { OrganizationId = OrgA, Name = "Engineering", Code = "ENG" };
        _deptB = new Department { OrganizationId = OrgB, Name = "Other Org Dept", Code = "OTH" };
        var structure = new SalaryStructure { OrganizationId = OrgA, Name = "L2", Code = "L2", BasicSalary = 5000m };
        _manager = NewEmployee(OrgA, "NWD-1", departmentId: _engA.Id);
        _engA.ManagerEmployeeId = _manager.Id;
        _employee = NewEmployee(OrgA, "NWD-2", managerId: _manager.Id, departmentId: _engA.Id);
        _employee.SalaryStructureId = structure.Id;
        _outsider = NewEmployee(OrgA, "NWD-3");
        Seed(_engA, _deptB, structure, _manager, _employee, _outsider, NewEmployee(OrgB, "CTH-1"));
        Identity.Setup(i => i.CreateInvitedUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
            It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
    }

    private EmployeeService Service() => new(Db, User, Scope, Identity.Object, Audit.Object, Notifications.Object, Cache, Clock);

    private static CreateEmployeeRequest NewHire(string number, string email, Guid? departmentId = null) => new(
        number, "Jane", "Doe", email, "+1 555 0100", new DateOnly(1995, 5, 5), null, null, null, TestData.Today,
        departmentId, null, null, EmploymentType.FullTime, null);

    [Fact]
    public async Task Hr_creates_employee_with_history_onboarding_and_invitation()
    {
        AsHr(OrgA);
        var dto = await Service().CreateAsync(NewHire("NWD-100", "Jane.Doe@Test.dev", _engA.Id), default);

        Assert.Equal("NWD-100", dto.EmployeeNumber);
        Assert.Equal("jane.doe@test.dev", dto.WorkEmail); // normalized
        Assert.Equal(EmploymentStatus.Onboarding, dto.Status);
        Assert.True(await Db.EmploymentHistories.AnyAsync(h => h.EmployeeId == dto.Id && h.ChangeType == EmploymentChangeType.Hired));
        var onboarding = await Db.OnboardingRecords.Include(o => o.Tasks).SingleAsync(o => o.EmployeeId == dto.Id);
        Assert.Equal(5, onboarding.Tasks.Count);
        Identity.Verify(i => i.CreateInvitedUserAsync("jane.doe@test.dev", "Jane Doe", OrgA, dto.Id, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Duplicate_employee_number_within_organization_is_rejected()
    {
        AsHr(OrgA);
        await Assert.ThrowsAsync<ConflictException>(() => Service().CreateAsync(NewHire("NWD-2", "new@test.dev"), default));
    }

    [Fact]
    public async Task Duplicate_work_email_within_organization_is_rejected()
    {
        AsHr(OrgA);
        await Assert.ThrowsAsync<ConflictException>(() => Service().CreateAsync(NewHire("NWD-200", _employee.WorkEmail), default));
    }

    [Fact]
    public async Task Same_employee_number_is_allowed_in_another_organization()
    {
        AsHr(OrgB);
        var dto = await Service().CreateAsync(NewHire("NWD-2", "other@orgb.dev"), default);
        Assert.Equal(OrgB, dto.OrganizationId);
    }

    [Fact]
    public async Task Department_from_another_organization_is_rejected()
    {
        AsHr(OrgA);
        var ex = await Assert.ThrowsAsync<AppValidationException>(() => Service().CreateAsync(NewHire("NWD-300", "x@test.dev", _deptB.Id), default));
        Assert.Contains("departmentId", ex.Errors.Keys);
    }

    [Fact]
    public async Task Update_changes_department_and_records_history()
    {
        var sales = new Department { OrganizationId = OrgA, Name = "Sales", Code = "SAL" };
        Seed(sales);
        AsHr(OrgA);
        var request = new UpdateEmployeeRequest("Test", "NWD-2", _employee.WorkEmail, null, null, null, null, null, null, null,
            sales.Id, null, _manager.Id, EmploymentType.FullTime);

        var dto = await Service().UpdateAsync(_employee.Id, request, default);

        Assert.Equal(sales.Id, dto.DepartmentId);
        Assert.True(await Db.EmploymentHistories.AnyAsync(h => h.EmployeeId == _employee.Id && h.ChangeType == EmploymentChangeType.DepartmentChange));
    }

    [Fact]
    public async Task Deactivation_suspends_employee_and_disables_account()
    {
        AsHr(OrgA);
        await Service().DeactivateAsync(_employee.Id, default);
        var stored = await Db.Employees.SingleAsync(e => e.Id == _employee.Id);
        Assert.Equal(EmploymentStatus.Suspended, stored.Status);
        Identity.Verify(i => i.SetActiveAsync(_employee.UserId!.Value, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Employee_cannot_view_another_employee()
    {
        AsEmployee(OrgA, _employee);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetAsync(_outsider.Id, default));
    }

    [Fact]
    public async Task Employee_sees_own_salary_but_manager_does_not()
    {
        AsEmployee(OrgA, _employee);
        var self = await Service().GetAsync(_employee.Id, default);
        Assert.Equal(5000m, self.Salary?.BasicSalary);

        AsManager(OrgA, _manager);
        var asManager = await Service().GetAsync(_employee.Id, default);
        Assert.Null(asManager.Salary);
        Assert.Null(asManager.DateOfBirth); // private data hidden from managers
    }

    [Fact]
    public async Task Manager_list_is_limited_to_their_team()
    {
        AsManager(OrgA, _manager);
        var page = await Service().ListAsync(new EmployeeQuery(), default);
        Assert.DoesNotContain(page.Items, e => e.Id == _outsider.Id);
        Assert.Contains(page.Items, e => e.Id == _employee.Id);
    }

    [Fact]
    public async Task Hr_list_never_contains_other_organizations()
    {
        AsHr(OrgB);
        var page = await Service().ListAsync(new EmployeeQuery { PageSize = 100 }, default);
        Assert.Single(page.Items);
        Assert.All(page.Items, e => Assert.StartsWith("CTH", e.EmployeeNumber));
    }

    [Fact]
    public async Task Search_filter_and_paging_work_together()
    {
        AsHr(OrgA);
        var page = await Service().ListAsync(new EmployeeQuery { Search = "NWD", DepartmentId = _engA.Id, PageSize = 1, SortBy = "employeeNumber" }, default);
        Assert.Equal(2, page.TotalCount);
        Assert.Single(page.Items);
        Assert.Equal("NWD-1", page.Items[0].EmployeeNumber);
        Assert.True(page.HasNextPage);
    }
}
