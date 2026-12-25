using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed record CelebrationPreferences(DateOnly? DateOfBirth, DateOnly? EmploymentDate, bool CelebrationsEnabled,
    bool ShareBirthday, bool ShareWorkAnniversary);
internal sealed record PersonalizationDashboard(string Greeting, string DisplayName, DateOnly LocalDate, string? Country,
    string TimeOfDay, bool Birthday, int? AnniversaryYears, IReadOnlyList<PersonalizationEvent> Events);
internal sealed record CelebrationRegion(string? Country, DateOnly Date, int Hour, bool FebruaryBirthdayOnMarchFirst);

internal sealed class PersonalizationService(IConfiguration configuration, TimeProvider clock)
{
    internal CelebrationRegion Region(CompanyScope scope)
    {
        var company = configuration.GetSection($"Personalization:Companies:{scope.Company.Id}");
        var store = scope.Stores.Count == 1 ? company.GetSection($"Stores:{scope.Stores[0]}") : null;
        var country = (store?["Country"] ?? company["Country"] ?? configuration["Personalization:DefaultCountry"])?.Trim().ToUpperInvariant();
        if (country is not { Length: 2 } || !country.All(char.IsAsciiLetterUpper)) country = null;
        var zone = store?["TimeZone"] ?? company["TimeZone"] ??
            configuration[$"Intelligence:Companies:{scope.Company.Id}:TimeZone"] ??
            configuration["Personalization:DefaultTimeZone"] ?? "UTC";
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZone)) timeZone = TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), timeZone);
        return new(country, DateOnly.FromDateTime(local.DateTime), local.Hour,
            company.GetValue<bool>("FebruaryBirthdayOnMarchFirst"));
    }

    internal static DateOnly Occurrence(DateOnly original, int year, bool marchFirst) =>
        original is { Month: 2, Day: 29 } && !DateTime.IsLeapYear(year)
            ? new(year, marchFirst ? 3 : 2, marchFirst ? 1 : 28)
            : new(year, original.Month, original.Day);

    internal static bool IsQuestion(string text) => System.Text.RegularExpressions.Regex.IsMatch(text,
        @"\b(?:birthdays?|born|date of birth|public holidays?|christmas|new year|special occasions?|announcements?|work anniversar(?:y|ies)|(?:company |important |upcoming )events?)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string TimeOfDay(int hour) => hour < 12 ? "morning" : hour < 17 ? "afternoon" : "evening";

    internal static bool Validate(CelebrationPreferences value, DateOnly today) =>
        !(value.DateOfBirth > today || value.EmploymentDate > today ||
          value.DateOfBirth is { Year: < 1900 } || value.EmploymentDate is { Year: < 1900 });

    internal async Task<PersonalizationDashboard> DashboardAsync(MySqlConnection db, CompanyScope scope, CancellationToken ct)
    {
        var region = Region(scope);
        var day = region.Date;
        var name = scope.Username;
        var birthday = false;
        int? anniversary = null;
        var events = Calendar(scope, region, day, day.AddDays(30));
        try
        {
            await using (var command = UserCommand(db, scope, """
                SELECT COALESCE(NULLIF(TRIM(first_name),''),NULLIF(TRIM(description),''),username),
                    date_of_birth, employment_date, celebrations_enabled
                FROM tblusers WHERE idx=@user AND username=@username AND COALESCE(blocked,0)=0
                """))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    if (!reader.IsDBNull(0)) name = reader.GetString(0);
                    if (reader.GetBoolean(3))
                    {
                        birthday = ReadDate(reader, 1) is { } born && born <= day &&
                            Occurrence(born, day.Year, region.FebruaryBirthdayOnMarchFirst) == day;
                        if (ReadDate(reader, 2) is { } hired && day.Year > hired.Year &&
                            Occurrence(hired, day.Year, region.FebruaryBirthdayOnMarchFirst) == day)
                            anniversary = day.Year - hired.Year;
                    }
                }
            }
            if (scope.Stores.Count != 0)
            {
                await using var colleagues = UserCommand(db, scope, """
                    SELECT COALESCE(NULLIF(TRIM(u.first_name),''),NULLIF(TRIM(u.description),''),u.username),
                        CASE WHEN u.share_birthday=1 THEN u.date_of_birth END,
                        CASE WHEN u.share_work_anniversary=1 THEN u.employment_date END
                    FROM tblusers u
                    WHERE u.idx<>@user AND NULLIF(TRIM(u.username),'') IS NOT NULL
                      AND COALESCE(u.blocked,0)=0 AND u.celebrations_enabled=1
                      AND ((u.share_birthday=1 AND u.date_of_birth IS NOT NULL)
                        OR (u.share_work_anniversary=1 AND u.employment_date IS NOT NULL))
                      AND EXISTS (SELECT 1 FROM tbluserstores s WHERE s.username=u.username
                    """ + CompanyAssignedStores.Filter(scope, "TRIM(s.store)") + ") ORDER BY u.idx");
                CompanyAssignedStores.Bind(colleagues, scope);
                await using var reader = await colleagues.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var display = reader.GetString(0);
                    for (var i = 1; i <= 2; i++)
                    {
                        if (ReadDate(reader, i) is not { } original || original > day) continue;
                        var date = Occurrence(original, day.Year, region.FebruaryBirthdayOnMarchFirst);
                        if (date < day) date = Occurrence(original, day.Year + 1, region.FebruaryBirthdayOnMarchFirst);
                        if (date <= day.AddDays(30) && (i == 1 || date.Year > original.Year))
                            events.Add(new(i == 1 ? "colleagueBirthday" : "workAnniversary", display, date));
                    }
                }
            }
        }
        catch (MySqlException ex) when (ex.Number is 1054 or 1146)
        {
            // A customer can retain a welcome screen while automatic migrations are disabled.
            await using var command = UserCommand(db, scope, """
                SELECT COALESCE(NULLIF(TRIM(description),''),username)
                FROM tblusers WHERE idx=@user AND username=@username AND COALESCE(blocked,0)=0
                """);
            if (await command.ExecuteScalarAsync(ct) is string display) name = display;
        }
        var part = TimeOfDay(region.Hour);
        return new($"Good {part}, {name}.", name, day, region.Country, part, birthday, anniversary, events
            .OrderBy(e => e.Date).ThenBy(e => e.Type, StringComparer.Ordinal).ThenBy(e => e.Title, StringComparer.Ordinal)
            .Take(100).Select(e => e with { DaysRemaining = e.Date.DayNumber - day.DayNumber }).ToArray());
    }

    internal List<PersonalizationEvent> Calendar(CompanyScope scope, CelebrationRegion region, DateOnly from, DateOnly until)
    {
        var config = configuration.GetSection($"Personalization:Companies:{scope.Company.Id}");
        var events = Enumerable.Range(from.Year, until.Year - from.Year + 1)
            .SelectMany(year => PublicHolidayCalendar.ForYear(region.Country, year)).ToList();
        if (region.Country is not null)
        {
            foreach (var item in config.GetSection("HolidayOverrides").GetChildren())
            {
                if (!string.Equals(item["Country"], region.Country, StringComparison.OrdinalIgnoreCase) ||
                    !DateOnly.TryParseExact(item["Date"], "yyyy-MM-dd", out var date) ||
                    !DateOnly.TryParseExact(item["VerifiedOn"], "yyyy-MM-dd", out var verified) ||
                    verified > region.Date || !Uri.TryCreate(item["Source"], UriKind.Absolute, out var source) ||
                    source.Scheme != Uri.UriSchemeHttps) continue;
                if (item.GetValue<bool>("Replace")) events.RemoveAll(e => e.Date == date && e.Type == "publicHoliday");
                if (!string.IsNullOrWhiteSpace(item["Title"])) events.Add(new("publicHoliday", item["Title"]!, date, item["Message"],
                    Source: source.AbsoluteUri, VerifiedOn: verified));
            }
        }
        foreach (var item in config.GetSection("Events").GetChildren())
        {
            if (!item.GetValue<bool>("Published") || string.IsNullOrWhiteSpace(item["Title"]) ||
                !DateOnly.TryParseExact(item["Date"], "yyyy-MM-dd", out var original)) continue;
            if (item["Store"] is { Length: > 0 } store && !CompanyAssignedStores.Allows(scope, store)) continue;
            if (item["GroupId"] is { Length: > 0 } group && (!int.TryParse(group, out var id) || id != scope.ErpGroupId)) continue;
            if (item["Country"] is { Length: > 0 } country && !string.Equals(country, region.Country, StringComparison.OrdinalIgnoreCase)) continue;
            var type = item["Type"] switch { "announcement" => "announcement", "observance" => "observance", _ => "companyEvent" };
            if (!item.GetValue<bool>("Annual")) events.Add(new(type, item["Title"]!, original, item["Message"]));
            else for (var year = Math.Max(original.Year, from.Year); year <= until.Year; year++)
                events.Add(new(type, item["Title"]!, Occurrence(original, year, region.FebruaryBirthdayOnMarchFirst), item["Message"]));
        }
        return events.Where(e => e.Date >= from && e.Date <= until).Distinct().ToList();
    }

    internal static async Task<CelebrationPreferences?> PreferencesAsync(MySqlConnection db, CompanyScope scope, CancellationToken ct)
    {
        await using var command = UserCommand(db, scope, """
            SELECT date_of_birth, employment_date, celebrations_enabled, share_birthday, share_work_anniversary
            FROM tblusers WHERE idx=@user AND username=@username AND COALESCE(blocked,0)=0
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new(ReadDate(reader, 0), ReadDate(reader, 1),
            reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4)) : null;
    }

    internal static async Task SaveAsync(MySqlConnection db, CompanyScope scope, CelebrationPreferences value, CancellationToken ct)
    {
        await using var command = UserCommand(db, scope, """
            UPDATE tblusers SET date_of_birth=@birth, employment_date=@employment, celebrations_enabled=@enabled,
                share_birthday=@shareBirthday, share_work_anniversary=@shareAnniversary
            WHERE idx=@user AND username=@username AND COALESCE(blocked,0)=0
            """);
        command.Parameters.AddWithValue("@birth", value.DateOfBirth?.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@employment", value.EmploymentDate?.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@enabled", value.CelebrationsEnabled);
        command.Parameters.AddWithValue("@shareBirthday", value.ShareBirthday);
        command.Parameters.AddWithValue("@shareAnniversary", value.ShareWorkAnniversary);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<bool> BirthdayPresentationAsync(MySqlConnection db, CompanyScope scope, bool dismiss, CancellationToken ct)
    {
        var region = Region(scope);
        var preferences = await PreferencesAsync(db, scope, ct);
        if (preferences is not { CelebrationsEnabled: true, DateOfBirth: { } birth } || birth > region.Date ||
            Occurrence(birth, region.Date.Year, region.FebruaryBirthdayOnMarchFirst) != region.Date) return false;
        var sql = dismiss
            ? """
                INSERT INTO tblcelebrationhistory (user_id,local_date,kind,presented_at_utc,dismissed_at_utc)
                VALUES (@user,@date,'birthday',@now,@now)
                ON DUPLICATE KEY UPDATE dismissed_at_utc=COALESCE(dismissed_at_utc,@now)
                """
            : """
                INSERT INTO tblcelebrationhistory (user_id,local_date,kind,presented_at_utc)
                VALUES (@user,@date,'birthday',@now)
                """;
        await using var command = UserCommand(db, scope, sql);
        command.Parameters.AddWithValue("@date", region.Date.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@now", clock.GetUtcNow().UtcDateTime);
        try { return await command.ExecuteNonQueryAsync(ct) == 1; }
        catch (MySqlException ex) when (!dismiss && ex.Number == 1062) { return false; }
    }

    private static MySqlCommand UserCommand(MySqlConnection db, CompanyScope scope, string sql)
    {
        var command = new MySqlCommand(sql, db) { CommandTimeout = 5 };
        command.Parameters.AddWithValue("@user", scope.ErpUser);
        command.Parameters.AddWithValue("@username", scope.Username);
        return command;
    }

    private static DateOnly? ReadDate(MySqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : DateOnly.FromDateTime(reader.GetDateTime(index));
}
