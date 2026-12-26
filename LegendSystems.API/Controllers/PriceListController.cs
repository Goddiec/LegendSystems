using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/price-list")]
    [Authorize]
    public class PriceListController : ControllerBase
    {
        private readonly ILogger<PriceListController> _logger;

        public PriceListController(ILogger<PriceListController> logger)
        {
            _logger = logger;
        }

        [HttpGet]
        [CompanyOperation("GET", "price-list-lookup")]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope)
                return StatusCode(403, new { success = false, message = "A central company session is required." });

            try
            {
                var data = new List<PriceListDto>();
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT code, description
                    FROM tblpricelist
                    WHERE code IS NOT NULL AND TRIM(code) <> ''
                    ORDER BY code;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    data.Add(new PriceListDto
                    {
                        Code = reader.IsDBNull(reader.GetOrdinal("code")) ? "" : reader.GetString("code"),
                        Description = reader.IsDBNull(reader.GetOrdinal("description")) ? "" : reader.GetString("description")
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
                _logger.LogError(ex, "Error loading price lists.");
                return StatusCode(500, new { success = false, message = "Unable to load price lists." });
            }
        }
    }

    public class PriceListDto
    {
        public string Code { get; set; } = "";
        public string Description { get; set; } = "";
    }
}
