using Microsoft.EntityFrameworkCore;
using Moq;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Features.Leave;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.UnitTests.Application;

public class LeaveServiceTests : ServiceTestBase
{
    private readonly Department _eng;
    private readonly Department _sales;
    private readonly Employee _manager;
    private readonly Employee _employee;
    private readonly Employee _otherManager;
    private readonly LeaveType _annual;
    private readonly DateOnly _monday = TestData.NextMonday(TestData.Today);

    public LeaveServiceTests()
    {
        _eng = new Department { OrganizationId = OrgA, Name = "Engineering", Code = "ENG" };
        _sales = new Department { OrganizationId = OrgA, Name = "Sales", Code = "SAL" };
        _manager = NewEmployee(OrgA, "M-1", departmentId: _eng.Id);
        _otherManager = NewEmployee(OrgA, "M-2", departmentId: _sales.Id);
        _employee = NewEmployee(OrgA, "E-1", managerId: _manager.Id, departmentId: _eng.Id);
        _eng.ManagerEmployeeId = _manager.Id;
        _sales.ManagerEmployeeId = _otherManager.Id;
        (_annual, _) = TestData.AnnualLeave(OrgA, allocation: 5m);
        Seed(_eng, _sales, _manager, _otherManager, _employee, _annual);
    }

    private LeaveService Service() => new(Db, User, Scope, Audit.Object, Notifications.Object, Cache, Clock);

    private async Task<LeaveRequestDto> SubmitAsEmployee(DateOnly start, DateOnly end)
    {
        AsEmployee(OrgA, _employee);
        return await Service().SubmitAsync(new CreateLeaveRequestRequest(_annual.Id, start, end, "Family trip"), default);
    }

    private async Task<LeaveBalance> BalanceAsync() =>
        await Db.LeaveBalances.AsNoTracking().IgnoreQueryFilters().SingleAsync(b => b.EmployeeId == _employee.Id && b.LeaveTypeId == _annual.Id);

