using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Infrastructure.Persistence.Configurations;

public sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> b)
    {
        b.ToTable("Organizations");
        b.Property(o => o.Name).HasMaxLength(200).IsRequired();
        b.Property(o => o.Code).HasMaxLength(10).IsRequired();
        b.Property(o => o.Industry).HasMaxLength(100);
        b.Property(o => o.ContactEmail).HasMaxLength(256);
        b.Property(o => o.Address).HasMaxLength(500);
        b.HasIndex(o => o.Code).IsUnique();
        b.HasIndex(o => o.Name);

        // Settings are a value object stored as columns on the Organizations table.
        b.OwnsOne(o => o.Settings, s =>
        {
            s.Property(x => x.TimeZoneId).HasColumnName("TimeZoneId").HasMaxLength(64).IsRequired();
            s.Property(x => x.WorkdayStart).HasColumnName("WorkdayStart");
            s.Property(x => x.WorkdayEnd).HasColumnName("WorkdayEnd");
            s.Property(x => x.LateGraceMinutes).HasColumnName("LateGraceMinutes");
            s.Property(x => x.EarlyDepartureGraceMinutes).HasColumnName("EarlyDepartureGraceMinutes");
            s.Property(x => x.CurrencyCode).HasColumnName("CurrencyCode").HasMaxLength(3).IsFixedLength().IsRequired();
            s.Property(x => x.StandardWorkingDaysPerMonth).HasColumnName("StandardWorkingDaysPerMonth");
            s.Property(x => x.DeductUnpaidLeaveInPayroll).HasColumnName("DeductUnpaidLeaveInPayroll");
            s.Property(x => x.PolicyAcknowledgmentDays).HasColumnName("PolicyAcknowledgmentDays");
        });
        b.Navigation(o => o.Settings).IsRequired();
    }
}

