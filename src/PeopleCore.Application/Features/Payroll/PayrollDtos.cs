using FluentValidation;
using PeopleCore.Application.Common;
using PeopleCore.Domain.Enums;

namespace PeopleCore.Application.Features.Payroll;

public sealed record SalaryComponentDto(Guid? Id, string Name, SalaryComponentType Type, CalculationMethod Method, decimal Value);

public sealed record SalaryStructureDto(Guid Id, string Name, string Code, decimal BasicSalary, string CurrencyCode, bool IsActive,
    IReadOnlyList<SalaryComponentDto> Components, int AssignedEmployees);

public sealed record SaveSalaryStructureRequest(string Name, string Code, decimal BasicSalary, string? CurrencyCode,
    IReadOnlyList<SalaryComponentDto> Components);

public sealed record AssignSalaryStructureRequest(Guid EmployeeId, Guid SalaryStructureId, DateOnly? EffectiveDate);

public sealed record CreatePayrollPeriodRequest(string Name, DateOnly StartDate, DateOnly EndDate, DateOnly PayDate);

public sealed record PayrollPeriodDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, DateOnly PayDate,
    PayrollPeriodStatus Status, int RecordCount);

public sealed record GeneratePayrollRequest(Guid PayrollPeriodId, IReadOnlyList<Guid>? EmployeeIds);

public sealed record PayrollGenerationResultDto(Guid PayrollPeriodId, int Calculated, int SkippedLocked, int SkippedNoStructure,
    IReadOnlyList<string> Warnings);

public sealed record MarkPaidRequest(string? PaymentReference);

public sealed record CancelPayrollRequest(string Reason);

public sealed record PayrollLineDto(string Name, CalculationMethod Method, decimal Rate, decimal Amount);

public sealed record PayrollRecordDto(
    Guid Id, Guid PayrollPeriodId, string PeriodName, Guid EmployeeId, string EmployeeName, string EmployeeNumber, string? DepartmentName,
    string CurrencyCode, decimal BasicSalary, decimal TotalAllowances, decimal GrossSalary, decimal TotalDeductions, decimal NetSalary,
    decimal UnpaidLeaveDays, PayrollStatus Status, DateTime? CalculatedAtUtc, DateTime? ApprovedAtUtc, DateTime? PaidAtUtc,
    string? PaymentReference);

public sealed record PayslipDto(
    Guid PayrollRecordId, string OrganizationName, string EmployeeName, string EmployeeNumber, string? DepartmentName, string? JobTitle,
    string PeriodName, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate, string CurrencyCode,
    decimal BasicSalary, IReadOnlyList<PayrollLineDto> Allowances, decimal TotalAllowances, decimal GrossSalary,
    IReadOnlyList<PayrollLineDto> Deductions, decimal TotalDeductions, decimal NetSalary, decimal UnpaidLeaveDays,
    PayrollStatus Status, DateTime? PaidAtUtc, string Disclaimer);

public sealed class PayrollRecordQuery : PageQuery
{
    public Guid? PayrollPeriodId { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? DepartmentId { get; set; }
    public PayrollStatus? Status { get; set; }
}

public sealed class SalaryComponentDtoValidator : AbstractValidator<SalaryComponentDto>
{
    public SalaryComponentDtoValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0).PrecisionScale(18, 4, true);
        RuleFor(x => x.Value).LessThanOrEqualTo(100).When(x => x.Method != CalculationMethod.FixedAmount)
            .WithMessage("Percentages cannot exceed 100.");
        RuleFor(x => x.Method).NotEqual(CalculationMethod.PercentageOfGross).When(x => x.Type == SalaryComponentType.Allowance)
            .WithMessage("Allowances cannot be a percentage of gross salary.");
    }
}

public sealed class SaveSalaryStructureRequestValidator : AbstractValidator<SaveSalaryStructureRequest>
{
    public SaveSalaryStructureRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(30).Matches("^[A-Z0-9_-]+$");
        RuleFor(x => x.BasicSalary).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.CurrencyCode).Length(3).Matches("^[A-Z]{3}$").When(x => x.CurrencyCode is not null);
        RuleFor(x => x.Components).NotNull().Must(c => c.Count <= 30);
        RuleForEach(x => x.Components).SetValidator(new SalaryComponentDtoValidator());
    }
}

public sealed class CreatePayrollPeriodRequestValidator : AbstractValidator<CreatePayrollPeriodRequest>
{
    public CreatePayrollPeriodRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.EndDate).GreaterThanOrEqualTo(x => x.StartDate);
        RuleFor(x => x.EndDate).Must((r, end) => end.DayNumber - r.StartDate.DayNumber <= 31)
            .WithMessage("A payroll period cannot be longer than 31 days.");
        RuleFor(x => x.PayDate).GreaterThanOrEqualTo(x => x.StartDate);
    }
}

public sealed class GeneratePayrollRequestValidator : AbstractValidator<GeneratePayrollRequest>
{
    public GeneratePayrollRequestValidator() => RuleFor(x => x.PayrollPeriodId).NotEmpty();
}

public sealed class CancelPayrollRequestValidator : AbstractValidator<CancelPayrollRequest>
{
    public CancelPayrollRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
}

public sealed class AssignSalaryStructureRequestValidator : AbstractValidator<AssignSalaryStructureRequest>
{
    public AssignSalaryStructureRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.SalaryStructureId).NotEmpty();
    }
}
