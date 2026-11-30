using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Application.Common;

/// <summary>
/// Consistent time-zone handling: all instants are stored in UTC; business "days" (attendance work date,
/// leave "today", lateness) are evaluated in the organization's configured time zone.
/// </summary>
public static class OrgClock
{
    public static TimeZoneInfo ResolveZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    public static bool IsValidZone(string timeZoneId)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static DateTime ToLocal(DateTime utc, OrganizationSettings settings) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), ResolveZone(settings.TimeZoneId));

    public static DateOnly LocalDate(DateTime utc, OrganizationSettings settings) => DateOnly.FromDateTime(ToLocal(utc, settings));

    public static TimeOnly LocalTime(DateTime utc, OrganizationSettings settings) => TimeOnly.FromDateTime(ToLocal(utc, settings));

    /// <summary>Converts an organization-local wall-clock date/time to UTC.</summary>
    public static DateTime ToUtc(DateOnly date, TimeOnly time, OrganizationSettings settings)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, ResolveZone(settings.TimeZoneId));
    }
}
