using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/categories")]
    [Authorize]
    public class CategoriesController : ControllerBase
    {
        private readonly ILogger<CategoriesController> _logger;

        public CategoriesController(
            ILogger<CategoriesController> logger)
        {
            _logger = logger;
        }

        private bool HasCompanyAccess() =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope &&
            scope.Permissions.TryGetValue("ERPEditItem", out var permission) && permission == 1;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company session is required."),
                cancellationToken);

        // =====================================================
        // 1. MAIN CATEGORIES
        // GET: api/categories/main
        // Table: tblinventorycategory
        // =====================================================


        [HttpGet("main")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetMainCategories(
            CancellationToken cancellationToken)
        {
            if (!HasCompanyAccess())
                return StatusCode(403, new { success = false, message = "A validated company session and item access are required." });

            try
            {
                var categories = new List<CategoryDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblinventorycategory
                    ORDER BY code;";

                await using var command =
                    new MySqlCommand(sql, connection);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new CategoryDto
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
                    data = categories
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading main categories.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load main categories."
                });
            }
        }

        // =====================================================
        // 1A. MAIN CATEGORIES ORDERED BY DESCRIPTION
        // GET: api/categories/main/by-description
        // Dedicated endpoint for Sales By Item category filters.
        // Existing api/categories/main endpoint remains unchanged.
        // =====================================================

        [HttpGet("main/by-description")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetMainCategoriesByDescription(
            CancellationToken cancellationToken)
        {
            if (!HasCompanyAccess())
                return StatusCode(403, new { success = false, message = "A validated company session and item access are required." });

            try
            {
                var categories = new List<CategoryDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblinventorycategory
                    ORDER BY description;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new CategoryDto
                    {
                        Code = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                        Description = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = categories
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading main categories ordered by description.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load main categories ordered by description."
                });
            }
        }

        // =====================================================
        // 2. SECOND CATEGORIES
        // GET: api/categories/sub?main=001
        // Table: tblinventorycategorysub
        // Filter: main = selected main category code
        // =====================================================

        [HttpGet("sub")]
        [CompanyOperation("GET", "ERPEditItem", "main")]
        public async Task<IActionResult> GetSubCategories(
            [FromQuery] string? main,
            CancellationToken cancellationToken)
        {
            if (!HasCompanyAccess())
                return StatusCode(403, new { success = false, message = "A validated company session and item access are required." });

            try
            {
                var categories = new List<CategoryDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblinventorycategorysub
                    ORDER BY code;";

                await using var command =
                    new MySqlCommand(sql, connection);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new CategoryDto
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
                    data = categories
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error loading second categories.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load second categories."
                });
            }
        }

        // =====================================================
        // 3. THIRD / LAST CATEGORIES
        // GET: api/categories/last?sub=001
        // Table: tblinventorycatsublast
        // Filter: sub = selected second category code
        // =====================================================

        [HttpGet("last")]
        [CompanyOperation("GET", "ERPEditItem", "sub")]
        public async Task<IActionResult> GetLastCategories(
            [FromQuery] string? sub,
            CancellationToken cancellationToken)
        {
            if (!HasCompanyAccess())
                return StatusCode(403, new { success = false, message = "A validated company session and item access are required." });

            try
            {
                var categories = new List<CategoryDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblinventorycatsublast
                    ORDER BY code;";

                await using var command =
                    new MySqlCommand(sql, connection);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new CategoryDto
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
                    data = categories
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error loading third categories.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load third categories."
                });
            }
        }


        // =====================================================
        // 4. FOURTH CATEGORIES
        // GET: api/categories/fourth
        // Table: tblinventorycatsub4th
        // Independent list; main_code is not used for filtering.
        // =====================================================

        [HttpGet("fourth")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetFourthCategories(
            CancellationToken cancellationToken)
        {
            if (!HasCompanyAccess())
                return StatusCode(403, new { success = false, message = "A validated company session and item access are required." });

            try
            {
                var categories = new List<CategoryDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        code,
                        description
                    FROM tblinventorycatsub4th
                    ORDER BY code;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new CategoryDto
                    {
                        Code = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                        Description = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = categories
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading fourth categories.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load fourth categories."
                });
            }
        }
    }

    public class CategoryDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
