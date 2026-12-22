using System.Globalization;

namespace HireTrack;

internal static class ReportDates
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static DateOnly LocalDay(DateTimeOffset stamp) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(stamp, Istanbul).DateTime);

    public static bool Valid(string? text) =>
        text == null || DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var day) && day.Year is >= 1900 and <= 9998;

    public static DateOnly? Parse(string? text) =>
        text == null ? null : DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTimeOffset Midnight(DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        if (Istanbul.IsInvalidTime(midnight)) midnight = midnight.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(midnight, Istanbul);
    }
}
