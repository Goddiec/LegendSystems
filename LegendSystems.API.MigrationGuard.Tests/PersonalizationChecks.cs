using LegendSystems.API.Services;

internal static class PersonalizationChecks
{
    internal static void Run()
    {
        var dates = PublicHolidayCalendar.ForYear("ZA", 2026);
        Check(dates.Count == 13 && dates.Any(e => e.Date == new DateOnly(2026, 4, 3) && e.Title == "Good Friday") &&
            dates.Any(e => e.Date == new DateOnly(2026, 4, 6) && e.Title == "Family Day") &&
            dates.Any(e => e.Date == new DateOnly(2026, 8, 10) && e.Title.EndsWith("(observed)")),
            "official 2026 calendar, Easter and Sunday observation");
        Check(PublicHolidayCalendar.ForYear("ZA", 2027).Any(e => e.Date == new DateOnly(2027, 3, 22) &&
            e.Title == "Human Rights Day (observed)") && PublicHolidayCalendar.ForYear("ZW", 2026).Count == 0,
            "official 2027 observation and unsupported country");
        Check(PublicHolidayCalendar.ForYear("ZA", 2024).Any(e => e.Date == new DateOnly(2024, 5, 29) && e.Source is not null),
            "verified 2024 election proclamation");
        var leap = new DateOnly(2000, 2, 29);
        Check(PersonalizationService.Occurrence(leap, 2028, false).Day == 29 &&
            PersonalizationService.Occurrence(leap, 2027, false) == new DateOnly(2027, 2, 28) &&
            PersonalizationService.Occurrence(leap, 2027, true) == new DateOnly(2027, 3, 1),
            "leap birthdays and configured fallback");
        Check(PersonalizationService.TimeOfDay(11) == "morning" && PersonalizationService.TimeOfDay(12) == "afternoon" &&
            PersonalizationService.TimeOfDay(17) == "evening", "greeting period boundaries");
        Check(!PersonalizationService.Validate(new(new DateOnly(2030, 1, 1), null, true, false, false),
            new DateOnly(2026, 12, 14)), "future dates rejected");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Personalization: " + description);
        Console.WriteLine("Passed Personalization: " + description);
    }
}
