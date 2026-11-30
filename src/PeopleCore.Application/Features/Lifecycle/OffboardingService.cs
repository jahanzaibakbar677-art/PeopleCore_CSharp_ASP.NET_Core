using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Lifecycle;

public sealed record OffboardingDto(Guid Id, Guid EmployeeId, string EmployeeName, ExitType ExitType, string Reason,
    DateOnly NoticeDate, DateOnly LastWorkingDate, OffboardingStatus Status, DateTime? CompletedAtUtc, IReadOnlyList<ChecklistTaskDto> Tasks);

public sealed record InitiateOffboardingRequest(Guid EmployeeId, ExitType ExitType, string Reason, DateOnly? NoticeDate,
    DateOnly LastWorkingDate, IReadOnlyList<string>? Tasks);

public sealed class OffboardingQuery : PageQuery
{
    public OffboardingStatus? Status { get; set; }
}

public sealed class InitiateOffboardingRequestValidator : AbstractValidator<InitiateOffboardingRequest>
{
    public InitiateOffboardingRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.ExitType).IsInEnum();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(x => x.LastWorkingDate).GreaterThanOrEqualTo(x => x.NoticeDate ?? DateOnly.MinValue);
        RuleForEach(x => x.Tasks).NotEmpty().MaximumLength(200);
    }
}

public interface IOffboardingService
{
    Task<OffboardingDto> InitiateAsync(InitiateOffboardingRequest request, CancellationToken ct);
    Task<PagedResult<OffboardingDto>> ListAsync(OffboardingQuery query, CancellationToken ct);
    Task<OffboardingDto> GetAsync(Guid id, CancellationToken ct);
    Task<OffboardingDto> CompleteTaskAsync(Guid id, CompleteTaskRequest request, CancellationToken ct);
    /// <summary>Finalizes the exit: employee becomes Resigned/Terminated, the account is deactivated, history is preserved.</summary>
    Task<OffboardingDto> CompleteAsync(Guid id, CancellationToken ct);
}

public sealed class OffboardingService(
    IApplicationDbContext db, ICurrentUser currentUser, IIdentityService identity, IAuditService audit,
    INotificationService notifications, TimeProvider clock) : IOffboardingService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<OffboardingDto> InitiateAsync(InitiateOffboardingRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        if (employee.Id == currentUser.EmployeeId) throw new ForbiddenAccessException("You cannot offboard yourself.");
        if (await db.OffboardingRecords.AnyAsync(o => o.EmployeeId == employee.Id
                && (o.Status == OffboardingStatus.Initiated || o.Status == OffboardingStatus.InProgress), ct))
            throw new ConflictException("An offboarding process is already open for this employee.");

        var notice = request.NoticeDate ?? Today;
        employee.ChangeStatus(EmploymentStatus.Offboarding, notice, $"{request.ExitType}: {request.Reason}", currentUser.UserId);

        var record = new OffboardingRecord
        {
            OrganizationId = employee.OrganizationId, EmployeeId = employee.Id, ExitType = request.ExitType,
            Reason = request.Reason, NoticeDate = notice, LastWorkingDate = request.LastWorkingDate,
            InitiatedByUserId = currentUser.RequireUserId()
        };
        var titles = request.Tasks is { Count: > 0 } ? request.Tasks : OffboardingRecord.DefaultTasks;
        foreach (var title in titles)
        {
            record.Tasks.Add(new OffboardingTask
            {
                OrganizationId = record.OrganizationId, OffboardingRecordId = record.Id, Title = title.Trim(), DueDate = request.LastWorkingDate
            });
        }
        db.OffboardingRecords.Add(record);
        audit.Record("offboarding.initiated", nameof(OffboardingRecord), record.Id, new { employee.Id, request.ExitType, request.LastWorkingDate });
        await notifications.NotifyEmployeeAsync(employee.Id, NotificationType.Offboarding, "Exit process started",
            $"Your last working day is {request.LastWorkingDate:yyyy-MM-dd}. Exit tasks have been assigned.", nameof(OffboardingRecord), record.Id, true, ct);
        if (employee.ManagerId is { } managerId)
            await notifications.NotifyEmployeeAsync(managerId, NotificationType.Offboarding, "Team member exit",
                $"{employee.FullName} is leaving on {request.LastWorkingDate:yyyy-MM-dd}. Please plan the handover.", nameof(OffboardingRecord), record.Id, false, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(record.Id, ct);
    }

    public async Task<PagedResult<OffboardingDto>> ListAsync(OffboardingQuery query, CancellationToken ct)
    {
        var q = db.OffboardingRecords.AsNoTracking().Include(o => o.Tasks).Include(o => o.Employee).AsQueryable();
        if (query.Status.HasValue) q = q.Where(o => o.Status == query.Status);
        var page = await q.OrderByDescending(o => o.LastWorkingDate).ToPagedResultAsync(query.Page, query.PageSize, ct);
        return new PagedResult<OffboardingDto>(page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<OffboardingDto> GetAsync(Guid id, CancellationToken ct) => ToDto(await LoadAsync(id, false, ct));

    public async Task<OffboardingDto> CompleteTaskAsync(Guid id, CompleteTaskRequest request, CancellationToken ct)
    {
        var record = await LoadAsync(id, true, ct);
        record.CompleteTask(request.TaskId, currentUser.RequireUserId(), clock.GetUtcNow().UtcDateTime, request.Notes);
        audit.Record("offboarding.task_completed", nameof(OffboardingRecord), id, new { request.TaskId });
        await db.SaveChangesAsync(ct);
        return ToDto(record);
    }

    public async Task<OffboardingDto> CompleteAsync(Guid id, CancellationToken ct)
    {
        var record = await LoadAsync(id, true, ct);
        record.Complete(clock.GetUtcNow().UtcDateTime);
        var employee = await db.GetEmployeeAsync(record.EmployeeId, ct);
        var finalStatus = record.ExitType == ExitType.Resignation ? EmploymentStatus.Resigned : EmploymentStatus.Terminated;
        employee.ChangeStatus(finalStatus, record.LastWorkingDate, record.Reason, currentUser.UserId);
        employee.ExitDate = record.LastWorkingDate;

        // Access is revoked; the employee row, attendance, leave, payroll and reviews are all kept for history.
        if (employee.UserId is { } userId) await identity.SetActiveAsync(userId, false, ct);
        audit.Record("offboarding.completed", nameof(OffboardingRecord), id, new { employee.Id, finalStatus });
        await db.SaveChangesAsync(ct);
        return ToDto(record);
    }

    private async Task<OffboardingRecord> LoadAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = db.OffboardingRecords.Include(o => o.Tasks).Include(o => o.Employee).AsQueryable();
        if (!track) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(nameof(OffboardingRecord), id);
    }

    private static OffboardingDto ToDto(OffboardingRecord o) => new(o.Id, o.EmployeeId, o.Employee?.FullName ?? string.Empty,
        o.ExitType, o.Reason, o.NoticeDate, o.LastWorkingDate, o.Status, o.CompletedAtUtc,
        o.Tasks.OrderBy(t => t.DueDate).ThenBy(t => t.Title)
            .Select(t => new ChecklistTaskDto(t.Id, t.Title, null, t.DueDate, t.Status, t.CompletedAtUtc, t.Notes)).ToList());
}
