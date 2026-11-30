using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Infrastructure.Persistence.Configurations;

public sealed class PerformanceReviewCycleConfiguration : IEntityTypeConfiguration<PerformanceReviewCycle>
{
    public void Configure(EntityTypeBuilder<PerformanceReviewCycle> b)
    {
        b.ToTable("PerformanceReviewCycles", t => t.HasCheckConstraint("CK_ReviewCycles_Dates", "[EndDate] > [StartDate]"));
        b.Property(c => c.Name).HasMaxLength(150).IsRequired();
        b.HasIndex(c => new { c.OrganizationId, c.StartDate });
        b.HasMany(c => c.Reviews).WithOne(r => r.Cycle).HasForeignKey(r => r.CycleId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PerformanceReviewConfiguration : IEntityTypeConfiguration<PerformanceReview>
{
    public void Configure(EntityTypeBuilder<PerformanceReview> b)
    {
        b.ToTable("PerformanceReviews", t => t.HasCheckConstraint("CK_Reviews_Rating", "[OverallRating] IS NULL OR ([OverallRating] >= 1 AND [OverallRating] <= 5)"));
        b.Ignore(r => r.IsVisibleToEmployee);
        b.Property(r => r.SelfAssessmentComments).HasMaxLength(4000);
        b.Property(r => r.ManagerComments).HasMaxLength(4000);
        b.Property(r => r.OverallRating).HasPrecision(3, 2);
        b.HasIndex(r => new { r.CycleId, r.EmployeeId }).IsUnique();
        b.HasIndex(r => r.ReviewerEmployeeId);
        b.HasOne(r => r.Employee).WithMany().HasForeignKey(r => r.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(r => r.ReviewerEmployee).WithMany().HasForeignKey(r => r.ReviewerEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(r => r.Ratings).WithOne(x => x.PerformanceReview).HasForeignKey(x => x.PerformanceReviewId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PerformanceRatingConfiguration : IEntityTypeConfiguration<PerformanceRating>
{
    public void Configure(EntityTypeBuilder<PerformanceRating> b)
    {
        b.ToTable("PerformanceRatings", t => t.HasCheckConstraint("CK_Ratings_Scores",
            "([SelfScore] IS NULL OR ([SelfScore] BETWEEN 1 AND 5)) AND ([ManagerScore] IS NULL OR ([ManagerScore] BETWEEN 1 AND 5))"));
        b.Property(x => x.Category).HasMaxLength(50).IsRequired();
        b.Property(x => x.Comment).HasMaxLength(1000);
        b.HasIndex(x => new { x.PerformanceReviewId, x.Category }).IsUnique();
    }
}

public sealed class CompanyPolicyConfiguration : IEntityTypeConfiguration<CompanyPolicy>
{
    public void Configure(EntityTypeBuilder<CompanyPolicy> b)
    {
        b.ToTable("CompanyPolicies");
        b.Property(p => p.Title).HasMaxLength(200).IsRequired();
        b.Property(p => p.Code).HasMaxLength(30).IsRequired();
        b.Property(p => p.Category).HasMaxLength(100);
        b.Property(p => p.Content).IsRequired();
        b.HasIndex(p => new { p.OrganizationId, p.Code }).IsUnique();
        b.HasIndex(p => new { p.OrganizationId, p.Status });
        b.HasMany(p => p.Acknowledgments).WithOne(a => a.Policy).HasForeignKey(a => a.PolicyId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PolicyAcknowledgmentConfiguration : IEntityTypeConfiguration<PolicyAcknowledgment>
{
    public void Configure(EntityTypeBuilder<PolicyAcknowledgment> b)
    {
        b.ToTable("PolicyAcknowledgments");
        b.HasIndex(a => new { a.PolicyId, a.EmployeeId, a.PolicyVersion }).IsUnique();
        b.HasIndex(a => a.EmployeeId);
        b.HasOne(a => a.Employee).WithMany().HasForeignKey(a => a.EmployeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("Notifications");
        b.Property(n => n.Title).HasMaxLength(200).IsRequired();
        b.Property(n => n.Message).HasMaxLength(2000).IsRequired();
        b.Property(n => n.RelatedEntityType).HasMaxLength(100);
        b.HasIndex(n => new { n.RecipientUserId, n.IsRead, n.CreatedAtUtc });
        b.HasIndex(n => new { n.SendEmail, n.EmailSentAtUtc });
    }
}

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs");
        b.HasKey(a => a.Id);
        b.Property(a => a.Id).UseIdentityColumn();
        b.Property(a => a.ActorEmail).HasMaxLength(256);
        b.Property(a => a.Action).HasMaxLength(100).IsRequired();
        b.Property(a => a.EntityType).HasMaxLength(100).IsRequired();
        b.Property(a => a.EntityId).HasMaxLength(100);
        b.Property(a => a.IpAddress).HasMaxLength(64);
        b.HasIndex(a => new { a.OrganizationId, a.TimestampUtc });
        b.HasIndex(a => new { a.EntityType, a.EntityId });
        b.HasIndex(a => a.Action);
    }
}

public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("RefreshTokens");
        b.Property(t => t.TokenHash).HasMaxLength(128).IsRequired();
        b.Property(t => t.ReplacedByTokenHash).HasMaxLength(128);
        b.Property(t => t.RevokedReason).HasMaxLength(100);
        b.Property(t => t.CreatedByIp).HasMaxLength(64);
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => new { t.UserId, t.FamilyId });
        b.HasIndex(t => t.ExpiresAtUtc);
        b.HasOne<Identity.ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> b)
    {
        b.ToTable("SystemSettings");
        b.Property(s => s.Key).HasMaxLength(100).IsRequired();
        b.Property(s => s.Value).HasMaxLength(4000).IsRequired();
        b.Property(s => s.Description).HasMaxLength(500);
        b.HasIndex(s => s.Key).IsUnique();
    }
}
