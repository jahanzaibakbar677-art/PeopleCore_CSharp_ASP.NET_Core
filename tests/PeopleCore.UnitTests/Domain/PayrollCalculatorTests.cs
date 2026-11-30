using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.Services;

namespace PeopleCore.UnitTests.Domain;

public class PayrollCalculatorTests
{
    private static PayrollComponentInput Allowance(string name, CalculationMethod m, decimal v) => new(name, SalaryComponentType.Allowance, m, v);
    private static PayrollComponentInput Deduction(string name, CalculationMethod m, decimal v) => new(name, SalaryComponentType.Deduction, m, v);

    private static readonly PayrollComponentInput[] StandardComponents =
    [
        Allowance("Housing", CalculationMethod.PercentageOfBasic, 15m),
        Allowance("Transport", CalculationMethod.FixedAmount, 150m),
        Deduction("Tax", CalculationMethod.PercentageOfGross, 10m),
        Deduction("Pension", CalculationMethod.PercentageOfBasic, 5m)
    ];

    [Fact]
    public void Basic_salary_only_gives_equal_gross_and_net()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(4000m, []));
        Assert.Equal(4000m, r.GrossSalary);
        Assert.Equal(0m, r.TotalDeductions);
        Assert.Equal(4000m, r.NetSalary);
    }

    [Fact]
    public void Allowances_are_added_to_gross()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(5500m, StandardComponents));
        Assert.Equal(825m, r.Allowances.Single(a => a.Name == "Housing").Amount);   // 15% of 5500
        Assert.Equal(150m, r.Allowances.Single(a => a.Name == "Transport").Amount);
        Assert.Equal(975m, r.TotalAllowances);
        Assert.Equal(6475m, r.GrossSalary);                                         // basic + allowances
    }

    [Fact]
    public void Deductions_support_percentage_of_gross_and_basic()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(5500m, StandardComponents));
        Assert.Equal(647.50m, r.Deductions.Single(d => d.Name == "Tax").Amount);     // 10% of 6475
        Assert.Equal(275m, r.Deductions.Single(d => d.Name == "Pension").Amount);    // 5% of 5500
        Assert.Equal(922.50m, r.TotalDeductions);
    }

    [Fact]
    public void Net_salary_is_gross_minus_deductions()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(5500m, StandardComponents));
        Assert.Equal(5552.50m, r.NetSalary);
        Assert.Equal(r.GrossSalary - r.TotalDeductions, r.NetSalary);
    }

    [Fact]
    public void Unpaid_leave_is_deducted_using_daily_rate()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(4400m, [], UnpaidLeaveDays: 2m, StandardWorkingDaysPerMonth: 22));
        Assert.Equal(400m, r.TotalDeductions); // 4400 / 22 = 200 per day
        Assert.Equal(4000m, r.NetSalary);
        Assert.Contains(r.Deductions, d => d.Name.StartsWith("Unpaid leave"));
    }

    [Fact]
    public void Unpaid_leave_deduction_can_be_disabled_by_configuration()
    {
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(4400m, [], 2m, 22, DeductUnpaidLeave: false));
        Assert.Equal(4400m, r.NetSalary);
    }

    [Fact]
    public void Lines_are_rounded_half_away_from_zero_and_totals_equal_sum_of_lines()
    {
        // 3333.33 × 12.5% = 416.66625 → 416.67
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(3333.33m,
            [Allowance("Bonus", CalculationMethod.PercentageOfBasic, 12.5m), Deduction("Levy", CalculationMethod.PercentageOfGross, 3.3m)]));
        Assert.Equal(416.67m, r.TotalAllowances);
        Assert.Equal(r.Deductions.Sum(d => d.Amount), r.TotalDeductions);
        Assert.Equal(2, decimal.GetBits(r.NetSalary)[3] >> 16 & 0xFF); // scale stays at 2 decimal places
    }

    [Fact]
    public void Decimal_arithmetic_has_no_binary_floating_point_error()
    {
        // 0.1 + 0.2 must be exactly 0.3 — a classic double failure.
        var r = PayrollCalculator.Calculate(new PayrollCalculationInput(0.1m, [Allowance("A", CalculationMethod.FixedAmount, 0.2m)]));
        Assert.Equal(0.3m, r.GrossSalary);
    }

    [Fact]
    public void Deductions_exceeding_gross_are_rejected()
    {
        var ex = Assert.Throws<DomainException>(() => PayrollCalculator.Calculate(new PayrollCalculationInput(1000m,
            [Deduction("Huge", CalculationMethod.FixedAmount, 1500m)])));
        Assert.Equal("negative_net_salary", ex.Code);
    }

    [Fact]
    public void Allowance_as_percentage_of_gross_is_rejected()
    {
        Assert.Throws<DomainException>(() => PayrollCalculator.Calculate(new PayrollCalculationInput(1000m,
            [Allowance("Circular", CalculationMethod.PercentageOfGross, 5m)])));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Invalid_percentages_are_rejected(decimal value)
    {
        Assert.Throws<DomainException>(() => PayrollCalculator.Calculate(new PayrollCalculationInput(1000m,
            [Deduction("Bad", CalculationMethod.PercentageOfBasic, value)])));
    }

    [Fact]
    public void Negative_basic_salary_is_rejected() =>
        Assert.Throws<DomainException>(() => PayrollCalculator.Calculate(new PayrollCalculationInput(-1m, [])));
}
