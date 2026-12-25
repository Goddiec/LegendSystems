using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LegendSystems.API.Controllers;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CompanyAccessInput(long CompanyId, Guid? PreviousSessionId = null);

public sealed partial class CentralAuthController
{
    [HttpGet("companies")]
    [Authorize(Policy = CentralSessionsSetup.IdentityPolicy)]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> AssignedCompanies(CancellationToken ct) => SessionAction(async _ =>
    {
        if (HttpContext.RequestServices.GetService<OperationalCompanySessions>() is not { } service)
            return StatusCode(503, new { message = "Company access requires the approved company session configuration." });
        return await service.ListAsync(Request.Cookies[AccessCookie], ct) is { } result ? Ok(result) : Unauthorized();
    });

    [HttpPost("company-access")]
    [Authorize(Policy = CentralSessionsSetup.IdentityPolicy)]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> CompanyAccess(CompanyAccessInput request, CancellationToken ct) => SessionAction(async _ =>
    {
        if (request.CompanyId <= 0) return BadRequest();
        if (HttpContext.RequestServices.GetService<OperationalCompanySessions>() is not { } service)
            return StatusCode(503, new { message = "Company sessions require approved V008 and the scoped local configuration." });
        var result = await service.IssueAsync(Request.Cookies[AccessCookie], (ulong)request.CompanyId, ct, request.PreviousSessionId);
        return result is null ? StatusCode(403, new { message = "Company access is unavailable for this assignment." }) : Ok(result);
    });

    [HttpPost("company-access/revoke")]
    [Authorize(Policy = CentralSessionsSetup.IdentityPolicy)]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> RevokeCompanyAccess(CompanyAccessInput request, CancellationToken ct) => SessionAction(async _ =>
    {
        if (request.CompanyId <= 0) return BadRequest();
        if (HttpContext.RequestServices.GetService<OperationalCompanySessions>() is not { } service) return StatusCode(503);
        await service.RevokeAsync(Request.Cookies[AccessCookie], (ulong)request.CompanyId, ct);
        return NoContent();
    });
}

[ApiController]
[Route("api/company-session")]
[Authorize]
public sealed class CompanySessionController : ControllerBase
{
    [HttpGet("context")]
    public async Task<IActionResult> Context(CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        try
        {
            var settings = await HttpContext.RequestServices.GetRequiredService<OperationalCompanySessions>()
                .ReadWorkspaceSettingsAsync(scope, ct);
            object? subscription = null;
            if (HttpContext.Items.TryGetValue(CompanyLicensingPolicy.LicenceItem, out var value))
            {
                var services = HttpContext.RequestServices;
                var licensing = services.GetRequiredService<CompanyLicensingStore>();
                var preferences = new LicensingPreferences();
                try
                {
                    await using var db = licensing.CreateConnection();
                    await db.OpenAsync(ct);
                    preferences = await SubscriptionPackages.PreferencesAsync(db, ct);
                }
                catch (Exception error) when (CompanyLicensingPolicy.IsStorageFailure(error))
                {
                    CompanyLicensingPolicy.LogStorageFailure(services.GetRequiredService<ILogger<CompanySessionController>>(),
                        "WorkspaceNotice", scope.Company.Id, false, error);
                }
                subscription = LicenceNotice.View(value as CompanyLicence, licensing.Now, preferences,
                    CompanyLicensingPolicy.Enforced(services.GetRequiredService<IConfiguration>()), scope.ErpAdministrator);
            }
            return Ok(new { companyId = scope.Company.Id, company = scope.Company.Name, companyCode = scope.Company.Code, centralUserId = scope.CentralUser,
                database = scope.Company.Database, erpUserId = scope.ErpUser,
                username = scope.Username, erpAdministrator = scope.ErpAdministrator, permissionGroup = scope.Group, permissions = scope.Permissions, stores = scope.Stores, settings,
                licence = subscription });
        }
        catch (MySqlConnector.MySqlException)
        {
            return StatusCode(503, new { message = "Company workspace settings are unavailable." });
        }
    }
}
