using PeopleCore.Domain.Exceptions;

namespace PeopleCore.Domain.ValueObjects;

/// <summary>Per-organization configuration. Stored as an owned type on Organization.</summary>
public sealed class OrganizationSettings
{
    /// <summary>IANA/Windows time-zone id used to convert UTC instants to the organization's local calendar day.</summary>
    public string TimeZoneId { get; set; } = "UTC";
    public TimeOnly WorkdayStart { get; set; } = new(9, 0);
    public TimeOnly WorkdayEnd { get; set; } = new(17, 0);
    public int LateGraceMinutes { get; set; } = 10;
    public int EarlyDepartureGraceMinutes { get; set; } = 10;
    public string CurrencyCode { get; set; } = "USD";
    /// <summary>Working days used to derive a daily rate for unpaid-leave deductions.</summary>
    public int StandardWorkingDaysPerMonth { get; set; } = 22;
    /// <summary>When true, approved unpaid leave inside a payroll period is deducted from basic salary.</summary>
    public bool DeductUnpaidLeaveInPayroll { get; set; } = true;
    public int PolicyAcknowledgmentDays { get; set; } = 14;

    public void Validate()
    {
        if (WorkdayEnd <= WorkdayStart)
            throw new DomainException("invalid_workday", "Workday end must be after workday start.");
        if (LateGraceMinutes is < 0 or > 240 || EarlyDepartureGraceMinutes is < 0 or > 240)
            throw new DomainException("invalid_grace", "Grace minutes must be between 0 and 240.");
        if (StandardWorkingDaysPerMonth is < 1 or > 31)
            throw new DomainException("invalid_working_days", "Standard working days per month must be between 1 and 31.");
        if (string.IsNullOrWhiteSpace(CurrencyCode) || CurrencyCode.Length != 3)
            throw new DomainException("invalid_currency", "Currency code must be a 3-letter ISO code.");
    }
}

/// <summary>Inclusive calendar date range.</summary>
public readonly record struct DateRange
{
    public DateOnly Start { get; }
    public DateOnly End { get; }

    public DateRange(DateOnly start, DateOnly end)
    {
        if (end < start)
            throw new DomainException("invalid_date_range", "End date must be on or after start date.");
        Start = start;
        End = end;
    }

    public bool Overlaps(DateRange other) => Start <= other.End && other.Start <= End;

    public bool Contains(DateOnly date) => date >= Start && date <= End;

    /// <summary>Counts Monday–Friday days in the range (weekends are not charged as leave).</summary>
    public int CountWorkingDays()
    {
        var count = 0;
        for (var d = Start; d <= End; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) count++;
        }
        return count;
    }

    /// <summary>Returns the intersection with another range, or null if they do not overlap.</summary>
    public DateRange? Intersect(DateRange other)
    {
        if (!Overlaps(other)) return null;
        var start = Start > other.Start ? Start : other.Start;
        var end = End < other.End ? End : other.End;
        return new DateRange(start, end);
    }
}
