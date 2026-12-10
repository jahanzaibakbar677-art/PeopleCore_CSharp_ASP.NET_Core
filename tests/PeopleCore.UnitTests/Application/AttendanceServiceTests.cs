using Microsoft.EntityFrameworkCore;
using Moq;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Features.Attendance;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.UnitTests.Application;

public class AttendanceServiceTests : ServiceTestBase
{
    private readonly Employee _manager;
    private readonly Employee _employee;
    private readonly Employee _colleague;

    public AttendanceServiceTests()
    {
        var dept = new Department { OrganizationId = OrgA, Name = "Ops", Code = "OPS" };
        _manager = NewEmployee(OrgA, "M-1", departmentId: dept.Id);
        dept.ManagerEmployeeId = _manager.Id;
        _employee = NewEmployee(OrgA, "E-1", managerId: _manager.Id, departmentId: dept.Id);
        _colleague = NewEmployee(OrgA, "E-2", managerId: _manager.Id, departmentId: dept.Id);
        Seed(dept, _manager, _employee, _colleague);
    }

    private AttendanceService Service() => new(Db, User, Scope, Audit.Object, Notifications.Object, Clock);

    [Fact]
    public async Task Clock_in_then_clock_out_calculates_working_hours()
    {
        AsEmployee(OrgA, _employee);
        Clock.Now = TestData.Today.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
        var opened = await Service().ClockInAsync(new ClockRequest(null), default);
        Assert.Null(opened.ClockOutUtc);

        Clock.Now = TestData.Today.ToDateTime(new TimeOnly(17, 30), DateTimeKind.Utc);
        var closed = await Service().ClockOutAsync(new ClockRequest("done"), default);

        Assert.Equal(8.5m, closed.TotalHours);
        Assert.False(closed.IsLate);
    }

    [Fact]
    public async Task Duplicate_active_clock_in_is_prevented()
    {
        AsEmployee(OrgA, _employee);
        await Service().ClockInAsync(new ClockRequest(null), default);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Service().ClockInAsync(new ClockRequest(null), default));
        Assert.Equal("already_clocked_in", ex.Code);
    }

    [Fact]
    public async Task Clock_out_without_clock_in_is_rejected()
    {
        AsEmployee(OrgA, _employee);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Service().ClockOutAsync(new ClockRequest(null), default));
        Assert.Equal("no_active_clock_in", ex.Code);
    }

    [Fact]
    public async Task Employee_cannot_review_a_colleagues_correction()
    {
        AsEmployee(OrgA, _employee);
        var correction = await Service().RequestCorrectionAsync(
            new CreateCorrectionRequest(TestData.Today.AddDays(-1), new TimeOnly(9, 0), new TimeOnly(17, 0), "Forgot to clock in"), default);

        AsEmployee(OrgA, _colleague);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            Service().ReviewCorrectionAsync(correction.Id, new ReviewCorrectionRequest(true, null), default));
    }

    [Fact]
    public async Task Employee_cannot_review_their_own_correction_even_as_manager()
    {
        AsManager(OrgA, _manager);
        var own = await Service().RequestCorrectionAsync(
            new CreateCorrectionRequest(TestData.Today.AddDays(-1), new TimeOnly(9, 0), new TimeOnly(17, 0), "Badge reader down"), default);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Service().ReviewCorrectionAsync(own.Id, new ReviewCorrectionRequest(true, null), default));
    }

    [Fact]
    public async Task Manager_approval_applies_the_correction_and_is_audited()
    {
        var day = TestData.Today.AddDays(-1);
        AsEmployee(OrgA, _employee);
        var correction = await Service().RequestCorrectionAsync(new CreateCorrectionRequest(day, new TimeOnly(9, 0), new TimeOnly(17, 0), "Forgot"), default);

        AsManager(OrgA, _manager);
        await Service().ReviewCorrectionAsync(correction.Id, new ReviewCorrectionRequest(true, "ok"), default);

        var record = await Db.AttendanceRecords.IgnoreQueryFilters().SingleAsync(a => a.EmployeeId == _employee.Id && a.WorkDate == day);
        Assert.Equal(8m, record.TotalHours);
        Assert.True(record.IsAdjusted);
        Audit.Verify(a => a.Record("attendance.correction_approved", nameof(AttendanceCorrection), correction.Id, It.IsAny<object?>(), It.IsAny<Guid?>()), Times.Once);
    }

    [Fact]
    public async Task Hr_adjustment_is_recorded_in_the_audit_log()
    {
        AsHr(OrgA);
        await Service().AdjustAsync(new AdjustAttendanceRequest(_employee.Id, TestData.Today.AddDays(-2), new TimeOnly(8, 30), new TimeOnly(16, 30), "Data fix"), default);
        Audit.Verify(a => a.Record("attendance.adjusted", nameof(AttendanceRecord), It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<Guid?>()), Times.Once);
        Assert.True(await Db.AttendanceCorrections.AnyAsync(c => c.IsAdministrativeAdjustment && c.EmployeeId == _employee.Id));
    }

    [Fact]
    public async Task Invalid_correction_time_range_is_rejected()
    {
        AsHr(OrgA);
        await Assert.ThrowsAsync<DomainException>(() => Service().AdjustAsync(
            new AdjustAttendanceRequest(_employee.Id, TestData.Today.AddDays(-2), new TimeOnly(17, 0), new TimeOnly(9, 0), "bad"), default));
    }

    // "Today" is Wednesday 4 March 2026, so the working days elapsed in the month are the 2nd, 3rd and 4th.
    [Theory]
    [InlineData(16, 17, 2, 3)] // leave later in the month must not hide absences that already happened
    [InlineData(2, 3, 2, 1)]   // leave already taken explains those days
    [InlineData(4, 5, 2, 2)]   // only the elapsed part of an ongoing leave counts
    public async Task Monthly_summary_offsets_absences_only_with_leave_up_to_today(
        int firstDay, int lastDay, int expectedLeaveDays, int expectedAbsentDays)
    {
        var (type, _) = TestData.AnnualLeave(OrgA);
        Seed(type, new LeaveRequest
        {
            OrganizationId = OrgA, EmployeeId = _employee.Id, LeaveTypeId = type.Id,
            StartDate = new DateOnly(2026, 3, firstDay), EndDate = new DateOnly(2026, 3, lastDay),
            Days = 2, Status = LeaveRequestStatus.APPROVED
        });
        AsHr(OrgA);

        var summary = await Service().GetMonthlySummaryAsync(2026, 3, _employee.Id, default);

        var row = Assert.Single(summary.Employees);
        Assert.Equal(3, row.WorkingDays);
        Assert.Equal(expectedLeaveDays, row.LeaveDays);
        Assert.Equal(expectedAbsentDays, row.AbsentDays);
    }

    [Fact]
    public async Task Hr_of_another_organization_cannot_adjust_attendance()
    {
        AsHr(OrgB);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().AdjustAsync(
            new AdjustAttendanceRequest(_employee.Id, TestData.Today.AddDays(-2), new TimeOnly(9, 0), new TimeOnly(17, 0), "x"), default));
    }
}
