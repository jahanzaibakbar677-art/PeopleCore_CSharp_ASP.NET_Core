using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Application.Features.Performance;

public sealed record ReviewCycleDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, DateOnly SelfAssessmentDueDate,
    DateOnly ManagerReviewDueDate, ReviewCycleStatus Status, int TotalReviews, int CompletedReviews);

public sealed record CreateReviewCycleRequest(string Name, DateOnly StartDate, DateOnly EndDate, DateOnly SelfAssessmentDueDate,
    DateOnly ManagerReviewDueDate, bool Activate = true);

public sealed record AssignReviewRequest(Guid CycleId, Guid EmployeeId, Guid? ReviewerEmployeeId);

public sealed record BulkAssignReviewsRequest(IReadOnlyList<Guid>? EmployeeIds, Guid? DepartmentId);

public sealed record SubmitReviewRequest(IReadOnlyDictionary<string, int> Ratings, string? Comments);

public sealed record RatingDto(string Category, int? SelfScore, int? ManagerScore);

/// <summary>Manager feedback (ManagerComments, manager scores, OverallRating) is hidden from the reviewed
/// employee until the review is approved.</summary>
public sealed record PerformanceReviewDto(Guid Id, Guid CycleId, string CycleName, Guid EmployeeId, string EmployeeName,
    Guid ReviewerEmployeeId, string ReviewerName, PerformanceReviewStatus Status, string? SelfAssessmentComments,
    string? ManagerComments, decimal? OverallRating, IReadOnlyList<RatingDto> Ratings, DateTime? SelfSubmittedAtUtc,
    DateTime? ManagerSubmittedAtUtc, DateTime? ApprovedAtUtc);

public sealed class ReviewQuery : PageQuery
{
    public Guid? CycleId { get; set; }
    public Guid? EmployeeId { get; set; }
    public PerformanceReviewStatus? Status { get; set; }
    /// <summary>Only reviews where the caller is the assigned reviewer.</summary>
    public bool? AssignedToMe { get; set; }
}

public sealed class CreateReviewCycleRequestValidator : AbstractValidator<CreateReviewCycleRequest>
{
    public CreateReviewCycleRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.EndDate).GreaterThan(x => x.StartDate);
        RuleFor(x => x.SelfAssessmentDueDate).GreaterThanOrEqualTo(x => x.StartDate);
        RuleFor(x => x.ManagerReviewDueDate).GreaterThanOrEqualTo(x => x.SelfAssessmentDueDate);
    }
}

public sealed class SubmitReviewRequestValidator : AbstractValidator<SubmitReviewRequest>
{
    public SubmitReviewRequestValidator()
    {
        RuleFor(x => x.Ratings).NotNull().Must(r => r.Count > 0).WithMessage("At least one rating is required.");
        RuleForEach(x => x.Ratings).Must(kv => kv.Value is >= PerformanceReview.MinScore and <= PerformanceReview.MaxScore)
            .WithMessage($"Scores must be between {PerformanceReview.MinScore} and {PerformanceReview.MaxScore}.");
        RuleForEach(x => x.Ratings).Must(kv => PerformanceReview.Categories.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            .WithMessage($"Categories must be one of: {string.Join(", ", PerformanceReview.Categories)}.");
        RuleFor(x => x.Comments).MaximumLength(4000);
    }
}

public interface IPerformanceService
{
    Task<ReviewCycleDto> CreateCycleAsync(CreateReviewCycleRequest request, CancellationToken ct);
    Task<IReadOnlyList<ReviewCycleDto>> ListCyclesAsync(CancellationToken ct);
    Task<ReviewCycleDto> CloseCycleAsync(Guid cycleId, CancellationToken ct);
    Task<PerformanceReviewDto> AssignReviewAsync(AssignReviewRequest request, CancellationToken ct);
    Task<int> BulkAssignAsync(Guid cycleId, BulkAssignReviewsRequest request, CancellationToken ct);
    Task<PagedResult<PerformanceReviewDto>> ListReviewsAsync(ReviewQuery query, CancellationToken ct);
    Task<PerformanceReviewDto> GetReviewAsync(Guid id, CancellationToken ct);
    Task<PerformanceReviewDto> SubmitSelfAssessmentAsync(Guid id, SubmitReviewRequest request, CancellationToken ct);
    Task<PerformanceReviewDto> SubmitManagerReviewAsync(Guid id, SubmitReviewRequest request, CancellationToken ct);
    Task<PerformanceReviewDto> ApproveAsync(Guid id, CancellationToken ct);
}

public sealed class PerformanceService(
    IApplicationDbContext db, ICurrentUser currentUser, IAccessScope scope, IAuditService audit,
    INotificationService notifications, TimeProvider clock) : IPerformanceService
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<ReviewCycleDto> CreateCycleAsync(CreateReviewCycleRequest request, CancellationToken ct)
    {
        var cycle = new PerformanceReviewCycle
        {
            OrganizationId = currentUser.RequireOrganizationId(), Name = request.Name.Trim(), StartDate = request.StartDate,
            EndDate = request.EndDate, SelfAssessmentDueDate = request.SelfAssessmentDueDate, ManagerReviewDueDate = request.ManagerReviewDueDate
        };
        if (request.Activate) cycle.Activate();
        db.PerformanceReviewCycles.Add(cycle);
        audit.Record("performance.cycle_created", nameof(PerformanceReviewCycle), cycle.Id, new { cycle.Name, cycle.Status });
        await db.SaveChangesAsync(ct);
        return (await ListCyclesAsync(ct)).First(c => c.Id == cycle.Id);
    }

