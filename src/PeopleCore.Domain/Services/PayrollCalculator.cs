using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.Services;

public sealed record PayrollComponentInput(string Name, SalaryComponentType Type, CalculationMethod Method, decimal Value);

public sealed record PayrollLine(string Name, CalculationMethod Method, decimal Rate, decimal Amount);

public sealed record PayrollCalculationInput(
    decimal BasicSalary,
    IReadOnlyCollection<PayrollComponentInput> Components,
    decimal UnpaidLeaveDays = 0m,
    int StandardWorkingDaysPerMonth = 22,
    bool DeductUnpaidLeave = true);

public sealed record PayrollCalculationResult(
    decimal BasicSalary,
    decimal TotalAllowances,
    decimal GrossSalary,
    decimal TotalDeductions,
    decimal NetSalary,
    decimal UnpaidLeaveDays,
    IReadOnlyList<PayrollLine> Allowances,
    IReadOnlyList<PayrollLine> Deductions);

/// <summary>
/// Pure, deterministic payroll calculator (educational rules, not a tax engine).
/// <code>
/// Allowance(Fixed)            = value
/// Allowance(%Basic)           = basic × value / 100
/// Gross                       = basic + Σ allowances
/// Deduction(Fixed)            = value
/// Deduction(%Basic | %Gross)  = base × value / 100
/// Unpaid leave deduction      = basic / standardWorkingDays × unpaidDays   (if enabled)
/// Net                         = gross − Σ deductions
/// </code>
/// All arithmetic uses <see cref="decimal"/>; every line is rounded to 2 places with
/// <see cref="MidpointRounding.AwayFromZero"/> before totals are summed, so totals always equal the sum of the lines.
/// </summary>
public static class PayrollCalculator
{
    public const int MoneyScale = 2;

    public static decimal RoundMoney(decimal value) => Math.Round(value, MoneyScale, MidpointRounding.AwayFromZero);

    public static PayrollCalculationResult Calculate(PayrollCalculationInput input)
    {
        if (input.BasicSalary < 0) throw new DomainException("invalid_basic_salary", "Basic salary cannot be negative.");
        if (input.UnpaidLeaveDays < 0) throw new DomainException("invalid_unpaid_days", "Unpaid leave days cannot be negative.");
        if (input.StandardWorkingDaysPerMonth <= 0) throw new DomainException("invalid_working_days", "Standard working days must be positive.");

        var basic = RoundMoney(input.BasicSalary);

        var allowances = new List<PayrollLine>();
        foreach (var c in input.Components.Where(c => c.Type == SalaryComponentType.Allowance))
        {
            ValidateValue(c);
            var amount = c.Method switch
            {
                CalculationMethod.FixedAmount => c.Value,
                CalculationMethod.PercentageOfBasic => basic * c.Value / 100m,
                CalculationMethod.PercentageOfGross => throw new DomainException("invalid_component",
                    $"Allowance '{c.Name}' cannot be a percentage of gross salary (gross depends on allowances)."),
                _ => throw new DomainException("invalid_component", $"Unknown calculation method for '{c.Name}'.")
            };
            allowances.Add(new PayrollLine(c.Name, c.Method, c.Value, RoundMoney(amount)));
        }

        var totalAllowances = allowances.Sum(a => a.Amount);
        var gross = basic + totalAllowances;

        var deductions = new List<PayrollLine>();
        foreach (var c in input.Components.Where(c => c.Type == SalaryComponentType.Deduction))
        {
            ValidateValue(c);
            var amount = c.Method switch
            {
                CalculationMethod.FixedAmount => c.Value,
                CalculationMethod.PercentageOfBasic => basic * c.Value / 100m,
                CalculationMethod.PercentageOfGross => gross * c.Value / 100m,
                _ => throw new DomainException("invalid_component", $"Unknown calculation method for '{c.Name}'.")
            };
            deductions.Add(new PayrollLine(c.Name, c.Method, c.Value, RoundMoney(amount)));
        }

        if (input.DeductUnpaidLeave && input.UnpaidLeaveDays > 0)
        {
            var dailyRate = basic / input.StandardWorkingDaysPerMonth;
            var unpaid = RoundMoney(dailyRate * input.UnpaidLeaveDays);
            deductions.Add(new PayrollLine($"Unpaid leave ({input.UnpaidLeaveDays} day(s))", CalculationMethod.FixedAmount, unpaid, unpaid));
        }

        var totalDeductions = deductions.Sum(d => d.Amount);
        var net = gross - totalDeductions;
        if (net < 0)
            throw new DomainException("negative_net_salary", "Total deductions exceed gross salary. Review the salary structure.");

        return new PayrollCalculationResult(basic, totalAllowances, gross, totalDeductions, net,
            input.UnpaidLeaveDays, allowances, deductions);
    }

    private static void ValidateValue(PayrollComponentInput c)
    {
        if (c.Value < 0) throw new DomainException("invalid_component", $"Component '{c.Name}' cannot be negative.");
        if (c.Method != CalculationMethod.FixedAmount && c.Value > 100m)
            throw new DomainException("invalid_component", $"Percentage for '{c.Name}' cannot exceed 100%.");
    }
}