    [Fact]
    public async Task Submitting_reserves_days_as_pending()
    {
        var request = await SubmitAsEmployee(_monday, _monday.AddDays(1));

        Assert.Equal(LeaveRequestStatus.PENDING, request.Status);
        Assert.Equal(2m, request.Days);
        var balance = await BalanceAsync();
        Assert.Equal(2m, balance.PendingDays);
        Assert.Equal(0m, balance.UsedDays);
        Notifications.Verify(n => n.NotifyEmployeeAsync(_manager.Id, NotificationType.LeaveSubmitted, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_above_available_balance_is_rejected_and_nothing_is_saved()
    {
        var ex = await Assert.ThrowsAsync<DomainException>(() => SubmitAsEmployee(_monday, _monday.AddDays(7))); // 6 working days > 5
        Assert.Equal("insufficient_leave_balance", ex.Code);
        Assert.False(await Db.LeaveRequests.IgnoreQueryFilters().AnyAsync());
    }

    [Fact]
    public async Task Overlapping_requests_are_detected()
    {
        await SubmitAsEmployee(_monday, _monday.AddDays(1));
        var ex = await Assert.ThrowsAsync<DomainException>(() => SubmitAsEmployee(_monday.AddDays(1), _monday.AddDays(2)));
        Assert.Equal("overlapping_leave", ex.Code);
    }

    [Fact]
    public async Task Approval_moves_pending_days_to_used()
    {
        var request = await SubmitAsEmployee(_monday, _monday.AddDays(1));
        AsManager(OrgA, _manager);

        var approved = await Service().ApproveAsync(request.Id, new LeaveDecisionRequest("Enjoy"), default);

        Assert.Equal(LeaveRequestStatus.APPROVED, approved.Status);
        var balance = await BalanceAsync();
        Assert.Equal(0m, balance.PendingDays);
        Assert.Equal(2m, balance.UsedDays);
        Assert.Equal(3m, balance.AvailableDays);
        Audit.Verify(a => a.Record("leave.approved", nameof(LeaveRequest), request.Id, It.IsAny<object?>(), It.IsAny<Guid?>()), Times.Once);
    }

    [Fact]
    public async Task Duplicate_approval_is_prevented()
    {
        var request = await SubmitAsEmployee(_monday, _monday);
        AsManager(OrgA, _manager);
        await Service().ApproveAsync(request.Id, new LeaveDecisionRequest(null), default);
        Db.ChangeTracker.Clear();

        var ex = await Assert.ThrowsAsync<DomainException>(() => Service().ApproveAsync(request.Id, new LeaveDecisionRequest(null), default));
        Assert.Equal("leave_already_reviewed", ex.Code);
        Assert.Equal(1m, (await BalanceAsync()).UsedDays); // not deducted twice
    }

    [Fact]
    public async Task Rejection_releases_reserved_days_without_deducting()
    {
        var request = await SubmitAsEmployee(_monday, _monday.AddDays(2));
        AsManager(OrgA, _manager);

        await Service().RejectAsync(request.Id, new LeaveDecisionRequest("Release deadline"), default);

        var balance = await BalanceAsync();
        Assert.Equal(0m, balance.PendingDays);
        Assert.Equal(0m, balance.UsedDays);
        Assert.Equal(5m, balance.AvailableDays);
    }

    [Fact]
    public async Task Cancelling_approved_future_leave_restores_the_balance()
    {
        var request = await SubmitAsEmployee(_monday, _monday.AddDays(1));
        AsManager(OrgA, _manager);
        await Service().ApproveAsync(request.Id, new LeaveDecisionRequest(null), default);
        Db.ChangeTracker.Clear();

        AsEmployee(OrgA, _employee);
        var cancelled = await Service().CancelAsync(request.Id, new CancelLeaveRequest("Plans changed"), default);

        Assert.Equal(LeaveRequestStatus.CANCELLED, cancelled.Status);
        var balance = await BalanceAsync();
        Assert.Equal(0m, balance.UsedDays);
        Assert.Equal(5m, balance.AvailableDays);
    }

    [Fact]
    public async Task Manager_cannot_approve_outside_their_department()
    {
        var request = await SubmitAsEmployee(_monday, _monday);
        AsManager(OrgA, _otherManager);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().ApproveAsync(request.Id, new LeaveDecisionRequest(null), default));
        Assert.Equal(1m, (await BalanceAsync()).PendingDays);
    }

    [Fact]
    public async Task Manager_cannot_approve_their_own_request()
    {
        AsManager(OrgA, _manager);
        var own = await Service().SubmitAsync(new CreateLeaveRequestRequest(_annual.Id, _monday, _monday, null), default);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Service().ApproveAsync(own.Id, new LeaveDecisionRequest(null), default));
        Assert.Equal("self_approval", ex.Code);
    }

    [Fact]
    public async Task Hr_of_another_organization_cannot_see_or_approve_the_request()
    {
        var request = await SubmitAsEmployee(_monday, _monday);
        AsHr(OrgB);
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetRequestAsync(request.Id, default));
        await Assert.ThrowsAsync<NotFoundException>(() => Service().ApproveAsync(request.Id, new LeaveDecisionRequest(null), default));
    }

    [Fact]
    public async Task Employee_only_sees_own_requests()
    {
        await SubmitAsEmployee(_monday, _monday);
        AsManager(OrgA, _manager);
        await Service().SubmitAsync(new CreateLeaveRequestRequest(_annual.Id, _monday.AddDays(7), _monday.AddDays(7), null), default);

        AsEmployee(OrgA, _employee);
        var page = await Service().ListRequestsAsync(new LeaveRequestQuery(), default);
        Assert.All(page.Items, r => Assert.Equal(_employee.Id, r.EmployeeId));
        Assert.Single(page.Items);
    }
}
