using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Lifecycle;

public sealed record ChecklistTaskDto(Guid Id, string Title, string? Description, DateOnly DueDate, ChecklistTaskStatus Status,
    DateTime? CompletedAtUtc, string? Notes);

public sealed record OnboardingDto(Guid Id, Guid EmployeeId, string EmployeeName, DateOnly StartDate, DateOnly DueDate,
    OnboardingStatus Status, DateTime? CompletedAtUtc, int CompletedTasks, int TotalTasks, IReadOnlyList<ChecklistTaskDto> Tasks);

public sealed record CreateOnboardingRequest(Guid EmployeeId, DateOnly? StartDate, DateOnly DueDate, IReadOnlyList<string>? Tasks, string? Notes);

public sealed record AddOnboardingTaskRequest(string Title, string? Description, DateOnly? DueDate);

public sealed record CompleteTaskRequest(Guid TaskId, string? Notes);

public sealed class OnboardingQuery : PageQuery
{
    public OnboardingStatus? Status { get; set; }
    public Guid? EmployeeId { get; set; }
    public bool? Overdue { get; set; }
}

public sealed class CreateOnboardingRequestValidator : AbstractValidator<CreateOnboardingRequest>
{
    public CreateOnboardingRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.DueDate).GreaterThanOrEqualTo(x => x.StartDate ?? DateOnly.MinValue);
        RuleForEach(x => x.Tasks).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Tasks).Must(t => t == null || t.Count <= 50);
    }
}

public sealed class AddOnboardingTaskRequestValidator : AbstractValidator<AddOnboardingTaskRequest>
{
    public AddOnboardingTaskRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(1000);
    }
}

public sealed class CompleteTaskRequestValidator : AbstractValidator<CompleteTaskRequest>
{
    public CompleteTaskRequestValidator()
    {
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.Notes).MaximumLength(1000);
    }
}

public interface IOnboardingService
{
    Task<OnboardingDto> CreateAsync(CreateOnboardingRequest request, CancellationToken ct);
    Task<PagedResult<OnboardingDto>> ListAsync(OnboardingQuery query, CancellationToken ct);
    Task<OnboardingDto> GetAsync(Guid id, CancellationToken ct);
    Task<OnboardingDto> AddTaskAsync(Guid id, AddOnboardingTaskRequest request, CancellationToken ct);
    Task<OnboardingDto> CompleteTaskAsync(Guid id, CompleteTaskRequest request, CancellationToken ct);
}

