using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/service-booking-availability")]
    [Authorize]
    public class ServiceBookingAvailabilityController : ControllerBase
    {
        private readonly ILogger<ServiceBookingAvailabilityController> _logger;

        public ServiceBookingAvailabilityController(
            ILogger<ServiceBookingAvailabilityController> logger)
        {
            _logger = logger;
        }

        // GET:
        // api/service-booking-availability/technicians
        //   ?store=001&appointmentDate=2026-11-20&startTime=09:00:00&durationMinutes=60
        //
        // Optional excludeBookingId is used when editing an existing booking.
        [HttpGet("technicians")]
        [CompanyOperation("GET", "service-booking-management", "store", "appointmentDate", "startTime", "durationMinutes", "excludeBookingId", StoreQuery = "store")]
        public async Task<IActionResult> GetAvailableTechnicians(
            [FromQuery] string store,
            [FromQuery] DateTime appointmentDate,
            [FromQuery] TimeSpan startTime,
            [FromQuery] int durationMinutes = 60,
            [FromQuery] long? excludeBookingId = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid three-character store code is required."
                });
            }

            if (appointmentDate == default)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Appointment date is required."
                });
            }

            if (startTime < TimeSpan.Zero || startTime >= TimeSpan.FromDays(1))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Start time must be between 00:00 and 23:59."
                });
            }

            if (durationMinutes <= 0 || durationMinutes > 1440)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Duration must be between 1 and 1440 minutes."
                });
            }

            if (excludeBookingId.HasValue && excludeBookingId.Value <= 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Exclude booking ID must be greater than zero."
                });
            }

            var appointmentStart = appointmentDate.Date + startTime;
            var appointmentEnd = appointmentStart.AddMinutes(durationMinutes);

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator ||
                !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Service booking access denied." });

            try
            {
                var technicians = new List<AvailableTechnicianDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        e.ID,
                        e.employee_number,
                        e.first_name,
                        e.middle_name,
                        e.surname,
                        e.preferred_name
                    FROM tblbo_hr_employees e
                    WHERE e.is_active = 1
                      AND NOT EXISTS
                      (
                          SELECT 1
                          FROM tblservicebooking b
                          WHERE b.TechnicianID = e.ID
                            AND b.IsDeleted = 0
                            AND b.BookingStatus NOT IN ('CANCELLED', 'REJECTED')
                            AND (@ExcludeBookingID IS NULL OR b.ID <> @ExcludeBookingID OR b.Store <> @Store OR b.Store IS NULL)
                            AND TIMESTAMP(b.AppointmentDate, b.StartTime) < @AppointmentEnd
                            AND TIMESTAMP(b.AppointmentDate, b.StartTime)
                                + INTERVAL b.DurationMinutes MINUTE > @AppointmentStart
                      )
                    ORDER BY e.surname, e.first_name, e.employee_number;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Store", store.Trim());
                command.Parameters.AddWithValue("@AppointmentStart", appointmentStart);
                command.Parameters.AddWithValue("@AppointmentEnd", appointmentEnd);
                command.Parameters.AddWithValue(
                    "@ExcludeBookingID",
                    excludeBookingId.HasValue ? excludeBookingId.Value : DBNull.Value);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    var firstName = GetNullableString(reader, "first_name") ?? string.Empty;
                    var surname = GetNullableString(reader, "surname") ?? string.Empty;
                    var preferredName = GetNullableString(reader, "preferred_name");

                    technicians.Add(new AvailableTechnicianDto
                    {
                        ID = reader.GetInt64("ID"),
                        EmployeeNumber = reader.GetString("employee_number"),
                        FirstName = firstName,
                        MiddleName = GetNullableString(reader, "middle_name"),
                        Surname = surname,
                        PreferredName = preferredName,
                        DisplayName = $"{(string.IsNullOrWhiteSpace(preferredName) ? firstName : preferredName)} {surname}".Trim(),
                        MobileNumber = string.Empty,
                        Email = string.Empty,
                        IsAvailable = true
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = technicians,
                    count = technicians.Count,
                    appointment = new
                    {
                        store = store.Trim(),
                        appointmentDate = appointmentDate.Date,
                        startTime,
                        durationMinutes,
                        endTime = appointmentEnd.TimeOfDay
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error checking available technicians for store {Store} on {AppointmentDate}.",
                    store, appointmentDate);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to check technician availability."
                });
            }
        }

        // GET:
        // api/service-booking-availability/check?store=001&technicianId=12
        //   &appointmentDate=2026-11-20&startTime=09:00:00&durationMinutes=60
        [HttpGet("check")]
        [CompanyOperation("GET", "service-booking-management", "store", "technicianId", "appointmentDate", "startTime", "durationMinutes", "excludeBookingId", StoreQuery = "store")]
        public async Task<IActionResult> CheckTechnicianAvailability(
            [FromQuery] string store,
            [FromQuery] long technicianId,
            [FromQuery] DateTime appointmentDate,
            [FromQuery] TimeSpan startTime,
            [FromQuery] int durationMinutes = 60,
            [FromQuery] long? excludeBookingId = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
                return BadRequest(new { success = false, message = "A valid three-character store code is required." });

            if (technicianId <= 0)
                return BadRequest(new { success = false, message = "A valid technician ID is required." });

            if (appointmentDate == default)
                return BadRequest(new { success = false, message = "Appointment date is required." });

            if (startTime < TimeSpan.Zero || startTime >= TimeSpan.FromDays(1))
                return BadRequest(new { success = false, message = "A valid start time is required." });

            if (durationMinutes <= 0 || durationMinutes > 1440)
                return BadRequest(new { success = false, message = "Duration must be between 1 and 1440 minutes." });

            if (excludeBookingId.HasValue && excludeBookingId.Value <= 0)
                return BadRequest(new { success = false, message = "Exclude booking ID must be greater than zero." });

            var appointmentStart = appointmentDate.Date + startTime;
            var appointmentEnd = appointmentStart.AddMinutes(durationMinutes);

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator ||
                !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Service booking access denied." });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string sql = @"
                    SELECT
                        e.ID,
                        e.employee_number,
                        e.first_name,
                        e.surname,
                        e.preferred_name,
                        e.is_active,
                        EXISTS
                        (
                            SELECT 1
                            FROM tblservicebooking b
                            WHERE b.TechnicianID = e.ID
                              AND b.IsDeleted = 0
                              AND b.BookingStatus NOT IN ('CANCELLED', 'REJECTED')
                              AND (@ExcludeBookingID IS NULL OR b.ID <> @ExcludeBookingID OR b.Store <> @Store OR b.Store IS NULL)
                              AND TIMESTAMP(b.AppointmentDate, b.StartTime) < @AppointmentEnd
                              AND TIMESTAMP(b.AppointmentDate, b.StartTime)
                                  + INTERVAL b.DurationMinutes MINUTE > @AppointmentStart
                        ) AS HasConflict
                    FROM tblbo_hr_employees e
                    WHERE e.ID = @TechnicianID
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Store", store.Trim());
                command.Parameters.AddWithValue("@TechnicianID", technicianId);
                command.Parameters.AddWithValue("@AppointmentStart", appointmentStart);
                command.Parameters.AddWithValue("@AppointmentEnd", appointmentEnd);
                command.Parameters.AddWithValue(
                    "@ExcludeBookingID",
                    excludeBookingId.HasValue ? excludeBookingId.Value : DBNull.Value);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "Technician was not found." });

                var isActive = reader.GetBoolean("is_active");
                var hasConflict = reader.GetBoolean("HasConflict");
                var isAvailable = isActive && !hasConflict;

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        technicianId = reader.GetInt64("ID"),
                        employeeNumber = reader.GetString("employee_number"),
                        displayName = $"{(string.IsNullOrWhiteSpace(GetNullableString(reader, "preferred_name")) ? reader.GetString("first_name") : GetNullableString(reader, "preferred_name"))} {reader.GetString("surname")}".Trim(),
                        isActive,
                        isAvailable,
                        message = !isActive
                            ? "Technician is inactive."
                            : hasConflict
                                ? "Technician already has a booking during this time."
                                : "Technician is available."
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error checking availability for technician {TechnicianId}.",
                    technicianId);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to check technician availability."
                });
            }
        }


        private static string? GetNullableString(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }
    }

    public class AvailableTechnicianDto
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
        public bool IsAvailable { get; set; }
    }
}
