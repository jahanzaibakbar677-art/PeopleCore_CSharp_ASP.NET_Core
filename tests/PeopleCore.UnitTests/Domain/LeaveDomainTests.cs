using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.UnitTests.Domain;

public class LeaveDomainTests
{
    private static readonly Guid Org = Guid.NewGuid();

    [Fact]
    public void DateRange_counts_only_weekdays()
    {
        var monday = TestData.NextMonday(TestData.Today);
        Assert.Equal(5, new DateRange(monday, monday.AddDays(6)).CountWorkingDays()); // Mon..Sun
        Assert.Equal(0, new DateRange(monday.AddDays(5), monday.AddDays(6)).CountWorkingDays()); // Sat..Sun
    }

    [Fact]
    public void DateRange_detects_overlap_inclusively()
    {
        var d = TestData.Today;
        Assert.True(new DateRange(d, d.AddDays(3)).Overlaps(new DateRange(d.AddDays(3), d.AddDays(5))));
        Assert.False(new DateRange(d, d.AddDays(2)).Overlaps(new DateRange(d.AddDays(3), d.AddDays(5))));
    }

    [Fact]
    public void Balance_reserve_confirm_release_restore_keep_buckets_consistent()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        var b = new LeaveBalance { AllocatedDays = 20m, CarriedOverDays = 2m };

        b.Reserve(5m, policy);
        Assert.Equal(5m, b.PendingDays);
        Assert.Equal(17m, b.AvailableDays);

        b.ConfirmReserved(5m); // approval
        Assert.Equal(0m, b.PendingDays);
        Assert.Equal(5m, b.UsedDays);
        Assert.Equal(17m, b.AvailableDays);

        b.Reserve(3m, policy);
        b.ReleaseReserved(3m); // rejection does not deduct
        Assert.Equal(17m, b.AvailableDays);

        b.RestoreUsed(5m); // cancellation of approved leave
        Assert.Equal(22m, b.AvailableDays);
    }

    [Fact]
    public void Balance_rejects_requests_above_available_days()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        var b = new LeaveBalance { AllocatedDays = 3m };
        var ex = Assert.Throws<DomainException>(() => b.Reserve(4m, policy));
        Assert.Equal("insufficient_leave_balance", ex.Code);
        Assert.Equal(0m, b.PendingDays);
    }

    [Fact]
    public void Balance_allows_configured_negative_days()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        policy.MaxNegativeBalanceDays = 2m;
        var b = new LeaveBalance { AllocatedDays = 3m };
        b.Reserve(5m, policy);
        Assert.Equal(-2m, b.AvailableDays);
        Assert.Throws<DomainException>(() => b.Reserve(1m, policy));
    }

    [Fact]
    public void Unenforced_policy_tracks_usage_without_limiting()
    {
        var (_, policy) = TestData.AnnualLeave(Org, allocation: 0m);
        policy.EnforceBalance = false;
        var b = new LeaveBalance();
        b.Reserve(10m, policy);
        Assert.Equal(10m, b.PendingDays);
    }

    [Fact]
    public void Create_request_charges_working_days_only()
    {
        var (type, policy) = TestData.AnnualLeave(Org);
        var monday = TestData.NextMonday(TestData.Today);
        var request = LeaveRequest.Create(TestData.Employee(Org), type, policy, monday, monday.AddDays(6), "trip", TestData.Today);
        Assert.Equal(5m, request.Days);
        Assert.Equal(LeaveRequestStatus.PENDING, request.Status);
    }

    [Fact]
    public void Create_request_enforces_notice_period()
    {
        var (type, policy) = TestData.AnnualLeave(Org, notice: 7);
        var ex = Assert.Throws<DomainException>(() =>
            LeaveRequest.Create(TestData.Employee(Org), type, policy, TestData.Today.AddDays(1), TestData.Today.AddDays(2), null, TestData.Today));
        Assert.Equal("insufficient_notice", ex.Code);
    }

    [Fact]
    public void Create_request_cannot_span_two_years()
    {
        var (type, policy) = TestData.AnnualLeave(Org);
        Assert.Throws<DomainException>(() => LeaveRequest.Create(TestData.Employee(Org), type, policy,
            new DateOnly(2026, 12, 30), new DateOnly(2027, 1, 4), null, TestData.Today));
    }

    [Fact]
    public void Former_employee_cannot_request_leave()
    {
        var (type, policy) = TestData.AnnualLeave(Org);
        var monday = TestData.NextMonday(TestData.Today);
        Assert.Throws<DomainException>(() => LeaveRequest.Create(TestData.Employee(Org, status: EmploymentStatus.Terminated),
            type, policy, monday, monday, null, TestData.Today));
    }

    private static LeaveRequest Pending(out Employee employee)
    {
        var (type, policy) = TestData.AnnualLeave(Org);
        employee = TestData.Employee(Org);
        var monday = TestData.NextMonday(TestData.Today);
        return LeaveRequest.Create(employee, type, policy, monday, monday.AddDays(1), null, TestData.Today);
    }

    [Fact]
    public void Employee_cannot_approve_own_request()
    {
        var request = Pending(out var employee);
        var ex = Assert.Throws<DomainException>(() => request.Approve(employee.Id, Guid.NewGuid(), DateTime.UtcNow, null));
        Assert.Equal("self_approval", ex.Code);
    }

    [Fact]
    public void Request_cannot_be_approved_twice()
    {
        var request = Pending(out _);
        request.Approve(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, null);
        var ex = Assert.Throws<DomainException>(() => request.Approve(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, null));
        Assert.Equal("leave_already_reviewed", ex.Code);
    }

    [Fact]
    public void Rejection_requires_a_reason()
    {
        var request = Pending(out _);
        Assert.Throws<DomainException>(() => request.Reject(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, " "));
        request.Reject(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, "Coverage needed");
        Assert.Equal(LeaveRequestStatus.REJECTED, request.Status);
    }

    [Fact]
    public void Cancel_returns_previous_status_for_balance_restoration()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        var pending = Pending(out _);
        Assert.Equal(LeaveRequestStatus.PENDING, pending.Cancel(policy, TestData.Today, DateTime.UtcNow, null));

        var approved = Pending(out _);
        approved.Approve(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, null);
        Assert.Equal(LeaveRequestStatus.APPROVED, approved.Cancel(policy, TestData.Today, DateTime.UtcNow, "plans changed"));
        Assert.Equal(LeaveRequestStatus.CANCELLED, approved.Status);
    }

    [Fact]
    public void Approved_leave_cannot_be_cancelled_after_it_started()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        var approved = Pending(out _);
        approved.Approve(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, null);
        var ex = Assert.Throws<DomainException>(() => approved.Cancel(policy, approved.StartDate, DateTime.UtcNow, null));
        Assert.Equal("leave_already_started", ex.Code);
    }

    [Fact]
    public void Rejected_request_cannot_be_cancelled()
    {
        var (_, policy) = TestData.AnnualLeave(Org);
        var request = Pending(out _);
        request.Reject(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, "no");
        Assert.Throws<InvalidStatusTransitionException>(() => request.Cancel(policy, TestData.Today, DateTime.UtcNow, null));
    }
}
