using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAdminController
{
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("licences")]
    public Task<IActionResult> Licences(string? search, string? status, int page, CancellationToken ct) =>
        ManageLicences(nameof(Licences), null, false, async licences => search?.Length > 120 || status?.Length > 30 ? BadRequest() :
            Ok(await licences.ListAsync(search?.Trim(), status, Math.Clamp(page, 1, 10000), ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("licences/{id:long}")]
    public Task<IActionResult> Licence(long id, CancellationToken ct) =>
        ManageLicences(nameof(Licence), id, false, async licences =>
        {
            if (id <= 0) return NotFound();
            var licence = await licences.GetAsync((ulong)id, ct);
            long? stores = null;
            if (licence is not null && HttpContext.RequestServices.GetService<CompanyRegistry>() is { } registry)
            {
                try { stores = await registry.CountStoresAsync((ulong)id, ct); }
                catch (MySqlConnector.MySqlException) { }
            }
            return Ok(new { licence, stores });
        });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("licences/{id:long}/history")]
    public Task<IActionResult> LicenceHistory(long id, int page, CancellationToken ct) =>
        ManageLicences(nameof(LicenceHistory), id, false, async licences => id <= 0 ? NotFound() :
            Ok(await licences.HistoryAsync((ulong)id, Math.Clamp(page, 1, 10000), ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("licences/{id:long}/settings")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> SaveLicence(long id, LicenceSettingsInput input, CancellationToken ct) =>
        input.PackageId is null && input.Revision == 0
            ? Task.FromResult<IActionResult>(BadRequest(new { message = "Select a subscription package." }))
            : ChangeLicence(nameof(SaveLicence), id, licences => licences.SaveAsync((ulong)id, CurrentActor.UserId, input, ct));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("licences/{id:long}/renew")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> RenewLicence(long id, LicenceRenewInput input, CancellationToken ct) =>
        ChangeLicence(nameof(RenewLicence), id, licences => licences.RenewAsync((ulong)id, CurrentActor.UserId, input, ct));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("licences/{id:long}/status")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ChangeLicenceStatus(long id, LicenceStatusInput input, CancellationToken ct) =>
        ChangeLicence(nameof(ChangeLicenceStatus), id, licences => licences.SuspendAsync((ulong)id, CurrentActor.UserId, input, ct));

    private Task<IActionResult> ChangeLicence(string operation, long id, Func<CompanyLicensingStore, Task<string>> action) =>
        ManageLicences(operation, id, true, async licences =>
        {
            if (id <= 0) return NotFound();
            try
            {
                return (await action(licences)) switch
                {
                    "Saved" => Ok(new { message = "Licence changes saved." }),
                    "Conflict" => Conflict(new { message = "Another administrator changed the licence. Reload and try again." }),
                    _ => NotFound()
                };
            }
            catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        });

    private Task<IActionResult> ManageLicences(string operation, long? id, bool write, Func<CompanyLicensingStore, Task<IActionResult>> action) =>
        Run(async _ =>
        {
            if (write && !HasRecentFactor(CurrentActor))
                return StatusCode(403, new { message = "Sign in again with your configured second factor." });
            var services = HttpContext.RequestServices;
            if (!CompanyLicensingPolicy.Enabled(services.GetRequiredService<IConfiguration>()))
                return StatusCode(503, new { message = "Company licensing is disabled. Enable CompanyLicensing:Enabled with Enforce=false to review existing licences safely." });
            try { return await action(services.GetRequiredService<CompanyLicensingStore>()); }
            catch (Exception error) when (CompanyLicensingPolicy.IsStorageFailure(error))
            {
                CompanyLicensingPolicy.LogStorageFailure(services.GetRequiredService<ILogger<CentralAdminController>>(),
                    operation, id is > 0 ? (ulong)id.Value : null,
                    CompanyLicensingPolicy.Enforced(services.GetRequiredService<IConfiguration>()), error);
                return StatusCode(503, new { message = "Central licensing storage is unavailable." });
            }
        });
}
