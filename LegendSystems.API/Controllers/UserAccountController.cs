using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/useraccounts")]
    [Authorize]
    public class UserAccountController : ControllerBase
    {
        private readonly ILogger<UserAccountController> _logger;

        public UserAccountController(ILogger<UserAccountController> logger)
        {
            _logger = logger;
        }

        private IActionResult? ValidateAccess()
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope ||
                !scope.ErpAdministrator ||
                !scope.Permissions.TryGetValue("ERPUserAccount", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "User account administration permission is required." });
            return null;
        }

        // GET api/useraccounts/groups
        [HttpGet("groups")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public async Task<IActionResult> GetGroups(CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                const string sql = @"SELECT DISTINCT TRIM(name) AS Name
                                     FROM tblusergroups
                                     WHERE name IS NOT NULL AND TRIM(name) <> ''
                                     ORDER BY Name;";
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var groups = new List<UserGroupNameDto>();
                while (await reader.ReadAsync(cancellationToken))
                    groups.Add(new UserGroupNameDto
                    {
                        Name = Convert.ToString(reader["Name"]) ?? string.Empty
                    });

                return Ok(new { success = true, message = "User groups loaded successfully.", data = groups });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading user groups.");
                return StatusCode(500, new { success = false, message = "Unable to load user groups." });
            }
        }

        // GET api/useraccounts/next-code
        [HttpGet("next-code")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public async Task<IActionResult> GetNextCode(CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                const string sql = @"SELECT LPAD(COALESCE(MAX(CAST(code AS UNSIGNED)), 0) + 1, GREATEST(3, LENGTH(COALESCE(MAX(CAST(code AS UNSIGNED)), 0) + 1)), '0')
                                     FROM tblusers
                                     WHERE code REGEXP '^[0-9]+$';";
                await using var command = new MySqlCommand(sql, connection);
                var code = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken)) ?? "001";
                return Ok(new { success = true, code });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not generate next user code.");
                return StatusCode(500, new { success = false, message = "Could not generate the next user code." });
            }
        }

        // GET api/useraccounts/first
        [HttpGet("first")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public Task<IActionResult> GetFirstUser(CancellationToken cancellationToken) =>
            GetNavigationUser("ORDER BY idx ASC", null, cancellationToken);

        // GET api/useraccounts/last
        [HttpGet("last")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public Task<IActionResult> GetLastUser(CancellationToken cancellationToken) =>
            GetNavigationUser("ORDER BY idx DESC", null, cancellationToken);

        // GET api/useraccounts/previous/{currentCode}
        [HttpGet("previous/{currentCode}")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public Task<IActionResult> GetPreviousUser(string currentCode, CancellationToken cancellationToken) =>
            GetNavigationUser("WHERE code < @code ORDER BY code DESC", currentCode, cancellationToken);

        // GET api/useraccounts/next/{currentCode}
        [HttpGet("next/{currentCode}")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public Task<IActionResult> GetNextUser(string currentCode, CancellationToken cancellationToken) =>
            GetNavigationUser("WHERE code > @code ORDER BY code ASC", currentCode, cancellationToken);

        private async Task<IActionResult> GetNavigationUser(string clause, string? currentCode, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                var sql = $"SELECT code FROM tblusers {clause} LIMIT 1;";
                await using var command = new MySqlCommand(sql, connection);
                if (currentCode != null)
                    command.Parameters.AddWithValue("@code", currentCode);

                var code = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken));
                if (string.IsNullOrWhiteSpace(code))
                    return NotFound(new { success = false, message = "No matching user was found." });

                return Ok(new { success = true, code });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "User navigation failed. CurrentCode={CurrentCode}", currentCode);
                return StatusCode(500, new { success = false, message = "User navigation failed." });
            }
        }

        // GET api/useraccounts/{code}
        [HttpGet("{code}")]
        [CompanyOperation("GET", "ERPUserAccount")]
        public async Task<IActionResult> GetUser(string code, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);

                const string sql = @"
                    SELECT u.code AS Code,
                           IFNULL(u.user_char,'') AS Initial,
                           IFNULL(u.username,'') AS Username,
                           IFNULL(u.description,'') AS Description,
                           IFNULL(u.email,'') AS Email,
                           IFNULL(u.group_id,0) AS GroupId,
                           IFNULL(g.name,'') AS GroupName,
                           IFNULL(u.blocked,0) AS Blocked,
                           IFNULL(u.explorer,0) AS Explorer,
                           IFNULL(u.HR_ID,'') AS HR_ID,
                           IFNULL(u.loro_username,'') AS LoroUsername
                    FROM tblusers u
                    LEFT JOIN tblusergroups g ON g.code = u.group_id
                    WHERE u.code = @code
                    LIMIT 1;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@code", code);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "User not found." });

                var user = new UserAccountResponseDto
                {
                    Code = Convert.ToString(reader["Code"]) ?? "",
                    Initial = Convert.ToString(reader["Initial"]) ?? "",
                    Username = Convert.ToString(reader["Username"]) ?? "",
                    Description = Convert.ToString(reader["Description"]) ?? "",
                    Email = Convert.ToString(reader["Email"]) ?? "",
                    GroupId = Convert.ToInt32(reader["GroupId"]),
                    GroupName = Convert.ToString(reader["GroupName"]) ?? "",
                    Blocked = Convert.ToInt32(reader["Blocked"]) == 1,
                    Explorer = Convert.ToInt32(reader["Explorer"]) == 1,
                    HR_ID = Convert.ToString(reader["HR_ID"]) ?? "",
                    LoroUsername = Convert.ToString(reader["LoroUsername"]) ?? ""
                };

                // Passwords are never returned to the browser.
                return Ok(new { success = true, data = user });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load user {Code}.", code);
                return StatusCode(500, new { success = false, message = "Unable to load user." });
            }
        }

        // GET api/useraccounts/list?search=...
        [HttpGet("list")]
        [CompanyOperation("GET", "ERPUserAccount", "search")]
        public async Task<IActionResult> GetUsers([FromQuery] string? search, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                const string sql = @"
                    SELECT 
                        code AS Number,
                        IFNULL(username, '') AS UserName,
                        IFNULL(description, '') AS Description
                    FROM tblusers
                    WHERE
                        (
                            @search IS NULL OR @search = ''
                            OR code LIKE CONCAT('%', @search, '%')
                            OR IFNULL(username, '') LIKE CONCAT('%', @search, '%')
                            OR IFNULL(description, '') LIKE CONCAT('%', @search, '%')
                        )
                        AND username IS NOT NULL
                        AND TRIM(username) <> ''
                    ORDER BY username, code;";
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@search", (object?)search ?? DBNull.Value);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var users = new List<UserListDto>();
                while (await reader.ReadAsync(cancellationToken))
                    users.Add(new UserListDto
                    {
                        Number = Convert.ToString(reader["Number"]) ?? "",
                        UserName = Convert.ToString(reader["UserName"]) ?? "",
                        Description = reader.GetString("Description")
                    });
                return Ok(new { success = true, data = users });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to list users.");
                return StatusCode(500, new { success = false, message = "Unable to list users." });
            }
        }

        // Central account management must coordinate identity and company assignments.
        [HttpPost("save")]
        [CompanyOperation("POST", "ERPUserAccount", MaxBodyBytes = 65536)]
        public IActionResult SaveUser([FromBody] SaveUserRequestDto request, CancellationToken cancellationToken)
        {
            return ValidateAccess() ?? StatusCode(403, new
            {
                success = false,
                message = "Use central account management to create or modify user accounts."
            });
        }

        [HttpDelete("{code}")]
        [CompanyOperation("DELETE", "ERPUserAccount")]
        public IActionResult DeleteUser(string code, CancellationToken cancellationToken)
        {
            return ValidateAccess() ?? StatusCode(403, new
            {
                success = false,
                message = "Use central account management to revoke company access."
            });
        }
    }

    public sealed class UserGroupNameDto
    {
        public string Name { get; set; } = "";
    }

    public sealed class UserNavigationDto
    {
        public string Code { get; set; } = "";
    }

    public sealed class UserAccountResponseDto
    {
        public string Code { get; set; } = "";
        public string Initial { get; set; } = "";
        public string Username { get; set; } = "";
        public string Description { get; set; } = "";
        public string Email { get; set; } = "";
        public int GroupId { get; set; }
        public string GroupName { get; set; } = "";
        public bool Blocked { get; set; }
        public bool Explorer { get; set; }
        public string HR_ID { get; set; } = "";
        public string LoroUsername { get; set; } = "";
    }

    public sealed class UserListDto
    {
        public string Number { get; set; } = "";
        public string UserName { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public sealed class SaveUserRequestDto
    {
        public string Code { get; set; } = "";
        public string Initial { get; set; } = "";
        public string Username { get; set; } = "";
        public string Description { get; set; } = "";
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string GroupName { get; set; } = "";
        public string LoroUsername { get; set; } = "";
        public string LoroPassword { get; set; } = "";
        public bool Explorer { get; set; }
        public bool Blocked { get; set; }
        public string HR_ID { get; set; } = "";
    }
}
