using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace LegendSystems.API.Controllers.POS;

[ApiController]
[Authorize]
[Route("api/pos/sales-documents")]
public sealed class POSA4InvoiceController(IConfiguration configuration, IHttpContextAccessor accessor) : ControllerBase
{
    [HttpGet("a4-pdf")]
    [CompanyOperation("GET", "sales-document-pdf", "documentNumber", "docType", "storeCode", "reprint", StoreQuery = "storeCode")]
    public IActionResult Get([FromQuery] string documentNumber, [FromQuery] int docType, [FromQuery] string storeCode, [FromQuery] bool reprint = false)
    {
        if (!User.HasClaim("bo_pos_terminal", "1") || User.FindFirstValue("bo_pos_till") is not { } till ||
            User.FindFirstValue("bo_pos_store") != storeCode || CompanyAssignedStores.Resolve(HttpContext) is null) return Forbid();
        if (string.IsNullOrWhiteSpace(documentNumber) || documentNumber.Length > 60 || docType is < 1 or > 2)
            return BadRequest(new { message = "Unsupported or invalid POS invoice." });
        try { return File(new PrintingDocuments(configuration, accessor).ExportPosDocumentPdf(documentNumber, docType, storeCode, till, reprint), "application/pdf"); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (InvalidOperationException) { return BadRequest(new { message = "Unable to generate the saved A4 invoice." }); }
    }
}
