using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Application.Features.Leave;

public interface ILeaveService
{
    Task<IReadOnlyList<LeaveTypeDto>> ListTypesAsync(CancellationToken ct);
    Task<LeaveTypeDto> CreateTypeAsync(CreateLeaveTypeRequest request, CancellationToken ct);
    Task<LeaveTypeDto> UpdatePolicyAsync(Guid leaveTypeId, LeavePolicyDto policy, CancellationToken ct);
    Task<IReadOnlyList<LeaveBalanceDto>> GetMyBalancesAsync(int? year, CancellationToken ct);
    Task<IReadOnlyList<LeaveBalanceDto>> GetBalancesAsync(Guid employeeId, int? year, CancellationToken ct);
    Task<AllocationResultDto> AllocateBalancesAsync(AllocateBalancesRequest request, CancellationToken ct);
    Task<LeaveRequestDto> SubmitAsync(CreateLeaveRequestRequest request, CancellationToken ct);
    Task<PagedResult<LeaveRequestDto>> ListRequestsAsync(LeaveRequestQuery query, CancellationToken ct);
    Task<LeaveRequestDto> GetRequestAsync(Guid id, CancellationToken ct);
    Task<LeaveRequestDto> ApproveAsync(Guid id, LeaveDecisionRequest request, CancellationToken ct);
    Task<LeaveRequestDto> RejectAsync(Guid id, LeaveDecisionRequest request, CancellationToken ct);
    Task<LeaveRequestDto> CancelAsync(Guid id, CancelLeaveRequest request, CancellationToken ct);
}

/// <summary>
/// Leave workflow. Balance mutations always happen inside a SERIALIZABLE transaction, and both
/// <see cref="LeaveBalance"/> and <see cref="LeaveRequest"/> carry a rowversion, so concurrent submissions
/// or duplicate approvals fail with 409 instead of corrupting balances.
/// </summary>
public sealed class LeaveService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    INotificationService notifications, ICacheService cache, TimeProvider clock) : ILeaveService
{
    private static readonly LeaveRequestStatus[] BlockingStatuses = [LeaveRequestStatus.PENDING, LeaveRequestStatus.APPROVED];

