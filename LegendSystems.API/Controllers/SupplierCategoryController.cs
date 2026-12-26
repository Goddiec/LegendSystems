using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/supplier-categories")]
    [Authorize]
    public class SupplierCategoryController : ControllerBase
    {
        private readonly ILogger<SupplierCategoryController> _logger;

        public SupplierCategoryController(
            ILogger<SupplierCategoryController> logger)
        {
            _logger = logger;
        }

        [HttpGet]
        [CompanyOperation("GET", "ERPSupplierCategory")]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPSupplierCategory", out var permission) || permission != 1)
                return StatusCode(403);


            try
            {
                var data = new List<SupplierCategoryDto>();
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    SELECT ID, sup_cat_code, sup_cat_description
                    FROM tblsuppliercategories
                    ORDER BY sup_cat_code, ID;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    data.Add(new SupplierCategoryDto
                    {
                        Id = reader.GetInt32("ID"),
                        Code = reader.IsDBNull(reader.GetOrdinal("sup_cat_code"))
                            ? string.Empty
                            : reader.GetString("sup_cat_code"),
                        Description = reader.IsDBNull(reader.GetOrdinal("sup_cat_description"))
                            ? string.Empty
                            : reader.GetString("sup_cat_description")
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
                _logger.LogError(ex, "Failed to load supplier categories.");
                return StatusCode(500, new { success = false, message = "Unable to load supplier categories." });
            }
        }

        [HttpPost]
        [CompanyOperation("POST", "ERPSupplierCategory", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create(
            [FromBody] SupplierCategoryRequest request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPSupplierCategory", out var permission) || permission != 1)
                return StatusCode(403);

            var validation = Validate(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                if (await CodeExistsAsync(connection, request.Code!, null, cancellationToken))
                    return Conflict(new
                    {
                        success = false,
                        message = $"Supplier category code '{request.Code!.Trim()}' already exists."
                    });

                const string sql = @"
                    INSERT INTO tblsuppliercategories (sup_cat_code, sup_cat_description)
                    VALUES (@Code, @Description);
                    SELECT LAST_INSERT_ID();";

                await using var command = new MySqlCommand(sql, connection);
                AddParameters(command, request);

                var id = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));

                return Ok(new
                {
                    success = true,
                    message = "Supplier category created successfully.",
                    data = new SupplierCategoryDto
                    {
                        Id = id,
                        Code = request.Code!.Trim(),
                        Description = request.Description!.Trim().ToUpperInvariant()
                    }
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = "This supplier category code already exists." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create supplier category.");
                return StatusCode(500, new { success = false, message = "Unable to create supplier category." });
            }
        }

        [HttpPut("{id:int}")]
        [CompanyOperation("PUT", "ERPSupplierCategory", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(
            int id,
            [FromBody] SupplierCategoryRequest request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPSupplierCategory", out var permission) || permission != 1)
                return StatusCode(403);

            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid supplier category ID." });

            var validation = Validate(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                if (!await CategoryExistsAsync(connection, id, cancellationToken))
                    return NotFound(new { success = false, message = "Supplier category was not found." });

                if (await CodeExistsAsync(connection, request.Code!, id, cancellationToken))
                    return Conflict(new
                    {
                        success = false,
                        message = $"Supplier category code '{request.Code!.Trim()}' already exists."
                    });

                const string sql = @"
                    UPDATE tblsuppliercategories
                    SET sup_cat_code = @Code,
                        sup_cat_description = @Description
                    WHERE ID = @Id;";

                await using var command = new MySqlCommand(sql, connection);
                AddParameters(command, request);
                command.Parameters.AddWithValue("@Id", id);
                await command.ExecuteNonQueryAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Supplier category updated successfully.",
                    data = new SupplierCategoryDto
                    {
                        Id = id,
                        Code = request.Code!.Trim(),
                        Description = request.Description!.Trim().ToUpperInvariant()
                    }
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = "This supplier category code already exists." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update supplier category {CategoryId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update supplier category." });
            }
        }

        [HttpDelete("{id:int}")]
        [CompanyOperation("DELETE", "ERPSupplierCategory")]
        public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPSupplierCategory", out var permission) || permission != 1)
                return StatusCode(403);

            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid supplier category ID." });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = "DELETE FROM tblsuppliercategories WHERE ID = @Id;";
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Id", id);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Supplier category was not found." });

                return Ok(new { success = true, message = "Supplier category deleted successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1451)
            {
                return Conflict(new
                {
                    success = false,
                    message = "This supplier category is being used by supplier records and cannot be deleted."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete supplier category {CategoryId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete supplier category." });
            }
        }

        private static string? Validate(SupplierCategoryRequest? request)
        {
            if (request == null)
                return "A supplier category request is required.";

            request.Code = request.Code?.Trim();
            request.Description = request.Description?.Trim().ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(request.Code))
                return "Supplier category code is required.";
            if (request.Code.Length > 10)
                return "Supplier category code cannot exceed 10 characters.";
            if (string.IsNullOrWhiteSpace(request.Description))
                return "Supplier category description is required.";
            if (request.Description.Length > 100)
                return "Supplier category description cannot exceed 100 characters.";

            return null;
        }

        private static void AddParameters(MySqlCommand command, SupplierCategoryRequest request)
        {
            command.Parameters.AddWithValue("@Code", request.Code);
            command.Parameters.AddWithValue("@Description", request.Description);
        }

        private static async Task<bool> CodeExistsAsync(
            MySqlConnection connection,
            string code,
            int? excludeId,
            CancellationToken cancellationToken)
        {
            const string sql = @"
                SELECT COUNT(*)
                FROM tblsuppliercategories
                WHERE UPPER(TRIM(sup_cat_code)) = UPPER(TRIM(@Code))
                  AND (@ExcludeId IS NULL OR ID <> @ExcludeId);";

            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@Code", code);
            command.Parameters.AddWithValue("@ExcludeId", excludeId.HasValue ? excludeId.Value : DBNull.Value);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        }

        private static async Task<bool> CategoryExistsAsync(
            MySqlConnection connection,
            int id,
            CancellationToken cancellationToken)
        {
            const string sql = "SELECT COUNT(*) FROM tblsuppliercategories WHERE ID = @Id;";
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@Id", id);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        }


        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
            => CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);
    }

    public class SupplierCategoryRequest
    {
        public string? Code { get; set; }
        public string? Description { get; set; }
    }

    public class SupplierCategoryDto
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