    public async Task<IReadOnlyList<ReviewCycleDto>> ListCyclesAsync(CancellationToken ct) =>
        await db.PerformanceReviewCycles.AsNoTracking().OrderByDescending(c => c.StartDate)
            .Select(c => new ReviewCycleDto(c.Id, c.Name, c.StartDate, c.EndDate, c.SelfAssessmentDueDate, c.ManagerReviewDueDate,
                c.Status, c.Reviews.Count, c.Reviews.Count(r => r.Status == PerformanceReviewStatus.Approved)))
            .ToListAsync(ct);

    public async Task<ReviewCycleDto> CloseCycleAsync(Guid cycleId, CancellationToken ct)
    {
        var cycle = await db.PerformanceReviewCycles.FirstOrDefaultAsync(c => c.Id == cycleId, ct)
                    ?? throw new NotFoundException(nameof(PerformanceReviewCycle), cycleId);
        cycle.Close();
        audit.Record("performance.cycle_closed", nameof(PerformanceReviewCycle), cycleId);
        await db.SaveChangesAsync(ct);
        return (await ListCyclesAsync(ct)).First(c => c.Id == cycleId);
    }

    public async Task<PerformanceReviewDto> AssignReviewAsync(AssignReviewRequest request, CancellationToken ct)
    {
        var cycle = await LoadActiveCycleAsync(request.CycleId, ct);
        var employee = await db.GetEmployeeAsync(request.EmployeeId, ct);
        var review = await CreateReviewAsync(cycle, employee, request.ReviewerEmployeeId, ct)
                     ?? throw new ConflictException("This employee already has a review in this cycle.");
        await db.SaveWithConflictCheckAsync("This employee already has a review in this cycle.", ct);
        return await GetReviewAsync(review.Id, ct);
    }

    public async Task<int> BulkAssignAsync(Guid cycleId, BulkAssignReviewsRequest request, CancellationToken ct)
    {
        var cycle = await LoadActiveCycleAsync(cycleId, ct);
        var q = db.Employees.Where(e => e.Status == EmploymentStatus.Active || e.Status == EmploymentStatus.OnLeave);
        if (request.EmployeeIds is { Count: > 0 }) q = q.Where(e => request.EmployeeIds.Contains(e.Id));
        if (request.DepartmentId.HasValue) q = q.Where(e => e.DepartmentId == request.DepartmentId);
        var employees = await q.ToListAsync(ct);
        var created = 0;
        foreach (var e in employees)
        {
            try
            {
                if (await CreateReviewAsync(cycle, e, null, ct) is not null) created++;
            }
            catch (DomainException)
            {
                // Employees without a resolvable reviewer are skipped (assign individually with an explicit reviewer).
            }
        }
        await db.SaveWithConflictCheckAsync("Reviews were assigned concurrently; retry.", ct);
        return created;
    }

