using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/product-categories")]
    [Authorize]
    public class ProductCategoriesController : ControllerBase, IAsyncActionFilter
    {
        private const string CategoryPermission = "ERPItemCategory";
        private readonly ILogger<ProductCategoriesController> _logger;

        public ProductCategoriesController(ILogger<ProductCategoriesController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            if (!context.HttpContext.Items.TryGetValue(OperationalCompanySessions.ScopeItem, out var value)
                || value is not CompanyScope scope
                || !scope.Permissions.TryGetValue(CategoryPermission, out var allowed)
                || allowed != 1)
            {
                context.Result = new ObjectResult(new
                {
                    success = false,
                    message = "A valid company session and inventory category permission are required."
                })
                { StatusCode = StatusCodes.Status403Forbidden };
                return;
            }

            await next();
        }

        private async Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
            => await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        // GET: api/product-categories/main

        [HttpGet("main")]
        [CompanyOperation("GET", CategoryPermission)]
        public async Task<IActionResult> GetMainCategories(
            CancellationToken cancellationToken)
        {
            const string sql = @"
        SELECT 
            code, 
            description
        FROM tblinventorycategory
        WHERE description IS NOT NULL
          AND TRIM(description) <> ''
        ORDER BY code;";

            return await ExecuteCategoryQuery(
                sql,
                null,
                cancellationToken);
        }


        // GET: api/product-categories/sub?main=001
        [HttpGet("sub")]
        [CompanyOperation("GET", CategoryPermission, "main")]
        public async Task<IActionResult> GetSubCategories(
            [FromQuery] string main,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(main))
                return BadRequest(new { success = false, message = "Main category code is required." });

            // The legacy form uses comboCatMain.Text.Remove(3), i.e. the first 3 code characters.
            var mainCode = main.Trim();
            if (mainCode.Length > 3) mainCode = mainCode.Substring(0, 3);

            const string sql = @"
                SELECT code, description
                FROM tblinventorycategorysub
                WHERE main = @main
                ORDER BY code;";

            return await ExecuteCategoryQuery(sql, command =>
                command.Parameters.AddWithValue("@main", mainCode), cancellationToken);
        }

        // GET: api/product-categories/last?main=001&sub=00101
        [HttpGet("last")]
        [CompanyOperation("GET", CategoryPermission, "main", "sub")]
        public async Task<IActionResult> GetLastCategories(
            [FromQuery] string main,
            [FromQuery] string sub,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(main) || string.IsNullOrWhiteSpace(sub))
                return BadRequest(new { success = false, message = "Main and second category codes are required." });

            var mainCode = main.Trim();
            if (mainCode.Length > 3) mainCode = mainCode.Substring(0, 3);

            const string sql = @"
                SELECT code, description
                FROM tblinventorycatsublast
                WHERE main = @main
                  AND sub = @sub
                ORDER BY code;";

            return await ExecuteCategoryQuery(sql, command =>
            {
                command.Parameters.AddWithValue("@main", mainCode);
                command.Parameters.AddWithValue("@sub", sub.Trim());
            }, cancellationToken);
        }


        // POST: api/product-categories/main
        [HttpPost("main")]
        [CompanyOperation("POST", CategoryPermission, MaxBodyBytes = 4096)]
        public async Task<IActionResult> CreateMainCategory(
            [FromBody] InventoryCategorySaveRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description))
                return BadRequest(new { success = false, message = "Category code and description are required." });

            var code = request.Code.Trim();
            var description = request.Description.Trim();

            if (code.Length > 45 || description.Length > 45)
                return BadRequest(new { success = false, message = "Code and description cannot exceed 45 characters." });

            try
            {
                const string sql = @"
                    INSERT INTO tblinventorycategory (code, description)
                    VALUES (@code, @description);";

                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@code", code);
                command.Parameters.AddWithValue("@description", description);
                await command.ExecuteNonQueryAsync(cancellationToken);

                return Ok(new { success = true, message = "Inventory category created successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = $"Category code '{code}' already exists." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create inventory category {CategoryCode}.", code);
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { success = false, message = "Unable to create inventory category." });
            }
        }

        // PUT: api/product-categories/main/{code}
        [HttpPut("main/{code}")]
        [CompanyOperation("PUT", CategoryPermission, MaxBodyBytes = 4096)]
        public async Task<IActionResult> UpdateMainCategory(
            [FromRoute] string code,
            [FromBody] InventoryCategorySaveRequest request,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code) ||
                request == null ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description))
                return BadRequest(new { success = false, message = "Category code and description are required." });

            var originalCode = code.Trim();
            var newCode = request.Code.Trim();
            var description = request.Description.Trim();

            if (newCode.Length > 45 || description.Length > 45)
                return BadRequest(new { success = false, message = "Code and description cannot exceed 45 characters." });

            try
            {
                const string sql = @"
                    UPDATE tblinventorycategory
                    SET code = @newCode,
                        description = @description
                    WHERE code = @originalCode;";

                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@newCode", newCode);
                command.Parameters.AddWithValue("@description", description);
                command.Parameters.AddWithValue("@originalCode", originalCode);

                int affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Inventory category was not found." });

                return Ok(new { success = true, message = "Inventory category updated successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = $"Category code '{newCode}' already exists." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update inventory category {CategoryCode}.", originalCode);
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { success = false, message = "Unable to update inventory category." });
            }
        }

        // DELETE: api/product-categories/main/{code}
        [HttpDelete("main/{code}")]
        [CompanyOperation("DELETE", CategoryPermission)]
        public async Task<IActionResult> DeleteMainCategory(
            [FromRoute] string code,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code))
                return BadRequest(new { success = false, message = "Category code is required." });

            try
            {
                const string sql = @"
                    DELETE FROM tblinventorycategory
                    WHERE code = @code;";

                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@code", code.Trim());

                int affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Inventory category was not found." });

                return Ok(new { success = true, message = "Inventory category deleted successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete inventory category {CategoryCode}.", code);
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { success = false, message = "Unable to delete inventory category. It may be in use by inventory items." });
            }
        }

        private async Task<IActionResult> ExecuteCategoryQuery(
            string sql,
            Action<MySqlCommand>? addParameters,
            CancellationToken cancellationToken)
        {
            try
            {
                var rows = new List<InventoryCategoryOption>();

                await using var connection = await OpenConnectionAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                addParameters?.Invoke(command);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var codeOrdinal = reader.GetOrdinal("code");
                var descriptionOrdinal = reader.GetOrdinal("description");

                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(new InventoryCategoryOption
                    {
                        Code = reader.IsDBNull(codeOrdinal) ? string.Empty : reader.GetString(codeOrdinal),
                        Description = reader.IsDBNull(descriptionOrdinal) ? string.Empty : reader.GetString(descriptionOrdinal)
                    });
                }

                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load product inventory categories.");
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load inventory categories."
                });
            }
        }
    }

    public sealed class InventoryCategoryOption
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class InventoryCategorySaveRequest
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
