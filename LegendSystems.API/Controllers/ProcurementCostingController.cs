using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/procurement")]
public sealed class ProcurementCostingController : ControllerBase
{
    [HttpPost("landed-cost/preview")]
    [CompanyOperation("POST", "ERPPurchaseOrder", MaxBodyBytes = 262144)]
    [RequestSizeLimit(262144)]
    public IActionResult Preview(ProcurementCostRequest request)
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        if (scope is null ||
            !scope.Permissions.TryGetValue("ERPPurchaseOrder", out var purchasing) || purchasing != 1 ||
            !scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) || hideCost != 0)
            return Forbid();
        try
        {
            return Ok(ProcurementCosting.Calculate(request));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (OverflowException)
        {
            return BadRequest(new { message = "A value exceeds the supported costing range." });
        }
    }
}
