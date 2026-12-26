using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Linq;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/companydetail")]
    [Authorize]
    public sealed class CompanyDetailController : ControllerBase
    {
        private readonly ILogger<CompanyDetailController> _logger;

        public CompanyDetailController(
            ILogger<CompanyDetailController> logger)
        {
            _logger = logger;
        }

        // GET https://localhost:7361/api/companydetail?storeCode=001
        // Returns the selected store's tblmultistore.description.
        [HttpGet]
        public async Task<IActionResult> GetCompanyDetail(
            [FromQuery] string? storeCode,
            CancellationToken cancellationToken)
        {
            var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
            if (scope is null)
                return Forbid();

            storeCode = storeCode?.Trim();
            if (string.IsNullOrWhiteSpace(storeCode))
                return BadRequest(new { success = false, message = "Store code is required." });

            if (!scope.Stores.Contains(storeCode, StringComparer.Ordinal))
                return Forbid();

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext,
                    () => throw new InvalidOperationException("A validated company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblmultistore
                    WHERE TRIM(code) = @storeCode
                    ORDER BY code
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@storeCode", storeCode);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"No company/store details were found for store '{storeCode}'."
                    });
                }

                var codeOrdinal = reader.GetOrdinal("code");
                var descriptionOrdinal = reader.GetOrdinal("description");

                var data = new CompanyDetailDto
                {
                    Code = reader.IsDBNull(codeOrdinal)
                        ? string.Empty
                        : reader.GetString(codeOrdinal),
                    Description = reader.IsDBNull(descriptionOrdinal)
                        ? string.Empty
                        : reader.GetString(descriptionOrdinal)
                };

                if (string.IsNullOrWhiteSpace(data.Description))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"The description is empty for store '{data.Code}'."
                    });
                }

                return Ok(new
                {
                    success = true,
                    data
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load company details from tblmultistore for store {StoreCode}.",
                    storeCode);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load company details. Check the API log for details."
                });
            }
        }
    }

    public sealed class CompanyDetailDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
