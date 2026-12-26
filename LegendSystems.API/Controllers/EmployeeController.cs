using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/employee")]
    [Authorize]
    public sealed class EmployeeController : ControllerBase
    {
        private readonly ILogger<EmployeeController> _logger;

        public EmployeeController(
            ILogger<EmployeeController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string UserId => Scope?.ErpUser.ToString() ?? "";
        private bool CanAssign => Scope is { ErpAdministrator: true };
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company session is required."), ct);

        // Assignment is an HR administration action. Verify the current database record,
        // rather than trusting an old admin claim embedded in a JWT.
        private async Task<bool> IsDatabaseAdminAsync(
            MySqlConnection connection,
            CancellationToken ct)
        {
            if (!int.TryParse(UserId, out var userId))
                return false;

            const string sql = @"
SELECT IFNULL(admin, 0)
FROM tblusers
WHERE idx = @userId
  AND IFNULL(blocked, 0) = 0
LIMIT 1;";

            await using var cmd = new MySqlCommand(sql, connection);
            cmd.Parameters.AddWithValue("@userId", userId);

            var value = await cmd.ExecuteScalarAsync(ct);
            return value != null && value != DBNull.Value &&
                   Convert.ToInt32(value) == 1;
        }

        private IActionResult ForbiddenForAssignment() =>
            StatusCode(StatusCodes.Status403Forbidden, new
            {
                success = false,
                message = "Only an active BackOffice administrator can assign employee user accounts."
            });

        private IActionResult HandleError(Exception ex, string operation)
        {
            if (ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested) return StatusCode(499);

            _logger.LogError(ex, "Employee API error while attempting to {Operation}.", operation);
            return StatusCode(500, new
            {
                success = false,
                message = $"Unable to {operation}. Check the API log for details."
            });
        }

        /// <summary>
        /// Loads the employee record linked to the currently authenticated BackOffice user.
        /// GET /api/employee/me
        /// The user identity comes from the validated company ERP user (tblusers.idx).
        /// </summary>
        [HttpGet("me")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetMyEmployeeProfile(CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            if (!int.TryParse(UserId, out var userId))
                return Unauthorized(new { success = false, message = "The login token does not contain a valid user ID." });

            try
            {
                await using var connection = await OpenCompanyAsync(ct);

                const string sql = @"
SELECT
    u.idx AS user_id,
    u.code AS user_code,
    u.username,
    u.first_name AS login_first_name,
    u.last_name AS login_last_name,
    NULLIF(TRIM(IFNULL(u.HR_ID, '')), '') AS linked_employee_number,
    e.ID AS employee_id,
    e.employee_number,
    e.first_name,
    e.middle_name,
    e.surname,
    e.preferred_name,
    e.date_of_birth,
    e.gender,
    e.identity_number,
    e.nationality,
    e.marital_status,
    e.mobile_number,
    e.alternative_number,
    e.personal_email,
    e.residential_address,
    e.emergency_contact_name,
    e.emergency_contact_number,
    e.emergency_contact_relationship,
    e.is_active AS employee_is_active,
    em.ID AS employment_id,
    em.department_id,
    d.department_name,
    em.position_id,
    p.position_title,
    em.employment_type,
    em.employment_status,
    em.start_date,
    em.end_date,
    em.reporting_manager_employee_id,
    CONCAT_WS(' ', manager.first_name, NULLIF(manager.middle_name, ''), manager.surname) AS reporting_manager_name,
    em.work_location,
    em.cost_centre,
    em.probation_end_date,
    em.work_email
FROM tblusers u
LEFT JOIN tblbo_hr_employees e
    ON e.employee_number COLLATE utf8mb4_unicode_ci =
       NULLIF(TRIM(IFNULL(u.HR_ID, '')), '') COLLATE utf8mb4_unicode_ci
LEFT JOIN tblbo_hr_employments em
    ON em.employee_id = e.ID AND em.is_primary = 1
LEFT JOIN tblbo_hr_departments d
    ON d.ID = em.department_id
LEFT JOIN tblbo_hr_positions p
    ON p.ID = em.position_id
LEFT JOIN tblbo_hr_employees manager
    ON manager.ID = em.reporting_manager_employee_id
WHERE u.idx = @userId
  AND IFNULL(u.blocked, 0) = 0
LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@userId", userId);

                await using var reader = await command.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Unauthorized(new { success = false, message = "The BackOffice login account was not found or is blocked." });

                var linked = !reader.IsDBNull(reader.GetOrdinal("employee_id"));
                var data = new Dictionary<string, object?>
                {
                    ["userId"] = reader["user_id"],
                    ["userCode"] = reader["user_code"] == DBNull.Value ? null : reader["user_code"],
                    ["username"] = reader["username"] == DBNull.Value ? null : reader["username"],
                    ["loginFirstName"] = reader["login_first_name"] == DBNull.Value ? null : reader["login_first_name"],
                    ["loginLastName"] = reader["login_last_name"] == DBNull.Value ? null : reader["login_last_name"],
                    ["isEmployeeLinked"] = linked
                };

                if (!linked)
                {
                    data["employeeNumber"] = reader["linked_employee_number"] == DBNull.Value
                        ? null : reader["linked_employee_number"];
                    return Ok(new
                    {
                        success = true,
                        linked = false,
                        message = "Your BackOffice account has not been linked to an employee record. Please contact HR.",
                        data
                    });
                }

                string[] fields =
                {
                    "employee_id", "employee_number", "first_name", "middle_name", "surname",
                    "preferred_name", "date_of_birth", "gender", "identity_number", "nationality",
                    "marital_status", "mobile_number", "alternative_number", "personal_email",
                    "residential_address", "emergency_contact_name", "emergency_contact_number",
                    "emergency_contact_relationship", "employee_is_active", "employment_id",
                    "department_id", "department_name", "position_id", "position_title",
                    "employment_type", "employment_status", "start_date", "end_date",
                    "reporting_manager_employee_id", "reporting_manager_name", "work_location",
                    "cost_centre", "probation_end_date", "work_email"
                };

                foreach (var field in fields)
                {
                    var value = reader[field];
                    data[field] = value == DBNull.Value ? null : value;
                }

                return Ok(new { success = true, linked = true, data });
            }
            catch (Exception ex)
            {
                return HandleError(ex, "load your employee profile");
            }
        }

        /// <summary>
        /// Returns active BackOffice login accounts that are not linked to another
        /// employee, plus the account already linked to the employee being edited.
        /// GET /api/employee/available-users?employeeId=123
        /// </summary>
        [HttpGet("available-users")]
        [CompanyOperation("GET", "employee-account-assignment", "employeeId")]
        public async Task<IActionResult> GetAvailableUsers(
            [FromQuery] long employeeId,
            CancellationToken ct)
        {
            if (!CanAssign) return ForbiddenForAssignment();
            if (employeeId <= 0)
                return BadRequest(new { success = false, message = "A valid employeeId is required." });

            try
            {
                await using var connection = await OpenCompanyAsync(ct);

                if (!await IsDatabaseAdminAsync(connection, ct))
                    return ForbiddenForAssignment();

                const string employeeSql = @"
SELECT employee_number
FROM tblbo_hr_employees
WHERE ID = @employeeId
LIMIT 1;";

                string? employeeNumber;
                await using (var employeeCmd = new MySqlCommand(employeeSql, connection))
                {
                    employeeCmd.Parameters.AddWithValue("@employeeId", employeeId);
                    employeeNumber = Convert.ToString(
                        await employeeCmd.ExecuteScalarAsync(ct));
                }

                if (string.IsNullOrWhiteSpace(employeeNumber))
                    return NotFound(new { success = false, message = "Employee record not found." });

                const string sql = @"
SELECT
    u.idx AS userId,
    u.code AS userCode,
    u.username,
    u.first_name AS firstName,
    u.last_name AS lastName,
    u.HR_ID AS employeeNumber,
    CASE
        WHEN NULLIF(TRIM(IFNULL(u.HR_ID, '')), '') = @employeeNumber THEN 1
        ELSE 0
    END AS isAssignedToThisEmployee
FROM tblusers u
WHERE IFNULL(u.blocked, 0) = 0
  AND (
        NULLIF(TRIM(IFNULL(u.HR_ID, '')), '') IS NULL
        OR TRIM(u.HR_ID) = @employeeNumber
      )
ORDER BY u.username;";

                var users = new List<object>();
                await using (var cmd = new MySqlCommand(sql, connection))
                {
                    cmd.Parameters.AddWithValue("@employeeNumber", employeeNumber);
                    await using var reader = await cmd.ExecuteReaderAsync(ct);

                    while (await reader.ReadAsync(ct))
                    {
                        var firstName = reader["firstName"]?.ToString() ?? "";
                        var lastName = reader["lastName"]?.ToString() ?? "";
                        var fullName = string.Join(" ",
                            new[] { firstName, lastName }.Where(x => !string.IsNullOrWhiteSpace(x)));

                        users.Add(new
                        {
                            userId = Convert.ToInt32(reader["userId"]),
                            userCode = reader["userCode"]?.ToString(),
                            username = reader["username"]?.ToString(),
                            fullName,
                            employeeNumber = reader["employeeNumber"] == DBNull.Value
                                ? null : reader["employeeNumber"]?.ToString(),
                            isAssignedToThisEmployee =
                                Convert.ToInt32(reader["isAssignedToThisEmployee"]) == 1
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = users,
                    assignedEmployeeNumber = employeeNumber
                });
            }
            catch (Exception ex)
            {
                return HandleError(ex, "load available BackOffice users");
            }
        }

        public sealed class AssignUserRequest
        {
            public int UserId { get; set; }
        }

        /// <summary>
        /// Links one BackOffice user to this HR employee by setting tblusers.HR_ID
        /// to tblbo_hr_employees.employee_number.
        /// PUT /api/employee/{employeeId}/user-assignment
        /// Body: { "userId": 123 }
        /// </summary>
        [HttpPut("{employeeId:long}/user-assignment")]
        [CompanyOperation("PUT", "employee-account-assignment", MaxBodyBytes = 16384)]
        public async Task<IActionResult> AssignUser(
            long employeeId,
            [FromBody] AssignUserRequest request,
            CancellationToken ct)
        {
            if (!CanAssign) return ForbiddenForAssignment();
            if (employeeId <= 0 || request == null || request.UserId <= 0)
                return BadRequest(new { success = false, message = "A valid employee and user must be selected." });

            try
            {
                await using var connection = await OpenCompanyAsync(ct);

                // Check permissions before starting the transaction. The permission
                // query is intentionally not enlisted in the assignment transaction.
                if (!await IsDatabaseAdminAsync(connection, ct))
                    return ForbiddenForAssignment();

                await using var transaction = await connection.BeginTransactionAsync(ct);

                const string employeeSql = @"
SELECT employee_number
FROM tblbo_hr_employees
WHERE ID = @employeeId
LIMIT 1
FOR UPDATE;";

                string? employeeNumber;
                await using (var cmd = new MySqlCommand(employeeSql, connection, (MySqlTransaction)transaction))
                {
                    cmd.Parameters.AddWithValue("@employeeId", employeeId);
                    employeeNumber = Convert.ToString(await cmd.ExecuteScalarAsync(ct));
                }

                if (string.IsNullOrWhiteSpace(employeeNumber))
                {
                    await transaction.RollbackAsync(ct);
                    return NotFound(new { success = false, message = "Employee record not found." });
                }

                // Lock the selected account and reject accounts linked to a different employee.
                const string userSql = @"
SELECT HR_ID
FROM tblusers
WHERE idx = @userId
  AND IFNULL(blocked, 0) = 0
LIMIT 1
FOR UPDATE;";

                object? currentHrId;
                await using (var cmd = new MySqlCommand(userSql, connection, (MySqlTransaction)transaction))
                {
                    cmd.Parameters.AddWithValue("@userId", request.UserId);
                    currentHrId = await cmd.ExecuteScalarAsync(ct);
                }

                if (currentHrId == null)
                {
                    await transaction.RollbackAsync(ct);
                    return NotFound(new { success = false, message = "The selected BackOffice user was not found or is blocked." });
                }

                var existingEmployeeNumber = currentHrId == DBNull.Value
                    ? "" : currentHrId.ToString()?.Trim() ?? "";

                if (!string.IsNullOrWhiteSpace(existingEmployeeNumber) &&
                    !string.Equals(existingEmployeeNumber, employeeNumber, StringComparison.OrdinalIgnoreCase))
                {
                    await transaction.RollbackAsync(ct);
                    return Conflict(new
                    {
                        success = false,
                        message = "This BackOffice user is already assigned to another employee."
                    });
                }

                // Ensure no other account is already assigned to this employee.
                const string otherAccountSql = @"
SELECT idx
FROM tblusers
WHERE TRIM(IFNULL(HR_ID, '')) = @employeeNumber
  AND idx <> @userId
LIMIT 1
FOR UPDATE;";

                await using (var cmd = new MySqlCommand(otherAccountSql, connection, (MySqlTransaction)transaction))
                {
                    cmd.Parameters.AddWithValue("@employeeNumber", employeeNumber);
                    cmd.Parameters.AddWithValue("@userId", request.UserId);
                    var other = await cmd.ExecuteScalarAsync(ct);

                    if (other != null)
                    {
                        await transaction.RollbackAsync(ct);
                        return Conflict(new
                        {
                            success = false,
                            message = "Another BackOffice user is already assigned to this employee. Unassign that account first."
                        });
                    }
                }

                const string updateSql = @"
UPDATE tblusers
SET HR_ID = @employeeNumber
WHERE idx = @userId;";

                await using (var cmd = new MySqlCommand(updateSql, connection, (MySqlTransaction)transaction))
                {
                    cmd.Parameters.AddWithValue("@employeeNumber", employeeNumber);
                    cmd.Parameters.AddWithValue("@userId", request.UserId);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await transaction.CommitAsync(ct);

                return Ok(new
                {
                    success = true,
                    message = "BackOffice user account assigned successfully.",
                    data = new { employeeId, employeeNumber, userId = request.UserId }
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new
                {
                    success = false,
                    message = "This user or employee is already assigned. Refresh the page and try again."
                });
            }
            catch (Exception ex)
            {
                return HandleError(ex, "assign the BackOffice user account");
            }
        }

        /// <summary>
        /// Removes the user-to-employee link. The login account itself is not deleted.
        /// DELETE /api/employee/{employeeId}/user-assignment
        /// </summary>
        [HttpDelete("{employeeId:long}/user-assignment")]
        [CompanyOperation("DELETE", "employee-account-assignment")]
        public async Task<IActionResult> UnassignUser(long employeeId, CancellationToken ct)
        {
            if (!CanAssign) return ForbiddenForAssignment();
            if (employeeId <= 0)
                return BadRequest(new { success = false, message = "A valid employeeId is required." });

            try
            {
                await using var connection = await OpenCompanyAsync(ct);

                if (!await IsDatabaseAdminAsync(connection, ct))
                    return ForbiddenForAssignment();

                const string sql = @"
UPDATE tblusers u
INNER JOIN tblbo_hr_employees e
    ON e.employee_number COLLATE utf8mb4_unicode_ci = TRIM(u.HR_ID) COLLATE utf8mb4_unicode_ci
SET u.HR_ID = NULL
WHERE e.ID = @employeeId;";

                await using var cmd = new MySqlCommand(sql, connection);
                cmd.Parameters.AddWithValue("@employeeId", employeeId);
                var affected = await cmd.ExecuteNonQueryAsync(ct);

                if (affected == 0)
                    return NotFound(new
                    {
                        success = false,
                        message = "No BackOffice user account is currently assigned to this employee."
                    });

                return Ok(new
                {
                    success = true,
                    message = "BackOffice user account unassigned successfully."
                });
            }
            catch (Exception ex)
            {
                return HandleError(ex, "unassign the BackOffice user account");
            }
        }
    }
}
