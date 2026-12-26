using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    public sealed class CashbookDescriptionDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    [ApiController]
    [Route("api/lookups")]
    [Authorize]
    public sealed class CashbookDescriptionController : ControllerBase
    {
        private readonly ILogger<CashbookDescriptionController> _logger;

        public CashbookDescriptionController(
            ILogger<CashbookDescriptionController> logger)
        {
            _logger = logger;
        }

        // GET: /api/lookups/descriptions
        // Reads the description codes maintained in tbldescription.
        [HttpGet("descriptions")]
        [CompanyOperation("GET", "cashbook-description-lookup")]
        public async Task<IActionResult> GetDescriptions(
            CancellationToken cancellationToken)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope)
                return Unauthorized(new { success = false, message = "A validated company session is required." });

            if (!(scope.Permissions.TryGetValue("ERPProcessCashbook", out var cashbook) && cashbook == 1) &&
                !(scope.Permissions.TryGetValue("ERPJournalEntry", out var journal) && journal == 1))
                return Forbid();

            try
            {
                const string sql = @"
                    SELECT
                        TRIM(Code) AS Code,
                        TRIM(Description) AS Description
                    FROM tbldescription
                    WHERE COALESCE(TRIM(Description), '') <> ''
                    ORDER BY Code;";

                var descriptions = new List<CashbookDescriptionDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext,
                    () => throw new InvalidOperationException("A validated company session is required."),
                    cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                var codeOrdinal = reader.GetOrdinal("Code");
                var descriptionOrdinal = reader.GetOrdinal("Description");

                while (await reader.ReadAsync(cancellationToken))
                {
                    descriptions.Add(new CashbookDescriptionDto
                    {
                        Code = reader.IsDBNull(codeOrdinal)
                            ? string.Empty
                            : reader.GetString(codeOrdinal).Trim(),

                        Description = reader.IsDBNull(descriptionOrdinal)
                            ? string.Empty
                            : reader.GetString(descriptionOrdinal).Trim().ToUpperInvariant()
                    });
                }

                // The Cashbook HTML lookup accepts this { success, data } response.
                return Ok(new
                {
                    success = true,
                    data = descriptions,
                    count = descriptions.Count
                });
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed loading Cashbook descriptions from tbldescription.");

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Failed loading Cashbook descriptions. Check the API log for details."
                });
            }
        }
    }
}
