using System.Data;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Application.Common.Interfaces;

/// <summary>
/// Application-facing view of the EF Core context. Tenant query filters are applied by the implementation,
/// so every query against a tenant-owned set is automatically restricted to the caller's organization.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<Organization> Organizations { get; }
    DbSet<Department> Departments { get; }
    DbSet<JobPosition> JobPositions { get; }
    DbSet<Employee> Employees { get; }
    DbSet<EmploymentHistory> EmploymentHistories { get; }
    DbSet<OnboardingRecord> OnboardingRecords { get; }
    DbSet<OnboardingTask> OnboardingTasks { get; }
    DbSet<OffboardingRecord> OffboardingRecords { get; }
    DbSet<OffboardingTask> OffboardingTasks { get; }
    DbSet<AttendanceRecord> AttendanceRecords { get; }
    DbSet<AttendanceCorrection> AttendanceCorrections { get; }
    DbSet<LeaveType> LeaveTypes { get; }
    DbSet<LeavePolicy> LeavePolicies { get; }
    DbSet<LeaveBalance> LeaveBalances { get; }
    DbSet<LeaveRequest> LeaveRequests { get; }
    DbSet<SalaryStructure> SalaryStructures { get; }
    DbSet<SalaryComponent> SalaryComponents { get; }
    DbSet<PayrollPeriod> PayrollPeriods { get; }
    DbSet<PayrollRecord> PayrollRecords { get; }
    DbSet<PayrollAllowance> PayrollAllowances { get; }
    DbSet<PayrollDeduction> PayrollDeductions { get; }
    DbSet<PerformanceReviewCycle> PerformanceReviewCycles { get; }
    DbSet<PerformanceReview> PerformanceReviews { get; }
    DbSet<PerformanceRating> PerformanceRatings { get; }
    DbSet<CompanyPolicy> CompanyPolicies { get; }
    DbSet<PolicyAcknowledgment> PolicyAcknowledgments { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<SystemSetting> SystemSettings { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Starts a database transaction (no-op for non-relational test providers).</summary>
    Task<IAppTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default);
}

public interface IAppTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);
}
