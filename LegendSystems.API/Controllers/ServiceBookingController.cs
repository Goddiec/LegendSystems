using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/service-bookings")]
    [Authorize]
    public class ServiceBookingController : ControllerBase
    {
        private readonly ILogger<ServiceBookingController> _logger;

        public ServiceBookingController(
            ILogger<ServiceBookingController> logger)
        {
            _logger = logger;
        }

        // GET: api/service-bookings?store=001&fromDate=2026-11-01&toDate=2026-11-30
        [HttpGet]
        [CompanyOperation("GET", "service-booking-management", "store", "fromDate", "toDate", "status", "search", StoreQuery = "store")]
        public async Task<IActionResult> GetAll(
            [FromQuery] string store,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] string? status,
            [FromQuery] string? search,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
                return BadRequest(new { success = false, message = "A valid store code is required." });

            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return BadRequest(new { success = false, message = "From date cannot be later than to date." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);
            if (!CompanyAssignedStores.Allows(scope, store.Trim())) return StatusCode(403);

            try
            {

                var bookings = new List<ServiceBookingDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT
                        b.ID, b.BookingNo, b.Store, b.CustomerID, b.CustomerCode,
                        b.CustomerName, b.ContactName, b.ContactPhone, b.ContactEmail,
                        b.ServiceTypeID, b.ServiceTitle, b.ServiceLocation, b.SiteAddress,
                        b.AssetType, b.AssetDescription, b.AssetReference,
                        b.TechnicianID, b.TechnicianCode, b.TechnicianName,
                        b.BookingStatus, b.Priority, b.AppointmentDate, b.StartTime,
                        b.DurationMinutes, b.EstimatedAmount, b.ActualAmount,
                        b.CurrencyCode, b.JobDescription, b.CustomerInstructions,
                        b.InternalNotes, b.CancellationReason, b.ConfirmedAt,
                        b.StartedAt, b.CompletedAt, b.CancelledAt,
                        b.CreatedBy, b.CreatedAt, b.UpdatedBy, b.UpdatedAt
                    FROM tblservicebooking b
                    WHERE b.Store = @Store
                      AND b.IsDeleted = 0
                      AND (@FromDate IS NULL OR b.AppointmentDate >= @FromDate)
                      AND (@ToDate IS NULL OR b.AppointmentDate <= @ToDate)
                      AND (@Status IS NULL OR @Status = '' OR b.BookingStatus = @Status)
                      AND (
                            @Search IS NULL OR @Search = ''
                            OR b.BookingNo LIKE CONCAT('%', @Search, '%')
                            OR b.CustomerCode LIKE CONCAT('%', @Search, '%')
                            OR b.CustomerName LIKE CONCAT('%', @Search, '%')
                            OR b.AssetReference LIKE CONCAT('%', @Search, '%')
                            OR b.TechnicianName LIKE CONCAT('%', @Search, '%')
                          )
                    ORDER BY b.AppointmentDate, b.StartTime, b.ID;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Store", store.Trim());
                command.Parameters.Add("@FromDate", MySqlDbType.Date).Value =
                    fromDate.HasValue ? fromDate.Value.Date : DBNull.Value;
                command.Parameters.Add("@ToDate", MySqlDbType.Date).Value =
                    toDate.HasValue ? toDate.Value.Date : DBNull.Value;
                command.Parameters.AddWithValue("@Status",
                    string.IsNullOrWhiteSpace(status) ? DBNull.Value : status.Trim().ToUpperInvariant());
                command.Parameters.AddWithValue("@Search",
                    string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    bookings.Add(ReadBooking(reader));

                return Ok(new { success = true, data = bookings });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading service bookings for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to load service bookings." });
            }
        }

        // GET: api/service-bookings/123
        [HttpGet("{id:long}")]
        [CompanyOperation("GET", "service-booking-management")]
        public async Task<IActionResult> GetById(long id, CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid booking ID is required." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string sql = @"
                    SELECT
                        ID, BookingNo, Store, CustomerID, CustomerCode, CustomerName,
                        ContactName, ContactPhone, ContactEmail, ServiceTypeID, ServiceTitle,
                        ServiceLocation, SiteAddress, AssetType, AssetDescription, AssetReference,
                        TechnicianID, TechnicianCode, TechnicianName, BookingStatus, Priority,
                        AppointmentDate, StartTime, DurationMinutes, EstimatedAmount, ActualAmount,
                        CurrencyCode, JobDescription, CustomerInstructions, InternalNotes,
                        CancellationReason, ConfirmedAt, StartedAt, CompletedAt, CancelledAt,
                        CreatedBy, CreatedAt, UpdatedBy, UpdatedAt
                    FROM tblservicebooking
                    WHERE ID = @ID AND IsDeleted = 0 AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned)
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@ID", id);
                CompanyAssignedStores.Bind(command, scope);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "Booking was not found." });

                return Ok(new { success = true, data = ReadBooking(reader) });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading service booking {BookingId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to load the booking." });
            }
        }

        // POST: api/service-bookings
        [HttpPost]
        [CompanyOperation("POST", "service-booking-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create(
            [FromBody] ServiceBookingSaveDto request,
            CancellationToken cancellationToken)
        {
            var validation = ValidateRequest(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);
            if (!CompanyAssignedStores.Allows(scope, request.Store.Trim())) return StatusCode(403);

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                await ValidateMasterRecordsAsync(connection, transaction, request, cancellationToken);

                if (request.TechnicianID.HasValue)
                {
                    var conflict = await HasTechnicianConflictAsync(
                        connection, transaction, request, null, cancellationToken);

                    if (conflict)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return Conflict(new
                        {
                            success = false,
                            message = "The selected technician already has a booking during this time."
                        });
                    }
                }

                var bookingNo = await GenerateBookingNumberAsync(
                    connection, transaction, request.Store.Trim(), request.AppointmentDate.Year, cancellationToken);

                const string sql = @"
                    INSERT INTO tblservicebooking
                    (
                        BookingNo, Store, CustomerID, CustomerCode, CustomerName,
                        ContactName, ContactPhone, ContactEmail, ServiceTypeID, ServiceTitle,
                        ServiceLocation, SiteAddress, AssetType, AssetDescription, AssetReference,
                        TechnicianID, TechnicianCode, TechnicianName, BookingStatus, Priority,
                        AppointmentDate, StartTime, DurationMinutes, EstimatedAmount, ActualAmount,
                        CurrencyCode, JobDescription, CustomerInstructions, InternalNotes,
                        CreatedBy, CreatedAt
                    )
                    SELECT
                        @BookingNo, @Store, c.ID, c.Code, c.Description,
                        @ContactName,
                        COALESCE(NULLIF(@ContactPhone, ''), c.Cellphone),
                        COALESCE(NULLIF(@ContactEmail, ''), c.Email),
                        st.ID, COALESCE(st.ServiceName, @ServiceTitle),
                        @ServiceLocation, @SiteAddress, @AssetType, @AssetDescription, @AssetReference,
                        e.ID, e.employee_number,
                        CONCAT(e.first_name, ' ', e.surname),
                        'PENDING', @Priority,
                        @AppointmentDate, @StartTime, @DurationMinutes, @EstimatedAmount, 0.00,
                        @CurrencyCode, @JobDescription, @CustomerInstructions, @InternalNotes,
                        @CreatedBy, CURRENT_TIMESTAMP
                    FROM tblcustomers c
                    LEFT JOIN tblservicetype st ON st.ID = @ServiceTypeID AND st.IsActive = 1
                    LEFT JOIN tblbo_hr_employees e ON e.ID = @TechnicianID AND e.is_active = 1
                    WHERE c.ID = @CustomerID
                      AND c.Store = @Store
                      AND COALESCE(c.Blocked, 0) = 0
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection, (MySqlTransaction)transaction);
                AddBookingParameters(command, request);
                command.Parameters.AddWithValue("@BookingNo", bookingNo);
                command.Parameters.AddWithValue("@CreatedBy", (object?)scope.Username ?? DBNull.Value);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new
                    {
                        success = false,
                        message = "Booking could not be created. Check that the customer belongs to this store and that the selected service type and technician are active."
                    });
                }

                var bookingId = command.LastInsertedId;
                await InsertHistoryAsync(
                    connection, transaction, bookingId, "CREATED", null, "PENDING",
                    "Service booking created.", scope.Username, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Service booking created successfully.",
                    id = bookingId,
                    bookingNo
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                _logger.LogWarning(ex, "Duplicate service booking number generated.");
                return Conflict(new { success = false, message = "A duplicate booking number was detected. Please try again." });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating service booking.");
                return StatusCode(500, new { success = false, message = "Unable to create the service booking." });
            }
        }

        // PUT: api/service-bookings/123
        [HttpPut("{id:long}")]
        [CompanyOperation("PUT", "service-booking-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(
            long id,
            [FromBody] ServiceBookingSaveDto request,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid booking ID is required." });

            var validation = ValidateRequest(request);
            if (validation != null)
                return BadRequest(new { success = false, message = validation });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);
            if (!CompanyAssignedStores.Allows(scope, request.Store.Trim())) return StatusCode(403);

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                string? oldStatus;
                string? oldStore;
                await using (var lockCommand = new MySqlCommand(
                    @"SELECT BookingStatus, Store FROM tblservicebooking
                      WHERE ID = @ID AND IsDeleted = 0 AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned) FOR UPDATE;",
                    connection, (MySqlTransaction)transaction))
                {
                    lockCommand.Parameters.AddWithValue("@ID", id);
                    CompanyAssignedStores.Bind(lockCommand, scope);
                    await using var reader = await lockCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                    {
                        await reader.DisposeAsync();
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = "Booking was not found." });
                    }
                    oldStatus = reader.GetString("BookingStatus");
                    oldStore = reader.GetString("Store");
                }

                if (!string.Equals(oldStore, request.Store.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A booking cannot be moved to another store. Create a new booking for the other store.");

                if (oldStatus == "COMPLETED" || oldStatus == "CANCELLED" || oldStatus == "REJECTED")
                    throw new InvalidOperationException("Completed, cancelled or rejected bookings cannot be edited.");

                await ValidateMasterRecordsAsync(connection, transaction, request, cancellationToken);

                if (request.TechnicianID.HasValue &&
                    await HasTechnicianConflictAsync(connection, transaction, request, id, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new
                    {
                        success = false,
                        message = "The selected technician already has a booking during this time."
                    });
                }

                const string sql = @"
                    UPDATE tblservicebooking b
                    INNER JOIN tblcustomers c
                        ON c.ID = @CustomerID
                       AND c.Store = b.Store
                       AND COALESCE(c.Blocked, 0) = 0
                    LEFT JOIN tblservicetype st
                        ON st.ID = @ServiceTypeID AND st.IsActive = 1
                    LEFT JOIN tblbo_hr_employees e
                        ON e.ID = @TechnicianID AND e.is_active = 1
                    SET
                        b.CustomerID = c.ID,
                        b.CustomerCode = c.Code,
                        b.CustomerName = c.Description,
                        b.ContactName = @ContactName,
                        b.ContactPhone = COALESCE(NULLIF(@ContactPhone, ''), c.Cellphone),
                        b.ContactEmail = COALESCE(NULLIF(@ContactEmail, ''), c.Email),
                        b.ServiceTypeID = st.ID,
                        b.ServiceTitle = COALESCE(st.ServiceName, @ServiceTitle),
                        b.ServiceLocation = @ServiceLocation,
                        b.SiteAddress = @SiteAddress,
                        b.AssetType = @AssetType,
                        b.AssetDescription = @AssetDescription,
                        b.AssetReference = @AssetReference,
                        b.TechnicianID = e.ID,
                        b.TechnicianCode = e.employee_number,
                        b.TechnicianName = CONCAT(e.first_name, ' ', e.surname),
                        b.Priority = @Priority,
                        b.AppointmentDate = @AppointmentDate,
                        b.StartTime = @StartTime,
                        b.DurationMinutes = @DurationMinutes,
                        b.EstimatedAmount = @EstimatedAmount,
                        b.CurrencyCode = @CurrencyCode,
                        b.JobDescription = @JobDescription,
                        b.CustomerInstructions = @CustomerInstructions,
                        b.InternalNotes = @InternalNotes,
                        b.UpdatedBy = @UpdatedBy,
                        b.UpdatedAt = CURRENT_TIMESTAMP
                    WHERE b.ID = @ID
                      AND b.Store = @Store
                      AND b.Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned)
                      AND b.IsDeleted = 0;";

                await using var command = new MySqlCommand(sql, connection, (MySqlTransaction)transaction);
                AddBookingParameters(command, request);
                command.Parameters.AddWithValue("@ID", id);
                CompanyAssignedStores.Bind(command, scope);
                command.Parameters.AddWithValue("@UpdatedBy", (object?)scope.Username ?? DBNull.Value);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new
                    {
                        success = false,
                        message = "Booking could not be updated. Check the customer, service type and technician selections."
                    });
                }

                await InsertHistoryAsync(
                    connection, transaction, id, "UPDATED", oldStatus, oldStatus,
                    "Service booking details updated.", scope.Username, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "Service booking updated successfully." });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating service booking {BookingId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update the service booking." });
            }
        }

        // PATCH: api/service-bookings/123/status
        [HttpPatch("{id:long}/status")]
        [CompanyOperation("PATCH", "service-booking-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateStatus(
            long id,
            [FromBody] ServiceBookingStatusDto request,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid booking ID is required." });

            var newStatus = request?.BookingStatus?.Trim().ToUpperInvariant();
            var allowed = new[] { "CONFIRMED", "IN_PROGRESS", "COMPLETED", "REJECTED", "CANCELLED" };

            if (string.IsNullOrWhiteSpace(newStatus) || !allowed.Contains(newStatus))
                return BadRequest(new { success = false, message = "Invalid booking status." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                string oldStatus;
                await using (var readCommand = new MySqlCommand(
                    @"SELECT BookingStatus FROM tblservicebooking
                      WHERE ID = @ID AND IsDeleted = 0 AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned) FOR UPDATE;",
                    connection, (MySqlTransaction)transaction))
                {
                    readCommand.Parameters.AddWithValue("@ID", id);
                    CompanyAssignedStores.Bind(readCommand, scope);
                    var value = await readCommand.ExecuteScalarAsync(cancellationToken);
                    if (value == null || value == DBNull.Value)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = "Booking was not found." });
                    }
                    oldStatus = Convert.ToString(value)!;
                }

                if (!IsValidTransition(oldStatus, newStatus))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new
                    {
                        success = false,
                        message = $"Status cannot be changed from {oldStatus} to {newStatus}."
                    });
                }

                const string updateSql = @"
                    UPDATE tblservicebooking
                    SET
                        BookingStatus = @NewStatus,
                        ConfirmedAt = CASE WHEN @NewStatus = 'CONFIRMED' THEN COALESCE(ConfirmedAt, CURRENT_TIMESTAMP) ELSE ConfirmedAt END,
                        StartedAt = CASE WHEN @NewStatus = 'IN_PROGRESS' THEN COALESCE(StartedAt, CURRENT_TIMESTAMP) ELSE StartedAt END,
                        CompletedAt = CASE WHEN @NewStatus = 'COMPLETED' THEN CURRENT_TIMESTAMP ELSE CompletedAt END,
                        CancelledAt = CASE WHEN @NewStatus = 'CANCELLED' THEN CURRENT_TIMESTAMP ELSE CancelledAt END,
                        CancellationReason = CASE WHEN @NewStatus = 'CANCELLED' THEN @Reason ELSE CancellationReason END,
                        UpdatedBy = @PerformedBy,
                        UpdatedAt = CURRENT_TIMESTAMP
                    WHERE ID = @ID AND IsDeleted = 0 AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned);";

                await using (var updateCommand = new MySqlCommand(updateSql, connection, (MySqlTransaction)transaction))
                {
                    updateCommand.Parameters.AddWithValue("@NewStatus", newStatus);
                    updateCommand.Parameters.AddWithValue("@Reason", (object?)request.Reason ?? DBNull.Value);
                    updateCommand.Parameters.AddWithValue("@PerformedBy", (object?)scope.Username ?? DBNull.Value);
                    updateCommand.Parameters.AddWithValue("@ID", id);
                    CompanyAssignedStores.Bind(updateCommand, scope);
                    await updateCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                await InsertHistoryAsync(
                    connection, transaction, id, "STATUS_CHANGED", oldStatus, newStatus,
                    request.Reason, scope.Username, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "Booking status updated successfully." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error changing status for service booking {BookingId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update booking status." });
            }
        }

        // DELETE: api/service-bookings/123
        // Soft delete; booking history and related records are retained.
        [HttpDelete("{id:long}")]
        [CompanyOperation("DELETE", "service-booking-management", "performedBy")]
        public async Task<IActionResult> Delete(
            long id,
            [FromQuery] string? performedBy,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid booking ID is required." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator)
                return StatusCode(403);

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                string oldStatus;
                await using (var readCommand = new MySqlCommand(
                    @"SELECT BookingStatus FROM tblservicebooking
                      WHERE ID = @ID AND IsDeleted = 0 AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned) FOR UPDATE;",
                    connection, (MySqlTransaction)transaction))
                {
                    readCommand.Parameters.AddWithValue("@ID", id);
                    CompanyAssignedStores.Bind(readCommand, scope);
                    var value = await readCommand.ExecuteScalarAsync(cancellationToken);
                    if (value == null || value == DBNull.Value)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = "Booking was not found." });
                    }
                    oldStatus = Convert.ToString(value)!;
                }

                if (oldStatus == "IN_PROGRESS" || oldStatus == "COMPLETED")
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new { success = false, message = "In-progress or completed bookings cannot be deleted." });
                }

                await using (var updateCommand = new MySqlCommand(
                    @"UPDATE tblservicebooking
                      SET IsDeleted = 1, UpdatedBy = @PerformedBy, UpdatedAt = CURRENT_TIMESTAMP
                      WHERE ID = @ID AND Store IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned);",
                    connection, (MySqlTransaction)transaction))
                {
                    updateCommand.Parameters.AddWithValue("@ID", id);
                    CompanyAssignedStores.Bind(updateCommand, scope);
                    updateCommand.Parameters.AddWithValue("@PerformedBy", scope.Username);
                    await updateCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                await InsertHistoryAsync(
                    connection, transaction, id, "DELETED", oldStatus, oldStatus,
                    "Booking soft-deleted.", scope.Username, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "Booking deleted successfully." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting service booking {BookingId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete the booking." });
            }
        }


        private static async Task<string> GenerateBookingNumberAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string store,
            int year,
            CancellationToken cancellationToken)
        {
            const string sql = @"
                INSERT INTO tblservicebookingsequence (Store, BookingYear, LastNumber)
                VALUES (@Store, @Year, 1)
                ON DUPLICATE KEY UPDATE LastNumber = LAST_INSERT_ID(LastNumber + 1);";

            await using (var command = new MySqlCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@Store", store);
                command.Parameters.AddWithValue("@Year", year);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            long number;
            await using (var readCommand = new MySqlCommand(
                "SELECT LastNumber FROM tblservicebookingsequence WHERE Store = @Store AND BookingYear = @Year FOR UPDATE;",
                connection, transaction))
            {
                readCommand.Parameters.AddWithValue("@Store", store);
                readCommand.Parameters.AddWithValue("@Year", year);
                number = Convert.ToInt64(await readCommand.ExecuteScalarAsync(cancellationToken));
            }

            return $"SB-{store}-{year}-{number:000000}";
        }

        private static async Task ValidateMasterRecordsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            ServiceBookingSaveDto request,
            CancellationToken cancellationToken)
        {
            const string customerSql = @"
                SELECT COUNT(*) FROM tblcustomers
                WHERE ID = @CustomerID AND Store = @Store AND COALESCE(Blocked, 0) = 0;";

            await using (var command = new MySqlCommand(customerSql, connection, transaction))
            {
                command.Parameters.AddWithValue("@CustomerID", request.CustomerID);
                command.Parameters.AddWithValue("@Store", request.Store.Trim());
                var exists = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
                if (!exists)
                    throw new InvalidOperationException("The selected customer was not found in this store or is blocked.");
            }

            if (request.ServiceTypeID.HasValue)
            {
                await using var command = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblservicetype WHERE ID = @ID AND IsActive = 1;",
                    connection, transaction);
                command.Parameters.AddWithValue("@ID", request.ServiceTypeID.Value);
                if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) == 0)
                    throw new InvalidOperationException("The selected service type is not active or does not exist.");
            }

            if (request.TechnicianID.HasValue)
            {
                await using var command = new MySqlCommand(
                    "SELECT ID FROM tblbo_hr_employees WHERE ID = @ID AND is_active = 1 FOR UPDATE;",
                    connection, transaction);
                command.Parameters.AddWithValue("@ID", request.TechnicianID.Value);
                if (await command.ExecuteScalarAsync(cancellationToken) == null)
                    throw new InvalidOperationException("The selected technician is inactive or does not exist.");
            }
        }

        private static async Task<bool> HasTechnicianConflictAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            ServiceBookingSaveDto request,
            long? excludeBookingId,
            CancellationToken cancellationToken)
        {
            var start = request.AppointmentDate.Date + request.StartTime;
            var end = start.AddMinutes(request.DurationMinutes);

            const string sql = @"
                SELECT COUNT(*)
                FROM tblservicebooking b
                WHERE b.TechnicianID = @TechnicianID
                  AND b.IsDeleted = 0
                  AND b.BookingStatus NOT IN ('CANCELLED', 'REJECTED')
                  AND (@ExcludeID IS NULL OR b.ID <> @ExcludeID)
                  AND TIMESTAMP(b.AppointmentDate, b.StartTime) < @NewEnd
                  AND TIMESTAMP(b.AppointmentDate, b.StartTime) +
                      INTERVAL b.DurationMinutes MINUTE > @NewStart;";

            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@TechnicianID", request.TechnicianID!.Value);
            command.Parameters.AddWithValue("@ExcludeID", excludeBookingId.HasValue ? excludeBookingId.Value : DBNull.Value);
            command.Parameters.AddWithValue("@NewStart", start);
            command.Parameters.AddWithValue("@NewEnd", end);

            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        }

        private static async Task InsertHistoryAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            long bookingId,
            string activityType,
            string? previousValue,
            string? newValue,
            string? description,
            string? performedBy,
            CancellationToken cancellationToken)
        {
            const string sql = @"
                INSERT INTO tblservicebookinghistory
                    (BookingID, ActivityType, PreviousValue, NewValue, ActivityDescription, PerformedBy)
                VALUES
                    (@BookingID, @ActivityType, @PreviousValue, @NewValue, @Description, @PerformedBy);";

            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@BookingID", bookingId);
            command.Parameters.AddWithValue("@ActivityType", activityType);
            command.Parameters.AddWithValue("@PreviousValue", (object?)previousValue ?? DBNull.Value);
            command.Parameters.AddWithValue("@NewValue", (object?)newValue ?? DBNull.Value);
            command.Parameters.AddWithValue("@Description", (object?)description ?? DBNull.Value);
            command.Parameters.AddWithValue("@PerformedBy", (object?)performedBy ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static void AddBookingParameters(MySqlCommand command, ServiceBookingSaveDto request)
        {
            command.Parameters.AddWithValue("@Store", request.Store.Trim());
            command.Parameters.AddWithValue("@CustomerID", request.CustomerID);
            command.Parameters.AddWithValue("@ContactName", (object?)request.ContactName ?? DBNull.Value);
            command.Parameters.AddWithValue("@ContactPhone", (object?)request.ContactPhone ?? DBNull.Value);
            command.Parameters.AddWithValue("@ContactEmail", (object?)request.ContactEmail ?? DBNull.Value);
            command.Parameters.AddWithValue("@ServiceTypeID", request.ServiceTypeID.HasValue ? request.ServiceTypeID.Value : DBNull.Value);
            command.Parameters.AddWithValue("@ServiceTitle", request.ServiceTitle.Trim());
            command.Parameters.AddWithValue("@ServiceLocation", request.ServiceLocation.Trim().ToUpperInvariant());
            command.Parameters.AddWithValue("@SiteAddress", (object?)request.SiteAddress ?? DBNull.Value);
            command.Parameters.AddWithValue("@AssetType", (object?)request.AssetType ?? DBNull.Value);
            command.Parameters.AddWithValue("@AssetDescription", (object?)request.AssetDescription ?? DBNull.Value);
            command.Parameters.AddWithValue("@AssetReference", (object?)request.AssetReference ?? DBNull.Value);
            command.Parameters.AddWithValue("@TechnicianID", request.TechnicianID.HasValue ? request.TechnicianID.Value : DBNull.Value);
            command.Parameters.AddWithValue("@Priority", request.Priority.Trim().ToUpperInvariant());
            command.Parameters.AddWithValue("@AppointmentDate", request.AppointmentDate.Date);
            command.Parameters.AddWithValue("@StartTime", request.StartTime);
            command.Parameters.AddWithValue("@DurationMinutes", request.DurationMinutes);
            command.Parameters.AddWithValue("@EstimatedAmount", request.EstimatedAmount);
            command.Parameters.AddWithValue("@CurrencyCode", request.CurrencyCode.Trim().ToUpperInvariant());
            command.Parameters.AddWithValue("@JobDescription", (object?)request.JobDescription ?? DBNull.Value);
            command.Parameters.AddWithValue("@CustomerInstructions", (object?)request.CustomerInstructions ?? DBNull.Value);
            command.Parameters.AddWithValue("@InternalNotes", (object?)request.InternalNotes ?? DBNull.Value);
        }

        private static string? ValidateRequest(ServiceBookingSaveDto request)
        {
            if (request == null) return "A booking request is required.";
            if (string.IsNullOrWhiteSpace(request.Store) || request.Store.Trim().Length != 3)
                return "A valid three-character store code is required.";
            if (request.CustomerID <= 0) return "A valid customer is required.";
            if (string.IsNullOrWhiteSpace(request.ServiceTitle) || request.ServiceTitle.Trim().Length > 150)
                return "Service title is required and cannot exceed 150 characters.";
            if (string.IsNullOrWhiteSpace(request.ServiceLocation) || request.ServiceLocation.Trim().Length > 30)
                return "Service location is required and cannot exceed 30 characters.";
            if (request.StartTime < TimeSpan.Zero || request.StartTime >= TimeSpan.FromDays(1))
                return "A valid start time is required.";
            if (request.DurationMinutes <= 0 || request.DurationMinutes > 1440)
                return "Duration must be between 1 and 1440 minutes.";
            if (request.EstimatedAmount < 0) return "Estimated amount cannot be negative.";
            if (string.IsNullOrWhiteSpace(request.Priority) ||
                !new[] { "LOW", "NORMAL", "HIGH", "URGENT" }.Contains(request.Priority.Trim().ToUpperInvariant()))
                return "Priority must be LOW, NORMAL, HIGH or URGENT.";
            if (string.IsNullOrWhiteSpace(request.CurrencyCode) || request.CurrencyCode.Trim().Length != 3)
                return "Currency code must contain three characters.";
            if (request.AppointmentDate.Date < DateTime.Today)
                return "Appointment date cannot be in the past.";
            return null;
        }

        private static bool IsValidTransition(string current, string next)
        {
            return current switch
            {
                "PENDING" => next is "CONFIRMED" or "REJECTED" or "CANCELLED",
                "CONFIRMED" => next is "IN_PROGRESS" or "CANCELLED",
                "IN_PROGRESS" => next is "COMPLETED",
                _ => false
            };
        }

        private static ServiceBookingDto ReadBooking(MySqlDataReader reader)
        {
            return new ServiceBookingDto
            {
                ID = reader.GetInt64("ID"),
                BookingNo = reader.GetString("BookingNo"),
                Store = reader.GetString("Store"),
                CustomerID = reader.IsDBNull(reader.GetOrdinal("CustomerID")) ? null : reader.GetInt32("CustomerID"),
                CustomerCode = reader.IsDBNull(reader.GetOrdinal("CustomerCode")) ? string.Empty : reader.GetString("CustomerCode"),
                CustomerName = reader.IsDBNull(reader.GetOrdinal("CustomerName")) ? string.Empty : reader.GetString("CustomerName"),
                ContactName = GetNullableString(reader, "ContactName"),
                ContactPhone = GetNullableString(reader, "ContactPhone"),
                ContactEmail = GetNullableString(reader, "ContactEmail"),
                ServiceTypeID = reader.IsDBNull(reader.GetOrdinal("ServiceTypeID")) ? null : reader.GetInt32("ServiceTypeID"),
                ServiceTitle = reader.GetString("ServiceTitle"),
                ServiceLocation = reader.GetString("ServiceLocation"),
                SiteAddress = GetNullableString(reader, "SiteAddress"),
                AssetType = GetNullableString(reader, "AssetType"),
                AssetDescription = GetNullableString(reader, "AssetDescription"),
                AssetReference = GetNullableString(reader, "AssetReference"),
                TechnicianID = reader.IsDBNull(reader.GetOrdinal("TechnicianID")) ? null : reader.GetInt64("TechnicianID"),
                TechnicianCode = GetNullableString(reader, "TechnicianCode"),
                TechnicianName = GetNullableString(reader, "TechnicianName"),
                BookingStatus = reader.GetString("BookingStatus"),
                Priority = reader.GetString("Priority"),
                AppointmentDate = reader.GetDateTime("AppointmentDate"),
                StartTime = reader.GetTimeSpan("StartTime"),
                DurationMinutes = reader.GetInt32("DurationMinutes"),
                EstimatedAmount = reader.GetDecimal("EstimatedAmount"),
                ActualAmount = reader.GetDecimal("ActualAmount"),
                CurrencyCode = reader.GetString("CurrencyCode"),
                JobDescription = GetNullableString(reader, "JobDescription"),
                CustomerInstructions = GetNullableString(reader, "CustomerInstructions"),
                InternalNotes = GetNullableString(reader, "InternalNotes"),
                CancellationReason = GetNullableString(reader, "CancellationReason"),
                ConfirmedAt = GetNullableDateTime(reader, "ConfirmedAt"),
                StartedAt = GetNullableDateTime(reader, "StartedAt"),
                CompletedAt = GetNullableDateTime(reader, "CompletedAt"),
                CancelledAt = GetNullableDateTime(reader, "CancelledAt"),
                CreatedBy = GetNullableString(reader, "CreatedBy"),
                CreatedAt = reader.GetDateTime("CreatedAt"),
                UpdatedBy = GetNullableString(reader, "UpdatedBy"),
                UpdatedAt = GetNullableDateTime(reader, "UpdatedAt")
            };
        }

        private static string? GetNullableString(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        private static DateTime? GetNullableDateTime(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetDateTime(ordinal);
        }
    }

    public class ServiceBookingSaveDto
    {
        public string Store { get; set; } = string.Empty;
        public int CustomerID { get; set; }
        public string? ContactName { get; set; }
        public string? ContactPhone { get; set; }
        public string? ContactEmail { get; set; }
        public int? ServiceTypeID { get; set; }
        public string ServiceTitle { get; set; } = string.Empty;
        public string ServiceLocation { get; set; } = "WORKSHOP";
        public string? SiteAddress { get; set; }
        public string? AssetType { get; set; }
        public string? AssetDescription { get; set; }
        public string? AssetReference { get; set; }
        public long? TechnicianID { get; set; }
        public string Priority { get; set; } = "NORMAL";
        public DateTime AppointmentDate { get; set; }
        public TimeSpan StartTime { get; set; }
        public int DurationMinutes { get; set; } = 60;
        public decimal EstimatedAmount { get; set; }
        public string CurrencyCode { get; set; } = "ZAR";
        public string? JobDescription { get; set; }
        public string? CustomerInstructions { get; set; }
        public string? InternalNotes { get; set; }
        public string? CreatedBy { get; set; }
        public string? UpdatedBy { get; set; }
    }

    public class ServiceBookingStatusDto
    {
        public string BookingStatus { get; set; } = string.Empty;
        public string? Reason { get; set; }
        public string? PerformedBy { get; set; }
    }

    public class ServiceBookingDto
    {
        public long ID { get; set; }
        public string BookingNo { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public int? CustomerID { get; set; }
        public string CustomerCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string? ContactName { get; set; }
        public string? ContactPhone { get; set; }
        public string? ContactEmail { get; set; }
        public int? ServiceTypeID { get; set; }
        public string ServiceTitle { get; set; } = string.Empty;
        public string ServiceLocation { get; set; } = string.Empty;
        public string? SiteAddress { get; set; }
        public string? AssetType { get; set; }
        public string? AssetDescription { get; set; }
        public string? AssetReference { get; set; }
        public long? TechnicianID { get; set; }
        public string? TechnicianCode { get; set; }
        public string? TechnicianName { get; set; }
        public string BookingStatus { get; set; } = string.Empty;
        public string Priority { get; set; } = string.Empty;
        public DateTime AppointmentDate { get; set; }
        public TimeSpan StartTime { get; set; }
        public int DurationMinutes { get; set; }
        public decimal EstimatedAmount { get; set; }
        public decimal ActualAmount { get; set; }
        public string CurrencyCode { get; set; } = "ZAR";
        public string? JobDescription { get; set; }
        public string? CustomerInstructions { get; set; }
        public string? InternalNotes { get; set; }
        public string? CancellationReason { get; set; }
        public DateTime? ConfirmedAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? UpdatedBy { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
