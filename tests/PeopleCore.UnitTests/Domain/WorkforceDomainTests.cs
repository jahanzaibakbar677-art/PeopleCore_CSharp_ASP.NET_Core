using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.UnitTests.Domain;

public class AttendanceDomainTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateOnly Day = TestData.Today;
    private static DateTime At(int h, int m) => Day.ToDateTime(new TimeOnly(h, m), DateTimeKind.Utc);

    [Fact]
    public void Clock_in_after_grace_period_is_marked_late()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 25), Day, new TimeOnly(9, 25), TestData.Settings(), null);
        Assert.True(record.IsLate);
        Assert.Equal(AttendanceStatus.Late, record.Status);
    }

    [Fact]
    public void Clock_in_within_grace_period_is_on_time()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 5), Day, new TimeOnly(9, 5), TestData.Settings(), null);
        Assert.False(record.IsLate);
        Assert.Equal(AttendanceStatus.Present, record.Status);
        Assert.True(record.IsOpen);
    }

    [Fact]
    public void Clock_out_computes_total_hours_with_two_decimals()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 0), Day, new TimeOnly(9, 0), TestData.Settings(), null);
        record.ClockOut(At(17, 20), new TimeOnly(17, 20), TestData.Settings(), null);
        Assert.Equal(8.33m, record.TotalHours);
        Assert.False(record.IsOpen);
        Assert.False(record.IsEarlyDeparture);
    }

    [Fact]
    public void Early_departure_is_tracked()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 30), Day, new TimeOnly(9, 30), TestData.Settings(), null);
        record.ClockOut(At(15, 0), new TimeOnly(15, 0), TestData.Settings(), null);
        Assert.True(record.IsEarlyDeparture);
        Assert.Equal(AttendanceStatus.LateAndEarlyDeparture, record.Status);
    }

    [Fact]
    public void Clock_out_without_active_clock_in_is_rejected()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 0), Day, new TimeOnly(9, 0), TestData.Settings(), null);
        record.ClockOut(At(17, 0), new TimeOnly(17, 0), TestData.Settings(), null);
        var ex = Assert.Throws<DomainException>(() => record.ClockOut(At(18, 0), new TimeOnly(18, 0), TestData.Settings(), null));
        Assert.Equal("no_active_clock_in", ex.Code);
    }

    [Fact]
    public void Clock_out_before_clock_in_is_an_invalid_time_range()
    {
        var record = AttendanceRecord.ClockIn(TestData.Employee(Org), At(9, 0), Day, new TimeOnly(9, 0), TestData.Settings(), null);
        var ex = Assert.Throws<DomainException>(() => record.ClockOut(At(8, 0), new TimeOnly(8, 0), TestData.Settings(), null));
        Assert.Equal("invalid_time_range", ex.Code);
    }

    [Fact]
    public void Correction_cannot_exceed_24_hours()
    {
        var record = new AttendanceRecord();
        Assert.Throws<DomainException>(() => record.ApplyCorrection(At(9, 0), At(9, 0).AddHours(25), new(9, 0), new(10, 0), TestData.Settings()));
    }

    [Fact]
    public void Former_employee_cannot_clock_in() =>
        Assert.Throws<DomainException>(() => AttendanceRecord.ClockIn(TestData.Employee(Org, status: EmploymentStatus.Resigned),
            At(9, 0), Day, new TimeOnly(9, 0), TestData.Settings(), null));
}

public class EmployeeDomainTests
{
    private static readonly Guid Org = Guid.NewGuid();

    [Fact]
    public void Status_change_is_recorded_in_employment_history()
    {
        var e = TestData.Employee(Org);
        var history = e.ChangeStatus(EmploymentStatus.OnLeave, TestData.Today, "Medical", Guid.NewGuid());
        Assert.Equal(EmploymentStatus.OnLeave, e.Status);
        Assert.Equal("Active", history.FromValue);
        Assert.Equal("OnLeave", history.ToValue);
        Assert.Contains(history, e.History);
    }

    [Fact]
    public void Terminal_statuses_cannot_change()
    {
        var e = TestData.Employee(Org);
        e.ChangeStatus(EmploymentStatus.Resigned, TestData.Today, null, null);
        Assert.Equal(TestData.Today, e.ExitDate);
        Assert.False(e.IsCurrent);
        Assert.Throws<InvalidStatusTransitionException>(() => e.ChangeStatus(EmploymentStatus.Active, TestData.Today, null, null));
    }

    [Fact]
    public void Employee_cannot_manage_themselves()
    {
        var e = TestData.Employee(Org);
        Assert.Throws<DomainException>(() => e.EnsureNotSelfManaged(e.Id));
    }
}

public class LifecycleDomainTests
{
    [Fact]
    public void Completing_all_onboarding_tasks_completes_the_record()
    {
        var record = new OnboardingRecord { OrganizationId = Guid.NewGuid(), DueDate = TestData.Today.AddDays(7) };
        var a = record.AddTask("A", null);
        var b = record.AddTask("B", null);
        Assert.False(record.CompleteTask(a.Id, Guid.NewGuid(), DateTime.UtcNow, null));
        Assert.Equal(OnboardingStatus.InProgress, record.Status);
        Assert.True(record.CompleteTask(b.Id, Guid.NewGuid(), DateTime.UtcNow, null));
        Assert.Equal(OnboardingStatus.Completed, record.Status);
        Assert.NotNull(record.CompletedAtUtc);
    }

