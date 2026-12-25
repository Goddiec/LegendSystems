using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/salesman")]
    [Authorize]
    public class SalesmanController : ControllerBase
    {
        private readonly ILogger<SalesmanController> _logger;

        public SalesmanController(ILogger<SalesmanController> logger)
        {
            _logger = logger;
        }

        private static bool CanLookup(CompanyScope scope) =>
            new[] { "ERPTaxinvoice", "ERPQuotation", "ERPSalesOrder", "ERPCreditNote", "POSCashSales", "POSCardSales", "POSAccountSales", "POSCreditNote", "ERPEditCustomer" }
                .Any(permission => scope.Permissions.TryGetValue(permission, out var value) && value == 1);

        // GET: api/salesman?search=riaan
        [HttpGet]
        [CompanyOperation("GET", "salesman-lookup", "search")]
        public async Task<IActionResult> GetAll([FromQuery] string? search = null, CancellationToken cancellationToken = default)
        {
            if (CompanyAssignedStores.Resolve(HttpContext) is not CompanyScope scope ||
                !CanLookup(scope))
                return Forbid();

            try
            {
                var data = new List<SalesmanDto>();
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT Code, Description
                    FROM tblsalesman
                    WHERE COALESCE(Blocked, 0) = 0
                      AND (@search = '' OR Code LIKE @pattern OR Description LIKE @pattern)
                    ORDER BY Description, Code;";

                await using var command = new MySqlCommand(sql, connection);
                var searchValue = search?.Trim() ?? "";
                command.Parameters.AddWithValue("@search", searchValue);
                command.Parameters.AddWithValue("@pattern", $"%{searchValue}%");

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    data.Add(new SalesmanDto
                    {
                        Code = reader.IsDBNull(reader.GetOrdinal("Code")) ? "" : reader.GetString("Code"),
                        Description = reader.IsDBNull(reader.GetOrdinal("Description")) ? "" : reader.GetString("Description")
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading sales representatives.");
                return StatusCode(500, new { success = false, message = "Unable to load sales representatives." });
            }
        }
    }

    public class SalesmanDto
    {
        public string Code { get; set; } = "";
        public string Description { get; set; } = "";
    }
}
