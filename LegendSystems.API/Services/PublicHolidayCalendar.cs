using System.Collections.Concurrent;

namespace LegendSystems.API.Services;

internal sealed record PersonalizationEvent(string Type, string Title, DateOnly Date, string? Message = null, int? DaysRemaining = null, string? Source = null, DateOnly? VerifiedOn = null);

internal static class PublicHolidayCalendar
{
    private static readonly ConcurrentDictionary<int, PersonalizationEvent[]> SouthAfrica = new();
    private static readonly (int Month, int Day, string Name)[] FixedDates =
    [
        (1, 1, "New Year's Day"), (3, 21, "Human Rights Day"), (4, 27, "Freedom Day"),
        (5, 1, "Workers' Day"), (6, 16, "Youth Day"), (8, 9, "National Women's Day"),
        (9, 24, "Heritage Day"), (12, 16, "Day of Reconciliation"),
        (12, 25, "Christmas Day"), (12, 26, "Day of Goodwill")
    ];

    internal static IReadOnlyList<PersonalizationEvent> ForYear(string? country, int year) =>
        country == "ZA" && year is >= 1900 and <= 2199 ? SouthAfrica.GetOrAdd(year, BuildSouthAfrica) : [];

    private static PersonalizationEvent[] BuildSouthAfrica(int year)
    {
        var easter = EasterSunday(year);
        var standard = FixedDates.Select(day => new PersonalizationEvent("publicHoliday", day.Name,
            new DateOnly(year, day.Month, day.Day), Message(day.Month, day.Day)))
            .Append(new("publicHoliday", "Good Friday", easter.AddDays(-2)))
            .Append(new("publicHoliday", "Family Day", easter.AddDays(1))).ToArray();
        if (year == 2024) standard = [.. standard, new("publicHoliday", "National and provincial elections",
            new(2024, 5, 29), Source: "https://www.gov.za/documents/notices/public-holidays-act-declaration-29-may-2024-public-holiday-23-feb-2024", VerifiedOn: new(2026, 12, 14))];
        return standard.Concat(standard.Where(day => day.Date.DayOfWeek == DayOfWeek.Sunday)
                .Select(day => day with { Date = day.Date.AddDays(1), Title = day.Title + " (observed)" }))
            .OrderBy(day => day.Date).ThenBy(day => day.Title, StringComparer.Ordinal).ToArray();
    }

    private static string? Message(int month, int day) => (month, day) switch
    {
        (1, 1) => "Wishing you a successful and prosperous year ahead.",
        (4, 27) => "Today we commemorate South Africa's democratic freedom.",
        (9, 24) => "Celebrating South Africa's rich cultural heritage and diversity.",
        (12, 16) => "Today we reflect on unity, reconciliation and our shared future.",
        (12, 25) => "Wishing you and your loved ones a peaceful festive season.",
        _ => null
    };

    private static DateOnly EasterSunday(int year)
    {
        // Gregorian computus.
        int a = year % 19, b = year / 100, c = year % 100;
        int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4;
        int l = (32 + 2 * e + 2 * i - h - k) % 7, m = (a + 11 * h + 22 * l) / 451;
        int date = h + l - 7 * m + 114;
        return new(year, date / 31, date % 31 + 1);
    }
}
