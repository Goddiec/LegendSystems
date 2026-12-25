using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/personalization")]
public sealed class PersonalizationController : ControllerBase
{
    public sealed record PreferenceUpdate(DateOnly? DateOfBirth, DateOnly? EmploymentDate,
        bool? CelebrationsEnabled, bool? ShareBirthday, bool? ShareWorkAnniversary);

    [HttpGet("dashboard")]
    [CompanyOperation("GET", "personalization-self")]
    public Task<IActionResult> Dashboard(CancellationToken ct) => WithCompany(async (db, scope, service) =>
        Ok(await service.DashboardAsync(db, scope, ct)), ct);

    public sealed record EventQuestion(string Text);

    [HttpPost("question")]
    [CompanyOperation("POST", "personalization-self", MaxBodyBytes = 2048)]
    public async Task<IActionResult> Question(EventQuestion request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 1000) return BadRequest();
        if (!PersonalizationService.IsQuestion(request.Text)) return Ok(new { handled = false });
        return await WithCompany(async (db, scope, service) =>
        {
            var text = request.Text.ToLowerInvariant();
            var region = service.Region(scope);
            var day = region.Date;
            var dashboard = await service.DashboardAsync(db, scope, ct);
            var events = dashboard.Events.AsEnumerable();
            string title;
            if (text.Contains("christmas") || text.Contains("new year"))
            {
                var christmas = text.Contains("christmas");
                var date = new DateOnly(day.Year, christmas ? 12 : 1, christmas ? 25 : 1);
                if (date < day) date = date.AddYears(1);
                title = (christmas ? "Christmas Day" : "New Year's Day") + (date == day ? " is today." :
                    $" is in {date.DayNumber - day.DayNumber} days.");
                return Ok(new { handled = true, title });
            }
            if (text.Contains("birth"))
            {
                if (text.Contains("my birthday"))
                    return Ok(new { handled = true, title = dashboard.Birthday ? "Happy Birthday, " + dashboard.DisplayName + "!" :
                        "There is no personal birthday celebration for you today." });
                title = "Shared birthdays";
                events = events.Where(e => e.Type == "colleagueBirthday");
            }
            else if (text.Contains("holiday"))
            {
                title = "Public holidays";
                if ((text.Contains("south african") || text.Contains("south africa")) && region.Country != "ZA")
                    return Ok(new { handled = true, title = "South African holidays are available when ZA is configured for your region." });
                if (region.Country != "ZA")
                    return Ok(new { handled = true, title = "A public holiday calendar is unavailable for your configured region." });
                var from = text.Contains("this year") ? new DateOnly(day.Year, 1, 1) : day;
                events = service.Calendar(scope, region, from, new DateOnly(day.Year + (text.Contains("this year") ? 0 : 1), 12, 31))
                    .Where(e => e.Type == "publicHoliday");
                if (text.Contains("next public holiday")) events = events.Where(e => e.Date > day).OrderBy(e => e.Date).Take(1);
            }
            else if (text.Contains("anniversar")) { title = "Shared work anniversaries"; events = events.Where(e => e.Type == "workAnniversary"); }
            else if (text.Contains("announcement")) { title = "Announcements"; events = events.Where(e => e.Type == "announcement"); }
            else if (text.Contains("occasion")) { title = "Special occasions"; events = events.Where(e => e.Type == "observance"); }
            else { title = "Company events"; events = events.Where(e => e.Type == "companyEvent"); }
            if (text.Contains("tomorrow")) events = events.Where(e => e.Date == day.AddDays(1));
            else if (text.Contains("today")) events = events.Where(e => e.Date == day);
            else if (text.Contains("this month")) events = events.Where(e => e.Date.Month == day.Month && e.Date.Year == day.Year);
            else if (text.Contains("this week")) events = events.Where(e => e.Date <= day.AddDays((7 - (int)day.DayOfWeek) % 7));
            return Ok(new { handled = true, title, events = events.OrderBy(e => e.Date).Take(30) });
        }, ct);
    }

    [HttpGet("holidays")]
    [CompanyOperation("GET", "personalization-self")]
    public Task<IActionResult> Holidays(CancellationToken ct) => WithCompany((_, scope, service) =>
    {
        var region = service.Region(scope);
        var from = new DateOnly(region.Date.Year, 1, 1);
        var until = new DateOnly(region.Date.Year + 1, 12, 31);
        return Task.FromResult<IActionResult>(Ok(new
        {
            region.Country, localDate = region.Date,
            events = service.Calendar(scope, region, from, until).Where(e => e.Type == "publicHoliday").OrderBy(e => e.Date)
        }));
    }, ct);

    [HttpGet("preferences")]
    [CompanyOperation("GET", "personalization-self")]
    public Task<IActionResult> Preferences(CancellationToken ct) => WithCompany(async (db, scope, service) =>
    {
        var preferences = await PersonalizationService.PreferencesAsync(db, scope, ct);
        return preferences is null ? Forbid() : Ok(preferences);
    }, ct);

    [HttpPut("preferences")]
    [CompanyOperation("PUT", "personalization-self", MaxBodyBytes = 1024)]
    public Task<IActionResult> SavePreferences(PreferenceUpdate request, CancellationToken ct) => WithCompany(async (db, scope, service) =>
    {
        if (request.CelebrationsEnabled is not { } enabled || request.ShareBirthday is not { } shareBirthday ||
            request.ShareWorkAnniversary is not { } shareAnniversary) return BadRequest(new { message = "All preferences are required." });
        var value = new CelebrationPreferences(request.DateOfBirth, request.EmploymentDate, enabled, shareBirthday, shareAnniversary);
        if (!PersonalizationService.Validate(value, service.Region(scope).Date))
            return BadRequest(new { message = "Enter optional dates from 1900 through today's date." });
        await PersonalizationService.SaveAsync(db, scope, value, ct);
        return NoContent();
    }, ct);

    public sealed record AccountDates(DateOnly? DateOfBirth, DateOnly? EmploymentDate);

    [HttpGet("user/{code}/dates")]
    [CompanyOperation("GET", "ERPUserAccount")]
    public Task<IActionResult> AccountPersonalization(string code, CancellationToken ct) =>
        MaintainDates(code, null, ct);

    [HttpPut("user/{code}/dates")]
    [CompanyOperation("PUT", "ERPUserAccount", MaxBodyBytes = 1024)]
    public Task<IActionResult> UpdateAccountPersonalization(string code, AccountDates dates, CancellationToken ct) =>
        MaintainDates(code, dates, ct);

    private Task<IActionResult> MaintainDates(string code, AccountDates? update, CancellationToken ct) =>
        WithCompany(async (db, scope, service) =>
        {
            if (!scope.Permissions.TryGetValue("ERPUserAccount", out var permission) || permission != 1) return Forbid();
            if (string.IsNullOrWhiteSpace(code) || code.Length > 45) return BadRequest();
            if (update is not null && !PersonalizationService.Validate(
                new(update.DateOfBirth, update.EmploymentDate, true, false, false), service.Region(scope).Date))
                return BadRequest(new { message = "Enter optional dates from 1900 through today's date." });
            await using var tx = await db.BeginTransactionAsync(ct);
            await using var lookup = new MySqlCommand("""
                SELECT idx,date_of_birth,employment_date FROM tblusers WHERE code=@code LIMIT 2 FOR UPDATE
                """, db, tx) { CommandTimeout = 5 };
            lookup.Parameters.AddWithValue("@code", code.Trim());
            ulong id;
            AccountDates dates;
            await using (var reader = await lookup.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) return NotFound();
                id = Convert.ToUInt64(reader.GetValue(0));
                dates = new(reader.IsDBNull(1) ? null : DateOnly.FromDateTime(reader.GetDateTime(1)),
                    reader.IsDBNull(2) ? null : DateOnly.FromDateTime(reader.GetDateTime(2)));
                if (await reader.ReadAsync(ct)) return Conflict(new { message = "The user code is not unique." });
            }
            if (update is null) return Ok(dates);
            await using var save = new MySqlCommand("""
                UPDATE tblusers SET date_of_birth=@birth, employment_date=@employment WHERE idx=@user
                """, db, tx) { CommandTimeout = 5 };
            save.Parameters.AddWithValue("@user", id);
            save.Parameters.AddWithValue("@birth", update.DateOfBirth?.ToDateTime(TimeOnly.MinValue));
            save.Parameters.AddWithValue("@employment", update.EmploymentDate?.ToDateTime(TimeOnly.MinValue));
            await save.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return NoContent();
        }, ct);

    [HttpPost("birthday/shown")]
    [CompanyOperation("POST", "personalization-self")]
    public Task<IActionResult> MarkShown(CancellationToken ct) => WithCompany(async (db, scope, service) =>
        Ok(new { show = await service.BirthdayPresentationAsync(db, scope, false, ct) }), ct);

    [HttpPost("birthday/dismiss")]
    [CompanyOperation("POST", "personalization-self")]
    public Task<IActionResult> Dismiss(CancellationToken ct) => WithCompany(async (db, scope, service) =>
    {
        await service.BirthdayPresentationAsync(db, scope, true, ct);
        return NoContent();
    }, ct);

    private async Task<IActionResult> WithCompany(
        Func<MySqlConnection, CompanyScope, PersonalizationService, Task<IActionResult>> action, CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope) return Forbid();
        Response.Headers.CacheControl = "no-store";
        try
        {
            var service = HttpContext.RequestServices.GetRequiredService<PersonalizationService>();
            await using var db = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company is required."), ct);
            return await action(db, scope, service);
        }
        catch (MySqlException ex) when (ex.Number is 1054 or 1146)
        {
            return StatusCode(503, new { message = "Personalization preferences require company migration V081." });
        }
        catch (MySqlException ex)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<PersonalizationController>>()
                .LogWarning("Personalization unavailable for company {CompanyId}. MySQL number {Number}.", scope.Company.Id, ex.Number);
            return StatusCode(503, new { message = "Personalization is unavailable. Try again later." });
        }
    }
}
