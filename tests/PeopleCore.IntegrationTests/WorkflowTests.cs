using System.Net;
using System.Text.Json;
using PeopleCore.Infrastructure.Persistence.Seed;
using PeopleCore.IntegrationTests.Infrastructure;

namespace PeopleCore.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AttendanceTests(PeopleCoreApiFactory factory)
{
    [Fact]
    public async Task Clock_in_and_out_with_duplicate_and_invalid_operations_rejected()
    {
        var liam = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee2);

        var opened = await liam.PostJsonAsync("/api/v1/attendance/clock-in", new { notes = "Office" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, opened.GetProperty("clockOutUtc").ValueKind);

        var duplicate = await liam.PostJsonAsync("/api/v1/attendance/clock-in").ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("already_clocked_in", duplicate.GetProperty("code").GetString());

        var closed = await liam.PostJsonAsync("/api/v1/attendance/clock-out").ExpectAsync(HttpStatusCode.OK);
        Assert.True(closed.GetProperty("totalHours").GetDecimal() >= 0m);

        var noOpen = await liam.PostJsonAsync("/api/v1/attendance/clock-out").ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("no_active_clock_in", noOpen.GetProperty("code").GetString());

        var mine = await liam.GetJsonAsync("/api/v1/attendance/me?pageSize=50");
        Assert.True(mine.GetProperty("totalCount").GetInt32() >= 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await liam.GetAsync("/api/v1/attendance")).StatusCode);
    }

    [Fact]
    public async Task Correction_requires_authorized_reviewer_and_is_audited()
    {
        var day = DateTime.UtcNow.Date.AddDays(-20).ToString("yyyy-MM-dd");
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var correction = await emily.PostJsonAsync("/api/v1/attendance/corrections", new
        {
            workDate = day, clockIn = "09:00:00", clockOut = "17:00:00", reason = "Forgot to clock in (integration test)"
        }).ExpectAsync(HttpStatusCode.Created);

        var liam = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee2);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await liam.PostJsonAsync($"/api/v1/attendance/corrections/{correction.Id()}/review", new { approve = true })).StatusCode);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        var reviewed = await manager.PostJsonAsync($"/api/v1/attendance/corrections/{correction.Id()}/review", new { approve = true, note = "OK" })
            .ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("Approved", reviewed.GetProperty("status").GetString());

        var records = await emily.GetJsonAsync($"/api/v1/attendance/me?from={day}&to={day}");
        Assert.Equal(8m, records.Items().Single().GetProperty("totalHours").GetDecimal());

        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var audit = await hr.GetJsonAsync($"/api/v1/audit-logs?action=attendance.correction_approved&entityId={correction.Id()}");
        Assert.Single(audit.Items());
    }

    [Fact]
    public async Task Hr_adjustment_and_summaries()
    {
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var emilyId = (await emily.GetJsonAsync("/api/v1/auth/me")).Id("employeeId");
        var day = DateTime.UtcNow.Date.AddDays(-21).ToString("yyyy-MM-dd");

        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        await hr.PostJsonAsync("/api/v1/attendance/adjustments", new
        {
            employeeId = emilyId, workDate = day, clockIn = "10:00:00", clockOut = "09:00:00", reason = "Invalid range"
        }).ExpectAsync(HttpStatusCode.BadRequest);
        var adjusted = await hr.PostJsonAsync("/api/v1/attendance/adjustments", new
        {
            employeeId = emilyId, workDate = day, clockIn = "08:30:00", clockOut = "17:15:00", reason = "Badge reader outage"
        }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(8.75m, adjusted.GetProperty("totalHours").GetDecimal());

        var audit = await hr.GetJsonAsync("/api/v1/audit-logs?action=attendance.adjusted");
        Assert.NotEmpty(audit.Items());

        var daily = await hr.GetJsonAsync($"/api/v1/attendance/summary/daily?date={day}");
        Assert.True(daily.GetProperty("present").GetInt32() >= 1);
        var now = DateTime.UtcNow;
        var monthly = await hr.GetJsonAsync($"/api/v1/attendance/summary/monthly?year={now.Year}&month={now.Month}");
        Assert.NotEmpty(monthly.GetProperty("employees").EnumerateArray());
    }
}

