using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Attendance;
using PeopleCore.Application.Features.Leave;

namespace PeopleCore.API.Controllers;

[Route("api/v{version:apiVersion}/attendance")]
public sealed class AttendanceController(IAttendanceService attendance) : ApiControllerBase
{
    [HttpPost("clock-in")]
    public async Task<ActionResult<AttendanceRecordDto>> ClockIn([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ClockRequest? request, CancellationToken ct) =>
        Ok(await attendance.ClockInAsync(request ?? new ClockRequest(null), ct));

    [HttpPost("clock-out")]
    public async Task<ActionResult<AttendanceRecordDto>> ClockOut([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ClockRequest? request, CancellationToken ct) =>
        Ok(await attendance.ClockOutAsync(request ?? new ClockRequest(null), ct));

    /// <summary>Attendance records within the caller's scope (HR: organization, manager: team).</summary>
    [HttpGet]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<PagedResult<AttendanceRecordDto>>> List([FromQuery] AttendanceQuery query, CancellationToken ct) =>
        Ok(await attendance.ListAsync(query, ct));

    [HttpGet("me")]
    public async Task<ActionResult<PagedResult<AttendanceRecordDto>>> Mine([FromQuery] AttendanceQuery query, CancellationToken ct) =>
        Ok(await attendance.ListMineAsync(query, ct));

    /// <summary>Employee requests a correction of their own attendance (organization-local times).</summary>
    [HttpPost("corrections")]
    [ProducesResponseType<AttendanceCorrectionDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<AttendanceCorrectionDto>> RequestCorrection(CreateCorrectionRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await attendance.RequestCorrectionAsync(request, ct));

    [HttpGet("corrections")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<PagedResult<AttendanceCorrectionDto>>> Corrections([FromQuery] CorrectionQuery query, CancellationToken ct) =>
        Ok(await attendance.ListCorrectionsAsync(query, ct));

    [HttpPost("corrections/{id:guid}/review")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<AttendanceCorrectionDto>> ReviewCorrection(Guid id, ReviewCorrectionRequest request, CancellationToken ct) =>
        Ok(await attendance.ReviewCorrectionAsync(id, request, ct));

    /// <summary>HR administrative adjustment; always written to the audit log.</summary>
    [HttpPost("adjustments")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<AttendanceRecordDto>> Adjust(AdjustAttendanceRequest request, CancellationToken ct) =>
        Ok(await attendance.AdjustAsync(request, ct));

    [HttpGet("summary/daily")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<DailyAttendanceSummaryDto>> Daily([FromQuery] DateOnly? date, [FromQuery] Guid? departmentId, CancellationToken ct) =>
        Ok(await attendance.GetDailySummaryAsync(date ?? DateOnly.FromDateTime(DateTime.UtcNow), departmentId, ct));

    /// <summary>Monthly summary. Employees may request their own (employeeId omitted → scope applies).</summary>
    [HttpGet("summary/monthly")]
    public async Task<ActionResult<MonthlyAttendanceSummaryDto>> Monthly([FromQuery] int year, [FromQuery] int month, [FromQuery] Guid? employeeId, CancellationToken ct) =>
        Ok(await attendance.GetMonthlySummaryAsync(year, month, employeeId, ct));
}

[Route("api/v{version:apiVersion}/leave")]
public sealed class LeaveController(ILeaveService leave) : ApiControllerBase
{
    [HttpGet("types")]
    public async Task<ActionResult<IReadOnlyList<LeaveTypeDto>>> Types(CancellationToken ct) => Ok(await leave.ListTypesAsync(ct));

    [HttpPost("types")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<LeaveTypeDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<LeaveTypeDto>> CreateType(CreateLeaveTypeRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await leave.CreateTypeAsync(request, ct));

    [HttpPut("types/{id:guid}/policy")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<LeaveTypeDto>> UpdatePolicy(Guid id, LeavePolicyDto policy, CancellationToken ct) =>
        Ok(await leave.UpdatePolicyAsync(id, policy, ct));

    [HttpGet("balances/me")]
    public async Task<ActionResult<IReadOnlyList<LeaveBalanceDto>>> MyBalances([FromQuery] int? year, CancellationToken ct) =>
        Ok(await leave.GetMyBalancesAsync(year, ct));

    [HttpGet("balances/{employeeId:guid}")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<IReadOnlyList<LeaveBalanceDto>>> Balances(Guid employeeId, [FromQuery] int? year, CancellationToken ct) =>
        Ok(await leave.GetBalancesAsync(employeeId, year, ct));

    /// <summary>Creates yearly balances for all current employees (with optional carry-forward).</summary>
    [HttpPost("balances/allocate")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<AllocationResultDto>> Allocate(AllocateBalancesRequest request, CancellationToken ct) =>
        Ok(await leave.AllocateBalancesAsync(request, ct));

    [HttpPost("requests")]
    [ProducesResponseType<LeaveRequestDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<LeaveRequestDto>> Submit(CreateLeaveRequestRequest request, CancellationToken ct)
    {
        var created = await leave.SubmitAsync(request, ct);
        return Created($"{Request.Path}/{created.Id}", created);
    }

    [HttpGet("requests")]
    public async Task<ActionResult<PagedResult<LeaveRequestDto>>> List([FromQuery] LeaveRequestQuery query, CancellationToken ct) =>
        Ok(await leave.ListRequestsAsync(query, ct));

    [HttpGet("requests/{id:guid}")]
    public async Task<ActionResult<LeaveRequestDto>> Get(Guid id, CancellationToken ct) => Ok(await leave.GetRequestAsync(id, ct));

    [HttpPost("requests/{id:guid}/approve")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<LeaveRequestDto>> Approve(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] LeaveDecisionRequest? request, CancellationToken ct) =>
        Ok(await leave.ApproveAsync(id, request ?? new LeaveDecisionRequest(null), ct));

    [HttpPost("requests/{id:guid}/reject")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<LeaveRequestDto>> Reject(Guid id, LeaveDecisionRequest request, CancellationToken ct) =>
        Ok(await leave.RejectAsync(id, request, ct));

    [HttpPost("requests/{id:guid}/cancel")]
    public async Task<ActionResult<LeaveRequestDto>> Cancel(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CancelLeaveRequest? request, CancellationToken ct) =>
        Ok(await leave.CancelAsync(id, request ?? new CancelLeaveRequest(null), ct));
}
