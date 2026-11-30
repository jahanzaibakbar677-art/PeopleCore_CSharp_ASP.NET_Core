using PeopleCore.Application.Features.Auth;
using PeopleCore.Application.Features.Employees;
using PeopleCore.Application.Features.Leave;
using PeopleCore.Application.Features.Payroll;
using PeopleCore.Domain.Enums;

namespace PeopleCore.UnitTests.Application;

public class ValidatorTests
{
    private static readonly FixedTimeProvider Clock = new(TestData.Now);

    [Fact]
    public void Employee_request_requires_valid_email_and_adult_age()
    {
        var validator = new CreateEmployeeRequestValidator(Clock);
        var request = new CreateEmployeeRequest("E 1!", "", "Doe", "not-an-email", null, TestData.Today.AddYears(-10), null, null, null,
            TestData.Today, null, null, null, EmploymentType.FullTime, null);
        var result = validator.Validate(request);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateEmployeeRequest.WorkEmail));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateEmployeeRequest.FirstName));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateEmployeeRequest.EmployeeNumber));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateEmployeeRequest.DateOfBirth));
    }

    [Theory]
    [InlineData("short1!A", false)]
    [InlineData("alllowercase1!", false)]
    [InlineData("NoDigitsHere!!", false)]
    [InlineData("NoSymbols12345", false)]
    [InlineData("Valid#Password1", true)]
    public void Password_policy_is_enforced(string password, bool valid)
    {
        var result = new ResetPasswordRequestValidator().Validate(new ResetPasswordRequest("a@b.dev", "token", password));
        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void Allowance_cannot_be_percentage_of_gross()
    {
        var result = new SalaryComponentDtoValidator().Validate(
            new SalaryComponentDto(null, "Bonus", SalaryComponentType.Allowance, CalculationMethod.PercentageOfGross, 5m));
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Money_values_are_limited_to_two_decimal_places()
    {
        var result = new SaveSalaryStructureRequestValidator().Validate(new SaveSalaryStructureRequest("X", "X1", 1000.123m, null, []));
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Leave_end_date_must_not_precede_start_date()
    {
        var result = new CreateLeaveRequestRequestValidator().Validate(
            new CreateLeaveRequestRequest(Guid.NewGuid(), TestData.Today.AddDays(5), TestData.Today, null));
        Assert.False(result.IsValid);
    }
}
