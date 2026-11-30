using System.Data;
using System.Reflection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Common;
using PeopleCore.Domain.Entities;
using PeopleCore.Infrastructure.Identity;

namespace PeopleCore.Infrastructure.Persistence;

/// <summary>
/// EF Core context. Multi-tenancy is enforced here at the data-access level:
/// <list type="number">
/// <item><b>Reads:</b> a global query filter on every <see cref="ITenantEntity"/> restricts rows to the
/// caller's organization (bypassed only for Super Admins without a selected organization and for background jobs).</item>
/// <item><b>Writes:</b> <see cref="SaveChangesAsync(CancellationToken)"/> stamps new tenant entities with the caller's
/// organization and rejects any insert/update/delete that targets another organization.</item>
/// </list>
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser, TimeProvider clock)
    : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>(options), IApplicationDbContext
{
    // Evaluated per query by EF Core (context members referenced from query filters become parameters).
    public Guid? CurrentOrganizationId => currentUser.OrganizationId;
    public bool BypassTenantFilter => currentUser.BypassesTenantFilter();

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<JobPosition> JobPositions => Set<JobPosition>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<EmploymentHistory> EmploymentHistories => Set<EmploymentHistory>();
    public DbSet<OnboardingRecord> OnboardingRecords => Set<OnboardingRecord>();
    public DbSet<OnboardingTask> OnboardingTasks => Set<OnboardingTask>();
    public DbSet<OffboardingRecord> OffboardingRecords => Set<OffboardingRecord>();
    public DbSet<OffboardingTask> OffboardingTasks => Set<OffboardingTask>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<AttendanceCorrection> AttendanceCorrections => Set<AttendanceCorrection>();
    public DbSet<LeaveType> LeaveTypes => Set<LeaveType>();
    public DbSet<LeavePolicy> LeavePolicies => Set<LeavePolicy>();
    public DbSet<LeaveBalance> LeaveBalances => Set<LeaveBalance>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();
    public DbSet<SalaryStructure> SalaryStructures => Set<SalaryStructure>();
    public DbSet<SalaryComponent> SalaryComponents => Set<SalaryComponent>();
    public DbSet<PayrollPeriod> PayrollPeriods => Set<PayrollPeriod>();
    public DbSet<PayrollRecord> PayrollRecords => Set<PayrollRecord>();
    public DbSet<PayrollAllowance> PayrollAllowances => Set<PayrollAllowance>();
    public DbSet<PayrollDeduction> PayrollDeductions => Set<PayrollDeduction>();
    public DbSet<PerformanceReviewCycle> PerformanceReviewCycles => Set<PerformanceReviewCycle>();
    public DbSet<PerformanceReview> PerformanceReviews => Set<PerformanceReview>();
    public DbSet<PerformanceRating> PerformanceRatings => Set<PerformanceRating>();
    public DbSet<CompanyPolicy> CompanyPolicies => Set<CompanyPolicy>();
    public DbSet<PolicyAcknowledgment> PolicyAcknowledgments => Set<PolicyAcknowledgment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // Money defaults to decimal(18,2); specific columns override precision in their configuration.
        builder.Properties<decimal>().HavePrecision(18, 2);
        // Enums are stored as readable strings.
        builder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        IdentityModelConfiguration.Configure(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entityType in builder.Model.GetEntityTypes().ToList())
        {
            var clr = entityType.ClrType;
            if (entityType.IsOwned()) continue;

            // Keys are generated in the domain (Guid.NewGuid()), never by the database. This also makes EF treat
            // new child entities discovered through navigations as Added.
            if (typeof(BaseEntity).IsAssignableFrom(clr))
                builder.Entity(clr).Property(nameof(BaseEntity.Id)).ValueGeneratedNever();

            if (typeof(ITenantEntity).IsAssignableFrom(clr))
            {
                builder.Entity(clr).HasOne(typeof(Organization), null).WithMany()
                    .HasForeignKey(nameof(ITenantEntity.OrganizationId)).OnDelete(DeleteBehavior.Restrict);

                typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!
                    .MakeGenericMethod(clr).Invoke(this, [builder]);
            }
        }
    }

    private void ApplyTenantFilter<TEntity>(ModelBuilder builder) where TEntity : class, ITenantEntity =>
        builder.Entity<TEntity>().HasQueryFilter(e => BypassTenantFilter || e.OrganizationId == CurrentOrganizationId);

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyTimestampsAndTenantGuard();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyTimestampsAndTenantGuard();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void ApplyTimestampsAndTenantGuard()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var bypass = BypassTenantFilter;
        var tenant = CurrentOrganizationId;

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is BaseEntity entity)
            {
                if (entry.State == EntityState.Added) entity.CreatedAtUtc = now;
                else if (entry.State == EntityState.Modified) entity.UpdatedAtUtc = now;
            }
            else if (entry.Entity is ApplicationUser user && entry.State == EntityState.Added && user.CreatedAtUtc == default)
            {
                user.CreatedAtUtc = now;
            }

            if (entry.Entity is not ITenantEntity tenantEntity || entry.State is EntityState.Unchanged or EntityState.Detached)
                continue;

            if (entry.State == EntityState.Added && tenantEntity.OrganizationId == Guid.Empty)
            {
                tenantEntity.OrganizationId = tenant
                    ?? throw new AppValidationException("organization", "An organization context is required to create this record.");
            }

            if (!bypass && tenantEntity.OrganizationId != tenant)
                throw new ForbiddenAccessException("Cross-organization write blocked.");

            if (entry.State == EntityState.Modified && entry.Property(nameof(ITenantEntity.OrganizationId)).IsModified)
                throw new ForbiddenAccessException("Records cannot be moved between organizations.");
        }
    }

    public async Task<IAppTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational() || Database.CurrentTransaction is not null)
            return NoopTransaction.Instance; // in-memory tests, or already inside an outer transaction
        var tx = await Database.BeginTransactionAsync(isolationLevel, cancellationToken);
        return new EfTransaction(tx);
    }

    private sealed class EfTransaction(IDbContextTransaction tx) : IAppTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default) => tx.CommitAsync(cancellationToken);
        public Task RollbackAsync(CancellationToken cancellationToken = default) => tx.RollbackAsync(cancellationToken);
        public ValueTask DisposeAsync() => tx.DisposeAsync();
    }

    private sealed class NoopTransaction : IAppTransaction
    {
        public static readonly NoopTransaction Instance = new();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class IdentityModelConfiguration
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<ApplicationUser>(b =>
        {
            b.ToTable("Users");
            b.Property(u => u.FullName).HasMaxLength(200).IsRequired();
            b.HasIndex(u => u.OrganizationId);
            b.HasIndex(u => u.EmployeeId).IsUnique().HasFilter("[EmployeeId] IS NOT NULL");
            b.HasOne<Organization>().WithMany().HasForeignKey(u => u.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ApplicationRole>(b =>
        {
            b.ToTable("Roles");
            b.Property(r => r.Description).HasMaxLength(300);
        });
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");
    }
}
