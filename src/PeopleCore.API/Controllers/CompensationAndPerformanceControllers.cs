using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Payroll;
using PeopleCore.Application.Features.Performance;
using PeopleCore.Application.Features.Policies;
using PeopleCore.Application.Features.Reports;

namespace PeopleCore.API.Controllers;

[Route("api/v{version:apiVersion}/payroll")]
public sealed class PayrollController(IPayrollService payroll) : ApiControllerBase
{
    [HttpGet("salary-structures")]
    [Authorize(Policy = Policies.CanViewSalary)]
    public async Task<ActionResult<IReadOnlyList<SalaryStructureDto>>> Structures(CancellationToken ct) => Ok(await payroll.ListStructuresAsync(ct));

    [HttpPost("salary-structures")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    [ProducesResponseType<SalaryStructureDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<SalaryStructureDto>> CreateStructure(SaveSalaryStructureRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await payroll.CreateStructureAsync(request, ct));

    [HttpPut("salary-structures/{id:guid}")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<SalaryStructureDto>> UpdateStructure(Guid id, SaveSalaryStructureRequest request, CancellationToken ct) =>
        Ok(await payroll.UpdateStructureAsync(id, request, ct));

    [HttpPost("salary-structures/assign")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AssignStructure(AssignSalaryStructureRequest request, CancellationToken ct)
    {
        await payroll.AssignStructureAsync(request, ct);
        return NoContent();
    }

    [HttpPost("periods")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    [ProducesResponseType<PayrollPeriodDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PayrollPeriodDto>> CreatePeriod(CreatePayrollPeriodRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await payroll.CreatePeriodAsync(request, ct));

    [HttpGet("periods")]
    [Authorize(Policy = Policies.CanViewSalary)]
    public async Task<ActionResult<IReadOnlyList<PayrollPeriodDto>>> Periods(CancellationToken ct) => Ok(await payroll.ListPeriodsAsync(ct));

    /// <summary>Calculates (or recalculates) DRAFT/CALCULATED records for the period. Approved/paid records are never touched.</summary>
    [HttpPost("generate")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<PayrollGenerationResultDto>> Generate(GeneratePayrollRequest request, CancellationToken ct) =>
        Ok(await payroll.GenerateAsync(request, ct));

    [HttpPost("periods/{periodId:guid}/approve")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<object>> ApprovePeriod(Guid periodId, CancellationToken ct) =>
        Ok(new { approved = await payroll.ApprovePeriodAsync(periodId, ct) });

    [HttpGet("records")]
    [Authorize(Policy = Policies.CanViewSalary)]
    public async Task<ActionResult<PagedResult<PayrollRecordDto>>> Records([FromQuery] PayrollRecordQuery query, CancellationToken ct) =>
        Ok(await payroll.ListRecordsAsync(query, ct));

    /// <summary>Own record (approved/paid) or salary-authorized callers within scope; everyone else receives 404.</summary>
    [HttpGet("records/{id:guid}")]
    public async Task<ActionResult<PayrollRecordDto>> Record(Guid id, CancellationToken ct) => Ok(await payroll.GetRecordAsync(id, ct));

    [HttpPost("records/{id:guid}/approve")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<PayrollRecordDto>> Approve(Guid id, CancellationToken ct) => Ok(await payroll.ApproveAsync(id, ct));

    /// <summary>Simulated payment — no money is moved.</summary>
    [HttpPost("records/{id:guid}/mark-paid")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<PayrollRecordDto>> MarkPaid(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] MarkPaidRequest? request, CancellationToken ct) =>
        Ok(await payroll.MarkPaidAsync(id, request ?? new MarkPaidRequest(null), ct));

    [HttpPost("records/{id:guid}/cancel")]
    [Authorize(Policy = Policies.CanManagePayroll)]
    public async Task<ActionResult<PayrollRecordDto>> Cancel(Guid id, CancelPayrollRequest request, CancellationToken ct) =>
        Ok(await payroll.CancelAsync(id, request, ct));

    [HttpGet("me/payslips")]
    public async Task<ActionResult<IReadOnlyList<PayrollRecordDto>>> MyPayslips(CancellationToken ct) => Ok(await payroll.GetMyPayslipsAsync(ct));

    /// <summary>Detailed payslip with allowance/deduction lines.</summary>
    [HttpGet("records/{id:guid}/payslip")]
    public async Task<ActionResult<PayslipDto>> Payslip(Guid id, CancellationToken ct) => Ok(await payroll.GetPayslipAsync(id, ct));
}

[Route("api/v{version:apiVersion}/performance")]
public sealed class PerformanceController(IPerformanceService performance) : ApiControllerBase
{
    [HttpPost("review-cycles")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<ReviewCycleDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ReviewCycleDto>> CreateCycle(CreateReviewCycleRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await performance.CreateCycleAsync(request, ct));

    [HttpGet("review-cycles")]
    public async Task<ActionResult<IReadOnlyList<ReviewCycleDto>>> Cycles(CancellationToken ct) => Ok(await performance.ListCyclesAsync(ct));

    [HttpPost("review-cycles/{id:guid}/close")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<ReviewCycleDto>> CloseCycle(Guid id, CancellationToken ct) => Ok(await performance.CloseCycleAsync(id, ct));

    [HttpPost("review-cycles/{id:guid}/assign")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<object>> BulkAssign(Guid id, BulkAssignReviewsRequest request, CancellationToken ct) =>
        Ok(new { assigned = await performance.BulkAssignAsync(id, request, ct) });

    /// <summary>Assign a review to one employee (reviewer defaults to their manager).</summary>
    [HttpPost("reviews")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<PerformanceReviewDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PerformanceReviewDto>> Assign(AssignReviewRequest request, CancellationToken ct)
    {
        var review = await performance.AssignReviewAsync(request, ct);
        return Created($"{Request.Path}/{review.Id}", review);
    }

    [HttpGet("reviews")]
    public async Task<ActionResult<PagedResult<PerformanceReviewDto>>> List([FromQuery] ReviewQuery query, CancellationToken ct) =>
        Ok(await performance.ListReviewsAsync(query, ct));

    [HttpGet("reviews/{id:guid}")]
    public async Task<ActionResult<PerformanceReviewDto>> Get(Guid id, CancellationToken ct) => Ok(await performance.GetReviewAsync(id, ct));

    /// <summary>Submits the review step that belongs to the caller: the employee's self-assessment, or the
    /// assigned reviewer's manager feedback.</summary>
    [HttpPut("reviews/{id:guid}")]
    public async Task<ActionResult<PerformanceReviewDto>> Submit(Guid id, SubmitReviewRequest request, CancellationToken ct)
    {
        var review = await performance.GetReviewAsync(id, ct);
        var me = User.FindFirst(AppClaims.EmployeeId)?.Value;
        return review.EmployeeId.ToString() == me
            ? Ok(await performance.SubmitSelfAssessmentAsync(id, request, ct))
            : Ok(await performance.SubmitManagerReviewAsync(id, request, ct));
    }

    [HttpPut("reviews/{id:guid}/self-assessment")]
    public async Task<ActionResult<PerformanceReviewDto>> SelfAssessment(Guid id, SubmitReviewRequest request, CancellationToken ct) =>
        Ok(await performance.SubmitSelfAssessmentAsync(id, request, ct));

    [HttpPut("reviews/{id:guid}/manager-review")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<PerformanceReviewDto>> ManagerReview(Guid id, SubmitReviewRequest request, CancellationToken ct) =>
        Ok(await performance.SubmitManagerReviewAsync(id, request, ct));

    [HttpPost("reviews/{id:guid}/approve")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<PerformanceReviewDto>> Approve(Guid id, CancellationToken ct) => Ok(await performance.ApproveAsync(id, ct));
}

[Route("api/v{version:apiVersion}/policies")]
public sealed class PoliciesController(IPolicyService policies) : ApiControllerBase
{
    [HttpPost]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<PolicyDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PolicyDto>> Create(CreatePolicyRequest request, CancellationToken ct)
    {
        var policy = await policies.CreateAsync(request, ct);
        return Created($"{Request.Path}/{policy.Id}", policy);
    }

    /// <summary>Employees see published policies only (with their own acknowledgment flag).</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<PolicyDto>>> List([FromQuery] PolicyQuery query, CancellationToken ct) => Ok(await policies.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PolicyDto>> Get(Guid id, CancellationToken ct) => Ok(await policies.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<PolicyDto>> Update(Guid id, UpdatePolicyRequest request, CancellationToken ct) =>
        Ok(await policies.UpdateAsync(id, request, ct));

    [HttpPost("{id:guid}/publish")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<PolicyDto>> Publish(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishPolicyRequest? request, CancellationToken ct) =>
        Ok(await policies.PublishAsync(id, request ?? new PublishPolicyRequest(null), ct));

    [HttpPost("{id:guid}/archive")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<PolicyDto>> Archive(Guid id, CancellationToken ct) => Ok(await policies.ArchiveAsync(id, ct));

    [HttpPost("{id:guid}/acknowledge")]
    public async Task<ActionResult<PolicyDto>> Acknowledge(Guid id, CancellationToken ct) => Ok(await policies.AcknowledgeAsync(id, ct));

    [HttpGet("{id:guid}/acknowledgments")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<PolicyAcknowledgmentSummaryDto>> Acknowledgments(Guid id, CancellationToken ct) =>
        Ok(await policies.GetAcknowledgmentsAsync(id, ct));
}

[Route("api/v{version:apiVersion}/reports")]
[Authorize(Policy = Policies.ManagerOrAbove)]
public sealed class ReportsController(IReportService reports) : ApiControllerBase
{
    [HttpGet("dashboard")]
    public async Task<ActionResult<DashboardDto>> Dashboard(CancellationToken ct) => Ok(await reports.GetDashboardAsync(ct));

    [HttpGet("employees")]
    public async Task<ActionResult<EmployeeReportDto>> Employees([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await reports.GetEmployeeReportAsync(from, to, ct));

    [HttpGet("departments/headcount")]
    public async Task<ActionResult<IReadOnlyList<DepartmentHeadcountDto>>> Headcount(CancellationToken ct) => Ok(await reports.GetDepartmentHeadcountAsync(ct));

    [HttpGet("attendance")]
    public async Task<ActionResult<AttendanceReportDto>> Attendance([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? departmentId, CancellationToken ct) =>
        Ok(await reports.GetAttendanceReportAsync(from, to, departmentId, ct));

    [HttpGet("leave")]
    public async Task<ActionResult<LeaveReportDto>> Leave([FromQuery] int? year, CancellationToken ct) => Ok(await reports.GetLeaveReportAsync(year, ct));

    [HttpGet("payroll")]
    [Authorize(Policy = Policies.CanViewSalary)]
    public async Task<ActionResult<IReadOnlyList<PayrollSummaryDto>>> Payroll([FromQuery] Guid? periodId, CancellationToken ct) =>
        Ok(await reports.GetPayrollReportAsync(periodId, ct));

    [HttpGet("performance")]
    public async Task<ActionResult<IReadOnlyList<PerformanceCompletionDto>>> Performance([FromQuery] Guid? cycleId, CancellationToken ct) =>
        Ok(await reports.GetPerformanceReportAsync(cycleId, ct));
}
