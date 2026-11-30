using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Entities;

/// <summary>Onboarding checklist for a newly hired employee.</summary>
public class OnboardingRecord : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly DueDate { get; set; }
    public OnboardingStatus Status { get; set; } = OnboardingStatus.NotStarted;
    public DateTime? CompletedAtUtc { get; set; }
    public string? Notes { get; set; }
    public ICollection<OnboardingTask> Tasks { get; set; } = new List<OnboardingTask>();

    public static readonly string[] DefaultTasks =
    [
        "Complete employee profile",
        "Submit required documents",
        "Complete policy acknowledgment",
        "Set up company account",
        "Complete orientation"
    ];

    public OnboardingTask AddTask(string title, DateOnly? dueDate, string? description = null)
    {
        if (Status is OnboardingStatus.Completed or OnboardingStatus.Cancelled)
            throw new DomainException("onboarding_closed", "Cannot add tasks to a closed onboarding record.");
        var task = new OnboardingTask
        {
            OrganizationId = OrganizationId,
            OnboardingRecordId = Id,
            Title = title,
            Description = description,
            DueDate = dueDate ?? DueDate,
            SortOrder = Tasks.Count + 1
        };
        Tasks.Add(task);
        return task;
    }

    /// <summary>Completes a task and recalculates the record status. Returns true if the whole onboarding is now complete.</summary>
    public bool CompleteTask(Guid taskId, Guid completedByUserId, DateTime nowUtc, string? notes)
    {
        if (Status is OnboardingStatus.Completed or OnboardingStatus.Cancelled)
            throw new DomainException("onboarding_closed", "Onboarding is already closed.");
        var task = Tasks.FirstOrDefault(t => t.Id == taskId)
                   ?? throw new DomainException("task_not_found", "Task does not belong to this onboarding record.");
        if (task.Status != ChecklistTaskStatus.Pending)
            throw new DomainException("task_already_closed", "Task is already completed.");

        task.Status = ChecklistTaskStatus.Completed;
        task.CompletedAtUtc = nowUtc;
        task.CompletedByUserId = completedByUserId;
        task.Notes = notes ?? task.Notes;

        if (Tasks.All(t => t.Status != ChecklistTaskStatus.Pending))
        {
            Status = OnboardingStatus.Completed;
            CompletedAtUtc = nowUtc;
            return true;
        }

        Status = OnboardingStatus.InProgress;
        return false;
    }
}

public class OnboardingTask : TenantEntity
{
    public Guid OnboardingRecordId { get; set; }
    public OnboardingRecord? OnboardingRecord { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateOnly DueDate { get; set; }
    public int SortOrder { get; set; }
    public ChecklistTaskStatus Status { get; set; } = ChecklistTaskStatus.Pending;
    public DateTime? CompletedAtUtc { get; set; }
    public Guid? CompletedByUserId { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Exit process for an employee (resignation, termination ...). Historical records are preserved.</summary>
public class OffboardingRecord : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public ExitType ExitType { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateOnly NoticeDate { get; set; }
    public DateOnly LastWorkingDate { get; set; }
    public OffboardingStatus Status { get; set; } = OffboardingStatus.Initiated;
    public DateTime? CompletedAtUtc { get; set; }
    public Guid InitiatedByUserId { get; set; }
    public ICollection<OffboardingTask> Tasks { get; set; } = new List<OffboardingTask>();

    public static readonly string[] DefaultTasks =
    [
        "Return company equipment",
        "Knowledge transfer / handover",
        "Final payroll settlement",
        "Exit interview",
        "Revoke system access"
    ];

    public bool CompleteTask(Guid taskId, Guid userId, DateTime nowUtc, string? notes)
    {
        if (Status is OffboardingStatus.Completed or OffboardingStatus.Cancelled)
            throw new DomainException("offboarding_closed", "Offboarding is already closed.");
        var task = Tasks.FirstOrDefault(t => t.Id == taskId)
                   ?? throw new DomainException("task_not_found", "Task does not belong to this offboarding record.");
        if (task.Status != ChecklistTaskStatus.Pending)
            throw new DomainException("task_already_closed", "Task is already completed.");
        task.Status = ChecklistTaskStatus.Completed;
        task.CompletedAtUtc = nowUtc;
        task.CompletedByUserId = userId;
        task.Notes = notes ?? task.Notes;
        Status = OffboardingStatus.InProgress;
        return Tasks.All(t => t.Status != ChecklistTaskStatus.Pending);
    }

    public void Complete(DateTime nowUtc)
    {
        if (Tasks.Any(t => t.Status == ChecklistTaskStatus.Pending))
            throw new DomainException("offboarding_tasks_pending", "All exit tasks must be completed or waived first.");
        if (Status is OffboardingStatus.Completed or OffboardingStatus.Cancelled)
            throw new InvalidStatusTransitionException(nameof(OffboardingRecord), Status.ToString(), nameof(OffboardingStatus.Completed));
        Status = OffboardingStatus.Completed;
        CompletedAtUtc = nowUtc;
    }
}

public class OffboardingTask : TenantEntity
{
    public Guid OffboardingRecordId { get; set; }
    public OffboardingRecord? OffboardingRecord { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateOnly DueDate { get; set; }
    public ChecklistTaskStatus Status { get; set; } = ChecklistTaskStatus.Pending;
    public DateTime? CompletedAtUtc { get; set; }
    public Guid? CompletedByUserId { get; set; }
    public string? Notes { get; set; }
}
