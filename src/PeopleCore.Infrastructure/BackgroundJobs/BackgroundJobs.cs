using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Infrastructure.Persistence;

namespace PeopleCore.Infrastructure.BackgroundJobs;

public sealed class BackgroundJobOptions
{
    public const string Section = "BackgroundJobs";
    public bool Enabled { get; set; } = true;
    public int NotificationDispatchSeconds { get; set; } = 30;
    public int RefreshTokenCleanupHours { get; set; } = 6;
    public int ReminderCheckMinutes { get; set; } = 60;
    /// <summary>Organization-agnostic UTC hour after which the daily reminder/summary batch may run.</summary>
    public int DailyRunHourUtc { get; set; } = 6;
}

/// <summary>Base class: runs <see cref="RunOnceAsync"/> on a fixed interval inside a fresh DI scope.
/// Hosted services run without an HttpContext, so they execute in the trusted system context.</summary>
public abstract class PeriodicJob(IServiceScopeFactory scopes, IOptions<BackgroundJobOptions> options, ILogger logger) : BackgroundService
{
    protected abstract TimeSpan Interval { get; }
    protected abstract string Name { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Background job {Job} disabled by configuration", Name);
            return;
        }
        // Small delay so startup (migrations/seeding) completes first.
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background job {Job} failed", Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    protected internal abstract Task RunOnceAsync(IServiceProvider services, CancellationToken ct);
}

/// <summary>Deletes expired and long-revoked refresh tokens.</summary>
public sealed class RefreshTokenCleanupJob(IServiceScopeFactory scopes, IOptions<BackgroundJobOptions> options, ILogger<RefreshTokenCleanupJob> logger)
    : PeriodicJob(scopes, options, logger)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(Math.Max(1, options.Value.RefreshTokenCleanupHours));
    protected override string Name => "refresh-token-cleanup";

    protected internal override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var expiredBefore = now.AddDays(-1);
        var revokedBefore = now.AddDays(-7);
        var deleted = await db.RefreshTokens
            .Where(t => t.ExpiresAtUtc < expiredBefore || (t.RevokedAtUtc != null && t.RevokedAtUtc < revokedBefore))
            .ExecuteDeleteAsync(ct);
        if (deleted > 0) logger.LogInformation("Removed {Count} expired/revoked refresh tokens", deleted);
    }
}

