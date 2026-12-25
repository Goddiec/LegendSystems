using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/vat")]
    [Authorize]
    public class POSVatController : ControllerBase
    {
        private readonly ILogger<POSVatController> _logger;

        public POSVatController(
            ILogger<POSVatController> logger)
        {
            _logger = logger;
        }


        // GET: api/vat
        [HttpGet]
        [CompanyOperation("GET", "vat-lookup")]
        public async Task<IActionResult> GetAll(
            CancellationToken cancellationToken)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope)
                return StatusCode(403, new { success = false, message = "A validated company session is required." });


            try
            {
                var taxes = new List<VatDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);

                const string sql = @"
                    SELECT
                        ID,
                        tax_code,
                        tax_description,
                        tax_value,
                        tax_type_codes
                    FROM tbltaxtypes
                    WHERE tax_description IS NOT NULL
                      AND TRIM(tax_description) <> ''
                    ORDER BY tax_code, ID;";

                await using var command =
                    new MySqlCommand(sql, connection);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    taxes.Add(new VatDto
                    {
                        ID = reader.GetInt32("ID"),

                        TaxCode = reader.IsDBNull(
                            reader.GetOrdinal("tax_code"))
                            ? string.Empty
                            : reader.GetString("tax_code"),

                        TaxDescription = reader.IsDBNull(
                            reader.GetOrdinal("tax_description"))
                            ? string.Empty
                            : reader.GetString("tax_description"),

                        TaxValue = reader.IsDBNull(
                            reader.GetOrdinal("tax_value"))
                            ? 0
                            : reader.GetDecimal("tax_value"),

                        TaxTypeCodes = reader.IsDBNull(
                            reader.GetOrdinal("tax_type_codes"))
                            ? string.Empty
                            : reader.GetString("tax_type_codes")
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = taxes
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading VAT types.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load VAT types."
                });
            }
        }
    }

    public class VatDto
    {
        public int ID { get; set; }

        public string TaxCode { get; set; } = string.Empty;

        public string TaxDescription { get; set; } = string.Empty;

        public decimal TaxValue { get; set; }

        public string TaxTypeCodes { get; set; } = string.Empty;
    }
}
