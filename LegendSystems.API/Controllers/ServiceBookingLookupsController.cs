using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/service-booking-lookups")]
    [Authorize]
    public class ServiceBookingLookupsController : ControllerBase
    {
        private readonly ILogger<ServiceBookingLookupsController> _logger;

        public ServiceBookingLookupsController(
            ILogger<ServiceBookingLookupsController> logger)
        {
            _logger = logger;
        }

        // GET: api/service-booking-lookups/customers?store=001&search=abc
        [HttpGet("customers")]
        [CompanyOperation("GET", "service-booking-management", "store", "search", "limit", StoreQuery = "store")]
        public async Task<IActionResult> GetCustomers(
            [FromQuery] string store,
            [FromQuery] string? search,
            [FromQuery] int limit = 100,
            CancellationToken cancellationToken = default)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "A valid administrator company session is required." });

            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid three-character store code is required."
                });
            }

            if (!CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Store access denied." });

            limit = Math.Clamp(limit, 1, 500);

            try
            {
                var customers = new List<ServiceBookingCustomerLookupDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT
                        ID,
                        Code,
                        Description,
                        CustomerName,
                        Cellphone,
                        Tel,
                        Email,
                        Store
                    FROM tblcustomers
                    WHERE Store = @Store
                      AND COALESCE(Blocked, 0) = 0
                      AND Code IS NOT NULL
                      AND TRIM(Code) <> ''
                      AND (
                            @Search IS NULL OR @Search = ''
                            OR Code LIKE CONCAT('%', @Search, '%')
                            OR Description LIKE CONCAT('%', @Search, '%')
                            OR CustomerName LIKE CONCAT('%', @Search, '%')
                            OR Cellphone LIKE CONCAT('%', @Search, '%')
                            OR Tel LIKE CONCAT('%', @Search, '%')
                          )
                    ORDER BY Description, Code
                    LIMIT @Limit;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Store", store.Trim());
                command.Parameters.AddWithValue(
                    "@Search",
                    string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
                command.Parameters.AddWithValue("@Limit", limit);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    customers.Add(new ServiceBookingCustomerLookupDto
                    {
                        ID = reader.GetInt32("ID"),
                        Code = GetNullableString(reader, "Code") ?? string.Empty,
                        Description = GetNullableString(reader, "Description") ?? string.Empty,
                        CustomerName = GetNullableString(reader, "CustomerName") ?? string.Empty,
                        Cellphone = GetNullableString(reader, "Cellphone") ?? string.Empty,
                        Telephone = GetNullableString(reader, "Tel") ?? string.Empty,
                        Email = GetNullableString(reader, "Email") ?? string.Empty,
                        Store = GetNullableString(reader, "Store") ?? string.Empty
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = customers
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error loading service booking customers for store {Store}.", store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load customers."
                });
            }
        }

        // GET: api/service-booking-lookups/technicians?search=john
        // Employee table currently has no store column, so active employees are returned
        // across the company. Store-specific assignment can be added when an employee-store
        // relationship/table is available.
        [HttpGet("technicians")]
        [CompanyOperation("GET", "service-booking-management", "search", "limit")]
        public async Task<IActionResult> GetTechnicians(
            [FromQuery] string? search,
            [FromQuery] int limit = 100,
            CancellationToken cancellationToken = default)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "A valid administrator company session is required." });

            limit = Math.Clamp(limit, 1, 500);

            try
            {
                var technicians = new List<ServiceBookingTechnicianLookupDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT
                        ID,
                        employee_number,
                        first_name,
                        middle_name,
                        surname,
                        preferred_name
                    FROM tblbo_hr_employees
                    WHERE is_active = 1
                      AND (
                            @Search IS NULL OR @Search = ''
                            OR employee_number LIKE CONCAT('%', @Search, '%')
                            OR first_name LIKE CONCAT('%', @Search, '%')
                            OR middle_name LIKE CONCAT('%', @Search, '%')
                            OR surname LIKE CONCAT('%', @Search, '%')
                            OR preferred_name LIKE CONCAT('%', @Search, '%')
                          )
                    ORDER BY surname, first_name, employee_number
                    LIMIT @Limit;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue(
                    "@Search",
                    string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
                command.Parameters.AddWithValue("@Limit", limit);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    var firstName = GetNullableString(reader, "first_name") ?? string.Empty;
                    var middleName = GetNullableString(reader, "middle_name");
                    var surname = GetNullableString(reader, "surname") ?? string.Empty;
                    var preferredName = GetNullableString(reader, "preferred_name");

                    var displayFirstName = string.IsNullOrWhiteSpace(preferredName)
                        ? firstName
                        : preferredName;

                    technicians.Add(new ServiceBookingTechnicianLookupDto
                    {
                        ID = reader.GetInt64("ID"),
                        EmployeeNumber = reader.GetString("employee_number"),
                        FirstName = firstName,
                        MiddleName = middleName,
                        Surname = surname,
                        PreferredName = preferredName,
                        DisplayName = $"{displayFirstName} {surname}".Trim(),
                        MobileNumber = string.Empty,
                        Email = string.Empty
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = technicians
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading service booking technicians.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load technicians."
                });
            }
        }

        private static string? GetNullableString(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }
    }

    public class ServiceBookingCustomerLookupDto
    {
        public int ID { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string Cellphone { get; set; } = string.Empty;
        public string Telephone { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
    }

    public class ServiceBookingTechnicianLookupDto
    {
        public long ID { get; set; }
        public string EmployeeNumber { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string? MiddleName { get; set; }
        public string Surname { get; set; } = string.Empty;
        public string? PreferredName { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string MobileNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
    }
}
