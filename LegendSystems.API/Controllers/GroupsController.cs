using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/groups")]
    [Authorize]
    public class GroupsController : ControllerBase
    {
        private readonly ILogger<GroupsController> _logger;

        public GroupsController(
            ILogger<GroupsController> logger)
        {
            _logger = logger;
        }

        // GET: api/groups?store=001
        [HttpGet]
        [CompanyOperation("GET", "ERPEditItem", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetByStore(
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(store))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            store = store.Trim();
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A three-character store code is required." });

            var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditItem", out var permission) || permission != 1 ||
                !scope.Stores.Contains(store, StringComparer.Ordinal))
                return Forbid();

            try
            {
                var groups = new List<ProductGroupDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

                const string sql = @"
                    SELECT code, description
                    FROM tblgroups
                    WHERE store = @store
                      AND description IS NOT NULL
                      AND TRIM(description) <> ''
                    ORDER BY code;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue("@store", store);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    groups.Add(new ProductGroupDto
                    {
                        Code = reader.IsDBNull(0)
                            ? string.Empty
                            : reader.GetString(0),

                        Description = reader.IsDBNull(1)
                            ? string.Empty
                            : reader.GetString(1)
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = groups
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error loading product groups for store {Store}.",
                    store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load product groups."
                });
            }
        }
    }

    public class ProductGroupDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
