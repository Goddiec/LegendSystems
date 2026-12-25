using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/customer-categories")]
    [Authorize]
    public class CustomerCategoriesController : ControllerBase
    {
        private const string RequiredPermission = "ERPCustomerCategory";
        private readonly ILogger<CustomerCategoriesController> _logger;

        public CustomerCategoriesController(ILogger<CustomerCategoriesController> logger)
        {
            _logger = logger;
        }

        private bool HasPermission() =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope &&
            scope.Permissions.TryGetValue(RequiredPermission, out var permission) && permission == 1;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        [HttpGet]
        [CompanyOperation("GET", RequiredPermission)]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            if (!HasPermission()) return Forbid();
            try
            {
                var data = new List<CustomerCategoryDto>();
                await using var connection = await OpenCompanyAsync(cancellationToken);
                const string sql = @"SELECT ID, cust_cat_code, cust_cat_description
                                     FROM tblcustomercategories
                                     ORDER BY cust_cat_code, ID;";
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    data.Add(new CustomerCategoryDto
                    {
                        Id = reader.GetInt32("ID"),
                        Code = reader.IsDBNull(reader.GetOrdinal("cust_cat_code")) ? "" : reader.GetString("cust_cat_code"),
                        Description = reader.IsDBNull(reader.GetOrdinal("cust_cat_description")) ? "" : reader.GetString("cust_cat_description")
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load customer categories.");
                return StatusCode(500, new { success = false, message = "Unable to load customer categories." });
            }
        }

        [HttpPost]
        [CompanyOperation("POST", RequiredPermission, MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create([FromBody] CustomerCategoryRequest request, CancellationToken cancellationToken)
        {
            if (!HasPermission()) return Forbid();
            var validation = Validate(request);
            if (validation != null) return BadRequest(new { success = false, message = validation });
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                if (await CodeExistsAsync(connection, request.Code!, null, cancellationToken))
                    return Conflict(new { success = false, message = $"Customer category code '{request.Code!.Trim()}' already exists." });

                const string sql = @"INSERT INTO tblcustomercategories (cust_cat_code, cust_cat_description)
                                     VALUES (@Code, @Description);
                                     SELECT LAST_INSERT_ID();";
                await using var command = new MySqlCommand(sql, connection);
                AddParameters(command, request);
                var id = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
                return Ok(new
                {
                    success = true,
                    message = "Customer category created successfully.",
                    data = new CustomerCategoryDto { Id = id, Code = request.Code!.Trim(), Description = request.Description!.Trim() }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create customer category.");
                return StatusCode(500, new { success = false, message = "Unable to create the customer category." });
            }
        }

        [HttpPut("{id:int}")]
        [CompanyOperation("PUT", RequiredPermission, MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(int id, [FromBody] CustomerCategoryRequest request, CancellationToken cancellationToken)
        {
            if (!HasPermission()) return Forbid();
            if (id <= 0) return BadRequest(new { success = false, message = "Invalid customer category ID." });
            var validation = Validate(request);
            if (validation != null) return BadRequest(new { success = false, message = validation });
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                if (!await CategoryExistsAsync(connection, id, cancellationToken))
                    return NotFound(new { success = false, message = "Customer category was not found." });
                if (await CodeExistsAsync(connection, request.Code!, id, cancellationToken))
                    return Conflict(new { success = false, message = $"Customer category code '{request.Code!.Trim()}' already exists." });

                const string sql = @"UPDATE tblcustomercategories
                                     SET cust_cat_code = @Code,
                                         cust_cat_description = @Description
                                     WHERE ID = @Id;";
                await using var command = new MySqlCommand(sql, connection);
                AddParameters(command, request);
                command.Parameters.AddWithValue("@Id", id);
                await command.ExecuteNonQueryAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    message = "Customer category updated successfully.",
                    data = new CustomerCategoryDto { Id = id, Code = request.Code!.Trim(), Description = request.Description!.Trim() }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update customer category {CategoryId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update the customer category." });
            }
        }

        [HttpDelete("{id:int}")]
        [CompanyOperation("DELETE", RequiredPermission)]
        public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
        {
            if (!HasPermission()) return Forbid();
            if (id <= 0) return BadRequest(new { success = false, message = "Invalid customer category ID." });
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                const string sql = "DELETE FROM tblcustomercategories WHERE ID = @Id;";
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Id", id);
                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0) return NotFound(new { success = false, message = "Customer category was not found." });
                return Ok(new { success = true, message = "Customer category deleted successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1451 || ex.Number == 1452)
            {
                return Conflict(new { success = false, message = "This customer category is being used by customer records and cannot be deleted." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete customer category {CategoryId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete the customer category." });
            }
        }

        private static string? Validate(CustomerCategoryRequest request)
        {
            if (request is null) return "Customer category details are required.";
            request.Code = request.Code?.Trim();
            request.Description = request.Description?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(request.Code)) return "Customer category code is required.";
            if (string.IsNullOrWhiteSpace(request.Description)) return "Customer category description is required.";
            if (request.Code.Length > 10) return "Customer category code cannot exceed 10 characters.";
            if (request.Description.Length > 100) return "Customer category description cannot exceed 100 characters.";
            return null;
        }

        private static void AddParameters(MySqlCommand command, CustomerCategoryRequest request)
        {
            command.Parameters.AddWithValue("@Code", request.Code);
            command.Parameters.AddWithValue("@Description", request.Description);
        }

        private static async Task<bool> CodeExistsAsync(MySqlConnection connection, string code, int? excludeId, CancellationToken cancellationToken)
        {
            const string sql = @"SELECT COUNT(*) FROM tblcustomercategories
                                 WHERE cust_cat_code = @Code
                                   AND (@ExcludeId IS NULL OR ID <> @ExcludeId);";
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@Code", code.Trim());
            command.Parameters.AddWithValue("@ExcludeId", excludeId.HasValue ? excludeId.Value : DBNull.Value);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        }

        private static async Task<bool> CategoryExistsAsync(MySqlConnection connection, int id, CancellationToken cancellationToken)
        {
            const string sql = "SELECT COUNT(*) FROM tblcustomercategories WHERE ID = @Id;";
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@Id", id);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        }
    }

    public class CustomerCategoryRequest
    {
        public string? Code { get; set; }
        public string? Description { get; set; }
    }

    public class CustomerCategoryDto
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
