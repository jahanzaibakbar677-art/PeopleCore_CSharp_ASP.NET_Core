namespace PeopleCore.Domain.Enums;

public enum EmploymentType { FullTime = 1, PartTime = 2, Contract = 3, Intern = 4, Temporary = 5 }

public enum EmploymentStatus { Onboarding = 1, Active = 2, OnLeave = 3, Suspended = 4, Offboarding = 5, Terminated = 6, Resigned = 7 }

public enum EmploymentChangeType { Hired = 1, DepartmentChange = 2, PositionChange = 3, ManagerChange = 4, StatusChange = 5, SalaryStructureChange = 6, Exit = 7 }

public enum OnboardingStatus { NotStarted = 1, InProgress = 2, Completed = 3, Cancelled = 4 }

public enum OffboardingStatus { Initiated = 1, InProgress = 2, Completed = 3, Cancelled = 4 }

public enum ChecklistTaskStatus { Pending = 1, Completed = 2, Waived = 3 }

public enum ExitType { Resignation = 1, Termination = 2, Retirement = 3, EndOfContract = 4, Other = 5 }

public enum AttendanceStatus { Present = 1, Late = 2, EarlyDeparture = 3, LateAndEarlyDeparture = 4, Absent = 5, OnLeave = 6, Holiday = 7 }

public enum CorrectionStatus { Pending = 1, Approved = 2, Rejected = 3 }

public enum LeaveCategory { Annual = 1, Sick = 2, Casual = 3, Unpaid = 4, Parental = 5, Other = 6 }

/// <summary>Leave request statuses as required by the specification.</summary>
public enum LeaveRequestStatus { PENDING = 1, APPROVED = 2, REJECTED = 3, CANCELLED = 4 }

/// <summary>Payroll record statuses as required by the specification.</summary>
public enum PayrollStatus { DRAFT = 1, CALCULATED = 2, APPROVED = 3, PAID = 4, CANCELLED = 5 }

public enum PayrollPeriodStatus { Open = 1, Processing = 2, Closed = 3 }

public enum SalaryComponentType { Allowance = 1, Deduction = 2 }

public enum CalculationMethod { FixedAmount = 1, PercentageOfBasic = 2, PercentageOfGross = 3 }

public enum ReviewCycleStatus { Draft = 1, Active = 2, Closed = 3 }

public enum PerformanceReviewStatus { Assigned = 1, SelfAssessmentSubmitted = 2, ManagerReviewSubmitted = 3, Approved = 4 }

public enum PolicyStatus { Draft = 1, Published = 2, Archived = 3 }

public enum NotificationType
{
    Onboarding = 1, LeaveSubmitted = 2, LeaveDecision = 3, AttendanceCorrection = 4,
    PayrollGenerated = 5, PayrollApproved = 6, PerformanceReview = 7, PolicyAcknowledgment = 8,
    Offboarding = 9, Account = 10, Summary = 11
}