    [Fact]
    public void Task_cannot_be_completed_twice()
    {
        var record = new OnboardingRecord();
        var a = record.AddTask("A", TestData.Today);
        record.AddTask("B", TestData.Today);
        record.CompleteTask(a.Id, Guid.NewGuid(), DateTime.UtcNow, null);
        Assert.Throws<DomainException>(() => record.CompleteTask(a.Id, Guid.NewGuid(), DateTime.UtcNow, null));
    }

    [Fact]
    public void Offboarding_cannot_complete_with_pending_tasks()
    {
        var record = new OffboardingRecord();
        record.Tasks.Add(new OffboardingTask { Title = "Return laptop" });
        Assert.Throws<DomainException>(() => record.Complete(DateTime.UtcNow));
    }
}

public class PerformanceAndPolicyDomainTests
{
    private static readonly Guid Org = Guid.NewGuid();

    [Fact]
    public void Review_workflow_self_then_manager_then_approval()
    {
        var reviewer = Guid.NewGuid();
        var review = new PerformanceReview { OrganizationId = Org, EmployeeId = Guid.NewGuid(), ReviewerEmployeeId = reviewer };
        review.SubmitSelfAssessment(new Dictionary<string, int> { ["Teamwork"] = 4 }, "self", DateTime.UtcNow);
        Assert.Equal(PerformanceReviewStatus.SelfAssessmentSubmitted, review.Status);
        Assert.False(review.IsVisibleToEmployee);

        review.SubmitManagerReview(reviewer, new Dictionary<string, int> { ["Teamwork"] = 4, ["Leadership"] = 5 }, "great", DateTime.UtcNow);
        Assert.Equal(4.5m, review.OverallRating);

        review.Approve(Guid.NewGuid(), DateTime.UtcNow);
        Assert.True(review.IsVisibleToEmployee);
    }

    [Fact]
    public void Only_assigned_reviewer_can_submit_manager_review()
    {
        var review = new PerformanceReview { ReviewerEmployeeId = Guid.NewGuid() };
        Assert.Throws<DomainException>(() => review.SubmitManagerReview(Guid.NewGuid(), new Dictionary<string, int> { ["Teamwork"] = 3 }, null, DateTime.UtcNow));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Scores_must_be_between_one_and_five(int score)
    {
        var review = new PerformanceReview();
        Assert.Throws<DomainException>(() => review.SubmitSelfAssessment(new Dictionary<string, int> { ["Teamwork"] = score }, null, DateTime.UtcNow));
    }

    [Fact]
    public void Unknown_category_is_rejected()
    {
        var review = new PerformanceReview();
        Assert.Throws<DomainException>(() => review.SubmitSelfAssessment(new Dictionary<string, int> { ["Charisma"] = 3 }, null, DateTime.UtcNow));
    }

    [Fact]
    public void Draft_policy_cannot_be_acknowledged()
    {
        var policy = new CompanyPolicy { OrganizationId = Org };
        Assert.Throws<DomainException>(() => policy.Acknowledge(TestData.Employee(Org), DateTime.UtcNow, false));
    }

    [Fact]
    public void Editing_published_policy_creates_new_version_requiring_new_acknowledgment()
    {
        var policy = new CompanyPolicy { OrganizationId = Org, Title = "Conduct", Content = "v1" };
        policy.Publish(DateTime.UtcNow, TestData.Today.AddDays(14));
        var ack = policy.Acknowledge(TestData.Employee(Org), DateTime.UtcNow, false);
        Assert.Equal(1, ack.PolicyVersion);

        policy.UpdateContent("Conduct", "v2", null, true);
        Assert.Equal(2, policy.Version);
        Assert.Throws<DomainException>(() => policy.Acknowledge(TestData.Employee(Org), DateTime.UtcNow, alreadyAcknowledgedCurrentVersion: true));
    }

    [Fact]
    public void Employee_from_another_organization_cannot_acknowledge()
    {
        var policy = new CompanyPolicy { OrganizationId = Org };
        policy.Publish(DateTime.UtcNow, null);
        Assert.Throws<DomainException>(() => policy.Acknowledge(TestData.Employee(Guid.NewGuid()), DateTime.UtcNow, false));
    }

    [Fact]
    public void Payroll_record_follows_draft_calculated_approved_paid()
    {
        var record = new PayrollRecord { OrganizationId = Org };
        Assert.Throws<InvalidStatusTransitionException>(() => record.Approve(Guid.NewGuid(), null, DateTime.UtcNow));
        record.ApplyCalculation(PeopleCore.Domain.Services.PayrollCalculator.Calculate(new(1000m, [])), DateTime.UtcNow);
        Assert.Equal(PayrollStatus.CALCULATED, record.Status);
        record.Approve(Guid.NewGuid(), null, DateTime.UtcNow);
        record.MarkPaid("REF-1", DateTime.UtcNow);
        Assert.Equal(PayrollStatus.PAID, record.Status);
        Assert.Throws<InvalidStatusTransitionException>(() => record.Cancel("too late"));
        Assert.Throws<InvalidStatusTransitionException>(() => record.MarkPaid("REF-2", DateTime.UtcNow));
    }

    [Fact]
    public void Payroll_approver_cannot_approve_own_record()
    {
        var me = Guid.NewGuid();
        var record = new PayrollRecord();
        record.ApplyCalculation(PeopleCore.Domain.Services.PayrollCalculator.Calculate(new(1000m, [])), DateTime.UtcNow);
        Assert.Throws<DomainException>(() => record.Approve(me, me, DateTime.UtcNow));
    }
}
