using LegendSystems.API.Reports;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/reports")]
    [Authorize]
    public sealed class SalesDocumentPdfController : ControllerBase
    {
        private readonly PrintingDocuments _printingDocuments;

        public SalesDocumentPdfController(IConfiguration configuration, IHttpContextAccessor httpContextAccessor)
        {
            // Preserve the existing report provider and layout.
            _printingDocuments = new PrintingDocuments(configuration, httpContextAccessor);
        }

        [HttpGet("sales-document-pdf")]
        [CompanyOperation("GET", "sales-document-pdf", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode")]
        public IActionResult GetSalesDocumentPdf(
            [FromQuery] string documentNumber,
            [FromQuery] int docType,
            [FromQuery] string storeCode)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !CompanyAssignedStores.Allows(scope, storeCode) ||
                !PrintingDocuments.CanPrint(scope, docType))
                return Forbid();
            if (string.IsNullOrWhiteSpace(documentNumber) || documentNumber.Trim().Length > 60 ||
                string.IsNullOrWhiteSpace(storeCode) || storeCode.Trim().Length != 3)
                return BadRequest(new { success = false, message = "Invalid document or store." });
            try
            {
                var pdf = _printingDocuments.ExportSingleDocumentPdf(documentNumber, docType, storeCode);
                var safeName = Regex.Replace(documentNumber ?? "SalesDocument", @"[<>:""/\\|?*\x00-\x1F]", "_");
                return File(pdf, "application/pdf", $"{safeName}.pdf");
            }
            catch (UnauthorizedAccessException)
            {
                return Forbid();
            }
            catch (InvalidOperationException)
            {
                return BadRequest(new { success = false, message = "Unable to generate the selected document PDF." });
            }
        }
    }
}
