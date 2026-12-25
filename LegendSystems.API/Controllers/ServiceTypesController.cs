using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/service-types")]
    [Authorize]
    public class ServiceTypesController : ControllerBase
    {
        private readonly ILogger<ServiceTypesController> _logger;

        public ServiceTypesController(
            ILogger<ServiceTypesController> logger)
        {
            _logger = logger;
        }

        // GET: api/service-types
        // GET: api/service-types?includeInactive=true
        [HttpGet]
        [CompanyOperation("GET", "service-booking-management", "includeInactive")]
        public async Task<IActionResult> GetAll(
            [FromQuery] bool includeInactive = false,
            CancellationToken cancellationToken = default)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "An authorized central company session is required." });

            try
            {
                var serviceTypes = new List<ServiceTypeDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        ID,
                        ServiceCode,
                        ServiceName,
                        Description,
                        DefaultDurationMinutes,
                        DefaultEstimatedAmount,
                        IsActive,
                        DisplayOrder
                    FROM tblservicetype
                    WHERE (@IncludeInactive = 1 OR IsActive = 1)
                    ORDER BY DisplayOrder, ServiceName, ID;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@IncludeInactive", includeInactive ? 1 : 0);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    serviceTypes.Add(new ServiceTypeDto
                    {
                        ID = reader.GetInt32("ID"),
                        ServiceCode = reader.GetString("ServiceCode"),
                        ServiceName = reader.GetString("ServiceName"),
                        Description = reader.IsDBNull(reader.GetOrdinal("Description"))
                            ? string.Empty
                            : reader.GetString("Description"),
                        DefaultDurationMinutes = reader.GetInt32("DefaultDurationMinutes"),
                        DefaultEstimatedAmount = reader.GetDecimal("DefaultEstimatedAmount"),
                        IsActive = reader.GetBoolean("IsActive"),
                        DisplayOrder = reader.GetInt32("DisplayOrder")
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = serviceTypes
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading service types.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load service types."
                });
            }
        }

        // GET: api/service-types/5
        [HttpGet("{id:int}")]
        [CompanyOperation("GET", "service-booking-management")]
        public async Task<IActionResult> GetById(
            int id,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "An authorized central company session is required." });

            if (id <= 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid service type ID is required."
                });
            }

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        ID,
                        ServiceCode,
                        ServiceName,
                        Description,
                        DefaultDurationMinutes,
                        DefaultEstimatedAmount,
                        IsActive,
                        DisplayOrder
                    FROM tblservicetype
                    WHERE ID = @ID
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@ID", id);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Service type was not found."
                    });
                }

                var serviceType = new ServiceTypeDto
                {
                    ID = reader.GetInt32("ID"),
                    ServiceCode = reader.GetString("ServiceCode"),
                    ServiceName = reader.GetString("ServiceName"),
                    Description = reader.IsDBNull(reader.GetOrdinal("Description"))
                        ? string.Empty
                        : reader.GetString("Description"),
                    DefaultDurationMinutes = reader.GetInt32("DefaultDurationMinutes"),
                    DefaultEstimatedAmount = reader.GetDecimal("DefaultEstimatedAmount"),
                    IsActive = reader.GetBoolean("IsActive"),
                    DisplayOrder = reader.GetInt32("DisplayOrder")
                };

                return Ok(new
                {
                    success = true,
                    data = serviceType
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading service type {ServiceTypeId}.", id);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load the service type."
                });
            }
        }

        // POST: api/service-types
        [HttpPost]
        [CompanyOperation("POST", "service-booking-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create(
            [FromBody] ServiceTypeSaveDto request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "An authorized central company session is required." });

            var validation = ValidateRequest(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    INSERT INTO tblservicetype
                    (
                        ServiceCode,
                        ServiceName,
                        Description,
                        DefaultDurationMinutes,
                        DefaultEstimatedAmount,
                        IsActive,
                        DisplayOrder
                    )
                    VALUES
                    (
                        @ServiceCode,
                        @ServiceName,
                        @Description,
                        @DefaultDurationMinutes,
                        @DefaultEstimatedAmount,
                        @IsActive,
                        @DisplayOrder
                    );
                    SELECT LAST_INSERT_ID();";

                await using var command = new MySqlCommand(sql, connection);
                AddRequestParameters(command, request);

                var result = await command.ExecuteScalarAsync(cancellationToken);
                var newId = Convert.ToInt32(result);

                return Ok(new
                {
                    success = true,
                    message = "Service type created successfully.",
                    id = newId
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new
                {
                    success = false,
                    message = "A service type with this service code already exists."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating service type.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to create the service type."
                });
            }
        }

        // PUT: api/service-types/5
        [HttpPut("{id:int}")]
        [CompanyOperation("PUT", "service-booking-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(
            int id,
            [FromBody] ServiceTypeSaveDto request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "An authorized central company session is required." });

            if (id <= 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid service type ID is required."
                });
            }

            var validation = ValidateRequest(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    UPDATE tblservicetype
                    SET
                        ServiceCode = @ServiceCode,
                        ServiceName = @ServiceName,
                        Description = @Description,
                        DefaultDurationMinutes = @DefaultDurationMinutes,
                        DefaultEstimatedAmount = @DefaultEstimatedAmount,
                        IsActive = @IsActive,
                        DisplayOrder = @DisplayOrder
                    WHERE ID = @ID;";

                await using var command = new MySqlCommand(sql, connection);
                AddRequestParameters(command, request);
                command.Parameters.AddWithValue("@ID", id);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                {
                    // A no-change update can also report zero affected rows.
                    await using var checkCommand = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblservicetype WHERE ID = @ID;",
                        connection);
                    checkCommand.Parameters.AddWithValue("@ID", id);

                    var exists = Convert.ToInt32(
                        await checkCommand.ExecuteScalarAsync(cancellationToken)) > 0;

                    if (!exists)
                    {
                        return NotFound(new
                        {
                            success = false,
                            message = "Service type was not found."
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Service type updated successfully."
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new
                {
                    success = false,
                    message = "A service type with this service code already exists."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating service type {ServiceTypeId}.", id);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to update the service type."
                });
            }
        }

        // DELETE: api/service-types/5
        // Soft delete: keeps historical bookings and references intact.
        [HttpDelete("{id:int}")]
        [CompanyOperation("DELETE", "service-booking-management")]
        public async Task<IActionResult> Deactivate(
            int id,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "An authorized central company session is required." });

            if (id <= 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid service type ID is required."
                });
            }

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    UPDATE tblservicetype
                    SET IsActive = 0
                    WHERE ID = @ID;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@ID", id);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                {
                    await using var checkCommand = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblservicetype WHERE ID = @ID;",
                        connection);
                    checkCommand.Parameters.AddWithValue("@ID", id);

                    var exists = Convert.ToInt32(
                        await checkCommand.ExecuteScalarAsync(cancellationToken)) > 0;

                    if (!exists)
                    {
                        return NotFound(new
                        {
                            success = false,
                            message = "Service type was not found."
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Service type deactivated successfully."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deactivating service type {ServiceTypeId}.", id);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to deactivate the service type."
                });
            }
        }

        private static string? ValidateRequest(ServiceTypeSaveDto request)
        {
            if (request == null)
                return "A service type request is required.";

            if (string.IsNullOrWhiteSpace(request.ServiceCode))
                return "Service code is required.";

            if (request.ServiceCode.Trim().Length > 30)
                return "Service code cannot exceed 30 characters.";

            if (string.IsNullOrWhiteSpace(request.ServiceName))
                return "Service name is required.";

            if (request.ServiceName.Trim().Length > 100)
                return "Service name cannot exceed 100 characters.";

            if (request.Description?.Length > 500)
                return "Description cannot exceed 500 characters.";

            if (request.DefaultDurationMinutes <= 0 || request.DefaultDurationMinutes > 1440)
                return "Default duration must be between 1 and 1440 minutes.";

            if (request.DefaultEstimatedAmount < 0)
                return "Default estimated amount cannot be negative.";

            return null;
        }

        private static void AddRequestParameters(
            MySqlCommand command,
            ServiceTypeSaveDto request)
        {
            command.Parameters.AddWithValue(
                "@ServiceCode", request.ServiceCode.Trim().ToUpperInvariant());

            command.Parameters.AddWithValue(
                "@ServiceName", request.ServiceName.Trim());

            command.Parameters.AddWithValue(
                "@Description",
                string.IsNullOrWhiteSpace(request.Description)
                    ? DBNull.Value
                    : request.Description.Trim());

            command.Parameters.AddWithValue(
                "@DefaultDurationMinutes", request.DefaultDurationMinutes);

            command.Parameters.AddWithValue(
                "@DefaultEstimatedAmount", request.DefaultEstimatedAmount);

            command.Parameters.AddWithValue("@IsActive", request.IsActive ? 1 : 0);
            command.Parameters.AddWithValue("@DisplayOrder", request.DisplayOrder);
        }
    }

    public class ServiceTypeDto
    {
        public int ID { get; set; }
        public string ServiceCode { get; set; } = string.Empty;
        public string ServiceName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int DefaultDurationMinutes { get; set; }
        public decimal DefaultEstimatedAmount { get; set; }
        public bool IsActive { get; set; }
        public int DisplayOrder { get; set; }
    }

    public class ServiceTypeSaveDto
    {
        public string ServiceCode { get; set; } = string.Empty;
        public string ServiceName { get; set; } = string.Empty;
        public string? Description { get; set; }
        public int DefaultDurationMinutes { get; set; } = 60;
        public decimal DefaultEstimatedAmount { get; set; }
        public bool IsActive { get; set; } = true;
        public int DisplayOrder { get; set; }
    }
}
