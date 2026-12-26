using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using LegendSystemsAPI.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace LegendSystemsAPI.Controllers.POS
{
    public class ManagerAuthoriseRequest
    {
        public string Password { get; set; } = string.Empty;
        public string Permission { get; set; } = string.Empty;
    }

    [ApiController]
    [Route("api/pos/auth")]
    public class POSAuthController : ControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly LegacyPasswordDecryptor _passwordDecryptor;
        private readonly ILogger<POSAuthController> _logger;
        public POSAuthController(
            IConfiguration configuration,
            LegacyPasswordDecryptor passwordDecryptor,
            ILogger<POSAuthController> logger)
        {
            _configuration = configuration;
            _passwordDecryptor = passwordDecryptor;
            _logger = logger;
        }

        public class PasswordOnlyLoginRequest
        {
            public string Password { get; set; } = string.Empty;
            public string StoreNumber { get; set; } = "";
            public string TillNumber { get; set; } = "";
        }


        [HttpGet("test-company-connection")]
        public async Task<IActionResult> TestCompanyConnection()
        {
            string companyDatabase = Request.Headers["X-Company"].ToString().Trim();

            if (string.IsNullOrWhiteSpace(companyDatabase) ||
                !System.Text.RegularExpressions.Regex.IsMatch(
                    companyDatabase, @"^[A-Za-z0-9_]{1,64}$"))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Enter a valid company database name."
                });
            }

            try
            {
                var connectionBuilder = CentralAuthStore.ReadInstallationConnection(_configuration);
                connectionBuilder.Database = companyDatabase;
                connectionBuilder.ConnectionTimeout = 8;

                var registryCompany = await ResolvePrimaryPosCompanyAsync(connectionBuilder);
                if (registryCompany is null)
                    return StatusCode(403, new { success = false, message = "The company is not registered and active." });

                if (CompanyLicensingPolicy.Enforced(_configuration))
                {
                    var store = HttpContext.RequestServices.GetRequiredService<CompanyLicensingStore>();
                    var licence = await store.GetAsync(registryCompany.Id, HttpContext.RequestAborted);
                    if (licence is null || !licence.CanWrite(store.Now) || !licence.Modules.Contains("pos", StringComparer.Ordinal))
                        return StatusCode(403, new { success = false, message = "This company has no active POS entitlement." });
                }

                await using var connection =
                    new MySqlConnection(connectionBuilder.ConnectionString);

                await connection.OpenAsync();

                // Confirm the server selected the requested schema.
                await using var command = new MySqlCommand(
                    "SELECT DATABASE();", connection);

                string selectedDatabase =
                    Convert.ToString(await command.ExecuteScalarAsync()) ?? "";

                if (!string.Equals(
                    selectedDatabase, companyDatabase,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return StatusCode(500, new
                    {
                        success = false,
                        message = "The database connection opened, but the selected database did not match."
                    });
                }

                return Ok(new
                {
                    success = true,
                    database = selectedDatabase,
                    message = "Company database connection successful."
                });
            }
            catch (MySqlException ex)
            {
                _logger.LogWarning(
                    ex,
                    "POS connection test failed for company database {CompanyDatabase}.",
                    companyDatabase);

                return StatusCode(503, new
                {
                    success = false,
                    message = ex.Number == 1049
                        ? $"Company database '{companyDatabase}' does not exist."
                        : ex.Number == 1045
                            ? "The API database account does not have permission to access this company database."
                            : "Unable to connect to the selected company database. Check the database name and API database credentials."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unexpected POS connection test failure for {CompanyDatabase}.",
                    companyDatabase);

                return StatusCode(500, new
                {
                    success = false,
                    message = "An unexpected error occurred while testing the company database connection."
                });
            }
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login(
            [FromHeader(Name = "X-Company")] string companyDatabase,
            [FromBody] PasswordOnlyLoginRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new LoginResponse
                {
                    Success = false,
                    Message = "Password is required."
                });
            }

            // The selected company database is sent by the login page in X-Company.
            // Validate the database identifier before assigning it to the connection.
            companyDatabase = (companyDatabase ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(companyDatabase) ||
                !System.Text.RegularExpressions.Regex.IsMatch(
                    companyDatabase, @"^[A-Za-z0-9_]{1,64}$"))
            {
                return BadRequest(new LoginResponse
                {
                    Success = false,
                    Message = "A valid company database must be selected."
                });
            }

            try
            {
                var connectionBuilder = CentralAuthStore.ReadInstallationConnection(_configuration);
                connectionBuilder.Database = companyDatabase;

                var registryCompany = await ResolvePrimaryPosCompanyAsync(connectionBuilder);
                if (registryCompany is null)
                    return StatusCode(403, new { success = false, message = "The company is not registered and active." });

                ulong? licensedPosCompany = registryCompany?.Id;
                if (CompanyLicensingPolicy.Enforced(_configuration))
                {
                    var licensing = HttpContext.RequestServices.GetRequiredService<CompanyLicensingStore>();
                    var licence = await licensing.GetAsync(registryCompany.Id, HttpContext.RequestAborted);
                    if (licence is null || !licence.CanWrite(licensing.Now) ||
                        !licence.Modules.Contains("pos", StringComparer.Ordinal))
                        return StatusCode(403, new { success = false, message = "This company has no active POS entitlement." });
                    licensedPosCompany = licence.CompanyId;
                }

                await using var connection =
                    new MySqlConnection(connectionBuilder.ConnectionString);

                await connection.OpenAsync();

                // Password-only sign-in identifies the account by verifying the
                // password against active users in the selected company database.
                // Passwords must be unique within each company database; ambiguous
                // matches are rejected rather than choosing an arbitrary account.
                const string userSql = @"
                    SELECT
                        idx,
                        code,
                        username,
                        description,
                        email,
                        password,
                        group_id,
                        admin,
                        explorer,
                        blocked
                    FROM tblusers
                    ORDER BY idx;";

                int userId = 0;
                string code = "";
                string username = "";
                string description = "";
                string email = "";
                int groupId = 0;
                bool admin = false;
                bool explorer = false;
                bool matchedBlockedUser = false;
                int activePasswordMatches = 0;

                await using (var command = new MySqlCommand(userSql, connection))
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string encryptedPassword =
                            reader["password"]?.ToString() ?? string.Empty;

                        if (!_passwordDecryptor.Verify(
                            encryptedPassword, request.Password))
                        {
                            continue;
                        }

                        int blocked = Convert.ToInt32(reader["blocked"]);
                        if (blocked != 0)
                        {
                            matchedBlockedUser = true;
                            continue;
                        }

                        activePasswordMatches++;

                        // Capture the first match, but continue scanning to detect
                        // duplicate passwords before authenticating.
                        if (activePasswordMatches == 1)
                        {
                            userId = Convert.ToInt32(reader["idx"]);
                            code = reader["code"]?.ToString() ?? "";
                            username = reader["username"]?.ToString() ?? "";
                            description = reader["description"]?.ToString() ?? "";
                            email = reader["email"]?.ToString() ?? "";
                            groupId = Convert.ToInt32(reader["group_id"]);
                            admin = Convert.ToInt32(reader["admin"]) == 1;
                            explorer = Convert.ToInt32(reader["explorer"]) == 1;
                        }
                    }
                }

                if (activePasswordMatches > 1)
                {
                    _logger.LogWarning(
                        "Password-only login rejected because multiple active users share a password in company database {CompanyDatabase}.",
                        companyDatabase);

                    return Unauthorized(new LoginResponse
                    {
                        Success = false,
                        Message = "This password is assigned to more than one active user in this company. Please contact your system administrator."
                    });
                }

                if (activePasswordMatches == 0)
                {
                    if (matchedBlockedUser)
                    {
                        return StatusCode(StatusCodes.Status403Forbidden,
                            new LoginResponse
                            {
                                Success = false,
                                Message = "This user account is blocked."
                            });
                    }

                    return InvalidCredentials();
                }

                // Retrieve the matched user's permission group.
                const string groupSql = @"
                    SELECT *
                    FROM tblusergroups
                    WHERE code = @GroupId
                    LIMIT 1;";

                var permissions = new Dictionary<string, int>();
                string groupName = "";

                await using (var command = new MySqlCommand(groupSql, connection))
                {
                    command.Parameters.AddWithValue("@GroupId", groupId);

                    await using var reader = await command.ExecuteReaderAsync();

                    if (!await reader.ReadAsync())
                    {
                        return StatusCode(StatusCodes.Status403Forbidden,
                            new LoginResponse
                            {
                                Success = false,
                                Message = "The user's permission group could not be found."
                            });
                    }

                    groupName = reader["name"]?.ToString() ?? "";

                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        string columnName = reader.GetName(i);

                        if (columnName.Equals("ID", StringComparison.OrdinalIgnoreCase) ||
                            columnName.Equals("code", StringComparison.OrdinalIgnoreCase) ||
                            columnName.Equals("name", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        object value = reader.GetValue(i);
                        if (value == DBNull.Value)
                            continue;

                        if (int.TryParse(value.ToString(), out int permission))
                            permissions[columnName] = permission;
                    }
                }

                var user = new UserLoginInfo
                {
                    Id = userId,
                    Code = code,
                    Username = username,
                    Description = description,
                    Email = email,
                    GroupId = groupId,
                    GroupName = groupName,
                    Admin = admin,
                    Explorer = explorer
                };

                if (licensedPosCompany is { } companyId &&
                    !await HttpContext.RequestServices.GetRequiredService<CompanyLicensingStore>()
                        .HasActiveAssignmentAsync(companyId, username, HttpContext.RequestAborted))
                    return StatusCode(403, new { success = false, message = "This POS user has no active company assignment." });
                var posScope = await HttpContext.RequestServices.GetRequiredService<OperationalCompanySessions>()
                    .ValidatePosAsync(registryCompany, username, Convert.ToUInt64(user.Id), request.StoreNumber, HttpContext.RequestAborted);
                if (posScope is null || !System.Text.RegularExpressions.Regex.IsMatch(request.TillNumber ?? "", @"\A[A-Za-z0-9_-]{1,16}\z"))
                    return StatusCode(403, new { success = false, message = "POS store assignment or till configuration is invalid." });
                string token = GenerateJwtToken(user, licensedPosCompany, request.StoreNumber, request.TillNumber);

                _logger.LogInformation(
                    "Password-only login successful for user {UserId} in company database {CompanyDatabase}.",
                    userId, companyDatabase);

                return Ok(new LoginResponse
                {
                    Success = true,
                    Message = "Login successful.",
                    Token = token,
                    User = user,
                    Permissions = permissions
                });
            }
            catch (MySqlException ex)
            {
                _logger.LogError(ex,
                    "Login database error for company {CompanyDatabase}. Number: {ErrorNumber}, Message: {ErrorMessage}",
                    companyDatabase, ex.Number, ex.Message);

                return StatusCode(500, new LoginResponse
                {
                    Success = false,
                    Message = "Unable to access the selected company database. Check the database name and connection settings."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Unexpected error during BackOffice password-only login for company {CompanyDatabase}.",
                    companyDatabase);

                return StatusCode(500, new LoginResponse
                {
                    Success = false,
                    Message = "Internal authentication error. Check API logs."
                });
            }
        }

        [HttpPost("manager-authorise")]
        public async Task<IActionResult> ManagerAuthorise(
            [FromBody] ManagerAuthoriseRequest request)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Password) ||
                string.IsNullOrWhiteSpace(request.Permission))
            {
                return BadRequest(new
                {
                    success = false,
                    authorised = false,
                    message = "Manager password and permission are required."
                });
            }

            // Only allow known POS permission columns. The validated permission
            // is the only dynamic SQL identifier used below.
            var posPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "POSCashSales", "POSCardSales", "POSAccountSales", "POSPayout",
                "POSRefundTaxShift", "POSLineDiscount", "POSSalesDiscount",
                "POSPriceOverRide", "POSSelectPrice", "POSCashWithdrawal",
                "POSAccessCashup", "POSShowCashupTotals", "POSVoidLine",
                "POSVoidSale", "POSOpenDrawer", "POSTogglePrinter",
                "POSReprintDocument", "POSAllowSaveSale", "POSExitPOS",
                "POSSplitTender", "POSAllowPriceChange", "POSAllowNegativeStock",
                "POSCreditNote", "POSReprintInvoice", "POSCopyInvoice"
            };

            string permission = request.Permission.Trim();
            if (!posPermissions.Contains(permission))
            {
                return BadRequest(new
                {
                    success = false,
                    authorised = false,
                    message = "The requested POS permission is not recognised."
                });
            }

            string companyDatabase = Request.Headers["X-Company"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(companyDatabase) ||
                !System.Text.RegularExpressions.Regex.IsMatch(
                    companyDatabase, @"^[A-Za-z0-9_]{1,64}$"))
            {
                return BadRequest(new
                {
                    success = false,
                    authorised = false,
                    message = "A valid company database must be selected."
                });
            }

            try
            {
                var connectionBuilder = CentralAuthStore.ReadInstallationConnection(_configuration);
                connectionBuilder.Database = companyDatabase;
                if (await ResolvePrimaryPosCompanyAsync(connectionBuilder) is null)
                    return StatusCode(403, new { success = false, authorised = false, message = "The company is not registered and active." });

                await using var connection = new MySqlConnection(connectionBuilder.ConnectionString);
                await connection.OpenAsync();

                // Password-only approval: find active manager accounts whose own
                // permission group grants this exact permission, then verify the
                // supplied password against those accounts. No username is needed.
                string managerSql = $@"
                    SELECT
                        u.idx,
                        u.username,
                        u.description,
                        u.password
                    FROM tblusers u
                    INNER JOIN tblusergroups g ON g.ID = u.group_id
                    WHERE u.explorer = 1
                      AND u.blocked = 0
                      AND COALESCE(g.`{permission}`, 0) = 1;";

                int managerId = 0;
                string managerUsername = string.Empty;
                string managerDescription = string.Empty;
                bool authorisedManagerFound = false;

                await using (var command = new MySqlCommand(managerSql, connection))
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string encryptedPassword = reader["password"]?.ToString() ?? string.Empty;
                        if (!_passwordDecryptor.Verify(encryptedPassword, request.Password))
                            continue;

                        managerId = Convert.ToInt32(reader["idx"]);
                        managerUsername = reader["username"]?.ToString() ?? string.Empty;
                        managerDescription = reader["description"]?.ToString() ?? string.Empty;
                        authorisedManagerFound = true;
                        break;
                    }
                }

                if (!authorisedManagerFound)
                {
                    return Unauthorized(new
                    {
                        success = false,
                        authorised = false,
                        message = "Invalid manager password or the manager is not authorised for this action."
                    });
                }

                _logger.LogInformation(
                    "Manager {ManagerId} ({ManagerUsername}) authorised temporary POS permission {Permission} using password-only approval.",
                    managerId, managerUsername, permission);

                return Ok(new
                {
                    success = true,
                    authorised = true,
                    message = "Manager authorised successfully.",
                    manager = managerDescription,
                    permission = permission
                });
            }
            catch (MySqlException ex)
            {
                _logger.LogError(ex,
                    "Database error during manager POS authorisation. Number: {ErrorNumber}",
                    ex.Number);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    authorised = false,
                    message = "Unable to verify manager authorisation."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Unexpected error during manager POS authorisation.");

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    authorised = false,
                    message = "An unexpected error occurred while verifying manager authorisation."
                });
            }
        }

        private IActionResult InvalidCredentials()
        {
            return Unauthorized(new LoginResponse
            {
                Success = false,
                Message = "Invalid password."
            });
        }

        private async Task<AssignmentCompany?> ResolvePrimaryPosCompanyAsync(MySqlConnectionStringBuilder connection)
        {
            var registry = HttpContext.RequestServices.GetService<CompanyRegistry>();
            return registry is { UsesPrimaryAccount: true } && connection.Port <= 65535
                ? await registry.FindActiveTargetAsync(connection.Server, (int)connection.Port, connection.Database, HttpContext.RequestAborted)
                : null;
        }

        private string GenerateJwtToken(UserLoginInfo user, ulong? licensedPosCompany, string store, string till)
        {
            string secret = _configuration["Jwt:Key"]
                ?? throw new InvalidOperationException(
                    "JWT signing key is missing.");

            string issuer = _configuration["Jwt:Issuer"]!;
            string audience = _configuration["Jwt:Audience"]!;

            if (Encoding.UTF8.GetByteCount(secret) < 32)
            {
                throw new InvalidOperationException(
                    "JWT signing key must be at least 32 bytes.");
            }

            int expiryMinutes = int.TryParse(
                _configuration["Jwt:ExpiryMinutes"],
                out int minutes) ? minutes : 480;

            var claims = new List<Claim>
            {
                new Claim(JwtRegisteredClaimNames.Sub,
                    user.Id.ToString()),

                new Claim(JwtRegisteredClaimNames.UniqueName,
                    user.Username),

                new Claim("groupId",
                    user.GroupId.ToString()),

                new Claim("admin",
                    user.Admin ? "1" : "0"),

                new Claim("explorer",
                    user.Explorer ? "1" : "0")
            };

            if (licensedPosCompany is { } companyId)
                claims.Add(new Claim(CompanyLicensingPolicy.PosCompanyClaim,
                    companyId.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            claims.Add(new Claim("bo_pos_terminal", "1"));
            claims.Add(new Claim("bo_pos_store", store));
            claims.Add(new Claim("bo_pos_till", till));
            var key = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(secret));

            var credentials = new SigningCredentials(
                key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: DateTime.UtcNow.AddMinutes(expiryMinutes),
                signingCredentials: credentials);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}