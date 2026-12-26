using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/inventory-category-sub")]
    public sealed class InventoryCategorySubController : ControllerBase
    {
        private readonly ILogger<InventoryCategorySubController> _logger;

        public InventoryCategorySubController(
            ILogger<InventoryCategorySubController> logger)
        {
            _logger = logger;
        }

        private bool HasAccess =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope &&
            scope.Permissions.TryGetValue("ERPItemCategory", out var permission) && permission == 1;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        [HttpGet("load")]
        [CompanyOperation("GET", "ERPItemCategory")]
        public async Task<IActionResult> Load(CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();

            const string sql = @"
                SELECT
                    id AS Id,
                    code AS Code,
                    `main` AS Main,
                    description AS Description
                FROM tblinventorycategorysub
                ORDER BY code;";

            try
            {
                var categories = new List<InventoryCategorySubDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new InventoryCategorySubDto
                    {
                        Id = reader.GetInt32("Id"),
                        Code = reader.IsDBNull(reader.GetOrdinal("Code"))
                            ? string.Empty : reader.GetString("Code"),
                        Main = reader.IsDBNull(reader.GetOrdinal("Main"))
                            ? null : reader.GetString("Main"),
                        Description = reader.IsDBNull(reader.GetOrdinal("Description"))
                            ? string.Empty : reader.GetString("Description")
                    });
                }

                return Ok(new { success = true, data = categories });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load inventory subcategories.");
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load inventory subcategories."
                });
            }
        }

        [HttpPost("add")]
        [CompanyOperation("POST", "ERPItemCategory", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Add(
            [FromBody] InventoryCategorySubRequest request,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Category code and description are required."
                });
            }

            var code = request.Code.Trim();
            var description = request.Description.Trim();

            if (code.Length > 45 || description.Length > 500)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Category code must be 45 characters or fewer and description 500 characters or fewer."
                });
            }


            const string duplicateSql = @"
                SELECT COUNT(*)
                FROM tblinventorycategorysub
                WHERE code = @code;";

            const string insertSql = @"
                INSERT INTO tblinventorycategorysub (`code`, `main`, description)
                VALUES (@code, NULL, @description);";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var transaction =
                    await connection.BeginTransactionAsync(cancellationToken);

                await using (var duplicateCommand =
                    new MySqlCommand(duplicateSql, connection, transaction))
                {
                    duplicateCommand.Parameters.AddWithValue("@code", code);

                    var duplicateCount = Convert.ToInt32(
                        await duplicateCommand.ExecuteScalarAsync(cancellationToken));

                    if (duplicateCount > 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return Conflict(new
                        {
                            success = false,
                            message = "That category code already exists."
                        });
                    }
                }

                int newId;

                await using (var insertCommand =
                    new MySqlCommand(insertSql, connection, transaction))
                {
                    insertCommand.Parameters.AddWithValue("@code", code);
                    insertCommand.Parameters.AddWithValue("@description", description);

                    await insertCommand.ExecuteNonQueryAsync(cancellationToken);
                    newId = Convert.ToInt32(insertCommand.LastInsertedId);
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Category added successfully.",
                    data = new
                    {
                        Id = newId,
                        Code = code,
                        Main = (string?)null,
                        Description = description
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to add inventory subcategory {Code}.", code);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to add category."
                });
            }
        }

        [HttpDelete("delete/{id:int}")]
        [CompanyOperation("DELETE", "ERPItemCategory")]
        public async Task<IActionResult> Delete(
            int id,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (id <= 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Invalid category ID."
                });
            }


            const string sql = @"
                DELETE FROM tblinventorycategorysub
                WHERE id = @id;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@id", id);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Category not found."
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Category deleted successfully."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete inventory subcategory {Id}.", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to delete category."
                });
            }
        }


        // =========================================================
        // CATEGORY 3 - tblinventorycatsublast
        // =========================================================

        [HttpGet("third/load")]
        [CompanyOperation("GET", "ERPItemCategory")]
        public async Task<IActionResult> LoadThirdCategories(CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();

            const string sql = @"
                SELECT ID AS Id, code AS Code, `sub` AS Sub, `main` AS Main, description AS Description
                FROM tblinventorycatsublast
                ORDER BY code;";

            try
            {
                var categories = new List<InventoryCategorySubLastDto>();
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new InventoryCategorySubLastDto
                    {
                        Id = reader.GetInt32("Id"),
                        Code = reader.IsDBNull(reader.GetOrdinal("Code")) ? null : reader.GetString("Code"),
                        Sub = reader.IsDBNull(reader.GetOrdinal("Sub")) ? null : reader.GetString("Sub"),
                        Main = reader.IsDBNull(reader.GetOrdinal("Main")) ? null : reader.GetString("Main"),
                        Description = reader.IsDBNull(reader.GetOrdinal("Description")) ? null : reader.GetString("Description")
                    });
                }

                return Ok(new { success = true, data = categories });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load third-level inventory categories.");
                return StatusCode(500, new { success = false, message = "Unable to load third-level inventory categories." });
            }
        }

        [HttpPost("third/add")]
        [CompanyOperation("POST", "ERPItemCategory", MaxBodyBytes = 65536)]
        public async Task<IActionResult> AddThirdCategory(
            [FromBody] InventoryCategorySubLastRequest request,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Category code and description are required."
                });
            }

            var code = request.Code.Trim();
            var description = request.Description.Trim();

            if (code.Length > 45 || description.Length > 500)
                return BadRequest(new { success = false, message = "Category code must be 45 characters or fewer and description 500 characters or fewer." });


            const string duplicateSql = @"
                SELECT COUNT(*) FROM tblinventorycatsublast
                WHERE code = @code;";

            const string insertSql = @"
                INSERT INTO tblinventorycatsublast (`code`, `sub`, `main`, description)
                VALUES (@code, NULL, NULL, @description);";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                await using (var duplicateCommand = new MySqlCommand(duplicateSql, connection, transaction))
                {
                    duplicateCommand.Parameters.AddWithValue("@code", code);

                    var count = Convert.ToInt32(await duplicateCommand.ExecuteScalarAsync(cancellationToken));
                    if (count > 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return Conflict(new { success = false, message = "That third-level category code already exists under the selected parent categories." });
                    }
                }

                int newId;
                await using (var insertCommand = new MySqlCommand(insertSql, connection, transaction))
                {
                    insertCommand.Parameters.AddWithValue("@code", code);
                    insertCommand.Parameters.AddWithValue("@description", description);
                    await insertCommand.ExecuteNonQueryAsync(cancellationToken);
                    newId = Convert.ToInt32(insertCommand.LastInsertedId);
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    message = "Third-level category added successfully.",
                    data = new { Id = newId, Code = code, Sub = (string?)null, Main = (string?)null, Description = description }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to add third-level inventory category {Code}.", code);
                return StatusCode(500, new { success = false, message = "Unable to add third-level inventory category." });
            }
        }

        [HttpDelete("third/delete/{id:int}")]
        [CompanyOperation("DELETE", "ERPItemCategory")]
        public async Task<IActionResult> DeleteThirdCategory(int id, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid category ID." });


            const string sql = "DELETE FROM tblinventorycatsublast WHERE ID = @id;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@id", id);
                var affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                    return NotFound(new { success = false, message = "Third-level category not found." });

                return Ok(new { success = true, message = "Third-level category deleted successfully." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete third-level inventory category {Id}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete third-level inventory category." });
            }
        }

        // =========================================================
        // CATEGORY 4 - tblinventorycatsub4th
        // =========================================================

        [HttpGet("fourth/load")]
        [CompanyOperation("GET", "ERPItemCategory")]
        public async Task<IActionResult> LoadFourthCategories(CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();

            const string sql = @"
                SELECT ID AS Id, code AS Code, description AS Description, main_code AS MainCode
                FROM tblinventorycatsub4th
                ORDER BY code;";

            try
            {
                var categories = new List<InventoryCategoryFourthDto>();

                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new InventoryCategoryFourthDto
                    {
                        Id = reader.GetInt32("Id"),
                        Code = reader.IsDBNull(reader.GetOrdinal("Code")) ? string.Empty : reader.GetString("Code"),
                        Description = reader.IsDBNull(reader.GetOrdinal("Description")) ? string.Empty : reader.GetString("Description"),
                        MainCode = reader.IsDBNull(reader.GetOrdinal("MainCode")) ? null : reader.GetString("MainCode")
                    });
                }

                return Ok(new { success = true, data = categories });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load fourth-level inventory categories.");
                return StatusCode(500, new { success = false, message = "Unable to load fourth-level inventory categories." });
            }
        }

        [HttpPost("fourth/add")]
        [CompanyOperation("POST", "ERPItemCategory", MaxBodyBytes = 65536)]
        public async Task<IActionResult> AddFourthCategory(
            [FromBody] InventoryCategoryFourthRequest request,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description))
            {
                return BadRequest(new { success = false, message = "Category code and description are required." });
            }

            var code = request.Code.Trim();
            var description = request.Description.Trim();

            if (code.Length > 4 || description.Length > 100)
                return BadRequest(new { success = false, message = "Category code must be 4 characters or fewer and description 100 characters or fewer." });


            const string duplicateSql = @"
                SELECT COUNT(*) FROM tblinventorycatsub4th
                WHERE code = @code;";

            // main_code is omitted so the database applies its default value ('001').
            const string insertSql = @"
                INSERT INTO tblinventorycatsub4th (code, description)
                VALUES (@code, @description);";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                await using (var duplicateCommand = new MySqlCommand(duplicateSql, connection, transaction))
                {
                    duplicateCommand.Parameters.AddWithValue("@code", code);
                    var count = Convert.ToInt32(await duplicateCommand.ExecuteScalarAsync(cancellationToken));

                    if (count > 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return Conflict(new { success = false, message = "That fourth-level category code already exists." });
                    }
                }

                int newId;
                await using (var insertCommand = new MySqlCommand(insertSql, connection, transaction))
                {
                    insertCommand.Parameters.AddWithValue("@code", code);
                    insertCommand.Parameters.AddWithValue("@description", description);
                    await insertCommand.ExecuteNonQueryAsync(cancellationToken);
                    newId = Convert.ToInt32(insertCommand.LastInsertedId);
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Fourth-level category added successfully.",
                    data = new { Id = newId, Code = code, Description = description, MainCode = "001" }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to add fourth-level inventory category {Code}.", code);
                return StatusCode(500, new { success = false, message = "Unable to add fourth-level inventory category." });
            }
        }

        [HttpDelete("fourth/delete/{id:int}")]
        [CompanyOperation("DELETE", "ERPItemCategory")]
        public async Task<IActionResult> DeleteFourthCategory(int id, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid category ID." });


            const string sql = "DELETE FROM tblinventorycatsub4th WHERE ID = @id;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@id", id);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Fourth-level category not found." });

                return Ok(new { success = true, message = "Fourth-level category deleted successfully." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete fourth-level inventory category {Id}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete fourth-level inventory category." });
            }
        }

    }

    public sealed class InventoryCategorySubDto
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Main { get; set; }
        public string? Description { get; set; }
    }

    public sealed class InventoryCategorySubRequest
    {
        public string? Code { get; set; }
        public string? Description { get; set; }
    }

    public sealed class InventoryCategorySubLastDto
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Sub { get; set; }
        public string? Main { get; set; }
        public string? Description { get; set; }
    }

    public sealed class InventoryCategorySubLastRequest
    {
        public string? Code { get; set; }
        public string? Sub { get; set; }
        public string? Main { get; set; }
        public string? Description { get; set; }
    }

    public sealed class InventoryCategoryFourthDto
    {
        public int Id { get; set; }
        public string? Code { get; set; }
        public string? Description { get; set; }
        public string? MainCode { get; set; }
    }

    public sealed class InventoryCategoryFourthRequest
    {
        public string? Code { get; set; }
        public string? Description { get; set; }
    }

}