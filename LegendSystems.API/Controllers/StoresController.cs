using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/stores")]
    [Authorize]
    public sealed class StoresController : ControllerBase
    {
        private readonly ILogger<StoresController> _logger;

        public StoresController(
            ILogger<StoresController> logger)
        {
            _logger = logger;
        }

        // GET https://localhost:7361/api/stores
        [HttpGet]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope)
                return StatusCode(StatusCodes.Status403Forbidden);

            if (scope.Stores.Count == 0)
                return Ok(new { success = true, data = Array.Empty<StoreDto>() });

            try
            {
                var stores = new List<StoreDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        alias,
                        COALESCE(NULLIF(TRIM(alias), ''), NULLIF(TRIM(description), ''), '') AS description,
                        COALESCE(NULLIF(TRIM(alias), ''), NULLIF(TRIM(description), ''), '') AS displayName,
                        COALESCE(TRIM(storeRegion), '') AS storeRegion
                    FROM tblmultistore
                    ORDER BY code;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                var codeOrdinal = reader.GetOrdinal("code");
                var aliasOrdinal = reader.GetOrdinal("alias");
                var descriptionOrdinal = reader.GetOrdinal("description");
                var regionOrdinal = reader.GetOrdinal("storeRegion");
                var displayNameOrdinal = reader.GetOrdinal("displayName");

                while (await reader.ReadAsync(cancellationToken))
                {
                    var code = reader.IsDBNull(codeOrdinal) ? string.Empty : reader.GetString(codeOrdinal);
                    if (!scope.Stores.Contains(code.Trim(), StringComparer.Ordinal)) continue;
                    stores.Add(new StoreDto
                    {
                        Code = code,
                        Alias = reader.IsDBNull(aliasOrdinal) ? string.Empty : reader.GetString(aliasOrdinal),
                        Description = reader.IsDBNull(descriptionOrdinal) ? string.Empty : reader.GetString(descriptionOrdinal),
                        StoreRegion = reader.IsDBNull(regionOrdinal) ? string.Empty : reader.GetString(regionOrdinal),
                        DisplayName = reader.IsDBNull(displayNameOrdinal) ? string.Empty : reader.GetString(displayNameOrdinal)
                    });
                }

                return Ok(new { success = true, data = stores });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load stores from tblmultistore.");
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load stores. Check the API log for details."
                });
            }
        }

    }

    public sealed class StoreDto
    {
        public string Code { get; set; } = string.Empty;
        public string Alias { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string StoreRegion { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }
}