    public async Task<PagedResult<PerformanceReviewDto>> ListReviewsAsync(ReviewQuery query, CancellationToken ct)
    {
        var q = ReviewsWithDetails().AsNoTracking();
        var me = currentUser.EmployeeId;
        if (!currentUser.IsHrOrAbove())
        {
            // Reviewers see reviews assigned to them; employees see their own; managers see their scope.
            var visible = await scope.VisibleEmployeeIdsAsync(ct) ?? db.Employees.Select(e => e.Id);
            q = q.Where(r => r.ReviewerEmployeeId == me || visible.Contains(r.EmployeeId));
        }
        if (query.AssignedToMe == true) q = q.Where(r => r.ReviewerEmployeeId == me);
        if (query.CycleId.HasValue) q = q.Where(r => r.CycleId == query.CycleId);
        if (query.EmployeeId.HasValue) q = q.Where(r => r.EmployeeId == query.EmployeeId);
        if (query.Status.HasValue) q = q.Where(r => r.Status == query.Status);

        var page = await q.OrderByDescending(r => r.CreatedAtUtc).ToPagedResultAsync(query.Page, query.PageSize, ct);
        return new PagedResult<PerformanceReviewDto>(page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<PerformanceReviewDto> GetReviewAsync(Guid id, CancellationToken ct) => ToDto(await LoadReadableAsync(id, track: false, ct));

    public async Task<PerformanceReviewDto> SubmitSelfAssessmentAsync(Guid id, SubmitReviewRequest request, CancellationToken ct)
    {
        var review = await LoadReadableAsync(id, track: true, ct);
        if (review.EmployeeId != currentUser.EmployeeId)
            throw new ForbiddenAccessException("Only the reviewed employee can submit the self-assessment.");
        review.SubmitSelfAssessment(request.Ratings, request.Comments, NowUtc);
        audit.Record("performance.self_assessment_submitted", nameof(PerformanceReview), id);
        await notifications.NotifyEmployeeAsync(review.ReviewerEmployeeId, NotificationType.PerformanceReview, "Self-assessment submitted",
            $"{review.Employee!.FullName} submitted their self-assessment for {review.Cycle!.Name}.", nameof(PerformanceReview), id, false, ct);
        await db.SaveWithConflictCheckAsync("This review was modified concurrently.", ct);
        return ToDto(review);
    }

    public async Task<PerformanceReviewDto> SubmitManagerReviewAsync(Guid id, SubmitReviewRequest request, CancellationToken ct)
    {
        var review = await LoadReadableAsync(id, track: true, ct);
        if (review.ReviewerEmployeeId != currentUser.EmployeeId)
            throw new ForbiddenAccessException("Only the assigned reviewer can submit manager feedback.");
        review.SubmitManagerReview(currentUser.RequireEmployeeId(), request.Ratings, request.Comments, NowUtc);
        audit.Record("performance.manager_review_submitted", nameof(PerformanceReview), id, new { review.EmployeeId });
        await notifications.NotifyRoleAsync(review.OrganizationId, Common.Security.Roles.HrAdmin, NotificationType.PerformanceReview,
            "Performance review ready for approval", $"Review of {review.Employee!.FullName} awaits HR approval.", nameof(PerformanceReview), id, false, ct);
        await db.SaveWithConflictCheckAsync("This review was modified concurrently.", ct);
        return ToDto(review);
    }

    public async Task<PerformanceReviewDto> ApproveAsync(Guid id, CancellationToken ct)
    {
        var review = await LoadReadableAsync(id, track: true, ct);
        if (review.EmployeeId == currentUser.EmployeeId) throw new ForbiddenAccessException("You cannot approve your own review.");
        review.Approve(currentUser.RequireUserId(), NowUtc);
        audit.Record("performance.review_approved", nameof(PerformanceReview), id, new { review.EmployeeId });
        await notifications.NotifyEmployeeAsync(review.EmployeeId, NotificationType.PerformanceReview, "Performance review completed",
            $"Your review for {review.Cycle!.Name} is now available.", nameof(PerformanceReview), id, true, ct);
        await db.SaveWithConflictCheckAsync("This review was modified concurrently.", ct);
        return ToDto(review);
    }

    // ----------------------------------------------------------------- helpers

    private IQueryable<PerformanceReview> ReviewsWithDetails() => db.PerformanceReviews
        .Include(r => r.Ratings).Include(r => r.Cycle).Include(r => r.Employee).Include(r => r.ReviewerEmployee);

    private async Task<PerformanceReviewCycle> LoadActiveCycleAsync(Guid cycleId, CancellationToken ct)
    {
        var cycle = await db.PerformanceReviewCycles.FirstOrDefaultAsync(c => c.Id == cycleId, ct)
                    ?? throw new NotFoundException(nameof(PerformanceReviewCycle), cycleId);
        if (cycle.Status != ReviewCycleStatus.Active) throw new DomainException("cycle_not_active", "Reviews can only be assigned in an active cycle.");
        return cycle;
    }

    private async Task<PerformanceReview?> CreateReviewAsync(PerformanceReviewCycle cycle, Employee employee, Guid? reviewerId, CancellationToken ct)
    {
        if (await db.PerformanceReviews.AnyAsync(r => r.CycleId == cycle.Id && r.EmployeeId == employee.Id, ct)) return null;

        var reviewer = reviewerId ?? employee.ManagerId;
        if (reviewer is null && employee.DepartmentId is { } d)
            reviewer = await db.Departments.Where(x => x.Id == d).Select(x => x.ManagerEmployeeId).FirstOrDefaultAsync(ct);
        if (reviewer is null || reviewer == employee.Id)
            throw new DomainException("reviewer_required", $"No reviewer could be determined for {employee.FullName}. Specify reviewerEmployeeId.");
        if (!await db.Employees.AnyAsync(e => e.Id == reviewer && Employee.CurrentStatuses.Contains(e.Status), ct))
            throw new AppValidationException("reviewerEmployeeId", "Reviewer must be a current employee of this organization.");

        var review = new PerformanceReview
        {
            OrganizationId = employee.OrganizationId, CycleId = cycle.Id, EmployeeId = employee.Id, ReviewerEmployeeId = reviewer.Value
        };
        db.PerformanceReviews.Add(review);
        audit.Record("performance.review_assigned", nameof(PerformanceReview), review.Id, new { employee.Id, reviewer });
        await notifications.NotifyEmployeeAsync(employee.Id, NotificationType.PerformanceReview, "Performance review assigned",
            $"Please complete your self-assessment for {cycle.Name} by {cycle.SelfAssessmentDueDate:yyyy-MM-dd}.", nameof(PerformanceReview), review.Id, true, ct);
        await notifications.NotifyEmployeeAsync(reviewer.Value, NotificationType.PerformanceReview, "You have a review to complete",
            $"Review {employee.FullName} for {cycle.Name} by {cycle.ManagerReviewDueDate:yyyy-MM-dd}.", nameof(PerformanceReview), review.Id, false, ct);
        return review;
    }

    private async Task<PerformanceReview> LoadReadableAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = ReviewsWithDetails();
        if (!track) q = q.AsNoTracking();
        var review = await q.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(PerformanceReview), id);
        var isParticipant = review.EmployeeId == currentUser.EmployeeId || review.ReviewerEmployeeId == currentUser.EmployeeId;
        if (!isParticipant && !currentUser.IsHrOrAbove() && !await scope.CanViewEmployeeAsync(review.EmployeeId, ct))
            throw new NotFoundException(nameof(PerformanceReview), id);
        return review;
    }

    private PerformanceReviewDto ToDto(PerformanceReview r)
    {
        // Confidentiality: the reviewed employee sees manager scores/comments only once the review is approved.
        var hideManager = r.EmployeeId == currentUser.EmployeeId && !r.IsVisibleToEmployee && !currentUser.IsHrOrAbove();
        var ratings = r.Ratings.OrderBy(x => Array.IndexOf(PerformanceReview.Categories, x.Category))
            .Select(x => new RatingDto(x.Category, x.SelfScore, hideManager ? null : x.ManagerScore)).ToList();
        return new PerformanceReviewDto(r.Id, r.CycleId, r.Cycle?.Name ?? string.Empty, r.EmployeeId, r.Employee?.FullName ?? string.Empty,
            r.ReviewerEmployeeId, r.ReviewerEmployee?.FullName ?? string.Empty, r.Status, r.SelfAssessmentComments,
            hideManager ? null : r.ManagerComments, hideManager ? null : r.OverallRating, ratings,
            r.SelfSubmittedAtUtc, r.ManagerSubmittedAtUtc, r.ApprovedAtUtc);
    }
}
