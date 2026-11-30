using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Security;
using PeopleCore.Application.Features.Departments;
using PeopleCore.Application.Features.Employees;
using PeopleCore.Application.Features.JobPositions;
using PeopleCore.Application.Features.Lifecycle;

namespace PeopleCore.API.Controllers;

[Route("api/v{version:apiVersion}/employees")]
public sealed class EmployeesController(IEmployeeService employees) : ApiControllerBase
{
    /// <summary>Hire an employee. Optionally provisions a user account (invitation email) and an onboarding checklist.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<EmployeeDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<EmployeeDto>> Create(CreateEmployeeRequest request, CancellationToken ct)
    {
        var employee = await employees.CreateAsync(request, ct);
        return Created($"{Request.Path}/{employee.Id}", employee);
    }

    /// <summary>Search, filter, sort and page employees. Results are limited to the caller's scope
    /// (HR: organization, manager: own departments/reports, employee: self).</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<EmployeeSummaryDto>>> List([FromQuery] EmployeeQuery query, CancellationToken ct) =>
        Ok(await employees.ListAsync(query, ct));

    [HttpGet("me")]
    public async Task<ActionResult<EmployeeDto>> Me(CancellationToken ct) => Ok(await employees.GetMeAsync(ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EmployeeDto>> Get(Guid id, CancellationToken ct) => Ok(await employees.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<EmployeeDto>> Update(Guid id, UpdateEmployeeRequest request, CancellationToken ct) =>
        Ok(await employees.UpdateAsync(id, request, ct));

    /// <summary>Deactivates (suspends) the employee and their account. Nothing is physically deleted.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        await employees.DeactivateAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/status")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<EmployeeDto>> ChangeStatus(Guid id, ChangeEmployeeStatusRequest request, CancellationToken ct) =>
        Ok(await employees.ChangeStatusAsync(id, request, ct));

    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<IReadOnlyList<EmploymentHistoryDto>>> History(Guid id, CancellationToken ct) =>
        Ok(await employees.GetHistoryAsync(id, ct));
}

[Route("api/v{version:apiVersion}/departments")]
public sealed class DepartmentsController(IDepartmentService departments) : ApiControllerBase
{
    [HttpPost]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<DepartmentDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<DepartmentDto>> Create(CreateDepartmentRequest request, CancellationToken ct)
    {
        var dept = await departments.CreateAsync(request, ct);
        return Created($"{Request.Path}/{dept.Id}", dept);
    }

    /// <summary>Department list (cached in Redis per organization).</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DepartmentDto>>> List([FromQuery] bool includeInactive, CancellationToken ct) =>
        Ok(await departments.ListAsync(includeInactive, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DepartmentDto>> Get(Guid id, CancellationToken ct) => Ok(await departments.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<DepartmentDto>> Update(Guid id, UpdateDepartmentRequest request, CancellationToken ct) =>
        Ok(await departments.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        await departments.DeactivateAsync(id, ct);
        return NoContent();
    }

    [HttpPut("{id:guid}/manager")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<DepartmentDto>> AssignManager(Guid id, AssignManagerRequest request, CancellationToken ct) =>
        Ok(await departments.AssignManagerAsync(id, request, ct));

    [HttpPost("{id:guid}/employees")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<object>> AssignEmployees(Guid id, AssignEmployeesRequest request, CancellationToken ct) =>
        Ok(new { assigned = await departments.AssignEmployeesAsync(id, request, ct) });

    [HttpGet("{id:guid}/employees")]
    [Authorize(Policy = Policies.ManagerOrAbove)]
    public async Task<ActionResult<IReadOnlyList<DepartmentEmployeeDto>>> Employees(Guid id, CancellationToken ct) =>
        Ok(await departments.ListEmployeesAsync(id, ct));
}

[Route("api/v{version:apiVersion}/job-positions")]
public sealed class JobPositionsController(IJobPositionService positions) : ApiControllerBase
{
    [HttpPost]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<JobPositionDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<JobPositionDto>> Create(CreateJobPositionRequest request, CancellationToken ct)
    {
        var position = await positions.CreateAsync(request, ct);
        return Created($"{Request.Path}/{position.Id}", position);
    }

    /// <summary>Position list (cached). Salary ranges are only returned to salary-authorized callers.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<JobPositionDto>>> List([FromQuery] bool includeInactive, CancellationToken ct) =>
        Ok(await positions.ListAsync(includeInactive, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobPositionDto>> Get(Guid id, CancellationToken ct) => Ok(await positions.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<JobPositionDto>> Update(Guid id, UpdateJobPositionRequest request, CancellationToken ct) =>
        Ok(await positions.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        await positions.DeactivateAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/assign")]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Assign(Guid id, AssignPositionRequest request, CancellationToken ct)
    {
        await positions.AssignEmployeeAsync(id, request, ct);
        return NoContent();
    }
}

[Route("api/v{version:apiVersion}/onboarding")]
public sealed class OnboardingController(IOnboardingService onboarding) : ApiControllerBase
{
    [HttpPost]
    [Authorize(Policy = Policies.HrOrAbove)]
    [ProducesResponseType<OnboardingDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<OnboardingDto>> Create(CreateOnboardingRequest request, CancellationToken ct)
    {
        var record = await onboarding.CreateAsync(request, ct);
        return Created($"{Request.Path}/{record.Id}", record);
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<OnboardingDto>>> List([FromQuery] OnboardingQuery query, CancellationToken ct) =>
        Ok(await onboarding.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OnboardingDto>> Get(Guid id, CancellationToken ct) => Ok(await onboarding.GetAsync(id, ct));

    [HttpPost("{id:guid}/tasks")]
    [Authorize(Policy = Policies.HrOrAbove)]
    public async Task<ActionResult<OnboardingDto>> AddTask(Guid id, AddOnboardingTaskRequest request, CancellationToken ct) =>
        Ok(await onboarding.AddTaskAsync(id, request, ct));

    /// <summary>Completes one task (HR, or the onboarding employee for their own checklist). Completing the last task activates the employee.</summary>
    [HttpPost("{id:guid}/complete-task")]
    public async Task<ActionResult<OnboardingDto>> CompleteTask(Guid id, CompleteTaskRequest request, CancellationToken ct) =>
        Ok(await onboarding.CompleteTaskAsync(id, request, ct));
}

[Route("api/v{version:apiVersion}/offboarding")]
[Authorize(Policy = Policies.HrOrAbove)]
public sealed class OffboardingController(IOffboardingService offboarding) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<OffboardingDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<OffboardingDto>> Initiate(InitiateOffboardingRequest request, CancellationToken ct)
    {
        var record = await offboarding.InitiateAsync(request, ct);
        return Created($"{Request.Path}/{record.Id}", record);
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<OffboardingDto>>> List([FromQuery] OffboardingQuery query, CancellationToken ct) =>
        Ok(await offboarding.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OffboardingDto>> Get(Guid id, CancellationToken ct) => Ok(await offboarding.GetAsync(id, ct));

    [HttpPost("{id:guid}/complete-task")]
    public async Task<ActionResult<OffboardingDto>> CompleteTask(Guid id, CompleteTaskRequest request, CancellationToken ct) =>
        Ok(await offboarding.CompleteTaskAsync(id, request, ct));

    /// <summary>Finalizes the exit: status Resigned/Terminated, account deactivated, history preserved.</summary>
    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<OffboardingDto>> Complete(Guid id, CancellationToken ct) => Ok(await offboarding.CompleteAsync(id, ct));
}
