using FluentValidation;
using PeopleCore.Application.Common;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Employees;

public sealed record EmployeeSummaryDto(
    Guid Id, string EmployeeNumber, string FullName, string WorkEmail, string? DepartmentName, string? JobTitle,
    EmploymentType EmploymentType, EmploymentStatus Status, DateOnly HireDate);

/// <summary>Restricted compensation block — only populated for callers allowed to view salary data.</summary>
public sealed record EmployeeSalaryDto(Guid? SalaryStructureId, string? SalaryStructureName, decimal? BasicSalary, string? CurrencyCode);

public sealed record EmployeeDto(
    Guid Id, Guid OrganizationId, string EmployeeNumber, string FirstName, string LastName, string WorkEmail,
    string? PhoneNumber, DateOnly? DateOfBirth, string? AddressLine, string? City, string? Country,
    string? EmergencyContactName, string? EmergencyContactPhone,
    DateOnly HireDate, DateOnly? ExitDate,
    Guid? DepartmentId, string? DepartmentName, Guid? JobPositionId, string? JobTitle, Guid? ManagerId, string? ManagerName,
    EmploymentType EmploymentType, EmploymentStatus Status, bool HasUserAccount,
    EmployeeSalaryDto? Salary, DateTime CreatedAtUtc, DateTime? UpdatedAtUtc);

public sealed record CreateEmployeeRequest(
    string EmployeeNumber, string FirstName, string LastName, string WorkEmail, string? PhoneNumber, DateOnly? DateOfBirth,
    string? AddressLine, string? City, string? Country, DateOnly HireDate, Guid? DepartmentId, Guid? JobPositionId,
    Guid? ManagerId, EmploymentType EmploymentType, Guid? SalaryStructureId,
    bool CreateUserAccount = true, bool StartOnboarding = true, DateOnly? OnboardingDueDate = null);

public sealed record UpdateEmployeeRequest(
    string FirstName, string LastName, string WorkEmail, string? PhoneNumber, DateOnly? DateOfBirth,
    string? AddressLine, string? City, string? Country, string? EmergencyContactName, string? EmergencyContactPhone,
    Guid? DepartmentId, Guid? JobPositionId, Guid? ManagerId, EmploymentType EmploymentType);

/// <summary>Fields an employee may change on their own profile.</summary>
public sealed record UpdateMyProfileRequest(
    string? PhoneNumber, string? AddressLine, string? City, string? Country,
    string? EmergencyContactName, string? EmergencyContactPhone);

public sealed record ChangeEmployeeStatusRequest(EmploymentStatus Status, DateOnly? EffectiveDate, string? Reason);

public sealed record EmploymentHistoryDto(
    Guid Id, EmploymentChangeType ChangeType, DateOnly EffectiveDate, string? FromValue, string? ToValue, string? Reason, DateTime CreatedAtUtc);

public sealed class EmployeeQuery : PageQuery
{
    /// <summary>Matches name, work email or employee number.</summary>
    public string? Search { get; set; }
    public Guid? DepartmentId { get; set; }
    public Guid? JobPositionId { get; set; }
    public Guid? ManagerId { get; set; }
    public EmploymentStatus? Status { get; set; }
    public EmploymentType? EmploymentType { get; set; }
    public DateOnly? HiredFrom { get; set; }
    public DateOnly? HiredTo { get; set; }
}

internal static class EmployeeRules
{
    public const string PhonePattern = @"^\+?[0-9 ()\-]{6,25}$";
}

public sealed class CreateEmployeeRequestValidator : AbstractValidator<CreateEmployeeRequest>
{
    public CreateEmployeeRequestValidator(TimeProvider clock)
    {
        RuleFor(x => x.EmployeeNumber).NotEmpty().MaximumLength(30).Matches("^[A-Za-z0-9-]+$");
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.WorkEmail).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.PhoneNumber).Matches(EmployeeRules.PhonePattern).When(x => x.PhoneNumber is not null);
        RuleFor(x => x.DateOfBirth)
            .Must(d => d!.Value <= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddYears(-16))
            .WithMessage("Employee must be at least 16 years old.")
            .When(x => x.DateOfBirth.HasValue);
        RuleFor(x => x.HireDate).NotEmpty()
            .Must(d => d <= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddYears(1))
            .WithMessage("Hire date cannot be more than a year in the future.");
        RuleFor(x => x.EmploymentType).IsInEnum();
        RuleFor(x => x.AddressLine).MaximumLength(300);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Country).MaximumLength(100);
    }
}

public sealed class UpdateEmployeeRequestValidator : AbstractValidator<UpdateEmployeeRequest>
{
    public UpdateEmployeeRequestValidator()
    {
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.WorkEmail).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.PhoneNumber).Matches(EmployeeRules.PhonePattern).When(x => x.PhoneNumber is not null);
        RuleFor(x => x.EmergencyContactPhone).Matches(EmployeeRules.PhonePattern).When(x => x.EmergencyContactPhone is not null);
        RuleFor(x => x.EmploymentType).IsInEnum();
    }
}

public sealed class UpdateMyProfileRequestValidator : AbstractValidator<UpdateMyProfileRequest>
{
    public UpdateMyProfileRequestValidator()
    {
        RuleFor(x => x.PhoneNumber).Matches(EmployeeRules.PhonePattern).When(x => x.PhoneNumber is not null);
        RuleFor(x => x.EmergencyContactPhone).Matches(EmployeeRules.PhonePattern).When(x => x.EmergencyContactPhone is not null);
        RuleFor(x => x.AddressLine).MaximumLength(300);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Country).MaximumLength(100);
        RuleFor(x => x.EmergencyContactName).MaximumLength(200);
    }
}

public sealed class ChangeEmployeeStatusRequestValidator : AbstractValidator<ChangeEmployeeStatusRequest>
{
    public ChangeEmployeeStatusRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}