[Collection(ApiCollection.Name)]
public class LeaveTests(PeopleCoreApiFactory factory)
{
    private static readonly int NextYear = DateTime.UtcNow.Year + 1;

    private static DateOnly FirstMondayOf(int month)
    {
        var d = new DateOnly(NextYear, month, 1);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }

    private static async Task<Guid> AnnualTypeIdAsync(HttpClient client) =>
        (await client.GetJsonAsync("/api/v1/leave/types")).EnumerateArray().First(t => t.GetProperty("code").GetString() == "ANNUAL").Id();

    private static async Task<JsonElement> AnnualBalanceAsync(HttpClient client) =>
        (await client.GetJsonAsync($"/api/v1/leave/balances/me?year={NextYear}")).EnumerateArray()
            .First(b => b.GetProperty("category").GetString() == "Annual");

    [Fact]
    public async Task Full_request_approve_cancel_cycle_keeps_balances_consistent()
    {
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var annual = await AnnualTypeIdAsync(emily);
        var monday = FirstMondayOf(3);

        // Insufficient balance (30 working days > 20 allocated) — nothing is persisted.
        var tooLong = await emily.PostJsonAsync("/api/v1/leave/requests", new
        {
            leaveTypeId = annual, startDate = monday.ToString("O"), endDate = monday.AddDays(41).ToString("O"), reason = "Sabbatical"
        }).ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("insufficient_leave_balance", tooLong.GetProperty("code").GetString());

        var created = await emily.PostJsonAsync("/api/v1/leave/requests", new
        {
            leaveTypeId = annual, startDate = monday.ToString("O"), endDate = monday.AddDays(1).ToString("O"), reason = "Family visit"
        }).ExpectAsync(HttpStatusCode.Created);
        var id = created.Id();
        Assert.Equal("PENDING", created.GetProperty("status").GetString());
        Assert.Equal(2m, (await AnnualBalanceAsync(emily)).GetProperty("pendingDays").GetDecimal());

        var overlap = await emily.PostJsonAsync("/api/v1/leave/requests", new
        {
            leaveTypeId = annual, startDate = monday.AddDays(1).ToString("O"), endDate = monday.AddDays(2).ToString("O")
        }).ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("overlapping_leave", overlap.GetProperty("code").GetString());

        // Employees cannot approve (their own or anyone's).
        Assert.Equal(HttpStatusCode.Forbidden, (await emily.PostJsonAsync($"/api/v1/leave/requests/{id}/approve")).StatusCode);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        var approved = await manager.PostJsonAsync($"/api/v1/leave/requests/{id}/approve", new { note = "Approved" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("APPROVED", approved.GetProperty("status").GetString());
        var afterApproval = await AnnualBalanceAsync(emily);
        Assert.Equal(2m, afterApproval.GetProperty("usedDays").GetDecimal());
        Assert.Equal(0m, afterApproval.GetProperty("pendingDays").GetDecimal());

        var again = await manager.PostJsonAsync($"/api/v1/leave/requests/{id}/approve").ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("leave_already_reviewed", again.GetProperty("code").GetString());
        Assert.Equal(2m, (await AnnualBalanceAsync(emily)).GetProperty("usedDays").GetDecimal()); // not deducted twice

        var cancelled = await emily.PostJsonAsync($"/api/v1/leave/requests/{id}/cancel", new { reason = "Trip postponed" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        var restored = await AnnualBalanceAsync(emily);
        Assert.Equal(0m, restored.GetProperty("usedDays").GetDecimal());
        Assert.Equal(20m, restored.GetProperty("availableDays").GetDecimal());
    }

    [Fact]
    public async Task Rejection_requires_reason_and_releases_balance()
    {
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var annual = await AnnualTypeIdAsync(emily);
        var monday = FirstMondayOf(5);
        var created = await emily.PostJsonAsync("/api/v1/leave/requests", new
        {
            leaveTypeId = annual, startDate = monday.ToString("O"), endDate = monday.ToString("O")
        }).ExpectAsync(HttpStatusCode.Created);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        await manager.PostJsonAsync($"/api/v1/leave/requests/{created.Id()}/reject", new { note = "" }).ExpectAsync(HttpStatusCode.UnprocessableEntity);
        var rejected = await manager.PostJsonAsync($"/api/v1/leave/requests/{created.Id()}/reject", new { note = "Release week" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("REJECTED", rejected.GetProperty("status").GetString());
        Assert.Equal(0m, (await AnnualBalanceAsync(emily)).GetProperty("pendingDays").GetDecimal());
    }

    [Fact]
    public async Task Requests_are_invisible_outside_scope_and_tenant()
    {
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var annual = await AnnualTypeIdAsync(emily);
        var monday = FirstMondayOf(7);
        var created = await emily.PostJsonAsync("/api/v1/leave/requests", new
        {
            leaveTypeId = annual, startDate = monday.ToString("O"), endDate = monday.ToString("O")
        }).ExpectAsync(HttpStatusCode.Created);

        var liam = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee2);
        Assert.Equal(HttpStatusCode.NotFound, (await liam.GetAsync($"/api/v1/leave/requests/{created.Id()}")).StatusCode);

        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.GetAsync($"/api/v1/leave/requests/{created.Id()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.PostJsonAsync($"/api/v1/leave/requests/{created.Id()}/approve")).StatusCode);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        var queue = await manager.GetJsonAsync("/api/v1/leave/requests?status=PENDING&awaitingMyApproval=true&pageSize=100");
        Assert.Contains(queue.Items(), r => r.Id() == created.Id());
    }
}

[Collection(ApiCollection.Name)]
public class PayrollTests(PeopleCoreApiFactory factory)
{
    private static async Task<Guid> CreateAndGeneratePeriodAsync(HttpClient hr, int monthsAhead)
    {
        var now = DateTime.UtcNow;
        var start = new DateOnly(now.Year, now.Month, 1).AddMonths(monthsAhead);
        var end = start.AddMonths(1).AddDays(-1);
        var period = await hr.PostJsonAsync("/api/v1/payroll/periods", new
        {
            name = $"Integration {start:yyyy-MM}", startDate = start.ToString("O"), endDate = end.ToString("O"), payDate = end.ToString("O")
        }).ExpectAsync(HttpStatusCode.Created);
        var generated = await hr.PostJsonAsync("/api/v1/payroll/generate", new { payrollPeriodId = period.Id() }).ExpectAsync(HttpStatusCode.OK);
        Assert.True(generated.GetProperty("calculated").GetInt32() >= 10);
        return period.Id();
    }

    private static async Task<JsonElement> RecordAsync(HttpClient hr, Guid periodId, string employeeNumber) =>
        (await hr.GetJsonAsync($"/api/v1/payroll/records?payrollPeriodId={periodId}&pageSize=100")).Items()
            .First(r => r.GetProperty("employeeNumber").GetString() == employeeNumber);

    [Fact]
    public async Task Generated_payroll_matches_the_calculation_rules()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var period = await CreateAndGeneratePeriodAsync(hr, 2);
        var emily = await RecordAsync(hr, period, "NWD-0003"); // "Professional" structure, basic 5,500

        Assert.Equal("CALCULATED", emily.GetProperty("status").GetString());
        Assert.Equal(5500.00m, emily.GetProperty("basicSalary").GetDecimal());
        Assert.Equal(975.00m, emily.GetProperty("totalAllowances").GetDecimal());   // 15% housing + 150 transport
        Assert.Equal(6475.00m, emily.GetProperty("grossSalary").GetDecimal());
        Assert.Equal(922.50m, emily.GetProperty("totalDeductions").GetDecimal());   // 10% of gross + 5% of basic
        Assert.Equal(5552.50m, emily.GetProperty("netSalary").GetDecimal());

        await hr.PostJsonAsync("/api/v1/payroll/periods", new
        {
            name = "Overlapping", startDate = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(2).ToString("O"),
            endDate = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(2).AddDays(3).ToString("O"),
            payDate = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(2).AddDays(3).ToString("O")
        }).ExpectAsync(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Approval_payment_and_payslip_access_rules()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var period = await CreateAndGeneratePeriodAsync(hr, 3);
        var emilyRecord = await RecordAsync(hr, period, "NWD-0003");
        var liamRecord = await RecordAsync(hr, period, "NWD-0004");

        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        Assert.Equal(HttpStatusCode.Forbidden, (await emily.GetAsync("/api/v1/payroll/records")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await emily.GetAsync($"/api/v1/payroll/records/{liamRecord.Id()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await emily.GetAsync($"/api/v1/payroll/records/{emilyRecord.Id()}/payslip")).StatusCode); // not approved yet

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/v1/payroll/records/{emilyRecord.Id()}")).StatusCode);

        var approved = await hr.PostJsonAsync($"/api/v1/payroll/records/{emilyRecord.Id()}/approve").ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("APPROVED", approved.GetProperty("status").GetString());

        var payslips = await emily.GetJsonAsync("/api/v1/payroll/me/payslips");
        Assert.Contains(payslips.EnumerateArray(), p => p.Id() == emilyRecord.Id());
        var payslip = await emily.GetJsonAsync($"/api/v1/payroll/records/{emilyRecord.Id()}/payslip");
        Assert.Equal(2, payslip.GetProperty("allowances").GetArrayLength());
        Assert.Equal(2, payslip.GetProperty("deductions").GetArrayLength());

        var paid = await hr.PostJsonAsync($"/api/v1/payroll/records/{emilyRecord.Id()}/mark-paid", new { paymentReference = "TEST-REF-001" })
            .ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("PAID", paid.GetProperty("status").GetString());
        await hr.PostJsonAsync($"/api/v1/payroll/records/{emilyRecord.Id()}/mark-paid").ExpectAsync(HttpStatusCode.UnprocessableEntity);

        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.GetAsync($"/api/v1/payroll/records/{emilyRecord.Id()}")).StatusCode);
        var contosoRecords = await contoso.GetJsonAsync("/api/v1/payroll/records?pageSize=100");
        Assert.All(contosoRecords.Items(), r => Assert.StartsWith("CTH-", r.GetProperty("employeeNumber").GetString()));

        var audit = await hr.GetJsonAsync($"/api/v1/audit-logs?entityType=PayrollRecord&entityId={emilyRecord.Id()}");
        Assert.True(audit.Items().Count() >= 2);
        Assert.All(audit.Items(), a => Assert.DoesNotContain("netSalary", a.GetProperty("metadataJson").GetString() ?? "", StringComparison.OrdinalIgnoreCase));
    }
}

[Collection(ApiCollection.Name)]
public class PerformanceAndPolicyTests(PeopleCoreApiFactory factory)
{
    [Fact]
    public async Task Review_workflow_keeps_manager_feedback_confidential_until_approved()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var cycle = await hr.PostJsonAsync("/api/v1/performance/review-cycles", new
        {
            name = "Integration cycle", startDate = today.ToString("O"), endDate = today.AddMonths(3).ToString("O"),
            selfAssessmentDueDate = today.AddDays(14).ToString("O"), managerReviewDueDate = today.AddDays(28).ToString("O"), activate = true
        }).ExpectAsync(HttpStatusCode.Created);

        var liam = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee2);
        var liamId = (await liam.GetJsonAsync("/api/v1/auth/me")).Id("employeeId");
        var review = await hr.PostJsonAsync("/api/v1/performance/reviews", new { cycleId = cycle.Id(), employeeId = liamId })
            .ExpectAsync(HttpStatusCode.Created);

        await liam.PutJsonAsync($"/api/v1/performance/reviews/{review.Id()}", new
        {
            ratings = new Dictionary<string, int> { ["Teamwork"] = 4, ["Technical skills"] = 5 }, comments = "Shipped the reporting module."
        }).ExpectAsync(HttpStatusCode.OK);

        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        Assert.Equal(HttpStatusCode.NotFound, (await emily.GetAsync($"/api/v1/performance/reviews/{review.Id()}")).StatusCode);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        await manager.PutJsonAsync($"/api/v1/performance/reviews/{review.Id()}", new
        {
            ratings = new Dictionary<string, int> { ["Teamwork"] = 4, ["Technical skills"] = 5, ["Leadership"] = 3 }, comments = "Strong delivery."
        }).ExpectAsync(HttpStatusCode.OK);

        var beforeApproval = await liam.GetJsonAsync($"/api/v1/performance/reviews/{review.Id()}");
        Assert.Equal(JsonValueKind.Null, beforeApproval.GetProperty("overallRating").ValueKind);
        Assert.Equal(JsonValueKind.Null, beforeApproval.GetProperty("managerComments").ValueKind);

        await hr.PostJsonAsync($"/api/v1/performance/reviews/{review.Id()}/approve").ExpectAsync(HttpStatusCode.OK);
        var afterApproval = await liam.GetJsonAsync($"/api/v1/performance/reviews/{review.Id()}");
        Assert.Equal(4.00m, afterApproval.GetProperty("overallRating").GetDecimal());
        Assert.Equal("Strong delivery.", afterApproval.GetProperty("managerComments").GetString());
    }

    [Fact]
    public async Task Policy_publication_and_acknowledgment()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var policy = await hr.PostJsonAsync("/api/v1/policies", new
        {
            title = "Integration Ethics Policy", code = "INT-ETHICS", category = "Ethics", content = "Be excellent to each other.", requiresAcknowledgment = true
        }).ExpectAsync(HttpStatusCode.Created);

        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        Assert.Equal(HttpStatusCode.NotFound, (await emily.GetAsync($"/api/v1/policies/{policy.Id()}")).StatusCode); // drafts are hidden

        await hr.PostJsonAsync($"/api/v1/policies/{policy.Id()}/publish").ExpectAsync(HttpStatusCode.OK);
        var visible = await emily.GetJsonAsync($"/api/v1/policies/{policy.Id()}");
        Assert.False(visible.GetProperty("acknowledgedByMe").GetBoolean());

        var acknowledged = await emily.PostJsonAsync($"/api/v1/policies/{policy.Id()}/acknowledge").ExpectAsync(HttpStatusCode.OK);
        Assert.True(acknowledged.GetProperty("acknowledgedByMe").GetBoolean());
        var again = await emily.PostJsonAsync($"/api/v1/policies/{policy.Id()}/acknowledge").ExpectAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("already_acknowledged", again.GetProperty("code").GetString());

        var status = await hr.GetJsonAsync($"/api/v1/policies/{policy.Id()}/acknowledgments");
        Assert.Equal(1, status.GetProperty("acknowledged").GetInt32());
        Assert.True(status.GetProperty("pending").GetInt32() >= 1);

        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoEmployee);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.GetAsync($"/api/v1/policies/{policy.Id()}")).StatusCode);

        var notifications = await emily.GetJsonAsync("/api/v1/notifications?pageSize=100");
        Assert.Contains(notifications.Items(), n => n.GetProperty("title").GetString()!.Contains("Integration Ethics Policy"));
    }

    [Fact]
    public async Task Reports_aggregate_within_scope()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var dashboard = await hr.GetJsonAsync("/api/v1/reports/dashboard");
        Assert.True(dashboard.GetProperty("totalEmployees").GetInt32() >= 11);
        Assert.Equal("organization", dashboard.GetProperty("scope").GetString());

        var headcount = await hr.GetJsonAsync("/api/v1/reports/departments/headcount");
        Assert.Contains(headcount.EnumerateArray(), d => d.GetProperty("departmentName").GetString() == "Engineering");

        await hr.GetJsonAsync("/api/v1/reports/employees");
        await hr.GetJsonAsync("/api/v1/reports/attendance");
        await hr.GetJsonAsync("/api/v1/reports/leave");
        await hr.GetJsonAsync("/api/v1/reports/payroll");
        await hr.GetJsonAsync("/api/v1/reports/performance");

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        var managerDashboard = await manager.GetJsonAsync("/api/v1/reports/dashboard");
        Assert.Equal("department", managerDashboard.GetProperty("scope").GetString());
        Assert.True(managerDashboard.GetProperty("totalEmployees").GetInt32() < dashboard.GetProperty("totalEmployees").GetInt32());
        Assert.Equal(JsonValueKind.Null, managerDashboard.GetProperty("lastPayrollNetTotal").ValueKind);
    }
}
