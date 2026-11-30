using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Infrastructure.Persistence.Configurations;

public sealed class AttendanceRecordConfiguration : IEntityTypeConfiguration<AttendanceRecord>
{
    public void Configure(EntityTypeBuilder<AttendanceRecord> b)
    {
        b.ToTable("AttendanceRecords", t =>
        {
            t.HasCheckConstraint("CK_Attendance_TimeRange", "[ClockOutUtc] IS NULL OR [ClockOutUtc] > [ClockInUtc]");
            t.HasCheckConstraint("CK_Attendance_Hours", "[TotalHours] IS NULL OR ([TotalHours] >= 0 AND [TotalHours] <= 24)");
        });
        b.Ignore(a => a.IsOpen);
        b.Property(a => a.TotalHours).HasPrecision(5, 2);
        b.Property(a => a.Notes).HasMaxLength(1000);
        b.Property(a => a.RowVersion).IsRowVersion();
        // One record per employee per work day, and at most one open (un-clocked-out) session per employee.
        b.HasIndex(a => new { a.EmployeeId, a.WorkDate }).IsUnique();
        b.HasIndex(a => a.EmployeeId).IsUnique()
            .HasFilter("[ClockInUtc] IS NOT NULL AND [ClockOutUtc] IS NULL")
            .HasDatabaseName("UX_Attendance_OneOpenClockIn");
        b.HasIndex(a => new { a.OrganizationId, a.WorkDate });
        b.HasOne(a => a.Employee).WithMany().HasForeignKey(a => a.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(a => a.Corrections).WithOne(c => c.AttendanceRecord).HasForeignKey(c => c.AttendanceRecordId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AttendanceCorrectionConfiguration : IEntityTypeConfiguration<AttendanceCorrection>
{
    public void Configure(EntityTypeBuilder<AttendanceCorrection> b)
    {
        b.ToTable("AttendanceCorrections");
        b.Property(c => c.Reason).HasMaxLength(500).IsRequired();
        b.Property(c => c.ReviewNote).HasMaxLength(500);
        b.HasIndex(c => new { c.EmployeeId, c.WorkDate });
        b.HasIndex(c => new { c.OrganizationId, c.Status });
        b.HasOne(c => c.Employee).WithMany().HasForeignKey(c => c.EmployeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LeaveTypeConfiguration : IEntityTypeConfiguration<LeaveType>
{
    public void Configure(EntityTypeBuilder<LeaveType> b)
    {
        b.ToTable("LeaveTypes");
        b.Property(t => t.Name).HasMaxLength(100).IsRequired();
        b.Property(t => t.Code).HasMaxLength(20).IsRequired();
        b.Property(t => t.Description).HasMaxLength(500);
        b.HasIndex(t => new { t.OrganizationId, t.Code }).IsUnique();
        b.HasOne(t => t.Policy).WithOne(p => p.LeaveType).HasForeignKey<LeavePolicy>(p => p.LeaveTypeId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class LeavePolicyConfiguration : IEntityTypeConfiguration<LeavePolicy>
{
    public void Configure(EntityTypeBuilder<LeavePolicy> b)
    {
        b.ToTable("LeavePolicies", t => t.HasCheckConstraint("CK_LeavePolicies_NonNegative",
            "[AnnualAllocationDays] >= 0 AND [MaxNegativeBalanceDays] >= 0 AND [CarryForwardLimitDays] >= 0"));
        b.Property(p => p.AnnualAllocationDays).HasPrecision(6, 2);
        b.Property(p => p.MaxNegativeBalanceDays).HasPrecision(6, 2);
        b.Property(p => p.CarryForwardLimitDays).HasPrecision(6, 2);
        b.HasIndex(p => p.LeaveTypeId).IsUnique();
    }
}

public sealed class LeaveBalanceConfiguration : IEntityTypeConfiguration<LeaveBalance>
{
    public void Configure(EntityTypeBuilder<LeaveBalance> b)
    {
        b.ToTable("LeaveBalances", t => t.HasCheckConstraint("CK_LeaveBalances_NonNegative",
            "[AllocatedDays] >= 0 AND [CarriedOverDays] >= 0 AND [UsedDays] >= 0 AND [PendingDays] >= 0"));
        b.Ignore(x => x.AvailableDays);
        b.Property(x => x.AllocatedDays).HasPrecision(6, 2);
        b.Property(x => x.CarriedOverDays).HasPrecision(6, 2);
        b.Property(x => x.UsedDays).HasPrecision(6, 2);
        b.Property(x => x.PendingDays).HasPrecision(6, 2);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.EmployeeId, x.LeaveTypeId, x.Year }).IsUnique();
        b.HasIndex(x => new { x.OrganizationId, x.Year });
        b.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.LeaveType).WithMany().HasForeignKey(x => x.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LeaveRequestConfiguration : IEntityTypeConfiguration<LeaveRequest>
{
    public void Configure(EntityTypeBuilder<LeaveRequest> b)
    {
        b.ToTable("LeaveRequests", t =>
        {
            t.HasCheckConstraint("CK_LeaveRequests_Dates", "[EndDate] >= [StartDate]");
            t.HasCheckConstraint("CK_LeaveRequests_Days", "[Days] > 0");
        });
        b.Ignore(r => r.Range);
        b.Property(r => r.Days).HasPrecision(6, 2);
        b.Property(r => r.Reason).HasMaxLength(1000);
        b.Property(r => r.DecisionNote).HasMaxLength(1000);
        b.Property(r => r.CancellationReason).HasMaxLength(500);
        b.Property(r => r.RowVersion).IsRowVersion();
        b.HasIndex(r => new { r.EmployeeId, r.StartDate, r.EndDate });
        b.HasIndex(r => new { r.OrganizationId, r.Status });
        b.HasOne(r => r.Employee).WithMany().HasForeignKey(r => r.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(r => r.LeaveType).WithMany().HasForeignKey(r => r.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SalaryStructureConfiguration : IEntityTypeConfiguration<SalaryStructure>
{
    public void Configure(EntityTypeBuilder<SalaryStructure> b)
    {
        b.ToTable("SalaryStructures", t => t.HasCheckConstraint("CK_SalaryStructures_Basic", "[BasicSalary] >= 0"));
        b.Property(s => s.Name).HasMaxLength(100).IsRequired();
        b.Property(s => s.Code).HasMaxLength(30).IsRequired();
        b.Property(s => s.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.HasIndex(s => new { s.OrganizationId, s.Code }).IsUnique();
        b.HasMany(s => s.Components).WithOne(c => c.SalaryStructure).HasForeignKey(c => c.SalaryStructureId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SalaryComponentConfiguration : IEntityTypeConfiguration<SalaryComponent>
{
    public void Configure(EntityTypeBuilder<SalaryComponent> b)
    {
        b.ToTable("SalaryComponents", t => t.HasCheckConstraint("CK_SalaryComponents_Value", "[Value] >= 0"));
        b.Property(c => c.Name).HasMaxLength(100).IsRequired();
        b.Property(c => c.Value).HasPrecision(18, 4);
    }
}

public sealed class PayrollPeriodConfiguration : IEntityTypeConfiguration<PayrollPeriod>
{
    public void Configure(EntityTypeBuilder<PayrollPeriod> b)
    {
        b.ToTable("PayrollPeriods", t => t.HasCheckConstraint("CK_PayrollPeriods_Dates", "[EndDate] >= [StartDate]"));
        b.Property(p => p.Name).HasMaxLength(100).IsRequired();
        b.HasIndex(p => new { p.OrganizationId, p.StartDate, p.EndDate }).IsUnique();
        b.HasMany(p => p.Records).WithOne(r => r.PayrollPeriod).HasForeignKey(r => r.PayrollPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PayrollRecordConfiguration : IEntityTypeConfiguration<PayrollRecord>
{
    public void Configure(EntityTypeBuilder<PayrollRecord> b)
    {
        b.ToTable("PayrollRecords", t =>
        {
            t.HasCheckConstraint("CK_PayrollRecords_Gross", "[GrossSalary] = [BasicSalary] + [TotalAllowances]");
            t.HasCheckConstraint("CK_PayrollRecords_Net", "[NetSalary] = [GrossSalary] - [TotalDeductions] AND [NetSalary] >= 0");
        });
        b.Property(r => r.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.Property(r => r.UnpaidLeaveDays).HasPrecision(6, 2);
        b.Property(r => r.PaymentReference).HasMaxLength(100);
        b.Property(r => r.CancellationReason).HasMaxLength(500);
        b.Property(r => r.RowVersion).IsRowVersion();
        b.HasIndex(r => new { r.PayrollPeriodId, r.EmployeeId }).IsUnique();
        b.HasIndex(r => new { r.OrganizationId, r.Status });
        b.HasIndex(r => r.EmployeeId);
        b.HasOne(r => r.Employee).WithMany().HasForeignKey(r => r.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalaryStructure>().WithMany().HasForeignKey(r => r.SalaryStructureId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(r => r.Allowances).WithOne(a => a.PayrollRecord).HasForeignKey(a => a.PayrollRecordId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(r => r.Deductions).WithOne(d => d.PayrollRecord).HasForeignKey(d => d.PayrollRecordId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PayrollAllowanceConfiguration : IEntityTypeConfiguration<PayrollAllowance>
{
    public void Configure(EntityTypeBuilder<PayrollAllowance> b)
    {
        b.ToTable("PayrollAllowances");
        b.Property(l => l.Name).HasMaxLength(150).IsRequired();
        b.Property(l => l.Rate).HasPrecision(18, 4);
    }
}

public sealed class PayrollDeductionConfiguration : IEntityTypeConfiguration<PayrollDeduction>
{
    public void Configure(EntityTypeBuilder<PayrollDeduction> b)
    {
        b.ToTable("PayrollDeductions");
        b.Property(l => l.Name).HasMaxLength(150).IsRequired();
        b.Property(l => l.Rate).HasPrecision(18, 4);
    }
}