    private static readonly IReadOnlyDictionary<string, Expression<Func<LeaveRequest, object>>> SortFields =
        new Dictionary<string, Expression<Func<LeaveRequest, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["startDate"] = r => r.StartDate,
            ["createdAt"] = r => r.CreatedAtUtc,
            ["status"] = r => r.Status,
            ["days"] = r => r.Days
        };

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    // ----------------------------------------------------------------- types & policies

    public async Task<IReadOnlyList<LeaveTypeDto>> ListTypesAsync(CancellationToken ct)
    {
        if (currentUser.OrganizationId is { } orgId)
            return await cache.GetOrCreateAsync(CacheKeys.LeaveTypes(orgId), QueryTypesAsync, TimeSpan.FromMinutes(30), ct);
        return await QueryTypesAsync(ct);
    }

    public async Task<LeaveTypeDto> CreateTypeAsync(CreateLeaveTypeRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.LeaveTypes.AnyAsync(t => t.Code == code, ct)) throw new ConflictException($"Leave type '{code}' already exists.");

        var type = new LeaveType
        {
            OrganizationId = orgId, Name = request.Name.Trim(), Code = code, Category = request.Category,
            IsPaid = request.IsPaid && request.Category != LeaveCategory.Unpaid, Description = request.Description
        };
        var policy = ToPolicy(request.Policy, orgId, type.Id);
        policy.Validate();
        type.Policy = policy;
        db.LeaveTypes.Add(type);
        audit.Record("leave_type.created", nameof(LeaveType), type.Id, new { type.Code, request.Policy });
        await db.SaveWithConflictCheckAsync($"Leave type '{code}' already exists.", ct);
        await cache.RemoveAsync(CacheKeys.LeaveTypes(orgId), ct);
        return (await QueryTypesAsync(ct)).First(t => t.Id == type.Id);
    }

    public async Task<LeaveTypeDto> UpdatePolicyAsync(Guid leaveTypeId, LeavePolicyDto dto, CancellationToken ct)
    {
        var type = await db.LeaveTypes.Include(t => t.Policy).FirstOrDefaultAsync(t => t.Id == leaveTypeId, ct)
                   ?? throw new NotFoundException(nameof(LeaveType), leaveTypeId);
        if (type.Policy is null)
        {
            type.Policy = ToPolicy(dto, type.OrganizationId, type.Id);
            db.LeavePolicies.Add(type.Policy);
        }
        else
        {
            var p = type.Policy;
            p.AnnualAllocationDays = dto.AnnualAllocationDays;
            p.EnforceBalance = dto.EnforceBalance;
            p.MaxNegativeBalanceDays = dto.MaxNegativeBalanceDays;
            p.CarryForwardLimitDays = dto.CarryForwardLimitDays;
            p.MinNoticeDays = dto.MinNoticeDays;
            p.MaxConsecutiveDays = dto.MaxConsecutiveDays;
            p.AllowCancellationOfApproved = dto.AllowCancellationOfApproved;
        }
        type.Policy.Validate();
        audit.Record("leave_policy.updated", nameof(LeaveType), leaveTypeId, dto);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.LeaveTypes(type.OrganizationId), ct);
        return (await QueryTypesAsync(ct)).First(t => t.Id == leaveTypeId);
    }

    // ----------------------------------------------------------------- balances (never cached: must always be exact)

    public Task<IReadOnlyList<LeaveBalanceDto>> GetMyBalancesAsync(int? year, CancellationToken ct) =>
        QueryBalancesAsync(currentUser.RequireEmployeeId(), year ?? NowUtc.Year, ct);

    public async Task<IReadOnlyList<LeaveBalanceDto>> GetBalancesAsync(Guid employeeId, int? year, CancellationToken ct)
    {
        await scope.EnsureCanViewEmployeeAsync(employeeId, ct);
        return await QueryBalancesAsync(employeeId, year ?? NowUtc.Year, ct);
    }

    public async Task<AllocationResultDto> AllocateBalancesAsync(AllocateBalancesRequest request, CancellationToken ct)
    {
        var orgId = currentUser.RequireOrganizationId();
        var types = await db.LeaveTypes.AsNoTracking().Include(t => t.Policy).Where(t => t.IsActive && t.Policy != null).ToListAsync(ct);
        var employees = await db.Employees.AsNoTracking().Where(e => Employee.CurrentStatuses.Contains(e.Status)).Select(e => e.Id).ToListAsync(ct);
        var existing = await db.LeaveBalances.AsNoTracking().Where(b => b.Year == request.Year)
            .Select(b => new { b.EmployeeId, b.LeaveTypeId }).ToListAsync(ct);
        var existingSet = existing.Select(x => (x.EmployeeId, x.LeaveTypeId)).ToHashSet();
        var previous = request.CarryForward
            ? await db.LeaveBalances.AsNoTracking().Where(b => b.Year == request.Year - 1).ToListAsync(ct)
            : new List<LeaveBalance>();

        int created = 0, skipped = 0;
        foreach (var employeeId in employees)
        foreach (var type in types)
        {
            if (existingSet.Contains((employeeId, type.Id))) { skipped++; continue; }
            var carried = 0m;
            if (request.CarryForward && type.Policy!.CarryForwardLimitDays > 0)
            {
                var prev = previous.FirstOrDefault(b => b.EmployeeId == employeeId && b.LeaveTypeId == type.Id);
                if (prev is not null) carried = Math.Clamp(prev.AvailableDays, 0m, type.Policy.CarryForwardLimitDays);
            }
            db.LeaveBalances.Add(new LeaveBalance
            {
                OrganizationId = orgId, EmployeeId = employeeId, LeaveTypeId = type.Id, Year = request.Year,
                AllocatedDays = type.Policy!.AnnualAllocationDays, CarriedOverDays = carried
            });
            created++;
        }
        audit.Record("leave_balance.allocated", nameof(LeaveBalance), request.Year, new { created, skipped });
        await db.SaveWithConflictCheckAsync("Balances were allocated concurrently; retry.", ct);
        return new AllocationResultDto(request.Year, created, skipped);
    }

    // ----------------------------------------------------------------- requests

    public async Task<LeaveRequestDto> SubmitAsync(CreateLeaveRequestRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(currentUser.RequireEmployeeId(), ct);
        var settings = await db.GetSettingsAsync(employee.OrganizationId, ct);
        var type = await db.LeaveTypes.Include(t => t.Policy).FirstOrDefaultAsync(t => t.Id == request.LeaveTypeId, ct)
                   ?? throw new AppValidationException("leaveTypeId", "Leave type not found.");
        var policy = type.Policy ?? throw new DomainException("leave_policy_missing", "This leave type has no policy configured.");
        var today = OrgClock.LocalDate(NowUtc, settings);

        var leave = LeaveRequest.Create(employee, type, policy, request.StartDate, request.EndDate, request.Reason, today);

        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        // Overlap detection against the employee's pending and approved requests (any leave type).
        var overlapping = await db.LeaveRequests.AnyAsync(r => r.EmployeeId == employee.Id
            && BlockingStatuses.Contains(r.Status) && r.StartDate <= leave.EndDate && leave.StartDate <= r.EndDate, ct);
        if (overlapping)
            throw new DomainException("overlapping_leave", "This request overlaps an existing pending or approved leave request.");

        var balance = await GetOrCreateBalanceAsync(employee, type, policy, request.StartDate.Year, ct);
        balance.Reserve(leave.Days, policy);

        db.LeaveRequests.Add(leave);
        audit.Record("leave.submitted", nameof(LeaveRequest), leave.Id, new { leave.LeaveTypeId, leave.StartDate, leave.EndDate, leave.Days });
        await NotifyApproversAsync(employee, leave, type.Name, ct);
        await db.SaveWithConflictCheckAsync("Your leave balance changed while submitting. Please retry.", ct);
        await tx.CommitAsync(ct);
        return await GetRequestAsync(leave.Id, ct);
    }

    public async Task<PagedResult<LeaveRequestDto>> ListRequestsAsync(LeaveRequestQuery query, CancellationToken ct)
    {
        var q = db.LeaveRequests.AsNoTracking();
        var visible = await scope.VisibleEmployeeIdsAsync(ct);
        if (visible is not null) q = q.Where(r => visible.Contains(r.EmployeeId));
        if (query.AwaitingMyApproval == true)
        {
            var me = currentUser.EmployeeId;
            q = q.Where(r => r.Status == LeaveRequestStatus.PENDING && r.EmployeeId != me);
        }
        if (query.Status.HasValue) q = q.Where(r => r.Status == query.Status);
        if (query.EmployeeId.HasValue) q = q.Where(r => r.EmployeeId == query.EmployeeId);
        if (query.LeaveTypeId.HasValue) q = q.Where(r => r.LeaveTypeId == query.LeaveTypeId);
        if (query.DepartmentId.HasValue) q = q.Where(r => r.Employee!.DepartmentId == query.DepartmentId);
        if (query.From.HasValue) q = q.Where(r => r.EndDate >= query.From);
        if (query.To.HasValue) q = q.Where(r => r.StartDate <= query.To);
        if (string.IsNullOrEmpty(query.SortBy)) query.SortDirection ??= "desc";

        return await q.ApplySort(query, SortFields, "createdAt").Select(Projection).ToPagedResultAsync(query.Page, query.PageSize, ct);
    }

    public async Task<LeaveRequestDto> GetRequestAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.LeaveRequests.AsNoTracking().Where(r => r.Id == id).Select(Projection).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(LeaveRequest), id);
        await scope.EnsureCanViewEmployeeAsync(dto.EmployeeId, ct);
        return dto;
    }

    public async Task<LeaveRequestDto> ApproveAsync(Guid id, LeaveDecisionRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var leave = await LoadForDecisionAsync(id, ct);
        var balance = await db.LeaveBalances.FirstOrDefaultAsync(b => b.EmployeeId == leave.EmployeeId
            && b.LeaveTypeId == leave.LeaveTypeId && b.Year == leave.StartDate.Year, ct)
            ?? throw new DomainException("balance_inconsistent", "Leave balance record is missing.");

        leave.Approve(currentUser.EmployeeId ?? Guid.Empty, currentUser.RequireUserId(), NowUtc, request.Note);
        balance.ConfirmReserved(leave.Days); // pending → used: the approved leave now deducts the balance

        audit.Record("leave.approved", nameof(LeaveRequest), id, new { leave.EmployeeId, leave.Days });
        await notifications.NotifyEmployeeAsync(leave.EmployeeId, NotificationType.LeaveDecision, "Leave approved",
            $"Your leave from {leave.StartDate:yyyy-MM-dd} to {leave.EndDate:yyyy-MM-dd} was approved.", nameof(LeaveRequest), id, true, ct);
        await db.SaveWithConflictCheckAsync("This request was already processed by someone else.", ct);
        await tx.CommitAsync(ct);
        return await GetRequestAsync(id, ct);
    }

    public async Task<LeaveRequestDto> RejectAsync(Guid id, LeaveDecisionRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var leave = await LoadForDecisionAsync(id, ct);
        var balance = await db.LeaveBalances.FirstOrDefaultAsync(b => b.EmployeeId == leave.EmployeeId
            && b.LeaveTypeId == leave.LeaveTypeId && b.Year == leave.StartDate.Year, ct);

        leave.Reject(currentUser.EmployeeId ?? Guid.Empty, currentUser.RequireUserId(), NowUtc, request.Note);
        balance?.ReleaseReserved(leave.Days); // rejected requests never deduct the balance

        audit.Record("leave.rejected", nameof(LeaveRequest), id, new { leave.EmployeeId });
        await notifications.NotifyEmployeeAsync(leave.EmployeeId, NotificationType.LeaveDecision, "Leave rejected",
            $"Your leave from {leave.StartDate:yyyy-MM-dd} was rejected: {request.Note}", nameof(LeaveRequest), id, true, ct);
        await db.SaveWithConflictCheckAsync("This request was already processed by someone else.", ct);
        await tx.CommitAsync(ct);
        return await GetRequestAsync(id, ct);
    }

    public async Task<LeaveRequestDto> CancelAsync(Guid id, CancelLeaveRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var leave = await db.LeaveRequests.Include(r => r.LeaveType!).ThenInclude(t => t.Policy)
                        .FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(LeaveRequest), id);
        var isOwner = leave.EmployeeId == currentUser.EmployeeId;
        if (!isOwner && !currentUser.IsHrOrAbove())
        {
            if (!await scope.CanViewEmployeeAsync(leave.EmployeeId, ct)) throw new NotFoundException(nameof(LeaveRequest), id);
            throw new ForbiddenAccessException("Only the employee or HR can cancel a leave request.");
        }

        var settings = await db.GetSettingsAsync(leave.OrganizationId, ct);
        var policy = leave.LeaveType!.Policy ?? throw new DomainException("leave_policy_missing", "Leave policy missing.");
        var previous = leave.Cancel(policy, OrgClock.LocalDate(NowUtc, settings), NowUtc, request.Reason);

        var balance = await db.LeaveBalances.FirstOrDefaultAsync(b => b.EmployeeId == leave.EmployeeId
            && b.LeaveTypeId == leave.LeaveTypeId && b.Year == leave.StartDate.Year, ct);
        if (balance is not null)
        {
            // Balance-restoration rule: pending → release reservation; approved (not yet started) → restore used days.
            if (previous == LeaveRequestStatus.PENDING) balance.ReleaseReserved(leave.Days);
            else balance.RestoreUsed(leave.Days);
        }

        audit.Record("leave.cancelled", nameof(LeaveRequest), id, new { leave.EmployeeId, previousStatus = previous });
        if (!isOwner)
            await notifications.NotifyEmployeeAsync(leave.EmployeeId, NotificationType.LeaveDecision, "Leave cancelled",
                $"Your leave from {leave.StartDate:yyyy-MM-dd} was cancelled by HR.", nameof(LeaveRequest), id, true, ct);
        await db.SaveWithConflictCheckAsync("This request was modified concurrently.", ct);
        await tx.CommitAsync(ct);
        return await GetRequestAsync(id, ct);
    }

    // ----------------------------------------------------------------- helpers

    private async Task<LeaveRequest> LoadForDecisionAsync(Guid id, CancellationToken ct)
    {
        var leave = await db.LeaveRequests.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(LeaveRequest), id);
        if (leave.EmployeeId == currentUser.EmployeeId)
            throw new DomainException("self_approval", "Employees cannot review their own leave requests.");
        if (!await scope.CanSuperviseEmployeeAsync(leave.EmployeeId, ct))
        {
            if (!await scope.CanViewEmployeeAsync(leave.EmployeeId, ct)) throw new NotFoundException(nameof(LeaveRequest), id);
            throw new ForbiddenAccessException("You can only review leave requests for employees you manage.");
        }
        return leave;
    }

    private async Task<LeaveBalance> GetOrCreateBalanceAsync(Employee employee, LeaveType type, LeavePolicy policy, int year, CancellationToken ct)
    {
        var balance = await db.LeaveBalances.FirstOrDefaultAsync(b => b.EmployeeId == employee.Id && b.LeaveTypeId == type.Id && b.Year == year, ct);
        if (balance is not null) return balance;
        // Lazily provision the yearly balance from the policy (full annual allocation, no carry-over).
        balance = new LeaveBalance
        {
            OrganizationId = employee.OrganizationId, EmployeeId = employee.Id, LeaveTypeId = type.Id, Year = year,
            AllocatedDays = policy.AnnualAllocationDays
        };
        db.LeaveBalances.Add(balance);
        return balance;
    }

    private async Task NotifyApproversAsync(Employee employee, LeaveRequest leave, string typeName, CancellationToken ct)
    {
        var message = $"{employee.FullName} requested {leave.Days} day(s) of {typeName} from {leave.StartDate:yyyy-MM-dd} to {leave.EndDate:yyyy-MM-dd}.";
        var approverIds = new HashSet<Guid>();
        if (employee.ManagerId is { } m) approverIds.Add(m);
        if (employee.DepartmentId is { } d)
        {
            var deptManager = await db.Departments.Where(x => x.Id == d).Select(x => x.ManagerEmployeeId).FirstOrDefaultAsync(ct);
            if (deptManager is { } dm && dm != employee.Id) approverIds.Add(dm);
        }
        foreach (var approver in approverIds)
            await notifications.NotifyEmployeeAsync(approver, NotificationType.LeaveSubmitted, "Leave request awaiting approval",
                message, nameof(LeaveRequest), leave.Id, true, ct);
        if (approverIds.Count == 0)
            await notifications.NotifyRoleAsync(employee.OrganizationId, Common.Security.Roles.HrAdmin, NotificationType.LeaveSubmitted,
                "Leave request awaiting approval", message, nameof(LeaveRequest), leave.Id, true, ct);
    }

    private async Task<IReadOnlyList<LeaveTypeDto>> QueryTypesAsync(CancellationToken ct) =>
        await db.LeaveTypes.AsNoTracking().OrderBy(t => t.Name)
            .Select(t => new LeaveTypeDto(t.Id, t.Name, t.Code, t.Category, t.IsPaid, t.Description, t.IsActive,
                t.Policy == null ? null : new LeavePolicyDto(t.Policy.AnnualAllocationDays, t.Policy.EnforceBalance,
                    t.Policy.MaxNegativeBalanceDays, t.Policy.CarryForwardLimitDays, t.Policy.MinNoticeDays,
                    t.Policy.MaxConsecutiveDays, t.Policy.AllowCancellationOfApproved)))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<LeaveBalanceDto>> QueryBalancesAsync(Guid employeeId, int year, CancellationToken ct) =>
        await db.LeaveBalances.AsNoTracking()
            .Where(b => b.EmployeeId == employeeId && b.Year == year)
            .OrderBy(b => b.LeaveType!.Name)
            .Select(b => new LeaveBalanceDto(b.Id, b.EmployeeId, b.LeaveTypeId, b.LeaveType!.Name, b.LeaveType.Category, b.Year,
                b.AllocatedDays, b.CarriedOverDays, b.UsedDays, b.PendingDays,
                b.AllocatedDays + b.CarriedOverDays - b.UsedDays - b.PendingDays))
            .ToListAsync(ct);

    private static readonly Expression<Func<LeaveRequest, LeaveRequestDto>> Projection = r => new LeaveRequestDto(
        r.Id, r.EmployeeId, r.Employee!.FirstName + " " + r.Employee.LastName, r.LeaveTypeId, r.LeaveType!.Name,
        r.StartDate, r.EndDate, r.Days, r.Reason, r.Status, r.ReviewedByEmployeeId, r.ReviewedAtUtc, r.DecisionNote,
        r.CancelledAtUtc, r.CreatedAtUtc);

    private static LeavePolicy ToPolicy(LeavePolicyDto dto, Guid orgId, Guid typeId) => new()
    {
        OrganizationId = orgId, LeaveTypeId = typeId, AnnualAllocationDays = dto.AnnualAllocationDays,
        EnforceBalance = dto.EnforceBalance, MaxNegativeBalanceDays = dto.MaxNegativeBalanceDays,
        CarryForwardLimitDays = dto.CarryForwardLimitDays, MinNoticeDays = dto.MinNoticeDays,
        MaxConsecutiveDays = dto.MaxConsecutiveDays, AllowCancellationOfApproved = dto.AllowCancellationOfApproved
    };
}
