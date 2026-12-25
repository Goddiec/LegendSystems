using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Hosting;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/reports")]
    public sealed class ReportsCatalogController : ControllerBase
    {
        private static readonly Regex SafeReportName = new(
            @"^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IWebHostEnvironment _environment;

        public ReportsCatalogController(IWebHostEnvironment environment)
        {
            _environment = environment;
        }

        [HttpGet("catalog")]
        [CompanyOperation("GET", "ERPReports")]
        public async Task<IActionResult> GetCatalog()
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);

            if (scope is null ||
                !scope.Permissions.TryGetValue("ERPReports", out var permission) ||
                permission != 1)
            {
                return StatusCode(403, new
                {
                    success = false,
                    message = "A valid company session and reports permission are required."
                });
            }

            if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope))
                return new EmptyResult();

            var directory = Path.Combine(
                _environment.ContentRootPath,
                "ReportsFiles",
                "Layouts");

            var layouts = Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "*.repx", SearchOption.TopDirectoryOnly)
                : Enumerable.Empty<string>();

            var reports = layouts
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => !string.IsNullOrWhiteSpace(name) && SafeReportName.IsMatch(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => new
                {
                    id = name,
                    name = SplitWords(name!)
                })
                .ToList();

            if (LegendSystems.API.Reports.LegacyInventoryCategoryListing.CanOpen(scope) &&
                !reports.Any(report => string.Equals(report.id, LegendSystems.API.Reports.LegacyInventoryCategoryListing.Identifier, StringComparison.OrdinalIgnoreCase)))
            {
                reports.Add(new
                {
                    id = (string?)LegendSystems.API.Reports.LegacyInventoryCategoryListing.Identifier,
                    name = "Inventory Category Listing"
                });
            }

            return Ok(new
            {
                success = true,
                data = reports
            });
        }

        private static string SplitWords(string value)
        {
            var spaced = Regex.Replace(value, "([a-z])([A-Z])", "$1 $2");
            spaced = spaced.Replace("_", " ").Replace("-", " ");
            return Regex.Replace(spaced, @"\s+", " ").Trim();
        }
    }
}