/// <summary>Delivers e-mail copies of notifications (payroll, leave decisions, onboarding ...) through <see cref="IEmailSender"/>.</summary>
public sealed class NotificationDispatchJob(IServiceScopeFactory scopes, IOptions<BackgroundJobOptions> options, ILogger<NotificationDispatchJob> logger)
    : PeriodicJob(scopes, options, logger)
{
    private const int BatchSize = 50;
    private const int MaxAttempts = 5;
    protected override TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(5, options.Value.NotificationDispatchSeconds));
    protected override string Name => "notification-dispatch";

    protected internal override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var email = services.GetRequiredService<IEmailSender>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var batch = await db.Notifications
            .Where(n => n.SendEmail && n.EmailSentAtUtc == null && n.EmailAttempts < MaxAttempts)
            .OrderBy(n => n.CreatedAtUtc).Take(BatchSize).ToListAsync(ct);
        if (batch.Count == 0) return;

        var userIds = batch.Select(n => n.RecipientUserId).Distinct().ToList();
        var addresses = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.IsActive)
            .ToDictionaryAsync(u => u.Id, u => u.Email, ct);

        foreach (var n in batch)
        {
            n.EmailAttempts++;
            if (!addresses.TryGetValue(n.RecipientUserId, out var address) || string.IsNullOrEmpty(address))
            {
                n.SendEmail = false; // inactive or missing recipient: stop retrying
                continue;
            }
            try
            {
                await email.SendAsync(address, n.Title, n.Message, ct);
                n.EmailSentAtUtc = now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Email delivery failed for notification {NotificationId}", n.Id);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Once per day: onboarding deadline reminders, stale leave-request reminders, policy acknowledgment reminders
/// and an HR summary notification per organization.
/// </summary>
public sealed class HrReminderJob(IServiceScopeFactory scopes, IOptions<BackgroundJobOptions> options, ILogger<HrReminderJob> logger)
    : PeriodicJob(scopes, options, logger)
{
    internal const string LastRunKey = "jobs:hr-reminders:last-run-date";
    protected override TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(1, options.Value.ReminderCheckMinutes));
    protected override string Name => "hr-reminders";

    protected internal override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var notifications = services.GetRequiredService<INotificationService>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        if (now.Hour < options.Value.DailyRunHourUtc) return;

        var marker = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == LastRunKey, ct);
        if (marker?.Value == today.ToString("O")) return; // already ran today
        if (marker is null)
        {
            marker = new SystemSetting { Key = LastRunKey, Description = "Last date the daily HR reminder batch ran (UTC)." };
            db.SystemSettings.Add(marker);
        }
        marker.Value = today.ToString("O");

        var count = 0;
        count += await OnboardingRemindersAsync(db, notifications, today, ct);
        count += await LeaveRemindersAsync(db, notifications, now, ct);
        count += await PolicyRemindersAsync(db, notifications, today, ct);
        count += await HrSummariesAsync(db, notifications, today, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Daily HR reminder batch created {Count} notifications", count);
    }

    private static async Task<int> OnboardingRemindersAsync(AppDbContext db, INotificationService n, DateOnly today, CancellationToken ct)
    {
        var soon = today.AddDays(2);
        var due = await db.OnboardingRecords.AsNoTracking()
            .Where(o => (o.Status == OnboardingStatus.NotStarted || o.Status == OnboardingStatus.InProgress) && o.DueDate <= soon)
            .Select(o => new { o.Id, o.EmployeeId, o.DueDate, Pending = o.Tasks.Count(t => t.Status == ChecklistTaskStatus.Pending) })
            .ToListAsync(ct);
        foreach (var o in due)
            await n.NotifyEmployeeAsync(o.EmployeeId, NotificationType.Onboarding,
                o.DueDate < today ? "Onboarding overdue" : "Onboarding due soon",
                $"You have {o.Pending} onboarding task(s) due {o.DueDate:yyyy-MM-dd}.", nameof(OnboardingRecord), o.Id, true, ct);
        return due.Count;
    }

    private static async Task<int> LeaveRemindersAsync(AppDbContext db, INotificationService n, DateTime now, CancellationToken ct)
    {
        var staleBefore = now.AddHours(-48);
        var stale = await db.LeaveRequests.AsNoTracking()
            .Where(r => r.Status == LeaveRequestStatus.PENDING && r.CreatedAtUtc < staleBefore)
            .GroupBy(r => r.OrganizationId).Select(g => new { OrganizationId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        foreach (var s in stale)
            await n.NotifyRoleAsync(s.OrganizationId, Roles.HrAdmin, NotificationType.LeaveSubmitted, "Leave requests awaiting review",
                $"{s.Count} leave request(s) have been pending for more than 48 hours.", null, null, true, ct);
        return stale.Count;
    }

    private static async Task<int> PolicyRemindersAsync(AppDbContext db, INotificationService n, DateOnly today, CancellationToken ct)
    {
        var horizon = today.AddDays(3);
        var policies = await db.CompanyPolicies.AsNoTracking()
            .Where(p => p.Status == PolicyStatus.Published && p.RequiresAcknowledgment && p.AcknowledgmentDueDate != null && p.AcknowledgmentDueDate <= horizon)
            .Select(p => new { p.Id, p.OrganizationId, p.Title, p.Version, p.AcknowledgmentDueDate })
            .ToListAsync(ct);
        var sent = 0;
        foreach (var p in policies)
        {
            var pendingUsers = await db.Employees.AsNoTracking()
                .Where(e => e.OrganizationId == p.OrganizationId && Employee.CurrentStatuses.Contains(e.Status) && e.UserId != null
                            && !db.PolicyAcknowledgments.Any(a => a.PolicyId == p.Id && a.EmployeeId == e.Id && a.PolicyVersion == p.Version))
                .Select(e => e.UserId!.Value).ToListAsync(ct);
            foreach (var userId in pendingUsers)
            {
                await n.NotifyUserAsync(userId, p.OrganizationId, NotificationType.PolicyAcknowledgment, "Policy acknowledgment reminder",
                    $"Please acknowledge \"{p.Title}\" (due {p.AcknowledgmentDueDate:yyyy-MM-dd}).", nameof(CompanyPolicy), p.Id, true, ct);
                sent++;
            }
        }
        return sent;
    }

    private static async Task<int> HrSummariesAsync(AppDbContext db, INotificationService n, DateOnly today, CancellationToken ct)
    {
        var orgs = await db.Organizations.AsNoTracking().Where(o => o.IsActive).Select(o => o.Id).ToListAsync(ct);
        foreach (var orgId in orgs)
        {
            var pendingLeave = await db.LeaveRequests.CountAsync(r => r.OrganizationId == orgId && r.Status == LeaveRequestStatus.PENDING, ct);
            var openOnboarding = await db.OnboardingRecords.CountAsync(o => o.OrganizationId == orgId
                && (o.Status == OnboardingStatus.NotStarted || o.Status == OnboardingStatus.InProgress), ct);
            var pendingCorrections = await db.AttendanceCorrections.CountAsync(c => c.OrganizationId == orgId && c.Status == CorrectionStatus.Pending, ct);
            var openOffboarding = await db.OffboardingRecords.CountAsync(o => o.OrganizationId == orgId
                && (o.Status == OffboardingStatus.Initiated || o.Status == OffboardingStatus.InProgress), ct);
            await n.NotifyRoleAsync(orgId, Roles.HrAdmin, NotificationType.Summary, $"HR summary for {today:yyyy-MM-dd}",
                $"Pending leave: {pendingLeave} · Open onboarding: {openOnboarding} · Open offboarding: {openOffboarding} · Pending attendance corrections: {pendingCorrections}.",
                null, null, false, ct);
        }
        return orgs.Count;
    }
}
