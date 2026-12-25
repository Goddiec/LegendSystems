using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
namespace LegendSystems.API.Controllers;
[ApiController, Authorize, Route("api/reports/tax-periods")]
public sealed class TaxReportPeriodsController : ControllerBase
{
    [HttpGet, CompanyOperation("GET", "financial-periods-read")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if(HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        try { LegacyTaxReport.Authorize(scope); } catch(UnauthorizedAccessException) { return Forbid(); }
        await using var db=await CompanyOperationalConnection.OpenAsync(HttpContext,()=>throw new InvalidOperationException("Company session required."),ct);
        await using var cmd=new MySqlCommand("SELECT ID,PeriodCode,StartDate,EndDate,COALESCE(Closed,0) FROM tbltaxperiods WHERE StartDate IS NOT NULL AND EndDate>=StartDate ORDER BY StartDate,ID",db);
        await using var r=await cmd.ExecuteReaderAsync(ct);var periods=new List<object>();
        while(await r.ReadAsync(ct)) periods.Add(new {id=r.GetInt32(0),code=Convert.ToString(r.GetValue(1)),startDate=r.GetDateTime(2).ToString("yyyy-MM-dd"),endDate=r.GetDateTime(3).ToString("yyyy-MM-dd"),closed=r.GetInt32(4)==1});
        return Ok(new {success=true,data=periods});
    }
}
