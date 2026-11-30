using PeopleCore.Domain.Common;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Exceptions;
using PeopleCore.Domain.Services;

namespace PeopleCore.Domain.Entities;

/// <summary>A salary grade: basic salary plus configurable allowance/deduction components.</summary>
public class SalaryStructure : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public decimal BasicSalary { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public bool IsActive { get; set; } = true;
    public ICollection<SalaryComponent> Components { get; set; } = new List<SalaryComponent>();
}

public class SalaryComponent : TenantEntity
{
    public Guid SalaryStructureId { get; set; }
    public SalaryStructure? SalaryStructure { get; set; }
    public string Name { get; set; } = string.Empty;
    public SalaryComponentType Type { get; set; }
    public CalculationMethod Method { get; set; }
    /// <summary>Fixed amount, or percentage (e.g. 10.5 = 10.5 %) depending on <see cref="Method"/>.</summary>
    public decimal Value { get; set; }
}

public class PayrollPeriod : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateOnly PayDate { get; set; }
    public PayrollPeriodStatus Status { get; set; } = PayrollPeriodStatus.Open;
    public ICollection<PayrollRecord> Records { get; set; } = new List<PayrollRecord>();
}

/// <summary>One employee's payroll for one period. Amounts are snapshotted at calculation time.</summary>
public class PayrollRecord : TenantEntity
{
    public Guid PayrollPeriodId { get; set; }
    public PayrollPeriod? PayrollPeriod { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid? SalaryStructureId { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public decimal BasicSalary { get; set; }
    public decimal TotalAllowances { get; set; }
    public decimal GrossSalary { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal NetSalary { get; set; }
    public decimal UnpaidLeaveDays { get; set; }
    public PayrollStatus Status { get; set; } = PayrollStatus.DRAFT;
    public DateTime? CalculatedAtUtc { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public string? PaymentReference { get; set; }
    public string? CancellationReason { get; set; }
    public byte[]? RowVersion { get; set; }

    public ICollection<PayrollAllowance> Allowances { get; set; } = new List<PayrollAllowance>();
    public ICollection<PayrollDeduction> Deductions { get; set; } = new List<PayrollDeduction>();

    public void ApplyCalculation(PayrollCalculationResult result, DateTime nowUtc)
    {
        if (Status is not (PayrollStatus.DRAFT or PayrollStatus.CALCULATED))
            throw new InvalidStatusTransitionException(nameof(PayrollRecord), Status.ToString(), nameof(PayrollStatus.CALCULATED));

        BasicSalary = result.BasicSalary;
        TotalAllowances = result.TotalAllowances;
        GrossSalary = result.GrossSalary;
        TotalDeductions = result.TotalDeductions;
        NetSalary = result.NetSalary;
        UnpaidLeaveDays = result.UnpaidLeaveDays;
        Allowances.Clear();
        Deductions.Clear();
        foreach (var line in result.Allowances)
            Allowances.Add(new PayrollAllowance { OrganizationId = OrganizationId, PayrollRecordId = Id, Name = line.Name, Method = line.Method, Rate = line.Rate, Amount = line.Amount });
        foreach (var line in result.Deductions)
            Deductions.Add(new PayrollDeduction { OrganizationId = OrganizationId, PayrollRecordId = Id, Name = line.Name, Method = line.Method, Rate = line.Rate, Amount = line.Amount });
        Status = PayrollStatus.CALCULATED;
        CalculatedAtUtc = nowUtc;
    }

    public void Approve(Guid approverUserId, Guid? employeeUserId, DateTime nowUtc)
    {
        if (Status != PayrollStatus.CALCULATED)
            throw new InvalidStatusTransitionException(nameof(PayrollRecord), Status.ToString(), nameof(PayrollStatus.APPROVED));
        if (employeeUserId.HasValue && employeeUserId.Value == approverUserId)
            throw new DomainException("self_approval", "You cannot approve your own payroll record.");
        Status = PayrollStatus.APPROVED;
        ApprovedByUserId = approverUserId;
        ApprovedAtUtc = nowUtc;
    }

    public void MarkPaid(string paymentReference, DateTime nowUtc)
    {
        if (Status != PayrollStatus.APPROVED)
            throw new InvalidStatusTransitionException(nameof(PayrollRecord), Status.ToString(), nameof(PayrollStatus.PAID));
        if (string.IsNullOrWhiteSpace(paymentReference))
            throw new DomainException("payment_reference_required", "A payment reference is required.");
        Status = PayrollStatus.PAID;
        PaidAtUtc = nowUtc;
        PaymentReference = paymentReference;
    }

    public void Cancel(string reason)
    {
        if (Status is PayrollStatus.PAID or PayrollStatus.CANCELLED)
            throw new InvalidStatusTransitionException(nameof(PayrollRecord), Status.ToString(), nameof(PayrollStatus.CANCELLED));
        Status = PayrollStatus.CANCELLED;
        CancellationReason = reason;
    }
}

public abstract class PayrollLineItem : TenantEntity
{
    public Guid PayrollRecordId { get; set; }
    public PayrollRecord? PayrollRecord { get; set; }
    public string Name { get; set; } = string.Empty;
    public CalculationMethod Method { get; set; }
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }
}

public class PayrollAllowance : PayrollLineItem { }
public class PayrollDeduction : PayrollLineItem { }