public sealed class OnboardingService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    INotificationService notifications, TimeProvider clock) : IOnboardingService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<OnboardingDto> CreateAsync(CreateOnboardingRequest request, CancellationToken ct)
    {
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        if (employee.Status != EmploymentStatus.Onboarding)
            throw new AppValidationException("employeeId", "Onboarding can only be created for employees in Onboarding status.");
        if (await db.OnboardingRecords.AnyAsync(o => o.EmployeeId == employee.Id
                && (o.Status == OnboardingStatus.NotStarted || o.Status == OnboardingStatus.InProgress), ct))
            throw new ConflictException("This employee already has an open onboarding record.");

        var record = new OnboardingRecord
        {
            OrganizationId = employee.OrganizationId, EmployeeId = employee.Id,
            StartDate = request.StartDate ?? Today, DueDate = request.DueDate, Notes = request.Notes
        };
        var titles = request.Tasks is { Count: > 0 } ? request.Tasks : OnboardingRecord.DefaultTasks;
        foreach (var t in titles) record.AddTask(t.Trim(), request.DueDate);
        db.OnboardingRecords.Add(record);

        audit.Record("onboarding.created", nameof(OnboardingRecord), record.Id, new { employee.Id, tasks = record.Tasks.Count });
        await notifications.NotifyEmployeeAsync(employee.Id, NotificationType.Onboarding, "Onboarding tasks assigned",
            $"You have {record.Tasks.Count} onboarding task(s) due by {record.DueDate:yyyy-MM-dd}.", nameof(OnboardingRecord), record.Id, true, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(record.Id, ct);
    }

    public async Task<PagedResult<OnboardingDto>> ListAsync(OnboardingQuery query, CancellationToken ct)
    {
        var q = db.OnboardingRecords.AsNoTracking().Include(o => o.Tasks).Include(o => o.Employee).AsQueryable();
        var visible = await scope.VisibleEmployeeIdsAsync(ct);
        if (visible is not null) q = q.Where(o => visible.Contains(o.EmployeeId));
        if (query.Status.HasValue) q = q.Where(o => o.Status == query.Status);
        if (query.EmployeeId.HasValue) q = q.Where(o => o.EmployeeId == query.EmployeeId);
        if (query.Overdue == true)
        {
            var today = Today;
            q = q.Where(o => o.DueDate < today && (o.Status == OnboardingStatus.NotStarted || o.Status == OnboardingStatus.InProgress));
        }

        var page = await q.OrderByDescending(o => o.StartDate).ToPagedResultAsync(query.Page, query.PageSize, ct);
        return new PagedResult<OnboardingDto>(page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<OnboardingDto> GetAsync(Guid id, CancellationToken ct) => ToDto(await LoadAsync(id, track: false, ct));

    public async Task<OnboardingDto> AddTaskAsync(Guid id, AddOnboardingTaskRequest request, CancellationToken ct)
    {
        var record = await LoadAsync(id, track: true, ct);
        var task = record.AddTask(request.Title.Trim(), request.DueDate, request.Description);
        db.OnboardingTasks.Add(task);
        audit.Record("onboarding.task_added", nameof(OnboardingRecord), id, new { task.Title });
        await db.SaveChangesAsync(ct);
        return ToDto(record);
    }

    public async Task<OnboardingDto> CompleteTaskAsync(Guid id, CompleteTaskRequest request, CancellationToken ct)
    {
        var record = await LoadAsync(id, track: true, ct);
        var isOwner = record.EmployeeId == currentUser.EmployeeId;
        if (!isOwner && !currentUser.IsHrOrAbove())
            throw new ForbiddenAccessException("Only HR or the onboarding employee can complete onboarding tasks.");

        var finished = record.CompleteTask(request.TaskId, currentUser.RequireUserId(), clock.GetUtcNow().UtcDateTime, request.Notes);
        audit.Record("onboarding.task_completed", nameof(OnboardingRecord), id, new { request.TaskId });

        if (finished)
        {
            var employee = await db.GetEmployeeAsync(record.EmployeeId, ct);
            if (employee.Status == EmploymentStatus.Onboarding)
                employee.ChangeStatus(EmploymentStatus.Active, Today, "Onboarding completed", currentUser.UserId);
            audit.Record("onboarding.completed", nameof(OnboardingRecord), id, new { record.EmployeeId });
            await notifications.NotifyRoleAsync(record.OrganizationId, Roles.HrAdmin, NotificationType.Onboarding,
                "Onboarding completed", $"{employee.FullName} has completed onboarding.", nameof(OnboardingRecord), id, false, ct);
        }
        await db.SaveChangesAsync(ct);
        return ToDto(record);
    }

    private async Task<OnboardingRecord> LoadAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = db.OnboardingRecords.Include(o => o.Tasks).Include(o => o.Employee).AsQueryable();
        if (!track) q = q.AsNoTracking();
        var record = await q.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(nameof(OnboardingRecord), id);
        await scope.EnsureCanViewEmployeeAsync(record.EmployeeId, ct);
        return record;
    }

    private static OnboardingDto ToDto(OnboardingRecord o)
    {
        var tasks = o.Tasks.OrderBy(t => t.SortOrder)
            .Select(t => new ChecklistTaskDto(t.Id, t.Title, t.Description, t.DueDate, t.Status, t.CompletedAtUtc, t.Notes)).ToList();
        return new OnboardingDto(o.Id, o.EmployeeId, o.Employee?.FullName ?? string.Empty, o.StartDate, o.DueDate, o.Status, o.CompletedAtUtc,
            tasks.Count(t => t.Status != ChecklistTaskStatus.Pending), tasks.Count, tasks);
    }
}
