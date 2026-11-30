using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Entities;

public class PerformanceReviewCycle : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateOnly SelfAssessmentDueDate { get; set; }
    public DateOnly ManagerReviewDueDate { get; set; }
    public ReviewCycleStatus Status { get; set; } = ReviewCycleStatus.Draft;
    public ICollection<PerformanceReview> Reviews { get; set; } = new List<PerformanceReview>();

    public void Activate()
    {
        if (Status != ReviewCycleStatus.Draft)
            throw new InvalidStatusTransitionException(nameof(PerformanceReviewCycle), Status.ToString(), nameof(ReviewCycleStatus.Active));
        Status = ReviewCycleStatus.Active;
    }

    public void Close()
    {
        if (Status != ReviewCycleStatus.Active)
            throw new InvalidStatusTransitionException(nameof(PerformanceReviewCycle), Status.ToString(), nameof(ReviewCycleStatus.Closed));
        Status = ReviewCycleStatus.Closed;
    }
}

/// <summary>A confidential performance review. Employees see manager feedback only after approval.</summary>
public class PerformanceReview : TenantEntity
{
    public static readonly string[] Categories =
        ["Communication", "Technical skills", "Teamwork", "Productivity", "Problem-solving", "Leadership"];

    public const int MinScore = 1;
    public const int MaxScore = 5;

    public Guid CycleId { get; set; }
    public PerformanceReviewCycle? Cycle { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid ReviewerEmployeeId { get; set; }
    public Employee? ReviewerEmployee { get; set; }
    public PerformanceReviewStatus Status { get; set; } = PerformanceReviewStatus.Assigned;
    public string? SelfAssessmentComments { get; set; }
    public string? ManagerComments { get; set; }
    public decimal? OverallRating { get; set; }
    public DateTime? SelfSubmittedAtUtc { get; set; }
    public DateTime? ManagerSubmittedAtUtc { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public ICollection<PerformanceRating> Ratings { get; set; } = new List<PerformanceRating>();

    public bool IsVisibleToEmployee => Status == PerformanceReviewStatus.Approved;

    public void SubmitSelfAssessment(IReadOnlyDictionary<string, int> scores, string? comments, DateTime nowUtc)
    {
        if (Status != PerformanceReviewStatus.Assigned)
            throw new InvalidStatusTransitionException(nameof(PerformanceReview), Status.ToString(), nameof(PerformanceReviewStatus.SelfAssessmentSubmitted));
        foreach (var (category, score) in scores)
        {
            var rating = GetOrAddRating(category);
            rating.SelfScore = ValidateScore(score);
        }
        SelfAssessmentComments = comments;
        SelfSubmittedAtUtc = nowUtc;
        Status = PerformanceReviewStatus.SelfAssessmentSubmitted;
    }

    public void SubmitManagerReview(Guid reviewerEmployeeId, IReadOnlyDictionary<string, int> scores, string? comments, DateTime nowUtc)
    {
        if (reviewerEmployeeId != ReviewerEmployeeId)
            throw new DomainException("not_assigned_reviewer", "Only the assigned reviewer can submit the manager review.");
        if (Status is not (PerformanceReviewStatus.Assigned or PerformanceReviewStatus.SelfAssessmentSubmitted))
            throw new InvalidStatusTransitionException(nameof(PerformanceReview), Status.ToString(), nameof(PerformanceReviewStatus.ManagerReviewSubmitted));
        if (scores.Count == 0)
            throw new DomainException("ratings_required", "At least one category rating is required.");

        foreach (var (category, score) in scores)
        {
            var rating = GetOrAddRating(category);
            rating.ManagerScore = ValidateScore(score);
        }
        var managerScores = Ratings.Where(r => r.ManagerScore.HasValue).Select(r => (decimal)r.ManagerScore!.Value).ToList();
        OverallRating = Math.Round(managerScores.Average(), 2, MidpointRounding.AwayFromZero);
        ManagerComments = comments;
        ManagerSubmittedAtUtc = nowUtc;
        Status = PerformanceReviewStatus.ManagerReviewSubmitted;
    }

    public void Approve(Guid approverUserId, DateTime nowUtc)
    {
        if (Status != PerformanceReviewStatus.ManagerReviewSubmitted)
            throw new InvalidStatusTransitionException(nameof(PerformanceReview), Status.ToString(), nameof(PerformanceReviewStatus.Approved));
        Status = PerformanceReviewStatus.Approved;
        ApprovedByUserId = approverUserId;
        ApprovedAtUtc = nowUtc;
    }

    private PerformanceRating GetOrAddRating(string category)
    {
        var canonical = Categories.FirstOrDefault(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase))
                        ?? throw new DomainException("unknown_category", $"Unknown evaluation category '{category}'.");
        var rating = Ratings.FirstOrDefault(r => r.Category == canonical);
        if (rating is null)
        {
            rating = new PerformanceRating { OrganizationId = OrganizationId, PerformanceReviewId = Id, Category = canonical };
            Ratings.Add(rating);
        }
        return rating;
    }

    private static int ValidateScore(int score) => score is >= MinScore and <= MaxScore
        ? score
        : throw new DomainException("invalid_score", $"Scores must be between {MinScore} and {MaxScore}.");
}

public class PerformanceRating : TenantEntity
{
    public Guid PerformanceReviewId { get; set; }
    public PerformanceReview? PerformanceReview { get; set; }
    public string Category { get; set; } = string.Empty;
    public int? SelfScore { get; set; }
    public int? ManagerScore { get; set; }
    public string? Comment { get; set; }
}