public sealed class DepartmentConfiguration : IEntityTypeConfiguration<Department>
{
    public void Configure(EntityTypeBuilder<Department> b)
    {
        b.ToTable("Departments");
        b.Property(d => d.Name).HasMaxLength(150).IsRequired();
        b.Property(d => d.Code).HasMaxLength(20).IsRequired();
        b.Property(d => d.Description).HasMaxLength(1000);
        b.HasIndex(d => new { d.OrganizationId, d.Code }).IsUnique();
        b.HasIndex(d => new { d.OrganizationId, d.Name }).IsUnique();
        b.HasIndex(d => d.ManagerEmployeeId);
        b.HasOne(d => d.ManagerEmployee).WithMany().HasForeignKey(d => d.ManagerEmployeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class JobPositionConfiguration : IEntityTypeConfiguration<JobPosition>
{
    public void Configure(EntityTypeBuilder<JobPosition> b)
    {
        b.ToTable("JobPositions", t => t.HasCheckConstraint("CK_JobPositions_SalaryRange", "[MaxSalary] >= [MinSalary] AND [MinSalary] >= 0"));
        b.Property(p => p.Title).HasMaxLength(150).IsRequired();
        b.Property(p => p.Code).HasMaxLength(30).IsRequired();
        b.Property(p => p.Description).HasMaxLength(2000);
        b.Property(p => p.Level).HasMaxLength(50);
        b.HasIndex(p => new { p.OrganizationId, p.Code }).IsUnique();
        b.HasIndex(p => new { p.OrganizationId, p.IsActive });
        b.HasOne(p => p.Department).WithMany().HasForeignKey(p => p.DepartmentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EmployeeConfiguration : IEntityTypeConfiguration<Employee>
{
    public void Configure(EntityTypeBuilder<Employee> b)
    {
        b.ToTable("Employees");
        b.Ignore(e => e.FullName);
        b.Ignore(e => e.IsCurrent);
        b.Property(e => e.EmployeeNumber).HasMaxLength(30).IsRequired();
        b.Property(e => e.FirstName).HasMaxLength(100).IsRequired();
        b.Property(e => e.LastName).HasMaxLength(100).IsRequired();
        b.Property(e => e.WorkEmail).HasMaxLength(256).IsRequired();
        b.Property(e => e.PhoneNumber).HasMaxLength(30);
        b.Property(e => e.AddressLine).HasMaxLength(300);
        b.Property(e => e.City).HasMaxLength(100);
        b.Property(e => e.Country).HasMaxLength(100);
        b.Property(e => e.EmergencyContactName).HasMaxLength(200);
        b.Property(e => e.EmergencyContactPhone).HasMaxLength(30);

        // Duplicate employee identifiers and work emails are prevented per organization.
        b.HasIndex(e => new { e.OrganizationId, e.EmployeeNumber }).IsUnique();
        b.HasIndex(e => new { e.OrganizationId, e.WorkEmail }).IsUnique();
        b.HasIndex(e => new { e.OrganizationId, e.Status });
        b.HasIndex(e => new { e.OrganizationId, e.DepartmentId });
        b.HasIndex(e => new { e.OrganizationId, e.LastName, e.FirstName });
        b.HasIndex(e => e.UserId).IsUnique().HasFilter("[UserId] IS NOT NULL");

        b.HasOne(e => e.Department).WithMany(d => d.Employees).HasForeignKey(e => e.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.JobPosition).WithMany().HasForeignKey(e => e.JobPositionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.Manager).WithMany().HasForeignKey(e => e.ManagerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.SalaryStructure).WithMany().HasForeignKey(e => e.SalaryStructureId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(e => e.History).WithOne(h => h.Employee).HasForeignKey(h => h.EmployeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EmploymentHistoryConfiguration : IEntityTypeConfiguration<EmploymentHistory>
{
    public void Configure(EntityTypeBuilder<EmploymentHistory> b)
    {
        b.ToTable("EmploymentHistories");
        b.Property(h => h.FromValue).HasMaxLength(200);
        b.Property(h => h.ToValue).HasMaxLength(200);
        b.Property(h => h.Reason).HasMaxLength(1000);
        b.HasIndex(h => new { h.EmployeeId, h.EffectiveDate });
    }
}

public sealed class OnboardingRecordConfiguration : IEntityTypeConfiguration<OnboardingRecord>
{
    public void Configure(EntityTypeBuilder<OnboardingRecord> b)
    {
        b.ToTable("OnboardingRecords", t => t.HasCheckConstraint("CK_Onboarding_Dates", "[DueDate] >= [StartDate]"));
        b.Property(o => o.Notes).HasMaxLength(2000);
        b.HasIndex(o => o.EmployeeId);
        b.HasIndex(o => new { o.OrganizationId, o.Status, o.DueDate });
        b.HasOne(o => o.Employee).WithMany().HasForeignKey(o => o.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(o => o.Tasks).WithOne(t => t.OnboardingRecord).HasForeignKey(t => t.OnboardingRecordId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OnboardingTaskConfiguration : IEntityTypeConfiguration<OnboardingTask>
{
    public void Configure(EntityTypeBuilder<OnboardingTask> b)
    {
        b.ToTable("OnboardingTasks");
        b.Property(t => t.Title).HasMaxLength(200).IsRequired();
        b.Property(t => t.Description).HasMaxLength(1000);
        b.Property(t => t.Notes).HasMaxLength(1000);
        b.HasIndex(t => new { t.OnboardingRecordId, t.SortOrder });
    }
}

public sealed class OffboardingRecordConfiguration : IEntityTypeConfiguration<OffboardingRecord>
{
    public void Configure(EntityTypeBuilder<OffboardingRecord> b)
    {
        b.ToTable("OffboardingRecords", t => t.HasCheckConstraint("CK_Offboarding_Dates", "[LastWorkingDate] >= [NoticeDate]"));
        b.Property(o => o.Reason).HasMaxLength(1000).IsRequired();
        b.HasIndex(o => o.EmployeeId);
        b.HasIndex(o => new { o.OrganizationId, o.Status });
        b.HasOne(o => o.Employee).WithMany().HasForeignKey(o => o.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(o => o.Tasks).WithOne(t => t.OffboardingRecord).HasForeignKey(t => t.OffboardingRecordId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OffboardingTaskConfiguration : IEntityTypeConfiguration<OffboardingTask>
{
    public void Configure(EntityTypeBuilder<OffboardingTask> b)
    {
        b.ToTable("OffboardingTasks");
        b.Property(t => t.Title).HasMaxLength(200).IsRequired();
        b.Property(t => t.Notes).HasMaxLength(1000);
    }
}
