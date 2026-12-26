using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAdminController
{
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("subscription-packages")]
    public Task<IActionResult> Packages(CancellationToken ct) => ManageLicences(nameof(Packages), null, false, async store =>
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        return Ok(new
        {
            packages = await SubscriptionPackages.ListAsync(db, null, ct),
            modules = (await ModuleRegistry.ListAsync(db, null, ct)).Select(m => m.Code),
            catalogue = await ModuleRegistry.ListAsync(db, null, ct),
            preferences = await SubscriptionPackages.PreferencesAsync(db, ct)
        });
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("subscription-packages/{id:long}")]
    public Task<IActionResult> PackageDetails(long id, CancellationToken ct) => ManageLicences(nameof(PackageDetails), id, false, async store =>
    {
        if (id <= 0) return NotFound();
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        return Ok(await SubscriptionPackages.DetailsAsync(db, (ulong)id, ct));
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("subscription-packages/{id:long}")]
    public Task<IActionResult> SavePackage(long id, SubscriptionPackageInput input, CancellationToken ct) =>
        ManageLicences(nameof(SavePackage), id, true, async store =>
        {
            if (id < 0) return BadRequest();
            await using var db = store.CreateConnection();
            await db.OpenAsync(ct);
            try
            {
                var saved = await SubscriptionPackages.SaveAsync(db, (ulong)id, CurrentActor.UserId, input, ct);
                return saved is null ? Conflict(new { message = "Reload the package before saving." }) : Ok(new { id = saved });
            }
            catch (ArgumentException error) { return BadRequest(new { message = error.Message }); }
            catch (MySqlException error) when (error.Number == 1062)
            {
                return Conflict(new { message = "A package with this name already exists." });
            }
        });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("subscription-packages/preferences")]
    public Task<IActionResult> SaveLicencePreferences(LicensingPreferences input, CancellationToken ct) =>
        ManageLicences(nameof(SaveLicencePreferences), null, true, async store =>
        {
            if (input.WarningDays is < 1 or > 365 || input.RenewalContact is null || input.RenewalContact.Length > 200 ||
                input.PaymentInstructions is null || input.PaymentInstructions.Length > 1000 ||
                input.EmailDays is { } days && (days.Length > CompanyLicence.ReminderDays.Length ||
                    days.Except(CompanyLicence.ReminderDays).Any()))
                return BadRequest(new { message = "Check the reminder threshold and renewal details." });
            await using var db = store.CreateConnection();
            await db.OpenAsync(ct);
            await using var query = CompanyLicensingStore.Command(db, null, """
                INSERT INTO tblcompanylicensingpreferences(id,warning_days,renewal_contact,payment_instructions,email_days)
                VALUES(1,@days,@contact,@instructions,@emailDays)
                ON DUPLICATE KEY UPDATE warning_days=@days,renewal_contact=@contact,payment_instructions=@instructions,email_days=@emailDays
                """, ("days", input.WarningDays), ("contact", input.RenewalContact.Trim()), ("instructions", input.PaymentInstructions.Trim()), ("emailDays", input.EmailDays is null ? null :
                    System.Text.Json.JsonSerializer.Serialize(input.EmailDays.Distinct().ToArray())));
            await query.ExecuteNonQueryAsync(ct);
            return Ok();
        });
}
