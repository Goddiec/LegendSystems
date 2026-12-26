using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/profile")]
    [Authorize]
    public class ProfileController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<ProfileController> _logger;

        public ProfileController(ILogger<ProfileController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private ulong GetLoggedInUserId() =>
            Scope?.ErpUser ?? throw new UnauthorizedAccessException("A company session is required.");

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (Scope is null || Scope.ErpUser == 0)
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        // GET: api/profile/me
        [HttpGet("me")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetProfile(
            CancellationToken cancellationToken)
        {
            try
            {
                ulong userId = GetLoggedInUserId();

                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        u.idx AS userId,
                        u.username,
                        u.description,
                        u.first_name AS firstName,
                        u.last_name AS lastName,
                        u.email,
                        u.cellphone AS phone,
                        u.job_title AS jobTitle,
                        u.department,
                        u.language,
                        u.date_format AS dateFormat,
                        u.time_format AS timeFormat,
                        u.group_id AS groupId,
                        u.admin,
                        g.name AS role
                    FROM tblusers u
                    LEFT JOIN tblusergroups g
                        ON CAST(g.code AS UNSIGNED) = u.group_id
                    WHERE u.idx = @UserId AND COALESCE(u.Blocked, 0) = 0
                    LIMIT 1;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue("@UserId", userId);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "User profile not found."
                    });
                }

                var profile = new
                {
                    userId = Convert.ToInt32(reader["userId"]),
                    username = reader["username"]?.ToString() ?? "",
                    description = reader["description"]?.ToString() ?? "",
                    firstName = reader["firstName"]?.ToString() ?? "",
                    lastName = reader["lastName"]?.ToString() ?? "",
                    email = reader["email"]?.ToString() ?? "",
                    phone = reader["phone"]?.ToString() ?? "",
                    jobTitle = reader["jobTitle"]?.ToString() ?? "",
                    department = reader["department"]?.ToString() ?? "",
                    language = reader["language"]?.ToString() ?? "en",
                    dateFormat = reader["dateFormat"]?.ToString() ?? "yyyy-MM-dd",
                    timeFormat = reader["timeFormat"]?.ToString() ?? "24",
                    groupId = Convert.ToInt32(reader["groupId"]),
                    role = reader["role"]?.ToString() ?? "",
                    admin = Convert.ToInt32(reader["admin"]) == 1
                };

                return Ok(new
                {
                    success = true,
                    data = profile
                });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load user profile.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load user profile."
                });
            }
        }

        // PUT: api/profile/me
        [HttpPut("me")]
        [CompanyOperation("PUT", "employee-self-profile", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateProfile(
            [FromBody] UpdateProfileRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                ulong userId = GetLoggedInUserId();

                if (request.FirstName?.Length > 100 ||
                    request.LastName?.Length > 100 ||
                    request.JobTitle?.Length > 150 ||
                    request.Department?.Length > 150 ||
                    request.Email?.Length > 500 ||
                    request.Phone?.Length > 20)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "One or more profile fields exceed the allowed length."
                    });
                }

                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    UPDATE tblusers
                    SET
                        first_name = @FirstName,
                        last_name = @LastName,
                        email = @Email,
                        cellphone = @Phone,
                        job_title = CASE WHEN @CanEditEmployment = 1 THEN @JobTitle ELSE job_title END,
                        department = CASE WHEN @CanEditEmployment = 1 THEN @Department ELSE department END
                    WHERE idx = @UserId AND COALESCE(Blocked, 0) = 0;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue(
                    "@FirstName", request.FirstName?.Trim() ?? "");

                command.Parameters.AddWithValue(
                    "@LastName", request.LastName?.Trim() ?? "");

                command.Parameters.AddWithValue(
                    "@Email", request.Email?.Trim() ?? "");

                command.Parameters.AddWithValue(
                    "@Phone", request.Phone?.Trim() ?? "");

                command.Parameters.AddWithValue(
                    "@JobTitle", request.JobTitle?.Trim() ?? "");

                command.Parameters.AddWithValue(
                    "@Department", request.Department?.Trim() ?? "");
                command.Parameters.AddWithValue("@CanEditEmployment", Scope!.ErpAdministrator ? 1 : 0);

                command.Parameters.AddWithValue("@UserId", userId);

                await command.ExecuteNonQueryAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Profile updated successfully."
                });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update user profile.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to update user profile."
                });
            }
        }

        // PUT: api/profile/preferences
        [HttpPut("preferences")]
        [CompanyOperation("PUT", "employee-self-profile", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdatePreferences(
            [FromBody] UpdatePreferencesRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                ulong userId = GetLoggedInUserId();

                string[] allowedLanguages = { "en" };

                string[] allowedDateFormats =
                {
                    "yyyy-MM-dd",
                    "dd/MM/yyyy",
                    "MM/dd/yyyy"
                };

                string[] allowedTimeFormats = { "12", "24" };

                if (!allowedLanguages.Contains(request.Language) ||
                    !allowedDateFormats.Contains(request.DateFormat) ||
                    !allowedTimeFormats.Contains(request.TimeFormat))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid profile preferences."
                    });
                }

                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    UPDATE tblusers
                    SET
                        language = @Language,
                        date_format = @DateFormat,
                        time_format = @TimeFormat
                    WHERE idx = @UserId AND COALESCE(Blocked, 0) = 0;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue(
                    "@Language", request.Language);

                command.Parameters.AddWithValue(
                    "@DateFormat", request.DateFormat);

                command.Parameters.AddWithValue(
                    "@TimeFormat", request.TimeFormat);

                command.Parameters.AddWithValue("@UserId", userId);

                await command.ExecuteNonQueryAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Preferences saved successfully."
                });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update profile preferences.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to save preferences."
                });
            }
        }
    }

    public class UpdateProfileRequest
    {
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? JobTitle { get; set; }
        public string? Department { get; set; }
    }

    public class UpdatePreferencesRequest
    {
        public string Language { get; set; } = "en";
        public string DateFormat { get; set; } = "yyyy-MM-dd";
        public string TimeFormat { get; set; } = "24";
    }
}
