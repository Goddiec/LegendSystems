using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAdminController
{
    [HttpGet("users/{user:long}/assignments")]
    public Task<IActionResult> UserAssignments(long user, CancellationToken ct) => WithAssignments(async service =>
        user > 0 && await service.ListAsync(CurrentActor, (ulong)user, ct) is { } result ? Ok(result) : NotFound());

    [HttpGet("users/{user:long}/assignments/{company:long}/erp-users")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> AssignmentErpUsers(long user, long company, string? search, int page, CancellationToken ct) =>
        WithAssignments(async service =>
        {
            if (user <= 0 || company <= 0 || search?.Length > 100) return BadRequest();
            return await service.UsersAsync(CurrentActor, (ulong)user, (ulong)company, search?.Trim() ?? "",
                Math.Clamp(page, 1, 10_000), ct) is { } result ? Ok(result) :
                NotFound(new { message = "ERP users are unavailable for this user or company." });
        });

    [HttpPost("users/{user:long}/assignments/{company:long}")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ChangeAssignment(long user, long company, CentralAssignmentChange input, CancellationToken ct) =>
        WithAssignments(async service =>
        {
            if (!HasRecentFactor(CurrentActor))
                return StatusCode(403, new { message = "Sign in again with your second factor before changing assignments." });
            if (user <= 0 || company <= 0) return BadRequest();
            var result = await service.ChangeAsync(CurrentActor, (ulong)user, (ulong)company, input, ct);
            return result switch
            {
                "Saved" => Ok(new { message = "Company assignment saved." }),
                "Unchanged" => Ok(new { message = "This assignment already has the selected mapping and status." }),
                "Duplicate" => Conflict(new { message = "This ERP user is already mapped to a central account for this company." }),
                "Inactive" => Conflict(new { message = "Activate the company and central user before assigning access." }),
                "LicenceUserLimit" => Conflict(new { message = "The company has reached its licensed user limit." }),
                "LicenceUnavailable" => Conflict(new { message = "An active company licence is required." }),
                "ErpUnavailable" => Conflict(new { message = "Choose an available ERP user with a valid permission group." }),
                "Denied" or "NotFound" => NotFound(),
                _ => BadRequest(new { message = "Choose a company, ERP user and valid assignment action." })
            };
        });

    private Task<IActionResult> WithAssignments(Func<CentralCompanyAssignments, Task<IActionResult>> action) =>
        Run(_ => HttpContext.RequestServices.GetService<CentralCompanyAssignments>() is { } service
            ? action(service)
            : Task.FromResult<IActionResult>(StatusCode(503, new { message = "Company assignments require the approved company registry configuration." })));
}
