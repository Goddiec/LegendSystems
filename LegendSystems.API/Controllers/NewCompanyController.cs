using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using MySqlConnector;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/company")]
    public sealed class NewCompanyController : ControllerBase
    {
        private readonly ILogger<NewCompanyController> _logger;
        private readonly IConfiguration _configuration;

        public NewCompanyController(ILogger<NewCompanyController> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
        }

        // Confirms that the LegendSystems.API endpoint is reachable.
        [HttpGet("test-api")]
        public IActionResult TestApiConnection()
        {
            return Ok(new
            {
                success = true,
                message = "LegendSystems.API connection successful.",
                serverTime = DateTime.UtcNow
            });
        }

        // Tests MySQL authentication and network connectivity without creating a database.
        [HttpPost("test-connection")]
        public IActionResult TestDatabaseConnection([FromBody] TestDatabaseConnectionRequestDto request)
        {
            return StatusCode(403, new { success = false, message = "Legacy company provisioning is disabled. Use Platform Administration." });
        }

        private async Task<IActionResult> TestDatabaseConnectionCore(TestDatabaseConnectionRequestDto request)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Server) ||
                string.IsNullOrWhiteSpace(request.User) ||
                request.Port <= 0 || request.Port > 65535)
            {
                return BadRequest(new { success = false, message = "Enter a valid MySQL server, username and port." });
            }

            try
            {
                var builder = new MySqlConnectionStringBuilder
                {
                    Server = request.Server.Trim(),
                    UserID = request.User.Trim(),
                    Password = request.Password ?? string.Empty,
                    Port = (uint)request.Port,
                    ConnectionTimeout = 10,
                    DefaultCommandTimeout = 10
                };

                await using var connection = new MySqlConnection(builder.ConnectionString);
                await connection.OpenAsync();

                await using var command = new MySqlCommand("SELECT 1;", connection);
                await command.ExecuteScalarAsync();

                return Ok(new
                {
                    success = true,
                    message = "MySQL connection successful. The server accepted the credentials.",
                    server = request.Server,
                    port = request.Port
                });
            }
            catch (MySqlException ex)
            {
                _logger.LogWarning(ex, "MySQL connection test failed for server {Server}", request.Server);
                return StatusCode(400, new
                {
                    success = false,
                    message = "Could not connect to MySQL. Check the host, port, username, password and server permissions.",
                    detail = ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during MySQL connection test");
                return StatusCode(500, new { success = false, message = "An unexpected error occurred while testing the MySQL connection.", detail = ex.Message });
            }
        }

        [HttpPost("create")]
        public IActionResult CreateCompany([FromBody] CreateCompanyRequestDto request)
        {
            return StatusCode(403, new { success = false, message = "Legacy company provisioning is disabled. Use Platform Administration." });
        }

        private IActionResult CreateCompanyCore(CreateCompanyRequestDto request)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "Company details are required." });

            if (string.IsNullOrWhiteSpace(request.Server) ||
                string.IsNullOrWhiteSpace(request.User) ||
                string.IsNullOrWhiteSpace(request.DatabaseName) ||
                request.Port <= 0)
                return BadRequest(new { success = false, message = "Server, user, database name and a valid port are required." });

            if (!System.Text.RegularExpressions.Regex.IsMatch(request.DatabaseName, @"^[A-Za-z0-9_]+$"))
                return BadRequest(new { success = false, message = "Database name may contain only letters, numbers and underscores." });

            if (CompanyProgressStore.Store.ContainsKey(request.DatabaseName))
                return Conflict(new { success = false, message = "A company creation job already exists for this database name." });

            CompanyProgressStore.Store[request.DatabaseName] = new ProgressDto
            {
                Step = 0,
                Total = 0,
                Status = "Queued",
                Message = "Company creation queued.",
                Completed = false
            };

            _ = Task.Run(() => CreateCompanyInternal(request));
            return Accepted(new { success = true, company = request.DatabaseName, message = "Company creation started." });
        }

        [HttpGet("progress/{company}")]
        public IActionResult GetProgress(string company)
        {
            return StatusCode(403, new { success = false, message = "Legacy company provisioning is disabled. Use Platform Administration." });
        }

        private IActionResult GetProgressCore(string company)
        {
            if (CompanyProgressStore.Store.TryGetValue(company, out var progress))
                return Ok(progress);

            return NotFound(new { success = false, message = "Company creation job was not found." });
        }

        private async Task CreateCompanyInternal(CreateCompanyRequestDto request)
        {
            var key = request.DatabaseName;
            var currentOperation = "Starting company database creation";

            try
            {
                var rootBuilder = new MySqlConnectionStringBuilder
                {
                    Server = request.Server,
                    UserID = request.User,
                    Password = request.Password ?? string.Empty,
                    Port = (uint)request.Port,
                    ConnectionTimeout = 30,
                    DefaultCommandTimeout = 300,
                    // GetScripts() contains MySQL session variables such as @col_exists and @sql.
                    // MySqlConnector requires this option to allow those variables in SQL scripts.
                    AllowUserVariables = true
                };
                var databaseBuilder = new MySqlConnectionStringBuilder(rootBuilder.ConnectionString)
                {
                    Database = request.DatabaseName
                };

                var baseScripts = GetInitialSchemaScripts();
                var migrationScripts = GetScripts();

                // GetInitialSchemaScripts() already contains the initial default
                // data statements at its end. Do not execute the duplicate seed-script method
                // as well, because it is an exact duplicate of those same 17 scripts.
                var total = 1 + baseScripts.Count + migrationScripts.Count;
                var step = 0;

                UpdateProgress(key, step, total, "Connecting to MySQL server...", "Running");

                await using (var rootConnection = new MySqlConnection(rootBuilder.ConnectionString))
                {
                    currentOperation = "Connecting to the MySQL server";
                    await rootConnection.OpenAsync();

                    step++;
                    currentOperation = "Creating company database";
                    UpdateProgress(key, step, total, currentOperation + "...", "Running");

                    var databaseName = request.DatabaseName.Replace("`", "``");
                    await using var createDatabase = new MySqlCommand(
                        $"CREATE DATABASE IF NOT EXISTS `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;",
                        rootConnection);
                    createDatabase.CommandTimeout = 300;
                    await createDatabase.ExecuteNonQueryAsync();
                }

                await using (var connection = new MySqlConnection(databaseBuilder.ConnectionString))
                {
                    currentOperation = "Opening the new company database";
                    await connection.OpenAsync();

                    // IMPORTANT: The legacy scripts create some child tables before
                    // their referenced parent tables (for example, item). Disable
                    // foreign-key checks on THIS SAME connection while building the
                    // schema. MySQL DDL is still executed normally and FK constraints
                    // are retained; checks are restored before seed/data scripts run.
                    await using (var disableForeignKeyChecks = new MySqlCommand(
                        "SET FOREIGN_KEY_CHECKS = 0;", connection))
                    {
                        await disableForeignKeyChecks.ExecuteNonQueryAsync();
                    }

                    // Apply IF NOT EXISTS to base schema CREATE TABLE statements too.
                    // This allows a retry when a previous attempt created some tables
                    // before failing on a later script.
                    var baseIndex = 0;
                    foreach (var sql in baseScripts)
                    {
                        baseIndex++;
                        step++;
                        currentOperation = $"Creating base schema table/script {baseIndex} of {baseScripts.Count}";
                        UpdateProgress(key, step, total, currentOperation + "...", "Running");
                        await ExecuteScriptAsync(connection, MakeCreateTableIfNotExists(sql));
                    }

                    // The legacy default-data SQL has no UNIQUE constraint on
                    // tblusers.code or tblusergroups.code. Clean duplicate seed rows
                    // by their logical code, retaining the first generated record.
                    // This also makes a retry against a partially-created database safe.
                    currentOperation = "Checking default user and permission groups";
                    UpdateProgress(key, step, total, currentOperation + "...", "Running");
                    await EnsureSingleDefaultUserAndGroupRowsAsync(connection);

                    // Ensure columns required by early views exist before migrations
                    // create those views. The legacy script that adds tblrental.country
                    // appears later than a view that already selects this column.
                    // This preflight is idempotent and leaves the original migration
                    // in place; its later duplicate-column result is handled by
                    // ExecuteScriptAsync (MySQL error 1060).
                    await EnsureColumnExistsAsync(
                        connection,
                        "tblrental",
                        "country",
                        "VARCHAR(45) NULL AFTER `Type`");

                    // Apply every SQL statement from GetScripts().
                    var migrationIndex = 0;
                    foreach (var sql in migrationScripts)
                    {
                        migrationIndex++;
                        step++;
                        currentOperation = $"Applying database setup script {migrationIndex} of {migrationScripts.Count}";
                        UpdateProgress(key, step, total, currentOperation + "...", "Running");
                        await ExecuteScriptAsync(connection, MakeCreateTableIfNotExists(sql));
                    }

                    await new LegendSystems.API.Database.Migrations.V081_AddPersonalization().UpAsync(connection);
                    await new LegendSystems.API.Database.Migrations.V082_CreateProcurementDrafts().UpAsync(connection);
                    await new LegendSystems.API.Database.Migrations.V083_CreateIntelligenceHistory().UpAsync(connection);

                    // Schema creation is complete. Restore FK enforcement before
                    // inserting default company data.
                    await using (var enableForeignKeyChecks = new MySqlCommand(
                        "SET FOREIGN_KEY_CHECKS = 1;", connection))
                    {
                        await enableForeignKeyChecks.ExecuteNonQueryAsync();
                    }

                    // Default company data was inserted once by the initial schema
                    // scripts above. The duplicated seed-script pass has intentionally
                    // been removed to prevent duplicate users and permission groups.

                }

                UpdateProgress(
                    key,
                    total,
                    total,
                    "Company database created successfully. Complete the company setup to configure its details and administrator account.",
                    "Completed");
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Company creation failed for database {DatabaseName} during {Operation}",
                    key,
                    currentOperation);

                CompanyProgressStore.Store[key] = new ProgressDto
                {
                    Step = 0,
                    Total = 0,
                    Status = "Failed",
                    Message = $"{currentOperation} failed: {ex.Message}",
                    Completed = false
                };
            }
        }

        private static async Task EnsureSingleDefaultUserAndGroupRowsAsync(MySqlConnection connection)
        {
            // tblusers.code is the legacy user identifier. The table's primary key
            // is idx, so repeated seed INSERTs can otherwise create duplicate codes.
            await using (var usersCommand = new MySqlCommand(@"
                DELETE duplicate_row
                FROM tblusers AS duplicate_row
                INNER JOIN tblusers AS keep_row
                    ON duplicate_row.code = keep_row.code
                   AND duplicate_row.idx > keep_row.idx
                WHERE duplicate_row.code IS NOT NULL
                  AND duplicate_row.code <> '';", connection))
            {
                await usersCommand.ExecuteNonQueryAsync();
            }

            // tblusergroups.ID is its primary key; code identifies the permission
            // group. Keep the first row for each group code.
            await using (var groupsCommand = new MySqlCommand(@"
                DELETE duplicate_row
                FROM tblusergroups AS duplicate_row
                INNER JOIN tblusergroups AS keep_row
                    ON duplicate_row.code = keep_row.code
                   AND duplicate_row.ID > keep_row.ID
                WHERE duplicate_row.code IS NOT NULL;", connection))
            {
                await groupsCommand.ExecuteNonQueryAsync();
            }
        }

        private static string MakeSeedInsertsIdempotent(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return sql;

            // This transformation is applied ONLY to the duplicate seed-script method.
            // It makes default-data seeding safe to retry after a partial run:
            // rows that already exist under a PRIMARY/UNIQUE key are skipped,
            // while the remaining INSERT statements in the batch still execute.
            return System.Text.RegularExpressions.Regex.Replace(
                sql,
                @"\bINSERT\s+INTO\b",
                "INSERT IGNORE INTO",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        internal static string MakeCreateTableIfNotExists(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return sql;

            // GetScripts() and the original base schema contain CREATE TABLE
            // statements without IF NOT EXISTS. Make table creation safe to retry
            // after a partially completed company-creation attempt.
            // Do not anchor to the beginning because some scripts contain leading
            // whitespace or line breaks.
            return System.Text.RegularExpressions.Regex.Replace(
                sql,
                @"\bCREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS\b)",
                "CREATE TABLE IF NOT EXISTS ",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        internal static async Task EnsureColumnExistsAsync(
            MySqlConnection connection,
            string tableName,
            string columnName,
            string columnDefinition)
        {
            // Table/column names and definition are internal constants supplied by
            // this controller, not user input.
            await using var checkCommand = new MySqlCommand(
                @"SELECT COUNT(*)
                  FROM INFORMATION_SCHEMA.COLUMNS
                  WHERE TABLE_SCHEMA = DATABASE()
                    AND TABLE_NAME = @tableName
                    AND COLUMN_NAME = @columnName;",
                connection);

            checkCommand.Parameters.AddWithValue("@tableName", tableName);
            checkCommand.Parameters.AddWithValue("@columnName", columnName);

            var exists = Convert.ToInt32(await checkCommand.ExecuteScalarAsync()) > 0;
            if (exists)
                return;

            var safeTableName = tableName.Replace("`", "``");
            var safeColumnName = columnName.Replace("`", "``");

            await using var addColumnCommand = new MySqlCommand(
                $"ALTER TABLE `{safeTableName}` ADD COLUMN `{safeColumnName}` {columnDefinition};",
                connection)
            {
                CommandTimeout = 300
            };

            await addColumnCommand.ExecuteNonQueryAsync();
        }

        private static async Task ExecuteScriptAsync(MySqlConnection connection, string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return;

            var currentSql = sql;

            // Some legacy ALTER TABLE scripts add several indexes in one statement.
            // A retry can encounter an index that already exists in the base schema.
            // Remove only that already-existing ADD INDEX clause, then retry the
            // remaining ALTER TABLE clauses so the other indexes are still created.
            while (true)
            {
                try
                {
                    await using var command = new MySqlCommand(currentSql, connection)
                    {
                        CommandTimeout = 300
                    };

                    await command.ExecuteNonQueryAsync();
                    return;
                }
                catch (MySqlException ex) when (ex.Number == 1060)
                {
                    // MySQL error 1060: Duplicate column name.
                    // The legacy base schema already contains some columns that are
                    // also added by later migration scripts. Treat this migration as
                    // already applied so company creation/retries can continue.
                    return;
                }
                catch (MySqlException ex) when (ex.Number == 1061)
                {
                    // MySQL error 1061: Duplicate key/index name.
                    // Only handle this when the failing SQL is an ALTER TABLE with
                    // an ADD INDEX/KEY clause and MySQL identifies the duplicate name.
                    var duplicateNameMatch = System.Text.RegularExpressions.Regex.Match(
                        ex.Message,
                        @"Duplicate\s+key\s+name\s+'(?<name>[^']+)'",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    if (!duplicateNameMatch.Success ||
                        currentSql.IndexOf("ALTER TABLE", StringComparison.OrdinalIgnoreCase) < 0 ||
                        (currentSql.IndexOf("ADD INDEX", StringComparison.OrdinalIgnoreCase) < 0 &&
                         currentSql.IndexOf("ADD UNIQUE INDEX", StringComparison.OrdinalIgnoreCase) < 0 &&
                         currentSql.IndexOf("ADD KEY", StringComparison.OrdinalIgnoreCase) < 0 &&
                         currentSql.IndexOf("ADD UNIQUE KEY", StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        throw;
                    }

                    var duplicateIndexName = duplicateNameMatch.Groups["name"].Value;
                    var alterIndex = currentSql.IndexOf("ALTER TABLE", StringComparison.OrdinalIgnoreCase);
                    var addIndex = currentSql.IndexOf(" ADD ", alterIndex, StringComparison.OrdinalIgnoreCase);

                    if (addIndex < 0)
                        throw;

                    var prefix = currentSql.Substring(0, addIndex);
                    var clausesText = currentSql.Substring(addIndex + 5);
                    var clauses = System.Text.RegularExpressions.Regex.Split(
                        clausesText,
                        @",\s*ADD\s+",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    var removed = false;
                    var remainingClauses = new List<string>();

                    foreach (var clause in clauses)
                    {
                        var trimmedClause = clause.TrimStart();

                        // Match the exact index name reported by MySQL instead
                        // of relying on quote-sensitive parsing of backticks.
                        // Each clause is already separated at ", ADD", so only
                        // the duplicate index definition is removed.
                        var isIndexClause =
                            trimmedClause.StartsWith("INDEX ", StringComparison.OrdinalIgnoreCase) ||
                            trimmedClause.StartsWith("UNIQUE INDEX ", StringComparison.OrdinalIgnoreCase) ||
                            trimmedClause.StartsWith("KEY ", StringComparison.OrdinalIgnoreCase) ||
                            trimmedClause.StartsWith("UNIQUE KEY ", StringComparison.OrdinalIgnoreCase);

                        if (!removed &&
                            isIndexClause &&
                            trimmedClause.IndexOf(duplicateIndexName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            removed = true;
                            continue;
                        }

                        remainingClauses.Add(clause);
                    }

                    if (!removed)
                        throw;

                    // If the duplicate was the only ADD INDEX clause, the index
                    // already exists and there is nothing else to execute.
                    if (remainingClauses.Count == 0)
                        return;

                    currentSql = prefix + " ADD " + string.Join(", ADD ", remainingClauses);
                    // Loop and execute the remaining ALTER TABLE clauses. If another
                    // index already exists, MySQL will identify it and this process
                    // will remove only that individual clause as well.
                }
                catch (MySqlException ex) when (
                    ex.Number == 1091 &&
                    currentSql.IndexOf("DROP PRIMARY KEY", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // If the PRIMARY KEY is already absent, remove only that optional
                    // clause and retry the rest of the ALTER TABLE statement.
                    var retrySql = System.Text.RegularExpressions.Regex.Replace(
                        currentSql,
                        @",\s*DROP\s+PRIMARY\s+KEY\b",
                        string.Empty,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    if (string.Equals(retrySql, currentSql, StringComparison.Ordinal))
                        throw;

                    currentSql = retrySql;
                }
                catch (MySqlException ex) when (
                    ex.Number == 1091 &&
                    (
                        currentSql.IndexOf("DROP INDEX", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        currentSql.IndexOf("DROP KEY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        currentSql.IndexOf("DROP COLUMN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        currentSql.IndexOf("DROP PRIMARY KEY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        currentSql.IndexOf("DROP FOREIGN KEY", StringComparison.OrdinalIgnoreCase) >= 0
                    ))
                {
                    // An optional DROP target is already absent. Treat this explicit
                    // legacy DROP migration as already applied; other errors surface.
                    return;
                }
            }
        }

        private static void UpdateProgress(string key, int step, int total, string message, string status)
        {
            CompanyProgressStore.Store[key] = new ProgressDto
            {
                Step = step,
                Total = total,
                Message = message,
                Status = status,
                Completed = string.Equals(status, "Completed", StringComparison.OrdinalIgnoreCase)
            };
        }

        [HttpPost("setup-company")]
        public IActionResult SetupCompany([FromBody] SetupCompanyRequestDto request)
        {
            return StatusCode(403, new { success = false, message = "Legacy company provisioning is disabled. Use Platform Administration." });
        }

        private async Task<IActionResult> SetupCompanyCore(SetupCompanyRequestDto request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Server) ||
                string.IsNullOrWhiteSpace(request.User) || string.IsNullOrWhiteSpace(request.DatabaseName))
                return BadRequest(new { success = false, message = "Connection and company details are required." });

            if (string.IsNullOrWhiteSpace(request.CompanyName) ||
                string.IsNullOrWhiteSpace(request.Username) ||
                string.IsNullOrWhiteSpace(request.PasswordUser))
                return BadRequest(new { success = false, message = "Company name, administrator username and administrator password are required." });

            if (request.PeriodNumber < 1 || request.PeriodNumber > 13 || (request.CurrentPeriod is { } current && (current < 1 || current > request.PeriodNumber)))
                return BadRequest(new { success = false, message = "Accounting period number must be between 1 and 13." });

            if (!System.Text.RegularExpressions.Regex.IsMatch(request.DatabaseName, @"^[A-Za-z0-9_]+$"))
                return BadRequest(new { success = false, message = "Invalid database name." });

            var builder = new MySqlConnectionStringBuilder
            {
                Server = request.Server,
                UserID = request.User,
                Password = request.Password ?? string.Empty,
                Port = (uint)request.Port,
                Database = request.DatabaseName,
                ConnectionTimeout = 30,
                DefaultCommandTimeout = 300,
                AllowUserVariables = true
            };

            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            try
            {
                const string insertParameters = @"
                    INSERT INTO tblparameters
                    (CompanyName, Address1, Address2, Address3, Address4, Address5,
                     Info1, Info2, Info3, Info4, Info5)
                    VALUES
                    (@CompanyName, @Address1, @Address2, @Address3, @Address4, @Address5,
                     @Info1, @Info2, @Info3, @Info4, @Info5);";

                await using (var command = new MySqlCommand(insertParameters, connection, (MySqlTransaction)transaction))
                {
                    command.Parameters.AddWithValue("@CompanyName", (object?)request.CompanyName ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Address1", (object?)request.Address1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Address2", (object?)request.Address2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Address3", (object?)request.Address3 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Address4", (object?)request.Address4 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Address5", (object?)request.Address5 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Info1", (object?)request.Info1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Info2", (object?)request.Info2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Info3", (object?)request.Info3 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Info4", (object?)request.Info4 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Info5", (object?)request.Info5 ?? DBNull.Value);
                    await command.ExecuteNonQueryAsync();
                }

                // Keep the default company logo seeded during database creation
                // when the user does not upload a replacement logo.
                if (request.Logo != null && request.Logo.Length > 0)
                {
                    await using var logoCommand = new MySqlCommand(
                        "UPDATE tblparameters SET com_logo=@logo;", connection, (MySqlTransaction)transaction);
                    logoCommand.Parameters.AddWithValue("@logo", request.Logo);
                    await logoCommand.ExecuteNonQueryAsync();
                }

                var encryptedPassword = EncryptString(_configuration["Security:CryptoKey"] ?? throw new InvalidOperationException("Security:CryptoKey is not configured."), request.PasswordUser ?? string.Empty);
                await using (var userCommand = new MySqlCommand(@"
                    UPDATE tblusers
                    SET description='Administrator',
                        username=@username,
                        password=@password,
                        group_id=1
                    WHERE code='001';", connection, (MySqlTransaction)transaction))
                {
                    userCommand.Parameters.AddWithValue("@username", request.Username ?? string.Empty);
                    userCommand.Parameters.AddWithValue("@password", encryptedPassword);
                    await userCommand.ExecuteNonQueryAsync();
                }

                var periodCount = request.PeriodNumber <= 0 ? 12 : request.PeriodNumber;
                if (periodCount < 1 || periodCount > 13)
                    throw new InvalidOperationException("Accounting period number must be between 1 and 13.");

                await LegendSystems.API.Database.CompanyAccounting.ConfigureAsync(connection, (MySqlTransaction)transaction,
                    request.StartDate, periodCount, request.CurrentPeriod ?? periodCount, includeLegacyAdjustmentPeriod: true,
                    HttpContext.RequestAborted);
                await transaction.CommitAsync();
                return Ok(new { success = true, message = "Company setup completed." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Company setup failed for database {DatabaseName}", request.DatabaseName);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        public static string EncryptString(string key, string plainText)
        {
            var iv = new byte[16];
            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(key);
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
            using var memoryStream = new MemoryStream();
            using (var cryptoStream = new CryptoStream(memoryStream, encryptor, CryptoStreamMode.Write))
            using (var writer = new StreamWriter(cryptoStream))
                writer.Write(plainText);
            return Convert.ToBase64String(memoryStream.ToArray());
        }

        internal static List<string> GetInitialSchemaScripts()
        {
            return new List<string>
            {
@"CREATE TABLE `tbl_zra` (`ID` int NOT NULL AUTO_INCREMENT,`invoice_number` varchar(1000) DEFAULT NULL,`customer` varchar(45) DEFAULT NULL,`total` decimal(60,4) DEFAULT '0.0000',`tax` decimal(60,4) DEFAULT '0.0000',`user` varchar(45) DEFAULT NULL,`sale_date` date DEFAULT NULL,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`resultCd` varchar(500) DEFAULT NULL,`resultDt` varchar(500) DEFAULT NULL,`vsdcRcptPbctDate` varchar(500) DEFAULT NULL,`sdcId` varchar(500) DEFAULT NULL,`mrcNo` varchar(500) DEFAULT NULL,`rcptNo` varchar(500) DEFAULT NULL,`rcptSign` varchar(500) DEFAULT NULL,`comment_invoice` varchar(5000) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblaboutus` (`ID` int NOT NULL AUTO_INCREMENT,`Description` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=9 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblactivitylog` (`idx` int NOT NULL AUTO_INCREMENT,`timestamp` datetime DEFAULT NULL,`form` varchar(100) DEFAULT NULL,`activity` longtext,`user` varchar(100) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=16840 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblalternativebarcodes` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`barcode` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblapplications` (`idx` int NOT NULL AUTO_INCREMENT,`application` varchar(45) DEFAULT NULL,`store` varchar(3) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblasset_groups` (`group_id` int NOT NULL,`description` varchar(100) DEFAULT NULL,`fin_acc_num` varchar(50) DEFAULT NULL,`depreciation_rate` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`group_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblasset_register` (`item_code` varchar(50) NOT NULL,`description` varchar(100) DEFAULT NULL,`asset_group` int DEFAULT NULL,`purchase_date` date DEFAULT NULL,`value` decimal(19,2) DEFAULT NULL,`serial_number` varchar(100) DEFAULT NULL,`imei_number` varchar(100) DEFAULT NULL,`depreciation_rate` decimal(19,2) DEFAULT NULL,`depreciated_value` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`item_code`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblassociateditems` (`ID` int NOT NULL AUTO_INCREMENT,`primary_item_code` varchar(45) DEFAULT NULL,`suggested_item_code` varchar(45) DEFAULT NULL,`priority` int DEFAULT '1',`isoptional` int DEFAULT '1',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblattributes` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`size` decimal(10,2) DEFAULT '0.00',`color` varchar(100) DEFAULT '',`weight` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblauto_reports` (`idx` int NOT NULL AUTO_INCREMENT,`report_id` varchar(3) DEFAULT '',`description` varchar(200) DEFAULT '',`send_time` time DEFAULT '20:00:00',`last_sent` datetime DEFAULT '2023-02-22 00:00:00',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblauto_reports_log` (`idx` int NOT NULL AUTO_INCREMENT,`report_id` varchar(45) DEFAULT '',`user_id` varchar(45) DEFAULT '',`send_time` datetime DEFAULT '2023-02-22 00:00:00',`resend` tinyint DEFAULT '0',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbackupparameters` (`ID` int NOT NULL AUTO_INCREMENT,`time` time DEFAULT '08:00:00',`every_hour` int DEFAULT '3600000',`save_path` varchar(5000) DEFAULT '',`database_files` varchar(5000) DEFAULT '',`email` int DEFAULT '0',`hourly` int DEFAULT '0',`server_name` varchar(45) DEFAULT 'localhost',`on_success_email` varchar(1000) DEFAULT '',`on_fail_email` varchar(1000) DEFAULT '',`days_old` int DEFAULT '30',`days_values` varchar(45) DEFAULT '003 - 1 Hr',`auto_backup` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbankaccounts` (`acc_num` varchar(100) NOT NULL,`acc_name` varchar(150) DEFAULT NULL,`branch_name` varchar(100) DEFAULT NULL,`branch_code` varchar(10) DEFAULT NULL,`total` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`acc_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbankrecon` (`idx` int NOT NULL DEFAULT '1',`period` varchar(3) DEFAULT NULL,`recon_date` date DEFAULT NULL,`recontotal` decimal(19,2) DEFAULT NULL,`statement` decimal(19,2) DEFAULT NULL,`cashbook` char(20) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbankrecon_lines` (`idx` int NOT NULL AUTO_INCREMENT,`recon_id` int DEFAULT NULL,`trans_id` int DEFAULT NULL,`reconed` tinyint DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=22 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbankstatements` (`idx` int NOT NULL AUTO_INCREMENT,`acc_num` varchar(100) DEFAULT NULL,`bank_name` varchar(150) DEFAULT NULL,`statement_date` date DEFAULT NULL,`date_from` date DEFAULT NULL,`date_to` date DEFAULT NULL,`period` varchar(3) DEFAULT NULL,`currency` char(3) DEFAULT 'ZAR',`opening_balance` decimal(19,2) DEFAULT '0.00',`closing_balance` decimal(19,2) DEFAULT '0.00',`total_debit` decimal(19,2) DEFAULT '0.00',`total_credit` decimal(19,2) DEFAULT '0.00',`line_count` int DEFAULT '0',`source_file` varchar(255) DEFAULT NULL,`imported` datetime DEFAULT NULL,`user` varchar(100) DEFAULT NULL,PRIMARY KEY (`idx`),KEY `idx_acc_period` (`acc_num`,`period`),KEY `idx_statement_date` (`statement_date`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbankstatement_lines` (`idx` int NOT NULL AUTO_INCREMENT,`statement_id` int DEFAULT NULL,`line_no` int DEFAULT NULL,`trans_date` date DEFAULT NULL,`value_date` date DEFAULT NULL,`ref_no` varchar(100) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,`debit` decimal(19,2) DEFAULT '0.00',`credit` decimal(19,2) DEFAULT '0.00',`balance` decimal(19,2) DEFAULT '0.00',`trans_num` varchar(50) DEFAULT NULL,`reconed` tinyint DEFAULT '0',PRIMARY KEY (`idx`),KEY `idx_statement_line` (`statement_id`,`line_no`),KEY `idx_trans_date` (`trans_date`),KEY `idx_trans_num` (`trans_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbarcodelabels` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(100) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`name` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbarcodeprint` (`ID` int NOT NULL AUTO_INCREMENT,`barcode` varchar(45) DEFAULT NULL,`itemcode` varchar(45) DEFAULT NULL,`qty` decimal(10,2) DEFAULT '1.00',`price` decimal(10,2) DEFAULT '0.00',`type` int DEFAULT '1',`print_item` int DEFAULT '1',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbarcodes` (`ID` int NOT NULL AUTO_INCREMENT,`label_type` varchar(45) DEFAULT NULL,`barcode` varchar(50) DEFAULT NULL,`item_code` varchar(45) DEFAULT NULL,`qty` decimal(10,2) DEFAULT '0.00',`price` decimal(10,2) DEFAULT '0.00',`print` int DEFAULT '0',`special` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbomheader` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(50) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,`description2` varchar(500) DEFAULT NULL,`item_code` varchar(45) DEFAULT NULL,`price_1` decimal(10,2) DEFAULT '0.00',`price_2` decimal(10,2) DEFAULT '0.00',`price_3` decimal(10,2) DEFAULT '0.00',`price_4` decimal(10,2) DEFAULT '0.00',`price_5` decimal(10,2) DEFAULT '0.00',`price_6` decimal(10,2) DEFAULT '0.00',`price_7` decimal(10,2) DEFAULT '0.00',`price_8` decimal(10,2) DEFAULT '0.00',`price_9` decimal(10,2) DEFAULT '0.00',`price_10` decimal(10,2) DEFAULT '0.00',`blocked` int DEFAULT '0',`print_details` int DEFAULT '0',`lock_item` int DEFAULT '0',`update_price` int DEFAULT '0',`store` varchar(3) DEFAULT '001',`labour_cost` decimal(10,2) DEFAULT '0.00',`direct_cost` decimal(10,2) DEFAULT '0.00',`other_cost` decimal(10,2) DEFAULT '0.00',`image` longblob,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbomlines` (`ID` int NOT NULL AUTO_INCREMENT,`bomcode` varchar(45) DEFAULT NULL,`line_num` int DEFAULT NULL,`store` varchar(3) DEFAULT '001',`item_code` varchar(45) DEFAULT NULL,`qty` decimal(10,4) DEFAULT '0.0000',`item_com` varchar(45) DEFAULT NULL,`ratio` decimal(19,2) DEFAULT '1.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbusiness` (`company_name` varchar(200) DEFAULT NULL,`tel_no` varchar(13) DEFAULT NULL,`email` varchar(100) DEFAULT NULL,`vat_no` varchar(50) DEFAULT NULL,`reg_no` varchar(50) DEFAULT NULL,`complex` varchar(100) DEFAULT NULL,`street_addr` varchar(100) DEFAULT NULL,`suburb` varchar(100) DEFAULT NULL,`city` varchar(100) DEFAULT NULL,`province` varchar(100) DEFAULT NULL,`postal_code` varchar(100) DEFAULT NULL,`bank` varchar(100) DEFAULT NULL,`bank_acc_num` varchar(100) DEFAULT NULL,`bank_branch_num` varchar(100) DEFAULT NULL,`vat_perc` decimal(19,2) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbuttonlinks` (`idx` int NOT NULL AUTO_INCREMENT,`LinkCode` int DEFAULT NULL,`LinkNum` int DEFAULT NULL,`Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Color` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',`Type` int DEFAULT NULL,`Markup` decimal(19,2) DEFAULT NULL,`Vat` decimal(19,2) DEFAULT NULL,`Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`UsePrice` int DEFAULT NULL,`Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblbuttons` (`idx` int NOT NULL,`Type` int DEFAULT NULL,`Tender` int DEFAULT NULL,`Caption` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Vat` decimal(19,2) DEFAULT NULL,`Markup` decimal(19,2) DEFAULT NULL,`Color` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',`Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`UsePrice` int DEFAULT NULL,`Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcasegroup_items` (`idx` int NOT NULL AUTO_INCREMENT,`casegroup_id` int DEFAULT NULL,`item_code` varchar(100) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcasegroupspecials` (`id` int NOT NULL,`description` varchar(100) DEFAULT NULL,`type` varchar(100) DEFAULT NULL,`date_from` datetime DEFAULT NULL,`date_to` datetime DEFAULT NULL,`qty_to_buy` decimal(19,2) DEFAULT NULL,`price_per_unit` varchar(45) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcashup` (`ID` int NOT NULL AUTO_INCREMENT,`R5c` decimal(19,2) DEFAULT '0.00',`R2c` decimal(19,2) DEFAULT '0.00',`R1c` decimal(19,2) DEFAULT '0.00',`R10c` decimal(19,2) DEFAULT '0.00',`R20c` decimal(19,2) DEFAULT '0.00',`R50c` decimal(19,2) DEFAULT '0.00',`R1` decimal(19,2) DEFAULT '0.00',`R2` decimal(19,2) DEFAULT '0.00',`R5` decimal(19,2) DEFAULT '0.00',`R10` decimal(19,2) DEFAULT '0.00',`R20` decimal(19,2) DEFAULT '0.00',`R50` decimal(19,2) DEFAULT '0.00',`R100` decimal(19,2) DEFAULT '0.00',`R200` decimal(19,2) DEFAULT '0.00',`R500` decimal(19,2) DEFAULT '0.00',`ReportedCash` decimal(19,2) DEFAULT '0.00',`CountedCash` decimal(19,2) DEFAULT '0.00',`CountedCard` decimal(19,2) DEFAULT '0.00',`CashShort` decimal(19,2) DEFAULT '0.00',`Float` decimal(19,2) DEFAULT '0.00',`OfflineCardCounted` decimal(19,2) DEFAULT '0.00',`CardTotal` decimal(19,2) DEFAULT '0.00',`ZapperTotal` decimal(19,2) DEFAULT '0.00',`OfflineCardTotal` decimal(19,2) DEFAULT '0.00',`ROATotal` decimal(19,2) DEFAULT '0.00',`QRTotal` decimal(19,2) DEFAULT '0.00',`ExtraTotal` decimal(19,2) DEFAULT '0.00',`SnapScanTotal` decimal(19,2) DEFAULT '0.00',`PayoutTotal` decimal(19,2) DEFAULT '0.00',`AccountTotal` decimal(19,2) DEFAULT '0.00',`VoidTotal` decimal(19,2) DEFAULT '0.00',`BankTransfers` decimal(19,2) DEFAULT '0.00',`RefundTotal` decimal(19,2) DEFAULT '0.00',`SafeDropTotal` decimal(19,2) DEFAULT '0.00',`TotalReported` decimal(19,2) DEFAULT '0.00',`VoucherSales` decimal(19,2) DEFAULT '0.00',`TotalCounted` decimal(19,2) DEFAULT '0.00',`BankTotal` decimal(19,2) DEFAULT '0.00',`TotalShort` decimal(19,2) DEFAULT '0.00',`Date` datetime DEFAULT NULL,`Cashier` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`HeadCount` int DEFAULT NULL,`status` int DEFAULT '0',`tillNum` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '001',`FloatAmount` decimal(19,2) DEFAULT '0.00',`IssueFloatDate` date DEFAULT NULL,`IssueFloatTime` time DEFAULT NULL,`Time` time DEFAULT NULL,`CountedEFT` decimal(19,2) DEFAULT '0.00',`CountedVoucher` decimal(19,2) DEFAULT '0.00',`CountedCheque` decimal(19,2) DEFAULT '0.00',`CountedSnapScan` decimal(19,2) DEFAULT '0.00',`CountedZapper` decimal(19,2) DEFAULT '0.00',`CountedExtra` decimal(19,2) DEFAULT '0.00',`CountedFNB` decimal(19,2) DEFAULT '0.00',`CountedPayouts` decimal(19,2) DEFAULT '0.00',`ChequeTotal` decimal(19,2) DEFAULT '0.00',`ShiftStatus` int DEFAULT '0',`TotalVariance` decimal(19,2) DEFAULT '0.00',`store` varchar(45) DEFAULT '001',`CashTotal` decimal(19,2) DEFAULT '0.00',`total_discount` decimal(60,3) DEFAULT '0.000',`total_refund` decimal(60,3) DEFAULT '0.000',`total_account_sales` decimal(60,3) DEFAULT '0.000',`number_of_sales` decimal(60,3) DEFAULT '0.000',`total_sales_cash` decimal(60,3) DEFAULT '0.000',`total_sales_card` decimal(60,3) DEFAULT '0.000',`total_sales_eft` decimal(60,3) DEFAULT '0.000',`total_sales_cheque` decimal(60,3) DEFAULT '0.000',`total_sales_voucher` decimal(60,3) DEFAULT '0.000',`total_pay_cash` decimal(60,3) DEFAULT '0.000',`total_pay_card` decimal(60,3) DEFAULT '0.000',`total_pay_eft` decimal(60,3) DEFAULT '0.000',`total_pay_cheque` decimal(60,3) DEFAULT '0.000',`total_pay_voucher` decimal(60,3) DEFAULT '0.000',`total_payout_cash` decimal(60,3) DEFAULT '0.000',`total_payout_card` decimal(60,3) DEFAULT '0.000',`total_payout_eft` decimal(60,3) DEFAULT '0.000',`total_payout_cheque` decimal(60,3) DEFAULT '0.000',`total_payout_voucher` decimal(60,3) DEFAULT '0.000',`total_lay_cash` decimal(60,3) DEFAULT '0.000',`total_lay_card` decimal(60,3) DEFAULT '0.000',`total_lay_eft` decimal(60,3) DEFAULT '0.000',`total_lay_cheque` decimal(60,3) DEFAULT '0.000',`total_lay_voucher` decimal(60,3) DEFAULT '0.000',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcattypes` (`cat_type` varchar(50) NOT NULL,`cat_type_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`cat_type`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcgic_costings` (`idx` int NOT NULL AUTO_INCREMENT,`gel_value` decimal(19,2) DEFAULT '0.00',`excl_cost` decimal(19,2) DEFAULT '0.00',`cust_category` varchar(245) DEFAULT '',`total_credit_limit` decimal(19,2) DEFAULT '0.00',`dateLoaded` datetime DEFAULT CURRENT_TIMESTAMP,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcharts` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(3) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`chart_link` varchar(2000) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=81 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblchats` (`ID` int NOT NULL AUTO_INCREMENT,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`name` varchar(100) DEFAULT NULL,`email` varchar(100) DEFAULT NULL,`contact` varchar(100) DEFAULT NULL,`query_details` varchar(5000) DEFAULT NULL,`ip_address` varchar(100) DEFAULT NULL,`support_num` varchar(100) DEFAULT NULL,`read` int DEFAULT NULL,`resolved` int DEFAULT NULL,`resolved_by` varchar(100) DEFAULT NULL,`reference` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcombined_special_items` (`idx` int NOT NULL,`group` varchar(45) DEFAULT NULL,`item_code` varchar(100) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`special_id` int DEFAULT NULL,`normal_price` decimal(19,2) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcombined_specials` (`id` int NOT NULL,`description` varchar(100) DEFAULT NULL,`enabled` tinyint DEFAULT NULL,`type` varchar(100) DEFAULT NULL,`from_date` datetime DEFAULT NULL,`to_date` datetime DEFAULT NULL,`special_value` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcommodity_items` (`id` int NOT NULL,`description` varchar(100) DEFAULT NULL,`image` longblob,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcommodity_markets` (`id` int NOT NULL,`description` varchar(100) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcommodity_prices` (`idx` int NOT NULL AUTO_INCREMENT,`commodity_id` int DEFAULT NULL,`market_id` int DEFAULT NULL,`avg_price_unit` decimal(19,2) DEFAULT NULL,`avg_price_kg` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcompanies` (`idx` int NOT NULL,`company_name` varchar(200) DEFAULT NULL,`host` varchar(100) DEFAULT NULL,`db` varchar(100) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`password` varchar(100) DEFAULT NULL,`prefix` varchar(50) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcountries` (`idx` int NOT NULL AUTO_INCREMENT,`country` varchar(145) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=10 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcountry` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(5) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=250 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcrm_auth` (`id` int NOT NULL AUTO_INCREMENT,`username` varchar(45) DEFAULT '',`passsword` varchar(45) DEFAULT '',`store` varchar(3) DEFAULT '001',`crm_used` tinyint DEFAULT '0',PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcrm_schedule` (`idx` int NOT NULL AUTO_INCREMENT,`rep_id` varchar(45) DEFAULT NULL,`client_id` varchar(100) DEFAULT NULL,`appointment_type` varchar(45) DEFAULT NULL,`appointment_datetime` datetime DEFAULT NULL,`appointment_end` datetime DEFAULT NULL,`is_completed` int DEFAULT '0',`missed_reason` varchar(245) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcustomercategories` (`ID` int NOT NULL AUTO_INCREMENT,`cust_cat_code` varchar(10) DEFAULT NULL,`cust_cat_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`),KEY `idx_customercategories_catcode` (`cust_cat_code`))",
                @"CREATE TABLE `tblcustomerprices` (`ID` int NOT NULL AUTO_INCREMENT,`customer` varchar(100) DEFAULT NULL,`item_code` varchar(100) DEFAULT NULL,`expiry_date` date DEFAULT NULL,`qty1` decimal(18,4) DEFAULT '0.0000',`price1` decimal(18,4) DEFAULT '0.0000',`incl_price_1` decimal(18,4) DEFAULT '0.0000',`qty2` decimal(18,4) DEFAULT '0.0000',`price2` decimal(18,4) DEFAULT '0.0000',`incl_price_2` decimal(18,4) DEFAULT '0.0000',`qty3` decimal(18,4) DEFAULT '0.0000',`price3` decimal(18,4) DEFAULT '0.0000',`incl_price_3` decimal(18,4) DEFAULT '0.0000',`Store` varchar(4) DEFAULT '001',`Status` int DEFAULT '0',`qty` decimal(18,4) DEFAULT '0.0000',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=251 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcustomerreceiptdb` (`ID` int NOT NULL AUTO_INCREMENT,`db_name` varchar(500) DEFAULT 'loyal_program',`db_user` varchar(500) DEFAULT 'yanga',`db_pass` varchar(500) DEFAULT 'Yanga@1501',`db_host` varchar(500) DEFAULT '129.232.204.10',`db_port` varchar(500) DEFAULT '3306',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblcustomers` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(100) DEFAULT NULL,`Description` varchar(200) DEFAULT NULL,`Category` varchar(3) DEFAULT '001',`Balance01` decimal(10,2) DEFAULT '0.00',`Balance02` decimal(10,2) DEFAULT '0.00',`Balance03` decimal(10,2) DEFAULT '0.00',`Balance04` decimal(10,2) DEFAULT '0.00',`Balance05` decimal(10,2) DEFAULT '0.00',`Balance06` decimal(10,2) DEFAULT '0.00',`Balance07` decimal(10,2) DEFAULT '0.00',`Balance08` decimal(10,2) DEFAULT '0.00',`Balance09` decimal(10,2) DEFAULT '0.00',`Balance10` decimal(10,2) DEFAULT '0.00',`Balance11` decimal(10,2) DEFAULT '0.00',`Balance12` decimal(10,2) DEFAULT '0.00',`Balance13` decimal(10,2) DEFAULT '0.00',`LastBal01` decimal(10,2) DEFAULT '0.00',`LastBal02` decimal(10,2) DEFAULT '0.00',`LastBal03` decimal(10,2) DEFAULT '0.00',`LastBal04` decimal(10,2) DEFAULT '0.00',`LastBal05` decimal(10,2) DEFAULT '0.00',`LastBal06` decimal(10,2) DEFAULT '0.00',`LastBal07` decimal(10,2) DEFAULT '0.00',`LastBal08` decimal(10,2) DEFAULT '0.00',`LastBal09` decimal(10,2) DEFAULT '0.00',`LastBal10` decimal(10,2) DEFAULT '0.00',`LastBal11` decimal(10,2) DEFAULT '0.00',`LastBal12` decimal(10,2) DEFAULT '0.00',`LastBal13` decimal(10,2) DEFAULT '0.00',`SalesBal01` decimal(10,2) DEFAULT '0.00',`SalesBal02` decimal(10,2) DEFAULT '0.00',`SalesBal03` decimal(10,2) DEFAULT '0.00',`SalesBal04` decimal(10,2) DEFAULT '0.00',`SalesBal05` decimal(10,2) DEFAULT '0.00',`SalesBal06` decimal(10,2) DEFAULT '0.00',`SalesBal07` decimal(10,2) DEFAULT '0.00',`SalesBal08` decimal(10,2) DEFAULT '0.00',`SalesBal09` decimal(10,2) DEFAULT '0.00',`SalesBal10` decimal(10,2) DEFAULT '0.00',`SalesBal11` decimal(10,2) DEFAULT '0.00',`SalesBal12` decimal(10,2) DEFAULT '0.00',`SalesBal13` decimal(10,2) DEFAULT '0.00',`LastSalesBal01` decimal(10,2) DEFAULT '0.00',`LastSalesBal02` decimal(10,2) DEFAULT '0.00',`LastSalesBal03` decimal(10,2) DEFAULT '0.00',`LastSalesBal04` decimal(10,2) DEFAULT '0.00',`LastSalesBal05` decimal(10,2) DEFAULT '0.00',`LastSalesBal06` decimal(10,2) DEFAULT '0.00',`LastSalesBal07` decimal(10,2) DEFAULT '0.00',`LastSalesBal08` decimal(10,2) DEFAULT '0.00',`LastSalesBal09` decimal(10,2) DEFAULT '0.00',`LastSalesBal10` decimal(10,2) DEFAULT '0.00',`LastSalesBal11` decimal(10,2) DEFAULT '0.00',`LastSalesBal12` decimal(10,2) DEFAULT '0.00',`LastSalesBal13` decimal(10,2) DEFAULT '0.00',`Address01` varchar(100) DEFAULT '',`Address02` varchar(50) DEFAULT '',`Address03` varchar(50) DEFAULT '',`Address04` varchar(50) DEFAULT '',`Address05` varchar(50) DEFAULT '',`Address06` varchar(45) DEFAULT '',`Address07` varchar(45) DEFAULT '',`Address08` varchar(45) DEFAULT '',`Address09` varchar(45) DEFAULT '',`PhysicalAddress1` varchar(100) DEFAULT '',`PhysicalAddress2` varchar(100) DEFAULT '',`PhysicalAddress3` varchar(100) DEFAULT '',`PhysicalAddress4` varchar(100) DEFAULT '',`PhysicalAddress5` varchar(100) DEFAULT '',`PhysicalAddress6` varchar(100) DEFAULT '',`PhysicalAddress7` varchar(100) DEFAULT '',`PhysicalAddress8` varchar(100) DEFAULT '',`PhysicalAddress9` varchar(100) DEFAULT '',`TaxCode` varchar(3) DEFAULT '',`DiscountType` varchar(3) DEFAULT '',`Blocked` tinyint DEFAULT '0',`Discount` decimal(10,2) DEFAULT '0.00',`Creditlimit` decimal(10,2) DEFAULT '0.00',`PriceRegime` varchar(3) DEFAULT '001',`Cellphone` varchar(20) DEFAULT '',`Tel` varchar(20) DEFAULT '',`Fax` varchar(20) DEFAULT '',`Email` varchar(500) DEFAULT '',`TaxRef` varchar(20) DEFAULT '',`UserDefined1` varchar(50) DEFAULT '',`UserDefined2` varchar(50) DEFAULT '',`UserDefined3` varchar(50) DEFAULT '',`UserDefined4` varchar(50) DEFAULT '',`UserDefined5` varchar(50) DEFAULT '',`UserDefined6` varchar(50) DEFAULT '',`Freight` enum('Y','N') NOT NULL DEFAULT 'N',`Ship` enum('Y','N') NOT NULL DEFAULT 'N',`UpdatedOn` date DEFAULT '2000-01-01',`CashAccount` int DEFAULT '0',`DocPrint` int DEFAULT '0',`DocContact` varchar(45) DEFAULT ' ',`StatePrint` int DEFAULT '0',`StateContact` varchar(45) DEFAULT ' ',`balance` decimal(65,2) DEFAULT '0.00',`Store` varchar(3) DEFAULT '001',`Posted` int DEFAULT '0',`notes` varchar(5000) DEFAULT '',`SalesRep` varchar(45) DEFAULT '',`Incl` int DEFAULT '0',`Status` int DEFAULT '0',`EmailDoc` enum('Y','N') DEFAULT 'N',`discount_type` varchar(3) DEFAULT '001',`on_hold` int DEFAULT '0',`open_item` int DEFAULT '0',`CustomerName` varchar(60) DEFAULT '',`VatNumber` varchar(545) DEFAULT '',`Birthday` date DEFAULT '1970-01-01',`Title` varchar(45) DEFAULT '',`LayBye` tinyint DEFAULT '0',`RegNumber` varchar(45) DEFAULT '',`OrderNumber` varchar(45) DEFAULT '',`terms` varchar(45) DEFAULT '000',`PhysicalAddress06` varchar(50) DEFAULT '',`PhysicalAddress07` varchar(50) DEFAULT '',`PhysicalAddress08` varchar(50) DEFAULT '',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`approved` int DEFAULT '1',`reference` varchar(50) DEFAULT '',`job_tile` varchar(10) DEFAULT '001',`birth_day` date DEFAULT '2000-01-01',`hide_credit_limit` int DEFAULT '0',`open_balance` decimal(19,2) DEFAULT '0.00',`PromoCode` varchar(3) DEFAULT 'P01',`bale` decimal(19,2) DEFAULT '0.00',`pack` decimal(19,2) DEFAULT '0.00',`supportNr` varchar(45) DEFAULT '',`last_sale_date` date DEFAULT '2000-01-01',`category_type` varchar(1000) DEFAULT 'Contractor',`paidto` date DEFAULT '2000-01-01',`enabled` tinyint DEFAULT '0',`supportpackage` varchar(245) DEFAULT '',`support` tinyint DEFAULT '0',`nrofdevices` varchar(45) DEFAULT '0',`BalanceRateThis01` decimal(60,3) DEFAULT '0.000',`BalanceRateThis02` decimal(60,3) DEFAULT '0.000',`BalanceRateThis03` decimal(60,3) DEFAULT '0.000',`BalanceRateThis04` decimal(60,3) DEFAULT '0.000',`BalanceRateThis05` decimal(60,3) DEFAULT '0.000',`BalanceRateThis06` decimal(60,3) DEFAULT '0.000',`BalanceRateThis07` decimal(60,3) DEFAULT '0.000',`BalanceRateThis08` decimal(60,3) DEFAULT '0.000',`BalanceRateThis09` decimal(60,3) DEFAULT '0.000',`BalanceRateThis10` decimal(60,3) DEFAULT '0.000',`BalanceRateThis11` decimal(60,3) DEFAULT '0.000',`BalanceRateThis12` decimal(60,3) DEFAULT '0.000',`BalanceRateThis13` decimal(60,3) DEFAULT '0.000',`BalanceRateLast01` decimal(60,3) DEFAULT '0.000',`BalanceRateLast02` decimal(60,3) DEFAULT '0.000',`BalanceRateLast03` decimal(60,3) DEFAULT '0.000',`BalanceRateLast04` decimal(60,3) DEFAULT '0.000',`BalanceRateLast05` decimal(60,3) DEFAULT '0.000',`BalanceRateLast06` decimal(60,3) DEFAULT '0.000',`BalanceRateLast07` decimal(60,3) DEFAULT '0.000',`BalanceRateLast08` decimal(60,3) DEFAULT '0.000',`BalanceRateLast09` decimal(60,3) DEFAULT '0.000',`BalanceRateLast10` decimal(60,3) DEFAULT '0.000',`BalanceRateLast11` decimal(60,3) DEFAULT '0.000',`BalanceRateLast12` decimal(60,3) DEFAULT '0.000',`BalanceRateLast13` decimal(60,3) DEFAULT '0.000',`BalanceRate` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis01` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis02` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis03` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis04` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis05` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis06` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis07` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis08` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis09` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis10` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis11` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis12` decimal(60,3) DEFAULT '0.000',`SaleBalanceRateThis13` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast01` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast02` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast03` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast04` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast05` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast06` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast07` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast08` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast09` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast10` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast11` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast12` decimal(60,3) DEFAULT '0.000',`SaleBalanceRatelast13` decimal(60,3) DEFAULT '0.000',`ck_number` varchar(100) DEFAULT '',`first_sale_date` date DEFAULT '2000-01-01',`crm_uid` varchar(45) DEFAULT '',`cgic_fee` decimal(19,2) DEFAULT '0.00',`max_discount` decimal(60,3) DEFAULT '0.000',`first_name` varchar(100) DEFAULT '',`last_name` varchar(100) DEFAULT '',`gender` varchar(45) DEFAULT 'Male',`ethnicity` varchar(100) DEFAULT '',`id_number` varchar(100) DEFAULT '',`employment_status` varchar(100) DEFAULT '',`loyalty_tier` varchar(100) DEFAULT '',`contact_method` varchar(45) DEFAULT 'Email',`card_number` varchar(45) DEFAULT '',`loyaltyID` varchar(45) DEFAULT '',`lpo_number` varchar(100) DEFAULT '',`marketing_lead` tinyint DEFAULT '0',`marketing_code` varchar(45) DEFAULT '001',PRIMARY KEY (`ID`),KEY `idx_name` (`Description`),KEY `idx_customers_code_store` (`Code`,`Store`),KEY `idx_customers_category` (`Category`))",
                @"CREATE TABLE `tblcustomertype` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(1000) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=51 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbldenominators` (`ID` int NOT NULL AUTO_INCREMENT,`num_500` varchar(10) DEFAULT '500',`num_200` varchar(10) DEFAULT '200',`num_100` varchar(10) DEFAULT '100',`num_50` varchar(10) DEFAULT '50',`num_20` varchar(10) DEFAULT '20',`num_10` varchar(10) DEFAULT '10',`num_5` varchar(10) DEFAULT '5',`num_2` varchar(10) DEFAULT '2',`num_1` varchar(10) DEFAULT '1',`num_50c` varchar(10) DEFAULT '50c',`num_20c` varchar(10) DEFAULT '20c',`num_10c` varchar(10) DEFAULT '10c',`num_5c` varchar(10) DEFAULT '5c',`num_2c` varchar(10) DEFAULT '2c',`num_1c` varchar(10) DEFAULT '1c',`value_500` decimal(10,2) DEFAULT '0.00',`value_200` decimal(10,2) DEFAULT '0.00',`value_100` decimal(10,2) DEFAULT '0.00',`value_50` decimal(10,2) DEFAULT '0.00',`value_20` decimal(10,2) DEFAULT '0.00',`value_10` decimal(10,2) DEFAULT '0.00',`value_5` decimal(10,2) DEFAULT '0.00',`value_2` decimal(10,2) DEFAULT '0.00',`value_1` decimal(10,2) DEFAULT '0.00',`value_50c` decimal(10,2) DEFAULT '0.00',`value_20c` decimal(10,2) DEFAULT '0.00',`value_10c` decimal(10,2) DEFAULT '0.00',`value_5c` decimal(10,2) DEFAULT '0.00',`value_2c` decimal(10,2) DEFAULT '0.00',`value_1c` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbldescription` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(5) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=31 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbldrivers` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=199 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblearlypaymentterms` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblemails` (`ID` int NOT NULL AUTO_INCREMENT,`email` varchar(500) DEFAULT '',`smtp` varchar(50) DEFAULT '',`password` varchar(5000) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblentrytype` (`ID` int NOT NULL AUTO_INCREMENT,`Code` text,`Description` text,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=25 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblentrytypecat` (`id` int NOT NULL AUTO_INCREMENT,`code` text,`entry_code` text,`description` text,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblentrytypesub` (`id` int NOT NULL AUTO_INCREMENT,`code` text,`entry_code` text,`cat_code` text,`description` text,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblesldevices` (`idx` int NOT NULL AUTO_INCREMENT,`eslCode` varchar(145) DEFAULT NULL,`eslVersion` varchar(145) DEFAULT NULL,`eslAction` varchar(145) DEFAULT NULL,`eslOnline` varchar(145) DEFAULT NULL,`eslAdvGroup` varchar(145) DEFAULT NULL,`eslErrorCode` varchar(145) DEFAULT NULL,`eslTemplateId` varchar(145) DEFAULT NULL,`eslMasterRssi` varchar(145) DEFAULT NULL,`eslBattery` varchar(145) DEFAULT NULL,`eslProductCode` varchar(145) DEFAULT NULL,`eslCreatedAt` datetime DEFAULT NULL,`eslupdatedAt` datetime DEFAULT NULL,`eslAPCode` varchar(145) DEFAULT NULL,`eslTypeCode` varchar(145) DEFAULT NULL,`eslRefreshedAt` datetime DEFAULT NULL,`eslRetrievedAt` datetime DEFAULT NULL,`store` varchar(3) DEFAULT '001',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbleslsetup` (`idx` int NOT NULL AUTO_INCREMENT,`eslhost` varchar(145) DEFAULT NULL,`apiname` varchar(145) DEFAULT NULL,`apikey` varchar(145) DEFAULT NULL,`eslstorecode` varchar(145) DEFAULT NULL,`store` varchar(3) DEFAULT '001',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblesltemplates` (`idx` int NOT NULL AUTO_INCREMENT,`template_id` int DEFAULT NULL,`esltype_code` varchar(145) DEFAULT NULL,`template_name` varchar(145) DEFAULT NULL,`is_default` tinyint DEFAULT '0',`store` varchar(3) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=27 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbleventlog` (`ID` int NOT NULL AUTO_INCREMENT,`Date` date DEFAULT NULL,`Time` time DEFAULT NULL,`EventName` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblfiles_directory` (`idx` int NOT NULL AUTO_INCREMENT,`store` varchar(45) DEFAULT NULL,`filename` varchar(745) DEFAULT NULL,`expiry_date` date DEFAULT '2025-01-01',`loaded` tinyint DEFAULT '0',`extension` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblfiles_needed` (`idx` int NOT NULL AUTO_INCREMENT,`store` varchar(45) DEFAULT NULL,`filename` varchar(745) DEFAULT NULL,`expires` tinyint DEFAULT '0',`country` varchar(145) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblfinancialaccounts` (`acc_num` varchar(50) NOT NULL,`acc_name` varchar(100) DEFAULT NULL,`cat_code` varchar(50) DEFAULT NULL,`tax_code` int DEFAULT NULL,PRIMARY KEY (`acc_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblfinancialcategories` (`cat_code` varchar(50) NOT NULL,  `cat_description` varchar(100) DEFAULT NULL,  `cat_type` varchar(50) DEFAULT NULL,  `prefix` varchar(3) DEFAULT NULL,  `acc_type` varchar(50) DEFAULT NULL,  PRIMARY KEY (`cat_code`),  KEY `fk_cat_type_idx` (`cat_type`),  CONSTRAINT `fk_cat_type` FOREIGN KEY (`cat_type`) REFERENCES `tblcattypes` (`cat_type`))",
                @"CREATE TABLE `tblforex_history` (`id` int NOT NULL AUTO_INCREMENT,`forex_date` date DEFAULT NULL,`forex_code` varchar(45) DEFAULT NULL,`rate` decimal(19,3) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblglocellelectricity` (`idx` int NOT NULL AUTO_INCREMENT,`request_id` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`reference` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`amount` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`datecreated` datetime DEFAULT NULL,`receiptnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`utility` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`utilityvatnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`processor` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`operator` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`transactiontypeid` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`receiptheading` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`meternumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`onlinemeter` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`supplygroupcode` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`keyrevisionnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`tarrifindex` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`algorithm` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`tokentechnology` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`token` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`type` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`tokendescription` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`resourcetype` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`tokenamount` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`tokentax` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`tariffname` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`tariffdescription` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`steptariffs` varchar(545) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`unitqty` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`unittype` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`unitfree` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`oldsupplygroupcode` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`oldkeyrevisionnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`oldtariffindex` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`newsupplygroupcode` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`newkeyrevisionnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`newtariffindex` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`debtdescription` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`debtamount` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`debttax` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`debtoutstanding` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`debttariffdescriptiom` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`debttaxinvoicenumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`fixedcostdescription` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`fixedcostamount` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`fixedcosttax` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0.00',`fixedcosttariffdescription` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`idnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`name` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`address` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`contactnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`standnumber` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`notes` varchar(1045) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`salenum` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=16 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblglocellsales` (`idx` int NOT NULL AUTO_INCREMENT,`RequestID` varchar(145) DEFAULT NULL,`amount` decimal(19,2) DEFAULT NULL,`datetime` datetime DEFAULT NULL,`productID` varchar(45) DEFAULT NULL,`productAmount` decimal(19,2) DEFAULT NULL,`productName` varchar(145) DEFAULT NULL,`productInstructions` varchar(3445) DEFAULT NULL,`token` varchar(145) DEFAULT NULL,`serialNumber` varchar(145) DEFAULT NULL,`reference` varchar(145) DEFAULT NULL,`saleNum` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblgroups` (`ID` int NOT NULL AUTO_INCREMENT,`store` varchar(3) DEFAULT '001',`code` varchar(5) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`sales` varchar(9) DEFAULT '1000000',`adjustments` varchar(9) DEFAULT '2100000',`cos` varchar(9) DEFAULT '2000000',`inventory` varchar(9) DEFAULT '7700000',`countvar` varchar(9) DEFAULT '2150000',`purvar` varchar(9) DEFAULT '2200000',`cash` varchar(9) DEFAULT '9800000',`voucher` varchar(9) DEFAULT '9800000',`credit_card` varchar(9) DEFAULT '9800000',`debit_ard` varchar(9) DEFAULT '9800000',`cheque` varchar(9) DEFAULT '9800000',`cashup_variance` varchar(9) DEFAULT '9601000',`stock_variance` varchar(9) DEFAULT '0000000',`cash_drop` varchar(50) DEFAULT 'CASH',`discount_account` varchar(9) DEFAULT '9750000',`snap_scan_account` varchar(9) DEFAULT '9800000',`zapper_account` varchar(9) DEFAULT '9800000',`fnbqr_account` varchar(9) DEFAULT '9800000',`uber_eats_account` varchar(9) DEFAULT '9800000',`delivery_pay_account` varchar(9) DEFAULT '9800000',`grn_control` varchar(9) DEFAULT '9100000',`depreciation` varchar(9) DEFAULT '0000000',`customer_control` varchar(9) DEFAULT '8000000',`cus_cashbook` varchar(9) DEFAULT '2700000',`supplier_control` varchar(9) DEFAULT '9000000',`sup_cashbook` varchar(9) DEFAULT '2700000',`tax_control` varchar(9) DEFAULT '9500000',`ibt` varchar(9) DEFAULT '5555000',`status` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=4602 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblgrv` (`grvnum` varchar(10) NOT NULL,`supplier_code` varchar(10) DEFAULT NULL,`invoice_nr` varchar(50) DEFAULT NULL,`order_nr` varchar(50) DEFAULT NULL,`entered_excl` decimal(19,2) DEFAULT NULL,`entered_vat` decimal(19,2) DEFAULT NULL,`entered_incl` decimal(19,2) DEFAULT NULL,`calculated_excl` decimal(19,2) DEFAULT NULL,`calculated_vat` decimal(19,2) DEFAULT NULL,`calculated_incl` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`grv_date` date DEFAULT NULL,`period` varchar(45) DEFAULT NULL,`user` varchar(100) DEFAULT NULL,`processed` tinyint DEFAULT NULL,`cb` tinyint DEFAULT NULL,PRIMARY KEY (`grvnum`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblgrvlines` (`idx` int NOT NULL AUTO_INCREMENT,`grvnum` varchar(10) DEFAULT NULL,`grvlnnum` int DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`exclcost` decimal(19,2) DEFAULT NULL,`inclcost` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`excllinetotal` decimal(19,2) DEFAULT NULL,`incllinetotal` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblhrsetup` (`idx` int NOT NULL AUTO_INCREMENT,`store` varchar(45) DEFAULT '',`gross_salary_from` varchar(45) DEFAULT '',`gross_salary_to` varchar(45) DEFAULT '',`gross_salary_dc` varchar(45) DEFAULT '',`loan_from` varchar(45) DEFAULT '',`loan_to` varchar(45) DEFAULT '',`loan_dc` varchar(45) DEFAULT '',`medical_aid_from` varchar(45) DEFAULT '',`medical_aid_to` varchar(45) DEFAULT '',`medical_aid_dc` varchar(45) DEFAULT '',`iou_from` varchar(45) DEFAULT '',`iou_to` varchar(45) DEFAULT '',`iou_dc` varchar(45) DEFAULT '',`uniform_from` varchar(45) DEFAULT '',`uniform_to` varchar(45) DEFAULT '',`uniform_dc` varchar(45) DEFAULT '',`rental_from` varchar(45) DEFAULT '',`rental_to` varchar(45) DEFAULT '',`rental_dc` varchar(45) DEFAULT '',`union_from` varchar(45) DEFAULT '',`union_to` varchar(45) DEFAULT '',`union_dc` varchar(45) DEFAULT '',`uif_from` varchar(45) DEFAULT '',`uif_to` varchar(45) DEFAULT '',`uif_dc` varchar(45) DEFAULT '',`paye_from` varchar(45) DEFAULT '',`paye_to` varchar(45) DEFAULT '',`paye_dc` varchar(45) DEFAULT '',`total_deductions_from` varchar(45) DEFAULT '',`total_deductions_to` varchar(45) DEFAULT '',`total_deductions_dc` varchar(45) DEFAULT '',`net_salary_from` varchar(45) DEFAULT '',`net_salary_to` varchar(45) DEFAULT '',`net_salary_dc` varchar(45) DEFAULT '',`cc_uif_from` varchar(45) DEFAULT '',`cc_uif_to` varchar(45) DEFAULT '',`cc_uif_dc` varchar(45) DEFAULT '',`cc_sdl_from` varchar(45) DEFAULT '',`cc_sdl_to` varchar(45) DEFAULT '',`cc_sdl_dc` varchar(45) DEFAULT '',`cc_meibc_provident_fund_from` varchar(45) DEFAULT '',`cc_meibc_provident_fund_to` varchar(45) DEFAULT '',`cc_meibc_provident_fund_dc` varchar(45) DEFAULT '',`cc_meibc_levies_from` varchar(45) DEFAULT '',`cc_meibc_levies_to` varchar(45) DEFAULT '',`cc_meibc_levies_dc` varchar(45) DEFAULT '',`cc_meibc_sick_pay_from` varchar(45) DEFAULT '',`cc_meibc_sick_pay_to` varchar(45) DEFAULT '',`cc_meibc_sick_pay_dc` varchar(45) DEFAULT '',`cc_meibc_dispute_resolution_from` varchar(45) DEFAULT '',`cc_meibc_dispute_resolution_to` varchar(45) DEFAULT '',`cc_meibc_dispute_resolution_dc` varchar(45) DEFAULT '',`cc_total_from` varchar(45) DEFAULT '',`cc_total_to` varchar(45) DEFAULT '',`cc_total_dc` varchar(45) DEFAULT '',`total_ctc_from` varchar(45) DEFAULT '',`total_ctc_to` varchar(45) DEFAULT '',`total_ctc_dc` varchar(45) DEFAULT '',`misc_from` varchar(45) DEFAULT '',`misc_to` varchar(45) DEFAULT '',`misc_dc` varchar(45) DEFAULT '',`cellphone_from` varchar(45) DEFAULT '',`cellphone_to` varchar(45) DEFAULT '',`cellphone_dc` varchar(45) DEFAULT '',`subsistance_from` varchar(45) DEFAULT '',`subsistance_to` varchar(45) DEFAULT '',`subsistance_dc` varchar(45) DEFAULT '',`deduct_meibc_pf_from` varchar(45) DEFAULT '',`deduct_meibc_pf_to` varchar(45) DEFAULT '',`deduct_meibc_pf_dc` varchar(45) DEFAULT '',`deduct_meibc_sp_from` varchar(45) DEFAULT '',`deduct_meibc_sp_to` varchar(45) DEFAULT '',`deduct_meibc_sp_dc` varchar(45) DEFAULT '',`deduct_meibc_dr_from` varchar(45) DEFAULT '',`deduct_meibc_dr_to` varchar(45) DEFAULT '',`deduct_meibc_dr_dc` varchar(45) DEFAULT '',`non_taxable_income_from` varchar(45) DEFAULT '',`non_taxable_income_to` varchar(45) DEFAULT '',`non_taxable_income_dc` varchar(45) DEFAULT '',`backpay_from` varchar(45) DEFAULT '',`backpay_to` varchar(45) DEFAULT '',`backpay_dc` varchar(45) DEFAULT '',`bargaining_council_from` varchar(45) DEFAULT '',`bargaining_council_to` varchar(45) DEFAULT '',`bargaining_council_dc` varchar(45) DEFAULT '',`funeral_fund_from` varchar(45) DEFAULT '',`funeral_fund_to` varchar(45) DEFAULT '',`funeral_fund_dc` varchar(45) DEFAULT '',`incentive_from` varchar(45) DEFAULT '',`incentive_to` varchar(45) DEFAULT '',`incentive_dc` varchar(45) DEFAULT '',`incentive_payout_from` varchar(45) DEFAULT '',`incentive_payout_to` varchar(45) DEFAULT '',`incentive_payout_dc` varchar(45) DEFAULT '',`bonus_from` varchar(45) DEFAULT '',`bonus_to` varchar(45) DEFAULT '',`bonus_dc` varchar(45) DEFAULT '',`voids_from` varchar(45) DEFAULT '',`voids_to` varchar(45) DEFAULT '',`voids_dc` varchar(45) DEFAULT '',`cashup_shortages_from` varchar(45) DEFAULT '',`cashup_shortages_to` varchar(45) DEFAULT '',`cashup_shortages_dc` varchar(45) DEFAULT '',`promo_slips_from` varchar(45) DEFAULT '',`promo_slips_to` varchar(45) DEFAULT '',`promo_slips_dc` varchar(45) DEFAULT '',`breakages_from` varchar(45) DEFAULT '',`breakages_to` varchar(45) DEFAULT '',`breakages_dc` varchar(45) DEFAULT '',`balance_from` varchar(45) DEFAULT '',`balance_to` varchar(45) DEFAULT '',`balance_dc` varchar(45) DEFAULT '',`subsistance_deduct_from` varchar(45) DEFAULT '',`subsistance_deduct_to` varchar(45) DEFAULT '',`subsistance_deduct_dc` varchar(45) DEFAULT '',`funeral_fund_cc_from` varchar(45) DEFAULT '',`funeral_fund_cc_to` varchar(45) DEFAULT '',`funeral_fund_cc_dc` varchar(45) DEFAULT '',`enhanched_leave_pay_from` varchar(45) DEFAULT '',`enhanched_leave_pay_to` varchar(45) DEFAULT '',`enhanched_leave_pay_dc` varchar(45) DEFAULT '',`interbranch` varchar(45) DEFAULT '',`interbranch_main` varchar(45) DEFAULT '',`commission_from` varchar(45) DEFAULT NULL,`commission_to` varchar(45) DEFAULT NULL,`commission_dc` varchar(45) DEFAULT NULL,`overtime_from` varchar(45) DEFAULT NULL,`overtime_to` varchar(45) DEFAULT NULL,`overtime_dc` varchar(45) DEFAULT NULL,`other_allowances_from` varchar(45) DEFAULT NULL,`other_allowances_to` varchar(45) DEFAULT NULL,`other_allowances_dc` varchar(45) DEFAULT NULL,`leave_payout_from` varchar(45) DEFAULT NULL,`leave_payout_to` varchar(45) DEFAULT NULL,`leave_payout_dc` varchar(45) DEFAULT NULL,`notice_from` varchar(45) DEFAULT NULL,`notice_to` varchar(45) DEFAULT NULL,`notice_dc` varchar(45) DEFAULT NULL,`severence_from` varchar(45) DEFAULT NULL,`severence_to` varchar(45) DEFAULT NULL,`severence_dc` varchar(45) DEFAULT NULL,`unpaid_leave_from` varchar(45) DEFAULT NULL,`unpaid_leave_to` varchar(45) DEFAULT NULL,`unpaid_leave_dc` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=17 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblhrtotals` (`idx` int NOT NULL AUTO_INCREMENT,`store_code` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`gross_salary` decimal(19,2) DEFAULT '0.00',`loan` decimal(19,2) DEFAULT '0.00',`medical_aid` decimal(19,2) DEFAULT '0.00',`iou` decimal(19,2) DEFAULT '0.00',`uniform` decimal(19,2) DEFAULT '0.00',`rental` decimal(19,2) DEFAULT '0.00',`union` decimal(19,2) DEFAULT '0.00',`uif` decimal(19,2) DEFAULT '0.00',`paye` decimal(19,2) DEFAULT '0.00',`total_deductions` decimal(19,2) DEFAULT '0.00',`net_salary` decimal(19,2) DEFAULT '0.00',`cc_uif` decimal(19,2) DEFAULT '0.00',`cc_sdl` decimal(19,2) DEFAULT '0.00',`cc_meibc_provident_fund` decimal(19,2) DEFAULT '0.00',`cc_meibc_levies` decimal(19,2) DEFAULT '0.00',`cc_meibc_sick_pay` decimal(19,2) DEFAULT '0.00',`cc_meibc_dispute_resolution` decimal(19,2) DEFAULT '0.00',`cc_total` decimal(19,2) DEFAULT '0.00',`total_ctc` decimal(19,2) DEFAULT '0.00',`misc` decimal(19,2) DEFAULT '0.00',`cellphone` decimal(19,2) DEFAULT '0.00',`subsistance` decimal(19,2) DEFAULT '0.00',`deduct_meibc_pf` decimal(19,2) DEFAULT '0.00',`deduct_meibc_levies` decimal(19,2) DEFAULT '0.00',`deduct_meibc_sp` decimal(19,2) DEFAULT '0.00',`deduct_meibc_dr` decimal(19,2) DEFAULT '0.00',`non_taxable_income` decimal(19,2) DEFAULT '0.00',`backpay` decimal(19,2) DEFAULT '0.00',`bargaining_council` decimal(19,2) DEFAULT '0.00',`funeral_fund` decimal(19,2) DEFAULT '0.00',`incentive` decimal(19,2) DEFAULT '0.00',`incentive_payout` decimal(19,2) DEFAULT '0.00',`bonus` decimal(19,2) DEFAULT '0.00',`voids` decimal(19,2) DEFAULT '0.00',`cashup_shortages` decimal(19,2) DEFAULT '0.00',`promo_slips` decimal(19,2) DEFAULT '0.00',`breakages` decimal(19,2) DEFAULT '0.00',`balance` decimal(19,2) DEFAULT '0.00',`subsistance_deduct` decimal(19,2) DEFAULT '0.00',`funeral_fund_cc` decimal(19,2) DEFAULT '0.00',`enhanched_leave_pay` decimal(19,2) DEFAULT '0.00',`synced` tinyint DEFAULT '0',`payroll_period` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`datetime` datetime DEFAULT '1997-01-01 00:00:00',`user` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`start_period` datetime DEFAULT NULL,`end_period` datetime DEFAULT NULL,`payroll_type` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`commission` decimal(19,2) DEFAULT '0.00',`overtime` decimal(19,2) DEFAULT '0.00',`other_allowances` decimal(19,2) DEFAULT '0.00',`leave_payout` decimal(19,2) DEFAULT '0.00',`notice` decimal(19,2) DEFAULT '0.00',`severence` decimal(19,2) DEFAULT '0.00',`unpaid_leave` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=134 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblibt` (`ID` int NOT NULL AUTO_INCREMENT,`ItemCode` varchar(50) DEFAULT NULL,`Type` int DEFAULT '0',`Qty` decimal(10,2) DEFAULT '0.00',`StoreFrom` varchar(3) DEFAULT NULL,`StoreTo` varchar(3) DEFAULT NULL,`Date` date DEFAULT NULL,`UserID` varchar(45) DEFAULT NULL,`Ref` varchar(45) DEFAULT NULL,`Cost` decimal(10,2) DEFAULT '0.00',`doc_num` varchar(100) DEFAULT NULL,`remark_description` varchar(1000) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=1727 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblibtnumbers` (`ID` int NOT NULL AUTO_INCREMENT,`number` int DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=640 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblibtparameters` (`ID` int NOT NULL AUTO_INCREMENT,`store_from` varchar(45) DEFAULT NULL,`store_to` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblintergritycheck` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`qty_sold` decimal(65,3) DEFAULT '0.000',`qty_buy` decimal(65,3) DEFAULT '0.000',`qty_purchase` decimal(65,3) DEFAULT '0.000',`qty_purch` decimal(65,3) DEFAULT '0.000',`store` varchar(45) DEFAULT '001',`type` int DEFAULT '0',`period` varchar(2) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=23775 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventory` (`id` int NOT NULL AUTO_INCREMENT,`item_code` varchar(20) DEFAULT NULL,`description_1` varchar(100) DEFAULT '',`description_2` varchar(100) DEFAULT '',`barcode` varchar(20) DEFAULT '',`unit_size` varchar(20) DEFAULT '',`physical_item` int DEFAULT '0',`blocked` int DEFAULT '0',`category_main` varchar(3) DEFAULT '0',`category_sub` varchar(3) DEFAULT '0',`category_last` varchar(3) DEFAULT '0',`sales_tax_type` varchar(3) DEFAULT '001',`purchase_tax_type` varchar(3) DEFAULT '001',`allow_tax` int DEFAULT '0',`user_define_1` varchar(50) DEFAULT '',`user_define_2` varchar(50) DEFAULT '',`user_define_3` varchar(50) DEFAULT '',`user_define_4` varchar(50) DEFAULT '',`user_define_5` varchar(50) DEFAULT '',`kitchen_item` int DEFAULT '0',`kitchen_printer` varchar(500) DEFAULT '',`bin_number` varchar(20) DEFAULT '',`image` longblob,`recipe_item` int DEFAULT '0',`lot_item` int DEFAULT '0',`UseRecipe` enum('Y','N') DEFAULT 'N',`hide_look_up` int DEFAULT '0',`commodity_code` varchar(45) DEFAULT '',`net_mass` decimal(10,3) DEFAULT '0.000',`row_num` varchar(100) DEFAULT '',`shelf_num` varchar(100) DEFAULT '',`shelf_life` int DEFAULT '0',`special_type` varchar(100) DEFAULT '',`special_from` datetime DEFAULT '2024-01-01 00:00:00',`special_to` datetime DEFAULT '2024-01-01 00:00:00',`return_only` int DEFAULT '0',`commodity_item` int DEFAULT '0',`commission_item` int DEFAULT '0',`weight_pos` int DEFAULT '0',`serial_item` int DEFAULT '0',`hide_lookup` int DEFAULT '0',`print_kitchen` int DEFAULT '0',`allow_fraction` int DEFAULT '0',`scale_item` tinyint DEFAULT NULL,`open_item` int DEFAULT '0',`approved` int DEFAULT '0',`delivery_item` int DEFAULT '0',`c_date` date DEFAULT '2000-01-01',`m_date` date DEFAULT '2000-01-01',`max_discount` int DEFAULT '0',`expiry_date` date DEFAULT '2000-01-01',`expiry_item` int DEFAULT '0',`main_lot` int DEFAULT '0',`single_lot` decimal(64,2) DEFAULT '0.00',`single_item` varchar(100) DEFAULT '',`supplier` varchar(45) DEFAULT '',`parent_item` varchar(45) DEFAULT '',`pack_size` decimal(10,2) DEFAULT '0.00',`unit_qty` decimal(10,2) DEFAULT '1.00',`commission_amount` decimal(64,2) DEFAULT '0.00',`referral` int DEFAULT '0',`item_classification` varchar(1000) DEFAULT '30162400',PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=5502 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventory_levels` (`stockcode` varchar(50) NOT NULL,`soh` decimal(19,2) DEFAULT NULL,`soh2` decimal(19,2) DEFAULT NULL,`stock_bought` decimal(19,2) DEFAULT NULL,`stock_sold` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`stockcode`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventory_properties` (`stockcode` varchar(50) NOT NULL,`runtime` decimal(19,2) DEFAULT NULL,`leadtime` decimal(19,2) DEFAULT NULL,`minimum_stock` decimal(19,2) DEFAULT NULL,`maximum_stock` decimal(19,2) DEFAULT NULL,`days_in_stock` decimal(19,2) DEFAULT NULL,`serial_item` tinyint DEFAULT NULL,`unit` varchar(10) DEFAULT NULL,`weight` decimal(19,2) DEFAULT NULL,`box_height` decimal(19,2) DEFAULT NULL,`box_length` decimal(19,2) DEFAULT NULL,`box_width` decimal(19,2) DEFAULT NULL,`box_pack_size` decimal(19,2) DEFAULT NULL,`pallet_height` decimal(19,2) DEFAULT NULL,`pallet_length` decimal(19,2) DEFAULT NULL,`pallet_width` decimal(19,2) DEFAULT NULL,`pallet_pack_size` decimal(19,2) DEFAULT NULL,`open_name` tinyint DEFAULT NULL,`open_price` tinyint DEFAULT NULL,`refercode` varchar(50) DEFAULT NULL,`recipecode` varchar(50) DEFAULT NULL,`packsize` decimal(19,2) DEFAULT NULL,`slave_item` tinyint DEFAULT NULL,`master_code` varchar(50) DEFAULT NULL,PRIMARY KEY (`stockcode`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventorycategory` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=63 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventorycategorysub` (`id` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`main` varchar(45) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventorycatsublast` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`sub` varchar(45) DEFAULT NULL,`main` varchar(45) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblinventorygroups` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(5) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`sales` varchar(9) DEFAULT NULL,`adjustments` varchar(9) DEFAULT NULL,`cos` varchar(9) DEFAULT NULL,`inventory` varchar(9) DEFAULT NULL,`store` char(3) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblis_customer_categories` (`id` int NOT NULL AUTO_INCREMENT,`code` varchar(3) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblitembreaker` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`main_item` varchar(100) DEFAULT NULL,`qty` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblitemchange` (`stockcode` varchar(50) DEFAULT NULL,`description` varchar(50) DEFAULT NULL,`status` varchar(50) DEFAULT NULL,`changedate` date DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblitemclassification` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(1000) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=31 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblitemprocess` (`ID` int NOT NULL AUTO_INCREMENT,`ItemCode` varchar(20) DEFAULT NULL,`Checked` int DEFAULT '1',`Description` varchar(150) DEFAULT NULL,`Category` varchar(3) DEFAULT NULL,`Barcode` varchar(45) DEFAULT NULL,`Blocked` int DEFAULT '0',`Physical` int DEFAULT '0',`UnitSize` varchar(20) DEFAULT NULL,`SalesTax` varchar(3) DEFAULT NULL,`PurchaseTax` varchar(3) DEFAULT NULL,`SellIncl01` decimal(10,2) DEFAULT '0.00',`SellIncl02` decimal(10,2) DEFAULT '0.00',`SellIncl03` decimal(10,2) DEFAULT '0.00',`SellIncl04` decimal(10,2) DEFAULT '0.00',`SellIncl05` decimal(10,2) DEFAULT '0.00',`SellInclSP` decimal(10,2) DEFAULT '0.00',`LastPurch` decimal(10,2) DEFAULT '0.00',`ReorderMax` decimal(10,2) DEFAULT '0.00',`ReorderMin` decimal(10,2) DEFAULT '0.00',`CommItem` int DEFAULT '0',`CommPer` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljobtitles` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(10) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=101 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournalentry` (`ID` int NOT NULL AUTO_INCREMENT,`period` varchar(4) DEFAULT NULL,`date` date DEFAULT NULL,`account` varchar(50) DEFAULT NULL,`reference` varchar(500) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,`debit` decimal(10,2) DEFAULT '0.00',`credit` decimal(10,2) DEFAULT '0.00',`contra_account` varchar(50) DEFAULT NULL,`DC` varchar(45) DEFAULT NULL,`type` varchar(45) DEFAULT NULL,`GDC` varchar(45) DEFAULT '',`TaxType` varchar(45) DEFAULT '',`Tax` decimal(10,2) DEFAULT '0.00',`UserID` varchar(45) DEFAULT '',`Store` varchar(3) DEFAULT '001',`Status` int DEFAULT '0',`UpdateType` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=4433 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournalentryparameters` (`ID` int NOT NULL AUTO_INCREMENT,`contra_acc` varchar(45) DEFAULT NULL,`tax_process` varchar(45) DEFAULT NULL,`defualt_tax_type` varchar(45) DEFAULT NULL,`last_year` int DEFAULT '0',`printer_name` varchar(1000) DEFAULT 'Microsoft Print to PDF',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournalparameter` (`ID` int NOT NULL AUTO_INCREMENT,`store_from` varchar(45) DEFAULT '',`store_to` varchar(45) DEFAULT '',`reference` varchar(100) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournals` (`ID` int NOT NULL AUTO_INCREMENT,`DocNumber` varchar(45) DEFAULT NULL,`Period` varchar(45) DEFAULT NULL,`Date` date DEFAULT NULL,`Account` varchar(20) DEFAULT NULL,`Reference` varchar(200) DEFAULT NULL,`Description` varchar(100) DEFAULT NULL,`Debit` decimal(10,2) DEFAULT '0.00',`Credit` decimal(10,2) DEFAULT '0.00',`Contra` varchar(8) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,`Type` varchar(45) DEFAULT NULL,`GCS` varchar(1) DEFAULT NULL,`QtyIn` decimal(10,2) DEFAULT '0.00',`QtyOut` decimal(10,2) DEFAULT '0.00',`PeriodQty` decimal(10,2) DEFAULT '0.00',`Average` decimal(10,2) DEFAULT '0.00',`UnitCost` decimal(10,2) DEFAULT '0.00',`NewQty` decimal(10,2) DEFAULT '0.00',`Value` decimal(10,2) DEFAULT '0.00',`StoreTo` varchar(3) DEFAULT NULL,`Tax` decimal(10,2) DEFAULT '0.00',`DC` varchar(2) DEFAULT NULL,`UserID` varchar(45) DEFAULT '1',`MainAccoutnNumber` varchar(7) DEFAULT NULL,`MainAccountNumber` varchar(7) DEFAULT NULL,`Matched` tinyint DEFAULT '0',`Matched_Amount` decimal(10,2) DEFAULT '0.00',`number_per` int DEFAULT '0',`TaxType` varchar(300) DEFAULT 'b',`CashbookAccount` varchar(10) DEFAULT '',`StoreCashbok` varchar(3) DEFAULT '001',`Status` int DEFAULT '0',`DateCaptured` date DEFAULT NULL,`Discount` decimal(30,3) DEFAULT '0.000',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=11744 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournals_unallocated` (`ID` int NOT NULL AUTO_INCREMENT,`DocNumber` varchar(45) DEFAULT NULL,`Period` varchar(45) DEFAULT NULL,`Date` date DEFAULT NULL,`Account` varchar(20) DEFAULT NULL,`Reference` varchar(200) DEFAULT NULL,`Description` varchar(100) DEFAULT NULL,`Debit` decimal(10,2) DEFAULT '0.00',`Credit` decimal(10,2) DEFAULT '0.00',`Contra` varchar(8) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,`Type` varchar(45) DEFAULT NULL,`GCS` varchar(1) DEFAULT NULL,`QtyIn` decimal(10,2) DEFAULT '0.00',`QtyOut` decimal(10,2) DEFAULT '0.00',`PeriodQty` decimal(10,2) DEFAULT '0.00',`Average` decimal(10,2) DEFAULT '0.00',`UnitCost` decimal(10,2) DEFAULT '0.00',`NewQty` decimal(10,2) DEFAULT '0.00',`Value` decimal(10,2) DEFAULT '0.00',`StoreTo` varchar(3) DEFAULT NULL,`Tax` decimal(10,2) DEFAULT '0.00',`DC` varchar(2) DEFAULT NULL,`UserID` varchar(45) DEFAULT '1',`MainAccoutnNumber` varchar(7) DEFAULT NULL,`Matched` tinyint DEFAULT '0',`Matched_Amount` decimal(10,2) DEFAULT '0.00',`MainAccountNumber` varchar(7) DEFAULT NULL,`number_per` int DEFAULT NULL,`Status` int DEFAULT '0',`TaxType` varchar(300) DEFAULT '',`CashbookAccount` varchar(10) DEFAULT '',`StoreCashbok` varchar(3) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=316 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbljournalschedule` (`ID` int NOT NULL AUTO_INCREMENT,`Date` date DEFAULT NULL,`Last_Run_Date` date DEFAULT NULL,`Account` varchar(20) DEFAULT NULL,`Reference` varchar(200) DEFAULT NULL,`Description` varchar(100) DEFAULT NULL,`Debit` decimal(10,2) DEFAULT '0.00',`Credit` decimal(10,2) DEFAULT '0.00',`Contra` varchar(8) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,`Type` varchar(45) DEFAULT NULL,`GCS` varchar(1) DEFAULT NULL,`UserID` varchar(45) DEFAULT '1',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllaybyebtrans` (`ID` int NOT NULL AUTO_INCREMENT,`ContractID` varchar(100) DEFAULT NULL,`PaymentNumber` int DEFAULT NULL,`DueBy` date DEFAULT NULL,`Installment` decimal(10,2) DEFAULT '0.00',`DatePaid` date DEFAULT NULL,`AmountPaid` decimal(10,2) DEFAULT '0.00',`PrintNow` int DEFAULT '0',`TrnType` char(1) DEFAULT NULL,`Store` char(3) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllaybyeconditions` (`ID` int NOT NULL AUTO_INCREMENT,`LaybyeCondition1` varchar(254) DEFAULT NULL,`LaybyeCondition2` varchar(254) DEFAULT NULL,`LaybyeCondition3` varchar(254) DEFAULT NULL,`LaybyeCondition4` varchar(254) DEFAULT NULL,`LaybyeCondition5` varchar(254) DEFAULT NULL,`LaybyeCondition6` varchar(254) DEFAULT NULL,`LaybyeCondition7` varchar(254) DEFAULT NULL,`LaybyeCondition8` varchar(254) DEFAULT NULL,`LaybyeCondition9` varchar(254) DEFAULT NULL,`LaybyeCondition10` varchar(254) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllaybyecontracts` (`ID` int NOT NULL AUTO_INCREMENT,`Number` varchar(100) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,`Description` varchar(40) DEFAULT NULL,`Customer` varchar(15) DEFAULT NULL,`SalesCode` varchar(5) DEFAULT NULL,`MonthOrWeek` varchar(1) DEFAULT 'M',`StartDate` date DEFAULT NULL,`StartTime` time DEFAULT NULL,`Months` int DEFAULT NULL,`ExpectedEndDate` date DEFAULT NULL,`SaleTotal` decimal(10,2) DEFAULT '0.00',`TotalTax` decimal(10,2) DEFAULT '0.00',`DepositPerc` decimal(10,2) DEFAULT '0.00',`DepositAmt` decimal(10,2) DEFAULT '0.00',`Installment` decimal(10,2) DEFAULT '0.00',`BalanceDue` decimal(10,2) DEFAULT '0.00',`TotalPaid` decimal(10,2) DEFAULT '0.00',`LastPaymentNumber` int DEFAULT NULL,`FullyPaid` int DEFAULT '0',`Cancelled` int DEFAULT '0',`Invoiced` int DEFAULT '0',`CancelDate` date DEFAULT NULL,`importStatus` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllaybyelines` (`ID` int NOT NULL AUTO_INCREMENT,`ContractID` varchar(100) DEFAULT NULL,`ItemCode` varchar(15) DEFAULT NULL,`Description` varchar(40) DEFAULT NULL,`SerialNumber` varchar(30) DEFAULT NULL,`Unit` varchar(5) DEFAULT NULL,`Quantity` decimal(10,2) DEFAULT '0.00',`ExclPrice` decimal(10,2) DEFAULT '0.00',`InclPrice` decimal(10,2) DEFAULT '0.00',`Tax` decimal(10,2) DEFAULT '0.00',`TaxPerc` decimal(10,2) DEFAULT '0.00',`ExcllLineTotal` decimal(10,2) DEFAULT '0.00',`InclLineTotal` decimal(10,2) DEFAULT '0.00',`LotCode` varchar(15) DEFAULT NULL,`BaseUnits` decimal(10,2) DEFAULT '0.00',`Warranty` varchar(5) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,`Deposit` decimal(10,2) DEFAULT '0.00',`TotInclDisc` decimal(10,2) DEFAULT '0.00',`RepCode` char(5) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllaybyeparms` (`ID` int NOT NULL AUTO_INCREMENT,`Uselaybye` int DEFAULT '0',`CustCat` varchar(10) DEFAULT '001',`DefDepPerc` decimal(10,2) DEFAULT '10.00',`DefMonths` int DEFAULT '3',`ChargeFee` decimal(10,2) DEFAULT '0.00',`FeeMethod` int DEFAULT '1',`FeeAmt` decimal(10,2) DEFAULT '0.00',`FeePerc` decimal(10,2) DEFAULT '0.00',`MinimumFee` decimal(10,2) DEFAULT '0.00',`MaximumFee` decimal(10,2) DEFAULT '0.00',`CustPref` varchar(3) DEFAULT 'L',`DueDateMethod` tinyint DEFAULT '0',`DueDateDay` tinyint DEFAULT '25',`FeeAccount` varchar(7) DEFAULT '9800000',`ForcePriceList` varchar(7) DEFAULT '001',`Num` int DEFAULT '10000',`CusCode` int DEFAULT '10000',`Store` varchar(3) DEFAULT '001',`LaybyePrefix` varchar(5) DEFAULT 'LB',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblledger` (  `ID` int NOT NULL AUTO_INCREMENT,  `Number` varchar(8) DEFAULT NULL,  `Description` varchar(1000) DEFAULT NULL,  `Category` char(3) DEFAULT NULL,  `SubCategory` char(3) DEFAULT NULL,  `LastCategory` char(3) DEFAULT NULL,  `BalanceThis01` decimal(65,2) DEFAULT '0.00',  `BalanceThis02` decimal(65,2) DEFAULT '0.00',  `BalanceThis03` decimal(65,2) DEFAULT '0.00',  `BalanceThis04` decimal(65,2) DEFAULT '0.00',  `BalanceThis05` decimal(65,2) DEFAULT '0.00',  `BalanceThis06` decimal(65,2) DEFAULT '0.00',  `BalanceThis07` decimal(65,2) DEFAULT '0.00',  `BalanceThis08` decimal(65,2) DEFAULT '0.00',  `BalanceThis09` decimal(65,2) DEFAULT '0.00',  `BalanceThis10` decimal(65,2) DEFAULT '0.00',  `BalanceThis11` decimal(65,2) DEFAULT '0.00',  `BalanceThis12` decimal(65,2) DEFAULT '0.00',  `BalanceThis13` decimal(65,2) DEFAULT '0.00',  `BalanceLast01` decimal(65,2) DEFAULT '0.00',  `BalanceLast02` decimal(65,2) DEFAULT '0.00',  `BalanceLast03` decimal(65,2) DEFAULT '0.00',  `BalanceLast04` decimal(65,2) DEFAULT '0.00',  `BalanceLast05` decimal(65,2) DEFAULT '0.00',  `BalanceLast06` decimal(65,2) DEFAULT '0.00',  `BalanceLast07` decimal(65,2) DEFAULT '0.00',  `BalanceLast08` decimal(65,2) DEFAULT '0.00',  `BalanceLast09` decimal(65,2) DEFAULT '0.00',  `BalanceLast10` decimal(65,2) DEFAULT '0.00',  `BalanceLast11` decimal(65,2) DEFAULT '0.00',  `BalanceLast12` decimal(65,2) DEFAULT '0.00',  `BalanceLast13` decimal(65,2) DEFAULT '0.00',  `Blocked` int DEFAULT '0',  `TaxType` char(3) DEFAULT '001',  `DefaultTax` char(3) DEFAULT '001',  `Store` char(3) DEFAULT '001',  `ProductCode` varchar(15) DEFAULT '',  `Balance` decimal(65,2) DEFAULT '0.00',  `Status` int DEFAULT '0',  `PayOut` int DEFAULT '0',  `Selection` varchar(45) DEFAULT '0',  `MainAccoutnNumber` varchar(7) DEFAULT '-1',  `BudgetThis01` decimal(65,2) DEFAULT '0.00',  `BudgetThis02` decimal(65,2) DEFAULT '0.00',  `BudgetThis03` decimal(65,2) DEFAULT '0.00',  `BudgetThis04` decimal(65,2) DEFAULT '0.00',  `BudgetThis05` decimal(65,2) DEFAULT '0.00',  `BudgetThis06` decimal(65,2) DEFAULT '0.00',  `BudgetThis07` decimal(65,2) DEFAULT '0.00',  `BudgetThis08` decimal(65,2) DEFAULT '0.00',  `BudgetThis09` decimal(65,2) DEFAULT '0.00',  `BudgetThis10` decimal(65,2) DEFAULT '0.00',  `BudgetThis11` decimal(65,2) DEFAULT '0.00',  `BudgetThis12` decimal(65,2) DEFAULT '0.00',  `BudgetThis13` decimal(65,2) DEFAULT '0.00',  `BudgetLast01` decimal(65,2) DEFAULT '0.00',  `BudgetLast02` decimal(65,2) DEFAULT '0.00',  `BudgetLast03` decimal(65,2) DEFAULT '0.00',  `BudgetLast04` decimal(65,2) DEFAULT '0.00',  `BudgetLast05` decimal(65,2) DEFAULT '0.00',  `BudgetLast06` decimal(65,2) DEFAULT '0.00',  `BudgetLast07` decimal(65,2) DEFAULT '0.00',  `BudgetLast08` decimal(65,2) DEFAULT '0.00',  `BudgetLast09` decimal(65,2) DEFAULT '0.00',  `BudgetLast10` decimal(65,2) DEFAULT '0.00',  `BudgetLast11` decimal(65,2) DEFAULT '0.00',  `BudgetLast12` decimal(65,2) DEFAULT '0.00',  `BudgetLast13` decimal(65,2) DEFAULT '0.00',  `BudgetNext01` decimal(65,2) DEFAULT '0.00',  `BudgetNext02` decimal(65,2) DEFAULT '0.00',  `BudgetNext03` decimal(65,2) DEFAULT '0.00',  `BudgetNext04` decimal(65,2) DEFAULT '0.00',  `BudgetNext05` decimal(65,2) DEFAULT '0.00',  `BudgetNext06` decimal(65,2) DEFAULT '0.00',  `BudgetNext07` decimal(65,2) DEFAULT '0.00',  `BudgetNext08` decimal(65,2) DEFAULT '0.00',  `BudgetNext09` decimal(65,2) DEFAULT '0.00',  `BudgetNext10` decimal(65,2) DEFAULT '0.00',  `BudgetNext11` decimal(65,2) DEFAULT '0.00',  `BudgetNext12` decimal(65,2) DEFAULT '0.00',  `BudgetNext13` decimal(65,2) DEFAULT '0.00',  `MainAccountNumber` varchar(7) DEFAULT '-1',  `ViewOrder` int DEFAULT '0',  `approved` int DEFAULT '1',  `SendToStore` int DEFAULT '0',  `till_1` int DEFAULT '0',  `till_2` int DEFAULT '0',  `till_3` int DEFAULT '0',  `till_4` int DEFAULT '0',  `till_5` int DEFAULT '0',  `till_6` int DEFAULT '0',  `till_7` int DEFAULT '0',  `till_8` int DEFAULT '0',  `till_9` int DEFAULT '0',  `till_10` int DEFAULT '0',  `BalanceRateThis01` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis02` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis03` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis04` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis05` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis06` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis07` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis08` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis09` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis10` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis11` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis12` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis13` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast01` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast02` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast03` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast04` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast05` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast06` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast07` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast08` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast09` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast10` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast11` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast12` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast13` decimal(60,3) DEFAULT '0.000',  `BalanceRate` decimal(60,3) DEFAULT '0.000',  PRIMARY KEY (`ID`),  KEY `idx_category` (`Category`),  KEY `idx_number4` (`Number`(4)),  KEY `idx_store` (`Store`))",
                @"CREATE TABLE `tblledger_actual_purchases` (  `ID` int NOT NULL AUTO_INCREMENT,  `Number` varchar(8) DEFAULT NULL,  `Description` varchar(1000) DEFAULT NULL,  `Category` char(3) DEFAULT NULL,  `SubCategory` char(3) DEFAULT NULL,  `LastCategory` char(3) DEFAULT NULL,  `BalanceThis01` decimal(65,2) DEFAULT '0.00',  `BalanceThis02` decimal(65,2) DEFAULT '0.00',  `BalanceThis03` decimal(65,2) DEFAULT '0.00',  `BalanceThis04` decimal(65,2) DEFAULT '0.00',  `BalanceThis05` decimal(65,2) DEFAULT '0.00',  `BalanceThis06` decimal(65,2) DEFAULT '0.00',  `BalanceThis07` decimal(65,2) DEFAULT '0.00',  `BalanceThis08` decimal(65,2) DEFAULT '0.00',  `BalanceThis09` decimal(65,2) DEFAULT '0.00',  `BalanceThis10` decimal(65,2) DEFAULT '0.00',  `BalanceThis11` decimal(65,2) DEFAULT '0.00',  `BalanceThis12` decimal(65,2) DEFAULT '0.00',  `BalanceThis13` decimal(65,2) DEFAULT '0.00',  `BalanceLast01` decimal(65,2) DEFAULT '0.00',  `BalanceLast02` decimal(65,2) DEFAULT '0.00',  `BalanceLast03` decimal(65,2) DEFAULT '0.00',  `BalanceLast04` decimal(65,2) DEFAULT '0.00',  `BalanceLast05` decimal(65,2) DEFAULT '0.00',  `BalanceLast06` decimal(65,2) DEFAULT '0.00',  `BalanceLast07` decimal(65,2) DEFAULT '0.00',  `BalanceLast08` decimal(65,2) DEFAULT '0.00',  `BalanceLast09` decimal(65,2) DEFAULT '0.00',  `BalanceLast10` decimal(65,2) DEFAULT '0.00',  `BalanceLast11` decimal(65,2) DEFAULT '0.00',  `BalanceLast12` decimal(65,2) DEFAULT '0.00',  `BalanceLast13` decimal(65,2) DEFAULT '0.00',  `Blocked` int DEFAULT '0',  `TaxType` char(3) DEFAULT '001',  `DefaultTax` char(3) DEFAULT '001',  `Store` char(3) DEFAULT '001',  `ProductCode` varchar(15) DEFAULT '',  `Balance` decimal(65,2) DEFAULT '0.00',  `Status` int DEFAULT '0',  `PayOut` int DEFAULT '0',  `Selection` varchar(45) DEFAULT '0',  `MainAccoutnNumber` varchar(7) DEFAULT '-1',  `BudgetThis01` decimal(65,2) DEFAULT '0.00',  `BudgetThis02` decimal(65,2) DEFAULT '0.00',  `BudgetThis03` decimal(65,2) DEFAULT '0.00',  `BudgetThis04` decimal(65,2) DEFAULT '0.00',  `BudgetThis05` decimal(65,2) DEFAULT '0.00',  `BudgetThis06` decimal(65,2) DEFAULT '0.00',  `BudgetThis07` decimal(65,2) DEFAULT '0.00',  `BudgetThis08` decimal(65,2) DEFAULT '0.00',  `BudgetThis09` decimal(65,2) DEFAULT '0.00',  `BudgetThis10` decimal(65,2) DEFAULT '0.00',  `BudgetThis11` decimal(65,2) DEFAULT '0.00',  `BudgetThis12` decimal(65,2) DEFAULT '0.00',  `BudgetThis13` decimal(65,2) DEFAULT '0.00',  `BudgetLast01` decimal(65,2) DEFAULT '0.00',  `BudgetLast02` decimal(65,2) DEFAULT '0.00',  `BudgetLast03` decimal(65,2) DEFAULT '0.00',  `BudgetLast04` decimal(65,2) DEFAULT '0.00',  `BudgetLast05` decimal(65,2) DEFAULT '0.00',  `BudgetLast06` decimal(65,2) DEFAULT '0.00',  `BudgetLast07` decimal(65,2) DEFAULT '0.00',  `BudgetLast08` decimal(65,2) DEFAULT '0.00',  `BudgetLast09` decimal(65,2) DEFAULT '0.00',  `BudgetLast10` decimal(65,2) DEFAULT '0.00',  `BudgetLast11` decimal(65,2) DEFAULT '0.00',  `BudgetLast12` decimal(65,2) DEFAULT '0.00',  `BudgetLast13` decimal(65,2) DEFAULT '0.00',  `BudgetNext01` decimal(65,2) DEFAULT '0.00',  `BudgetNext02` decimal(65,2) DEFAULT '0.00',  `BudgetNext03` decimal(65,2) DEFAULT '0.00',  `BudgetNext04` decimal(65,2) DEFAULT '0.00',  `BudgetNext05` decimal(65,2) DEFAULT '0.00',  `BudgetNext06` decimal(65,2) DEFAULT '0.00',  `BudgetNext07` decimal(65,2) DEFAULT '0.00',  `BudgetNext08` decimal(65,2) DEFAULT '0.00',  `BudgetNext09` decimal(65,2) DEFAULT '0.00',  `BudgetNext10` decimal(65,2) DEFAULT '0.00',  `BudgetNext11` decimal(65,2) DEFAULT '0.00',  `BudgetNext12` decimal(65,2) DEFAULT '0.00',  `BudgetNext13` decimal(65,2) DEFAULT '0.00',  `MainAccountNumber` varchar(7) DEFAULT '-1',  `ViewOrder` int DEFAULT '0',  `approved` int DEFAULT '1',  `SendToStore` int DEFAULT '0',  `till_1` int DEFAULT '0',  `till_2` int DEFAULT '0',  `till_3` int DEFAULT '0',  `till_4` int DEFAULT '0',  `till_5` int DEFAULT '0',  `till_6` int DEFAULT '0',  `till_7` int DEFAULT '0',  `till_8` int DEFAULT '0',  `till_9` int DEFAULT '0',  `till_10` int DEFAULT '0',  `BalanceRateThis01` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis02` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis03` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis04` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis05` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis06` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis07` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis08` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis09` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis10` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis11` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis12` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis13` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast01` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast02` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast03` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast04` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast05` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast06` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast07` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast08` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast09` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast10` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast11` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast12` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast13` decimal(60,3) DEFAULT '0.000',  `BalanceRate` decimal(60,3) DEFAULT '0.000',  PRIMARY KEY (`ID`),  KEY `idx_category` (`Category`),  KEY `idx_number4` (`Number`(4)),  KEY `idx_store` (`Store`))",
                @"CREATE TABLE `tblledger_excluded` (`ID` int NOT NULL AUTO_INCREMENT,  `Number` varchar(8) DEFAULT NULL,  `Description` varchar(1000) DEFAULT NULL,  `Category` char(3) DEFAULT NULL,  `SubCategory` char(3) DEFAULT NULL,  `LastCategory` char(3) DEFAULT NULL,  `BalanceThis01` decimal(65,2) DEFAULT '0.00',  `BalanceThis02` decimal(65,2) DEFAULT '0.00',  `BalanceThis03` decimal(65,2) DEFAULT '0.00',  `BalanceThis04` decimal(65,2) DEFAULT '0.00',  `BalanceThis05` decimal(65,2) DEFAULT '0.00',  `BalanceThis06` decimal(65,2) DEFAULT '0.00',  `BalanceThis07` decimal(65,2) DEFAULT '0.00',  `BalanceThis08` decimal(65,2) DEFAULT '0.00',  `BalanceThis09` decimal(65,2) DEFAULT '0.00',  `BalanceThis10` decimal(65,2) DEFAULT '0.00',  `BalanceThis11` decimal(65,2) DEFAULT '0.00',  `BalanceThis12` decimal(65,2) DEFAULT '0.00',  `BalanceThis13` decimal(65,2) DEFAULT '0.00',  `BalanceLast01` decimal(65,2) DEFAULT '0.00',  `BalanceLast02` decimal(65,2) DEFAULT '0.00',  `BalanceLast03` decimal(65,2) DEFAULT '0.00',  `BalanceLast04` decimal(65,2) DEFAULT '0.00',  `BalanceLast05` decimal(65,2) DEFAULT '0.00',  `BalanceLast06` decimal(65,2) DEFAULT '0.00',  `BalanceLast07` decimal(65,2) DEFAULT '0.00',  `BalanceLast08` decimal(65,2) DEFAULT '0.00',  `BalanceLast09` decimal(65,2) DEFAULT '0.00',  `BalanceLast10` decimal(65,2) DEFAULT '0.00',  `BalanceLast11` decimal(65,2) DEFAULT '0.00',  `BalanceLast12` decimal(65,2) DEFAULT '0.00',  `BalanceLast13` decimal(65,2) DEFAULT '0.00',  `Blocked` int DEFAULT '0',  `TaxType` char(3) DEFAULT '001',  `DefaultTax` char(3) DEFAULT '001',  `Store` char(3) DEFAULT '001',  `ProductCode` varchar(15) DEFAULT '',  `Balance` decimal(65,2) DEFAULT '0.00',  `Status` int DEFAULT '0',  `PayOut` int DEFAULT '0',  `Selection` varchar(45) DEFAULT '0',  `MainAccoutnNumber` varchar(7) DEFAULT '-1',  `BudgetThis01` decimal(65,2) DEFAULT '0.00',  `BudgetThis02` decimal(65,2) DEFAULT '0.00',  `BudgetThis03` decimal(65,2) DEFAULT '0.00',  `BudgetThis04` decimal(65,2) DEFAULT '0.00',  `BudgetThis05` decimal(65,2) DEFAULT '0.00',  `BudgetThis06` decimal(65,2) DEFAULT '0.00',  `BudgetThis07` decimal(65,2) DEFAULT '0.00',  `BudgetThis08` decimal(65,2) DEFAULT '0.00',  `BudgetThis09` decimal(65,2) DEFAULT '0.00',  `BudgetThis10` decimal(65,2) DEFAULT '0.00',  `BudgetThis11` decimal(65,2) DEFAULT '0.00',  `BudgetThis12` decimal(65,2) DEFAULT '0.00',  `BudgetThis13` decimal(65,2) DEFAULT '0.00',  `BudgetLast01` decimal(65,2) DEFAULT '0.00',  `BudgetLast02` decimal(65,2) DEFAULT '0.00',  `BudgetLast03` decimal(65,2) DEFAULT '0.00',  `BudgetLast04` decimal(65,2) DEFAULT '0.00',  `BudgetLast05` decimal(65,2) DEFAULT '0.00',  `BudgetLast06` decimal(65,2) DEFAULT '0.00',  `BudgetLast07` decimal(65,2) DEFAULT '0.00',  `BudgetLast08` decimal(65,2) DEFAULT '0.00',  `BudgetLast09` decimal(65,2) DEFAULT '0.00',  `BudgetLast10` decimal(65,2) DEFAULT '0.00',  `BudgetLast11` decimal(65,2) DEFAULT '0.00',  `BudgetLast12` decimal(65,2) DEFAULT '0.00',  `BudgetLast13` decimal(65,2) DEFAULT '0.00',  `BudgetNext01` decimal(65,2) DEFAULT '0.00',  `BudgetNext02` decimal(65,2) DEFAULT '0.00',  `BudgetNext03` decimal(65,2) DEFAULT '0.00',  `BudgetNext04` decimal(65,2) DEFAULT '0.00',  `BudgetNext05` decimal(65,2) DEFAULT '0.00',  `BudgetNext06` decimal(65,2) DEFAULT '0.00',  `BudgetNext07` decimal(65,2) DEFAULT '0.00',  `BudgetNext08` decimal(65,2) DEFAULT '0.00',  `BudgetNext09` decimal(65,2) DEFAULT '0.00',  `BudgetNext10` decimal(65,2) DEFAULT '0.00',  `BudgetNext11` decimal(65,2) DEFAULT '0.00',  `BudgetNext12` decimal(65,2) DEFAULT '0.00',  `BudgetNext13` decimal(65,2) DEFAULT '0.00',  `MainAccountNumber` varchar(7) DEFAULT '-1',  `ViewOrder` int DEFAULT '0',  `approved` int DEFAULT '1',  `SendToStore` int DEFAULT '0',  `till_1` int DEFAULT '0',  `till_2` int DEFAULT '0',  `till_3` int DEFAULT '0',  `till_4` int DEFAULT '0',  `till_5` int DEFAULT '0',  `till_6` int DEFAULT '0',  `till_7` int DEFAULT '0',  `till_8` int DEFAULT '0',  `till_9` int DEFAULT '0',  `till_10` int DEFAULT '0',  `BalanceRateThis01` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis02` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis03` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis04` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis05` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis06` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis07` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis08` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis09` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis10` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis11` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis12` decimal(60,3) DEFAULT '0.000',  `BalanceRateThis13` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast01` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast02` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast03` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast04` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast05` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast06` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast07` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast08` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast09` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast10` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast11` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast12` decimal(60,3) DEFAULT '0.000',  `BalanceRateLast13` decimal(60,3) DEFAULT '0.000',  `BalanceRate` decimal(60,3) DEFAULT '0.000',  PRIMARY KEY (`ID`),  KEY `idx_category` (`Category`),  KEY `idx_number4` (`Number`(4)),  KEY `idx_store` (`Store`))",
                @"CREATE TABLE `tblledgerparameters` (`ID` int NOT NULL AUTO_INCREMENT,`UKSetllement` varchar(20) DEFAULT '0',`LastProfitLoosAmnt` decimal(10,2) DEFAULT '0.00',`PeriodAccThis` varchar(45) DEFAULT 'NNNNNNNNNNNNN',`PeriodAccLast` varchar(45) DEFAULT 'NNNNNNNNNNNNN',`SalesAccount` varchar(8) DEFAULT NULL,`PurchasesAccount` varchar(8) DEFAULT NULL,`UseTax` double DEFAULT NULL,`StartYear` int DEFAULT NULL,`StartMonth` varchar(20) DEFAULT NULL,`NumberPeriodsThis` int DEFAULT NULL,`NumberPeriodsLast` int DEFAULT NULL,`PeriodAccessedThis` varchar(45) DEFAULT NULL,`PeriodAccessedLast` varchar(45) DEFAULT NULL,`PeriodStart01This` date DEFAULT NULL,`PeriodStart02This` date DEFAULT NULL,`PeriodStart03This` date DEFAULT NULL,`PeriodStart04This` date DEFAULT NULL,`PeriodStart05This` date DEFAULT NULL,`PeriodStart06This` date DEFAULT NULL,`PeriodStart07This` date DEFAULT NULL,`PeriodStart08This` date DEFAULT NULL,`PeriodStart09This` date DEFAULT NULL,`PeriodStart10This` date DEFAULT NULL,`PeriodStart11This` date DEFAULT NULL,`PeriodStart12This` date DEFAULT NULL,`PeriodStart13This` date DEFAULT NULL,`PeriodStart01Last` date DEFAULT NULL,`PeriodStart02Last` date DEFAULT NULL,`PeriodStart03Last` date DEFAULT NULL,`PeriodStart04Last` date DEFAULT NULL,`PeriodStart05Last` date DEFAULT NULL,`PeriodStart06Last` date DEFAULT NULL,`PeriodStart07Last` date DEFAULT NULL,`PeriodStart08Last` date DEFAULT NULL,`PeriodStart09Last` date DEFAULT NULL,`PeriodStart10Last` date DEFAULT NULL,`PeriodStart11Last` date DEFAULT NULL,`PeriodStart12Last` date DEFAULT NULL,`PeriodStart13Last` date DEFAULT NULL,`PeriodEnd01This` date DEFAULT NULL,`PeriodEnd02This` date DEFAULT NULL,`PeriodEnd03This` date DEFAULT NULL,`PeriodEnd04This` date DEFAULT NULL,`PeriodEnd05This` date DEFAULT NULL,`PeriodEnd06This` date DEFAULT NULL,`PeriodEnd07This` date DEFAULT NULL,`PeriodEnd08This` date DEFAULT NULL,`PeriodEnd09This` date DEFAULT NULL,`PeriodEnd10This` date DEFAULT NULL,`PeriodEnd11This` date DEFAULT NULL,`PeriodEnd12This` date DEFAULT NULL,`PeriodEnd13This` date DEFAULT NULL,`PeriodEnd01Last` date DEFAULT NULL,`PeriodEnd02Last` date DEFAULT NULL,`PeriodEnd03Last` date DEFAULT NULL,`PeriodEnd04Last` date DEFAULT NULL,`PeriodEnd05Last` date DEFAULT NULL,`PeriodEnd06Last` date DEFAULT NULL,`PeriodEnd07Last` date DEFAULT NULL,`PeriodEnd08Last` date DEFAULT NULL,`PeriodEnd09Last` date DEFAULT NULL,`PeriodEnd10Last` date DEFAULT NULL,`PeriodEnd11Last` date DEFAULT NULL,`PeriodEnd12Last` date DEFAULT NULL,`PeriodEnd13Last` date DEFAULT NULL,`PeriodDesc01This` varchar(45) DEFAULT NULL,`PeriodDesc02This` varchar(45) DEFAULT NULL,`PeriodDesc03This` varchar(45) DEFAULT NULL,`PeriodDesc04This` varchar(45) DEFAULT NULL,`PeriodDesc05This` varchar(45) DEFAULT NULL,`PeriodDesc06This` varchar(45) DEFAULT NULL,`PeriodDesc07This` varchar(45) DEFAULT NULL,`PeriodDesc08This` varchar(45) DEFAULT NULL,`PeriodDesc09This` varchar(45) DEFAULT NULL,`PeriodDesc10This` varchar(45) DEFAULT NULL,`PeriodDesc11This` varchar(45) DEFAULT NULL,`PeriodDesc12This` varchar(45) DEFAULT NULL,`PeriodDesc13This` varchar(45) DEFAULT NULL,`PeriodDesc01Last` varchar(45) DEFAULT NULL,`PeriodDesc02Last` varchar(45) DEFAULT NULL,`PeriodDesc03Last` varchar(45) DEFAULT NULL,`PeriodDesc04Last` varchar(45) DEFAULT NULL,`PeriodDesc05Last` varchar(45) DEFAULT NULL,`PeriodDesc06Last` varchar(45) DEFAULT NULL,`PeriodDesc07Last` varchar(45) DEFAULT NULL,`PeriodDesc08Last` varchar(45) DEFAULT NULL,`PeriodDesc09Last` varchar(45) DEFAULT NULL,`PeriodDesc10Last` varchar(45) DEFAULT NULL,`PeriodDesc11Last` varchar(45) DEFAULT NULL,`PeriodDesc12Last` varchar(45) DEFAULT NULL,`PeriodDesc13Last` varchar(45) DEFAULT NULL,`CurrentPeriod` int DEFAULT NULL,`Per13Processing` varchar(45) DEFAULT NULL,`TransferAcc` varchar(8) DEFAULT NULL,`GCS` enum('Y','N') NOT NULL DEFAULT 'N',`UserLast` enum('Y','N') NOT NULL DEFAULT 'N',`date_start` date DEFAULT NULL,`date_end` date DEFAULT NULL,`cashbookTax` varchar(3) DEFAULT '001',`sales_acc` varchar(45) DEFAULT '200',`cashbookAcc` varchar(45) DEFAULT '8400000',`defualt_store_code` varchar(3) DEFAULT '001',`vat_customers` int DEFAULT '0',`vat_suppliers` int DEFAULT '0',`vat_gl` int DEFAULT '1',`_pay` varchar(1) DEFAULT 'G',`_rec` varchar(1) DEFAULT 'G',`default_pay` varchar(1) DEFAULT 'G',`default_rec` varchar(1) DEFAULT 'G',`cashbook_last_year` int DEFAULT '0',`cash_drawer_print` varchar(200) DEFAULT 'Microsoft Print to PDF',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblledgertrn` (`ID` int NOT NULL AUTO_INCREMENT,`GDC` char(3) DEFAULT NULL,`Acc` char(20) DEFAULT NULL,`DiscFlag` char(10) DEFAULT 'N',`CurrCode` char(10) DEFAULT '0',`Spare` char(10) DEFAULT 'N',`Per` varchar(3) DEFAULT '01',`Date` date DEFAULT NULL,`Type` char(10) DEFAULT 'I',`Reference` char(100) DEFAULT '',`JobCode` char(10) DEFAULT '',`Amount` decimal(19,4) DEFAULT '0.0000',`Tax` decimal(19,4) DEFAULT '0.0000',`BankTaxAmt` decimal(19,4) DEFAULT '0.0000',`ReconFlag` int DEFAULT '0',`Description` varchar(400) DEFAULT NULL,`TaxType` char(2) DEFAULT NULL,`PayBased` enum('Y','N') NOT NULL DEFAULT 'N',`UserID` varchar(40) DEFAULT NULL,`LinkAcc` char(20) DEFAULT NULL,`LinkID` char(2) DEFAULT '0',`CreatedInInvoice` enum('Y','N') NOT NULL DEFAULT 'N',`TaxReportDate` date DEFAULT NULL,`TaxReportPeriod` char(5) DEFAULT '01',`BatchID` char(5) DEFAULT '0',`TrnID` char(20) DEFAULT '0',`Exported` enum('Y','N') NOT NULL DEFAULT 'N',`Store` char(3) DEFAULT '001',`ProductCode` varchar(100) DEFAULT NULL,`qty` decimal(19,4) DEFAULT '0.0000',`POSReference` varchar(100) DEFAULT '',`TaxReportType` varchar(3) DEFAULT '',`TotalAmount` decimal(18,4) DEFAULT '0.0000',`AccNumber` varchar(100) DEFAULT '',`TaxReport` int DEFAULT '0',`ExchangeRate` decimal(18,4) DEFAULT '1.0000',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=1624328 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllegend_loyalty_parameters` (`idx` int NOT NULL AUTO_INCREMENT,`legend_loyalty_used` tinyint DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`password` varchar(100) DEFAULT NULL,`token` longtext,`expiry` datetime DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllegendpeople` (`legendpeopleused` tinyint DEFAULT '0',`host` varchar(100) DEFAULT NULL,`database` varchar(100) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`password` varchar(100) DEFAULT NULL,`port` varchar(100) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbllots` (`ID` int NOT NULL AUTO_INCREMENT,`MainItem` varchar(45) DEFAULT NULL,`MainStore` varchar(3) DEFAULT NULL,`SubItem` varchar(45) DEFAULT NULL,`SubStore` varchar(3) DEFAULT NULL,`Units` decimal(10,2) DEFAULT '2.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblloyaltypoints` (`ID` int NOT NULL AUTO_INCREMENT,`UseLoyalty` int DEFAULT '0',`CardPrefix` varchar(45) DEFAULT 'LP',`DebtorCodeStart` decimal(10,2) DEFAULT '0.00',`DebtorCodeLength` decimal(10,2) DEFAULT '0.00',`Threshold` decimal(10,2) DEFAULT '0.00',`PointsRewards` decimal(10,2) DEFAULT '0.00',`DebtorCategory` varchar(45) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmadebom` (`ID` int NOT NULL AUTO_INCREMENT,`com_code` varchar(100) DEFAULT NULL,`unit` varchar(100) DEFAULT NULL,`qty` decimal(19,4) DEFAULT '0.0000',`avg_cost` decimal(19,4) DEFAULT '0.0000',`last_cost` decimal(19,4) DEFAULT '0.0000',`qty_made` decimal(19,4) DEFAULT '0.0000',`reference` varchar(100) DEFAULT NULL,`bom_code` varchar(100) DEFAULT NULL,`item_code` varchar(100) DEFAULT NULL,`store_code` varchar(3) DEFAULT '001',`date` date DEFAULT NULL,`type` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmain_category` (`main_cat_id` int NOT NULL,`shop_cat_id` int DEFAULT NULL,`main_cat_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`main_cat_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmatch` (`ID` int NOT NULL AUTO_INCREMENT,`customer` varchar(45) DEFAULT NULL,`supplier` varchar(45) DEFAULT NULL,`doc_number` varchar(45) DEFAULT NULL,`amount_paid` decimal(18,3) DEFAULT '0.000',`check_sel` int DEFAULT '0',`unpaid` decimal(18,3) DEFAULT '0.000',`store` char(3) DEFAULT NULL,`doc_type` char(3) DEFAULT NULL,`total` decimal(18,3) DEFAULT NULL,`sale_date` date DEFAULT NULL,`link_doc` varchar(100) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=33257 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmatchedinvoices` (`ID` int NOT NULL AUTO_INCREMENT,`doc_number` varchar(45) DEFAULT NULL,`amount_matched` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=1856 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmemorizedemails` (`idx` int NOT NULL AUTO_INCREMENT,`customerMail` varchar(145) DEFAULT NULL,`invoice` varchar(45) DEFAULT NULL,`store` varchar(45) DEFAULT '001',`customerName` varchar(200) DEFAULT NULL,`supportnr` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=7 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmonthlycharges` (`idx` int NOT NULL AUTO_INCREMENT,`AccountNum` varchar(45) CHARACTER SET utf8 COLLATE utf8_bin DEFAULT NULL,`Company` varchar(245) CHARACTER SET utf8 COLLATE utf8_bin DEFAULT NULL,`StockCode` varchar(145) CHARACTER SET utf8 COLLATE utf8_bin DEFAULT NULL,`Description` varchar(200) CHARACTER SET utf8 COLLATE utf8_bin DEFAULT NULL,`IncSell` decimal(19,2) DEFAULT NULL,`Qty` decimal(19,2) DEFAULT NULL,`store` varchar(3) CHARACTER SET utf8 COLLATE utf8_bin DEFAULT '001',`ExclCost` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8 COLLATE=utf8_bin;",
                @"CREATE TABLE `tblmultibarcodes` (`id` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`barcode` varchar(100) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmulticurrency` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(3) DEFAULT NULL,`Description` varchar(50) DEFAULT NULL,`Rate` decimal(10,3) DEFAULT '0.000',`VarianceAcc` varchar(8) DEFAULT NULL,`VariancePer` decimal(10,2) DEFAULT '0.00',`Symbol` varchar(5) DEFAULT NULL,`Allow` int DEFAULT '0',`CurrencyCode` varchar(45) DEFAULT 'ZAR',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=11 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblmultistore` (`id` int NOT NULL AUTO_INCREMENT,  `code` varchar(45) DEFAULT NULL,  `description` varchar(500) DEFAULT '',  `address_1` varchar(100) DEFAULT '',  `address_2` varchar(100) DEFAULT '',  `address_3` varchar(100) DEFAULT '',  `address_4` varchar(100) DEFAULT '',  `address_5` varchar(100) DEFAULT '',  `address_6` varchar(100) DEFAULT '',  `address_7` varchar(100) DEFAULT '',  `address_8` varchar(100) DEFAULT '',  `tel` varchar(45) DEFAULT '',  `cell` varchar(45) DEFAULT '',  `email` varchar(500) DEFAULT '',  `tax_invoice` varchar(10) DEFAULT 'IN',  `credit_note` varchar(10) DEFAULT 'CN',  `quotation` varchar(10) DEFAULT 'QN',  `sales_order` varchar(10) DEFAULT 'SO',  `purchase_order` varchar(10) DEFAULT 'PO',  `supplier_invoice` varchar(10) DEFAULT 'SI',  `grn` varchar(10) DEFAULT 'GN',  `returndebit` varchar(10) DEFAULT 'RD',  `payout` varchar(10) DEFAULT 'PY',  `proforma` varchar(10) DEFAULT 'PF',  `Info1` varchar(100) DEFAULT '',  `Info2` varchar(100) DEFAULT '',  `Info3` varchar(100) DEFAULT '',  `Info4` varchar(100) DEFAULT '',  `Info5` varchar(100) DEFAULT '',  `code_1` int DEFAULT '0',  `code_2` int DEFAULT '0',  `code_3` int DEFAULT '0',  `code_4` int DEFAULT '0',  `code_5` int DEFAULT '0',  `code_6` int DEFAULT '0',  `code_7` int DEFAULT '0',  `code_8` int DEFAULT '0',  `code_9` int DEFAULT '0',  `code_10` int DEFAULT '0',  `code_11` int DEFAULT '0',  `BankDetails` varchar(3000) DEFAULT NULL,  `Message1` varchar(3000) DEFAULT NULL,  `Message2` varchar(3000) DEFAULT NULL,  `Message3` varchar(3000) DEFAULT NULL,  `CurrencySymbol` varchar(10) DEFAULT 'R',  `code_12` int DEFAULT '0',  `BOMCode` varchar(45) DEFAULT 'BOM',  `interStore` int DEFAULT '0',  `Status` int DEFAULT '0',  `square_meter` decimal(10,0) DEFAULT '0',  `BaseCurrency` varchar(45) DEFAULT 'ZAR',  `systemCulture` varchar(45) DEFAULT 'en-ZA',  `currencyNumber` varchar(45) DEFAULT '001',  `alias` varchar(150) DEFAULT '',  `is_alias` varchar(150) DEFAULT '',  `foreign` tinyint DEFAULT '0',  `flag` longblob,  `country` varchar(145) DEFAULT NULL,  `disabled` tinyint DEFAULT '0',  `category` varchar(150) DEFAULT '001',  `retained_income` varchar(9) DEFAULT '5200000',  PRIMARY KEY (`id`),  UNIQUE KEY `tax_invoice_UNIQUE` (`tax_invoice`),  UNIQUE KEY `credit_note_UNIQUE` (`credit_note`),  UNIQUE KEY `quotation_UNIQUE` (`quotation`),  UNIQUE KEY `sales_order_UNIQUE` (`sales_order`),  UNIQUE KEY `purchase_order_UNIQUE` (`purchase_order`),  UNIQUE KEY `supplier_invoice_UNIQUE` (`supplier_invoice`),  UNIQUE KEY `grn_UNIQUE` (`grn`),  UNIQUE KEY `returndebit_UNIQUE` (`returndebit`),  UNIQUE KEY `payout_UNIQUE` (`payout`),  UNIQUE KEY `proforma_UNIQUE` (`proforma`),  KEY `idx_multistore_code` (`code`))",
                @"CREATE TABLE `tblmultistoretrn` (`id` int NOT NULL AUTO_INCREMENT,`item_code` varchar(45) DEFAULT NULL,`store_code` varchar(45) DEFAULT NULL,`group_num` varchar(45) DEFAULT NULL,`last_purchase_date` date DEFAULT '2000-01-01',`last_sale_date` date DEFAULT '2000-01-01',`last_purchase_amnt` decimal(18,4) DEFAULT '0.0000',`opening_qty` decimal(18,4) DEFAULT '0.0000',`reorder_min` decimal(18,4) DEFAULT '0.0000',`reorder_max` decimal(18,4) DEFAULT '0.0000',`selling_incl_1` decimal(18,4) DEFAULT '0.0000',`selling_incl_2` decimal(18,4) DEFAULT '0.0000',`selling_incl_3` decimal(18,4) DEFAULT '0.0000',`selling_incl_4` decimal(18,4) DEFAULT '0.0000',`selling_incl_5` decimal(18,4) DEFAULT '0.0000',`selling_incl_6` decimal(18,4) DEFAULT '0.0000',`selling_incl_7` decimal(18,4) DEFAULT '0.0000',`selling_incl_8` decimal(18,4) DEFAULT '0.0000',`selling_incl_9` decimal(18,4) DEFAULT '0.0000',`selling_incl_10` decimal(18,4) DEFAULT '0.0000',`special_price_incl` decimal(18,4) DEFAULT '0.0000',`selling_excl_1` decimal(18,4) DEFAULT '0.0000',`selling_excl_2` decimal(18,4) DEFAULT '0.0000',`selling_excl_3` decimal(18,4) DEFAULT '0.0000',`selling_excl_4` decimal(18,4) DEFAULT '0.0000',`selling_excl_5` decimal(18,4) DEFAULT '0.0000',`selling_excl_6` decimal(18,4) DEFAULT '0.0000',`selling_excl_7` decimal(18,4) DEFAULT '0.0000',`selling_excl_8` decimal(18,4) DEFAULT '0.0000',`selling_excl_9` decimal(18,4) DEFAULT '0.0000',`selling_excl_10` decimal(18,4) DEFAULT '0.0000',`special_price_excl` decimal(18,4) DEFAULT '0.0000',`cost_this_01` decimal(18,4) DEFAULT '0.0000',`cost_this_02` decimal(18,4) DEFAULT '0.0000',`cost_this_03` decimal(18,4) DEFAULT '0.0000',`cost_this_04` decimal(18,4) DEFAULT '0.0000',`cost_this_05` decimal(18,4) DEFAULT '0.0000',`cost_this_06` decimal(18,4) DEFAULT '0.0000',`cost_this_07` decimal(18,4) DEFAULT '0.0000',`cost_this_08` decimal(18,4) DEFAULT '0.0000',`cost_this_09` decimal(18,4) DEFAULT '0.0000',`cost_this_10` decimal(18,4) DEFAULT '0.0000',`cost_this_11` decimal(18,4) DEFAULT '0.0000',`cost_this_12` decimal(18,4) DEFAULT '0.0000',`cost_this_13` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_01` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_02` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_03` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_04` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_05` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_06` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_07` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_08` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_09` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_10` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_11` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_12` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_13` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_01` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_02` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_03` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_04` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_05` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_06` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_07` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_08` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_09` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_10` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_11` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_12` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_13` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_01` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_02` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_03` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_04` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_05` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_06` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_07` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_08` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_09` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_10` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_11` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_12` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_13` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_01` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_02` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_03` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_04` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_05` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_06` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_07` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_08` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_09` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_10` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_11` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_12` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_13` decimal(18,4) DEFAULT '0.0000',`cost_last` decimal(18,4) DEFAULT '0.0000',`qty_buy_last` decimal(18,4) DEFAULT '0.0000',`qty_adjust_last` decimal(18,4) DEFAULT '0.0000',`qty_sell_last` decimal(18,4) DEFAULT '0.0000',`amt_sell_last` decimal(18,4) DEFAULT '0.0000',`status` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`main_item_code` varchar(100) DEFAULT '',`special_date_from` date DEFAULT '2000-01-01',`special_date_to` date DEFAULT '2000-01-01',`esl_code` varchar(45) DEFAULT NULL,`esl_template_code` varchar(45) DEFAULT NULL,`supplier_code` varchar(45) DEFAULT NULL,`hide_loop_pos` int DEFAULT '0',`t11` int DEFAULT '0',`t12` int DEFAULT '0',`t13` int DEFAULT '0',`t14` int DEFAULT '0',`t15` int DEFAULT '0',`t16` int DEFAULT '0',`t17` int DEFAULT '0',`t18` int DEFAULT '0',`t19` int DEFAULT '0',`t20` int DEFAULT '0',`t21` int DEFAULT '0',`t22` int DEFAULT '0',`t23` int DEFAULT '0',`t24` int DEFAULT '0',`t25` int DEFAULT '0',`t26` int DEFAULT '0',`t27` int DEFAULT '0',`t28` int DEFAULT '0',`t29` int DEFAULT '0',`t30` int DEFAULT '0',`t31` int DEFAULT '0',`t32` int DEFAULT '0',`t33` int DEFAULT '0',`t34` int DEFAULT '0',`t35` int DEFAULT '0',`t36` int DEFAULT '0',`t37` int DEFAULT '0',`t38` int DEFAULT '0',`t39` int DEFAULT '0',`t40` int DEFAULT '0',`t41` int DEFAULT '0',`t42` int DEFAULT '0',`t43` int DEFAULT '0',`t44` int DEFAULT '0',`t45` int DEFAULT '0',`t46` int DEFAULT '0',`t47` int DEFAULT '0',`t48` int DEFAULT '0',`t49` int DEFAULT '0',`t50` int DEFAULT '0',`vat_sales_tax_type` varchar(4) DEFAULT '001',`vat_purchase_tax_type` varchar(4) DEFAULT '001',PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=27059 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblnumbers` (`salenum` int DEFAULT '1',`salelnNr` int DEFAULT '1',`saveNum` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '1',`CashupNum` int DEFAULT '1',`PayoutNum` int DEFAULT '1',`purchaseNum` int DEFAULT '1',`ID` int NOT NULL AUTO_INCREMENT,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblnumbersales` (`ID` int NOT NULL AUTO_INCREMENT,`number` varchar(45) DEFAULT NULL,`till` varchar(45) DEFAULT NULL,`code` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblothercompanies` (`id` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`name` varchar(45) DEFAULT NULL,`database` varchar(150) DEFAULT NULL,`foreign` tinyint DEFAULT '0',PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpackages` (`idx` int NOT NULL AUTO_INCREMENT,`application` varchar(145) DEFAULT NULL,`stockcode` varchar(45) DEFAULT NULL,`description` varchar(245) DEFAULT NULL,`sellingPrice` decimal(19,2) DEFAULT NULL,`baseItem` tinyint DEFAULT '0',`qtyBasedItem` tinyint DEFAULT '0',`store` varchar(3) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblparameters` (`ID` int NOT NULL AUTO_INCREMENT,`CashVariance` decimal(10,2) DEFAULT '0.00',`Store` varchar(3) DEFAULT '001',`InvoiceMsg1` varchar(30) DEFAULT '',`InvoiceMsg2` varchar(500) DEFAULT '',`InvoiceMsg3` varchar(2000) DEFAULT '',`CompanyName` varchar(300) DEFAULT '',`Address1` varchar(200) DEFAULT '',`Address2` varchar(200) DEFAULT '',`Address3` varchar(200) DEFAULT '',`Address4` varchar(200) DEFAULT '',`Address5` varchar(200) DEFAULT '',`Info1` varchar(300) DEFAULT '',`Info2` varchar(300) DEFAULT '',`Info3` varchar(300) DEFAULT '',`Info4` varchar(300) DEFAULT '',`Info5` varchar(300) DEFAULT '',`QuoteValidFor` int NOT NULL DEFAULT '7',`CashCustomer` varchar(15) NOT NULL DEFAULT 'CASH',`CashAcc` varchar(8) NOT NULL DEFAULT '9800000',`VoucherAcc` varchar(8) NOT NULL DEFAULT '9800000',`CreditCardAcc` varchar(8) NOT NULL DEFAULT '9800000',`DebitCardAcc` varchar(8) NOT NULL DEFAULT '9800000',`ChequeAcc` varchar(8) NOT NULL DEFAULT '9800000',`CashupVarianceAcc` varchar(8) NOT NULL DEFAULT '9601000',`StockVarianceAcc` varchar(8) NOT NULL DEFAULT '2150000',`OrderCustomer` varchar(8) NOT NULL DEFAULT 'CASH',`CashDropAcc` varchar(8) NOT NULL DEFAULT '9800000',`SupplierControlAcc` varchar(8) NOT NULL DEFAULT '9000000',`AccrualAcc` varchar(8) NOT NULL DEFAULT '9100000',`SalesAcc` varchar(8) NOT NULL DEFAULT '1000000',`AdjustementAcc` varchar(8) NOT NULL DEFAULT '2100000',`COSAcc` varchar(8) NOT NULL DEFAULT '2000000',`InventoryAcc` varchar(8) NOT NULL DEFAULT '7700000',`SupplierCBAcc` varchar(8) NOT NULL DEFAULT '2700000',`CustomerControlAcc` varchar(8) NOT NULL DEFAULT '8000000',`CustomerCBAcc` varchar(8) NOT NULL DEFAULT '3550000',`CustomerInterestAcc` varchar(8) NOT NULL DEFAULT '2750000',`TaxControlAcc` varchar(8) NOT NULL DEFAULT '9500000',`TaxProvisionAcc` varchar(8) NOT NULL DEFAULT '9510000',`AccuralAcc` varchar(8) DEFAULT '9100000',`DefSupervisorLogin` varchar(20) NOT NULL DEFAULT 'Admin',`code1` varchar(7) NOT NULL DEFAULT 'INV',`code2` varchar(7) NOT NULL DEFAULT 'CRN',`code3` varchar(7) NOT NULL DEFAULT 'QIN',`code4` varchar(7) NOT NULL DEFAULT 'SON',`code5` varchar(7) NOT NULL DEFAULT 'PIO',`code6` varchar(7) NOT NULL DEFAULT 'REC',`code7` varchar(7) NOT NULL DEFAULT 'PON',`code8` varchar(7) NOT NULL DEFAULT 'GRC',`code9` varchar(7) NOT NULL DEFAULT 'SIN',`code10` varchar(7) NOT NULL DEFAULT 'RDN',`code11` varchar(7) NOT NULL DEFAULT 'CNS',`OrderCust` varchar(6) NOT NULL DEFAULT 'CASH',`AllowLaybye` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowProfoma` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowCancel` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowPayoutIn` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowAccountPayment` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowSuspend` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowResume` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowReturn` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowQuoteList` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowDel` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowCashup` enum('Y','N') NOT NULL DEFAULT 'Y',`AllowPLU` enum('Y','N') NOT NULL DEFAULT 'N',`CreditCard` enum('Y','N') NOT NULL DEFAULT 'Y',`DebitCard` enum('Y','N') NOT NULL DEFAULT 'Y',`Cheque` enum('Y','N') NOT NULL DEFAULT 'Y',`Voucher` enum('Y','N') NOT NULL DEFAULT 'Y',`CurrencySymbol` varchar(45) DEFAULT 'R',`DiscountTax` varchar(45) DEFAULT '15',`StatementComment` varchar(1000) DEFAULT 'Statement Comment',`StatementMsg` varchar(1000) DEFAULT 'This message prints when the customer balance is within their terms',`DiscountAcc` varchar(8) DEFAULT '9750000',`POSEmail` enum('Y','N') DEFAULT 'N',`AutoGenCusCodes` int DEFAULT '0',`AutoGenInvCodes` int DEFAULT '0',`AutoGenSupCodes` int DEFAULT '0',`culture_info` varchar(20) DEFAULT 'en-ZA',`com_logo` longblob,`zapper_acc` varchar(45) DEFAULT '9800000',`snapscan_acc` varchar(45) DEFAULT '9800000',`fnb_qr_acc` varchar(45) DEFAULT '9800000',`ubereats_acc` varchar(45) DEFAULT '9800000',`delivery_acc` varchar(45) DEFAULT '9800000',`save_inoives` int DEFAULT '0',`negative_stock` int DEFAULT '0',`emailsender` varchar(500) DEFAULT 'someone@someone.com',`emailsubject` varchar(500) DEFAULT 'subject',`emailbody` varchar(1000) DEFAULT 'Email',`cus_invoice_incl` int DEFAULT '0',`sup_invoice_excl` int DEFAULT '0',`SupPrefix` varchar(7) DEFAULT 'SUP',`InvPrefix` varchar(7) DEFAULT 'INV',`CusPrefix` varchar(7) DEFAULT 'CUS',`PayoutPrefix` varchar(7) DEFAULT 'PAY',`max_windows` int DEFAULT '1',`def_color` varchar(500) DEFAULT 'White',`alt_color` varchar(500) DEFAULT 'LightGray',`store_first` int DEFAULT '0',`NegStockMan` int DEFAULT '0',`branch_store` int DEFAULT '0',`cashup_type` varchar(500) DEFAULT 'Till Based Cashup',`defult_vat` varchar(45) DEFAULT '001',`approve_first` int DEFAULT '0',`activate_back_orders` int DEFAULT '0',`change_pop_up` int DEFAULT '0',`show_item_code` int DEFAULT '0',`PrintDeliveryNote` int DEFAULT '0',`SyncPO` int DEFAULT '0',`show_plu` int DEFAULT '0',`other_pos` int DEFAULT '0',`email_body` varchar(3000) DEFAULT 'Good day\\r\\nI hope this email find you well.\\r\\nPlease find attached invoice.',`user_multicurrency` int DEFAULT '0',`ho_trans` int DEFAULT '0',`4custaPath` varchar(345) DEFAULT NULL,`gross_salary` varchar(9) DEFAULT '0000000',`loan` varchar(9) DEFAULT '0000000',`medical_aid` varchar(9) DEFAULT '0000000',`iou` varchar(9) DEFAULT '0000000',`uniform` varchar(9) DEFAULT '0000000',`rental` varchar(9) DEFAULT '0000000',`union` varchar(9) DEFAULT '0000000',`tax` varchar(9) DEFAULT '0000000',`net_salary` varchar(9) DEFAULT '0000000',`cc_uif` varchar(9) DEFAULT '0000000',`cc_sdl` varchar(9) DEFAULT '0000000',`cc_meibc` varchar(9) DEFAULT '0000000',`misc` varchar(9) DEFAULT '0000000',`cellphone` varchar(9) DEFAULT '0000000',`subsistance` varchar(9) DEFAULT '0000000',`deduct_meibc` varchar(9) DEFAULT '0000000',`non_tax_income` varchar(9) DEFAULT '0000000',`backpay` varchar(9) DEFAULT '0000000',`bargaining_council` varchar(9) DEFAULT '0000000',`funeral_fund` varchar(9) DEFAULT '0000000',`incentive` varchar(9) DEFAULT '0000000',`incentive_payout` varchar(9) DEFAULT '0000000',`bonus` varchar(9) DEFAULT '0000000',`voids` varchar(9) DEFAULT '0000000',`cashup_shortages` varchar(9) DEFAULT '0000000',`promo_slips` varchar(9) DEFAULT '0000000',`breakages` varchar(9) DEFAULT '0000000',`balance` varchar(9) DEFAULT '0000000',`subsistance_deduct` varchar(9) DEFAULT '0000000',`funeral_fund_cc` varchar(9) DEFAULT '0000000',`enhanced_leave_pay` varchar(9) DEFAULT '0000000',`AddAttributes` int DEFAULT '0',`otima_codes` int DEFAULT '0',`payroll_contra` varchar(9) DEFAULT '0000000',`trading_date` date DEFAULT '2001-01-01',`default_remarks` varchar(1000) DEFAULT 'PLEASE NOTE IF YOU DO NOT AGREE WITH THE PRICE KINDLY CONTACT THE REQUESTER AND DO NOT SUPPLY',`print_supporting_doc` int DEFAULT '0',`use_smart_invoice` int DEFAULT '0',`use_grn_price` int DEFAULT '0',`direct_smart` int DEFAULT '0',`normal_statement` int DEFAULT '0',`use_br` int DEFAULT '0',`use_inclusive` int DEFAULT '0',`update_db` int DEFAULT '0',`exchange_rate_key` varchar(100) DEFAULT '',`show_cost_price_ibt` int DEFAULT '0',`tender_sell` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblparameters2` (`ID` int NOT NULL AUTO_INCREMENT,`consolidation_used` tinyint DEFAULT NULL,`consolidation_db` varchar(100) DEFAULT NULL,`produc_recon` int DEFAULT '0',`pay_method_1` varchar(20) DEFAULT 'Card',`pay_method_2` varchar(20) DEFAULT 'EFT',`pay_method_3` varchar(20) DEFAULT 'Cheque',`pay_method_4` varchar(20) DEFAULT 'Voucher',`pay_method_5` varchar(20) DEFAULT 'Snap Scan',`pay_method_6` varchar(20) DEFAULT 'Zapper',`pay_method_7` varchar(20) DEFAULT 'Extra',`pay_method_8` varchar(20) DEFAULT 'Offline Card',`pay_method_9` varchar(20) DEFAULT 'FNB QR Code',`pending_batch` int DEFAULT '0',`pending_payment` int DEFAULT '0',`UseActualCost` int DEFAULT '0',`ibt_printer` varchar(200) DEFAULT '',`store_tpin` varchar(45) DEFAULT '',`store_bhfId` varchar(45) DEFAULT '000',`user_smart_invoice` int DEFAULT '0',`loro_org_id` varchar(128) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblparms` (`ID` int NOT NULL AUTO_INCREMENT,`vat_vendor` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpastelmultistoretrn` (`StoreCode` text,`InvGroup` text,`ItemCode` text,`Bin` text,`LastInvDate` text,`LastPurchDate` text,`LastPurchAmt` double DEFAULT NULL,`ReorderLevel` int DEFAULT NULL,`MaximumLevel` int DEFAULT NULL,`OpeningQty` double DEFAULT NULL,`ActualQty` double DEFAULT NULL,`StoreSnapShot` double DEFAULT NULL,`SellExcl01` double DEFAULT NULL,`SellExcl02` double DEFAULT NULL,`SellExcl03` double DEFAULT NULL,`SellExcl04` double DEFAULT NULL,`SellExcl05` double DEFAULT NULL,`SellExcl06` double DEFAULT NULL,`SellExcl07` double DEFAULT NULL,`SellExcl08` double DEFAULT NULL,`SellExcl09` double DEFAULT NULL,`SellExcl10` double DEFAULT NULL,`SellIncl01` double DEFAULT NULL,`SellIncl02` double DEFAULT NULL,`SellIncl03` double DEFAULT NULL,`SellIncl04` double DEFAULT NULL,`SellIncl05` double DEFAULT NULL,`SellIncl06` double DEFAULT NULL,`SellIncl07` double DEFAULT NULL,`SellIncl08` double DEFAULT NULL,`SellIncl09` double DEFAULT NULL,`SellIncl10` double DEFAULT NULL,`SpecialPriceExcl` double DEFAULT NULL,`SpecialPriceIncl` double DEFAULT NULL,`SpecialStartDate` text,`SpecailEndDate` text,`NewExcl01` double DEFAULT NULL,`NewExcl02` double DEFAULT NULL,`NewExcl03` double DEFAULT NULL,`NewExcl04` double DEFAULT NULL,`NewExcl05` double DEFAULT NULL,`NewExcl06` double DEFAULT NULL,`NewExcl07` double DEFAULT NULL,`NewExcl08` double DEFAULT NULL,`NewExcl09` double DEFAULT NULL,`NewExcl10` double DEFAULT NULL,`NewIncl01` double DEFAULT NULL,`NewIncl02` double DEFAULT NULL,`NewIncl03` double DEFAULT NULL,`NewIncl04` double DEFAULT NULL,`NewIncl05` double DEFAULT NULL,`NewIncl06` double DEFAULT NULL,`NewIncl07` double DEFAULT NULL,`NewIncl08` double DEFAULT NULL,`NewIncl09` double DEFAULT NULL,`NewIncl10` double DEFAULT NULL,`CostThis01` double DEFAULT NULL,`CostThis02` double DEFAULT NULL,`CostThis03` double DEFAULT NULL,`CostThis04` double DEFAULT NULL,`CostThis05` double DEFAULT NULL,`CostThis06` double DEFAULT NULL,`CostThis07` double DEFAULT NULL,`CostThis08` double DEFAULT NULL,`CostThis09` double DEFAULT NULL,`CostThis10` double DEFAULT NULL,`CostThis11` double DEFAULT NULL,`CostThis12` double DEFAULT NULL,`CostThis13` double DEFAULT NULL,`QtyBuyThis01` double DEFAULT NULL,`QtyBuyThis02` double DEFAULT NULL,`QtyBuyThis03` double DEFAULT NULL,`QtyBuyThis04` double DEFAULT NULL,`QtyBuyThis05` double DEFAULT NULL,`QtyBuyThis06` double DEFAULT NULL,`QtyBuyThis07` double DEFAULT NULL,`QtyBuyThis08` double DEFAULT NULL,`QtyBuyThis09` double DEFAULT NULL,`QtyBuyThis10` double DEFAULT NULL,`QtyBuyThis11` double DEFAULT NULL,`QtyBuyThis12` double DEFAULT NULL,`QtyBuyThis13` double DEFAULT NULL,`QtyAdjustThis01` double DEFAULT NULL,`QtyAdjustThis02` double DEFAULT NULL,`QtyAdjustThis03` double DEFAULT NULL,`QtyAdjustThis04` double DEFAULT NULL,`QtyAdjustThis05` double DEFAULT NULL,`QtyAdjustThis06` double DEFAULT NULL,`QtyAdjustThis07` double DEFAULT NULL,`QtyAdjustThis08` double DEFAULT NULL,`QtyAdjustThis09` double DEFAULT NULL,`QtyAdjustThis10` double DEFAULT NULL,`QtyAdjustThis11` double DEFAULT NULL,`QtyAdjustThis12` double DEFAULT NULL,`QtyAdjustThis13` double DEFAULT NULL,`QtySellThis01` double DEFAULT NULL,`QtySellThis02` double DEFAULT NULL,`QtySellThis03` double DEFAULT NULL,`QtySellThis04` double DEFAULT NULL,`QtySellThis05` double DEFAULT NULL,`QtySellThis06` double DEFAULT NULL,`QtySellThis07` double DEFAULT NULL,`QtySellThis08` double DEFAULT NULL,`QtySellThis09` double DEFAULT NULL,`QtySellThis10` double DEFAULT NULL,`QtySellThis11` double DEFAULT NULL,`QtySellThis12` double DEFAULT NULL,`QtySellThis13` double DEFAULT NULL,`AmtSellThis01` double DEFAULT NULL,`AmtSellThis02` double DEFAULT NULL,`AmtSellThis03` double DEFAULT NULL,`AmtSellThis04` double DEFAULT NULL,`AmtSellThis05` double DEFAULT NULL,`AmtSellThis06` double DEFAULT NULL,`AmtSellThis07` double DEFAULT NULL,`AmtSellThis08` double DEFAULT NULL,`AmtSellThis09` double DEFAULT NULL,`AmtSellThis10` double DEFAULT NULL,`AmtSellThis11` double DEFAULT NULL,`AmtSellThis12` double DEFAULT NULL,`AmtSellThis13` double DEFAULT NULL,`CostLast` double DEFAULT NULL,`QtyBuyLast` double DEFAULT NULL,`QtyAdjustLast` double DEFAULT NULL,`QtySellLast` double DEFAULT NULL,`AmtSellLast` double DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpayoutreasons` (`idx` int NOT NULL AUTO_INCREMENT,`Reason` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblpayouts` (`idx` int NOT NULL AUTO_INCREMENT,`Amount` decimal(19,2) DEFAULT NULL,`Reason` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Cashier` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Manager` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Datetime` datetime DEFAULT NULL,`CashedUp` tinyint DEFAULT '0',`Type` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`AccountNum` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblpendingpricechange` (`ID` int NOT NULL AUTO_INCREMENT,`category` varchar(45) DEFAULT NULL,`item_code` varchar(45) DEFAULT NULL,`gp` decimal(10,2) DEFAULT '0.00',`cost_price` decimal(10,2) DEFAULT '0.00',`exclprice` decimal(10,2) DEFAULT '0.00',`inclprice` decimal(10,2) DEFAULT '0.00',`newexclprice` decimal(10,2) DEFAULT '0.00',`newinclprice` decimal(10,2) DEFAULT '0.00',`tax` decimal(10,2) DEFAULT '0.00',`select_check` int DEFAULT '0',`store` varchar(4) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblperiods` (`period` varchar(50) NOT NULL,`period_start` datetime DEFAULT NULL,`period_end` datetime DEFAULT NULL,`finalised` tinyint DEFAULT NULL,`recon` tinyint DEFAULT NULL,PRIMARY KEY (`period`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpossettings` (`ID` int NOT NULL AUTO_INCREMENT,`till_num` varchar(100) DEFAULT '001',`printer_1` varchar(100) DEFAULT NULL,`printer_2` varchar(100) DEFAULT NULL,`printer_3` varchar(100) DEFAULT NULL,`printer_4` varchar(100) DEFAULT NULL,`printer_5` varchar(100) DEFAULT NULL,`printer_6` varchar(100) DEFAULT NULL,`printer_7` varchar(100) DEFAULT NULL,`copy_1` int DEFAULT '1',`copy_2` int DEFAULT '1',`copy_3` int DEFAULT '1',`copy_4` int DEFAULT '1',`copy_5` int DEFAULT '1',`copy_6` int DEFAULT '1',`copy_7` int DEFAULT '1',`auto_1` int DEFAULT '0',`auto_2` int DEFAULT '0',`auto_3` int DEFAULT '0',`auto_4` int DEFAULT '0',`auto_5` int DEFAULT '0',`auto_6` int DEFAULT '0',`auto_7` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricechangehistory` (`ID` int NOT NULL AUTO_INCREMENT,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`user_id` varchar(45) DEFAULT NULL,`item_code` varchar(45) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,`old_incl` decimal(10,2) DEFAULT '0.00',`old_excl` decimal(10,2) DEFAULT '0.00',`new_incl` decimal(10,2) DEFAULT '0.00',`new_excl` decimal(10,2) DEFAULT '0.00',`store` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=22 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricechangepending` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(45) DEFAULT NULL,`new_price_excl` decimal(65,2) DEFAULT '0.00',`new_price_incl` decimal(65,2) DEFAULT '0.00',`markup` decimal(65,2) DEFAULT '0.00',`store` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricelist` (`id` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=11 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricelists` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`price_code` varchar(3) DEFAULT '001',`price` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=891 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricemove` (`id` int NOT NULL AUTO_INCREMENT,`item_code` varchar(45) DEFAULT NULL,`store_code` varchar(45) DEFAULT NULL,`group_num` varchar(45) DEFAULT NULL,`last_purchase_date` date DEFAULT '2000-01-01',`last_sale_date` date DEFAULT '2000-01-01',`last_purchase_amnt` decimal(18,4) DEFAULT '0.0000',`opening_qty` decimal(18,4) DEFAULT '0.0000',`reorder_min` decimal(18,4) DEFAULT '0.0000',`reorder_max` decimal(18,4) DEFAULT '0.0000',`selling_incl_1` decimal(18,4) DEFAULT '0.0000',`selling_incl_2` decimal(18,4) DEFAULT '0.0000',`selling_incl_3` decimal(18,4) DEFAULT '0.0000',`selling_incl_4` decimal(18,4) DEFAULT '0.0000',`selling_incl_5` decimal(18,4) DEFAULT '0.0000',`selling_incl_6` decimal(18,4) DEFAULT '0.0000',`selling_incl_7` decimal(18,4) DEFAULT '0.0000',`selling_incl_8` decimal(18,4) DEFAULT '0.0000',`selling_incl_9` decimal(18,4) DEFAULT '0.0000',`selling_incl_10` decimal(18,4) DEFAULT '0.0000',`special_price_incl` decimal(18,4) DEFAULT '0.0000',`selling_excl_1` decimal(18,4) DEFAULT '0.0000',`selling_excl_2` decimal(18,4) DEFAULT '0.0000',`selling_excl_3` decimal(18,4) DEFAULT '0.0000',`selling_excl_4` decimal(18,4) DEFAULT '0.0000',`selling_excl_5` decimal(18,4) DEFAULT '0.0000',`selling_excl_6` decimal(18,4) DEFAULT '0.0000',`selling_excl_7` decimal(18,4) DEFAULT '0.0000',`selling_excl_8` decimal(18,4) DEFAULT '0.0000',`selling_excl_9` decimal(18,4) DEFAULT '0.0000',`selling_excl_10` decimal(18,4) DEFAULT '0.0000',`special_price_excl` decimal(18,4) DEFAULT '0.0000',`cost_this_01` decimal(18,4) DEFAULT '0.0000',`cost_this_02` decimal(18,4) DEFAULT '0.0000',`cost_this_03` decimal(18,4) DEFAULT '0.0000',`cost_this_04` decimal(18,4) DEFAULT '0.0000',`cost_this_05` decimal(18,4) DEFAULT '0.0000',`cost_this_06` decimal(18,4) DEFAULT '0.0000',`cost_this_07` decimal(18,4) DEFAULT '0.0000',`cost_this_08` decimal(18,4) DEFAULT '0.0000',`cost_this_09` decimal(18,4) DEFAULT '0.0000',`cost_this_10` decimal(18,4) DEFAULT '0.0000',`cost_this_11` decimal(18,4) DEFAULT '0.0000',`cost_this_12` decimal(18,4) DEFAULT '0.0000',`cost_this_13` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_01` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_02` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_03` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_04` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_05` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_06` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_07` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_08` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_09` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_10` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_11` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_12` decimal(18,4) DEFAULT '0.0000',`qty_buy_this_13` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_01` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_02` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_03` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_04` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_05` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_06` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_07` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_08` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_09` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_10` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_11` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_12` decimal(18,4) DEFAULT '0.0000',`qty_adjust_this_13` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_01` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_02` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_03` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_04` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_05` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_06` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_07` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_08` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_09` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_10` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_11` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_12` decimal(18,4) DEFAULT '0.0000',`qty_sell_this_13` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_01` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_02` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_03` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_04` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_05` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_06` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_07` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_08` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_09` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_10` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_11` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_12` decimal(18,4) DEFAULT '0.0000',`amnt_sell_this_13` decimal(18,4) DEFAULT '0.0000',`cost_last` decimal(18,4) DEFAULT '0.0000',`qty_buy_last` decimal(18,4) DEFAULT '0.0000',`qty_adjust_last` decimal(18,4) DEFAULT '0.0000',`qty_sell_last` decimal(18,4) DEFAULT '0.0000',`amt_sell_last` decimal(18,4) DEFAULT '0.0000',`status` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`main_item_code` varchar(100) DEFAULT '',`special_date_from` date DEFAULT '2000-01-01',`special_date_to` date DEFAULT '2000-01-01',`esl_code` varchar(45) DEFAULT NULL,`esl_template_code` varchar(45) DEFAULT NULL,`supplier_code` varchar(45) DEFAULT NULL,`hide_loop_pos` int DEFAULT '0',`t11` int DEFAULT '0',`t12` int DEFAULT '0',`t13` int DEFAULT '0',`t14` int DEFAULT '0',`t15` int DEFAULT '0',`t16` int DEFAULT '0',`t17` int DEFAULT '0',`t18` int DEFAULT '0',`t19` int DEFAULT '0',`t20` int DEFAULT '0',`t21` int DEFAULT '0',`t22` int DEFAULT '0',`t23` int DEFAULT '0',`t24` int DEFAULT '0',`t25` int DEFAULT '0',`t26` int DEFAULT '0',`t27` int DEFAULT '0',`t28` int DEFAULT '0',`t29` int DEFAULT '0',`t30` int DEFAULT '0',`t31` int DEFAULT '0',`t32` int DEFAULT '0',`t33` int DEFAULT '0',`t34` int DEFAULT '0',`t35` int DEFAULT '0',`t36` int DEFAULT '0',`t37` int DEFAULT '0',`t38` int DEFAULT '0',`t39` int DEFAULT '0',`t40` int DEFAULT '0',`t41` int DEFAULT '0',`t42` int DEFAULT '0',`t43` int DEFAULT '0',`t44` int DEFAULT '0',`t45` int DEFAULT '0',`t46` int DEFAULT '0',`t47` int DEFAULT '0',`t48` int DEFAULT '0',`t49` int DEFAULT '0',`t50` int DEFAULT '0',PRIMARY KEY (`id`)) ENGINE=InnoDB AUTO_INCREMENT=14934 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpricepromo` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`price_code` varchar(3) DEFAULT '001',`price` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblprices` (`stockcode` varchar(50) NOT NULL,`excl_avg_cost` decimal(19,2) DEFAULT NULL,`incl_avg_cost` decimal(19,2) DEFAULT NULL,`excl_last_cost` decimal(19,2) DEFAULT NULL,`incl_last_cost` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`gp` decimal(19,2) DEFAULT NULL,`markup` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_selling2` decimal(19,2) DEFAULT NULL,`gp2` decimal(19,2) DEFAULT NULL,`markup2` decimal(19,2) DEFAULT NULL,`incl_selling2` decimal(19,2) DEFAULT NULL,`excl_selling3` decimal(19,2) DEFAULT NULL,`gp3` decimal(19,2) DEFAULT NULL,`markup3` decimal(19,2) DEFAULT NULL,`incl_selling3` decimal(19,2) DEFAULT NULL,`excl_selling4` decimal(19,2) DEFAULT NULL,`gp4` decimal(19,2) DEFAULT NULL,`markup4` decimal(19,2) DEFAULT NULL,`incl_selling4` decimal(19,2) DEFAULT NULL,`excl_selling5` decimal(19,2) DEFAULT NULL,`gp5` decimal(19,2) DEFAULT NULL,`markup5` decimal(19,2) DEFAULT NULL,`incl_selling5` decimal(19,2) DEFAULT NULL,`excl_selling6` decimal(19,2) DEFAULT NULL,`gp6` decimal(19,2) DEFAULT NULL,`markup6` decimal(19,2) DEFAULT NULL,`incl_selling6` decimal(19,2) DEFAULT NULL,`excl_selling7` decimal(19,2) DEFAULT NULL,`gp7` decimal(19,2) DEFAULT NULL,`markup7` decimal(19,2) DEFAULT NULL,`incl_selling7` decimal(19,2) DEFAULT NULL,`excl_selling8` decimal(19,2) DEFAULT NULL,`gp8` decimal(19,2) DEFAULT NULL,`markup8` decimal(19,2) DEFAULT NULL,`incl_selling8` decimal(19,2) DEFAULT NULL,`target_cost` decimal(19,2) DEFAULT NULL,`target_gp` decimal(19,2) DEFAULT NULL,`target_gp2` decimal(19,2) DEFAULT NULL,`target_gp3` decimal(19,2) DEFAULT NULL,`target_gp4` decimal(19,2) DEFAULT NULL,`target_gp5` decimal(19,2) DEFAULT NULL,`target_gp6` decimal(19,2) DEFAULT NULL,`target_gp7` decimal(19,2) DEFAULT NULL,`target_gp8` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`stockcode`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblprinters` (`ID` int NOT NULL AUTO_INCREMENT,`user` varchar(500) DEFAULT '',`printer_name` varchar(500) DEFAULT '',`option_type` varchar(45) DEFAULT '',`cash_drawer` varchar(500) DEFAULT 'Microsoft Print to PDF',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=13870 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblproduct` (`uid` int NOT NULL AUTO_INCREMENT,`cycleTime` varchar(255) NOT NULL,`targetTime` varchar(255) NOT NULL,`name` varchar(255) NOT NULL,`weight` varchar(255) NOT NULL,`volume` varchar(255) NOT NULL,`photoURL` varchar(255) NOT NULL,`code` varchar(255) NOT NULL,`coolTime` varchar(255) NOT NULL,`chargingTime` varchar(255) NOT NULL,`cavity` varchar(255) NOT NULL,`configuration` varchar(255) NOT NULL,`configQTY` varchar(255) NOT NULL,`palletQty` varchar(255) NOT NULL,`testMachine` varchar(255) NOT NULL,`masterBatch` varchar(255) NOT NULL,`active` varchar(255) NOT NULL,`creationDate` varchar(255) NOT NULL,`color` varchar(255) NOT NULL,`mainProduct` varchar(100) DEFAULT NULL,PRIMARY KEY (`uid`)) ENGINE=InnoDB AUTO_INCREMENT=39 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblproductattributes` (`ID` int NOT NULL AUTO_INCREMENT,`main_item` varchar(100) DEFAULT NULL,`item_code` varchar(100) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=6 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpromotionlist` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`description` varchar(45) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=21 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblprompricelists` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(100) DEFAULT NULL,`price_code` varchar(3) DEFAULT '001',`price` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=357 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpurchaseorder` (`quote_number` varchar(10) NOT NULL,`total` decimal(18,2) DEFAULT NULL,`vat_total` decimal(18,2) DEFAULT NULL,`sub_total` decimal(18,2) DEFAULT NULL,`customer` varchar(50) DEFAULT NULL,`approved` tinyint DEFAULT NULL,`date` date DEFAULT NULL,`user_name` varchar(100) DEFAULT NULL,`comments` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`picked` tinyint DEFAULT NULL,`invoice` tinyint DEFAULT NULL,PRIMARY KEY (`quote_number`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblpurchaseorderitems` (`order_num` varchar(10) NOT NULL,`order_line_num` decimal(19,2) DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(45) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,PRIMARY KEY (`order_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblrecipeitems` (`recipecode` varchar(50) DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblrecipelines` (`ID` int NOT NULL AUTO_INCREMENT,`MainItem` varchar(20) DEFAULT NULL,`ItemCode` varchar(20) DEFAULT NULL,`Quantity` decimal(10,2) DEFAULT '0.00',`Cost` decimal(10,2) DEFAULT '0.00',`Store` varchar(3) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblrecipes` (`recipecode` varchar(50) NOT NULL,`description` varchar(200) DEFAULT NULL,PRIMARY KEY (`recipecode`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblrecurring` (`idx` int NOT NULL AUTO_INCREMENT,`acc_num` varchar(50) DEFAULT NULL,`contra_acc_num` varchar(50) DEFAULT NULL,`reference` varchar(50) DEFAULT NULL,`description` longtext,`debit` decimal(19,2) DEFAULT NULL,`credit` decimal(19,2) DEFAULT NULL,`date` varchar(2) DEFAULT NULL,`last_run` date DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblrefundreason` (`idx` int NOT NULL AUTO_INCREMENT,`Reason` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblrefunds` (`idx` int NOT NULL AUTO_INCREMENT,`Till` int DEFAULT NULL,`Date` datetime DEFAULT NULL,`SaleNum` int DEFAULT NULL,`SaleLnNum` int DEFAULT NULL,`Reason` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Qty` decimal(19,2) DEFAULT NULL,`LineTotal` decimal(19,2) DEFAULT NULL,`Username` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`OverRideName` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`cashed_up` tinyint DEFAULT '0',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblrental` (`idx` int NOT NULL AUTO_INCREMENT,`TotalArea` varchar(45) DEFAULT NULL,`AreaCostPSqm` decimal(19,2) DEFAULT '0.00',`Address1` varchar(245) DEFAULT NULL,`Address2` varchar(245) DEFAULT NULL,`NumberProperties` int DEFAULT '1',`ContactPerson` varchar(145) DEFAULT NULL,`IDPassport` varchar(45) DEFAULT NULL,`CellNumber` varchar(45) DEFAULT NULL,`CKNumber` varchar(45) DEFAULT NULL,`CompanyName` varchar(245) DEFAULT NULL,`LesseeAddress1` varchar(245) DEFAULT NULL,`LesseeAddress2` varchar(245) DEFAULT NULL,`AgreementDate` date DEFAULT '2000-01-01',`StartDate` date DEFAULT '2000-01-01',`EndDate` date DEFAULT '2000-01-01',`LeaseDuration` int DEFAULT '12',`IncomingInspectionDate` date DEFAULT '2000-01-01',`OutgoingInspectionDate` date DEFAULT '2000-01-01',`RentalAmount1` decimal(19,2) DEFAULT '0.00',`ValidFrom1` date DEFAULT '2000-01-01',`ValidTo1` date DEFAULT '2000-01-01',`ValidFrom2` date DEFAULT '2000-01-01',`RentalAmount2` decimal(19,2) DEFAULT '0.00',`ValidTo2` date DEFAULT '2000-01-01',`RentalAmount3` decimal(19,2) DEFAULT '0.00',`ValidFrom3` date DEFAULT '2000-01-01',`ValidTo3` date DEFAULT '2000-01-01',`RentalAmount4` decimal(19,2) DEFAULT '0.00',`ValidFrom4` date DEFAULT '2000-01-01',`ValidTo4` date DEFAULT '2000-01-01',`RentalAmount5` decimal(19,2) DEFAULT '0.00',`ValidFrom5` date DEFAULT '2000-01-01',`ValidTo5` date DEFAULT '2000-01-01',`DepositHeldMain` decimal(19,2) DEFAULT '0.00',`DepositReceivedOn` date DEFAULT '2000-01-01',`AnnualEscelation` decimal(19,2) DEFAULT '0.00',`AdditionalRentalAmount1` decimal(19,2) DEFAULT '0.00',`AdditionalDepositHeld1` decimal(19,2) DEFAULT '0.00',`AdditionalDepositReceived1` date DEFAULT '2000-01-01',`AdditionalAnnualEscelaton1` decimal(19,2) DEFAULT '0.00',`AdditionalRentalAmount2` decimal(19,2) DEFAULT '0.00',`AdditionalDepositHeld2` decimal(19,2) DEFAULT '0.00',`AdditionalDepositReceived2` date DEFAULT '2000-01-01',`AdditionalAnnualEscelation2` decimal(19,2) DEFAULT '0.00',`AdditionalRentalAmount3` decimal(19,2) DEFAULT '0.00',`AdditionalDepositHeld3` decimal(19,2) DEFAULT '0.00',`AdditionalDepositReceived3` date DEFAULT '2000-01-01',`AdditionalAnnualEscelation3` decimal(19,2) DEFAULT '0.00',`AdditionalRentalAmount4` decimal(19,2) DEFAULT '0.00',`AdditionalDepositHeld4` decimal(19,2) DEFAULT '0.00',`AdditionalDepositReceived4` date DEFAULT '2000-01-01',`AdditionalAnnualEscelation4` decimal(19,2) DEFAULT '0.00',`AdditionalRentalAmount5` decimal(19,2) DEFAULT '0.00',`AdditionalDepositHeld5` decimal(19,2) DEFAULT '0.00',`AdditionalDepositReceived5` date DEFAULT '2000-01-01',`AdditionalAnnualEscelation5` decimal(19,2) DEFAULT '0.00',`ContractPath` varchar(945) DEFAULT NULL,`FrontViewPath` varchar(945) DEFAULT NULL,`VideoPath` varchar(945) DEFAULT NULL,`LatePaymentFee` decimal(19,2) DEFAULT '0.00',`EarlySettlementFee` decimal(19,2) DEFAULT '0.00',`ContractEndingEmail` varchar(245) DEFAULT NULL,`ContractEndingPeriod` int DEFAULT '2',`PriceChangeEmail` varchar(245) DEFAULT NULL,`PriceChangePeriod` int DEFAULT '2',`Store` varchar(500) DEFAULT '001',`CustomerCode` varchar(45) DEFAULT NULL,`LesseEmail` varchar(345) DEFAULT NULL,`Type` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=29 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblreorder` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(45) DEFAULT NULL,`supplier_code` varchar(45) DEFAULT NULL,`cost_price` decimal(10,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblreport_email_list` (`idx` int NOT NULL AUTO_INCREMENT,`user_id` varchar(45) DEFAULT '',`report_id` varchar(45) DEFAULT '',PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblreportcategory` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(100) DEFAULT NULL,`cat` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblreportcustomercategory` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(100) DEFAULT NULL,`cat` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=22 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblreportheader` (`ID` int NOT NULL AUTO_INCREMENT,  `doc_number` varchar(500) DEFAULT NULL,  `till_num` varchar(3) DEFAULT NULL,  `user_id` varchar(100) DEFAULT NULL,  `shift_num` int DEFAULT '0',  `doc_type` int DEFAULT NULL,  `doc_desc` varchar(20) DEFAULT NULL,  `sale_date` date DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `total_incl` decimal(10,2) DEFAULT '0.00',  `discount` decimal(10,2) DEFAULT '0.00',  `total_tax` decimal(10,2) DEFAULT '0.00',  `change_amnt` decimal(10,2) DEFAULT '0.00',  `customer` varchar(10) DEFAULT NULL,  `sales_code` varchar(10) DEFAULT '',  `total_tender` decimal(10,2) NOT NULL DEFAULT '0.00',  `cash` decimal(10,2) DEFAULT '0.00',  `credit_card` decimal(10,2) DEFAULT '0.00',  `debit_card` decimal(10,2) DEFAULT '0.00',  `cheque` decimal(10,2) DEFAULT '0.00',  `voucher` decimal(10,2) DEFAULT '0.00',  `account` decimal(10,2) DEFAULT '0.00',  `snap_scan` decimal(10,2) DEFAULT '0.00',  `zapper` decimal(10,2) DEFAULT '0.00',  `extra` decimal(10,2) DEFAULT '0.00',  `offline_card` decimal(10,2) DEFAULT '0.00',  `fnb_qr` decimal(10,2) DEFAULT '0.00',  `round_variance` decimal(10,2) DEFAULT '0.00',  `CC_detail` varchar(500) DEFAULT '',  `DC_detail` varchar(500) DEFAULT '',  `CQ_detail` varchar(500) DEFAULT '',  `import_status` int DEFAULT '0',  `cashed_up` int DEFAULT '0',  `store` varchar(3) DEFAULT '001',  `delivery_1` varchar(100) DEFAULT '',  `delivery_2` varchar(100) DEFAULT '',  `delivery_3` varchar(100) DEFAULT '',  `delivery_4` varchar(100) DEFAULT '',  `delivery_5` varchar(100) DEFAULT '',  `contact_name` varchar(100) DEFAULT '',  `customer_VAT_reg` varchar(100) DEFAULT '',  `delivery_status` int DEFAULT '0',  `delivery_date` datetime DEFAULT NULL,  `total_cost` decimal(10,2) DEFAULT '0.00',  `supplier_num` varchar(15) DEFAULT '',  `reference_1` varchar(150) DEFAULT '',  `reference_2` varchar(150) DEFAULT '',  `printed` int DEFAULT '0',  `deliveryTel` varchar(20) DEFAULT '',  `disc_per` decimal(10,2) DEFAULT '0.00',  `excl_invoice` int DEFAULT '0',  `tax_code` varchar(45) DEFAULT '001',  `discount_per` decimal(10,2) DEFAULT '0.00',  `eft` decimal(19,2) DEFAULT '0.00',  `Over_Tendered` decimal(19,2) DEFAULT '0.00',  `Paid` int DEFAULT '0',  `DI` int DEFAULT '0',  `crm` int DEFAULT '0',  `isSpecial` tinyint DEFAULT '0',  `gl_num` varchar(45) DEFAULT '',  `on_hold` int DEFAULT '0',  `delivery_notes` varchar(5000) DEFAULT '',  `invoice_used` int DEFAULT '0',  `weight_total` decimal(10,2) DEFAULT '0.00',  `currency_code` varchar(3) DEFAULT '001',  `exchange_rate` decimal(10,3) DEFAULT '1.000',  `count_num` int DEFAULT '0',  `Reprinted_By` varchar(100) DEFAULT '',  `smart_invoice` int DEFAULT '0',  `smart_invoice_number` varchar(500) DEFAULT '',  `sdcId` varchar(500) DEFAULT '',  `rcptSign` varchar(500) DEFAULT '',  `mrcNo` varchar(500) DEFAULT '',  `vsdcRcptPbctDate` varchar(500) DEFAULT '',  PRIMARY KEY (`ID`),  UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`))",
                @"CREATE TABLE `tblreportlines` (`ID` int NOT NULL AUTO_INCREMENT,  `doc_number` varchar(500) DEFAULT NULL,  `item_code` varchar(100) DEFAULT NULL,  `description` varchar(5000) DEFAULT NULL,  `serialNumber` varchar(100) DEFAULT NULL,  `unit` varchar(25) DEFAULT NULL,  `quantity` decimal(10,2) DEFAULT '0.00',  `excl_price` decimal(10,2) DEFAULT '0.00',  `incl_price` decimal(10,2) DEFAULT '0.00',  `tax` decimal(10,2) DEFAULT '0.00',  `tax_per` decimal(10,2) DEFAULT '0.00',  `incl_line_total` decimal(10,2) DEFAULT '0.00',  `store` varchar(3) DEFAULT '001',  `deposit` decimal(10,2) DEFAULT '0.00',  `total_incl_disc` decimal(10,2) DEFAULT '0.00',  `sale_date` date DEFAULT NULL,  `deliver` varchar(10) NOT NULL DEFAULT '',  `cost_price` decimal(10,2) DEFAULT '0.00',  `tax_type` varchar(20) DEFAULT NULL,  `rep_code` varchar(10) DEFAULT NULL,  `doc_type` varchar(20) DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `customer` varchar(100) DEFAULT NULL,  `category` varchar(200) DEFAULT NULL,  `lot_item` int DEFAULT '0',  `period` varchar(10) DEFAULT NULL,  `type` varchar(1) DEFAULT 'I',  `net_mass` decimal(10,2) DEFAULT '0.00',  `status` int DEFAULT '-1',  `link` int DEFAULT '1',  `link_qty` decimal(10,2) DEFAULT '0.00',  `DI` int DEFAULT '0',  `discount` decimal(19,2) DEFAULT '0.00',  `isSpecial` tinyint DEFAULT '0',  `main_item` varchar(100) DEFAULT '',  PRIMARY KEY (`ID`))",
                @"CREATE TABLE `tblreportsalesheader` (`ID` int NOT NULL AUTO_INCREMENT,  `doc_number` varchar(20) DEFAULT NULL,  `till_num` varchar(3) DEFAULT NULL,  `user_id` int DEFAULT NULL,  `shift_num` int DEFAULT '0',  `doc_type` int DEFAULT NULL,  `doc_desc` varchar(20) DEFAULT NULL,  `sale_date` date DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `total_incl` decimal(10,2) DEFAULT '0.00',  `discount` decimal(10,2) DEFAULT '0.00',  `total_tax` decimal(10,2) DEFAULT '0.00',  `change_amnt` decimal(10,2) DEFAULT '0.00',  `customer` varchar(10) DEFAULT NULL,  `sales_code` varchar(10) DEFAULT '',  `total_tender` decimal(10,2) NOT NULL DEFAULT '0.00',  `cash` decimal(10,2) DEFAULT '0.00',  `credit_card` decimal(10,2) DEFAULT '0.00',  `debit_card` decimal(10,2) DEFAULT '0.00',  `cheque` decimal(10,2) DEFAULT '0.00',  `voucher` decimal(10,2) DEFAULT '0.00',  `account` decimal(10,2) DEFAULT '0.00',  `snap_scan` decimal(10,2) DEFAULT '0.00',  `zapper` decimal(10,2) DEFAULT '0.00',  `extra` decimal(10,2) DEFAULT '0.00',  `offline_card` decimal(10,2) DEFAULT '0.00',  `fnb_qr` decimal(10,2) DEFAULT '0.00',  `round_variance` decimal(10,2) DEFAULT '0.00',  `CC_detail` varchar(500) DEFAULT '',  `DC_detail` varchar(500) DEFAULT '',  `CQ_detail` varchar(500) DEFAULT '',  `import_status` int DEFAULT '0',  `cashed_up` int DEFAULT '0',  `store` varchar(3) DEFAULT '001',  `delivery_1` varchar(100) DEFAULT '',  `delivery_2` varchar(100) DEFAULT '',  `delivery_3` varchar(100) DEFAULT '',  `delivery_4` varchar(100) DEFAULT '',  `delivery_5` varchar(100) DEFAULT '',  `contact_name` varchar(100) DEFAULT '',  `customer_VAT_reg` varchar(100) DEFAULT '',  `delivery_status` int DEFAULT '0',  `delivery_date` timestamp NULL DEFAULT NULL,  `total_cost` decimal(10,2) DEFAULT '0.00',  `supplier_num` varchar(15) DEFAULT '',  `reference_1` varchar(15) DEFAULT '',  `reference_2` varchar(15) DEFAULT '',  `printed` int DEFAULT '0',  `deliveryTel` varchar(20) DEFAULT '',  `disc_per` decimal(10,2) DEFAULT '0.00',  PRIMARY KEY (`ID`),  UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`))",
                @"CREATE TABLE `tblreportsaleslines` (`ID` int NOT NULL AUTO_INCREMENT,  `doc_number` varchar(20) DEFAULT NULL,  `item_code` varchar(100) DEFAULT NULL,  `description` varchar(5000) DEFAULT NULL,  `serialNumber` varchar(100) DEFAULT NULL,  `unit` varchar(25) DEFAULT NULL,  `quantity` decimal(10,3) DEFAULT '0.000',  `excl_price` decimal(10,3) DEFAULT '0.000',  `incl_price` decimal(10,3) DEFAULT '0.000',  `tax` decimal(10,3) DEFAULT '0.000',  `tax_per` decimal(10,3) DEFAULT '0.000',  `incl_line_total` decimal(10,3) DEFAULT '0.000',  `store` varchar(3) DEFAULT '001',  `deposit` decimal(10,2) DEFAULT '0.00',  `total_incl_disc` decimal(10,2) DEFAULT '0.00',  `sale_date` date DEFAULT NULL,  `deliver` enum('Y','N') NOT NULL DEFAULT 'N',  `cost_price` decimal(10,2) DEFAULT '0.00',  `tax_type` int DEFAULT NULL,  `rep_code` char(5) DEFAULT NULL,  `doc_type` varchar(20) DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `customer` varchar(100) DEFAULT NULL,  `category` varchar(200) DEFAULT NULL,  `lot_item` enum('Y','N') DEFAULT 'N',  `period` varchar(10) DEFAULT NULL,  `type` varchar(1) DEFAULT 'I',  `net_mass` decimal(10,2) DEFAULT '0.00',  PRIMARY KEY (`ID`))",
                @"CREATE TABLE `tblreportsettings` (`ID` int NOT NULL AUTO_INCREMENT,`report_name` varchar(45) DEFAULT NULL,`exclude_zero_acc` int DEFAULT '0',`include_opening_bal` int DEFAULT '0',`period_1` int DEFAULT '0',`period_2` int DEFAULT '11',`customer_from` varchar(100) DEFAULT '',`customer_to` varchar(100) DEFAULT 'ZZZZZZZZZZ',`doc_from` varchar(100) DEFAULT '',`doc_to` varchar(100) DEFAULT 'ZZZZZZZZZZ',`date_from` date DEFAULT '2024-01-01',`date_to` date DEFAULT '2024-01-01',`support_document` int DEFAULT '0',`store_from` varchar(500) DEFAULT '001',`store_to` varchar(500) DEFAULT '001',`print_to` varchar(1000) DEFAULT '',`sequence_doc` varchar(1000) DEFAULT '',`user` varchar(1000) DEFAULT NULL,`period_from` varchar(1000) DEFAULT NULL,`period_to` varchar(1000) DEFAULT NULL,`range_re` varchar(1000) DEFAULT NULL,`last_year` int DEFAULT '0',`cat_from` varchar(1000) DEFAULT NULL,`cat_to` varchar(1000) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=19898 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsafedrop` (`idx` int NOT NULL AUTO_INCREMENT,`10c` decimal(19,2) DEFAULT NULL,`20c` decimal(19,2) DEFAULT NULL,`50c` decimal(19,2) DEFAULT NULL,`R1` decimal(19,2) DEFAULT NULL,`R2` decimal(19,2) DEFAULT NULL,`R5` decimal(19,2) DEFAULT NULL,`R10` decimal(19,2) DEFAULT NULL,`R20` decimal(19,2) DEFAULT NULL,`R50` decimal(19,2) DEFAULT NULL,`R100` decimal(19,2) DEFAULT NULL,`R200` decimal(19,2) DEFAULT NULL,`total` decimal(19,2) DEFAULT NULL,`cashupUp` tinyint DEFAULT '0',`DropDate` datetime DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsale` (`salelnnr` int DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`discount_value` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`type` varchar(100) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsales_history` (`salenum` varchar(10) NOT NULL,`excl_total` decimal(19,2) DEFAULT NULL,`vat_total` decimal(19,2) DEFAULT NULL,`incl_total` decimal(19,2) DEFAULT NULL,`tender_total` decimal(19,2) DEFAULT NULL,`change` decimal(19,2) DEFAULT NULL,`cash` decimal(19,2) DEFAULT NULL,`card` decimal(19,2) DEFAULT NULL,`eft` decimal(19,2) DEFAULT NULL,`account` decimal(19,2) DEFAULT NULL,`acc_num` varchar(15) DEFAULT NULL,`date` date DEFAULT NULL,`processed` tinyint DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`cb` tinyint DEFAULT NULL,PRIMARY KEY (`salenum`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsales_history_items` (`sale_num` varchar(10) DEFAULT NULL,`salelnnum` int DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`discount_value` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`type` varchar(100) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsales_history_items_bak` (`sale_num` varchar(10) DEFAULT NULL,`salelnnum` int DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`discount_value` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`type` varchar(100) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsalesattributes` (`ID` int NOT NULL AUTO_INCREMENT,`invoice_num` varchar(100) DEFAULT NULL,`user_name` varchar(1000) DEFAULT NULL,`main_item` varchar(100) DEFAULT NULL,`sub_item` varchar(100) DEFAULT NULL,`sub_item_qty` decimal(10,3) DEFAULT '0.000',PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsalesheader` (`ID` int NOT NULL AUTO_INCREMENT,  `doc_number` varchar(500) DEFAULT NULL,  `till_num` varchar(3) DEFAULT NULL,  `user_id` varchar(100) DEFAULT NULL,  `shift_num` int DEFAULT '0',  `doc_type` int DEFAULT NULL,  `doc_desc` varchar(20) DEFAULT NULL,  `sale_date` date DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `total_incl` decimal(19,3) DEFAULT '0.000',  `disc_percent` decimal(19,3) DEFAULT '0.000',  `discount` decimal(19,3) DEFAULT '0.000',  `total_tax` decimal(19,3) DEFAULT '0.000',  `change_amnt` decimal(19,3) DEFAULT '0.000',  `customer` varchar(10) DEFAULT '',  `sales_code` varchar(10) DEFAULT '',  `total_tender` decimal(19,3) NOT NULL DEFAULT '0.000',  `cash` decimal(19,3) DEFAULT '0.000',  `credit_card` decimal(19,3) DEFAULT '0.000',  `eft` decimal(19,3) DEFAULT '0.000',  `debit_card` decimal(19,3) DEFAULT '0.000',  `cheque` decimal(19,3) DEFAULT '0.000',  `voucher` decimal(19,3) DEFAULT '0.000',  `account` decimal(19,3) DEFAULT '0.000',  `snap_scan` decimal(19,3) DEFAULT '0.000',  `zapper` decimal(19,3) DEFAULT '0.000',  `extra` decimal(19,3) DEFAULT '0.000',  `offline_card` decimal(19,3) DEFAULT '0.000',  `fnb_qr` decimal(19,3) DEFAULT '0.000',  `round_variance` decimal(19,3) DEFAULT '0.000',  `CC_detail` varchar(500) DEFAULT '',  `DC_detail` varchar(500) DEFAULT '',  `CQ_detail` varchar(500) DEFAULT '',  `import_status` int DEFAULT '0',  `cashed_up` int DEFAULT '0',  `store` varchar(3) DEFAULT '001',  `delivery_1` varchar(100) DEFAULT '',  `delivery_2` varchar(100) DEFAULT '',  `delivery_3` varchar(100) DEFAULT '',  `delivery_4` varchar(100) DEFAULT '',  `delivery_5` varchar(100) DEFAULT '',  `contact_name` varchar(100) DEFAULT '',  `customer_VAT_reg` varchar(100) DEFAULT '',  `delivery_status` int DEFAULT '0',  `delivery_date` datetime DEFAULT NULL,  `total_cost` decimal(19,3) DEFAULT '0.000',  `supplier_num` varchar(15) DEFAULT '',  `reference_1` varchar(150) DEFAULT '',  `reference_2` varchar(150) DEFAULT '',  `printed` int DEFAULT '0',  `deliveryTel` varchar(20) DEFAULT '',  `disc_per` decimal(19,3) DEFAULT '0.000',  `excl_invoice` int DEFAULT '0',  `tax_code` varchar(45) DEFAULT '001',  `discount_per` decimal(19,3) DEFAULT '0.000',  `Over_Tendered` decimal(19,3) DEFAULT '0.000',  `Paid` int DEFAULT '0',  `DI` int DEFAULT '0',  `crm` int DEFAULT '0',  `isSpecial` tinyint DEFAULT '0',  `date_edit` date DEFAULT NULL,  `time_edit` time DEFAULT NULL,  `gl_num` varchar(45) DEFAULT '',  `on_hold` int DEFAULT '0',  `delivery_notes` varchar(5000) DEFAULT '', `ho_sales` int DEFAULT '0',  `approved` int DEFAULT '0',  `weight_total` decimal(19,3) DEFAULT '0.000',  `currency_code` varchar(3) DEFAULT '001',  `exchange_rate` decimal(19,3) DEFAULT '1.000',  `invoice_used` int DEFAULT '0',  `count_num` int DEFAULT '0',  `Reprinted_By` varchar(100) DEFAULT '',  `view_quote` int DEFAULT '0',  `items_total` decimal(19,3) DEFAULT '0.000',  `to_till` int DEFAULT '0',  `to_till1` int DEFAULT '0',  `to_till2` int DEFAULT '0',  `to_till3` int DEFAULT '0',  `to_till4` int DEFAULT '0',  `to_till5` int DEFAULT '0',  `status` varchar(45) DEFAULT 'pending',  `error_send` int DEFAULT '0',  `int_tax` decimal(60,3) DEFAULT '0.000',  `int_total` decimal(60,3) DEFAULT '0.000',  `int_pay` decimal(60,3) DEFAULT '0.000',  `open_status` int DEFAULT '0',  `smart_invoice` int DEFAULT '0',  `smart_invoice_number` varchar(500) DEFAULT '',  `sdcId` varchar(500) DEFAULT '',  `rcptSign` varchar(500) DEFAULT '',  `mrcNo` varchar(500) DEFAULT '',  `vsdcRcptPbctDate` varchar(500) DEFAULT '',  `export_flag` int DEFAULT '0',  `export_country` varchar(100) DEFAULT 'ZM',  `export_currency` varchar(45) DEFAULT 'ZMW',  `export_rate` decimal(60,3) DEFAULT '1.000',  `mtv_flag` int DEFAULT '0',  `lpo_number` varchar(100) DEFAULT '',  `commecial_invoice` int DEFAULT '0',  `zm_tax_code` varchar(45) DEFAULT 'A',  PRIMARY KEY (`ID`),  UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`))",
                @"CREATE TABLE `tblsaleslines` (`ID` int NOT NULL AUTO_INCREMENT,  `discount` decimal(19,2) DEFAULT '0.00',  `pay_type` varchar(100) DEFAULT NULL,  `isSpecial` tinyint DEFAULT '0',  `discount_perc` decimal(10,2) DEFAULT '0.00',  `doc_number` varchar(500) DEFAULT NULL,  `item_code` varchar(100) DEFAULT NULL,  `description` varchar(5000) DEFAULT NULL,  `serialNumber` varchar(100) DEFAULT '',  `unit` varchar(25) DEFAULT '',  `quantity` decimal(10,3) DEFAULT '0.000',  `excl_price` decimal(10,3) DEFAULT '0.000',  `incl_price` decimal(10,3) DEFAULT '0.000',  `tax` decimal(10,3) DEFAULT '0.000',  `tax_per` decimal(10,3) DEFAULT '0.000',  `incl_line_total` decimal(10,3) DEFAULT '0.000',  `store` varchar(3) DEFAULT '001',  `deposit` decimal(10,2) DEFAULT '0.00',  `total_incl_disc` decimal(10,2) DEFAULT '0.00',  `sale_date` date DEFAULT NULL,  `deliver` varchar(10) NOT NULL DEFAULT '',  `cost_price` decimal(10,2) DEFAULT '0.00',  `tax_type` varchar(10) DEFAULT '001',  `rep_code` varchar(10) DEFAULT '',  `doc_type` varchar(20) DEFAULT NULL,  `sale_time` time DEFAULT NULL,  `customer` varchar(100) DEFAULT '',  `category` varchar(200) DEFAULT '',  `lot_item` varchar(20) DEFAULT '0',  `period` varchar(10) DEFAULT '01',  `type` varchar(1) DEFAULT 'I',  `net_mass` decimal(10,2) DEFAULT '0.00',  `status` int DEFAULT '-1',  `link` int DEFAULT '1',  `link_qty` decimal(10,2) DEFAULT '0.00',  `DI` int DEFAULT '0',  `ho_sales` int DEFAULT '0',  `qty_left` decimal(10,3) DEFAULT '0.000',  `DocLinked` varchar(100) DEFAULT '',  `main_item` varchar(100) DEFAULT '',  `supplier` varchar(100) DEFAULT '',  `edit_date` date DEFAULT NULL,  `edit_time` time DEFAULT NULL,  `smart` int DEFAULT '0',  `int_line_excl` decimal(60,3) DEFAULT '0.000',  `int_line_incl` decimal(60,3) DEFAULT '0.000',  `int_line_tax` decimal(60,3) DEFAULT '0.000',  `int_line_total` decimal(60,3) DEFAULT '0.000',  `exchange_rate_line` decimal(60,3) DEFAULT '1.000',  `commission_item` int DEFAULT '0',  `commission_per` decimal(60,3) DEFAULT '0.000',  `com_group` varchar(50) DEFAULT '',  PRIMARY KEY (`ID`),  KEY `idx_saleslines_store_customer_date` (`store`,`customer`,`sale_date`,`doc_type`),  KEY `idx_sales_cover` (`store`,`sale_date`,`doc_type`,`incl_line_total`,`item_code`),  KEY `idx_sales_date_store_doc` (`store`,`sale_date`,`doc_type`))",
                @"CREATE TABLE `tblsalesman` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(45) DEFAULT NULL,`Description` varchar(100) DEFAULT NULL,`BalanceThis01` decimal(10,2) DEFAULT '0.00',`BalanceThis02` decimal(10,2) DEFAULT '0.00',`BalanceThis03` decimal(10,2) DEFAULT '0.00',`BalanceThis04` decimal(10,2) DEFAULT '0.00',`BalanceThis05` decimal(10,2) DEFAULT '0.00',`BalanceThis06` decimal(10,2) DEFAULT '0.00',`BalanceThis07` decimal(10,2) DEFAULT '0.00',`BalanceThis08` decimal(10,2) DEFAULT '0.00',`BalanceThis09` decimal(10,2) DEFAULT '0.00',`BalanceThis10` decimal(10,2) DEFAULT '0.00',`BalanceThis11` decimal(10,2) DEFAULT '0.00',`BalanceThis12` decimal(10,2) DEFAULT '0.00',`BalanceThis13` decimal(10,2) DEFAULT '0.00',`TargetThis01` decimal(10,2) DEFAULT '0.00',`TargetThis02` decimal(10,2) DEFAULT '0.00',`TargetThis03` decimal(10,2) DEFAULT '0.00',`TargetThis04` decimal(10,2) DEFAULT '0.00',`TargetThis05` decimal(10,2) DEFAULT '0.00',`TargetThis06` decimal(10,2) DEFAULT '0.00',`TargetThis07` decimal(10,2) DEFAULT '0.00',`TargetThis08` decimal(10,2) DEFAULT '0.00',`TargetThis09` decimal(10,2) DEFAULT '0.00',`TargetThis10` decimal(10,2) DEFAULT '0.00',`TargetThis11` decimal(10,2) DEFAULT '0.00',`TargetThis12` decimal(10,2) DEFAULT '0.00',`TargetThis13` decimal(10,2) DEFAULT '0.00',`BalanceLast01` decimal(10,2) DEFAULT '0.00',`BalanceLast02` decimal(10,2) DEFAULT '0.00',`BalanceLast03` decimal(10,2) DEFAULT '0.00',`BalanceLast04` decimal(10,2) DEFAULT '0.00',`BalanceLast05` decimal(10,2) DEFAULT '0.00',`BalanceLast06` decimal(10,2) DEFAULT '0.00',`BalanceLast07` decimal(10,2) DEFAULT '0.00',`BalanceLast08` decimal(10,2) DEFAULT '0.00',`BalanceLast09` decimal(10,2) DEFAULT '0.00',`BalanceLast10` decimal(10,2) DEFAULT '0.00',`BalanceLast11` decimal(10,2) DEFAULT '0.00',`BalanceLast12` decimal(10,2) DEFAULT '0.00',`BalanceLast13` decimal(10,2) DEFAULT '0.00',`Blocked` int DEFAULT '0',`TragetAmount01` decimal(10,2) DEFAULT '0.00',`TragetAmount02` decimal(10,2) DEFAULT '0.00',`TragetAmount03` decimal(10,2) DEFAULT '0.00',`TragetAmount04` decimal(10,2) DEFAULT '0.00',`TragetAmount05` decimal(10,2) DEFAULT '0.00',`TargetPer1` decimal(10,2) DEFAULT '0.00',`TargetPer2` decimal(10,2) DEFAULT '0.00',`TargetPer3` decimal(10,2) DEFAULT '0.00',`TargetPer4` decimal(10,2) DEFAULT '0.00',`TargetPer5` decimal(10,2) DEFAULT '0.00',`Image` longblob,`crm_uid` varchar(145) DEFAULT '',`crm_name` varchar(145) DEFAULT '',`crm_surname` varchar(145) DEFAULT '',`crm_email` varchar(145) DEFAULT '',`period` varchar(45) DEFAULT '',`salesAmount` decimal(19,2) DEFAULT '0.00',`hoursWorked` decimal(19,2) DEFAULT '0.00',`newLeads` decimal(19,2) DEFAULT '0.00',`newClients` decimal(19,2) DEFAULT '0.00',`checkIns` decimal(19,2) DEFAULT '0.00',`calls` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=117 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsalesorder` (`quote_number` varchar(10) NOT NULL,`total` decimal(18,2) DEFAULT NULL,`vat_total` decimal(18,2) DEFAULT NULL,`sub_total` decimal(18,2) DEFAULT NULL,`username` varchar(50) DEFAULT NULL,`approved` tinyint DEFAULT NULL,`date` date DEFAULT NULL,`user_name` varchar(100) DEFAULT NULL,`comments` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`picked` tinyint DEFAULT NULL,`invoice` tinyint DEFAULT NULL,PRIMARY KEY (`quote_number`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsalesorderitems` (`order_num` varchar(50) NOT NULL,`order_line_num` decimal(19,2) DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(45) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,PRIMARY KEY (`order_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsalesrepchanges` (`ID` int NOT NULL AUTO_INCREMENT,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`user` varchar(100) DEFAULT NULL,`from_code` varchar(100) DEFAULT NULL,`to_code` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsaved_sale_items` (`saleref` varchar(15) DEFAULT NULL,`salelnnum` int DEFAULT NULL,`stockcode` varchar(50) DEFAULT NULL,`description` varchar(200) DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`discount_value` decimal(19,2) DEFAULT NULL,`excl_selling` decimal(19,2) DEFAULT NULL,`vat` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`excl_line_total` decimal(19,2) DEFAULT NULL,`vat_line_total` decimal(19,2) DEFAULT NULL,`incl_line_total` decimal(19,2) DEFAULT NULL,`excl_cost` decimal(19,2) DEFAULT NULL,`incl_cost` decimal(19,2) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`type` varchar(145) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsaved_sales` (`saleref` varchar(15) NOT NULL,`username` varchar(100) DEFAULT NULL,`date` date DEFAULT NULL,`excl_total` decimal(19,2) DEFAULT NULL,`vat_total` decimal(19,2) DEFAULT NULL,`incl_total` decimal(19,2) DEFAULT NULL,`cust_acc_num` varchar(10) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`cust_name` varchar(145) DEFAULT NULL,`cellphone` varchar(45) DEFAULT NULL,`inUse` tinyint DEFAULT '0',`till` varchar(45) DEFAULT NULL,PRIMARY KEY (`saleref`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsecauth` (`sec_id` int NOT NULL,`inventory` tinyint DEFAULT NULL,`inv_add_new` tinyint DEFAULT NULL,`inv_change_cat` tinyint DEFAULT NULL,`inv_change_cost` tinyint DEFAULT NULL,`inv_change_selling` tinyint DEFAULT NULL,`inv_change_prop` tinyint DEFAULT NULL,`inv_change_refer` tinyint DEFAULT NULL,`inv_change_recipe` tinyint DEFAULT NULL,`grv` tinyint DEFAULT NULL,`grv_new` tinyint DEFAULT NULL,`grv_use` tinyint DEFAULT NULL,`grv_delete` tinyint DEFAULT NULL,`grv_process` tinyint DEFAULT NULL,`purchase_orders` tinyint DEFAULT NULL,`po_new` tinyint DEFAULT NULL,`po_use` tinyint DEFAULT NULL,`po_delete` tinyint DEFAULT NULL,`po_approve` tinyint DEFAULT NULL,`sales_orders` tinyint DEFAULT NULL,`so_new` tinyint DEFAULT NULL,`so_use` tinyint DEFAULT NULL,`so_delete` tinyint DEFAULT NULL,`so_approve` tinyint DEFAULT NULL,`cashbook` tinyint DEFAULT NULL,`cb_remove` tinyint DEFAULT NULL,`cb_import` tinyint DEFAULT NULL,`journal` tinyint DEFAULT NULL,`jl_remove` tinyint DEFAULT NULL,`bank_recon` tinyint DEFAULT NULL,`customers` tinyint DEFAULT NULL,`cs_new` tinyint DEFAULT NULL,`cs_change` tinyint DEFAULT NULL,`cs_save` tinyint DEFAULT NULL,`cs_delete` tinyint DEFAULT NULL,`cs_view_transactions` tinyint DEFAULT NULL,`suppliers` tinyint DEFAULT NULL,`sp_new` tinyint DEFAULT NULL,`sp_change` tinyint DEFAULT NULL,`sp_save` tinyint DEFAULT NULL,`sp_delete` tinyint DEFAULT NULL,`sp_view_transactions` tinyint DEFAULT NULL,`finalise_batch` tinyint DEFAULT NULL,`finalise_period` tinyint DEFAULT NULL,`reports` tinyint DEFAULT NULL,`recurring_setup` tinyint DEFAULT NULL,`settings` tinyint DEFAULT NULL,PRIMARY KEY (`sec_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblseclevels` (`sec_id` int NOT NULL,`description` varchar(100) DEFAULT NULL,PRIMARY KEY (`sec_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblserialnumbers` (`idx` int NOT NULL AUTO_INCREMENT,  `item_code` varchar(45) DEFAULT NULL,  `serial_number` varchar(55) DEFAULT NULL,  `invoice_number` varchar(55) DEFAULT NULL,  `store` varchar(3) DEFAULT NULL,  `used` tinyint DEFAULT '0',  `customer` varchar(45) DEFAULT NULL,  `returned` tinyint DEFAULT '0',  `date_bought` datetime DEFAULT NULL,  `date_sold` datetime DEFAULT NULL,  `date_returned` datetime DEFAULT NULL,  `enabled` tinyint DEFAULT '1',  PRIMARY KEY (`idx`),  UNIQUE KEY `serial_number_UNIQUE` (`serial_number`))",
                @"CREATE TABLE `tblshop_category` (`shop_cat_id` int NOT NULL,`shop_cat_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`shop_cat_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblshortkeys` (`ID` int NOT NULL AUTO_INCREMENT,`Idx` int DEFAULT NULL,`Code` varchar(15) DEFAULT NULL,`Description` varchar(100) DEFAULT NULL,`LotItemCode` varchar(15) DEFAULT NULL,`Quantity` decimal(10,2) DEFAULT '0.00',`BackColor` varchar(15) DEFAULT NULL,`DisplayGroupId` int DEFAULT NULL,`CallGroupId` int DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsmallestdenominations` (`idx` int NOT NULL AUTO_INCREMENT,`denomination` decimal(19,2) DEFAULT NULL,`Currency` varchar(45) DEFAULT NULL,`description` varchar(45) DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=6 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktake` (`uid` int NOT NULL AUTO_INCREMENT,`active` int DEFAULT NULL,`date` datetime DEFAULT CURRENT_TIMESTAMP,PRIMARY KEY (`uid`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakecat` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(20) DEFAULT NULL,`Store` varchar(3) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=64 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakecategory` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(45) DEFAULT NULL,`Description` varchar(500) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakeerp` (`ID` int NOT NULL AUTO_INCREMENT,`item_code` varchar(500) DEFAULT NULL,`barcode` varchar(45) DEFAULT NULL,`actual_qty` varchar(45) DEFAULT NULL,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`store` varchar(45) DEFAULT NULL,`category` varchar(45) DEFAULT NULL,`send` int DEFAULT '0',`reason_writeoff` varchar(2000) DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2625 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakeitem` (`uid` int NOT NULL AUTO_INCREMENT,`stocktake_uid` int DEFAULT NULL,`barcode` varchar(245) DEFAULT NULL,`description` varchar(245) DEFAULT NULL,`quantity` decimal(19,2) DEFAULT NULL,PRIMARY KEY (`uid`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakeparameters` (`ID` int NOT NULL AUTO_INCREMENT,`type` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblstocktakevariance` (`ID` int NOT NULL AUTO_INCREMENT,`ItemCode` longtext,`Description` longtext,`Category` longtext,`Barcode` longtext,`SystemQty` decimal(10,2) DEFAULT '0.00',`ActualQty` decimal(10,2) DEFAULT '0.00',`Reason` longtext,`Cost` decimal(10,2) DEFAULT '0.00',`TotalValue` decimal(10,2) DEFAULT '0.00',`Store` varchar(45) DEFAULT NULL,`Date` date DEFAULT NULL,`Time` time DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsub_category` (`sub_cat_id` int NOT NULL,`shop_cat_id` int DEFAULT NULL,`main_cat_id` int DEFAULT NULL,`sub_cat_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`sub_cat_id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsuppliercategories` (`ID` int NOT NULL AUTO_INCREMENT,`sup_cat_code` varchar(10) DEFAULT NULL,`sup_cat_description` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=14 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsuppliers` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(15) DEFAULT '',`Description` varchar(40) DEFAULT '',`Balance01` decimal(10,2) DEFAULT '0.00',`Balance02` decimal(10,2) DEFAULT '0.00',`Balance03` decimal(10,2) DEFAULT '0.00',`Balance04` decimal(10,2) DEFAULT '0.00',`Balance05` decimal(10,2) DEFAULT '0.00',`Balance06` decimal(10,2) DEFAULT '0.00',`Balance07` decimal(10,2) DEFAULT '0.00',`Balance08` decimal(10,2) DEFAULT '0.00',`Balance09` decimal(10,2) DEFAULT '0.00',`Balance10` decimal(10,2) DEFAULT '0.00',`Balance11` decimal(10,2) DEFAULT '0.00',`Balance12` decimal(10,2) DEFAULT '0.00',`Balance13` decimal(10,2) DEFAULT '0.00',`LastBalance01` decimal(10,2) DEFAULT '0.00',`LastBalance02` decimal(10,2) DEFAULT '0.00',`LastBalance03` decimal(10,2) DEFAULT '0.00',`LastBalance04` decimal(10,2) DEFAULT '0.00',`LastBalance05` decimal(10,2) DEFAULT '0.00',`LastBalance06` decimal(10,2) DEFAULT '0.00',`LastBalance07` decimal(10,2) DEFAULT '0.00',`LastBalance08` decimal(10,2) DEFAULT '0.00',`LastBalance09` decimal(10,2) DEFAULT '0.00',`LastBalance10` decimal(10,2) DEFAULT '0.00',`LastBalance11` decimal(10,2) DEFAULT '0.00',`LastBalance12` decimal(10,2) DEFAULT '0.00',`LastBalance13` decimal(10,2) DEFAULT '0.00',`PurchBal01` decimal(10,2) DEFAULT '0.00',`PurchBal02` decimal(10,2) DEFAULT '0.00',`PurchBal03` decimal(10,2) DEFAULT '0.00',`PurchBal04` decimal(10,2) DEFAULT '0.00',`PurchBal05` decimal(10,2) DEFAULT '0.00',`PurchBal06` decimal(10,2) DEFAULT '0.00',`PurchBal07` decimal(10,2) DEFAULT '0.00',`PurchBal08` decimal(10,2) DEFAULT '0.00',`PurchBal09` decimal(10,2) DEFAULT '0.00',`PurchBal10` decimal(10,2) DEFAULT '0.00',`PurchBal11` decimal(10,2) DEFAULT '0.00',`PurchBal12` decimal(10,2) DEFAULT '0.00',`PurchBal13` decimal(10,2) DEFAULT '0.00',`LastPurchBal01` decimal(10,2) DEFAULT '0.00',`LastPurchBal02` decimal(10,2) DEFAULT '0.00',`LastPurchBal03` decimal(10,2) DEFAULT '0.00',`LastPurchBal04` decimal(10,2) DEFAULT '0.00',`LastPurchBal05` decimal(10,2) DEFAULT '0.00',`LastPurchBal06` decimal(10,2) DEFAULT '0.00',`LastPurchBal07` decimal(10,2) DEFAULT '0.00',`LastPurchBal08` decimal(10,2) DEFAULT '0.00',`LastPurchBal09` decimal(10,2) DEFAULT '0.00',`LastPurchBal10` decimal(10,2) DEFAULT '0.00',`LastPurchBal11` decimal(10,2) DEFAULT '0.00',`LastPurchBal12` decimal(10,2) DEFAULT '0.00',`LastPurchBal13` decimal(10,2) DEFAULT '0.00',`TaxCode` varchar(3) DEFAULT '',`Category` varchar(3) DEFAULT '001',`Contact` varchar(20) DEFAULT '',`Email` varchar(50) DEFAULT '',`Telephone` varchar(20) DEFAULT '',`Cellphone` varchar(20) DEFAULT '',`Fax` varchar(20) DEFAULT '',`TaxNumber` varchar(20) DEFAULT '',`UserDefine1` varchar(40) DEFAULT '',`UserDefine2` varchar(40) DEFAULT '',`UserDefine3` varchar(40) DEFAULT '',`UserDefine4` varchar(40) DEFAULT '',`UserDefine5` varchar(40) DEFAULT '',`Address1` varchar(40) DEFAULT '',`Address2` varchar(40) DEFAULT '',`Address3` varchar(40) DEFAULT '',`Address4` varchar(40) DEFAULT '',`Address5` varchar(45) DEFAULT '',`Address6` varchar(45) DEFAULT '',`Address7` varchar(45) DEFAULT '',`Address8` varchar(45) DEFAULT '',`Address9` varchar(45) DEFAULT '',`Postal1` varchar(40) DEFAULT '',`Postal2` varchar(40) DEFAULT '',`Postal3` varchar(40) DEFAULT '',`Postal4` varchar(40) DEFAULT '',`Postal5` varchar(45) DEFAULT '',`Postal6` varchar(45) DEFAULT '',`Postal7` varchar(45) DEFAULT '',`Postal8` varchar(45) DEFAULT '',`Postal9` varchar(45) DEFAULT '',`Blocked` int DEFAULT '0',`CreditLimit` decimal(10,2) DEFAULT '0.00',`Balance` decimal(65,2) DEFAULT '0.00',`PayOut` enum('Y','N') DEFAULT 'N',`Incl` int DEFAULT '0',`accNumber` varchar(45) DEFAULT '',`accName` varchar(45) DEFAULT '',`accHolderID` varchar(45) DEFAULT '',`bankName` varchar(45) DEFAULT '',`accType` varchar(45) DEFAULT '',`branchCode` varchar(45) DEFAULT '',`accHolderRel` varchar(45) DEFAULT '',`bankStatement` varchar(45) DEFAULT '',`ckNum` varchar(45) DEFAULT '',`payment_terms` varchar(45) DEFAULT 'Current',`early_payment_terms` varchar(45) DEFAULT '001',`open_item` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`Status` int DEFAULT '0',`approved` int DEFAULT '1',`Store` varchar(3) DEFAULT '001',`sync_to_store` int DEFAULT '0',`BalanceRateThis01` decimal(60,3) DEFAULT '0.000',`BalanceRateThis02` decimal(60,3) DEFAULT '0.000',`BalanceRateThis03` decimal(60,3) DEFAULT '0.000',`BalanceRateThis04` decimal(60,3) DEFAULT '0.000',`BalanceRateThis05` decimal(60,3) DEFAULT '0.000',`BalanceRateThis06` decimal(60,3) DEFAULT '0.000',`BalanceRateThis07` decimal(60,3) DEFAULT '0.000',`BalanceRateThis08` decimal(60,3) DEFAULT '0.000',`BalanceRateThis09` decimal(60,3) DEFAULT '0.000',`BalanceRateThis10` decimal(60,3) DEFAULT '0.000',`BalanceRateThis11` decimal(60,3) DEFAULT '0.000',`BalanceRateThis12` decimal(60,3) DEFAULT '0.000',`BalanceRateThis13` decimal(60,3) DEFAULT '0.000',`BalanceRateLast01` decimal(60,3) DEFAULT '0.000',`BalanceRateLast02` decimal(60,3) DEFAULT '0.000',`BalanceRateLast03` decimal(60,3) DEFAULT '0.000',`BalanceRateLast04` decimal(60,3) DEFAULT '0.000',`BalanceRateLast05` decimal(60,3) DEFAULT '0.000',`BalanceRateLast06` decimal(60,3) DEFAULT '0.000',`BalanceRateLast07` decimal(60,3) DEFAULT '0.000',`BalanceRateLast08` decimal(60,3) DEFAULT '0.000',`BalanceRateLast09` decimal(60,3) DEFAULT '0.000',`BalanceRateLast10` decimal(60,3) DEFAULT '0.000',`BalanceRateLast11` decimal(60,3) DEFAULT '0.000',`BalanceRateLast12` decimal(60,3) DEFAULT '0.000',`BalanceRateLast13` decimal(60,3) DEFAULT '0.000',`BalanceRate` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis01` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis02` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis03` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis04` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis05` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis06` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis07` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis08` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis09` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis10` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis11` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis12` decimal(60,3) DEFAULT '0.000',`PurchBalanceThis13` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast01` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast02` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast03` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast04` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast05` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast06` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast07` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast08` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast09` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast10` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast11` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast12` decimal(60,3) DEFAULT '0.000',`PurchBalanceLast13` decimal(60,3) DEFAULT '0.000',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=1448 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsuspend` (`ID` int NOT NULL AUTO_INCREMENT,`name` varchar(50) DEFAULT NULL,`number` varchar(50) DEFAULT NULL,`code` varchar(50) DEFAULT NULL,`barcode` varchar(50) DEFAULT NULL,`description` varchar(500) DEFAULT NULL,`qty` decimal(60,3) DEFAULT NULL,`excl_price` decimal(60,3) DEFAULT NULL,`incl_price` decimal(60,3) DEFAULT NULL,`incl_total` decimal(60,3) DEFAULT '0.000',`sale_date` date DEFAULT NULL,`sale_time` time DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblsystemversion` (`ID` int NOT NULL AUTO_INCREMENT,`date` date DEFAULT NULL,`time` time DEFAULT NULL,`user_name` varchar(100) DEFAULT NULL,`version` varchar(100) DEFAULT NULL,`new_version` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=3731 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltaxperiods` (`ID` int NOT NULL AUTO_INCREMENT,`PeriodCode` varchar(45) DEFAULT NULL,`StartDate` date DEFAULT NULL,`EndDate` date DEFAULT NULL,`Closed` int DEFAULT '0',`ClosedBy` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=26 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltaxtable` (`idx` int NOT NULL AUTO_INCREMENT,`tax` decimal(19,2) DEFAULT NULL,`tax_start` date DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltaxtrans` (`ID` int NOT NULL AUTO_INCREMENT,`tax_date` date DEFAULT NULL,`sale_date` date DEFAULT NULL,`sale_time` time DEFAULT NULL,`store` varchar(4) DEFAULT NULL,`tax_type` varchar(100) DEFAULT NULL,`trans_type` varchar(100) DEFAULT NULL,`account` varchar(100) DEFAULT NULL,`reference` varchar(100) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`exclusive_amnt` decimal(19,3) DEFAULT '0.000',`inclusive_amnt` decimal(19,3) DEFAULT '0.000',`tax_amnt` decimal(19,3) DEFAULT '0.000',`exchange_rate` decimal(19,3) DEFAULT '0.000',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=47107 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltaxtypes` (`tax_code` varchar(10) DEFAULT NULL,`tax_description` varchar(100) DEFAULT NULL,`tax_value` decimal(10,2) DEFAULT '0.00',`ID` int NOT NULL AUTO_INCREMENT,PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=51 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltempfiles` (`ID` int NOT NULL AUTO_INCREMENT,`invoice_num` varchar(2000) DEFAULT NULL,`doc_type` varchar(5) DEFAULT NULL,`user` varchar(100) DEFAULT NULL,`period` varchar(10) DEFAULT '01',`item_code` varchar(2000) DEFAULT NULL,`number` varchar(2000) DEFAULT NULL,`description` varchar(2000) DEFAULT NULL,`quantity` decimal(18,4) DEFAULT '0.0000',`unit_price` decimal(18,4) DEFAULT '0.0000',`disc` decimal(18,4) DEFAULT '0.0000',`total_line_excl` decimal(18,4) DEFAULT '0.0000',`total_line_incl` decimal(18,4) DEFAULT '0.0000',`store` varchar(3) DEFAULT '001',`type` varchar(2) DEFAULT 'I',`tax` decimal(18,4) DEFAULT '0.0000',`tax_per` decimal(18,4) DEFAULT '0.0000',`weight` decimal(18,4) DEFAULT '0.0000',`delivery` varchar(1) DEFAULT 'N',`cost` decimal(18,4) DEFAULT '0.0000',`tax_type` varchar(45) DEFAULT '001',`customer` varchar(45) DEFAULT NULL,`reference` varchar(45) DEFAULT NULL,`sales_code` varchar(45) DEFAULT NULL,`trans_date` date DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblterms` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(3) DEFAULT NULL,`discount` decimal(10,2) DEFAULT '0.00',`days` int DEFAULT '0',`timing` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=43 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblticketing` (`ID` int NOT NULL AUTO_INCREMENT,`ip_address` varchar(100) DEFAULT '102.67.136.195',`db_name` varchar(100) DEFAULT 'legendtime',`user_id` varchar(100) DEFAULT 'erp',`pass_num` varchar(500) DEFAULT '123',`port_num` varchar(100) DEFAULT '3306',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbltillsettings` (`till_id` int NOT NULL AUTO_INCREMENT,`price_used` int DEFAULT '1',`Offline_card_used` tinyint DEFAULT '0',`Extra_Tender_used` tinyint DEFAULT '0',`Extra_tender_name` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`QR_used` tinyint DEFAULT '0',`uber_eats_used` tinyint DEFAULT '0',`snapscan_used` tinyint DEFAULT '0',`mr_d_used` tinyint DEFAULT '0',`zapper_used` tinyint DEFAULT '0',`headcount_per_cashup` tinyint DEFAULT '0',`Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PrintGratuity` tinyint DEFAULT '0',`PrintAdvert` tinyint DEFAULT '0',`NormalFont` float DEFAULT '8.5',`BigFont` float DEFAULT '15',`TotalFont` float DEFAULT '13',`SmallFont` float DEFAULT '8',`InfoFont` float DEFAULT '7',`PrintLogo` tinyint DEFAULT '0',`PrintSlip` tinyint DEFAULT '1',`PrintQR` tinyint DEFAULT '0',`QRLine1` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`QRLine2` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PoleDisplayComPort` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PoleDisplayBaudRate` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PoleDisplayDatabits` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PoleDisplayParity` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`PoleDisplayStopBits` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Stationary` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`Remarks1` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'Thank you for shopping with us.',`Remarks2` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'Please retain receipt as proof of purchase',`SearchOnFailedScan` tinyint DEFAULT '1',`TjMerchantName` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`TjIP` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`TjPort` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`TjTerminalID` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`RnaHost` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`RnaUsername` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`RnaPassword` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`TjUsed` tinyint DEFAULT '0',`RnaUsed` tinyint DEFAULT '0',`GloCellURL` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'https:////api.qa.bltelecoms.nett//v1//trade',`GloCellAPIKey` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`GloCellUsername` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`GloCellPassword` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`GloCellUsed` tinyint DEFAULT '0',`WeightEmbedded` tinyint DEFAULT '0',`PriceEmbedded` tinyint DEFAULT '0',`scalePrefix` int DEFAULT '20',`codeLength` int DEFAULT '6',`checkDigit` tinyint DEFAULT '0',`valueLength` int DEFAULT '6',`decimals` int DEFAULT '2',`eanCheckDigit` tinyint DEFAULT '0',`CGUsed` tinyint DEFAULT '0',`CGComPortName` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0',`CGIPAddress` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0',`CGPort` int DEFAULT '0',`CGAutoPayoutAll` tinyint DEFAULT '0',`CGAutoRejectAll` tinyint DEFAULT '0',`CGIsPremiumFamily` tinyint DEFAULT '0',`CGUsesComPort` tinyint DEFAULT '1',`RoundTotalUp` tinyint DEFAULT '0',`SmallestDenomination` decimal(19,2) DEFAULT '0.05',`TJsCashBackUsed` tinyint DEFAULT '0',`SecondScreenDisplayUsed` tinyint DEFAULT '0',`CASScaleUsed` tinyint DEFAULT '0',`CASComPort` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0',`CASBaudRate` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '9600',`CASParity` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'None',`CASDataBits` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '8',`CASStopBits` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'One',`CASWeightVerificationUsed` tinyint DEFAULT '0',`CASWeightDiscrepencyAmount` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0',`TJsAirtimeUsed` tinyint DEFAULT '0',`PrintBankingDetails` tinyint DEFAULT '0',`erpPath` varchar(250) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`salesAgentUsed` tinyint DEFAULT '0',`quoteUsed` tinyint DEFAULT '0',`fingerprintReaderUsed` tinyint DEFAULT '0',`roundingUsed` tinyint DEFAULT '0',`legendused` tinyint DEFAULT '0',`inwave_used` tinyint DEFAULT '0',`inwave_posid` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '',`inwave_username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '',`inwave_password` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '',`inwave_serverip` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '127.0.0.1',`delivery_fee_used` tinyint DEFAULT '0',`delivery_gl_code` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '0000000',`pos_reference_used` tinyint DEFAULT '0',`multibarcode_used` tinyint DEFAULT '0',`customer_discount_used` tinyint DEFAULT '0',`A4Printer` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'None',`case_groups_used` tinyint DEFAULT '0',`A4PrinterQty` int DEFAULT '1',`language_used` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'en',`InvoiceQty` int DEFAULT '1',`PickingQty` int DEFAULT '1',`allowOvertender` tinyint DEFAULT '0',`promptA4` tinyint DEFAULT '0',`handling_fee_used` tinyint DEFAULT '0',`handling_gl_code` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`termsConditions` tinyint DEFAULT '0',`runSync` tinyint DEFAULT '0',`quotePrompt` tinyint DEFAULT '0',`characterCutOff` int DEFAULT '21',PRIMARY KEY (`till_id`)) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tbltransactions` (`trans_num` varchar(50) NOT NULL,`acc_num` varchar(50) DEFAULT NULL,`bank_acc` varchar(50) DEFAULT NULL,`contra_acc` varchar(50) DEFAULT NULL,`description` longtext,`date` date DEFAULT NULL,`period` varchar(45) DEFAULT NULL,`reference` varchar(50) DEFAULT NULL,`type` varchar(45) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`user` varchar(100) DEFAULT NULL,`processed` tinyint DEFAULT NULL,`total` decimal(19,2) DEFAULT NULL,`debit` decimal(19,2) DEFAULT NULL,`credit` decimal(19,2) DEFAULT NULL,`tax` decimal(19,2) DEFAULT NULL,`disctax` decimal(19,2) DEFAULT NULL,`discount` decimal(19,2) DEFAULT NULL,`trans_type` varchar(45) DEFAULT NULL,`recon` tinyint DEFAULT NULL,PRIMARY KEY (`trans_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblunposted` (`ID` int NOT NULL AUTO_INCREMENT,`number` varchar(45) DEFAULT NULL,`item_code` varchar(45) DEFAULT NULL,`store_code` varchar(3) DEFAULT NULL,`batch_qty` decimal(10,2) DEFAULT '0.00',`sales_order` decimal(10,2) DEFAULT '0.00',`purch_order` decimal(10,2) DEFAULT '0.00',`status` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=44620 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblupdatedcustomers` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`store` varchar(3) DEFAULT '001',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=64514 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tbluser_companies` (`idx` int NOT NULL AUTO_INCREMENT,`user_id` int DEFAULT NULL,`company_id` int DEFAULT NULL,PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblusergroups` (`ID` int NOT NULL AUTO_INCREMENT,`code` int DEFAULT '1',`name` varchar(500) DEFAULT NULL,`POSCashSales` int DEFAULT '0',`POSCardSales` int DEFAULT '0',`POSAccountSales` int DEFAULT '0',`POSPayout` int DEFAULT '0',`POSRefundTaxShift` int DEFAULT '0',`POSLineDiscount` int DEFAULT '0',`POSSalesDiscount` int DEFAULT '0',`POSPriceOverRide` int DEFAULT '0',`POSSelectPrice` int DEFAULT '0',`POSCashWithdrawal` int DEFAULT '0',`POSAccessCashup` int DEFAULT '0',`POSShowCashupTotals` int DEFAULT '0',`POSVoidLine` int DEFAULT '0',`POSVoidSale` int DEFAULT '0',`POSOpenDrawer` int DEFAULT '0',`POSTogglePrinter` int DEFAULT '0',`POSReprintDocument` int DEFAULT '0',`POSAllowSaveSale` int DEFAULT '0',`POSExitPOS` int DEFAULT '0',`POSSplitTender` int DEFAULT '0',`POSAllowPriceChange` int DEFAULT '0',`ERPProcessCashbook` int DEFAULT '0',`ERPEditItem` int DEFAULT '0',`ERPInventoryJournal` int DEFAULT '0',`ERPJournalEntry` int DEFAULT '0',`ERPStocktake` int DEFAULT '0',`ERPShowQty` int DEFAULT '0',`ERPEditCustomer` int DEFAULT '0',`ERPCustomerCategory` int DEFAULT '0',`ERPTaxinvoice` int DEFAULT '0',`ERPCreditNote` int DEFAULT '0',`ERPQuotation` int DEFAULT '0',`ERPSalesOrder` int DEFAULT '0',`ERPCustomerDicount` int DEFAULT '0',`ERPCustomerLineDiscount` int DEFAULT '0',`ERPEditSupplier` int DEFAULT '0',`ERPSupplierCategory` int DEFAULT '0',`ERPPurchaseOrder` int DEFAULT '0',`ERPSupplierInvoice` int DEFAULT '0',`ERPGRN` int DEFAULT '0',`ERPReturnDebit` int DEFAULT '0',`ERPSupplierDiscount` int DEFAULT '0',`ERPSupplierLineDiscount` int DEFAULT '0',`ERPEditGL` int DEFAULT '0',`ERPBudget` int DEFAULT '0',`ERPApproveGL` int DEFAULT '0',`ERPItemCategory` int DEFAULT '0',`ERPPriceChange` int DEFAULT '0',`ERPReports` int DEFAULT '0',`ERPZoomSupplier` int DEFAULT '0',`ERPZoomCustomer` int DEFAULT '0',`ERPZoomGL` int DEFAULT '0',`ERPZoomItem` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`ERPParameters` int DEFAULT '0',`ERPUserAccount` int DEFAULT '0',`ERPUserGroups` int DEFAULT '0',`ERPRunYearEnd` int DEFAULT '0',`ERPImportPasteldb` int DEFAULT '0',`ERPCRM` int DEFAULT '0',`ERPMarketing` int DEFAULT '0',`ERPAirTime` int DEFAULT '0',`ERPKIP` int DEFAULT '0',`ERPOrderApp` int DEFAULT '0',`ERPLogistics` int DEFAULT '0',`ERPSupport` int DEFAULT '0',`ERPProudction` int DEFAULT '0',`ERPAI` int DEFAULT '0',`ERPPOS` int DEFAULT '0',`ERPRestoreBackup` int DEFAULT '0',`ERPEditStore` int DEFAULT '0',`ERPEditProcessDates` int DEFAULT '0',`ERPEditSellingPrice` int DEFAULT '0',`ERPAllTransactions` int DEFAULT '0',`POSAllowNegativeStock` int DEFAULT '0',`ERPProcurementManagement` int DEFAULT '0',`ERPRemoveOnHold` int DEFAULT '0',`ERPBankRecon` int DEFAULT '0',`ERPBulkEdit` int DEFAULT '0',`ERPProforma` int DEFAULT '0',`POSCreditNote` int DEFAULT '0',`POSReprintInvoice` int DEFAULT '0',`ERPAllCustomers` int DEFAULT '0',`ERPGlobalDiscount` int DEFAULT '0',`ERPLineDiscount` int DEFAULT '0',`ERPFloat` int DEFAULT '0',`ERPCashup` int DEFAULT '0',`ERPBlindCashup` int DEFAULT '0',`ERPReference` int DEFAULT '0',`POSCopyInvoice` int DEFAULT '0',`ERPMRP` int DEFAULT '0',`ERPCopyInvoice` int DEFAULT '0',`ERPHideCostPrice` int DEFAULT '0',`ERPCloseCashup` int DEFAULT '0',`ERPProcessInventoryJournal` int DEFAULT '0',`ERPProcessIBT` int DEFAULT '0',`ERPReportsGeneralLedger` int DEFAULT '0',`ERPReportsCustomers` int DEFAULT '0',`ERPReportsSuppliers` int DEFAULT '0',`ERPReportsInventory` int DEFAULT '0',`ERPReportsPOS` int DEFAULT '0',`ERPReportsLaybye` int DEFAULT '0',`ERPReportsPayouts` int DEFAULT '0',`ERPReportsSystemAuditTrail` int DEFAULT '0',`ERPReportsVoidItemListing` int DEFAULT '0',`ERPReportsUserListing` int DEFAULT '0',`ERPReportsCashupSummary` int DEFAULT '0',`ERPGRNPriceChange` int DEFAULT '0',`POSTransList` int DEFAULT '0',`POSResume` int DEFAULT '0',`POSSuspend` int DEFAULT '0',`ERPChangeRep` int DEFAULT '0',`ERPSerialAddEdit` int DEFAULT '0',`ERPEnableDisableCust` int DEFAULT '0',`ERPCustomerDoc` int DEFAULT '0',`ERPCustomerAnalysis` int DEFAULT '0',`ERPCustomerDetailedLedger` int DEFAULT '0',`ERPCustomerBalance` int DEFAULT '0',`ERPOutstandingQuote` int DEFAULT '0',`ERPCustomerMonthly` int DEFAULT '0',`ERPCustomerList` int DEFAULT '0',`ERPCreditLimit` int DEFAULT '0',`ERPEditTaxInvoice` int DEFAULT '0',`ERPUpSell` int DEFAULT '0',`ERPDeleteDoc` int DEFAULT '0',`ERPAIChat` int DEFAULT '0',`ERPAIInsight` int DEFAULT '0',`ERPFinancialDash` int DEFAULT '0',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblusers` (`idx` int NOT NULL AUTO_INCREMENT,`code` varchar(45) DEFAULT NULL,`username` varchar(100) DEFAULT NULL,`user_char` varchar(2) DEFAULT 'A',`description` varchar(100) DEFAULT '',`password` varchar(500) DEFAULT NULL,`sec_id` int DEFAULT '0',`group_id` int DEFAULT '0',`email` varchar(500) DEFAULT NULL,`admin` int DEFAULT '0',`explorer` int DEFAULT '0',`blocked` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`HR_ID` varchar(45) DEFAULT '',`last_version` varchar(100) DEFAULT '',`loro_username` varchar(100) DEFAULT '',`loro_password` varchar(500) DEFAULT '',PRIMARY KEY (`idx`)) ENGINE=InnoDB AUTO_INCREMENT=102 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblvehicle` (`ID` int NOT NULL AUTO_INCREMENT,`code` varchar(10) DEFAULT NULL,`description` varchar(100) DEFAULT NULL,`type` varchar(100) DEFAULT NULL,`vin_num` varchar(100) DEFAULT NULL,`plate_num` varchar(100) DEFAULT NULL,`driver` varchar(100) DEFAULT NULL,`date_registered` date DEFAULT NULL,`status` int DEFAULT '0',`service_date` date DEFAULT NULL,`service_time` time DEFAULT NULL,`available` int DEFAULT '0',`vehicle_status` varchar(100) DEFAULT NULL,`last_service_date` date DEFAULT NULL,`weight` decimal(19,0) DEFAULT '0',`fuel_consumption` varchar(100) DEFAULT NULL,PRIMARY KEY (`ID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tblvoids` (`saleNr` int DEFAULT NULL,`stockcode` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`description` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`qty` decimal(19,2) DEFAULT NULL,`incl_selling` decimal(19,2) DEFAULT NULL,`line_total` decimal(19,2) DEFAULT NULL,`timestamp` datetime DEFAULT NULL,`username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`overrideName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,`backoffice` tinyint DEFAULT NULL,`cashed_up` tinyint DEFAULT '0',`store` varchar(3) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '001',`till_num` varchar(3) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '001',`ID` int NOT NULL AUTO_INCREMENT,`status` int DEFAULT '0',`type` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '',PRIMARY KEY (`ID`)) ENGINE=InnoDB AUTO_INCREMENT=11 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
                @"CREATE TABLE `tblyearends` (`id` int NOT NULL AUTO_INCREMENT,`year` varchar(45) DEFAULT NULL,`code` varchar(45) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"CREATE TABLE `tier` (`tier_id` int NOT NULL AUTO_INCREMENT,`tier` varchar(255) NOT NULL,`eligibility` varchar(255) NOT NULL,`rewards` varchar(255) NOT NULL,`discounts` varchar(255) NOT NULL,`min_spending_amount` decimal(10,2) NOT NULL,`max_spending_amount` decimal(10,2) NOT NULL,`insertedAt` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP,`updatedAt` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,PRIMARY KEY (`tier_id`)) ENGINE=InnoDB AUTO_INCREMENT=8 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
                @"INSERT INTO `tblcustomers` (`Code`, `Description`, `Category`, `TaxCode`, `PriceRegime`, `CashAccount`, `Store`) VALUES ('CASH', 'CASH CUSTOMER', '001', '001', '001', '1', '001');",
                @"INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I40', 'Variable Cost');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I35', 'Tax');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I30', 'Tax');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I25', 'Expenses');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I20', 'Other Income');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I15', 'Cost of Sales');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I10', 'Sales');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('I05', 'Unallocated Income Statement');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B80', 'Other Current Liabilities');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B75', 'Taxation');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B70', 'Accounts Payable');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B65', 'Other Current Assets');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B60', 'Bank');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B55', 'Accounts Receivable');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B50', 'Inventory');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B45', 'Other Fixed Assets');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B40', 'Investments');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B35', 'Fixed Assets');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B30', 'Other Long Term Liabilities');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B25', 'Long Term Borrowings');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B20', 'Shareholders Loan');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B15', 'Retained Income');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B10', 'Share Capital');INSERT INTO `tblentrytype` (`Code`, `Description`) VALUES ('B05', 'Unallocated Balance Sheet');",
                @"INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('1000000', 'SALES', 'I10', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2000000', 'COST OF SALES / PURCAHSES', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2100000', 'INVENTORY ADJUSTMENT', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2150000', 'INVENTORY COUNT VARIANCES', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2200000', 'PURCHASE ORDER VARIANCES - PPV', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2300000', 'FREIGHT ON GOODS PURCHASED', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2350000', 'PACKAGING COSTS', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2400000', 'COMMISSIONS', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2500000', 'REBATES - SUPPLIERS', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2600000', 'CASUALS - CONTAINERS', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2650000', 'HANDLING FEE', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2700000', 'SETTLEMENT DISCOUNT - CREDITORS', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2750000', 'INTEREST RECEIVED', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2800000', 'PFT/LOSS ON SALE OF NON CURRENT ASSETS', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2850000', 'BAD DEBTS RECOVERED', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2900000', 'SUNDRY INCOME', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2950000', 'RENTAL INCOME', 'I20', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2955000', 'DELIVERY OF MATERIAL TO END CLIENT', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3000000', 'SALARIES & WAGES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3005000', 'BENEFITS', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3010000', 'PROVISIONS', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3015000', 'RENTAL / HIRING', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3020000', 'TRAVELLING', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3025000', 'DEPRECIATION', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3030000', 'IT EXPENSES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3035000', 'TRAINING', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3040000', 'GOVERMENT FEES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3045000', 'CONSULATING FEES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3050000', 'STATIONERY', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3055000', 'FUEL & OIL', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3060000', 'REPAIR & MAINTENACES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3065000', 'BANK FEES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3070000', 'WATER & ELECTRCITY', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3075000', 'ADVERTISING & PROMOTIONS', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3080000', 'CLEANING', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3085000', 'ENTERTAINMENT', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3090000', 'SECURITY', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3095000', 'NON CAPITAL GOODS', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3100000', 'INSURANCES', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3105000', 'SUNDRY', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3150000', 'BAD DEBTS', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3550000', 'SETTLEMENT DISCOUNT - DEBTORS', 'I15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4800000', 'NORMAL TAXATION', 'I30', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4820000', 'DEFERRED TAXATION', 'I30', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4850000', 'DIVIDEND DECLARED / PAID', 'I35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5100000', 'SHARE CAPITAL / MEMBER CONTRIBUTION', 'B10', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5200000', 'RETAINED INCOME / (ACCUMULATED LOSS)', 'B15', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5500000', 'LONG TERM BORROWINGS', 'B25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5505000', 'LOAN', 'B25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5600000', 'INSTALMENT SALES - CREDITORS', 'B30', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5700000', 'DEFFERED TAXATION PROVISION', 'B30', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6100000', 'LAND & BUILDINGS - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6150000', 'PLANT & MACHINERY - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6200000', 'MOTOR VEHICLES - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6250000', 'COMPUTER EQUIPMENT - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6300000', 'OFFICE EQUIPMENT - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6350000', 'FURNITURE & FITTINGS - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6600000', 'OTHER FIXED ASSESTS - NET VALUE', 'B35', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7000000', 'GOODWILL/INTANGIBLE ASSETS', 'B45', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7100000', 'INVESTMENTS', 'B40', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7200000', 'SHARES IN SUBSIDIARY COMPANIES', 'B40', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7400000', 'LOANS TO/ (FROM) SUBSIDIARY COS', 'B40', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7700000', 'INVENTORY CONTROL ACCOUNT', 'B50', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7800000', 'INVENTORTY ADJUSTMENTS', 'B50', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8000000', 'CUSTOMER CONTROL ACCOUNT', 'B55', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8050000', 'LESS: PROVISION FOR DOUBTFUL DEBTS', 'B55', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8100000', 'DEBTORS - ADJUSTMENTS', 'B55', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8200000', 'SUNDRY CUSTOMERS', 'B65', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8400000', 'BANK OF ACCOUNT', 'B60', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8490000', 'PETTY CASH - SALES', 'B60', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8495000', 'PETTY CASH - HAND OVER', 'B60', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8500000', 'LOYALTY FUND', 'B65', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9000000', 'SUPPLIER CONTROL ACCOUNT', 'B70', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9100000', 'GRN ACCRUAL ACCOUNT', 'B70', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9200000', 'SUNDRY SUPPLIERS', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9250000', 'SALARY & WAGES CONTROL ACCOUNT', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9265000', 'DEPOSIT RENTAL PREMISES', 'B65', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9300000', 'TAXATION PAYABLE', 'B75', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9350000', 'DIVIDENDS PAYABLE', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9400000', 'PROVISION FOR FUTURE EXPENSES', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9500000', 'VAT/TAX CONTROL ACCOUNT', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9510000', 'VAT/TAX PROVISION ACCOUNT', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9990000', 'OPENING BALANCE/ SUSPENSE ACCOUNT', 'B80', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9601000', 'CASHUP VARIANCE', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9700000', 'STOCKTAKE VARIANCE', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9750000', 'DISCOUNT ALLOWED FOR CASH', 'I25', '000');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9800000', 'PETTY CASH ACCOUNT', 'B80', '000');",
                @"INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('1000000', 'SALES', 'I10', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2000000', 'COST OF SALES / PURCAHSES', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2100000', 'INVENTORY ADJUSTMENT', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2150000', 'INVENTORY COUNT VARIANCES', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2200000', 'PURCHASE ORDER VARIANCES - PPV', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2300000', 'FREIGHT ON GOODS PURCHASED', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2350000', 'PACKAGING COSTS', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2400000', 'COMMISSIONS', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2500000', 'REBATES - SUPPLIERS', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2600000', 'CASUALS - CONTAINERS', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2650000', 'HANDLING FEE', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2700000', 'SETTLEMENT DISCOUNT - CREDITORS', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2750000', 'INTEREST RECEIVED', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2800000', 'PFT/LOSS ON SALE OF NON CURRENT ASSETS', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2850000', 'BAD DEBTS RECOVERED', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2900000', 'SUNDRY INCOME', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2950000', 'RENTAL INCOME', 'I20', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('2955000', 'DELIVERY OF MATERIAL TO END CLIENT', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3000000', 'SALARIES & WAGES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3005000', 'BENEFITS', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3010000', 'PROVISIONS', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3015000', 'RENTAL / HIRING', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3020000', 'TRAVELLING', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3025000', 'DEPRECIATION', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES('3030000', 'IT EXPENSES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3035000', 'TRAINING', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3040000', 'GOVERMENT FEES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3045000', 'CONSULATING FEES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3050000', 'STATIONERY', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3055000', 'FUEL & OIL', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3060000', 'REPAIR & MAINTENACES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3065000', 'BANK FEES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3070000', 'WATER & ELECTRCITY', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3075000', 'ADVERTISING & PROMOTIONS', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3080000', 'CLEANING', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3085000', 'ENTERTAINMENT', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3090000', 'SECURITY', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3095000', 'NON CAPITAL GOODS', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3100000', 'INSURANCES', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3105000', 'SUNDRY', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3150000', 'BAD DEBTS', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('3550000', 'SETTLEMENT DISCOUNT - DEBTORS', 'I15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4800000', 'NORMAL TAXATION', 'I30', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4820000', 'DEFERRED TAXATION', 'I30', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('4850000', 'DIVIDEND DECLARED / PAID', 'I35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5100000', 'SHARE CAPITAL / MEMBER CONTRIBUTION', 'B10', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5200000', 'RETAINED INCOME / (ACCUMULATED LOSS)', 'B15', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5500000', 'LONG TERM BORROWINGS', 'B25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5505000', 'LOAN', 'B25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5600000', 'INSTALMENT SALES - CREDITORS', 'B30', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('5700000', 'DEFFERED TAXATION PROVISION', 'B30', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6100000', 'LAND & BUILDINGS - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6150000', 'PLANT & MACHINERY - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6200000', 'MOTOR VEHICLES - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6250000', 'COMPUTER EQUIPMENT - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6300000', 'OFFICE EQUIPMENT - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6350000', 'FURNITURE & FITTINGS - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('6600000', 'OTHER FIXED ASSESTS - NET VALUE', 'B35', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7000000', 'GOODWILL/INTANGIBLE ASSETS', 'B45', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7100000', 'INVESTMENTS', 'B40', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7200000', 'SHARES IN SUBSIDIARY COMPANIES', 'B40', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7400000', 'LOANS TO/ (FROM) SUBSIDIARY COS', 'B40', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7700000', 'INVENTORY CONTROL ACCOUNT', 'B50', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('7800000', 'INVENTORTY ADJUSTMENTS', 'B50', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8000000', 'CUSTOMER CONTROL ACCOUNT', 'B55', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8050000', 'LESS: PROVISION FOR DOUBTFUL DEBTS', 'B55', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8100000', 'DEBTORS - ADJUSTMENTS', 'B55', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8200000', 'SUNDRY CUSTOMERS', 'B65', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8400000', 'BANK OF ACCOUNT', 'B60', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8490000', 'PETTY CASH - SALES', 'B60', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8495000', 'PETTY CASH - HAND OVER', 'B60', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('8500000', 'LOYALTY FUND', 'B65', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9000000', 'SUPPLIER CONTROL ACCOUNT', 'B70', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9100000', 'GRN ACCRUAL ACCOUNT', 'B70', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9200000', 'SUNDRY SUPPLIERS', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9250000', 'SALARY & WAGES CONTROL ACCOUNT', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9265000', 'DEPOSIT RENTAL PREMISES', 'B65', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9300000', 'TAXATION PAYABLE', 'B75', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9350000', 'DIVIDENDS PAYABLE', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9400000', 'PROVISION FOR FUTURE EXPENSES', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9500000', 'VAT/TAX CONTROL ACCOUNT', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9510000', 'VAT/TAX PROVISION ACCOUNT', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9990000', 'OPENING BALANCE/ SUSPENSE ACCOUNT', 'B80', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9601000', 'CASHUP VARIANCE', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9700000', 'STOCKTAKE VARIANCE', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9750000', 'DISCOUNT ALLOWED FOR CASH', 'I25', '001');INSERT INTO `tblledger` (`Number`, `Description`, `Category`, `Store`) VALUES ('9800000', 'PETTY CASH ACCOUNT', 'B80', '001');",
                @"INSERT INTO `tblgroups` (`code`, `description`, `sales`, `adjustments`, `cos`, `inventory`, `countvar`, `purvar`, `cash`, `voucher`, `credit_card`, `debit_ard`, `cheque`, `cashup_variance`, `stock_variance`, `cash_drop`, `discount_account`, `snap_scan_account`, `zapper_account`, `fnbqr_account`, `uber_eats_account`, `delivery_pay_account`, `grn_control`) VALUES ('001', 'INVENTORY', '1000000', '2100000', '2000000', '7700000', '2150000', '2200000', '9800000', '9800000', '9800000', '9800000', '9800000', '9601000', '9700000', 'CASH', '9750000', '9800000', '9800000', '9800000', '9800000', '9800000', '9800000');INSERT INTO `tblgroups` (`code`, `description`, `sales`, `adjustments`, `cos`, `inventory`, `countvar`, `purvar`, `cash`, `voucher`, `credit_card`, `debit_ard`, `cheque`, `cashup_variance`, `stock_variance`, `cash_drop`, `discount_account`, `snap_scan_account`, `zapper_account`, `fnbqr_account`, `uber_eats_account`, `delivery_pay_account`, `grn_control`) VALUES ('002', 'SERVICE', '1000000', '2100000', '2000000', '7700000', '2150000', '2200000', '9800000', '9800000', '9800000', '9800000', '9800000', '9601000', '9700000', 'CASH', '9750000', '9800000', '9800000', '9800000', '9800000', '9800000', '9800000');",
                @"INSERT INTO `tblledgerparameters` (`UKSetllement`) VALUES ('1');",
                @"INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('001', 'Retail Price');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('002', 'Price List 2');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('003', 'Price List 3');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('004', 'Price List 4');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('005', 'Price List 5');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('006', 'Price List 6');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('007', 'Price List 7');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('008', 'Price List 8');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('009', 'Price List 9');INSERT INTO `tblpricelist` (`code`, `description`) VALUES ('010', 'Price List 10');",
                @"INSERT INTO `tblinventorycategory` (`code`, `description`) VALUES ('001', 'MAIN');",
                @"INSERT INTO `tblcustomercategories` (`cust_cat_code`, `cust_cat_description`) VALUES ('001', 'NONE');",
                @"INSERT INTO `tblsuppliercategories` (`sup_cat_code`, `sup_cat_description`) VALUES ('001', 'NONE');",
                @"INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('001', 'Standard Vat (15%)', '15.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('002', 'Zero Tax Charge (0%)', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('003', 'Bad debts (15%)', '15.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('004', 'Exempt/Non-supply (0%)', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('005', 'Export 2nd hand (15%)', '15.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('006', 'Vat adjustment (100%)', '100.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('007', '', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('008', '', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('009', '', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('010', '', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('011', '', '0.00');INSERT INTO `tbltaxtypes` (`tax_code`, `tax_description`, `tax_value`) VALUES ('012', '', '0.00');",
                @"INSERT INTO `tblusers` (`code`) VALUES ('001');",
                @"TRUNCATE `tblusergroups`;",
                @"INSERT INTO `tblusergroups` (`ID`, `code`, `name`, `POSCashSales`, `POSCardSales`, `POSAccountSales`, `POSPayout`, `POSRefundTaxShift`, `POSLineDiscount`, `POSSalesDiscount`, `POSPriceOverRide`, `POSSelectPrice`, `POSCashWithdrawal`, `POSAccessCashup`, `POSShowCashupTotals`, `POSVoidLine`, `POSVoidSale`, `POSOpenDrawer`, `POSTogglePrinter`, `POSReprintDocument`, `POSAllowSaveSale`, `POSExitPOS`, `POSSplitTender`, `POSAllowPriceChange`, `ERPProcessCashbook`, `ERPEditItem`, `ERPInventoryJournal`, `ERPJournalEntry`, `ERPStocktake`, `ERPShowQty`, `ERPEditCustomer`, `ERPCustomerCategory`, `ERPTaxinvoice`, `ERPCreditNote`, `ERPQuotation`, `ERPSalesOrder`, `ERPCustomerDicount`, `ERPCustomerLineDiscount`, `ERPEditSupplier`, `ERPSupplierCategory`, `ERPPurchaseOrder`, `ERPSupplierInvoice`, `ERPGRN`, `ERPReturnDebit`, `ERPSupplierDiscount`, `ERPSupplierLineDiscount`, `ERPEditGL`, `ERPBudget`, `ERPApproveGL`, `ERPItemCategory`, `ERPPriceChange`, `ERPReports`, `ERPZoomSupplier`, `ERPZoomCustomer`, `ERPZoomGL`, `ERPZoomItem`, `t1`, `t2`, `t3`, `t4`, `t5`, `t6`, `t7`, `t8`, `t9`, `t10`, `ERPParameters`, `ERPUserAccount`, `ERPUserGroups`, `ERPRunYearEnd`, `ERPImportPasteldb`, `ERPCRM`, `ERPMarketing`, `ERPAirTime`, `ERPKIP`, `ERPOrderApp`, `ERPLogistics`, `ERPSupport`, `ERPProudction`, `ERPAI`, `ERPPOS`, `ERPRestoreBackup`, `ERPEditStore`, `ERPEditProcessDates`, `ERPEditSellingPrice`, `ERPAllTransactions`, `POSAllowNegativeStock`, `ERPProcurementManagement`, `ERPRemoveOnHold`, `ERPBankRecon`, `ERPBulkEdit`, `ERPProforma`, `POSCreditNote`, `POSReprintInvoice`, `ERPAllCustomers`, `ERPGlobalDiscount`, `ERPLineDiscount`, `ERPFloat`, `ERPCashup`, `ERPBlindCashup`, `ERPReference`, `POSCopyInvoice`, `ERPMRP`, `ERPCopyInvoice`, `ERPHideCostPrice`, `ERPCloseCashup`, `ERPProcessInventoryJournal`, `ERPProcessIBT`, `ERPReportsGeneralLedger`, `ERPReportsCustomers`, `ERPReportsSuppliers`, `ERPReportsInventory`, `ERPReportsPOS`, `ERPReportsLaybye`, `ERPReportsPayouts`, `ERPReportsSystemAuditTrail`, `ERPReportsVoidItemListing`, `ERPReportsUserListing`, `ERPReportsCashupSummary`, `ERPGRNPriceChange`, `POSTransList`, `POSResume`, `POSSuspend`, `ERPChangeRep`, `ERPSerialAddEdit`, `ERPEnableDisableCust`, `ERPCustomerDoc`, `ERPCustomerAnalysis`, `ERPCustomerDetailedLedger`, `ERPCustomerBalance`, `ERPOutstandingQuote`, `ERPCustomerMonthly`, `ERPCustomerList`, `ERPCreditLimit`, `ERPEditTaxInvoice`, `ERPUpSell`, `ERPDeleteDoc`, `ERPAIChat`, `ERPAIInsight`, `ERPFinancialDash`) VALUES ('1', '001', 'ADMINISTRATOR', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '0', '0', '0', '0', '0', '0', '0', '0', '0', '0', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1', '1');",
                @"INSERT INTO tblmultistore (code, description) VALUES('001', 'Default Store');",
                @"INSERT INTO `tbldescription` (`code`, `description`) VALUES ('001', 'CREDIT / DEBIT CARDS - THANK YOU'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('002', 'EFT - THANK YOU'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('003', 'CASH PAYMENT - THANK YOU'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('004', 'CHEQUE PAYMENT - THANK YOU'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('005', 'HPN Couriers'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('006', 'SUPPLIER PAYMENT - APS'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('007', 'SUPPLIER PAYMENT - EFT'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('008', 'CASH DEPOSIT'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('009', 'PAYMENT THANK YOU'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('010', 'PAYMENT'); INSERT INTO `tbldescription` (`code`, `description`) VALUES ('011', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('012', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('013', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('014', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('015', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('016', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('017', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('018', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('019', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('020', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('021', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('022', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('023', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('024', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('025', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('026', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('027', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('028', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('029', '');INSERT INTO `tbldescription` (`code`, `description`) VALUES ('030', '');",
                @"INSERT INTO `tblbarcodelabels` (`code`, `description`, `name`) VALUES ('1', '40mm x 30mm Barcode Label', 'lb40x30'); INSERT INTO `tblbarcodelabels` (`code`, `description`, `name`) VALUES ('2', '100mm x 32mm Shelf Talker with Left Arrow', 'BC40x30');",
                @"INSERT INTO `tblparameters2` (`ID`) VALUES ('1');"
            };
        }

        internal static List<string> GetScripts()
        {
            return new List<string>
        {
            @"CREATE TABLE `tblparms` (`ID` int NOT NULL AUTO_INCREMENT,`vat_vendor` int DEFAULT '0',`user_smart_invoice` int DEFAULT '0',PRIMARY KEY (`ID`))",
            @"CREATE TABLE IF NOT EXISTS `tblactivitylog` (`idx` int NOT NULL AUTO_INCREMENT,  `timestamp` datetime DEFAULT NULL,  `form` varchar(100) DEFAULT NULL,  `activity` longtext,  `user` varchar(100) DEFAULT NULL,  PRIMARY KEY(`idx`)) ;",
            @"CREATE TABLE IF NOT EXISTS `tblasset_groups` (`group_id` int NOT NULL,  `description` varchar(100) DEFAULT NULL,  `fin_acc_num` varchar(50) DEFAULT NULL,  `depreciation_rate` decimal(19, 2) DEFAULT NULL,  PRIMARY KEY(`group_id`));",
            @"CREATE TABLE IF NOT EXISTS `tblasset_register` (  `item_code` varchar(50) NOT NULL,  `description` varchar(100) DEFAULT NULL,  `asset_group` int DEFAULT NULL,  `purchase_date` date DEFAULT NULL,  `value` decimal(19,2) DEFAULT NULL,  `serial_number` varchar(100) DEFAULT NULL,  `imei_number` varchar(100) DEFAULT NULL,  `depreciation_rate` decimal(19,2) DEFAULT NULL,  `depreciated_value` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`item_code`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankaccounts` (  `acc_num` varchar(100) NOT NULL,  `acc_name` varchar(150) DEFAULT NULL,  `branch_name` varchar(100) DEFAULT NULL,  `branch_code` varchar(10) DEFAULT NULL,  `total` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`acc_num`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankrecon` (  `idx` int NOT NULL DEFAULT '1',  `period` varchar(3) DEFAULT NULL,  `recon_date` date DEFAULT NULL,  `recontotal` decimal(19,2) DEFAULT NULL,  `statement` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankrecon_lines` (  `idx` int NOT NULL AUTO_INCREMENT,  `recon_id` int DEFAULT NULL,  `trans_id` int DEFAULT NULL,  `reconed` tinyint DEFAULT NULL,  PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbankstatements` (  `idx` int NOT NULL AUTO_INCREMENT,  `acc_num` varchar(100) DEFAULT NULL,  `bank_name` varchar(150) DEFAULT NULL,  `statement_date` date DEFAULT NULL,  `date_from` date DEFAULT NULL,  `date_to` date DEFAULT NULL,  `period` varchar(3) DEFAULT NULL,  `currency` char(3) DEFAULT 'ZAR',  `opening_balance` decimal(19,2) DEFAULT '0.00',  `closing_balance` decimal(19,2) DEFAULT '0.00',  `total_debit` decimal(19,2) DEFAULT '0.00',  `total_credit` decimal(19,2) DEFAULT '0.00',  `line_count` int DEFAULT '0',  `source_file` varchar(255) DEFAULT NULL,  `imported` datetime DEFAULT NULL,  `user` varchar(100) DEFAULT NULL,  PRIMARY KEY (`idx`),  KEY `idx_acc_period` (`acc_num`,`period`),  KEY `idx_statement_date` (`statement_date`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbankstatement_lines` (  `idx` int NOT NULL AUTO_INCREMENT,  `statement_id` int DEFAULT NULL,  `line_no` int DEFAULT NULL,  `trans_date` date DEFAULT NULL,  `value_date` date DEFAULT NULL,  `ref_no` varchar(100) DEFAULT NULL,  `description` varchar(500) DEFAULT NULL,  `debit` decimal(19,2) DEFAULT '0.00',  `credit` decimal(19,2) DEFAULT '0.00',  `balance` decimal(19,2) DEFAULT '0.00',  `trans_num` varchar(50) DEFAULT NULL,  `reconed` tinyint DEFAULT '0',  PRIMARY KEY (`idx`),  KEY `idx_statement_line` (`statement_id`,`line_no`),  KEY `idx_trans_date` (`trans_date`),  KEY `idx_trans_num` (`trans_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tblbankstatements'
                                      AND COLUMN_NAME = 'store'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tblbankstatements`
                                        ADD COLUMN `cashbook_account` varchar(10) DEFAULT NULL,
                                        ADD COLUMN `store` char(3) DEFAULT ''001''',
                                    'SELECT ''tblbankstatements already updated'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tblbankstatement_lines'
                                      AND COLUMN_NAME = 'user'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tblbankstatement_lines`
                                        DROP COLUMN `trans_num`,
                                        DROP COLUMN `reconed`,
                                        ADD COLUMN `gcs` char(1) DEFAULT NULL,
                                        ADD COLUMN `account_code` varchar(50) DEFAULT NULL,
                                        ADD COLUMN `account_desc` varchar(150) DEFAULT NULL,
                                        ADD COLUMN `auto_matched` tinyint DEFAULT ''0'',
                                        ADD COLUMN `include_row` tinyint DEFAULT ''1'',
                                        ADD COLUMN `status` varchar(20) DEFAULT ''NEW'',
                                        ADD COLUMN `journal_id` int DEFAULT NULL,
                                        ADD COLUMN `import_hash` char(40) DEFAULT NULL,
                                        ADD COLUMN `skip_reason` varchar(200) DEFAULT NULL,
                                        ADD COLUMN `user` varchar(100) DEFAULT NULL,
                                        DROP INDEX `idx_trans_num`,
                                        ADD KEY `idx_status` (`status`),
                                        ADD KEY `idx_journal` (`journal_id`),
                                        ADD KEY `idx_stmt_date` (`statement_id`,`trans_date`),
                                        ADD UNIQUE KEY `uq_import_hash` (`import_hash`)',
                                    'SELECT ''tblbankstatement_lines already updated'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"CREATE TABLE IF NOT EXISTS `tblbusiness` (  `company_name` varchar(200) DEFAULT NULL,  `tel_no` varchar(13) DEFAULT NULL,  `email` varchar(100) DEFAULT NULL,  `vat_no` varchar(50) DEFAULT NULL,  `reg_no` varchar(50) DEFAULT NULL,  `complex` varchar(100) DEFAULT NULL,  `street_addr` varchar(100) DEFAULT NULL,  `suburb` varchar(100) DEFAULT NULL,  `city` varchar(100) DEFAULT NULL,  `province` varchar(100) DEFAULT NULL,  `postal_code` varchar(100) DEFAULT NULL,  `bank` varchar(100) DEFAULT NULL,  `bank_acc_num` varchar(100) DEFAULT NULL,  `bank_branch_num` varchar(100) DEFAULT NULL,  `vat_perc` decimal(19,2) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbuttonlinks` (  `idx` int NOT NULL AUTO_INCREMENT,  `LinkCode` int DEFAULT NULL,  `LinkNum` int DEFAULT NULL,  `Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Color` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',  `Type` int DEFAULT NULL,  `Markup` decimal(19,2) DEFAULT NULL,  `Vat` decimal(19,2) DEFAULT NULL,  `Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `UsePrice` int DEFAULT NULL,  `Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblbuttons` (  `idx` int NOT NULL,  `Type` int DEFAULT NULL,  `Tender` int DEFAULT NULL,  `Caption` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Vat` decimal(19,2) DEFAULT NULL,  `Markup` decimal(19,2) DEFAULT NULL,  `Color` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',  `Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `UsePrice` int DEFAULT NULL,  `Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblcashup` (`ID` int NOT NULL AUTO_INCREMENT,  `R5c` decimal(19,2) DEFAULT '0.00',  `R2c` decimal(19,2) DEFAULT '0.00',  `R1c` decimal(19,2) DEFAULT '0.00',  `R10c` decimal(19,2) DEFAULT '0.00',  `R20c` decimal(19,2) DEFAULT '0.00',  `R50c` decimal(19,2) DEFAULT '0.00',  `R1` decimal(19,2) DEFAULT '0.00',  `R2` decimal(19,2) DEFAULT '0.00',  `R5` decimal(19,2) DEFAULT '0.00',  `R10` decimal(19,2) DEFAULT '0.00',  `R20` decimal(19,2) DEFAULT '0.00',  `R50` decimal(19,2) DEFAULT '0.00',  `R100` decimal(19,2) DEFAULT '0.00',  `R200` decimal(19,2) DEFAULT '0.00',  `R500` decimal(19,2) DEFAULT '0.00',  `ReportedCash` decimal(19,2) DEFAULT '0.00',  `CountedCash` decimal(19,2) DEFAULT '0.00',  `CountedCard` decimal(19,2) DEFAULT '0.00',  `CashShort` decimal(19,2) DEFAULT '0.00',  `Float` decimal(19,2) DEFAULT '0.00',  `OfflineCardCounted` decimal(19,2) DEFAULT '0.00',  `CardTotal` decimal(19,2) DEFAULT '0.00',  `ZapperTotal` decimal(19,2) DEFAULT '0.00',  `OfflineCardTotal` decimal(19,2) DEFAULT '0.00',  `ROATotal` decimal(19,2) DEFAULT '0.00',  `QRTotal` decimal(19,2) DEFAULT '0.00',  `ExtraTotal` decimal(19,2) DEFAULT '0.00',  `SnapScanTotal` decimal(19,2) DEFAULT '0.00',  `PayoutTotal` decimal(19,2) DEFAULT '0.00',  `AccountTotal` decimal(19,2) DEFAULT '0.00',  `VoidTotal` decimal(19,2) DEFAULT '0.00',  `BankTransfers` decimal(19,2) DEFAULT '0.00',  `RefundTotal` decimal(19,2) DEFAULT '0.00',  `SafeDropTotal` decimal(19,2) DEFAULT '0.00',  `TotalReported` decimal(19,2) DEFAULT '0.00',  `VoucherSales` decimal(19,2) DEFAULT '0.00',  `TotalCounted` decimal(19,2) DEFAULT '0.00',  `BankTotal` decimal(19,2) DEFAULT '0.00',  `TotalShort` decimal(19,2) DEFAULT '0.00',  `Date` datetime DEFAULT NULL,  `Cashier` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `HeadCount` int DEFAULT NULL,  `status` int DEFAULT '0',  `tillNum` varchar(3) COLLATE utf8mb4_bin DEFAULT '001',  `FloatAmount` decimal(19,2) DEFAULT '0.00',  `IssueFloatDate` date DEFAULT NULL,  `IssueFloatTime` time DEFAULT NULL,  `Time` time DEFAULT NULL,  `CountedEFT` decimal(19,2) DEFAULT '0.00',  `CountedVoucher` decimal(19,2) DEFAULT '0.00',  `CountedCheque` decimal(19,2) DEFAULT '0.00',  `CountedSnapScan` decimal(19,2) DEFAULT '0.00',  `CountedZapper` decimal(19,2) DEFAULT '0.00',  `CountedExtra` decimal(19,2) DEFAULT '0.00',  `CountedFNB` decimal(19,2) DEFAULT '0.00',  `CountedPayouts` decimal(19,2) DEFAULT '0.00',  `ChequeTotal` decimal(19,2) DEFAULT '0.00',  PRIMARY KEY (`ID`));",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tblcashup'
                                      AND COLUMN_NAME = 'CashupNum'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tblcashup` ADD COLUMN `CashupNum` VARCHAR(45) NULL;',
                                    'SELECT ''Column already exists'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"CREATE TABLE IF NOT EXISTS `tblcattypes` (`cat_type` varchar(50) NOT NULL,   `cat_type_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`cat_type`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcompanies` (   `idx` int NOT NULL,   `company_name` varchar(200) DEFAULT NULL,   `host` varchar(100) DEFAULT NULL,   `db` varchar(100) DEFAULT NULL,   `username` varchar(100) DEFAULT NULL,   `password` varchar(100) DEFAULT NULL,   `prefix` varchar(50) DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcustomercategories` (   `ID` int NOT NULL AUTO_INCREMENT,   `cust_cat_code` varchar(10) DEFAULT NULL,   `cust_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcustomers` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(100) DEFAULT NULL,`Description` varchar(200) DEFAULT NULL,`Category` varchar(3) DEFAULT '001',`Balance01` decimal(10,2) DEFAULT '0.00',`Balance02` decimal(10,2) DEFAULT '0.00',`Balance03` decimal(10,2) DEFAULT '0.00',`Balance04` decimal(10,2) DEFAULT '0.00',`Balance05` decimal(10,2) DEFAULT '0.00',`Balance06` decimal(10,2) DEFAULT '0.00',`Balance07` decimal(10,2) DEFAULT '0.00',`Balance08` decimal(10,2) DEFAULT '0.00',`Balance09` decimal(10,2) DEFAULT '0.00',`Balance10` decimal(10,2) DEFAULT '0.00',`Balance11` decimal(10,2) DEFAULT '0.00',`Balance12` decimal(10,2) DEFAULT '0.00',`Balance13` decimal(10,2) DEFAULT '0.00',`LastBal01` decimal(10,2) DEFAULT '0.00',`LastBal02` decimal(10,2) DEFAULT '0.00',`LastBal03` decimal(10,2) DEFAULT '0.00',`LastBal04` decimal(10,2) DEFAULT '0.00',`LastBal05` decimal(10,2) DEFAULT '0.00',`LastBal06` decimal(10,2) DEFAULT '0.00',`LastBal07` decimal(10,2) DEFAULT '0.00',`LastBal08` decimal(10,2) DEFAULT '0.00',`LastBal09` decimal(10,2) DEFAULT '0.00',`LastBal10` decimal(10,2) DEFAULT '0.00',`LastBal11` decimal(10,2) DEFAULT '0.00',`LastBal12` decimal(10,2) DEFAULT '0.00',`LastBal13` decimal(10,2) DEFAULT '0.00',`SalesBal01` decimal(10,2) DEFAULT '0.00',`SalesBal02` decimal(10,2) DEFAULT '0.00',`SalesBal03` decimal(10,2) DEFAULT '0.00',`SalesBal04` decimal(10,2) DEFAULT '0.00',`SalesBal05` decimal(10,2) DEFAULT '0.00',`SalesBal06` decimal(10,2) DEFAULT '0.00',`SalesBal07` decimal(10,2) DEFAULT '0.00',`SalesBal08` decimal(10,2) DEFAULT '0.00',`SalesBal09` decimal(10,2) DEFAULT '0.00',`SalesBal10` decimal(10,2) DEFAULT '0.00',`SalesBal11` decimal(10,2) DEFAULT '0.00',`SalesBal12` decimal(10,2) DEFAULT '0.00',`SalesBal13` decimal(10,2) DEFAULT '0.00',`LastSalesBal01` decimal(10,2) DEFAULT '0.00',`LastSalesBal02` decimal(10,2) DEFAULT '0.00',`LastSalesBal03` decimal(10,2) DEFAULT '0.00',`LastSalesBal04` decimal(10,2) DEFAULT '0.00',`LastSalesBal05` decimal(10,2) DEFAULT '0.00',`LastSalesBal06` decimal(10,2) DEFAULT '0.00',`LastSalesBal07` decimal(10,2) DEFAULT '0.00',`LastSalesBal08` decimal(10,2) DEFAULT '0.00',`LastSalesBal09` decimal(10,2) DEFAULT '0.00',`LastSalesBal10` decimal(10,2) DEFAULT '0.00',`LastSalesBal11` decimal(10,2) DEFAULT '0.00',`LastSalesBal12` decimal(10,2) DEFAULT '0.00',`LastSalesBal13` decimal(10,2) DEFAULT '0.00',`Address01` varchar(100) DEFAULT '',`Address02` varchar(50) DEFAULT '',`Address03` varchar(50) DEFAULT '',`Address04` varchar(50) DEFAULT '',`Address05` varchar(50) DEFAULT '',`Address06` varchar(45) DEFAULT '',`Address07` varchar(45) DEFAULT '',`Address08` varchar(45) DEFAULT '',`Address09` varchar(45) DEFAULT '',`PhysicalAddress1` varchar(100) DEFAULT '',`PhysicalAddress2` varchar(100) DEFAULT '',`PhysicalAddress3` varchar(100) DEFAULT '',`PhysicalAddress4` varchar(100) DEFAULT '',`PhysicalAddress5` varchar(100) DEFAULT '',`PhysicalAddress6` varchar(100) DEFAULT '',`PhysicalAddress7` varchar(100) DEFAULT '',`PhysicalAddress8` varchar(100) DEFAULT '',`PhysicalAddress9` varchar(100) DEFAULT '',`TaxCode` varchar(3) DEFAULT '',`DiscountType` varchar(3) DEFAULT '',`Blocked` tinyint DEFAULT '0',`Discount` decimal(10,2) DEFAULT '0.00',`Creditlimit` decimal(10,2) DEFAULT '0.00',`PriceRegime` varchar(3) DEFAULT '001',`Cellphone` varchar(20) DEFAULT '',`Tel` varchar(20) DEFAULT '',`Fax` varchar(20) DEFAULT '',`Email` varchar(500) DEFAULT '',`TaxRef` varchar(20) DEFAULT '',`UserDefined1` varchar(50) DEFAULT '',`UserDefined2` varchar(50) DEFAULT '',`UserDefined3` varchar(50) DEFAULT '',`UserDefined4` varchar(50) DEFAULT '',`UserDefined5` varchar(50) DEFAULT '',`UserDefined6` varchar(50) DEFAULT '',`Freight` enum('Y','N') NOT NULL DEFAULT 'N',`Ship` enum('Y','N') NOT NULL DEFAULT 'N',`UpdatedOn` date DEFAULT '2000-01-01',`CashAccount` int DEFAULT '0',`DocPrint` int DEFAULT '0',`DocContact` varchar(45) DEFAULT ' ',`StatePrint` int DEFAULT '0',`StateContact` varchar(45) DEFAULT ' ',`balance` decimal(10,2) DEFAULT '0.00',`Store` varchar(3) DEFAULT '001',`Posted` int DEFAULT '0',`notes` varchar(5000) DEFAULT '',`SalesRep` varchar(45) DEFAULT '',`Incl` int DEFAULT '0',`Status` int DEFAULT '0',`EmailDoc` enum('Y','N') DEFAULT 'N',`discount_type` varchar(3) DEFAULT '001',`on_hold` int DEFAULT '0',`open_item` int DEFAULT '0',`CustomerName` varchar(60) DEFAULT '',`VatNumber` varchar(45) DEFAULT '',`Birthday` date DEFAULT '1970-01-01',`Title` varchar(45) DEFAULT '',`LayBye` tinyint DEFAULT '0',`RegNumber` varchar(45) DEFAULT '',`OrderNumber` varchar(45) DEFAULT '',`terms` varchar(45) DEFAULT '000',`PhysicalAddress06` varchar(50) DEFAULT '',`PhysicalAddress07` varchar(50) DEFAULT '',`PhysicalAddress08` varchar(50) DEFAULT '',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`approved` int DEFAULT '1',`reference` varchar(50) DEFAULT '',`job_tile` varchar(10) DEFAULT '001',`birth_day` date DEFAULT '2000-01-01',`hide_credit_limit` int DEFAULT '0',`open_balance` decimal(19,2) DEFAULT '0.00',`PromoCode` varchar(3) DEFAULT 'P01',`bale` decimal(19,2) DEFAULT '0.00',`pack` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`),KEY `idx_name` (`Description`));",
            @"CREATE TABLE IF NOT EXISTS `tbldenominators` (   `ID` int NOT NULL AUTO_INCREMENT,   `num_500` varchar(10) DEFAULT '500',   `num_200` varchar(10) DEFAULT '200',   `num_100` varchar(10) DEFAULT '100',   `num_50` varchar(10) DEFAULT '50',   `num_20` varchar(10) DEFAULT '20',   `num_10` varchar(10) DEFAULT '10',   `num_5` varchar(10) DEFAULT '5',   `num_2` varchar(10) DEFAULT '2',   `num_1` varchar(10) DEFAULT '1',   `num_50c` varchar(10) DEFAULT '50c',   `num_20c` varchar(10) DEFAULT '20c',   `num_10c` varchar(10) DEFAULT '10c',   `num_5c` varchar(10) DEFAULT '5c',   `num_2c` varchar(10) DEFAULT '2c',   `num_1c` varchar(10) DEFAULT '1c',   `value_500` decimal(10,2) DEFAULT '0.00',   `value_200` decimal(10,2) DEFAULT '0.00',   `value_100` decimal(10,2) DEFAULT '0.00',   `value_50` decimal(10,2) DEFAULT '0.00',   `value_20` decimal(10,2) DEFAULT '0.00',   `value_10` decimal(10,2) DEFAULT '0.00',   `value_5` decimal(10,2) DEFAULT '0.00',   `value_2` decimal(10,2) DEFAULT '0.00',   `value_1` decimal(10,2) DEFAULT '0.00',   `value_50c` decimal(10,2) DEFAULT '0.00',   `value_20c` decimal(10,2) DEFAULT '0.00',   `value_10c` decimal(10,2) DEFAULT '0.00',   `value_5c` decimal(10,2) DEFAULT '0.00',   `value_2c` decimal(10,2) DEFAULT '0.00',   `value_1c` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblearlypaymentterms` (   `ID` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `description` varchar(45) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblemails` (   `ID` int NOT NULL AUTO_INCREMENT,   `email` varchar(500) DEFAULT '',   `smtp` varchar(50) DEFAULT '',   `password` varchar(5000) DEFAULT '',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblentrytype` (   `ID` int NOT NULL AUTO_INCREMENT,   `Code` text,   `Description` text,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblglocellsales` (   `idx` int NOT NULL AUTO_INCREMENT,   `RequestID` varchar(145) DEFAULT NULL,   `amount` decimal(19,2) DEFAULT NULL,   `datetime` datetime DEFAULT NULL,   `productID` varchar(45) DEFAULT NULL,   `productAmount` decimal(19,2) DEFAULT NULL,   `productName` varchar(145) DEFAULT NULL,   `productInstructions` varchar(445) DEFAULT NULL,   `token` varchar(145) DEFAULT NULL,   `serialNumber` varchar(145) DEFAULT NULL,   `reference` varchar(145) DEFAULT NULL,   `saleNum` varchar(45) DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblgroups` (`ID` int NOT NULL AUTO_INCREMENT, `store` varchar(3) DEFAULT '001', `code` varchar(5) DEFAULT NULL, `description` varchar(100) DEFAULT NULL, `sales` varchar(9) DEFAULT '1000000', `adjustments` varchar(9) DEFAULT '2100000', `cos` varchar(9) DEFAULT '2000000', `inventory` varchar(9) DEFAULT '7700000', `countvar` varchar(9) DEFAULT '2150000', `purvar` varchar(9) DEFAULT '2200000', `cash` varchar(9) DEFAULT '9800000', `voucher` varchar(9) DEFAULT '9800000', `credit_card` varchar(9) DEFAULT '9800000', `debit_ard` varchar(9) DEFAULT '9800000', `cheque` varchar(9) DEFAULT '9800000', `cashup_variance` varchar(9) DEFAULT '9601000', `stock_variance` varchar(9) DEFAULT '0000000', `cash_drop` varchar(50) DEFAULT 'CASH', `discount_account` varchar(9) DEFAULT '9750000', `snap_scan_account` varchar(9) DEFAULT '9800000', `zapper_account` varchar(9) DEFAULT '9800000', `fnbqr_account` varchar(9) DEFAULT '9800000', `uber_eats_account` varchar(9) DEFAULT '9800000', `delivery_pay_account` varchar(9) DEFAULT '9800000', `grn_control` varchar(9) DEFAULT '9100000', `depreciation` varchar(9) DEFAULT '0000000', `customer_control` varchar(9) DEFAULT '8000000', `cus_cashbook` varchar(9) DEFAULT '2700000', `supplier_control` varchar(9) DEFAULT '9000000', `sup_cashbook` varchar(9) DEFAULT '2700000', `tax_control` varchar(9) DEFAULT '9500000', PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblzradeviceConfig` (`ID` int NOT NULL AUTO_INCREMENT,TPIN VARCHAR(20),BranchId VARCHAR(10),DeviceSerial VARCHAR(100),SdcId VARCHAR(50),MrcNo VARCHAR(50),LastInvoiceNo BIGINT,LastReceiptNo BIGINT,CreatedAt DATETIME, PRIMARY KEY (`ID`))",
            @"CREATE TABLE IF NOT EXISTS `tblzradeviceConfig` (`ID` int NOT NULL AUTO_INCREMENT,TPIN VARCHAR(20),BranchId VARCHAR(10),DeviceSerial VARCHAR(100),SdcId VARCHAR(50),MrcNo VARCHAR(50),LastInvoiceNo BIGINT,LastReceiptNo BIGINT,CreatedAt DATETIME, PRIMARY KEY (`ID`))",
            @"DROP VIEW IF EXISTS view_sales_by_sales_code_gp; CREATE VIEW view_sales_by_sales_code_gp AS SELECT monthname(l.sale_date) AS MonthName, year(l.sale_date) yearSales, (cost_price*s.exchange_rate)*(CASE WHEN l.doc_type=2 THEN -quantity ELSE quantity END) As totalcostNew, s.sales_code, COALESCE(sm.Description, '') AS salesman_name, m.CurrencySymbol, l.doc_number, l.item_code, l.Description, (l.quantity) AS 'Quantity', (l.excl_price*l.exchange_rate_line) AS 'ExclPrice', l.type, (l.incl_price*l.exchange_rate_line) AS 'InclPrice', (l.tax*l.exchange_rate_line) AS 'Tax', ((l.incl_line_total-l.tax)*l.exchange_rate_line) AS 'ExclusiveTotal', (CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total-l.tax)*l.exchange_rate_line) ELSE 0 END) AS Jan, round((CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJan, (CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Feb, round((CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComFeb, (CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Mar, round((CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMar, (CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Apr, round((CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComApr, (CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS May, round((CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMay, (CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jun, round((CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJun, (CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jul, round((CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJul, (CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Aug, round((CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComAug, (CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Sep, round((CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComSep, (CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Oct, round((CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComOct, (CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Nov, round((CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComNov, (CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Decr,  round((CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComDecr, (l.incl_line_total*l.exchange_rate_line) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -((cost_price*l.exchange_rate_line)*l.quantity) ELSE ((cost_price*l.exchange_rate_line)*l.quantity) END As total_cost, CASE WHEN l.doc_type=2 THEN -(((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) ELSE (((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) END AS gp_amnt, CASE WHEN l.doc_type=2 THEN -(((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) ELSE (((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) END AS gp_per, l.commission_per, l.commission_item, round(((l.commission_per/100)*((l.incl_line_total-l.tax)*l.exchange_rate_line)), 2) AS 'CommAmount', l.com_group FROM tblsaleslines l JOIN tblsalesheader s ON l.doc_number=s.doc_number JOIN tblmultistore m ON l.Store = m.Code LEFT JOIN tblsalesman sm ON s.sales_code=sm.code JOIN tblparameters p WHERE l.doc_type IN (1 , 2) and l.item_code <> '.';",
            @"ALTER TABLE `tblproductattributes` ADD COLUMN `add_prod` INT NULL DEFAULT 1;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `processing_machine` VARCHAR(1000) NULL AFTER `zm_tax_code`, ADD COLUMN `processing_date` DATE NULL AFTER `processing_machine`, ADD COLUMN `processing_time` TIME NULL AFTER `processing_date`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `exchange_rate_line` DECIMAL(60,3) NULL DEFAULT 1.000 AFTER `int_line_total`;",
            @"CREATE TABLE IF NOT EXISTS `tblactivitylog` (`idx` int NOT NULL AUTO_INCREMENT,  `timestamp` datetime DEFAULT NULL,  `form` varchar(100) DEFAULT NULL,  `activity` longtext,  `user` varchar(100) DEFAULT NULL,  PRIMARY KEY(`idx`)) ; ",
            @"CREATE TABLE IF NOT EXISTS `tblasset_groups` (`group_id` int NOT NULL,  `description` varchar(100) DEFAULT NULL,  `fin_acc_num` varchar(50) DEFAULT NULL,  `depreciation_rate` decimal(19, 2) DEFAULT NULL,  PRIMARY KEY(`group_id`)); ",
            @"CREATE TABLE IF NOT EXISTS `tblasset_register` (  `item_code` varchar(50) NOT NULL,  `description` varchar(100) DEFAULT NULL,  `asset_group` int DEFAULT NULL,  `purchase_date` date DEFAULT NULL,  `value` decimal(19,2) DEFAULT NULL,  `serial_number` varchar(100) DEFAULT NULL,  `imei_number` varchar(100) DEFAULT NULL,  `depreciation_rate` decimal(19,2) DEFAULT NULL,  `depreciated_value` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`item_code`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankaccounts` (  `acc_num` varchar(100) NOT NULL,  `acc_name` varchar(150) DEFAULT NULL,  `branch_name` varchar(100) DEFAULT NULL,  `branch_code` varchar(10) DEFAULT NULL,  `total` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`acc_num`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankrecon` (  `idx` int NOT NULL DEFAULT '1',  `period` varchar(3) DEFAULT NULL,  `recon_date` date DEFAULT NULL,  `recontotal` decimal(19,2) DEFAULT NULL,  `statement` decimal(19,2) DEFAULT NULL,  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblbankrecon_lines` (  `idx` int NOT NULL AUTO_INCREMENT,  `recon_id` int DEFAULT NULL,  `trans_id` int DEFAULT NULL,  `reconed` tinyint DEFAULT NULL,  PRIMARY KEY (`idx`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbankstatements` (  `idx` int NOT NULL AUTO_INCREMENT,  `acc_num` varchar(100) DEFAULT NULL,  `bank_name` varchar(150) DEFAULT NULL,  `statement_date` date DEFAULT NULL,  `date_from` date DEFAULT NULL,  `date_to` date DEFAULT NULL,  `period` varchar(3) DEFAULT NULL,  `currency` char(3) DEFAULT 'ZAR',  `opening_balance` decimal(19,2) DEFAULT '0.00',  `closing_balance` decimal(19,2) DEFAULT '0.00',  `total_debit` decimal(19,2) DEFAULT '0.00',  `total_credit` decimal(19,2) DEFAULT '0.00',  `line_count` int DEFAULT '0',  `source_file` varchar(255) DEFAULT NULL,  `imported` datetime DEFAULT NULL,  `user` varchar(100) DEFAULT NULL,  PRIMARY KEY (`idx`),  KEY `idx_acc_period` (`acc_num`,`period`),  KEY `idx_statement_date` (`statement_date`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbankstatement_lines` (  `idx` int NOT NULL AUTO_INCREMENT,  `statement_id` int DEFAULT NULL,  `line_no` int DEFAULT NULL,  `trans_date` date DEFAULT NULL,  `value_date` date DEFAULT NULL,  `ref_no` varchar(100) DEFAULT NULL,  `description` varchar(500) DEFAULT NULL,  `debit` decimal(19,2) DEFAULT '0.00',  `credit` decimal(19,2) DEFAULT '0.00',  `balance` decimal(19,2) DEFAULT '0.00',  `trans_num` varchar(50) DEFAULT NULL,  `reconed` tinyint DEFAULT '0',  PRIMARY KEY (`idx`),  KEY `idx_statement_line` (`statement_id`,`line_no`),  KEY `idx_trans_date` (`trans_date`),  KEY `idx_trans_num` (`trans_num`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tblbankstatements'
                                      AND COLUMN_NAME = 'store'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tblbankstatements`
                                        ADD COLUMN `cashbook_account` varchar(10) DEFAULT NULL,
                                        ADD COLUMN `store` char(3) DEFAULT ''001''',
                                    'SELECT ''tblbankstatements already updated'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tblbankstatement_lines'
                                      AND COLUMN_NAME = 'user'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tblbankstatement_lines`
                                        DROP COLUMN `trans_num`,
                                        DROP COLUMN `reconed`,
                                        ADD COLUMN `gcs` char(1) DEFAULT NULL,
                                        ADD COLUMN `account_code` varchar(50) DEFAULT NULL,
                                        ADD COLUMN `account_desc` varchar(150) DEFAULT NULL,
                                        ADD COLUMN `auto_matched` tinyint DEFAULT ''0'',
                                        ADD COLUMN `include_row` tinyint DEFAULT ''1'',
                                        ADD COLUMN `status` varchar(20) DEFAULT ''NEW'',
                                        ADD COLUMN `journal_id` int DEFAULT NULL,
                                        ADD COLUMN `import_hash` char(40) DEFAULT NULL,
                                        ADD COLUMN `skip_reason` varchar(200) DEFAULT NULL,
                                        ADD COLUMN `user` varchar(100) DEFAULT NULL,
                                        DROP INDEX `idx_trans_num`,
                                        ADD KEY `idx_status` (`status`),
                                        ADD KEY `idx_journal` (`journal_id`),
                                        ADD KEY `idx_stmt_date` (`statement_id`,`trans_date`),
                                        ADD UNIQUE KEY `uq_import_hash` (`import_hash`)',
                                    'SELECT ''tblbankstatement_lines already updated'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"CREATE TABLE IF NOT EXISTS `tblbusiness` (  `company_name` varchar(200) DEFAULT NULL,  `tel_no` varchar(13) DEFAULT NULL,  `email` varchar(100) DEFAULT NULL,  `vat_no` varchar(50) DEFAULT NULL,  `reg_no` varchar(50) DEFAULT NULL,  `complex` varchar(100) DEFAULT NULL,  `street_addr` varchar(100) DEFAULT NULL,  `suburb` varchar(100) DEFAULT NULL,  `city` varchar(100) DEFAULT NULL,  `province` varchar(100) DEFAULT NULL,  `postal_code` varchar(100) DEFAULT NULL,  `bank` varchar(100) DEFAULT NULL,  `bank_acc_num` varchar(100) DEFAULT NULL,  `bank_branch_num` varchar(100) DEFAULT NULL,  `vat_perc` decimal(19,2) DEFAULT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;;",
            @"CREATE TABLE IF NOT EXISTS `tblbuttonlinks` (  `idx` int NOT NULL AUTO_INCREMENT,  `LinkCode` int DEFAULT NULL,  `LinkNum` int DEFAULT NULL,  `Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Color` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',  `Type` int DEFAULT NULL,  `Markup` decimal(19,2) DEFAULT NULL,  `Vat` decimal(19,2) DEFAULT NULL,  `Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `UsePrice` int DEFAULT NULL,  `Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblbuttons` (  `idx` int NOT NULL,  `Type` int DEFAULT NULL,  `Tender` int DEFAULT NULL,  `Caption` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `Vat` decimal(19,2) DEFAULT NULL,  `Markup` decimal(19,2) DEFAULT NULL,  `Color` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '155,126,244',  `Picture` varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `UsePrice` int DEFAULT NULL,  `Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `FontColor` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '255,255,255',  PRIMARY KEY (`idx`));",
            @"CREATE TABLE IF NOT EXISTS `tblcashup` (`ID` int NOT NULL AUTO_INCREMENT,  `R5c` decimal(19,2) DEFAULT '0.00',  `R2c` decimal(19,2) DEFAULT '0.00',  `R1c` decimal(19,2) DEFAULT '0.00',  `R10c` decimal(19,2) DEFAULT '0.00',  `R20c` decimal(19,2) DEFAULT '0.00',  `R50c` decimal(19,2) DEFAULT '0.00',  `R1` decimal(19,2) DEFAULT '0.00',  `R2` decimal(19,2) DEFAULT '0.00',  `R5` decimal(19,2) DEFAULT '0.00',  `R10` decimal(19,2) DEFAULT '0.00',  `R20` decimal(19,2) DEFAULT '0.00',  `R50` decimal(19,2) DEFAULT '0.00',  `R100` decimal(19,2) DEFAULT '0.00',  `R200` decimal(19,2) DEFAULT '0.00',  `R500` decimal(19,2) DEFAULT '0.00',  `ReportedCash` decimal(19,2) DEFAULT '0.00',  `CountedCash` decimal(19,2) DEFAULT '0.00',  `CountedCard` decimal(19,2) DEFAULT '0.00',  `CashShort` decimal(19,2) DEFAULT '0.00',  `Float` decimal(19,2) DEFAULT '0.00',  `OfflineCardCounted` decimal(19,2) DEFAULT '0.00',  `CardTotal` decimal(19,2) DEFAULT '0.00',  `ZapperTotal` decimal(19,2) DEFAULT '0.00',  `OfflineCardTotal` decimal(19,2) DEFAULT '0.00',  `ROATotal` decimal(19,2) DEFAULT '0.00',  `QRTotal` decimal(19,2) DEFAULT '0.00',  `ExtraTotal` decimal(19,2) DEFAULT '0.00',  `SnapScanTotal` decimal(19,2) DEFAULT '0.00',  `PayoutTotal` decimal(19,2) DEFAULT '0.00',  `AccountTotal` decimal(19,2) DEFAULT '0.00',  `VoidTotal` decimal(19,2) DEFAULT '0.00',  `BankTransfers` decimal(19,2) DEFAULT '0.00',  `RefundTotal` decimal(19,2) DEFAULT '0.00',  `SafeDropTotal` decimal(19,2) DEFAULT '0.00',  `TotalReported` decimal(19,2) DEFAULT '0.00',  `VoucherSales` decimal(19,2) DEFAULT '0.00',  `TotalCounted` decimal(19,2) DEFAULT '0.00',  `BankTotal` decimal(19,2) DEFAULT '0.00',  `TotalShort` decimal(19,2) DEFAULT '0.00',  `Date` datetime DEFAULT NULL,  `Cashier` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,  `HeadCount` int DEFAULT NULL,  `status` int DEFAULT '0',  `tillNum` varchar(3) COLLATE utf8mb4_bin DEFAULT '001',  `FloatAmount` decimal(19,2) DEFAULT '0.00',  `IssueFloatDate` date DEFAULT NULL,  `IssueFloatTime` time DEFAULT NULL,  `Time` time DEFAULT NULL,  `CountedEFT` decimal(19,2) DEFAULT '0.00',  `CountedVoucher` decimal(19,2) DEFAULT '0.00',  `CountedCheque` decimal(19,2) DEFAULT '0.00',  `CountedSnapScan` decimal(19,2) DEFAULT '0.00',  `CountedZapper` decimal(19,2) DEFAULT '0.00',  `CountedExtra` decimal(19,2) DEFAULT '0.00',  `CountedFNB` decimal(19,2) DEFAULT '0.00',  `CountedPayouts` decimal(19,2) DEFAULT '0.00',  `ChequeTotal` decimal(19,2) DEFAULT '0.00',  PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblcattypes` (`cat_type` varchar(50) NOT NULL,   `cat_type_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`cat_type`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcompanies` (   `idx` int NOT NULL,   `company_name` varchar(200) DEFAULT NULL,   `host` varchar(100) DEFAULT NULL,   `db` varchar(100) DEFAULT NULL,   `username` varchar(100) DEFAULT NULL,   `password` varchar(100) DEFAULT NULL,   `prefix` varchar(50) DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE `tblcountry` (`ID` int NOT NULL AUTO_INCREMENT, `code` varchar(5) DEFAULT NULL, `description` varchar(100) DEFAULT NULL, PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcustomercategories` (   `ID` int NOT NULL AUTO_INCREMENT,   `cust_cat_code` varchar(10) DEFAULT NULL,   `cust_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblcustomers` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(100) DEFAULT NULL,`Description` varchar(200) DEFAULT NULL,`Category` varchar(3) DEFAULT '001',`Balance01` decimal(10,2) DEFAULT '0.00',`Balance02` decimal(10,2) DEFAULT '0.00',`Balance03` decimal(10,2) DEFAULT '0.00',`Balance04` decimal(10,2) DEFAULT '0.00',`Balance05` decimal(10,2) DEFAULT '0.00',`Balance06` decimal(10,2) DEFAULT '0.00',`Balance07` decimal(10,2) DEFAULT '0.00',`Balance08` decimal(10,2) DEFAULT '0.00',`Balance09` decimal(10,2) DEFAULT '0.00',`Balance10` decimal(10,2) DEFAULT '0.00',`Balance11` decimal(10,2) DEFAULT '0.00',`Balance12` decimal(10,2) DEFAULT '0.00',`Balance13` decimal(10,2) DEFAULT '0.00',`LastBal01` decimal(10,2) DEFAULT '0.00',`LastBal02` decimal(10,2) DEFAULT '0.00',`LastBal03` decimal(10,2) DEFAULT '0.00',`LastBal04` decimal(10,2) DEFAULT '0.00',`LastBal05` decimal(10,2) DEFAULT '0.00',`LastBal06` decimal(10,2) DEFAULT '0.00',`LastBal07` decimal(10,2) DEFAULT '0.00',`LastBal08` decimal(10,2) DEFAULT '0.00',`LastBal09` decimal(10,2) DEFAULT '0.00',`LastBal10` decimal(10,2) DEFAULT '0.00',`LastBal11` decimal(10,2) DEFAULT '0.00',`LastBal12` decimal(10,2) DEFAULT '0.00',`LastBal13` decimal(10,2) DEFAULT '0.00',`SalesBal01` decimal(10,2) DEFAULT '0.00',`SalesBal02` decimal(10,2) DEFAULT '0.00',`SalesBal03` decimal(10,2) DEFAULT '0.00',`SalesBal04` decimal(10,2) DEFAULT '0.00',`SalesBal05` decimal(10,2) DEFAULT '0.00',`SalesBal06` decimal(10,2) DEFAULT '0.00',`SalesBal07` decimal(10,2) DEFAULT '0.00',`SalesBal08` decimal(10,2) DEFAULT '0.00',`SalesBal09` decimal(10,2) DEFAULT '0.00',`SalesBal10` decimal(10,2) DEFAULT '0.00',`SalesBal11` decimal(10,2) DEFAULT '0.00',`SalesBal12` decimal(10,2) DEFAULT '0.00',`SalesBal13` decimal(10,2) DEFAULT '0.00',`LastSalesBal01` decimal(10,2) DEFAULT '0.00',`LastSalesBal02` decimal(10,2) DEFAULT '0.00',`LastSalesBal03` decimal(10,2) DEFAULT '0.00',`LastSalesBal04` decimal(10,2) DEFAULT '0.00',`LastSalesBal05` decimal(10,2) DEFAULT '0.00',`LastSalesBal06` decimal(10,2) DEFAULT '0.00',`LastSalesBal07` decimal(10,2) DEFAULT '0.00',`LastSalesBal08` decimal(10,2) DEFAULT '0.00',`LastSalesBal09` decimal(10,2) DEFAULT '0.00',`LastSalesBal10` decimal(10,2) DEFAULT '0.00',`LastSalesBal11` decimal(10,2) DEFAULT '0.00',`LastSalesBal12` decimal(10,2) DEFAULT '0.00',`LastSalesBal13` decimal(10,2) DEFAULT '0.00',`Address01` varchar(100) DEFAULT '',`Address02` varchar(50) DEFAULT '',`Address03` varchar(50) DEFAULT '',`Address04` varchar(50) DEFAULT '',`Address05` varchar(50) DEFAULT '',`Address06` varchar(45) DEFAULT '',`Address07` varchar(45) DEFAULT '',`Address08` varchar(45) DEFAULT '',`Address09` varchar(45) DEFAULT '',`PhysicalAddress1` varchar(100) DEFAULT '',`PhysicalAddress2` varchar(100) DEFAULT '',`PhysicalAddress3` varchar(100) DEFAULT '',`PhysicalAddress4` varchar(100) DEFAULT '',`PhysicalAddress5` varchar(100) DEFAULT '',`PhysicalAddress6` varchar(100) DEFAULT '',`PhysicalAddress7` varchar(100) DEFAULT '',`PhysicalAddress8` varchar(100) DEFAULT '',`PhysicalAddress9` varchar(100) DEFAULT '',`TaxCode` varchar(3) DEFAULT '',`DiscountType` varchar(3) DEFAULT '',`Blocked` tinyint DEFAULT '0',`Discount` decimal(10,2) DEFAULT '0.00',`Creditlimit` decimal(10,2) DEFAULT '0.00',`PriceRegime` varchar(3) DEFAULT '001',`Cellphone` varchar(20) DEFAULT '',`Tel` varchar(20) DEFAULT '',`Fax` varchar(20) DEFAULT '',`Email` varchar(500) DEFAULT '',`TaxRef` varchar(20) DEFAULT '',`UserDefined1` varchar(50) DEFAULT '',`UserDefined2` varchar(50) DEFAULT '',`UserDefined3` varchar(50) DEFAULT '',`UserDefined4` varchar(50) DEFAULT '',`UserDefined5` varchar(50) DEFAULT '',`UserDefined6` varchar(50) DEFAULT '',`Freight` enum('Y','N') NOT NULL DEFAULT 'N',`Ship` enum('Y','N') NOT NULL DEFAULT 'N',`UpdatedOn` date DEFAULT '2000-01-01',`CashAccount` int DEFAULT '0',`DocPrint` int DEFAULT '0',`DocContact` varchar(45) DEFAULT ' ',`StatePrint` int DEFAULT '0',`StateContact` varchar(45) DEFAULT ' ',`balance` decimal(10,2) DEFAULT '0.00',`Store` varchar(3) DEFAULT '001',`Posted` int DEFAULT '0',`notes` varchar(5000) DEFAULT '',`SalesRep` varchar(45) DEFAULT '',`Incl` int DEFAULT '0',`Status` int DEFAULT '0',`EmailDoc` enum('Y','N') DEFAULT 'N',`discount_type` varchar(3) DEFAULT '001',`on_hold` int DEFAULT '0',`open_item` int DEFAULT '0',`CustomerName` varchar(60) DEFAULT '',`VatNumber` varchar(45) DEFAULT '',`Birthday` date DEFAULT '1970-01-01',`Title` varchar(45) DEFAULT '',`LayBye` tinyint DEFAULT '0',`RegNumber` varchar(45) DEFAULT '',`OrderNumber` varchar(45) DEFAULT '',`terms` varchar(45) DEFAULT '000',`PhysicalAddress06` varchar(50) DEFAULT '',`PhysicalAddress07` varchar(50) DEFAULT '',`PhysicalAddress08` varchar(50) DEFAULT '',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`approved` int DEFAULT '1',`reference` varchar(50) DEFAULT '',`job_tile` varchar(10) DEFAULT '001',`birth_day` date DEFAULT '2000-01-01',`hide_credit_limit` int DEFAULT '0',`open_balance` decimal(19,2) DEFAULT '0.00',`PromoCode` varchar(3) DEFAULT 'P01',`bale` decimal(19,2) DEFAULT '0.00',`pack` decimal(19,2) DEFAULT '0.00',PRIMARY KEY (`ID`),KEY `idx_name` (`Description`));",
            @"CREATE TABLE IF NOT EXISTS `tbldenominators` (   `ID` int NOT NULL AUTO_INCREMENT,   `num_500` varchar(10) DEFAULT '500',   `num_200` varchar(10) DEFAULT '200',   `num_100` varchar(10) DEFAULT '100',   `num_50` varchar(10) DEFAULT '50',   `num_20` varchar(10) DEFAULT '20',   `num_10` varchar(10) DEFAULT '10',   `num_5` varchar(10) DEFAULT '5',   `num_2` varchar(10) DEFAULT '2',   `num_1` varchar(10) DEFAULT '1',   `num_50c` varchar(10) DEFAULT '50c',   `num_20c` varchar(10) DEFAULT '20c',   `num_10c` varchar(10) DEFAULT '10c',   `num_5c` varchar(10) DEFAULT '5c',   `num_2c` varchar(10) DEFAULT '2c',   `num_1c` varchar(10) DEFAULT '1c',   `value_500` decimal(10,2) DEFAULT '0.00',   `value_200` decimal(10,2) DEFAULT '0.00',   `value_100` decimal(10,2) DEFAULT '0.00',   `value_50` decimal(10,2) DEFAULT '0.00',   `value_20` decimal(10,2) DEFAULT '0.00',   `value_10` decimal(10,2) DEFAULT '0.00',   `value_5` decimal(10,2) DEFAULT '0.00',   `value_2` decimal(10,2) DEFAULT '0.00',   `value_1` decimal(10,2) DEFAULT '0.00',   `value_50c` decimal(10,2) DEFAULT '0.00',   `value_20c` decimal(10,2) DEFAULT '0.00',   `value_10c` decimal(10,2) DEFAULT '0.00',   `value_5c` decimal(10,2) DEFAULT '0.00',   `value_2c` decimal(10,2) DEFAULT '0.00',   `value_1c` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblearlypaymentterms` (   `ID` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `description` varchar(45) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblemails` (   `ID` int NOT NULL AUTO_INCREMENT,   `email` varchar(500) DEFAULT '',   `smtp` varchar(50) DEFAULT '',   `password` varchar(5000) DEFAULT '',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblentrytype` (   `ID` int NOT NULL AUTO_INCREMENT,   `Code` text,   `Description` text,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblglocellsales` (   `idx` int NOT NULL AUTO_INCREMENT,   `RequestID` varchar(145) DEFAULT NULL,   `amount` decimal(19,2) DEFAULT NULL,   `datetime` datetime DEFAULT NULL,   `productID` varchar(45) DEFAULT NULL,   `productAmount` decimal(19,2) DEFAULT NULL,   `productName` varchar(145) DEFAULT NULL,   `productInstructions` varchar(445) DEFAULT NULL,   `token` varchar(145) DEFAULT NULL,   `serialNumber` varchar(145) DEFAULT NULL,   `reference` varchar(145) DEFAULT NULL,   `saleNum` varchar(45) DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblgroups` (`ID` int NOT NULL AUTO_INCREMENT, `store` varchar(3) DEFAULT '001', `code` varchar(5) DEFAULT NULL, `description` varchar(100) DEFAULT NULL, `sales` varchar(9) DEFAULT '1000000', `adjustments` varchar(9) DEFAULT '2100000', `cos` varchar(9) DEFAULT '2000000', `inventory` varchar(9) DEFAULT '7700000', `countvar` varchar(9) DEFAULT '2150000', `purvar` varchar(9) DEFAULT '2200000', `cash` varchar(9) DEFAULT '9800000', `voucher` varchar(9) DEFAULT '9800000', `credit_card` varchar(9) DEFAULT '9800000', `debit_ard` varchar(9) DEFAULT '9800000', `cheque` varchar(9) DEFAULT '9800000', `cashup_variance` varchar(9) DEFAULT '9601000', `stock_variance` varchar(9) DEFAULT '0000000', `cash_drop` varchar(50) DEFAULT 'CASH', `discount_account` varchar(9) DEFAULT '9750000', `snap_scan_account` varchar(9) DEFAULT '9800000', `zapper_account` varchar(9) DEFAULT '9800000', `fnbqr_account` varchar(9) DEFAULT '9800000', `uber_eats_account` varchar(9) DEFAULT '9800000', `delivery_pay_account` varchar(9) DEFAULT '9800000', `grn_control` varchar(9) DEFAULT '9100000', `depreciation` varchar(9) DEFAULT '0000000', `customer_control` varchar(9) DEFAULT '8000000', `cus_cashbook` varchar(9) DEFAULT '2700000', `supplier_control` varchar(9) DEFAULT '9000000', `sup_cashbook` varchar(9) DEFAULT '2700000', `tax_control` varchar(9) DEFAULT '9500000', PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblinventory` (`id` int NOT NULL AUTO_INCREMENT,`item_code` varchar(20) DEFAULT NULL,`description_1` varchar(100) DEFAULT '',`description_2` varchar(100) DEFAULT '',`barcode` varchar(20) DEFAULT '',`unit_size` varchar(20) DEFAULT '',`physical_item` int DEFAULT '0',`blocked` int DEFAULT '0',`category_main` varchar(3) DEFAULT '0',`category_sub` varchar(3) DEFAULT '0',`category_last` varchar(3) DEFAULT '0',`sales_tax_type` varchar(3) DEFAULT '001',`purchase_tax_type` varchar(3) DEFAULT '001',`allow_tax` int DEFAULT '0',`user_define_1` varchar(50) DEFAULT '',`user_define_2` varchar(50) DEFAULT '',`user_define_3` varchar(50) DEFAULT '',`user_define_4` varchar(50) DEFAULT '',`user_define_5` varchar(50) DEFAULT '',`kitchen_item` int DEFAULT '0',`kitchen_printer` varchar(500) DEFAULT '',`bin_number` varchar(20) DEFAULT '',`image` longblob,`recipe_item` int DEFAULT '0',`lot_item` int DEFAULT 0,`UseRecipe` enum('Y','N') DEFAULT 'N',`hide_look_up` int DEFAULT '0',`commodity_code` varchar(45) DEFAULT '',`net_mass` decimal(10,3) DEFAULT '0.000',`row_num` varchar(100) DEFAULT '',`shelf_num` varchar(100) DEFAULT '',`shelf_life` int DEFAULT '0',`special_type` varchar(100) DEFAULT '',  `special_from` datetime DEFAULT '2024-01-01 00:00:00',  `special_to` datetime DEFAULT '2024-01-01 00:00:00',  `return_only` int DEFAULT '0',  `commodity_item` int DEFAULT '0',  `commission_item` int DEFAULT '0',  `weight_pos` int DEFAULT '0',  `serial_item` int DEFAULT '0',  `hide_lookup` int DEFAULT '0',  `print_kitchen` int DEFAULT '0',  `allow_fraction` int DEFAULT '0',  `scale_item` tinyint DEFAULT NULL,  `open_item` int DEFAULT '0',  `approved` int DEFAULT '0',  `delivery_item` int DEFAULT '0',  `c_date` date DEFAULT '2000-01-01',  `m_date` date DEFAULT '2000-01-01',  PRIMARY KEY (`id`));",
            @"CREATE TABLE IF NOT EXISTS `tblinventory_levels` (   `stockcode` varchar(50) NOT NULL,   `soh` decimal(19,2) DEFAULT NULL,   `soh2` decimal(19,2) DEFAULT NULL,   `stock_bought` decimal(19,2) DEFAULT NULL,   `stock_sold` decimal(19,2) DEFAULT NULL,   PRIMARY KEY (`stockcode`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblinventory_properties` (   `stockcode` varchar(50) NOT NULL,   `runtime` decimal(19,2) DEFAULT NULL,   `leadtime` decimal(19,2) DEFAULT NULL,   `minimum_stock` decimal(19,2) DEFAULT NULL,   `maximum_stock` decimal(19,2) DEFAULT NULL,   `days_in_stock` decimal(19,2) DEFAULT NULL,   `serial_item` tinyint DEFAULT NULL,   `unit` varchar(10) DEFAULT NULL,   `weight` decimal(19,2) DEFAULT NULL,   `box_height` decimal(19,2) DEFAULT NULL,   `box_length` decimal(19,2) DEFAULT NULL,   `box_width` decimal(19,2) DEFAULT NULL,   `box_pack_size` decimal(19,2) DEFAULT NULL,   `pallet_height` decimal(19,2) DEFAULT NULL,   `pallet_length` decimal(19,2) DEFAULT NULL,   `pallet_width` decimal(19,2) DEFAULT NULL,   `pallet_pack_size` decimal(19,2) DEFAULT NULL,   `open_name` tinyint DEFAULT NULL,   `open_price` tinyint DEFAULT NULL,   `refercode` varchar(50) DEFAULT NULL,   `recipecode` varchar(50) DEFAULT NULL,   `packsize` decimal(19,2) DEFAULT NULL,   `slave_item` tinyint DEFAULT NULL,   `master_code` varchar(50) DEFAULT NULL,   PRIMARY KEY (`stockcode`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblinventorycategory` (   `ID` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `description` varchar(45) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblinventorycategorysub` (   `id` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `main` varchar(45) DEFAULT NULL,   `description` varchar(500) DEFAULT NULL,   PRIMARY KEY (`id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblinventorycatsublast` (   `ID` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `sub` varchar(45) DEFAULT NULL,   `main` varchar(45) DEFAULT NULL,   `description` varchar(500) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tbljournalparameter` (   `ID` int NOT NULL AUTO_INCREMENT,   `store_from` varchar(45) DEFAULT '',   `store_to` varchar(45) DEFAULT '',   `reference` varchar(100) DEFAULT '',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tbljournals` (   `ID` int NOT NULL AUTO_INCREMENT,   `DocNumber` varchar(45) DEFAULT NULL,   `Period` varchar(45) DEFAULT NULL,   `Date` date DEFAULT NULL,   `Account` varchar(20) DEFAULT NULL,   `Reference` varchar(200) DEFAULT NULL,   `Description` varchar(100) DEFAULT NULL,   `Debit` decimal(10,2) DEFAULT '0.00',   `Credit` decimal(10,2) DEFAULT '0.00',   `Contra` varchar(8) DEFAULT NULL,   `Store` varchar(3) DEFAULT NULL,   `Type` varchar(45) DEFAULT NULL,   `GCS` varchar(1) DEFAULT NULL,   `QtyIn` decimal(10,2) DEFAULT '0.00',   `QtyOut` decimal(10,2) DEFAULT '0.00',   `PeriodQty` decimal(10,2) DEFAULT '0.00',   `Average` decimal(10,2) DEFAULT '0.00',   `UnitCost` decimal(10,2) DEFAULT '0.00',   `NewQty` decimal(10,2) DEFAULT '0.00',   `Value` decimal(10,2) DEFAULT '0.00',   `StoreTo` varchar(3) DEFAULT NULL,   `Tax` decimal(10,2) DEFAULT '0.00',   `DC` varchar(2) DEFAULT NULL,   `UserID` varchar(45) DEFAULT '1',   `MainAccoutnNumber` varchar(7) DEFAULT NULL,   `MainAccountNumber` varchar(7) DEFAULT NULL,   `Matched` tinyint DEFAULT '0',   `Matched_Amount` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblledger` (`ID` int NOT NULL AUTO_INCREMENT, `Number` varchar(8) DEFAULT NULL, `Description` varchar(100) DEFAULT NULL, `Category` char(3) DEFAULT NULL, `SubCategory` char(3) DEFAULT NULL, `LastCategory` char(3) DEFAULT NULL, `BalanceThis01` decimal(10,2) DEFAULT '0.00', `BalanceThis02` decimal(10,2) DEFAULT '0.00', `BalanceThis03` decimal(10,2) DEFAULT '0.00', `BalanceThis04` decimal(10,2) DEFAULT '0.00', `BalanceThis05` decimal(10,2) DEFAULT '0.00', `BalanceThis06` decimal(10,2) DEFAULT '0.00', `BalanceThis07` decimal(10,2) DEFAULT '0.00', `BalanceThis08` decimal(10,2) DEFAULT '0.00', `BalanceThis09` decimal(10,2) DEFAULT '0.00', `BalanceThis10` decimal(10,2) DEFAULT '0.00', `BalanceThis11` decimal(10,2) DEFAULT '0.00', `BalanceThis12` decimal(10,2) DEFAULT '0.00', `BalanceThis13` decimal(10,2) DEFAULT '0.00', `BalanceLast01` decimal(10,2) DEFAULT '0.00', `BalanceLast02` decimal(10,2) DEFAULT '0.00', `BalanceLast03` decimal(10,2) DEFAULT '0.00', `BalanceLast04` decimal(10,2) DEFAULT '0.00', `BalanceLast05` decimal(10,2) DEFAULT '0.00', `BalanceLast06` decimal(10,2) DEFAULT '0.00', `BalanceLast07` decimal(10,2) DEFAULT '0.00', `BalanceLast08` decimal(10,2) DEFAULT '0.00', `BalanceLast09` decimal(10,2) DEFAULT '0.00', `BalanceLast10` decimal(10,2) DEFAULT '0.00', `BalanceLast11` decimal(10,2) DEFAULT '0.00', `BalanceLast12` decimal(10,2) DEFAULT '0.00', `BalanceLast13` decimal(10,2) DEFAULT '0.00', `Blocked` int DEFAULT '0', `TaxType` char(3) DEFAULT '001', `DefaultTax` char(3) DEFAULT '001', `Store` char(3) DEFAULT '001', `ProductCode` varchar(15) DEFAULT '', `Balance` decimal(10,2) DEFAULT '0.00', `Status` int DEFAULT '0', `PayOut` int DEFAULT '0', `Selection` varchar(45) DEFAULT '0', `MainAccoutnNumber` varchar(7) DEFAULT '-1', `BudgetThis01` decimal(10,2) DEFAULT '0.00', `BudgetThis02` decimal(10,2) DEFAULT '0.00', `BudgetThis03` decimal(10,2) DEFAULT '0.00', `BudgetThis04` decimal(10,2) DEFAULT '0.00', `BudgetThis05` decimal(10,2) DEFAULT '0.00', `BudgetThis06` decimal(10,2) DEFAULT '0.00', `BudgetThis07` decimal(10,2) DEFAULT '0.00', `BudgetThis08` decimal(10,2) DEFAULT '0.00', `BudgetThis09` decimal(10,2) DEFAULT '0.00', `BudgetThis10` decimal(10,2) DEFAULT '0.00', `BudgetThis11` decimal(10,2) DEFAULT '0.00', `BudgetThis12` decimal(10,2) DEFAULT '0.00', `BudgetThis13` decimal(10,2) DEFAULT '0.00', `BudgetLast01` decimal(10,2) DEFAULT '0.00', `BudgetLast02` decimal(10,2) DEFAULT '0.00', `BudgetLast03` decimal(10,2) DEFAULT '0.00', `BudgetLast04` decimal(10,2) DEFAULT '0.00', `BudgetLast05` decimal(10,2) DEFAULT '0.00', `BudgetLast06` decimal(10,2) DEFAULT '0.00', `BudgetLast07` decimal(10,2) DEFAULT '0.00', `BudgetLast08` decimal(10,2) DEFAULT '0.00', `BudgetLast09` decimal(10,2) DEFAULT '0.00', `BudgetLast10` decimal(10,2) DEFAULT '0.00', `BudgetLast11` decimal(10,2) DEFAULT '0.00', `BudgetLast12` decimal(10,2) DEFAULT '0.00', `BudgetLast13` decimal(10,2) DEFAULT '0.00', `BudgetNext01` decimal(10,2) DEFAULT '0.00', `BudgetNext02` decimal(10,2) DEFAULT '0.00', `BudgetNext03` decimal(10,2) DEFAULT '0.00', `BudgetNext04` decimal(10,2) DEFAULT '0.00', `BudgetNext05` decimal(10,2) DEFAULT '0.00', `BudgetNext06` decimal(10,2) DEFAULT '0.00', `BudgetNext07` decimal(10,2) DEFAULT '0.00', `BudgetNext08` decimal(10,2) DEFAULT '0.00', `BudgetNext09` decimal(10,2) DEFAULT '0.00', `BudgetNext10` decimal(10,2) DEFAULT '0.00', `BudgetNext11` decimal(10,2) DEFAULT '0.00', `BudgetNext12` decimal(10,2) DEFAULT '0.00', `BudgetNext13` decimal(10,2) DEFAULT '0.00', `MainAccountNumber` varchar(7) DEFAULT '-1', `ViewOrder` int DEFAULT '0', `approved` int DEFAULT '1', PRIMARY KEY (`ID`))",
            @"CREATE TABLE IF NOT EXISTS `tblledgerparameters` (   `ID` int NOT NULL AUTO_INCREMENT,   `UKSetllement` varchar(20) DEFAULT '0',   `LastProfitLoosAmnt` decimal(10,2) DEFAULT '0.00',   `PeriodAccThis` varchar(45) DEFAULT 'NNNNNNNNNNNNN',   `PeriodAccLast` varchar(45) DEFAULT 'NNNNNNNNNNNNN',   `SalesAccount` varchar(8) DEFAULT NULL,   `PurchasesAccount` varchar(8) DEFAULT NULL,   `UseTax` double DEFAULT NULL,   `StartYear` int DEFAULT NULL,   `StartMonth` varchar(20) DEFAULT NULL,   `NumberPeriodsThis` int DEFAULT NULL,   `NumberPeriodsLast` int DEFAULT NULL,   `PeriodAccessedThis` varchar(45) DEFAULT NULL,   `PeriodAccessedLast` varchar(45) DEFAULT NULL,   `PeriodStart01This` date DEFAULT NULL,   `PeriodStart02This` date DEFAULT NULL,   `PeriodStart03This` date DEFAULT NULL,   `PeriodStart04This` date DEFAULT NULL,   `PeriodStart05This` date DEFAULT NULL,   `PeriodStart06This` date DEFAULT NULL,   `PeriodStart07This` date DEFAULT NULL,   `PeriodStart08This` date DEFAULT NULL,   `PeriodStart09This` date DEFAULT NULL,   `PeriodStart10This` date DEFAULT NULL,   `PeriodStart11This` date DEFAULT NULL,   `PeriodStart12This` date DEFAULT NULL,   `PeriodStart13This` date DEFAULT NULL,   `PeriodStart01Last` date DEFAULT NULL,   `PeriodStart02Last` date DEFAULT NULL,   `PeriodStart03Last` date DEFAULT NULL,   `PeriodStart04Last` date DEFAULT NULL,   `PeriodStart05Last` date DEFAULT NULL,   `PeriodStart06Last` date DEFAULT NULL,   `PeriodStart07Last` date DEFAULT NULL,   `PeriodStart08Last` date DEFAULT NULL,   `PeriodStart09Last` date DEFAULT NULL,   `PeriodStart10Last` date DEFAULT NULL,   `PeriodStart11Last` date DEFAULT NULL,   `PeriodStart12Last` date DEFAULT NULL,   `PeriodStart13Last` date DEFAULT NULL,   `PeriodEnd01This` date DEFAULT NULL,   `PeriodEnd02This` date DEFAULT NULL,   `PeriodEnd03This` date DEFAULT NULL,   `PeriodEnd04This` date DEFAULT NULL,   `PeriodEnd05This` date DEFAULT NULL,   `PeriodEnd06This` date DEFAULT NULL,   `PeriodEnd07This` date DEFAULT NULL,   `PeriodEnd08This` date DEFAULT NULL,   `PeriodEnd09This` date DEFAULT NULL,   `PeriodEnd10This` date DEFAULT NULL,   `PeriodEnd11This` date DEFAULT NULL,   `PeriodEnd12This` date DEFAULT NULL,   `PeriodEnd13This` date DEFAULT NULL,   `PeriodEnd01Last` date DEFAULT NULL,   `PeriodEnd02Last` date DEFAULT NULL,   `PeriodEnd03Last` date DEFAULT NULL,   `PeriodEnd04Last` date DEFAULT NULL,   `PeriodEnd05Last` date DEFAULT NULL,   `PeriodEnd06Last` date DEFAULT NULL,   `PeriodEnd07Last` date DEFAULT NULL,   `PeriodEnd08Last` date DEFAULT NULL,   `PeriodEnd09Last` date DEFAULT NULL,   `PeriodEnd10Last` date DEFAULT NULL,   `PeriodEnd11Last` date DEFAULT NULL,   `PeriodEnd12Last` date DEFAULT NULL,   `PeriodEnd13Last` date DEFAULT NULL,   `PeriodDesc01This` varchar(45) DEFAULT NULL,   `PeriodDesc02This` varchar(45) DEFAULT NULL,   `PeriodDesc03This` varchar(45) DEFAULT NULL,   `PeriodDesc04This` varchar(45) DEFAULT NULL,   `PeriodDesc05This` varchar(45) DEFAULT NULL,   `PeriodDesc06This` varchar(45) DEFAULT NULL,   `PeriodDesc07This` varchar(45) DEFAULT NULL,   `PeriodDesc08This` varchar(45) DEFAULT NULL,   `PeriodDesc09This` varchar(45) DEFAULT NULL,   `PeriodDesc10This` varchar(45) DEFAULT NULL,   `PeriodDesc11This` varchar(45) DEFAULT NULL,   `PeriodDesc12This` varchar(45) DEFAULT NULL,   `PeriodDesc13This` varchar(45) DEFAULT NULL,   `PeriodDesc01Last` varchar(45) DEFAULT NULL,   `PeriodDesc02Last` varchar(45) DEFAULT NULL,   `PeriodDesc03Last` varchar(45) DEFAULT NULL,   `PeriodDesc04Last` varchar(45) DEFAULT NULL,   `PeriodDesc05Last` varchar(45) DEFAULT NULL,   `PeriodDesc06Last` varchar(45) DEFAULT NULL,   `PeriodDesc07Last` varchar(45) DEFAULT NULL,   `PeriodDesc08Last` varchar(45) DEFAULT NULL,   `PeriodDesc09Last` varchar(45) DEFAULT NULL,   `PeriodDesc10Last` varchar(45) DEFAULT NULL,   `PeriodDesc11Last` varchar(45) DEFAULT NULL,   `PeriodDesc12Last` varchar(45) DEFAULT NULL,   `PeriodDesc13Last` varchar(45) DEFAULT NULL,   `CurrentPeriod` int DEFAULT NULL,   `Per13Processing` varchar(45) DEFAULT NULL,   `TransferAcc` varchar(8) DEFAULT NULL,   `GCS` enum('Y','N') NOT NULL DEFAULT 'N',   `UserLast` enum('Y','N') NOT NULL DEFAULT 'N',   `date_start` date DEFAULT NULL,   `date_end` date DEFAULT NULL,   `cashbookTax` varchar(3) DEFAULT '001',   `sales_acc` varchar(45) DEFAULT '200',   `cashbookAcc` varchar(45) DEFAULT '8400000',   `defualt_store_code` varchar(3) DEFAULT '001',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblledgertrn` (   `ID` int NOT NULL AUTO_INCREMENT,   `GDC` char(3) DEFAULT NULL,   `Acc` char(20) DEFAULT NULL,   `DiscFlag` char(10) DEFAULT 'N',   `CurrCode` char(10) DEFAULT '0',   `Spare` char(10) DEFAULT 'N',   `Per` varchar(3) DEFAULT '01',   `Date` date DEFAULT NULL,   `Type` char(10) DEFAULT 'I',   `Reference` char(100) DEFAULT '',   `JobCode` char(10) DEFAULT '',   `Amount` decimal(19,2) DEFAULT '0.00',   `Tax` decimal(19,2) DEFAULT '0.00',   `BankTaxAmt` decimal(19,2) DEFAULT '0.00',   `ReconFlag` int DEFAULT '0',   `Description` varchar(400) DEFAULT NULL,   `TaxType` char(2) DEFAULT NULL,   `PayBased` enum('Y','N') NOT NULL DEFAULT 'N',   `UserID` int DEFAULT NULL,   `LinkAcc` char(20) DEFAULT NULL,   `LinkID` char(2) DEFAULT '0',   `CreatedInInvoice` enum('Y','N') NOT NULL DEFAULT 'N',   `TaxReportDate` date DEFAULT NULL,   `TaxReportPeriod` char(5) DEFAULT '01',   `BatchID` char(5) DEFAULT '0',   `TrnID` char(20) DEFAULT '0',   `Exported` enum('Y','N') NOT NULL DEFAULT 'N',   `Store` char(3) DEFAULT '001',   `ProductCode` varchar(15) DEFAULT '',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tbllots` (   `ID` int NOT NULL AUTO_INCREMENT,   `MainItem` varchar(45) DEFAULT NULL,   `MainStore` varchar(3) DEFAULT NULL,   `SubItem` varchar(45) DEFAULT NULL,   `SubStore` varchar(3) DEFAULT NULL,   `Units` decimal(10,2) DEFAULT '2.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblmain_category` (   `main_cat_id` int NOT NULL,   `shop_cat_id` int DEFAULT NULL,   `main_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`main_cat_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblmatch` (   `ID` int NOT NULL AUTO_INCREMENT,   `customer` varchar(45) DEFAULT NULL,   `supplier` varchar(45) DEFAULT NULL,   `doc_number` varchar(45) DEFAULT NULL,   `amount_paid` decimal(10,2) DEFAULT '0.00',   `check_sel` int DEFAULT '0',   `unpaid` decimal(10,2) DEFAULT '0.00',   `store` char(3) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblmatchedinvoices` (   `ID` int NOT NULL AUTO_INCREMENT,   `doc_number` varchar(45) DEFAULT NULL,   `amount_matched` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblmultistore` ( `id` int(11) NOT NULL AUTO_INCREMENT, `code` varchar(45) DEFAULT NULL, `description` varchar(500) DEFAULT '', `address_1` varchar(100) DEFAULT '', `address_2` varchar(100) DEFAULT '', `address_3` varchar(100) DEFAULT '', `address_4` varchar(100) DEFAULT '', `address_5` varchar(100) DEFAULT '', `address_6` varchar(100) DEFAULT '', `address_7` varchar(100) DEFAULT '', `address_8` varchar(100) DEFAULT '', `tel` varchar(45) DEFAULT '', `cell` varchar(45) DEFAULT '', `email` varchar(500) DEFAULT '', `tax_invoice` varchar(10) DEFAULT 'IN', `credit_note` varchar(10) DEFAULT 'CN', `quotation` varchar(10) DEFAULT 'QN', `sales_order` varchar(10) DEFAULT 'SO', `purchase_order` varchar(10) DEFAULT 'PO', `supplier_invoice` varchar(10) DEFAULT 'SI', `grn` varchar(10) DEFAULT 'GN', `returndebit` varchar(10) DEFAULT 'RD', `payout` varchar(10) DEFAULT 'PY', PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci",
            @"CREATE TABLE IF NOT EXISTS `tblmultistoretrn` (   `id` int NOT NULL AUTO_INCREMENT,   `item_code` varchar(45) DEFAULT NULL,   `store_code` varchar(45) DEFAULT NULL,   `group_num` varchar(45) DEFAULT NULL,   `last_purchase_date` date DEFAULT '2000-01-01',   `last_sale_date` date DEFAULT '2000-01-01',   `last_purchase_amnt` decimal(10,2) DEFAULT '0.00',   `opening_qty` decimal(10,2) DEFAULT '0.00',   `reorder_min` decimal(10,2) DEFAULT '0.00',   `reorder_max` decimal(10,2) DEFAULT '0.00',   `selling_incl_1` decimal(10,2) DEFAULT '0.00',   `selling_incl_2` decimal(10,2) DEFAULT '0.00',   `selling_incl_3` decimal(10,2) DEFAULT '0.00',   `selling_incl_4` decimal(10,2) DEFAULT '0.00',   `selling_incl_5` decimal(10,2) DEFAULT '0.00',   `selling_incl_6` decimal(10,2) DEFAULT '0.00',   `selling_incl_7` decimal(10,2) DEFAULT '0.00',   `selling_incl_8` decimal(10,2) DEFAULT '0.00',   `selling_incl_9` decimal(10,2) DEFAULT '0.00',   `selling_incl_10` decimal(10,2) DEFAULT '0.00',   `special_price_incl` decimal(10,2) DEFAULT '0.00',   `selling_excl_1` decimal(10,2) DEFAULT '0.00',   `selling_excl_2` decimal(10,2) DEFAULT '0.00',   `selling_excl_3` decimal(10,2) DEFAULT '0.00',   `selling_excl_4` decimal(10,2) DEFAULT '0.00',   `selling_excl_5` decimal(10,2) DEFAULT '0.00',   `selling_excl_6` decimal(10,2) DEFAULT '0.00',   `selling_excl_7` decimal(10,2) DEFAULT '0.00',   `selling_excl_8` decimal(10,2) DEFAULT '0.00',   `selling_excl_9` decimal(10,2) DEFAULT '0.00',   `selling_excl_10` decimal(10,2) DEFAULT '0.00',   `special_price_excl` decimal(10,2) DEFAULT '0.00',   `cost_this_01` decimal(10,2) DEFAULT '0.00',   `cost_this_02` decimal(10,2) DEFAULT '0.00',   `cost_this_03` decimal(10,2) DEFAULT '0.00',   `cost_this_04` decimal(10,2) DEFAULT '0.00',   `cost_this_05` decimal(10,2) DEFAULT '0.00',   `cost_this_06` decimal(10,2) DEFAULT '0.00',   `cost_this_07` decimal(10,2) DEFAULT '0.00',   `cost_this_08` decimal(10,2) DEFAULT '0.00',   `cost_this_09` decimal(10,2) DEFAULT '0.00',   `cost_this_10` decimal(10,2) DEFAULT '0.00',   `cost_this_11` decimal(10,2) DEFAULT '0.00',   `cost_this_12` decimal(10,2) DEFAULT '0.00',   `cost_this_13` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_01` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_02` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_03` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_04` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_05` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_06` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_07` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_08` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_09` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_10` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_11` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_12` decimal(10,2) DEFAULT '0.00',   `qty_buy_this_13` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_01` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_02` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_03` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_04` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_05` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_06` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_07` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_08` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_09` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_10` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_11` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_12` decimal(10,2) DEFAULT '0.00',   `qty_adjust_this_13` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_01` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_02` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_03` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_04` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_05` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_06` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_07` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_08` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_09` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_10` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_11` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_12` decimal(10,2) DEFAULT '0.00',   `qty_sell_this_13` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_01` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_02` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_03` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_04` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_05` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_06` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_07` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_08` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_09` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_10` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_11` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_12` decimal(10,2) DEFAULT '0.00',   `amnt_sell_this_13` decimal(10,2) DEFAULT '0.00',   `cost_last` decimal(10,2) DEFAULT '0.00',   `qty_buy_last` decimal(10,2) DEFAULT '0.00',   `qty_adjust_last` decimal(10,2) DEFAULT '0.00',   `qty_sell_last` decimal(10,2) DEFAULT '0.00', `amt_sell_last` decimal(20,2) DEFAULT '0.00',   `status` int DEFAULT '0',   `t1` int DEFAULT '0',   `t2` int DEFAULT '0',   `t3` int DEFAULT '0',   `t4` int DEFAULT '0',   `t5` int DEFAULT '0',   `t6` int DEFAULT '0',   `t7` int DEFAULT '0',   `t8` int DEFAULT '0',   `t9` int DEFAULT '0',   `t10` int DEFAULT '0',   PRIMARY KEY (`id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"ALTER TABLE `tblmultistoretrn` CHANGE COLUMN `last_purchase_amnt` `last_purchase_amnt` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `opening_qty` `opening_qty` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `reorder_min` `reorder_min` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `reorder_max` `reorder_max` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_1` `selling_incl_1` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_2` `selling_incl_2` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_3` `selling_incl_3` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_4` `selling_incl_4` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_5` `selling_incl_5` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_6` `selling_incl_6` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_7` `selling_incl_7` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_8` `selling_incl_8` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_9` `selling_incl_9` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_incl_10` `selling_incl_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `special_price_incl` `special_price_incl` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_1` `selling_excl_1` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_2` `selling_excl_2` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_3` `selling_excl_3` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_4` `selling_excl_4` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_5` `selling_excl_5` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_6` `selling_excl_6` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_7` `selling_excl_7` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_8` `selling_excl_8` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_9` `selling_excl_9` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `selling_excl_10` `selling_excl_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `special_price_excl` `special_price_excl` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_01` `cost_this_01` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_02` `cost_this_02` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_03` `cost_this_03` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_04` `cost_this_04` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_05` `cost_this_05` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_06` `cost_this_06` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_07` `cost_this_07` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_08` `cost_this_08` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_09` `cost_this_09` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_10` `cost_this_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_11` `cost_this_11` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_12` `cost_this_12` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_this_13` `cost_this_13` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_01` `qty_buy_this_01` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_02` `qty_buy_this_02` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_03` `qty_buy_this_03` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_04` `qty_buy_this_04` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_05` `qty_buy_this_05` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_06` `qty_buy_this_06` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_07` `qty_buy_this_07` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_08` `qty_buy_this_08` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_09` `qty_buy_this_09` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_10` `qty_buy_this_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_11` `qty_buy_this_11` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_12` `qty_buy_this_12` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_this_13` `qty_buy_this_13` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_01` `qty_adjust_this_01` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_02` `qty_adjust_this_02` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_03` `qty_adjust_this_03` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_04` `qty_adjust_this_04` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_05` `qty_adjust_this_05` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_06` `qty_adjust_this_06` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_07` `qty_adjust_this_07` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_08` `qty_adjust_this_08` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_09` `qty_adjust_this_09` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_10` `qty_adjust_this_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_11` `qty_adjust_this_11` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_12` `qty_adjust_this_12` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_this_13` `qty_adjust_this_13` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_01` `qty_sell_this_01` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_02` `qty_sell_this_02` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_03` `qty_sell_this_03` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_04` `qty_sell_this_04` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_05` `qty_sell_this_05` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_06` `qty_sell_this_06` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_07` `qty_sell_this_07` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_08` `qty_sell_this_08` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_09` `qty_sell_this_09` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_10` `qty_sell_this_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_11` `qty_sell_this_11` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_12` `qty_sell_this_12` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_this_13` `qty_sell_this_13` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_01` `amnt_sell_this_01` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_02` `amnt_sell_this_02` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_03` `amnt_sell_this_03` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_04` `amnt_sell_this_04` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_05` `amnt_sell_this_05` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_06` `amnt_sell_this_06` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_07` `amnt_sell_this_07` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_08` `amnt_sell_this_08` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_09` `amnt_sell_this_09` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_10` `amnt_sell_this_10` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_11` `amnt_sell_this_11` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_12` `amnt_sell_this_12` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amnt_sell_this_13` `amnt_sell_this_13` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `cost_last` `cost_last` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_buy_last` `qty_buy_last` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_adjust_last` `qty_adjust_last` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `qty_sell_last` `qty_sell_last` DECIMAL(60,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN `amt_sell_last` `amt_sell_last` DECIMAL(60,4) NULL DEFAULT '0.0000' ;",
            @"CREATE TABLE IF NOT EXISTS `tblnumbers` (   `salenum` int DEFAULT '1',   `salelnNr` int DEFAULT '1',   `saveNum` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '1',   `CashupNum` int DEFAULT '1',   `PayoutNum` int DEFAULT '1',   `purchaseNum` int DEFAULT '1',   `ID` int NOT NULL AUTO_INCREMENT,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tblparameters` (   `ID` int NOT NULL AUTO_INCREMENT,   `CashVariance` decimal(10,2) DEFAULT '0.00',   `Store` varchar(3) DEFAULT '001',   `InvoiceMsg1` varchar(30) DEFAULT '',   `InvoiceMsg2` varchar(500) DEFAULT '',   `InvoiceMsg3` varchar(2000) DEFAULT '',   `CompanyName` varchar(300) DEFAULT '',   `Address1` varchar(200) DEFAULT '',   `Address2` varchar(200) DEFAULT '',   `Address3` varchar(200) DEFAULT '',   `Address4` varchar(200) DEFAULT '',   `Address5` varchar(200) DEFAULT '',   `Info1` varchar(300) DEFAULT '',   `Info2` varchar(300) DEFAULT '',   `Info3` varchar(300) DEFAULT '',   `Info4` varchar(300) DEFAULT '',   `Info5` varchar(300) DEFAULT '',   `QuoteValidFor` int NOT NULL DEFAULT '7',   `CashCustomer` varchar(15) NOT NULL DEFAULT 'CASH',   `CashAcc` varchar(8) NOT NULL DEFAULT '9800000',   `VoucherAcc` varchar(8) NOT NULL DEFAULT '9800000',   `CreditCardAcc` varchar(8) NOT NULL DEFAULT '9800000',   `DebitCardAcc` varchar(8) NOT NULL DEFAULT '9800000',   `ChequeAcc` varchar(8) NOT NULL DEFAULT '9800000',   `CashupVarianceAcc` varchar(8) NOT NULL DEFAULT '9601000',   `StockVarianceAcc` varchar(8) NOT NULL DEFAULT '2150000',   `OrderCustomer` varchar(8) NOT NULL DEFAULT 'CASH',   `CashDropAcc` varchar(8) NOT NULL DEFAULT '9800000',   `SupplierControlAcc` varchar(8) NOT NULL DEFAULT '9000000',   `AccrualAcc` varchar(8) NOT NULL DEFAULT '9100000',   `SalesAcc` varchar(8) NOT NULL DEFAULT '1000000',   `AdjustementAcc` varchar(8) NOT NULL DEFAULT '2100000',   `COSAcc` varchar(8) NOT NULL DEFAULT '2000000',   `InventoryAcc` varchar(8) NOT NULL DEFAULT '7700000',   `SupplierCBAcc` varchar(8) NOT NULL DEFAULT '2700000',   `CustomerControlAcc` varchar(8) NOT NULL DEFAULT '8000000',   `CustomerCBAcc` varchar(8) NOT NULL DEFAULT '3550000',   `CustomerInterestAcc` varchar(8) NOT NULL DEFAULT '2750000',   `TaxControlAcc` varchar(8) NOT NULL DEFAULT '9500000',   `TaxProvisionAcc` varchar(8) NOT NULL DEFAULT '9510000',   `AccuralAcc` varchar(8) DEFAULT '9100000',   `DefSupervisorLogin` varchar(20) NOT NULL DEFAULT 'Admin',   `code1` varchar(7) NOT NULL DEFAULT 'INV',   `code2` varchar(7) NOT NULL DEFAULT 'CRN',   `code3` varchar(7) NOT NULL DEFAULT 'QIN',   `code4` varchar(7) NOT NULL DEFAULT 'SON',   `code5` varchar(7) NOT NULL DEFAULT 'PIO',   `code6` varchar(7) NOT NULL DEFAULT 'REC',   `code7` varchar(7) NOT NULL DEFAULT 'PON',   `code8` varchar(7) NOT NULL DEFAULT 'GRC',   `code9` varchar(7) NOT NULL DEFAULT 'SIN',   `code10` varchar(7) NOT NULL DEFAULT 'RDN',   `code11` varchar(7) NOT NULL DEFAULT 'CNS',   `OrderCust` varchar(6) NOT NULL DEFAULT 'CASH',   `AllowLaybye` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowProfoma` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowCancel` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowPayoutIn` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowAccountPayment` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowSuspend` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowResume` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowReturn` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowQuoteList` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowDel` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowCashup` enum('Y','N') NOT NULL DEFAULT 'Y',   `AllowPLU` enum('Y','N') NOT NULL DEFAULT 'N',   `CreditCard` enum('Y','N') NOT NULL DEFAULT 'Y',   `DebitCard` enum('Y','N') NOT NULL DEFAULT 'Y',   `Cheque` enum('Y','N') NOT NULL DEFAULT 'Y',   `Voucher` enum('Y','N') NOT NULL DEFAULT 'Y',   `CurrencySymbol` varchar(45) DEFAULT 'R',   `DiscountTax` varchar(45) DEFAULT '15',   `StatementComment` varchar(1000) DEFAULT 'Statement Comment',   `StatementMsg` varchar(1000) DEFAULT 'This message prints when the customer balance is within their terms',   `DiscountAcc` varchar(8) DEFAULT '9750000',   `POSEmail` enum('Y','N') DEFAULT 'N',   `AutoGenCusCodes` int DEFAULT '0',   `AutoGenInvCodes` int DEFAULT '0',   `AutoGenSupCodes` int DEFAULT '0',   `culture_info` varchar(20) DEFAULT 'en-ZA',   `com_logo` longblob,   `zapper_acc` varchar(45) DEFAULT '9800000',   `snapscan_acc` varchar(45) DEFAULT '9800000',   `fnb_qr_acc` varchar(45) DEFAULT '9800000',   `ubereats_acc` varchar(45) DEFAULT '9800000',   `delivery_acc` varchar(45) DEFAULT '9800000',   `save_inoives` int DEFAULT '0',   `negative_stock` int DEFAULT '0',   `emailsender` varchar(500) DEFAULT 'someone@someone.com',   `emailsubject` varchar(500) DEFAULT 'subject',   `emailbody` varchar(1000) DEFAULT 'Email',   `cus_invoice_incl` int DEFAULT '0',   `sup_invoice_excl` int DEFAULT '0',   `SupPrefix` varchar(7) DEFAULT 'SUP',   `InvPrefix` varchar(7) DEFAULT 'INV',   `CusPrefix` varchar(7) DEFAULT 'CUS',   `PayoutPrefix` varchar(7) DEFAULT 'PAY',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci",
            @"CREATE TABLE IF NOT EXISTS `tblpayoutreasons` (   `idx` int NOT NULL AUTO_INCREMENT,   `Reason` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tblpayouts` (   `idx` int NOT NULL AUTO_INCREMENT,   `Amount` decimal(19,2) DEFAULT NULL,   `Reason` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Cashier` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Manager` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Datetime` datetime DEFAULT NULL,   `CashedUp` tinyint DEFAULT '0',   `Type` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `AccountNum` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tblpendingpricechange` (   `ID` int NOT NULL AUTO_INCREMENT,   `category` varchar(45) DEFAULT NULL,   `item_code` varchar(45) DEFAULT NULL,   `gp` decimal(10,2) DEFAULT '0.00',   `cost_price` decimal(10,2) DEFAULT '0.00',   `exclprice` decimal(10,2) DEFAULT '0.00',   `inclprice` decimal(10,2) DEFAULT '0.00',   `newexclprice` decimal(10,2) DEFAULT '0.00',   `newinclprice` decimal(10,2) DEFAULT '0.00',   `tax` decimal(10,2) DEFAULT '0.00',   `select_check` int DEFAULT '0',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblperiods` (   `period` varchar(50) NOT NULL,   `period_start` datetime DEFAULT NULL,   `period_end` datetime DEFAULT NULL,   `finalised` tinyint DEFAULT NULL,   `recon` tinyint DEFAULT NULL,   PRIMARY KEY (`period`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblpricechangehistory` (   `ID` int NOT NULL AUTO_INCREMENT,   `date` date DEFAULT NULL,   `time` time DEFAULT NULL,   `user_id` varchar(45) DEFAULT NULL,   `item_code` varchar(45) DEFAULT NULL,   `description` varchar(500) DEFAULT NULL,   `old_incl` decimal(10,2) DEFAULT '0.00',   `old_excl` decimal(10,2) DEFAULT '0.00',   `new_incl` decimal(10,2) DEFAULT '0.00',   `new_excl` decimal(10,2) DEFAULT '0.00',   `store` varchar(45) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblpricelist` (   `id` int NOT NULL AUTO_INCREMENT,   `code` varchar(45) DEFAULT NULL,   `description` varchar(500) DEFAULT NULL,   PRIMARY KEY (`id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblprices` (   `stockcode` varchar(50) NOT NULL,   `excl_avg_cost` decimal(19,2) DEFAULT NULL,   `incl_avg_cost` decimal(19,2) DEFAULT NULL,   `excl_last_cost` decimal(19,2) DEFAULT NULL,   `incl_last_cost` decimal(19,2) DEFAULT NULL,   `excl_selling` decimal(19,2) DEFAULT NULL,   `gp` decimal(19,2) DEFAULT NULL,   `markup` decimal(19,2) DEFAULT NULL,   `incl_selling` decimal(19,2) DEFAULT NULL,   `excl_selling2` decimal(19,2) DEFAULT NULL,   `gp2` decimal(19,2) DEFAULT NULL,   `markup2` decimal(19,2) DEFAULT NULL,   `incl_selling2` decimal(19,2) DEFAULT NULL,   `excl_selling3` decimal(19,2) DEFAULT NULL,   `gp3` decimal(19,2) DEFAULT NULL,   `markup3` decimal(19,2) DEFAULT NULL,   `incl_selling3` decimal(19,2) DEFAULT NULL,   `excl_selling4` decimal(19,2) DEFAULT NULL,   `gp4` decimal(19,2) DEFAULT NULL,   `markup4` decimal(19,2) DEFAULT NULL,   `incl_selling4` decimal(19,2) DEFAULT NULL,   `excl_selling5` decimal(19,2) DEFAULT NULL,   `gp5` decimal(19,2) DEFAULT NULL,   `markup5` decimal(19,2) DEFAULT NULL,   `incl_selling5` decimal(19,2) DEFAULT NULL,   `excl_selling6` decimal(19,2) DEFAULT NULL,   `gp6` decimal(19,2) DEFAULT NULL,   `markup6` decimal(19,2) DEFAULT NULL,   `incl_selling6` decimal(19,2) DEFAULT NULL,   `excl_selling7` decimal(19,2) DEFAULT NULL,   `gp7` decimal(19,2) DEFAULT NULL,   `markup7` decimal(19,2) DEFAULT NULL,   `incl_selling7` decimal(19,2) DEFAULT NULL,   `excl_selling8` decimal(19,2) DEFAULT NULL,   `gp8` decimal(19,2) DEFAULT NULL,   `markup8` decimal(19,2) DEFAULT NULL,   `incl_selling8` decimal(19,2) DEFAULT NULL,   `target_cost` decimal(19,2) DEFAULT NULL,   `target_gp` decimal(19,2) DEFAULT NULL,   `target_gp2` decimal(19,2) DEFAULT NULL,   `target_gp3` decimal(19,2) DEFAULT NULL,   `target_gp4` decimal(19,2) DEFAULT NULL,   `target_gp5` decimal(19,2) DEFAULT NULL,   `target_gp6` decimal(19,2) DEFAULT NULL,   `target_gp7` decimal(19,2) DEFAULT NULL,   `target_gp8` decimal(19,2) DEFAULT NULL,   `vat` decimal(19,2) DEFAULT NULL,   PRIMARY KEY (`stockcode`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblprinters` (   `ID` int NOT NULL AUTO_INCREMENT,   `user` varchar(500) DEFAULT '',   `printer_name` varchar(500) DEFAULT '',   `option_type` varchar(45) DEFAULT '',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblrecipeitems` (   `recipecode` varchar(50) DEFAULT NULL,   `stockcode` varchar(50) DEFAULT NULL,   `qty` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblrecipes` (   `recipecode` varchar(50) NOT NULL,   `description` varchar(200) DEFAULT NULL,   PRIMARY KEY (`recipecode`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblrecurring` (   `idx` int NOT NULL AUTO_INCREMENT,   `acc_num` varchar(50) DEFAULT NULL,   `contra_acc_num` varchar(50) DEFAULT NULL,   `reference` varchar(50) DEFAULT NULL,   `description` longtext,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL,   `date` varchar(2) DEFAULT NULL,   `last_run` date DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblrefundreason` (   `idx` int NOT NULL AUTO_INCREMENT,   `Reason` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tblrefunds` (   `idx` int NOT NULL AUTO_INCREMENT,   `Till` int DEFAULT NULL,   `Date` datetime DEFAULT NULL,   `SaleNum` int DEFAULT NULL,   `SaleLnNum` int DEFAULT NULL,   `Reason` varchar(345) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Stockcode` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Description` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `Qty` decimal(19,2) DEFAULT NULL,   `LineTotal` decimal(19,2) DEFAULT NULL,   `Username` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `OverRideName` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `cashed_up` tinyint DEFAULT '0',   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tblreorder` (   `ID` int NOT NULL AUTO_INCREMENT,   `item_code` varchar(45) DEFAULT NULL,   `supplier_code` varchar(45) DEFAULT NULL,   `cost_price` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblreportsalesheader` (   `ID` int NOT NULL AUTO_INCREMENT,   `doc_number` varchar(20) DEFAULT NULL,   `till_num` varchar(3) DEFAULT NULL,   `user_id` int DEFAULT NULL,   `shift_num` int DEFAULT '0',   `doc_type` int DEFAULT NULL,   `doc_desc` varchar(20) DEFAULT NULL,   `sale_date` date DEFAULT NULL,   `sale_time` time DEFAULT NULL,   `total_incl` decimal(10,2) DEFAULT '0.00',   `discount` decimal(10,2) DEFAULT '0.00',   `total_tax` decimal(10,2) DEFAULT '0.00',   `change_amnt` decimal(10,2) DEFAULT '0.00',   `customer` varchar(10) DEFAULT NULL,   `sales_code` varchar(10) DEFAULT '',   `total_tender` decimal(10,2) NOT NULL DEFAULT '0.00',   `cash` decimal(10,2) DEFAULT '0.00',   `credit_card` decimal(10,2) DEFAULT '0.00',   `debit_card` decimal(10,2) DEFAULT '0.00',   `cheque` decimal(10,2) DEFAULT '0.00',   `voucher` decimal(10,2) DEFAULT '0.00',   `account` decimal(10,2) DEFAULT '0.00',   `snap_scan` decimal(10,2) DEFAULT '0.00',   `zapper` decimal(10,2) DEFAULT '0.00',   `extra` decimal(10,2) DEFAULT '0.00',   `offline_card` decimal(10,2) DEFAULT '0.00',   `fnb_qr` decimal(10,2) DEFAULT '0.00',   `round_variance` decimal(10,2) DEFAULT '0.00',   `CC_detail` varchar(500) DEFAULT '',   `DC_detail` varchar(500) DEFAULT '',   `CQ_detail` varchar(500) DEFAULT '',   `import_status` int DEFAULT '0',   `cashed_up` int DEFAULT '0',   `store` varchar(3) DEFAULT '001',   `delivery_1` varchar(100) DEFAULT '',   `delivery_2` varchar(100) DEFAULT '',   `delivery_3` varchar(100) DEFAULT '',   `delivery_4` varchar(100) DEFAULT '',   `delivery_5` varchar(100) DEFAULT '',   `contact_name` varchar(100) DEFAULT '',   `customer_VAT_reg` varchar(100) DEFAULT '',   `delivery_status` int DEFAULT '0',   `delivery_date` timestamp NULL DEFAULT NULL,   `total_cost` decimal(10,2) DEFAULT '0.00',   `supplier_num` varchar(15) DEFAULT '',   `reference_1` varchar(15) DEFAULT '',   `reference_2` varchar(15) DEFAULT '',   `printed` int DEFAULT '0',   `deliveryTel` varchar(20) DEFAULT '',   `disc_per` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`),   UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblreportsaleslines` (   `ID` int NOT NULL AUTO_INCREMENT,   `doc_number` varchar(20) DEFAULT NULL,   `item_code` varchar(15) DEFAULT NULL,   `description` varchar(5000) DEFAULT NULL,   `serialNumber` varchar(100) DEFAULT NULL,   `unit` varchar(25) DEFAULT NULL,   `quantity` decimal(10,3) DEFAULT '0.000',   `excl_price` decimal(10,3) DEFAULT '0.000',   `incl_price` decimal(10,3) DEFAULT '0.000',   `tax` decimal(10,3) DEFAULT '0.000',   `tax_per` decimal(10,3) DEFAULT '0.000',   `incl_line_total` decimal(10,3) DEFAULT '0.000',   `store` varchar(3) DEFAULT '001',   `deposit` decimal(10,2) DEFAULT '0.00',   `total_incl_disc` decimal(10,2) DEFAULT '0.00',   `sale_date` date DEFAULT NULL,   `deliver` enum('Y','N') NOT NULL DEFAULT 'N',   `cost_price` decimal(10,2) DEFAULT '0.00',   `tax_type` int DEFAULT NULL,   `rep_code` char(5) DEFAULT NULL,   `doc_type` varchar(20) DEFAULT NULL, `sale_time` time DEFAULT NULL, `customer` varchar(100) DEFAULT NULL, `category` varchar(200) DEFAULT NULL,   `lot_item` enum('Y','N') DEFAULT 'N',   `period` varchar(10) DEFAULT NULL,   `type` varchar(1) DEFAULT 'I',   `net_mass` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsafedrop` (   `idx` int NOT NULL AUTO_INCREMENT,   `10c` decimal(19,2) DEFAULT NULL,   `20c` decimal(19,2) DEFAULT NULL,   `50c` decimal(19,2) DEFAULT NULL,   `R1` decimal(19,2) DEFAULT NULL,   `R2` decimal(19,2) DEFAULT NULL,   `R5` decimal(19,2) DEFAULT NULL,   `R10` decimal(19,2) DEFAULT NULL,   `R20` decimal(19,2) DEFAULT NULL,   `R50` decimal(19,2) DEFAULT NULL,   `R100` decimal(19,2) DEFAULT NULL,   `R200` decimal(19,2) DEFAULT NULL,   `total` decimal(19,2) DEFAULT NULL,   `cashupUp` tinyint DEFAULT '0',   `DropDate` datetime DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsalesheader` (   `ID` int NOT NULL AUTO_INCREMENT,   `doc_number` varchar(20) DEFAULT NULL,   `till_num` varchar(3) DEFAULT NULL,   `user_id` int DEFAULT NULL,   `shift_num` int DEFAULT '0',   `doc_type` int DEFAULT NULL,   `doc_desc` varchar(20) DEFAULT NULL,   `sale_date` date DEFAULT NULL,   `sale_time` time DEFAULT NULL,   `total_incl` decimal(10,2) DEFAULT '0.00',   `discount` decimal(10,2) DEFAULT '0.00',   `total_tax` decimal(10,2) DEFAULT '0.00',   `change_amnt` decimal(10,2) DEFAULT '0.00',   `customer` varchar(10) DEFAULT NULL,   `sales_code` varchar(10) DEFAULT '',   `total_tender` decimal(10,2) NOT NULL DEFAULT '0.00',   `cash` decimal(10,2) DEFAULT '0.00',   `credit_card` decimal(10,2) DEFAULT '0.00',   `debit_card` decimal(10,2) DEFAULT '0.00',   `cheque` decimal(10,2) DEFAULT '0.00',   `voucher` decimal(10,2) DEFAULT '0.00',   `account` decimal(10,2) DEFAULT '0.00',   `snap_scan` decimal(10,2) DEFAULT '0.00',   `zapper` decimal(10,2) DEFAULT '0.00',   `extra` decimal(10,2) DEFAULT '0.00',   `offline_card` decimal(10,2) DEFAULT '0.00',   `fnb_qr` decimal(10,2) DEFAULT '0.00',   `round_variance` decimal(10,2) DEFAULT '0.00',   `CC_detail` varchar(500) DEFAULT '',   `DC_detail` varchar(500) DEFAULT '',   `CQ_detail` varchar(500) DEFAULT '',   `import_status` int DEFAULT '0',   `cashed_up` int DEFAULT '0',   `store` varchar(3) DEFAULT '001',   `delivery_1` varchar(100) DEFAULT '',   `delivery_2` varchar(100) DEFAULT '',   `delivery_3` varchar(100) DEFAULT '',   `delivery_4` varchar(100) DEFAULT '',   `delivery_5` varchar(100) DEFAULT '',   `contact_name` varchar(100) DEFAULT '',   `customer_VAT_reg` varchar(100) DEFAULT '',   `delivery_status` int DEFAULT '0',   `delivery_date` datetime DEFAULT NULL,   `total_cost` decimal(10,2) DEFAULT '0.00',   `supplier_num` varchar(15) DEFAULT '',   `reference_1` varchar(15) DEFAULT '',   `reference_2` varchar(15) DEFAULT '',   `printed` int DEFAULT '0',   `deliveryTel` varchar(20) DEFAULT '',   `disc_per` decimal(10,2) DEFAULT '0.00',   `excl_invoice` int DEFAULT '0',   `tax_code` varchar(45) DEFAULT '001',   `discount_per` decimal(10,2) DEFAULT '0.00',   `eft` decimal(19,2) DEFAULT '0.00',   `Over_Tendered` decimal(19,2) DEFAULT '0.00',   `Paid` int DEFAULT '0',   `DI` int DEFAULT '0',   `crm` int DEFAULT '0',   PRIMARY KEY (`ID`),   UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsaleslines` (   `ID` int NOT NULL AUTO_INCREMENT,   `doc_number` varchar(20) DEFAULT NULL,   `item_code` varchar(15) DEFAULT NULL,   `description` varchar(5000) DEFAULT NULL,   `serialNumber` varchar(100) DEFAULT NULL,   `unit` varchar(25) DEFAULT NULL,   `quantity` decimal(10,3) DEFAULT '0.000',   `excl_price` decimal(10,3) DEFAULT '0.000',   `incl_price` decimal(10,3) DEFAULT '0.000',   `tax` decimal(10,3) DEFAULT '0.000',   `tax_per` decimal(10,3) DEFAULT '0.000',   `incl_line_total` decimal(10,3) DEFAULT '0.000',   `store` varchar(3) DEFAULT '001',   `deposit` decimal(10,2) DEFAULT '0.00',   `total_incl_disc` decimal(10,2) DEFAULT '0.00',   `sale_date` date DEFAULT NULL,   `deliver` enum('Y','N') NOT NULL DEFAULT 'N',   `cost_price` decimal(10,2) DEFAULT '0.00',   `tax_type` int DEFAULT NULL,   `rep_code` char(5) DEFAULT NULL,   `doc_type` varchar(20) DEFAULT NULL,   `sale_time` time DEFAULT NULL,   `customer` varchar(100) DEFAULT NULL,   `category` varchar(200) DEFAULT NULL,   `lot_item` enum('Y','N') DEFAULT 'N',   `period` varchar(10) DEFAULT NULL,   `type` varchar(1) DEFAULT 'I',   `net_mass` decimal(10,2) DEFAULT '0.00',   `status` int DEFAULT '-1',   `link` int DEFAULT '1',   `link_qty` decimal(10,2) DEFAULT '0.00',   `DI` int DEFAULT '0',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsalesman` (   `ID` int NOT NULL AUTO_INCREMENT,   `Code` varchar(45) DEFAULT NULL,   `Description` varchar(100) DEFAULT NULL,   `BalanceThis01` decimal(10,2) DEFAULT '0.00',   `BalanceThis02` decimal(10,2) DEFAULT '0.00',   `BalanceThis03` decimal(10,2) DEFAULT '0.00',   `BalanceThis04` decimal(10,2) DEFAULT '0.00',   `BalanceThis05` decimal(10,2) DEFAULT '0.00',   `BalanceThis06` decimal(10,2) DEFAULT '0.00',   `BalanceThis07` decimal(10,2) DEFAULT '0.00',   `BalanceThis08` decimal(10,2) DEFAULT '0.00',   `BalanceThis09` decimal(10,2) DEFAULT '0.00',   `BalanceThis10` decimal(10,2) DEFAULT '0.00',   `BalanceThis11` decimal(10,2) DEFAULT '0.00',   `BalanceThis12` decimal(10,2) DEFAULT '0.00',   `BalanceThis13` decimal(10,2) DEFAULT '0.00',   `TargetThis01` decimal(10,2) DEFAULT '0.00',   `TargetThis02` decimal(10,2) DEFAULT '0.00',   `TargetThis03` decimal(10,2) DEFAULT '0.00',   `TargetThis04` decimal(10,2) DEFAULT '0.00',   `TargetThis05` decimal(10,2) DEFAULT '0.00',   `TargetThis06` decimal(10,2) DEFAULT '0.00',   `TargetThis07` decimal(10,2) DEFAULT '0.00',   `TargetThis08` decimal(10,2) DEFAULT '0.00',   `TargetThis09` decimal(10,2) DEFAULT '0.00',   `TargetThis10` decimal(10,2) DEFAULT '0.00',   `TargetThis11` decimal(10,2) DEFAULT '0.00',   `TargetThis12` decimal(10,2) DEFAULT '0.00',   `TargetThis13` decimal(10,2) DEFAULT '0.00',   `BalanceLast01` decimal(10,2) DEFAULT '0.00',   `BalanceLast02` decimal(10,2) DEFAULT '0.00',   `BalanceLast03` decimal(10,2) DEFAULT '0.00',   `BalanceLast04` decimal(10,2) DEFAULT '0.00',   `BalanceLast05` decimal(10,2) DEFAULT '0.00',   `BalanceLast06` decimal(10,2) DEFAULT '0.00',   `BalanceLast07` decimal(10,2) DEFAULT '0.00',   `BalanceLast08` decimal(10,2) DEFAULT '0.00',   `BalanceLast09` decimal(10,2) DEFAULT '0.00',   `BalanceLast10` decimal(10,2) DEFAULT '0.00',   `BalanceLast11` decimal(10,2) DEFAULT '0.00',   `BalanceLast12` decimal(10,2) DEFAULT '0.00',   `BalanceLast13` decimal(10,2) DEFAULT '0.00',   `Blocked` int DEFAULT '0',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsaved_sale_items` (   `saleref` varchar(15) DEFAULT NULL,   `salelnnum` int DEFAULT NULL,   `stockcode` varchar(50) DEFAULT NULL,   `description` varchar(200) DEFAULT NULL,   `qty` decimal(19,2) DEFAULT NULL,   `discount` decimal(19,2) DEFAULT NULL,   `discount_value` decimal(19,2) DEFAULT NULL,   `excl_selling` decimal(19,2) DEFAULT NULL,   `vat` decimal(19,2) DEFAULT NULL,   `incl_selling` decimal(19,2) DEFAULT NULL,   `excl_line_total` decimal(19,2) DEFAULT NULL,   `vat_line_total` decimal(19,2) DEFAULT NULL,   `incl_line_total` decimal(19,2) DEFAULT NULL,   `excl_cost` decimal(19,2) DEFAULT NULL,   `incl_cost` decimal(19,2) DEFAULT NULL,   `username` varchar(100) DEFAULT NULL,   `timestamp` datetime DEFAULT NULL,   `type` varchar(145) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsaved_sales` (   `saleref` varchar(15) NOT NULL,   `username` varchar(100) DEFAULT NULL,   `date` date DEFAULT NULL,   `excl_total` decimal(19,2) DEFAULT NULL,   `vat_total` decimal(19,2) DEFAULT NULL,   `incl_total` decimal(19,2) DEFAULT NULL,   `cust_acc_num` varchar(10) DEFAULT NULL,   `timestamp` datetime DEFAULT NULL,   `cust_name` varchar(145) DEFAULT NULL,   `cellphone` varchar(45) DEFAULT NULL,   PRIMARY KEY (`saleref`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsecauth` (   `sec_id` int NOT NULL,   `inventory` tinyint DEFAULT NULL,   `inv_add_new` tinyint DEFAULT NULL,   `inv_change_cat` tinyint DEFAULT NULL,   `inv_change_cost` tinyint DEFAULT NULL,   `inv_change_selling` tinyint DEFAULT NULL,   `inv_change_prop` tinyint DEFAULT NULL,   `inv_change_refer` tinyint DEFAULT NULL,   `inv_change_recipe` tinyint DEFAULT NULL,   `grv` tinyint DEFAULT NULL,   `grv_new` tinyint DEFAULT NULL,   `grv_use` tinyint DEFAULT NULL,   `grv_delete` tinyint DEFAULT NULL,   `grv_process` tinyint DEFAULT NULL,   `purchase_orders` tinyint DEFAULT NULL,   `po_new` tinyint DEFAULT NULL,   `po_use` tinyint DEFAULT NULL,   `po_delete` tinyint DEFAULT NULL,   `po_approve` tinyint DEFAULT NULL,   `sales_orders` tinyint DEFAULT NULL,   `so_new` tinyint DEFAULT NULL,   `so_use` tinyint DEFAULT NULL,   `so_delete` tinyint DEFAULT NULL,   `so_approve` tinyint DEFAULT NULL,   `cashbook` tinyint DEFAULT NULL,   `cb_remove` tinyint DEFAULT NULL,   `cb_import` tinyint DEFAULT NULL,   `journal` tinyint DEFAULT NULL,   `jl_remove` tinyint DEFAULT NULL,   `bank_recon` tinyint DEFAULT NULL,   `customers` tinyint DEFAULT NULL,   `cs_new` tinyint DEFAULT NULL,   `cs_change` tinyint DEFAULT NULL,   `cs_save` tinyint DEFAULT NULL,   `cs_delete` tinyint DEFAULT NULL,   `cs_view_transactions` tinyint DEFAULT NULL,   `suppliers` tinyint DEFAULT NULL,   `sp_new` tinyint DEFAULT NULL,   `sp_change` tinyint DEFAULT NULL,   `sp_save` tinyint DEFAULT NULL,   `sp_delete` tinyint DEFAULT NULL,   `sp_view_transactions` tinyint DEFAULT NULL,   `finalise_batch` tinyint DEFAULT NULL,   `finalise_period` tinyint DEFAULT NULL,   `reports` tinyint DEFAULT NULL,   `recurring_setup` tinyint DEFAULT NULL,   `settings` tinyint DEFAULT NULL,   PRIMARY KEY (`sec_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblseclevels` (   `sec_id` int NOT NULL,   `description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`sec_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblshop_category` (   `shop_cat_id` int NOT NULL,   `shop_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`shop_cat_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktake` (   `uid` int NOT NULL AUTO_INCREMENT,   `active` int DEFAULT NULL,   `date` datetime DEFAULT CURRENT_TIMESTAMP,   PRIMARY KEY (`uid`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktakecat` (   `ID` int NOT NULL AUTO_INCREMENT,   `Code` varchar(20) DEFAULT NULL,   `Store` varchar(3) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktakecategory` (   `ID` int NOT NULL AUTO_INCREMENT,   `Code` varchar(45) DEFAULT NULL,   `Description` varchar(500) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktakeerp` (   `ID` int NOT NULL AUTO_INCREMENT,   `item_code` varchar(500) DEFAULT NULL,   `barcode` varchar(45) DEFAULT NULL,   `actual_qty` varchar(45) DEFAULT NULL,   `date` date DEFAULT NULL,   `time` time DEFAULT NULL,   `store` varchar(45) DEFAULT NULL,   `category` varchar(45) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktakeitem` (   `uid` int NOT NULL AUTO_INCREMENT,   `stocktake_uid` int DEFAULT NULL,   `barcode` varchar(245) DEFAULT NULL,   `description` varchar(245) DEFAULT NULL,   `quantity` decimal(19,2) DEFAULT NULL,   PRIMARY KEY (`uid`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblstocktakeparameters` (   `ID` int NOT NULL AUTO_INCREMENT,   `type` int DEFAULT '0',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsub_category` (   `sub_cat_id` int NOT NULL,   `shop_cat_id` int DEFAULT NULL,   `main_cat_id` int DEFAULT NULL,   `sub_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`sub_cat_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsuppliercategories` (   `ID` int NOT NULL AUTO_INCREMENT,   `sup_cat_code` varchar(10) DEFAULT NULL,   `sup_cat_description` varchar(100) DEFAULT NULL,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblsuppliers` (`ID` int NOT NULL AUTO_INCREMENT,`Code` varchar(15) DEFAULT '',`Description` varchar(40) DEFAULT '',`Balance01` decimal(10,2) DEFAULT '0.00',`Balance02` decimal(10,2) DEFAULT '0.00',`Balance03` decimal(10,2) DEFAULT '0.00',`Balance04` decimal(10,2) DEFAULT '0.00',`Balance05` decimal(10,2) DEFAULT '0.00',`Balance06` decimal(10,2) DEFAULT '0.00',`Balance07` decimal(10,2) DEFAULT '0.00',`Balance08` decimal(10,2) DEFAULT '0.00',`Balance09` decimal(10,2) DEFAULT '0.00',`Balance10` decimal(10,2) DEFAULT '0.00',`Balance11` decimal(10,2) DEFAULT '0.00',`Balance12` decimal(10,2) DEFAULT '0.00',`Balance13` decimal(10,2) DEFAULT '0.00',`LastBalance01` decimal(10,2) DEFAULT '0.00',`LastBalance02` decimal(10,2) DEFAULT '0.00',`LastBalance03` decimal(10,2) DEFAULT '0.00',`LastBalance04` decimal(10,2) DEFAULT '0.00',`LastBalance05` decimal(10,2) DEFAULT '0.00',`LastBalance06` decimal(10,2) DEFAULT '0.00',`LastBalance07` decimal(10,2) DEFAULT '0.00',`LastBalance08` decimal(10,2) DEFAULT '0.00',`LastBalance09` decimal(10,2) DEFAULT '0.00',`LastBalance10` decimal(10,2) DEFAULT '0.00',`LastBalance11` decimal(10,2) DEFAULT '0.00',`LastBalance12` decimal(10,2) DEFAULT '0.00',`LastBalance13` decimal(10,2) DEFAULT '0.00',`PurchBal01` decimal(10,2) DEFAULT '0.00',`PurchBal02` decimal(10,2) DEFAULT '0.00',`PurchBal03` decimal(10,2) DEFAULT '0.00',`PurchBal04` decimal(10,2) DEFAULT '0.00',`PurchBal05` decimal(10,2) DEFAULT '0.00',`PurchBal06` decimal(10,2) DEFAULT '0.00',`PurchBal07` decimal(10,2) DEFAULT '0.00',`PurchBal08` decimal(10,2) DEFAULT '0.00',`PurchBal09` decimal(10,2) DEFAULT '0.00',`PurchBal10` decimal(10,2) DEFAULT '0.00',`PurchBal11` decimal(10,2) DEFAULT '0.00',`PurchBal12` decimal(10,2) DEFAULT '0.00',`PurchBal13` decimal(10,2) DEFAULT '0.00',`LastPurchBal01` decimal(10,2) DEFAULT '0.00',`LastPurchBal02` decimal(10,2) DEFAULT '0.00',`LastPurchBal03` decimal(10,2) DEFAULT '0.00',`LastPurchBal04` decimal(10,2) DEFAULT '0.00',`LastPurchBal05` decimal(10,2) DEFAULT '0.00',`LastPurchBal06` decimal(10,2) DEFAULT '0.00',`LastPurchBal07` decimal(10,2) DEFAULT '0.00',`LastPurchBal08` decimal(10,2) DEFAULT '0.00',`LastPurchBal09` decimal(10,2) DEFAULT '0.00',`LastPurchBal10` decimal(10,2) DEFAULT '0.00',`LastPurchBal11` decimal(10,2) DEFAULT '0.00',`LastPurchBal12` decimal(10,2) DEFAULT '0.00',`LastPurchBal13` decimal(10,2) DEFAULT '0.00',`TaxCode` varchar(3) DEFAULT '',`Category` varchar(3) DEFAULT '001',`Contact` varchar(20) DEFAULT '',`Email` varchar(50) DEFAULT '',`Telephone` varchar(20) DEFAULT '',`Cellphone` varchar(20) DEFAULT '',`Fax` varchar(20) DEFAULT '',`TaxNumber` varchar(20) DEFAULT '',`UserDefine1` varchar(40) DEFAULT '',`UserDefine2` varchar(40) DEFAULT '',`UserDefine3` varchar(40) DEFAULT '',`UserDefine4` varchar(40) DEFAULT '',`UserDefine5` varchar(40) DEFAULT '',`Address1` varchar(40) DEFAULT '',`Address2` varchar(40) DEFAULT '',`Address3` varchar(40) DEFAULT '',`Address4` varchar(40) DEFAULT '',`Address5` varchar(45) DEFAULT '',`Address6` varchar(45) DEFAULT '',`Address7` varchar(45) DEFAULT '',`Address8` varchar(45) DEFAULT '',`Address9` varchar(45) DEFAULT '',`Postal1` varchar(40) DEFAULT '',`Postal2` varchar(40) DEFAULT '',`Postal3` varchar(40) DEFAULT '',`Postal4` varchar(40) DEFAULT '',`Postal5` varchar(45) DEFAULT '',`Postal6` varchar(45) DEFAULT '',`Postal7` varchar(45) DEFAULT '',`Postal8` varchar(45) DEFAULT '',`Postal9` varchar(45) DEFAULT '',`Blocked` int DEFAULT '0',`CreditLimit` decimal(10,2) DEFAULT '0.00',`Balance` decimal(10,2) DEFAULT '0.00',`PayOut` enum('Y','N') DEFAULT 'N',`Incl` int DEFAULT '0',`accNumber` varchar(45) DEFAULT '',`accName` varchar(45) DEFAULT '',`accHolderID` varchar(45) DEFAULT '',`bankName` varchar(45) DEFAULT '',`accType` varchar(45) DEFAULT '',`branchCode` varchar(45) DEFAULT '',`accHolderRel` varchar(45) DEFAULT '',`bankStatement` varchar(45) DEFAULT '',`ckNum` varchar(45) DEFAULT '',`payment_terms` varchar(45) DEFAULT 'Current',`early_payment_terms` varchar(45) DEFAULT '001',`open_item` int DEFAULT '0',`t1` int DEFAULT '0',`t2` int DEFAULT '0',`t3` int DEFAULT '0',`t4` int DEFAULT '0',`t5` int DEFAULT '0',`t6` int DEFAULT '0',`t7` int DEFAULT '0',`t8` int DEFAULT '0',`t9` int DEFAULT '0',`t10` int DEFAULT '0',`Status` int DEFAULT '0',`approved` int DEFAULT '1',`Store` varchar(3) DEFAULT '001',PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tbltaxtypes` (   `tax_code` varchar(10) DEFAULT NULL,   `tax_description` varchar(100) DEFAULT NULL,   `tax_value` decimal(10,2) DEFAULT '0.00',   `ID` int NOT NULL AUTO_INCREMENT,   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tbltillsettings` (   `till_id` int NOT NULL AUTO_INCREMENT,   `price_used` int DEFAULT NULL,   `Offline_card_used` tinyint DEFAULT '0',   `Extra_Tender_used` tinyint DEFAULT '0',   `Extra_tender_name` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `QR_used` tinyint DEFAULT '0',   `uber_eats_used` tinyint DEFAULT '0',   `snapscan_used` tinyint DEFAULT '0',   `mr_d_used` tinyint DEFAULT '0',   `zapper_used` tinyint DEFAULT '0',   `headcount_per_cashup` tinyint DEFAULT '0',   `Printer` varchar(145) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `PrintGratuity` tinyint DEFAULT '0',   `PrintAdvert` tinyint DEFAULT '0',   `NormalFont` float DEFAULT '8.5',   `BigFont` float DEFAULT '15',   `TotalFont` float DEFAULT '13',   `SmallFont` float DEFAULT '8',   `InfoFont` float DEFAULT '7',   `PrintLogo` tinyint DEFAULT '0',   `PrintSlip` tinyint DEFAULT '1',   `PrintQR` tinyint DEFAULT '0',   `QRLine1` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `QRLine2` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `PoleDisplayComPort` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `PoleDisplayBaudRate` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `PoleDisplayDatabits` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `PoleDisplayParity` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `PoleDisplayStopBits` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `Stationary` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `Remarks1` varchar(145) COLLATE utf8mb4_bin DEFAULT 'Thank you for shopping with us.',   `Remarks2` varchar(145) COLLATE utf8mb4_bin DEFAULT 'Please retain receipt as proof of purchase',   `SearchOnFailedScan` tinyint DEFAULT '1',   `TjMerchantName` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `TjIP` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `TjPort` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `TjTerminalID` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `RnaHost` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `RnaUsername` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `RnaPassword` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,   `TjUsed` tinyint DEFAULT '0',   `RnaUsed` tinyint DEFAULT '0',   `GloCellURL` varchar(145) COLLATE utf8mb4_bin DEFAULT 'https:////api.qa.bltelecoms.nett//v1//trade',   `GloCellAPIKey` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `GloCellUsername` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `GloCellPassword` varchar(145) COLLATE utf8mb4_bin DEFAULT NULL,   `GloCellUsed` tinyint DEFAULT '0',   `WeightEmbedded` tinyint DEFAULT '0',   `PriceEmbedded` tinyint DEFAULT '0',   PRIMARY KEY (`till_id`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"SET @col_exists = (
                                    SELECT COUNT(*)
                                    FROM INFORMATION_SCHEMA.COLUMNS
                                    WHERE TABLE_SCHEMA = DATABASE()
                                      AND TABLE_NAME = 'tbltillsettings'
                                      AND COLUMN_NAME = 'roundingUsed'
                                );

                                SET @sql = IF(
                                    @col_exists = 0,
                                    'ALTER TABLE `tbltillsettings` ADD COLUMN `roundingUsed` TINYINT NULL DEFAULT 0 AFTER `legendused`;',
                                    'SELECT ''Column already exists'';'
                                );

                                PREPARE stmt FROM @sql;
                                EXECUTE stmt;
                                DEALLOCATE PREPARE stmt;",
            @"CREATE TABLE IF NOT EXISTS `tblunposted` (   `ID` int NOT NULL AUTO_INCREMENT,   `number` varchar(45) DEFAULT NULL,   `item_code` varchar(45) DEFAULT NULL,   `store_code` varchar(3) DEFAULT NULL,   `batch_qty` decimal(10,2) DEFAULT '0.00',   `sales_order` decimal(10,2) DEFAULT '0.00',   `purch_order` decimal(10,2) DEFAULT '0.00',   PRIMARY KEY (`ID`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tbluser_companies` (   `idx` int NOT NULL AUTO_INCREMENT,   `user_id` int DEFAULT NULL,   `company_id` int DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tblusers` (`idx` int NOT NULL AUTO_INCREMENT, `code` varchar(45) DEFAULT NULL, `username` varchar(100) DEFAULT NULL, `description` varchar(100) DEFAULT '', `password` varchar(500) DEFAULT NULL, `sec_id` int DEFAULT '0', `group_id` int DEFAULT '0', `email` varchar(500) DEFAULT NULL, `admin` int DEFAULT '0', `explorer` int DEFAULT '0', `blocked` int DEFAULT '0', `t1` int DEFAULT '0', `t2` int DEFAULT '0', `t3` int DEFAULT '0', `t4` int DEFAULT '0', `t5` int DEFAULT '0', `t6` int DEFAULT '0', `t7` int DEFAULT '0', `t8` int DEFAULT '0', `t9` int DEFAULT '0', `t10` int DEFAULT '0', PRIMARY KEY (`idx`)) ;",
            @"CREATE TABLE IF NOT EXISTS `tblvoids` (   `saleNr` int DEFAULT NULL,   `stockcode` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `description` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `qty` decimal(19,2) DEFAULT NULL,   `incl_selling` decimal(19,2) DEFAULT NULL,   `line_total` decimal(19,2) DEFAULT NULL,   `timestamp` datetime DEFAULT NULL,   `username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `overrideName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `backoffice` tinyint DEFAULT NULL,   `cashed_up` tinyint DEFAULT '0' ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpassets` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `account` varchar(100) DEFAULT NULL,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpbankrecon` (   `id` varchar(3) DEFAULT NULL,   `parentid` varchar(3) DEFAULT NULL,   `Reference` char(100) DEFAULT NULL,   `Description` varchar(400) DEFAULT NULL,   `Date` date DEFAULT NULL,   `Debit` decimal(10,2) DEFAULT '0.00',   `Credit` decimal(10,2) DEFAULT '0.00' ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpconschartofaccounts` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `account` varchar(100) DEFAULT NULL,   `ho` decimal(19,2) DEFAULT '0.00',   `smiths` decimal(19,2) DEFAULT '0.00',   `dunkeld` decimal(19,2) DEFAULT '0.00',   `total` decimal(19,2) DEFAULT '0.00',   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpequity` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `account` varchar(100) DEFAULT NULL,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpincomestatement` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `account` varchar(100) DEFAULT NULL,   `mtd` decimal(19,2) DEFAULT NULL,   `trend` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpinventory` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `stockcode` varchar(200) DEFAULT NULL,   `description` varchar(200) DEFAULT NULL,   `ho_soh` decimal(19,2) DEFAULT '0.00',   `ho_soh2` decimal(19,2) DEFAULT '0.00',   `smiths_soh` decimal(19,2) DEFAULT '0.00',   `smiths_soh2` decimal(19,2) DEFAULT '0.00',   `dunkeld_soh` decimal(19,2) DEFAULT '0.00',   `dunkeld_soh2` decimal(19,2) DEFAULT '0.00',   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpliability` (   `idx` int NOT NULL,   `parentid` int NOT NULL,   `account` varchar(100) DEFAULT NULL,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmprecurring` (   `acc_num` varchar(50) DEFAULT NULL,   `contra_acc` varchar(50) DEFAULT NULL,   `description` longtext,   `date` date DEFAULT NULL,   `period` varchar(45) DEFAULT NULL,   `reference` varchar(50) DEFAULT NULL,   `type` varchar(45) DEFAULT NULL,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE TABLE IF NOT EXISTS `tmpsale` (   `salelnnr` int DEFAULT NULL,   `stockcode` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `description` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `qty` decimal(19,2) DEFAULT NULL,   `discount` decimal(19,2) DEFAULT NULL,   `discount_value` decimal(19,2) DEFAULT NULL,   `excl_selling` decimal(19,2) DEFAULT NULL,   `vat` decimal(19,2) DEFAULT NULL,   `incl_selling` decimal(19,2) DEFAULT NULL,   `excl_line_total` decimal(19,2) DEFAULT NULL,   `vat_line_total` decimal(19,2) DEFAULT NULL,   `incl_line_total` decimal(19,2) DEFAULT NULL,   `excl_cost` decimal(19,2) DEFAULT NULL,   `incl_cost` decimal(19,2) DEFAULT NULL,   `username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,   `timestamp` datetime DEFAULT NULL,   `type` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin; ;",
            @"CREATE TABLE IF NOT EXISTS `tmptrialbalance` (   `idx` int NOT NULL,   `parentid` int DEFAULT NULL,   `acc_num` varchar(50) DEFAULT NULL,   `account` varchar(100) DEFAULT NULL,   `debit` decimal(19,2) DEFAULT NULL,   `credit` decimal(19,2) DEFAULT NULL,   PRIMARY KEY (`idx`) ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci; ;",
            @"CREATE UNIQUE INDEX uk_ledger_number_store ON tblledger (`Number`, `Store`);",
            @"CREATE TABLE IF NOT EXISTS `tblbomheader` (`ID` int NOT NULL AUTO_INCREMENT, `code` varchar(50) DEFAULT NULL, `description` varchar(500) DEFAULT NULL, `description2` varchar(500) DEFAULT NULL, `item_code` varchar(45) DEFAULT NULL, `price_1` decimal(10,2) DEFAULT '0.00', `price_2` decimal(10,2) DEFAULT '0.00', `price_3` decimal(10,2) DEFAULT '0.00', `price_4` decimal(10,2) DEFAULT '0.00', `price_5` decimal(10,2) DEFAULT '0.00', `price_6` decimal(10,2) DEFAULT '0.00', `price_7` decimal(10,2) DEFAULT '0.00', `price_8` decimal(10,2) DEFAULT '0.00', `price_9` decimal(10,2) DEFAULT '0.00', `price_10` decimal(10,2) DEFAULT '0.00', `blocked` int DEFAULT '0', `print_details` int DEFAULT '0', `lock_item` int DEFAULT '0', `update_price` int DEFAULT '0', `store` varchar(3) DEFAULT '001', `labour_cost` decimal(10,2) DEFAULT '0.00', `direct_cost` decimal(10,2) DEFAULT '0.00', `other_cost` decimal(10,2) DEFAULT '0.00', PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblbomlines` (`ID` INT NOT NULL AUTO_INCREMENT, `bomcode` VARCHAR(45) NULL, `line_num` INT NULL, `store` VARCHAR(3) NULL DEFAULT '001', `item_code` VARCHAR(45) NULL, `qty` DECIMAL(10,2) NULL DEFAULT 0.00, PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tbldescription` (`ID` INT NOT NULL AUTO_INCREMENT, `code` VARCHAR(5) NULL, `description` VARCHAR(500) NULL, PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblbarcodelabels` (`ID` INT NOT NULL AUTO_INCREMENT, `code` VARCHAR(100) NULL, `description` VARCHAR(100) NULL, `name` VARCHAR(100) NULL, PRIMARY KEY (`ID`));",
            @"CREATE TABLE IF NOT EXISTS `tblbarcodes` (`ID` INT NOT NULL AUTO_INCREMENT, `label_type` VARCHAR(45) NULL, `barcode` VARCHAR(50) NULL, `item_code` VARCHAR(45) NULL, `qty` DECIMAL(10,2) NULL DEFAULT 0.00, `price` DECIMAL(10,2) NULL DEFAULT 0.00, `print` INT NULL DEFAULT 0, `special` INT NULL DEFAULT 0, PRIMARY KEY (`ID`));",
            @"ALTER TABLE tblsalesheader ADD COLUMN count_num INT NULL DEFAULT 0;",
            @"ALTER TABLE tblledgertrn ADD COLUMN TaxReportType VARCHAR(3) NULL;",
            @"ALTER TABLE tblledgertrn ADD COLUMN TotalAmount DECIMAL(19,4) NULL DEFAULT 0.0000, ADD COLUMN AccNumber VARCHAR(100) NULL;",
            @"ALTER TABLE tblreportheader ADD COLUMN count_num INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_invoice_print; CREATE VIEW view_invoice_print AS SELECT s.doc_number, s.till_num, s.user_id, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, s.total_incl, s.discount, s.total_tax, s.change_amnt, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num, s.reference_1, s.reference_2, s.printed, s.deliveryTel, s.disc_per, l.item_code, l.description, l.serialNumber, l.unit, l.quantity, l.excl_price, l.incl_price, l.tax, l.tax_per, l.incl_line_total, l.deposit, l.total_incl_disc, l.deliver, l.cost_price, l.tax_type, l.rep_code, l.category, c.Description As cus_name, c.Address01, c.Address02, c.Address03, c.Address04, c.Address05, c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3, c.PhysicalAddress4, c.TaxCode, c.Cellphone, c.Tel, c.Fax, c.Email, c.TaxRef, u.username, p.InvoiceMsg1, p.InvoiceMsg2, p.InvoiceMsg3, p.CompanyName, p.Address1, p.Address2, p.Address3, p.Address4, p.Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5, p.com_logo FROM tblreportsalesheader s JOIN tblreportsaleslines l ON s.doc_number=l.doc_number JOIN tblcustomers c ON s.customer=c.Code JOIN tblusers u ON s.user_id=u.idx JOIN tblparameters p ORDER BY s.doc_number;",
            @"DROP VIEW IF EXISTS view_invoice_supplier_print; CREATE VIEW view_invoice_supplier_print AS SELECT CASE WHEN s.doc_type=10 THEN 'Supplier Invoice Date' WHEN s.doc_type=12 THEN 'Pruchase Order Date' WHEN (s.doc_type = 21) THEN 'GRN Date' WHEN s.doc_type=13 THEN 'GRN Date' WHEN s.doc_type=11 THEN 'Retur & Debit Date' END As doc_date, CASE WHEN s.doc_type=10 THEN 'Supplier Invoice by' WHEN s.doc_type=12 THEN 'Purchase Order by' WHEN (s.doc_type = 21) THEN 'GRN by' WHEN s.doc_type=13 THEN 'GRN by' WHEN s.doc_type=11 THEN 'Retur & Debit by' END As doc_by, s.doc_number, s.till_num, s.user_id, u.description As user_description, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, CASE WHEN s.doc_type=11 THEN -s.total_incl ELSE s.total_incl END As total_incl, s.discount, CASE WHEN s.doc_type=11 THEN -s.total_tax ELSE s.total_tax END As total_tax, CASE WHEN s.doc_type=11 THEN -(s.total_incl-s.total_tax) ELSE (s.total_incl-s.total_tax) END As total_exlusive, s.change_amnt, s.weight_total As weight_total_doc, SUM(l.net_mass * l.quantity) OVER (PARTITION BY s.doc_number) AS weight_total, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num As supplier_code, CONCAT(s.supplier_num,' - ', c.Description) As supplier_num, s.reference_1, s.reference_2, s.printed, s.deliveryTel, s.disc_per, l.item_code, l.description, l.serialNumber, l.unit, l.quantity, (l.net_mass * l.quantity) As net_mass, l.excl_price, l.incl_price, l.tax, l.tax_per, l.incl_line_total, (l.incl_line_total-l.tax) As excl_line_total, l.deposit, l.total_incl_disc, l.deliver, l.cost_price, l.tax_type, l.rep_code, l.category, c.Creditlimit, c.payment_terms As terms, c.Description As sup_name, c.Address1 As sup_ad_1, c.Address2 As sup_ad_2, c.Address3 As sup_ad_3, c.Address4 As sup_ad_4, c.Address5 As sup_ad_5, c.Address6 As sup_ad_6, c.Address7 As sup_ad_7, c.Address8 As sup_ad_8, c.TaxCode, c.Cellphone, c.Telephone, c.Fax, c.Email, c.Balance01, c.Balance02, c.Balance03, c.Balance04, c.Balance05, c.Balance06, c.Balance07, c.Balance08, c.Balance09, c.Balance10, c.Balance11, c.Balance12, c.Balance13, c.LastBalance01, c.LastBalance02, c.LastBalance03, c.LastBalance04, c.LastBalance05, c.LastBalance06, c.LastBalance07, c.LastBalance08, c.LastBalance09, c.LastBalance10, c.LastBalance11, c.LastBalance12, c.LastBalance13, u.username, x.Message1 As InvoiceMsg1, x.Message2 As InvoiceMsg2, x.Message3 As InvoiceMsg3, x.description As CompanyName, x.address_1 As Address1, x.address_2 As Address2, x.address_3 As Address3, x.address_4 As Address4, x.address_5 As Address5, x.Info1, x.Info2, x.Info3, x.Info4, x.Info5, p.com_logo, cy.Symbol As CurrencySymbol FROM tblreportheader s JOIN tblreportlines l ON s.doc_number=l.doc_number JOIN tblsuppliers c ON s.supplier_num=c.Code AND s.store = c.store JOIN tblusers u ON s.user_id=u.username JOIN tblmultistore x ON s.store=x.code JOIN tblparameters p JOIN tblmulticurrency cy ON s.currency_code=cy.Code WHERE s.doc_type IN(10, 11, 12, 21, 120, 100, 110, 13) ORDER BY s.doc_number;",
            @"CREATE TABLE IF NOT EXISTS tbljournalparameter (ID int NOT NULL AUTO_INCREMENT, store_from varchar(45), store_to varchar(45), reference varchar(100), PRIMARY KEY (ID))",
            @"DROP VIEW IF EXISTS view_sales_summary_by_item; CREATE VIEW view_sales_summary_by_item AS SELECT doc_number, cust_cat_description As CustomerCategory, m.CurrencySymbol As CurrencySymbol, l.type, l.item_code, l.Description, l.quantity AS 'Quantity', (l.excl_price*l.exchange_rate_line) AS 'ExclPrice', (l.incl_price*l.exchange_rate_line) AS 'InclPrice', (l.tax*l.exchange_rate_line) AS 'Tax', ((l.incl_line_total-l.tax)*l.exchange_rate_line) AS 'ExclusiveTotal', (l.incl_line_total*l.exchange_rate_line) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -((cost_price*l.exchange_rate_line)*l.quantity) ELSE ((cost_price*l.exchange_rate_line)*l.quantity) END AS total_cost, (((l.excl_price*l.exchange_rate_line) *(l.quantity)) -((l.cost_price*l.exchange_rate_line) *(l.quantity))) AS gp_amnt, (((((l.excl_price*l.exchange_rate_line) *(l.quantity)) -((l.cost_price*l.exchange_rate_line) *(l.quantity))) / ((l.excl_price*l.exchange_rate_line) *(l.quantity))) *100) AS gp_per, ((cost_price*l.exchange_rate_line)*CASE WHEN doc_type=1 THEN quantity WHEN doc_type=2 THEN -quantity END) As CostTotalAmnt FROM tblsaleslines l JOIN tblmultistore m ON l.Store = m.Code JOIN tblparameters p JOIN tblcustomers c ON l.customer=c.code AND l.store=c.Store JOIN tblcustomercategories x ON c.Category=x.cust_cat_code WHERE l.doc_type IN (1, 2, 7) AND l.item_code NOT IN ('.') AND l.type IN ('I');",
            @"DROP VIEW IF EXISTS view_sales_summary_by_item_category; CREATE VIEW view_sales_summary_by_item_category AS SELECT z.cust_cat_description As CustomerCategory, m.CurrencySymbol, l.doc_number, l.item_code, l.Description, (l.quantity) AS 'Quantity', (l.excl_price*exchange_rate_line) AS 'ExclPrice', (l.incl_price*exchange_rate_line) AS 'InclPrice', (l.tax*exchange_rate_line) AS 'Tax', (l.incl_line_total*exchange_rate_line) - (l.tax*exchange_rate_line) AS 'ExclusiveTotal', (l.incl_line_total*exchange_rate_line) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -((cost_price*l.quantity)*exchange_rate_line) ELSE ((cost_price*l.quantity)*exchange_rate_line) END As total_cost, CASE WHEN l.doc_type=2 THEN -(((l.excl_price*exchange_rate_line) * (l.quantity)) - ((l.cost_price*exchange_rate_line) * (l.quantity))) ELSE (((l.excl_price*exchange_rate_line) * (l.quantity)) - ((l.cost_price*exchange_rate_line) * (l.quantity))) END AS gp_amnt, CASE WHEN l.doc_type=2 THEN -(((((l.excl_price*exchange_rate_line) * (l.quantity)) - ((l.cost_price*exchange_rate_line) * (l.quantity))) / ((l.excl_price*exchange_rate_line) * (l.quantity))) * 100) ELSE (((((l.excl_price*exchange_rate_line) * (l.quantity)) - ((l.cost_price*exchange_rate_line) * (l.quantity))) / ((l.excl_price*exchange_rate_line) * (l.quantity))) * 100) END AS gp_per FROM tblsaleslines l JOIN tblmultistore m ON l.Store = m.Code JOIN tblparameters p JOIN tblcustomers x ON l.customer=x.code AND x.Store=l.store JOIN tblcustomercategories z ON x.Category=z.cust_cat_code WHERE l.doc_type IN (1, 2, 7) and l.type = 'I' and l.item_code <> '.' and l.item_code <> '\'';",
            @"DROP VIEW IF EXISTS view_item_drill; CREATE VIEW view_item_drill AS SELECT l.customer, l.doc_number, CASE WHEN l.doc_type IN (1,2) THEN 'SALES' WHEN l.doc_type IN(11, 13, 21) THEN 'PURCHASES' END AS 'document_name', CASE WHEN l.doc_type IN (1,2) THEN 'ASALES' WHEN l.doc_type IN(11, 13, 21) THEN 'BPURCHASES' END AS 'document', l.doc_type, l.item_code, l.description, CASE WHEN l.doc_type = 1 THEN l.quantity * - 1 WHEN l.doc_type = 2 THEN l.quantity * - 1 WHEN l.doc_type = 11 THEN l.quantity * - 1 WHEN l.doc_type = 13 THEN l.quantity WHEN l.doc_type = 21 THEN l.quantity END AS quantity, l.excl_price, l.incl_price, l.incl_line_total, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS store_name, l.sale_date, CASE WHEN l.category IS NULL THEN '' ELSE l.category END AS category FROM tblsaleslines l JOIN tblmultistore m ON l.store = m.code;",
            @"DROP VIEW IF EXISTS view_sales_journals; CREATE VIEW view_sales_journals AS SELECT m.CurrencySymbol, l.doc_number, s.doc_type, s.doc_desc, s.sale_date, l.item_code, l.description,  l.quantity, (l.cost_price*l.exchange_rate_line) As cost_price, (l.incl_price*l.exchange_rate_line) As incl_price, (l.excl_price*l.exchange_rate_line) As excl_price, (l.tax*l.exchange_rate_line) As tax, round((incl_line_total*l.exchange_rate_line), 2) As incl_line_total, ((incl_line_total-l.tax)*l.exchange_rate_line) As exclusive_total, l.store As store_code, CONCAT(l.store,' - ', CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END) As store, CONCAT(l.customer,' - ',c.Description) As customer, c.Description As customer_name FROM tblsaleslines l JOIN tblcustomers c ON l.customer=c.code and l.store = c.store JOIN tblsalesheader s ON l.doc_number=s.doc_number JOIN tblmultistore m ON l.store=m.code WHERE l.doc_type IN(1, 2, 7) and l.item_code <> '.' and l.item_code <> '\'';",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `com_group` VARCHAR(50) NULL DEFAULT '';",
            @"DROP VIEW IF EXISTS view_sales_by_sales_code; CREATE VIEW view_sales_by_sales_code AS SELECT s.doc_number, s.doc_desc, s.sale_date, s.sale_time, s.total_incl, s.total_tax, s.customer, c.Description as customer_name, s.sales_code, m.description As sales_man_name, s.discount, s.store, CASE WHEN t.alias IS NULL OR t.alias = '' THEN t.description ELSE t.alias END As store_name, s.doc_type FROM tblsalesheader s LEFT JOIN tblsalesman m ON s.sales_code=m.code JOIN tblmultistore t ON s.store=t.code JOIN tblcustomers c ON s.customer=c.code WHERE s.doc_type IN(1,2);",
            @"DROP VIEW IF EXISTS view_sales_by_sales_code_gp; CREATE VIEW view_sales_by_sales_code_gp AS SELECT monthname(l.sale_date) AS MonthName, year(l.sale_date) yearSales, (cost_price*s.exchange_rate)*(CASE WHEN l.doc_type=2 THEN -quantity ELSE quantity END) As totalcostNew, s.sales_code, COALESCE(sm.Description, '') AS salesman_name, m.CurrencySymbol, l.doc_number, l.item_code, l.Description, (l.quantity) AS 'Quantity', (l.excl_price*l.exchange_rate_line) AS 'ExclPrice', l.type, (l.incl_price*l.exchange_rate_line) AS 'InclPrice', (l.tax*l.exchange_rate_line) AS 'Tax', ((l.incl_line_total-l.tax)*l.exchange_rate_line) AS 'ExclusiveTotal', (CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total-l.tax)*l.exchange_rate_line) ELSE 0 END) AS Jan, round((CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJan, (CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Feb, round((CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComFeb, (CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Mar, round((CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMar, (CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Apr, round((CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComApr, (CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS May, round((CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMay, (CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jun, round((CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJun, (CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jul, round((CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJul, (CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Aug, round((CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComAug, (CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Sep, round((CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComSep, (CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Oct, round((CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComOct, (CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Nov, round((CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComNov, (CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Decr,  round((CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComDecr, (l.incl_line_total*l.exchange_rate_line) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -((cost_price*l.exchange_rate_line)*l.quantity) ELSE ((cost_price*l.exchange_rate_line)*l.quantity) END As total_cost, CASE WHEN l.doc_type=2 THEN -(((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) ELSE (((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) END AS gp_amnt, CASE WHEN l.doc_type=2 THEN -(((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) ELSE (((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) END AS gp_per, l.commission_per, l.commission_item, round(((l.commission_per/100)*((l.incl_line_total-l.tax)*l.exchange_rate_line)), 2) AS 'CommAmount', l.com_group FROM tblsaleslines l JOIN tblsalesheader s ON l.doc_number=s.doc_number JOIN tblmultistore m ON l.Store = m.Code LEFT JOIN tblsalesman sm ON s.sales_code=sm.code JOIN tblparameters p WHERE l.doc_type IN (1, 2, 7) and l.item_code <> '.';",
            @"CREATE TABLE `tblsaleslinessimulator` (`ID` int NOT NULL AUTO_INCREMENT, `discount` decimal(19,2) DEFAULT '0.00', `pay_type` varchar(100) DEFAULT NULL, `isSpecial` tinyint DEFAULT '0', `discount_perc` decimal(10,2) DEFAULT '0.00', `doc_number` varchar(500) DEFAULT NULL, `item_code` varchar(100) DEFAULT NULL, `description` varchar(5000) DEFAULT NULL, `serialNumber` varchar(100) DEFAULT '', `unit` varchar(25) DEFAULT '', `quantity` decimal(10,3) DEFAULT '0.000', `excl_price` decimal(10,3) DEFAULT '0.000', `incl_price` decimal(10,3) DEFAULT '0.000', `tax` decimal(10,3) DEFAULT '0.000', `tax_per` decimal(10,3) DEFAULT '0.000', `incl_line_total` decimal(10,3) DEFAULT '0.000', `store` varchar(3) DEFAULT '001', `deposit` decimal(10,2) DEFAULT '0.00', `total_incl_disc` decimal(10,2) DEFAULT '0.00', `sale_date` date DEFAULT NULL, `deliver` varchar(10) NOT NULL DEFAULT '', `cost_price` decimal(10,2) DEFAULT '0.00', `tax_type` varchar(10) DEFAULT '001', `rep_code` varchar(10) DEFAULT '', `doc_type` varchar(20) DEFAULT NULL, `sale_time` time DEFAULT NULL, `customer` varchar(100) DEFAULT '', `category` varchar(200) DEFAULT '', `lot_item` varchar(20) DEFAULT '0', `period` varchar(10) DEFAULT '01', `type` varchar(1) DEFAULT 'I', `net_mass` decimal(10,2) DEFAULT '0.00', `status` int DEFAULT '-1', `link` int DEFAULT '1', `link_qty` decimal(10,2) DEFAULT '0.00', `DI` int DEFAULT '0', `ho_sales` int DEFAULT '0', `qty_left` decimal(10,3) DEFAULT '0.000', `DocLinked` varchar(100) DEFAULT '', `main_item` varchar(100) DEFAULT '', `supplier` varchar(100) DEFAULT '', `edit_date` date DEFAULT NULL, `edit_time` time DEFAULT NULL, `smart` int DEFAULT '0', `int_line_excl` decimal(60,3) DEFAULT '0.000', `int_line_incl` decimal(60,3) DEFAULT '0.000', `int_line_tax` decimal(60,3) DEFAULT '0.000', `int_line_total` decimal(60,3) DEFAULT '0.000', `exchange_rate_line` decimal(60,3) DEFAULT '1.000', `commission_item` int DEFAULT '0', `commission_per` decimal(60,3) DEFAULT '0.000', `com_group` varchar(50) DEFAULT '', PRIMARY KEY (`ID`), KEY `idx_saleslines_store_customer_date` (`store`,`customer`,`sale_date`,`doc_type`), KEY `idx_sales_cover` (`store`,`sale_date`,`doc_type`,`incl_line_total`,`item_code`), KEY `idx_sales_date_store_doc` (`store`,`sale_date`,`doc_type`))",
            @"CREATE TABLE `tblsalesheadersimulator` ( `ID` int NOT NULL AUTO_INCREMENT, `doc_number` varchar(500) DEFAULT NULL, `till_num` varchar(3) DEFAULT NULL, `user_id` varchar(100) DEFAULT NULL, `shift_num` int DEFAULT '0', `doc_type` int DEFAULT NULL, `doc_desc` varchar(20) DEFAULT NULL, `sale_date` date DEFAULT NULL, `sale_time` time DEFAULT NULL, `total_incl` decimal(19,3) DEFAULT '0.000', `disc_percent` decimal(19,3) DEFAULT '0.000', `discount` decimal(19,3) DEFAULT '0.000', `total_tax` decimal(19,3) DEFAULT '0.000', `change_amnt` decimal(19,3) DEFAULT '0.000', `customer` varchar(10) DEFAULT '', `sales_code` varchar(10) DEFAULT '', `total_tender` decimal(19,3) NOT NULL DEFAULT '0.000', `cash` decimal(19,3) DEFAULT '0.000', `credit_card` decimal(19,3) DEFAULT '0.000', `eft` decimal(19,3) DEFAULT '0.000', `debit_card` decimal(19,3) DEFAULT '0.000', `cheque` decimal(19,3) DEFAULT '0.000', `voucher` decimal(19,3) DEFAULT '0.000', `account` decimal(19,3) DEFAULT '0.000', `snap_scan` decimal(19,3) DEFAULT '0.000', `zapper` decimal(19,3) DEFAULT '0.000', `extra` decimal(19,3) DEFAULT '0.000', `offline_card` decimal(19,3) DEFAULT '0.000', `fnb_qr` decimal(19,3) DEFAULT '0.000', `round_variance` decimal(19,3) DEFAULT '0.000', `CC_detail` varchar(500) DEFAULT '', `DC_detail` varchar(500) DEFAULT '', `CQ_detail` varchar(500) DEFAULT '', `import_status` int DEFAULT '0', `cashed_up` int DEFAULT '0', `store` varchar(3) DEFAULT '001', `delivery_1` varchar(100) DEFAULT '', `delivery_2` varchar(100) DEFAULT '', `delivery_3` varchar(100) DEFAULT '', `delivery_4` varchar(100) DEFAULT '', `delivery_5` varchar(100) DEFAULT '', `contact_name` varchar(100) DEFAULT '', `customer_VAT_reg` varchar(100) DEFAULT '', `delivery_status` int DEFAULT '0', `delivery_date` datetime DEFAULT NULL, `total_cost` decimal(19,3) DEFAULT '0.000', `supplier_num` varchar(15) DEFAULT '', `reference_1` varchar(150) DEFAULT '', `reference_2` varchar(150) DEFAULT '', `printed` int DEFAULT '0', `deliveryTel` varchar(20) DEFAULT '', `disc_per` decimal(19,3) DEFAULT '0.000', `excl_invoice` int DEFAULT '0', `tax_code` varchar(45) DEFAULT '001', `discount_per` decimal(19,3) DEFAULT '0.000', `Over_Tendered` decimal(19,3) DEFAULT '0.000', `Paid` int DEFAULT '0', `DI` int DEFAULT '0', `crm` int DEFAULT '0', `isSpecial` tinyint DEFAULT '0', `date_edit` date DEFAULT NULL, `time_edit` time DEFAULT NULL, `gl_num` varchar(45) DEFAULT '', `on_hold` int DEFAULT '0', `delivery_notes` varchar(5000) DEFAULT '', `ho_sales` int DEFAULT '0', `approved` int DEFAULT '0', `weight_total` decimal(19,3) DEFAULT '0.000', `currency_code` varchar(3) DEFAULT '001', `exchange_rate` decimal(19,3) DEFAULT '1.000', `invoice_used` int DEFAULT '0', `count_num` int DEFAULT '0', `Reprinted_By` varchar(100) DEFAULT '', `view_quote` int DEFAULT '0', `items_total` decimal(19,3) DEFAULT '0.000', `to_till` int DEFAULT '0', `to_till1` int DEFAULT '0', `to_till2` int DEFAULT '0', `to_till3` int DEFAULT '0', `to_till4` int DEFAULT '0', `to_till5` int DEFAULT '0', `status` varchar(45) DEFAULT 'pending', `error_send` int DEFAULT '0', `int_tax` decimal(60,3) DEFAULT '0.000', `int_total` decimal(60,3) DEFAULT '0.000', `int_pay` decimal(60,3) DEFAULT '0.000', `open_status` int DEFAULT '0', `smart_invoice` int DEFAULT '0', `smart_invoice_number` varchar(500) DEFAULT '', `sdcId` varchar(500) DEFAULT '', `rcptSign` varchar(500) DEFAULT '', `mrcNo` varchar(500) DEFAULT '', `vsdcRcptPbctDate` varchar(500) DEFAULT '', `export_flag` int DEFAULT '0', `export_country` varchar(100) DEFAULT 'ZM', `export_currency` varchar(45) DEFAULT 'ZMW', `export_rate` decimal(60,3) DEFAULT '1.000', `mtv_flag` int DEFAULT '0', `lpo_number` varchar(100) DEFAULT '', `commecial_invoice` int DEFAULT '0', `zm_tax_code` varchar(45) DEFAULT 'A', PRIMARY KEY (`ID`), UNIQUE KEY `DocNumber_UNIQUE` (`doc_number`))",
            @"DROP VIEW IF EXISTS view_sales_by_sales_code_gp_simulator; CREATE VIEW view_sales_by_sales_code_gp_simulator AS SELECT monthname(l.sale_date) AS MonthName, year(l.sale_date) yearSales, (cost_price*s.exchange_rate)*(CASE WHEN l.doc_type=2 THEN -quantity ELSE quantity END) As totalcostNew, s.sales_code, sm.Description as salesman_name, m.CurrencySymbol, l.doc_number, l.item_code, l.Description, (l.quantity) AS 'Quantity', (l.excl_price*l.exchange_rate_line) AS 'ExclPrice', l.type, (l.incl_price*l.exchange_rate_line) AS 'InclPrice', (l.tax*l.exchange_rate_line) AS 'Tax', ((l.incl_line_total-l.tax)*l.exchange_rate_line) AS 'ExclusiveTotal', (CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total-l.tax)*l.exchange_rate_line) ELSE 0 END) AS Jan, round((CASE WHEN MONTH(l.sale_date) = 1 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJan, (CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Feb, round((CASE WHEN MONTH(l.sale_date) = 2 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComFeb, (CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Mar, round((CASE WHEN MONTH(l.sale_date) = 3 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMar, (CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Apr, round((CASE WHEN MONTH(l.sale_date) = 4 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComApr, (CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS May, round((CASE WHEN MONTH(l.sale_date) = 5 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComMay, (CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jun, round((CASE WHEN MONTH(l.sale_date) = 6 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJun, (CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Jul, round((CASE WHEN MONTH(l.sale_date) = 7 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComJul, (CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Aug, round((CASE WHEN MONTH(l.sale_date) = 8 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComAug, (CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Sep, round((CASE WHEN MONTH(l.sale_date) = 9 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComSep, (CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Oct, round((CASE WHEN MONTH(l.sale_date) = 10 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComOct, (CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Nov, round((CASE WHEN MONTH(l.sale_date) = 11 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComNov, (CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) AS Decr,  round((CASE WHEN MONTH(l.sale_date) = 12 THEN ((l.incl_line_total - l.tax) * l.exchange_rate_line) ELSE 0 END) * (l.commission_per/100), 2) AS ComDecr, (l.incl_line_total*l.exchange_rate_line) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -((cost_price*l.exchange_rate_line)*l.quantity) ELSE ((cost_price*l.exchange_rate_line)*l.quantity) END As total_cost, CASE WHEN l.doc_type=2 THEN -(((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) ELSE (((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) END AS gp_amnt, CASE WHEN l.doc_type=2 THEN -(((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) ELSE (((((l.excl_price*l.exchange_rate_line) * (l.quantity)) - ((l.cost_price*l.exchange_rate_line) * (l.quantity))) / ((l.excl_price*l.exchange_rate_line) * (l.quantity))) * 100) END AS gp_per, l.commission_per, l.commission_item, round(((l.commission_per/100)*((l.incl_line_total-l.tax)*l.exchange_rate_line)), 2) AS 'CommAmount', l.com_group FROM tblsaleslinessimulator l JOIN tblsalesheadersimulator s ON l.doc_number=s.doc_number JOIN tblmultistore m ON l.Store = m.Code LEFT JOIN tblsalesman sm ON s.sales_code=sm.code JOIN tblparameters p WHERE l.doc_type IN (1 , 2) and l.item_code <> '.' and l.type = 'I';",
            @"DROP VIEW IF EXISTS view_sales_by_sales_code_gp_new; CREATE VIEW view_sales_by_sales_code_gp_new AS SELECT s.sales_code, sm.Description as salesman_name, p.CurrencySymbol, l.doc_number, l.item_code, l.Description, SUM(l.quantity) AS 'Quantity', SUM(l.excl_price) AS 'ExclPrice', SUM(l.incl_price) AS 'InclPrice', SUM(l.tax) AS 'Tax', SUM(l.incl_line_total) / (ROUND((l.tax_per + 100) / 100, 2)) AS 'ExclusiveTotal', SUM(l.incl_line_total) AS 'InclLineTotal', l.category, l.sale_date, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS 'StoreDesc', l.doc_type, l.customer, cost_price AS cost_price, CASE WHEN l.doc_type=2 THEN -(cost_price*l.quantity) ELSE (cost_price*l.quantity) END As total_cost, CASE WHEN l.doc_type=2 THEN -((l.excl_price * SUM(l.quantity)) - (l.cost_price * SUM(l.quantity))) ELSE ((l.excl_price * SUM(l.quantity)) - (l.cost_price * SUM(l.quantity))) END AS gp_amnt, CASE WHEN l.doc_type=2 THEN -((((l.excl_price * SUM(l.quantity)) - (l.cost_price * SUM(l.quantity))) / (l.excl_price * SUM(l.quantity))) * 100) ELSE ((((l.excl_price * SUM(l.quantity)) - (l.cost_price * SUM(l.quantity))) / (l.excl_price * SUM(l.quantity))) * 100) END AS gp_per FROM tblsaleslines l JOIN tblsalesheader s ON l.doc_number=s.doc_number JOIN tblmultistore m ON l.Store = m.Code LEFT JOIN tblsalesman sm ON s.sales_code=sm.code JOIN tblparameters p WHERE l.doc_type IN (1 , 2) GROUP BY l.doc_number, l.sale_date , l.store , l.category;",
            @"DROP VIEW IF EXISTS view_customer_balances; CREATE VIEW view_customer_balances AS SELECT c.Code, c.Description, m.CurrencySymbol, Balance01, Balance02, Balance03, Balance04, Balance05, Balance06, Balance07, Balance08, Balance09, Balance10, Balance11, Balance12, Balance13, (Balance01+Balance02+Balance03+Balance04+Balance05+Balance06+Balance07+Balance08+Balance09+Balance10+Balance11+Balance12+Balance13) As total_this_balance, SalesBal01, SalesBal02, SalesBal03, SalesBal04, SalesBal05, SalesBal06, SalesBal07, SalesBal08, SalesBal09, SalesBal10, SalesBal11, SalesBal12, SalesBal13, (SalesBal01+SalesBal02+SalesBal03+SalesBal04+SalesBal05+SalesBal06+SalesBal07+SalesBal08+SalesBal09+SalesBal10+SalesBal11+SalesBal12+SalesBal13) As sales_this_total, LastSalesBal01, LastSalesBal02, LastSalesBal03, LastSalesBal04, LastSalesBal05, LastSalesBal06, LastSalesBal07, LastSalesBal08, LastSalesBal09, LastSalesBal10, LastSalesBal11, LastSalesBal12, LastSalesBal13, (LastSalesBal01+LastSalesBal02+LastSalesBal03+LastSalesBal04+LastSalesBal05+LastSalesBal06+LastSalesBal07+LastSalesBal08+LastSalesBal09+LastSalesBal10+LastSalesBal11+LastSalesBal12+LastSalesBal13) As last_sales_total, LastBal01, LastBal02, LastBal03, LastBal04, LastBal05, LastBal06, LastBal07, LastBal08, LastBal09, LastBal10, LastBal11, LastBal12, LastBal13, (LastBal01+LastBal02+LastBal03+LastBal04+LastBal05+LastBal06+LastBal07+LastBal08+LastBal09+LastBal10+LastBal11+LastBal12+LastBal13) As last_balance_total, balance, Store FROM tblcustomers c JOIN tblmultistore m ON c.Store=m.code;",
            @"DROP VIEW IF EXISTS view_customer_accounts; CREATE VIEW view_customer_accounts AS SELECT c.Code, c.Description, c.Category, x.cust_cat_description as customer_category_name, c.Address01, c.Address02, c.Address03, c.Address04, c.Address05, c.Address06, c.Address07, c.Address08, c.Address09, c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3, c.PhysicalAddress4, c.PhysicalAddress5, c.PhysicalAddress6, c.PhysicalAddress7, c.PhysicalAddress8, c.PhysicalAddress9, c.TaxCode, c.DiscountType, c.Creditlimit, c.Cellphone, c.Tel, c.Fax, lower(c.Email) As Email, c.TaxRef, c.UserDefined1, c.UserDefined2, c.UserDefined3, c.UserDefined4, c.UserDefined5, c.UserDefined6, CASE WHEN c.CashAccount=0 THEN 'False' ELSE 'True' END AS CashAccount, c.DocContact, c.SalesRep, m.Description as salesman_name, c.terms, c.Store, CASE WHEN alias IS NULL THEN s.description ELSE s.alias END As store_name, CASE WHEN c.Blocked = 0 THEN 'False' ELSE 'True' END As Blocked, c.Discount, c.PriceRegime, c.Freight, c.Ship, c.UpdatedOn, c.DocPrint, c.StatePrint, c.StateContact, c.balance, c.Posted, c.notes, c.Incl, c.Status, c.EmailDoc, c.discount_type, c.on_hold, c.open_item, c.CustomerName, c.VatNumber, c.Birthday, c.Title, c.LayBye, c.RegNumber, c.OrderNumber, c.PhysicalAddress06, c.PhysicalAddress07, c.PhysicalAddress08, c.approved, c.reference, c.job_tile, c.birth_day, c.hide_credit_limit, c.open_balance, c.PromoCode, c.bale, c.pack, c.supportNr, c.last_sale_date, c.category_type, c.paidto, c.enabled, c.supportpackage, c.support, c.nrofdevices, c.ck_number, c.first_sale_date, c.crm_uid, c.cgic_fee, c.max_discount, s.CurrencySymbol FROM tblcustomers c JOIN tblcustomercategories x ON c.Category=x.cust_cat_code LEFT JOIN tblsalesman m ON c.SalesRep=m.Code JOIN tblmultistore s ON c.Store=s.code;",
            @"DROP VIEW IF EXISTS view_supplier_accounts; CREATE VIEW view_supplier_accounts AS SELECT m.CurrencySymbol, s.Code, s.Description, Balance01, Balance02, Balance03, Balance04, Balance05, Balance06, Balance07, Balance08, Balance09, Balance10, Balance11, Balance12, Balance13, (Balance01+Balance02+Balance03+Balance04+Balance05+Balance06+Balance07+Balance08+Balance09+Balance10+Balance11+Balance12+Balance13) As total_balance, LastBalance01, LastBalance02, LastBalance03, LastBalance04, LastBalance05, LastBalance06, LastBalance07, LastBalance08, LastBalance09, LastBalance10, LastBalance11, LastBalance12, LastBalance13, (LastBalance01+LastBalance02+LastBalance03+LastBalance04+LastBalance05+LastBalance06+LastBalance07+LastBalance08+LastBalance09+LastBalance10+LastBalance11+LastBalance12+LastBalance13) As total_balance_last, PurchBal01, PurchBal02, PurchBal03, PurchBal04, PurchBal05, PurchBal06, PurchBal07, PurchBal08, PurchBal09, PurchBal10, PurchBal11, PurchBal12, PurchBal13, (PurchBal01+PurchBal02+PurchBal03+PurchBal04+PurchBal05+PurchBal06+PurchBal07+PurchBal08+PurchBal09+PurchBal10+PurchBal11+PurchBal12+PurchBal13) As total_purchase, LastPurchBal01, LastPurchBal02, LastPurchBal03, LastPurchBal04, LastPurchBal05, LastPurchBal06, LastPurchBal07, LastPurchBal08, LastPurchBal09, LastPurchBal10, LastPurchBal11, LastPurchBal12, LastPurchBal13, (LastPurchBal01+LastPurchBal02+LastPurchBal03+LastPurchBal04+LastPurchBal05+LastPurchBal06+LastPurchBal07+LastPurchBal08+LastPurchBal09+LastPurchBal10+LastPurchBal11+LastPurchBal12+LastPurchBal13) As total_purchase_last, TaxCode, s.Category, c.sup_cat_description, Contact, s.Email, Telephone, Cellphone, Fax, TaxNumber, UserDefine1, UserDefine2, UserDefine3, UserDefine4, UserDefine5, Address1, Address2, Address3, Address4, Address5, Address6, Address7, Address8, Postal1, Postal2, Postal3, Postal4, Postal5, Postal6, Postal7, Postal8, CASE WHEN Blocked = 0 THEN 'False' ELSE Blocked END AS Blocked, CreditLimit, Balance, s.PayOut, Incl, accNumber, accName, accHolderID, bankName, accType, branchCode, accHolderRel, bankStatement, ckNum, payment_terms, early_payment_terms, s.store FROM tblsuppliers s JOIN tblsuppliercategories c ON s.Category=c.sup_cat_code JOIN tblmultistore m ON s.Store=m.code;",
            @"DROP VIEW IF EXISTS view_sales_by_cashier; CREATE VIEW view_sales_by_cashier AS SELECT t.CurrencySymbol, s.doc_number, s.doc_desc, s.sale_date, s.sale_time, ((s.total_incl-s.discount)*s.exchange_rate) As total_incl, (s.total_tax*s.exchange_rate) As total_tax, ((s.total_incl-s.total_tax-s.discount)*s.exchange_rate) As total_excl, s.customer, c.Description as customer_name, s.user_id, m.description As cashier_name, s.discount, s.store, CASE WHEN t.alias IS NULL OR t.alias = '' THEN t.description ELSE t.alias END As store_name, s.doc_type FROM tblsalesheader s LEFT JOIN tblusers m ON s.user_id=m.username JOIN tblmultistore t ON s.store=t.code JOIN tblcustomers c ON s.customer=c.code and c.store = s.store WHERE s.doc_type IN(1, 2, 7);",
            @"ALTER TABLE tblmultistore ADD COLUMN Info1 VARCHAR(100) NULL AFTER payout, ADD COLUMN Info2 VARCHAR(100) NULL AFTER Info1, ADD COLUMN Info3 VARCHAR(100) NULL AFTER Info2, ADD COLUMN Info4 VARCHAR(100) NULL AFTER Info3, ADD COLUMN Info5 VARCHAR(100) NULL AFTER Info4;",
            @"ALTER TABLE tblmultistore ADD COLUMN BankDetails VARCHAR(3000) NULL AFTER code_11,ADD COLUMN Message1 VARCHAR(3000) NULL AFTER BankDetails,ADD COLUMN Message2 VARCHAR(3000) NULL AFTER Message1,ADD COLUMN Message3 VARCHAR(3000) NULL AFTER Message2;",
            @"ALTER TABLE tblsalesheader ADD COLUMN weight_total DECIMAL(10,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE tblcustomers ADD COLUMN hide_credit_limit INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblreportheader (ID int NOT NULL AUTO_INCREMENT,doc_number varchar(20),till_num varchar(3),user_id int,shift_num int ,doc_type int,doc_desc varchar(20),sale_date date,sale_time time,total_incl decimal(10,2) DEFAULT '0.00',discount decimal(10,2) DEFAULT '0.00',total_tax decimal(10,2) DEFAULT '0.00',change_amnt decimal(10,2) DEFAULT '0.00',customer varchar(10),sales_code varchar(10),total_tender decimal(10,2) NOT NULL DEFAULT '0.00',cash decimal(10,2) DEFAULT '0.00',credit_card decimal(10,2) DEFAULT '0.00',debit_card decimal(10,2) DEFAULT '0.00',cheque decimal(10,2) DEFAULT '0.00',voucher decimal(10,2) DEFAULT '0.00',account decimal(10,2) DEFAULT '0.00',snap_scan decimal(10,2) DEFAULT '0.00',zapper decimal(10,2) DEFAULT '0.00',extra decimal(10,2) DEFAULT '0.00',offline_card decimal(10,2) DEFAULT '0.00',fnb_qr decimal(10,2) DEFAULT '0.00',round_variance decimal(10,2) DEFAULT '0.00',CC_detail varchar(500),DC_detail varchar(500),CQ_detail varchar(500),import_status int ,cashed_up int ,store varchar(3),delivery_1 varchar(100),delivery_2 varchar(100),delivery_3 varchar(100),delivery_4 varchar(100),delivery_5 varchar(100),contact_name varchar(100),customer_VAT_reg varchar(100),delivery_status int ,delivery_date datetime,total_cost decimal(10,2) DEFAULT '0.00',supplier_num varchar(15),reference_1 varchar(150),reference_2 varchar(150),printed int ,deliveryTel varchar(20),disc_per decimal(10,2) DEFAULT '0.00',excl_invoice int ,tax_code varchar(45),discount_per decimal(10,2) DEFAULT '0.00',eft decimal(19,2) DEFAULT '0.00',Over_Tendered decimal(19,2) DEFAULT '0.00',Paid int ,DI int ,crm int ,isSpecial tinyint ,gl_num varchar(45),on_hold int ,delivery_notes varchar(5000),invoice_used int ,weight_total decimal(10,2) DEFAULT '0.00',PRIMARY KEY (ID),UNIQUE KEY DocNumber_UNIQUE (doc_number));",
            @"CREATE TABLE IF NOT EXISTS tblreportlines (ID int NOT NULL AUTO_INCREMENT,  doc_number varchar(20),  item_code varchar(15),  description varchar(5000),  serialNumber varchar(100),  unit varchar(25),  quantity decimal(10,2) DEFAULT '0.00',  excl_price decimal(10,2) DEFAULT '0.00',  incl_price decimal(10,2) DEFAULT '0.00',  tax decimal(10,2) DEFAULT '0.00',  tax_per decimal(10,2) DEFAULT '0.00',  incl_line_total decimal(10,2) DEFAULT '0.00',  store varchar(3),  deposit decimal(10,2) DEFAULT '0.00',  total_incl_disc decimal(10,2) DEFAULT '0.00',  sale_date date,  deliver enum('Y','N') NOT NULL DEFAULT 'N',  cost_price decimal(10,2) DEFAULT '0.00',  tax_type int,  rep_code char(5),  doc_type varchar(20),  sale_time time,  customer varchar(100),  category varchar(200),  lot_item enum('Y','N') DEFAULT 'N',  period varchar(10),  type varchar(1) DEFAULT 'I',  net_mass decimal(10,2) DEFAULT '0.00',  status int DEFAULT '-1',  link int DEFAULT '1',  link_qty decimal(10,2) DEFAULT '0.00',  DI int ,  discount decimal(19,2) DEFAULT '0.00',  isSpecial tinyint ,  PRIMARY KEY (ID));",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN user_id user_id VARCHAR(100) NULL;",
            @"ALTER TABLE tblreportheader CHANGE COLUMN user_id user_id VARCHAR(100) NULL ;",
            @"ALTER TABLE tblcustomers ADD COLUMN reference VARCHAR(50) NULL;",
            @"ALTER TABLE tblledgertrn ADD COLUMN TaxReport INT NULL DEFAULT 0;",
            @"ALTER TABLE tblmultistore ADD COLUMN CurrencySymbol VARCHAR(10) NULL DEFAULT 'R';",
            @"CREATE TABLE IF NOT EXISTS tbltaxperiods (ID INT NOT NULL AUTO_INCREMENT, PeriodCode VARCHAR(45) NULL, StartDate DATE NULL, EndDate DATE NULL, Closed INT NULL DEFAULT 0, ClosedBy VARCHAR(100) NULL, PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_general_ledger_listing; CREATE VIEW view_general_ledger_listing AS SELECT CurrencySymbol,l.Number, l.Description As 'LedgerDescription', c.Code, l.Category, l.Blocked, c.Description, l.TaxType FROM tblledger l INNER JOIN tblentrytype c ON l.Category=c.Code JOIN tblparameters ORDER BY l.Category;",
            @"DROP VIEW IF EXISTS view_transaction_summary; CREATE VIEW view_transaction_summary AS SELECT store, m.CurrencySymbol, doc_type, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as storename, doc_number, till_num, doc_desc, sale_date, sale_time, (total_incl*exchange_rate) as total_incl, (total_tax*exchange_rate) as total_tax, (discount*exchange_rate) as discount, (cash*exchange_rate) as cash, (credit_card*exchange_rate) as credit_card, (debit_card*exchange_rate) as debit_card, (cheque*exchange_rate) as cheque, (voucher*exchange_rate) as voucher, (account*exchange_rate) as account, (zapper*exchange_rate) as zapper, (snap_scan*exchange_rate) as snap_scan, (extra*exchange_rate) as extra, (offline_card*exchange_rate) as offline_card, (fnb_qr*exchange_rate) as fnb_qr, (s.total_cost*exchange_rate) as total_cost, (((total_incl-total_tax)-s.total_cost)*exchange_rate) As gp_amnt, IF(round(((((total_incl-total_tax)-s.total_cost)*exchange_rate)/((total_incl-total_tax)*exchange_rate))*100,2) IS NULL, 0.00, round(((((total_incl-total_tax)-s.total_cost)*exchange_rate)/((total_incl-total_tax)*exchange_rate))*100,2)) As gp_per FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code WHERE doc_type IN (1, 2, 7);",
            @"DROP VIEW IF EXISTS view_VAT_report; CREATE VIEW view_VAT_report AS SELECT sale_date, doc_type, doc_desc, CONCAT(CASE WHEN customer IS NULL THEN '' ELSE customer END,'',CASE WHEN supplier_num IS NULL THEN '' ELSE supplier_num END) As Account, doc_number, total_incl, (total_incl-total_tax) as total_excl, total_tax, CASE WHEN doc_type IN(1, 11) THEN 'Output Tax' WHEN doc_type IN(2, 10) THEN 'Input Tax' END As category, CASE WHEN doc_type = 1 THEN 'Sales' WHEN doc_type = 2 THEN 'Sales Credits' WHEN doc_type = 10 THEN 'Purchases' WHEN doc_type = 11 THEN 'Purchases Credits' END As type, round((((total_incl-(total_incl-total_tax))/(total_incl-total_tax))*100), 1) As vat_per, upper(CONCAT(doc_desc, ' - ',CASE WHEN c.Description IS NULL THEN '' ELSE c.Description END, '', CASE WHEN s.Description IS NULL THEN '' ELSE s.Description END)) As Acc_name, x.tax_description, h.store FROM tblsalesheader h LEFT JOIN tblcustomers c ON h.customer=c.Code LEFT JOIN tblsuppliers s ON h.supplier_num=s.Code LEFT JOIN tbltaxtypes x ON h.tax_code=x.tax_code WHERE doc_type IN (1,2,10,11);",
            @"CREATE TABLE IF NOT EXISTS tblcountry (ID int NOT NULL AUTO_INCREMENT,  code varchar(5),  description varchar(100),  PRIMARY KEY (ID)) ;",
            @"ALTER TABLE tblsalesheader ADD COLUMN discount_per DECIMAL(10,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE tblsaleslines ADD COLUMN link INT NULL DEFAULT 1, ADD COLUMN link_qty DECIMAL(10,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE tbljournals ADD COLUMN UserID VARCHAR(45) NULL DEFAULT '1' AFTER DC;",
            @"DROP VIEW IF EXISTS view_cashbook_report; CREATE VIEW view_cashbook_report AS SELECT j.Date, j.Account, s.Description As SupplierName, l.Description As GLName, j.Reference, j.Description, j.Debit, j.Credit, j.Contra, j.Store, j.Type, j.GCS, j.UserID, u.username FROM tbljournals j JOIN tblusers u ON j.UserID=u.IDx LEFT JOIN tblsuppliers s ON j.Account=s.Code LEFT JOIN tblledger l ON j.Account=l.Number WHERE Type=1;",
            @"DROP VIEW IF EXISTS view_stock_count; CREATE VIEW view_stock_count AS SELECT s.item_code, i.barcode, i.description_1, s.category, c.description As category_name, '' As actual_qty FROM tblstocktakeerp s JOIN tblinventory i ON s.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.Code;",
            @"DROP VIEW IF EXISTS view_stock_count_supplier; CREATE VIEW view_stock_count_supplier AS SELECT s.item_code, i.barcode, i.description_1, s.category, c.description As category_name, '' As actual_qty, i.supplier, sx.description As supplier_name FROM tblstocktakeerp s JOIN tblinventory i ON s.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.Code JOIN tblsuppliers sx ON i.supplier=sx.Code;",
            @"DROP VIEW IF EXISTS view_stock_count_variance; CREATE VIEW view_stock_count_variance AS SELECT s.item_code, i.description_1 as item_name, s.actual_qty, s.date, s.time, s.store, CASE WHEN ms.alias IS NULL OR ms.alias = '' THEN ms.description ELSE ms.alias END as store_name, s.category, c.description as category_name, (qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01) As system_qty, (s.actual_qty-(qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01)) As count_variance, (m.cost_this_13*(s.actual_qty-(qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01))) As value, m.cost_this_13 As unit_cost FROM tblstocktakeerp s JOIN tblmultistoretrn m ON s.item_code=m.item_code AND s.store=m.store_code JOIN tblinventory i ON s.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.code JOIN tblmultistore ms ON s.store=ms.code WHERE s.actual_qty<>'' AND (s.actual_qty-(qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01))<>0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN Paid INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblmatch (ID INT NOT NULL AUTO_INCREMENT, customer VARCHAR(45) NULL,  doc_number VARCHAR(45) NULL,  amount_paid DECIMAL(10,2) NULL DEFAULT 0.00,  check_sel INT NULL DEFAULT 0,  PRIMARY KEY (ID));",
            @"ALTER TABLE tblmatch ADD COLUMN unpaid DECIMAL(10,2) NULL DEFAULT 0.00;",
            @"DROP VIEW IF EXISTS view_cash_movement; CREATE VIEW view_cash_movement AS SELECT t.Acc, g.Description As glname, s.Description As suppliername, c.Description As customername, l.Description As ledgername, t.Date, t.Reference, -t.Amount AS Amount , t.Description, t.LinkAcc, t.Tax, t.Store, t.GDC, CASE WHEN t.Amount > 0 THEN '' ELSE -t.Amount END AS Receipts, CASE WHEN t.Amount < 0 THEN '' ELSE t.Amount END AS Payments, CASE WHEN t.Amount < 0 THEN 'RECEIPTS' ELSE 'PAYMENTS' END AS PR FROM tblledgertrn t JOIN tblledger l ON t.LinkAcc=l.Number and t.Store=l.Store LEFT JOIN tblcustomers c ON t.Acc=c.Code and t.Store=c.Store LEFT JOIN tblsuppliers s ON t.Acc=s.Code and t.Store=s.Store LEFT JOIN tblledger g ON t.Acc=g.Number and t.Store=g.Store WHERE t.Type IN(300, 301);",
            @"ALTER TABLE tblledger  ADD COLUMN BudgetThis01 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER MainAccoutnNumber, ADD COLUMN BudgetThis02 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis01, ADD COLUMN BudgetThis03 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis02, ADD COLUMN BudgetThis04 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis03, ADD COLUMN BudgetThis05 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis04, ADD COLUMN BudgetThis06 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis05, ADD COLUMN BudgetThis07 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis06, ADD COLUMN BudgetThis08 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis07, ADD COLUMN BudgetThis09 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis08, ADD COLUMN BudgetThis10 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis09, ADD COLUMN BudgetThis11 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis10, ADD COLUMN BudgetThis12 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis11, ADD COLUMN BudgetThis13 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis12, ADD COLUMN BudgetLast01 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetThis13, ADD COLUMN BudgetLast02 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast01, ADD COLUMN BudgetLast03 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast02, ADD COLUMN BudgetLast04 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast03, ADD COLUMN BudgetLast05 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast04, ADD COLUMN BudgetLast06 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast05, ADD COLUMN BudgetLast07 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast06, ADD COLUMN BudgetLast08 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast07, ADD COLUMN BudgetLast09 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast08, ADD COLUMN BudgetLast10 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast09, ADD COLUMN BudgetLast11 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast10, ADD COLUMN BudgetLast12 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast11, ADD COLUMN BudgetLast13 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast12, ADD COLUMN BudgetNext01 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetLast13, ADD COLUMN BudgetNext02 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext01, ADD COLUMN BudgetNext03 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext02, ADD COLUMN BudgetNext04 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext03, ADD COLUMN BudgetNext05 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext04, ADD COLUMN BudgetNext06 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext05, ADD COLUMN BudgetNext07 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext06, ADD COLUMN BudgetNext08 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext07, ADD COLUMN BudgetNext09 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext08, ADD COLUMN BudgetNext10 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext09, ADD COLUMN BudgetNext11 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext10, ADD COLUMN BudgetNext12 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext11, ADD COLUMN BudgetNext13 DECIMAL(10,2) NULL DEFAULT 0.00 AFTER BudgetNext12;",
            @"DROP VIEW IF EXISTS view_gl_balances; CREATE VIEW view_gl_balances AS SELECT Number, Description, BalanceThis01, BalanceThis02, BalanceThis03, BalanceThis04, BalanceThis05, BalanceThis06, BalanceThis07, BalanceThis08, BalanceThis09, BalanceThis10, BalanceThis11, BalanceThis12, BalanceThis13, (BalanceThis01+BalanceThis02+BalanceThis03+BalanceThis04+BalanceThis05+BalanceThis06+BalanceThis07+BalanceThis08+BalanceThis09+BalanceThis10+BalanceThis11+BalanceThis12+BalanceThis13) As TotalBalanceThis, BalanceLast01, BalanceLast02, BalanceLast03, BalanceLast04, BalanceLast05, BalanceLast06, BalanceLast07, BalanceLast08, BalanceLast09, BalanceLast10, BalanceLast11, BalanceLast12, BalanceLast13, (BalanceLast01+BalanceLast02+BalanceLast03+BalanceLast04+BalanceLast05+BalanceLast06+BalanceLast07+BalanceLast08+BalanceLast09+BalanceLast10+BalanceLast11+BalanceLast12+BalanceLast13) As TotalBalanceLast, BudgetThis01, BudgetThis02, BudgetThis03, BudgetThis04, BudgetThis05, BudgetThis06, BudgetThis07, BudgetThis08, BudgetThis09, BudgetThis10, BudgetThis11, BudgetThis12, BudgetThis13, (BudgetThis01+BudgetThis02+BudgetThis03+BudgetThis04+BudgetThis05+BudgetThis06+BudgetThis07+BudgetThis08+BudgetThis09+BudgetThis10+BudgetThis11+BudgetThis12+BudgetThis13) As TotalThisBudget, BudgetLast01, BudgetLast02, BudgetLast03, BudgetLast04, BudgetLast05, BudgetLast06, BudgetLast07, BudgetLast08, BudgetLast09, BudgetLast10, BudgetLast11, BudgetLast12, BudgetLast13, (BudgetLast01+BudgetLast02+BudgetLast03+BudgetLast04+BudgetLast05+BudgetLast06+BudgetLast07+BudgetLast08+BudgetLast09+BudgetLast10+BudgetLast11+BudgetLast12+BudgetLast13) As TotalLastBudget, BudgetNext01, BudgetNext02, BudgetNext03, BudgetNext04, BudgetNext05, BudgetNext06, BudgetNext07, BudgetNext08, BudgetNext09, BudgetNext10, BudgetNext11, BudgetNext12, BudgetNext13, (BudgetNext01+BudgetNext02+BudgetNext03+BudgetNext04+BudgetNext05+BudgetNext06+BudgetNext07+BudgetNext08+BudgetNext09+BudgetNext10+BudgetNext11+BudgetNext12+BudgetNext13) As TotalNextBuget, PeriodDesc01This,PeriodDesc02This,PeriodDesc03This,PeriodDesc04This,PeriodDesc05This,PeriodDesc06This,PeriodDesc07This,PeriodDesc08This,PeriodDesc09This,PeriodDesc10This,PeriodDesc11This,PeriodDesc12This,PeriodDesc13This, PeriodStart01This, PeriodStart02This, PeriodStart03This, PeriodStart04This, PeriodStart05This, PeriodStart06This, PeriodStart07This, PeriodStart08This, PeriodStart09This, PeriodStart10This, PeriodStart11This, PeriodStart12This, PeriodStart13This FROM tblledger JOIN tblledgerparameters;",
            @"DROP VIEW IF EXISTS view_inventory_summary; CREATE VIEW view_inventory_summary AS SELECT st.CurrencySymbol, CASE WHEN st.alias IS NULL OR st.alias = '' THEN st.description ELSE st.alias END As store_name, m.store_code, m.item_code, i.description_1, m.last_purchase_amnt, m.last_purchase_date, m.last_sale_date, cost_this_01, cost_this_02, cost_this_03, cost_this_04, cost_this_05, cost_this_06, cost_this_07, cost_this_08, cost_this_09, cost_this_10, cost_this_11, cost_this_12, cost_this_13, (cost_this_01+cost_this_02+cost_this_03+cost_this_04+cost_this_05+cost_this_06+cost_this_07+cost_this_08+cost_this_09+cost_this_10+cost_this_11+cost_this_12+cost_this_13) As totalcost, qty_buy_this_01, qty_buy_this_02, qty_buy_this_03, qty_buy_this_04, qty_buy_this_05, qty_buy_this_06, qty_buy_this_07, qty_buy_this_08, qty_buy_this_09, qty_buy_this_10, qty_buy_this_11, qty_buy_this_12, qty_buy_this_13, (qty_buy_this_01+qty_buy_this_02+qty_buy_this_03+qty_buy_this_04+qty_buy_this_05+qty_buy_this_06+qty_buy_this_07+qty_buy_this_08+qty_buy_this_09+qty_buy_this_10+qty_buy_this_11+qty_buy_this_12+qty_buy_this_13) As totalbuy, qty_adjust_this_01, qty_adjust_this_02, qty_adjust_this_03, qty_adjust_this_04, qty_adjust_this_05, qty_adjust_this_06, qty_adjust_this_07, qty_adjust_this_08, qty_adjust_this_09, qty_adjust_this_10, qty_adjust_this_11, qty_adjust_this_12, qty_adjust_this_13, (qty_adjust_this_01+qty_adjust_this_02+qty_adjust_this_03+qty_adjust_this_04+qty_adjust_this_05+qty_adjust_this_06+qty_adjust_this_07+qty_adjust_this_08+qty_adjust_this_09+qty_adjust_this_10+qty_adjust_this_11+qty_adjust_this_12+qty_adjust_this_13) As totaladjust, qty_sell_this_01, qty_sell_this_02, qty_sell_this_03, qty_sell_this_04, qty_sell_this_05, qty_sell_this_06, qty_sell_this_07, qty_sell_this_08, qty_sell_this_09, qty_sell_this_10, qty_sell_this_11, qty_sell_this_12, qty_sell_this_13, (qty_sell_this_01+qty_sell_this_02+qty_sell_this_03+qty_sell_this_04+qty_sell_this_05+qty_sell_this_06+qty_sell_this_07+qty_sell_this_08+qty_sell_this_09+qty_sell_this_10+qty_sell_this_11+qty_sell_this_12+qty_sell_this_13) As totalselling, amnt_sell_this_01, amnt_sell_this_02, amnt_sell_this_03, amnt_sell_this_04, amnt_sell_this_05, amnt_sell_this_06, amnt_sell_this_07, amnt_sell_this_08, amnt_sell_this_09, amnt_sell_this_10, amnt_sell_this_11, amnt_sell_this_12, amnt_sell_this_13, (amnt_sell_this_01+amnt_sell_this_02+amnt_sell_this_03+amnt_sell_this_04+amnt_sell_this_05+amnt_sell_this_06+amnt_sell_this_07+amnt_sell_this_08+amnt_sell_this_09+amnt_sell_this_10+amnt_sell_this_11+amnt_sell_this_12+amnt_sell_this_13) As totalsellingamnt, PeriodDesc01This,PeriodDesc02This,PeriodDesc03This,PeriodDesc04This,PeriodDesc05This,PeriodDesc06This,PeriodDesc07This,PeriodDesc08This,PeriodDesc09This,PeriodDesc10This,PeriodDesc11This,PeriodDesc12This,PeriodDesc13This,(qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01) As onhand1,(qty_buy_this_02+qty_adjust_this_02-qty_sell_this_02) As onhand2,(qty_buy_this_03+qty_adjust_this_03-qty_sell_this_03) As onhand3,(qty_buy_this_04+qty_adjust_this_04-qty_sell_this_04) As onhand4,(qty_buy_this_05+qty_adjust_this_05-qty_sell_this_05) As onhand5,(qty_buy_this_06+qty_adjust_this_06-qty_sell_this_06) As onhand6,(qty_buy_this_07+qty_adjust_this_07-qty_sell_this_07) As onhand7,(qty_buy_this_08+qty_adjust_this_08-qty_sell_this_08) As onhand8,(qty_buy_this_09+qty_adjust_this_09-qty_sell_this_09) As onhand9,(qty_buy_this_10+qty_adjust_this_10-qty_sell_this_10) As onhand10,(qty_buy_this_11+qty_adjust_this_11-qty_sell_this_11) As onhand11,(qty_buy_this_12+qty_adjust_this_12-qty_sell_this_12) As onhand12,(qty_buy_this_13+qty_adjust_this_13-qty_sell_this_13) As onhand13, ((qty_buy_this_01+qty_adjust_this_01-qty_sell_this_01)+(qty_buy_this_02+qty_adjust_this_02-qty_sell_this_02)+(qty_buy_this_03+qty_adjust_this_03-qty_sell_this_03)+(qty_buy_this_04+qty_adjust_this_04-qty_sell_this_04)+(qty_buy_this_05+qty_adjust_this_05-qty_sell_this_05)+(qty_buy_this_06+qty_adjust_this_06-qty_sell_this_06)+(qty_buy_this_07+qty_adjust_this_07-qty_sell_this_07)+(qty_buy_this_08+qty_adjust_this_08-qty_sell_this_08)+(qty_buy_this_09+qty_adjust_this_09-qty_sell_this_09)+(qty_buy_this_10+qty_adjust_this_10-qty_sell_this_10)+(qty_buy_this_11+qty_adjust_this_11-qty_sell_this_11)+(qty_buy_this_12+qty_adjust_this_12-qty_sell_this_12)+(qty_buy_this_13+qty_adjust_this_13-qty_sell_this_13)) As totalonhand FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code JOIN tblmultistore st ON m.store_code=st.code JOIN tblledgerparameters;",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN eft eft DECIMAL(19,2) NULL DEFAULT 0.00 , CHANGE COLUMN Over_Tendered Over_Tendered DECIMAL(19,2) NULL DEFAULT 0.00 ;",
            @"DROP VIEW IF EXISTS view_inventory_sequence; CREATE VIEW view_inventory_sequence AS SELECT st.CurrencySymbol, s.doc_type, l.doc_number, s.sale_date, upper(s.doc_desc) As doc_desc, l.item_code, l.description, i.category_main, c.description as catename, l.quantity, l.excl_price, l.incl_price, l.incl_line_total, m.cost_this_13 As unit_cost, (m.cost_this_13*l.quantity) total_cost, s.store, CASE WHEN st.alias IS NULL OR st.alias = '' THEN st.description ELSE st.alias END as storename FROM tblsaleslines l JOIN tblsalesheader s ON l.doc_number=s.doc_number JOIN tblmultistoretrn m ON l.item_code=m.item_code AND m.store_code=s.store JOIN tblmultistore st ON s.store=st.code JOIN tblinventory i ON l.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.code WHERE s.doc_type IN (1,2,11,13);",
            @"ALTER TABLE tblsalesheader ADD COLUMN DI INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsaleslines ADD COLUMN DI INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN crm INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblmatchedinvoices (ID INT NOT NULL AUTO_INCREMENT, doc_number VARCHAR(45) NULL, amount_matched DECIMAL(10,2) NULL DEFAULT 0.00, PRIMARY KEY (ID));",
            @"ALTER TABLE tblledgertrn CHANGE COLUMN ReconFlag ReconFlag INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsuppliers ADD COLUMN open_item INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_supplier_listing; CREATE VIEW view_supplier_listing AS SELECT s.Code, s.Description, s.TaxCode, t.tax_description, t.tax_value, s.Category, c.sup_cat_description As sup_cat_description, s.Contact, s.Email, s.Telephone, s.Cellphone, s.Fax, s.TaxNumber, s.UserDefine1, s.UserDefine2, s.UserDefine3, s.UserDefine4, s.UserDefine5, s.Address1, s.Address2, s.Address3, s.Address4, s.Address5, s.Address6, s.Address7, s.Address8, s.Postal1, s.Postal2, s.Postal3, s.Postal4, s.Postal5, s.Postal6, s.Postal7, s.Postal8, CASE WHEN s.Blocked = 0 THEN 'False' ELSE 'True' END AS Blocked, s.CreditLimit, s.accNumber, s.accName, s.accHolderID, s.bankName, s.accType, s.branchCode, s.accHolderRel, s.bankStatement, s.ckNum, s.payment_terms, s.early_payment_terms, CASE WHEN s.open_item = 0 THEN 'Open Item' ELSE 'Balance Forward' END AS open_item FROM tblsuppliers s JOIN tblsuppliercategories c ON s.Category=c.sup_cat_code JOIN tbltaxtypes t ON s.TaxCode=t.tax_code;",
            @"DROP VIEW IF EXISTS view_out_supplier_doc; CREATE VIEW view_out_supplier_doc AS SELECT doc_number, sale_date, supplier_num, X.Description As supplier_name, reference_1, total_incl, doc_type, doc_desc, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name FROM tblsalesheader s JOIN tblsuppliers x ON s.supplier_num=x.code AND s.store = x.Store JOIN tblmultistore m ON s.store=m.code WHERE doc_type IN (13,12) AND DI=0;",
            @"DROP VIEW IF EXISTS view_out_supplier_by_supplier_item; CREATE VIEW view_out_supplier_by_supplier_item AS SELECT s.doc_number, s.sale_date, s.supplier_num, X.Description As supplier_name, reference_1, total_incl, s.doc_type, s.doc_desc, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name, l.item_code, l.description, l.unit, l.quantity, l.excl_price, l.incl_price, l.incl_line_total FROM tblsalesheader s JOIN tblsuppliers x ON s.supplier_num=x.code JOIN tblmultistore m ON s.store=m.code JOIN tblsaleslines l ON s.doc_number=l.doc_number WHERE s.doc_type IN (13, 12) AND s.DI=0;",
            @"DROP VIEW IF EXISTS view_returned_items; CREATE VIEW view_returned_items AS SELECT l.doc_number, l.item_code, l.description, quantity, (l.excl_price*l.exchange_rate_line) As excl_price, (l.incl_price*l.exchange_rate_line) As incl_price, (l.tax*l.exchange_rate_line) As tax, tax_per, (l.incl_line_total*l.exchange_rate_line) As incl_line_total, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name, l.sale_date, l.customer, c.Description As customer_name, l.category FROM tblsaleslines l JOIN tblcustomers c ON l.customer=c.Code and l.store = c.store JOIN tblmultistore m ON l.store=m.code WHERE l.doc_type IN (2);",
            @"DROP VIEW IF EXISTS view_detailed_transaction_audit_trail; CREATE VIEW view_detailed_transaction_audit_trail AS SELECT s.doc_number, s.till_num, s.user_id, u.username, s.shift_num, s.doc_type, upper(s.doc_desc) as doc_desc, s.sale_date, s.sale_time, (s.total_incl*s.exchange_rate) as total_incl, (s.discount*s.exchange_rate) as discount, (s.total_tax*s.exchange_rate) as total_tax, (s.change_amnt*s.exchange_rate) as change_amnt, s.customer, c.Description As customer_name, s.sales_code, ms.Description as sales_man_name, (s.total_tender*s.exchange_rate) as total_tender, (s.cash*s.exchange_rate) as cash, (s.credit_card*s.exchange_rate) as credit_card, (s.debit_card*s.exchange_rate) as debit_card, (s.cheque*s.exchange_rate) as cheque, (s.voucher*s.exchange_rate) as voucher, (s.account*s.exchange_rate) as account, (s.snap_scan*s.exchange_rate) as snap_scan, (s.zapper*s.exchange_rate) as zapper, (s.extra*s.exchange_rate) as extra, (s.offline_card*s.exchange_rate) as offline_card, (s.fnb_qr*s.exchange_rate) as fnb_qr, CASE WHEN s.cashed_up=0 THEN 'False' ELSE 'True' END AS cashed_up, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, (s.total_cost*s.exchange_rate) as total_cost, s.supplier_num, s.reference_1, s.reference_2, CASE WHEN s.printed=0 THEN 'False' ELSE 'True' END AS printed, s.deliveryTel, s.disc_per, s.excl_invoice, s.tax_code, s.discount_per, (s.eft*s.exchange_rate) as eft, s.Over_Tendered, l.item_code, l.description, l.quantity, (l.excl_price*l.exchange_rate_line) as excl_price, (l.incl_price*l.exchange_rate_line) as incl_price, (l.incl_line_total*l.exchange_rate_line) as incl_line_total, (l.tax*l.exchange_rate_line) as tax, l.tax_per FROM tblsalesheader s JOIN tblsaleslines l ON s.doc_number=l.doc_number JOIN tblusers u ON s.user_id=u.username JOIN tblmultistore m ON s.store=m.code JOIN tblcustomers c ON s.customer=c.code AND s.store=c.Store JOIN tblsalesman ms ON s.sales_code=ms.Code WHERE s.doc_type IN (1, 2, 3, 4) ORDER BY s.sale_date;",
            @"DROP VIEW IF EXISTS view_sales_exclusive_after_discount; CREATE VIEW view_sales_exclusive_after_discount AS SELECT s.sales_code, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, s.doc_type, upper(s.doc_desc) As doc_desc,s.sale_date, s.doc_number, s.customer, c.Description As 'CustomerName', (s.total_incl*s.exchange_rate) as total_incl, (s.total_tax*s.exchange_rate) as total_tax, (s.discount*s.exchange_rate) as discount, ((s.total_incl-s.total_tax-s.discount)*s.exchange_rate) As 'ExclusiveAfterDiscount' FROM tblsalesheader s JOIN tblcustomers c ON s.customer=c.Code and s.store = c.store JOIN tblmultistore m ON s.store=m.code WHERE s.doc_type IN (1, 2);",
            @"DROP VIEW IF EXISTS view_daily_turn_over_listing; CREATE VIEW view_daily_turn_over_listing AS SELECT COUNT(doc_number) As 'Number',doc_type, sale_date, SUM(s.total_incl) As 'Total',SUM(s.discount) As 'Discount', SUM(s.cash) - SUM(s.change_amnt) As 'Cash',  SUM(s.credit_card) As 'CreditCard', SUM(s.eft) As 'eft', SUM(s.cheque) As 'Cheque', SUM(s.voucher) As 'Voucher',  SUM(account) As 'Account', SUM(snap_scan) As snap_scan, SUM(zapper) As zapper, SUM(extra) As extra, SUM(offline_card) As offline_card, SUM(fnb_qr) As fnb_qr, SUM(total_tax) As 'Tax', SUM(s.total_incl) / COUNT(s.ID)  As 'AvrgSale', s.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As Description,  total_tender,CONCAT(DATE_FORMAT(s.sale_date, '%a'), ' ', DATE_FORMAT(s.sale_date, '%m'), ' ', YEAR(s.sale_date)) AS LongSaleDate, sum(((s.total_incl-s.total_tax)-s.total_cost)) As gp_amnt, round((((SUM(total_incl)-SUM(total_tax))-SUM(s.total_cost))/(SUM(total_incl)-SUM(total_tax)))*100,2) As gp_per, SUM(s.total_cost) as cost FROM tblsalesheader s  JOIN tblmultistore m  ON s.Store = m.Code  WHERE s.doc_type IN(1, 2)  GROUP BY s.store, s.sale_date  ORDER BY s.sale_date;",
            @"ALTER TABLE tblcashup ADD COLUMN status INT NULL DEFAULT 0 AFTER HeadCount;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN t1 INT NULL DEFAULT 0 AFTER status, ADD COLUMN t2 INT NULL DEFAULT 0 AFTER t1, ADD COLUMN t3 INT NULL DEFAULT 0 AFTER t2, ADD COLUMN t4 INT NULL DEFAULT 0 AFTER t3, ADD COLUMN t5 INT NULL DEFAULT 0 AFTER t4, ADD COLUMN t6 INT NULL DEFAULT 0 AFTER t5, ADD COLUMN t7 INT NULL DEFAULT 0 AFTER t6, ADD COLUMN t8 INT NULL DEFAULT 0 AFTER t7, ADD COLUMN t9 INT NULL DEFAULT 0 AFTER t8, ADD COLUMN t10 INT NULL DEFAULT 0 AFTER t9;",
            @"ALTER TABLE tblcustomers ADD COLUMN t1 INT NULL DEFAULT 0 AFTER PhysicalAddress08,ADD COLUMN t2 INT NULL DEFAULT 0 AFTER t1,ADD COLUMN t3 INT NULL DEFAULT 0 AFTER t2,ADD COLUMN t4 INT NULL DEFAULT 0 AFTER t3,ADD COLUMN t5 INT NULL DEFAULT 0 AFTER t4,ADD COLUMN t6 INT NULL DEFAULT 0 AFTER t5,ADD COLUMN t7 INT NULL DEFAULT 0 AFTER t6,ADD COLUMN t8 INT NULL DEFAULT 0 AFTER t7,ADD COLUMN t9 INT NULL DEFAULT 0 AFTER t8,ADD COLUMN t10 INT NULL DEFAULT 0 AFTER t9;",
            @"ALTER TABLE tblsuppliers ADD COLUMN t1 INT NULL DEFAULT 0 AFTER open_item,ADD COLUMN t2 INT NULL DEFAULT 0 AFTER t1,ADD COLUMN t3 INT NULL DEFAULT 0 AFTER t2,ADD COLUMN t4 INT NULL DEFAULT 0 AFTER t3,ADD COLUMN t5 INT NULL DEFAULT 0 AFTER t4,ADD COLUMN t6 INT NULL DEFAULT 0 AFTER t5,ADD COLUMN t7 INT NULL DEFAULT 0 AFTER t6,ADD COLUMN t8 INT NULL DEFAULT 0 AFTER t7,ADD COLUMN t9 INT NULL DEFAULT 0 AFTER t8,ADD COLUMN t10 INT NULL DEFAULT 0 AFTER t9;",
            @"ALTER TABLE tblusers ADD COLUMN t1 INT NULL DEFAULT 0 AFTER blocked,ADD COLUMN t2 INT NULL DEFAULT 0 AFTER t1,ADD COLUMN t3 INT NULL DEFAULT 0 AFTER t2,ADD COLUMN t4 INT NULL DEFAULT 0 AFTER t3,ADD COLUMN t5 INT NULL DEFAULT 0 AFTER t4,ADD COLUMN t6 INT NULL DEFAULT 0 AFTER t5,ADD COLUMN t7 INT NULL DEFAULT 0 AFTER t6,ADD COLUMN t8 INT NULL DEFAULT 0 AFTER t7,ADD COLUMN t9 INT NULL DEFAULT 0 AFTER t8,ADD COLUMN t10 INT NULL DEFAULT 0 AFTER t9;",
            @"ALTER TABLE tblusergroups ADD COLUMN t1 INT NULL DEFAULT 0 AFTER ERPZoomItem,ADD COLUMN t2 INT NULL DEFAULT 0 AFTER t1,ADD COLUMN t3 INT NULL DEFAULT 0 AFTER t2,ADD COLUMN t4 INT NULL DEFAULT 0 AFTER t3,ADD COLUMN t5 INT NULL DEFAULT 0 AFTER t4,ADD COLUMN t6 INT NULL DEFAULT 0 AFTER t5,ADD COLUMN t7 INT NULL DEFAULT 0 AFTER t6,ADD COLUMN t8 INT NULL DEFAULT 0 AFTER t7,ADD COLUMN t9 INT NULL DEFAULT 0 AFTER t8,ADD COLUMN t10 INT NULL DEFAULT 0 AFTER t9;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPParameters INT NULL DEFAULT 0 AFTER t10, ADD COLUMN ERPUserAccount INT NULL DEFAULT 0 AFTER ERPParameters, ADD COLUMN ERPUserGroups INT NULL DEFAULT 0 AFTER ERPUserAccount, ADD COLUMN ERPRunYearEnd INT NULL DEFAULT 0 AFTER ERPUserGroups, ADD COLUMN ERPImportPasteldb INT NULL DEFAULT 0 AFTER ERPRunYearEnd;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPCRM INT NULL DEFAULT 0 AFTER ERPImportPasteldb, ADD COLUMN ERPMarketing INT NULL DEFAULT 0 AFTER ERPCRM, ADD COLUMN ERPAirTime INT NULL DEFAULT 0 AFTER ERPMarketing, ADD COLUMN ERPKIP INT NULL DEFAULT 0 AFTER ERPAirTime, ADD COLUMN ERPOrderApp INT NULL DEFAULT 0 AFTER ERPKIP, ADD COLUMN ERPLogistics INT NULL DEFAULT 0 AFTER ERPOrderApp, ADD COLUMN ERPSupport INT NULL DEFAULT 0 AFTER ERPLogistics, ADD COLUMN ERPProudction INT NULL DEFAULT 0 AFTER ERPSupport, ADD COLUMN ERPAI INT NULL DEFAULT 0 AFTER ERPProudction, ADD COLUMN ERPPOS INT NULL DEFAULT 0 AFTER ERPAI;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPRestoreBackup INT NULL DEFAULT 0 AFTER ERPPOS;",
            @"ALTER TABLE tblcashup ADD COLUMN tillNum VARCHAR(3) NULL;",
            @"DROP VIEW IF EXISTS view_issue_float; CREATE VIEW view_issue_float AS SELECT c.IssueFloatDate, c.IssueFloatTime, c.CashupNum, c.FloatAmount, c.status, c.tillNum, p.CompanyName, p.Address1, p.Address2, p.Address3, p.Address4, p.Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5 FROM tblcashup c JOIN tblparameters p;",
            @"DROP VIEW IF EXISTS view_cashup_results; CREATE VIEW view_cashup_results AS SELECT p.CompanyName, p.Address1, p.Address2, p.Address3, p.Address4, p.Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5, p.com_logo, c.CashupNum, R5c AS c5c, R2c as c2c, R1c as c1c, R10c as c10c, R20c as c20c, R50c as c50c, c.R1, c.R2, c.R5, c.R10, c.R20, c.R50, c.R100, c.R200, c.R500, c.ReportedCash, c.CountedCash, c.CountedCard, c.CashShort, c.Float, c.OfflineCardCounted, c.CardTotal, c.ZapperTotal, c.OfflineCardTotal, c.ROATotal, c.QRTotal, c.ExtraTotal, c.SnapScanTotal, c.PayoutTotal, c.AccountTotal, c.VoidTotal, c.BankTransfers, c.RefundTotal, c.SafeDropTotal, c.TotalReported, c.VoucherSales, c.TotalCounted, c.BankTotal, c.TotalShort, c.Date, c.Cashier, c.HeadCount, c.status, c.tillNum, c.FloatAmount, c.IssueFloatDate, c.IssueFloatTime, c.Time, c.CountedEFT, c.CountedVoucher, c.CountedCheque, c.CountedSnapScan, c.CountedZapper, c.CountedExtra, c.CountedFNB, c.CountedPayouts, c.ChequeTotal, d.num_500, d.num_200, d.num_100, d.num_50, d.num_20, d.num_10, d.num_5, d.num_2, d.num_1, d.num_50c, d.num_20c, d.num_10c, d.num_5c, d.num_2c, d.num_1c, d.value_500, d.value_200, d.value_100, d.value_50, d.value_20, d.value_10, d.value_5, d.value_2, d.value_1, d.value_50c, d.value_20c, d.value_10c, d.value_5c, d.value_2c, d.value_1c, (value_500*R500) As vl_500, (value_200*R200) As vl_200, (value_100*R100) As vl_100, (value_50*R50) As vl_50, (value_20*R20) As vl_20, (value_10*R10) As vl_10, (value_5*R5) As vl_5, (value_2*R2) As vl_2, (value_1*R1) As vl_1, (value_50c*R50c) As vl_50c, (value_20c*R20c) As vl_20c, (value_10c*R10c) As vl_10c, (value_5c*R5c) As vl_5c, (value_2c*R2c) As vl_2c, (value_1c*R1c) As vl_1c FROM tblcashup c JOIN tblparameters p JOIN tbldenominators d WHERE c.status=1;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPEditStore INT NULL DEFAULT 0;",
            @"ALTER TABLE tblmultistore ADD COLUMN address_6 VARCHAR(100) NULL AFTER address_5, ADD COLUMN address_7 VARCHAR(100) NULL AFTER address_6, ADD COLUMN address_8 VARCHAR(100) NULL AFTER address_7, CHANGE COLUMN description description VARCHAR(500) NULL , CHANGE COLUMN address_1 address_1 VARCHAR(100) NULL , CHANGE COLUMN address_2 address_2 VARCHAR(100) NULL , CHANGE COLUMN address_3 address_3 VARCHAR(100) NULL , CHANGE COLUMN address_4 address_4 VARCHAR(100) NULL , CHANGE COLUMN address_5 address_5 VARCHAR(100) NULL , CHANGE COLUMN tel tel VARCHAR(45) NULL , CHANGE COLUMN cell cell VARCHAR(45) NULL , CHANGE COLUMN email email VARCHAR(500) NULL ;",
            @"ALTER TABLE tblsalesman ADD COLUMN TragetAmount01 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TragetAmount02 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TragetAmount03 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TragetAmount04 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TragetAmount05 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TargetPer1 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TargetPer2 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TargetPer3 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TargetPer4 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN TargetPer5 DECIMAL(10,2) NULL DEFAULT '0.00', ADD COLUMN Image LONGBLOB NULL;",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN reference_1 reference_1 VARCHAR(150) NULL , CHANGE COLUMN reference_2 reference_2 VARCHAR(150) NULL ;",
            @"ALTER TABLE tblparameters ADD COLUMN max_windows INT NULL DEFAULT 1 AFTER PayoutPrefix;",
            @"ALTER TABLE tblparameters ADD COLUMN def_color VARCHAR(500) NULL DEFAULT 'White' AFTER max_windows, ADD COLUMN alt_color VARCHAR(500) NULL DEFAULT 'LightGray' AFTER def_color;",
            @"CREATE TABLE IF NOT EXISTS tblbomheader (ID int NOT NULL AUTO_INCREMENT, code varchar(50), description varchar(500), description2 varchar(500), item_code varchar(45), price_1 decimal(10,2) DEFAULT '0.00', price_2 decimal(10,2) DEFAULT '0.00', price_3 decimal(10,2) DEFAULT '0.00', price_4 decimal(10,2) DEFAULT '0.00', price_5 decimal(10,2) DEFAULT '0.00', price_6 decimal(10,2) DEFAULT '0.00', price_7 decimal(10,2) DEFAULT '0.00', price_8 decimal(10,2) DEFAULT '0.00', price_9 decimal(10,2) DEFAULT '0.00', price_10 decimal(10,2) DEFAULT '0.00', blocked int , print_details int , lock_item int , update_price int , store varchar(3), labour_cost decimal(10,2) DEFAULT '0.00', direct_cost decimal(10,2) DEFAULT '0.00', other_cost decimal(10,2) DEFAULT '0.00', PRIMARY KEY (ID)); ",
            @"CREATE TABLE IF NOT EXISTS tblbomlines (ID INT NOT NULL AUTO_INCREMENT, bomcode VARCHAR(45) NULL, line_num INT NULL, store VARCHAR(3) NULL, item_code VARCHAR(45) NULL, qty DECIMAL(10,2) NULL DEFAULT 0.00, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbldescription (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(5) NULL, description VARCHAR(500) NULL, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblbarcodes (ID INT NOT NULL AUTO_INCREMENT, label_type VARCHAR(45) NULL, barcode VARCHAR(50) NULL, item_code VARCHAR(45) NULL, qty DECIMAL(10,2) NULL DEFAULT 0.00, price DECIMAL(10,2) NULL DEFAULT 0.00, print INT NULL DEFAULT 0, special INT NULL DEFAULT 0, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblbarcodeprint (ID INT NOT NULL AUTO_INCREMENT, barcode VARCHAR(45) NULL, itemcode VARCHAR(45) NULL, qty DECIMAL(10,2) NULL DEFAULT 1.00, price DECIMAL(10,2) NULL DEFAULT 0.00, PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_barcodes_print; CREATE VIEW view_barcodes_print AS SELECT CONCAT(b.barcode) As barcode, b.itemcode, b.barcode As barcode_num, i.description_1, b.qty, b.price FROM tblbarcodeprint b JOIN tblinventory i ON b.itemcode=i.item_code;",
            @"ALTER TABLE tblbarcodeprint ADD COLUMN type INT NULL DEFAULT '1' AFTER price;",
            @"ALTER TABLE tblbarcodeprint ADD COLUMN print_item INT NULL DEFAULT 1 AFTER type;",
            @"CREATE TABLE IF NOT EXISTS tbljournalentry (ID INT NOT NULL AUTO_INCREMENT, period VARCHAR(4) NULL, date DATE NULL, account VARCHAR(50) NULL, reference VARCHAR(500) NULL, description VARCHAR(500) NULL, debit DECIMAL(10,2) NULL DEFAULT 0.00, credit DECIMAL(10,2) NULL DEFAULT 0.00, contra_account VARCHAR(50) NULL, DC VARCHAR(45) NULL, type VARCHAR(45) NULL, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbljournalentryparameters (ID INT NOT NULL AUTO_INCREMENT, contra_acc VARCHAR(45) NULL, tax_process VARCHAR(45) NULL, defualt_tax_type VARCHAR(45) NULL, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbljournals_unallocated (ID int NOT NULL AUTO_INCREMENT,  DocNumber varchar(45), Period varchar(45), Date date, Account varchar(20), Reference varchar(200), Description varchar(100), Debit decimal(10, 2) DEFAULT '0.00', Credit decimal(10, 2) DEFAULT '0.00', Contra varchar(8), Store varchar(3), Type varchar(45), GCS varchar(1), QtyIn decimal(10, 2) DEFAULT '0.00', QtyOut decimal(10, 2) DEFAULT '0.00', PeriodQty decimal(10, 2) DEFAULT '0.00', Average decimal(10, 2) DEFAULT '0.00', UnitCost decimal(10, 2) DEFAULT '0.00', NewQty decimal(10, 2) DEFAULT '0.00', Value decimal(10, 2) DEFAULT '0.00', StoreTo varchar(3), Tax decimal(10, 2) DEFAULT '0.00', DC varchar(2), UserID varchar(45) DEFAULT '1', MainAccoutnNumber varchar(7), Matched tinyint , Matched_Amount decimal(10, 2) DEFAULT '0.00', MainAccountNumber varchar(7), PRIMARY KEY(ID));",
            @"ALTER TABLE `tbljournals_unallocated` ADD COLUMN `number_per` INT NULL;",
            @"ALTER TABLE tblledgerparameters ADD COLUMN vat_customers INT NULL DEFAULT 0 AFTER defualt_store_code, ADD COLUMN vat_suppliers INT NULL DEFAULT 0 AFTER vat_customers, ADD COLUMN vat_gl INT NULL DEFAULT 1 AFTER vat_suppliers;",
            @"ALTER TABLE tblparameters ADD COLUMN store_first INT NULL DEFAULT 0 AFTER alt_color;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPEditProcessDates INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPEditSellingPrice INT NULL DEFAULT 0 AFTER ERPEditProcessDates;",
            @"ALTER TABLE tblbomheader ADD COLUMN image LONGBLOB NULL;",
            @"ALTER TABLE tblinventory ADD COLUMN return_only INT NULL DEFAULT 0;",
            @"ALTER TABLE tblinventory ADD COLUMN commodity_item VARCHAR(100) NULL;",
            @"ALTER TABLE tblinventory ADD COLUMN commission_item INT NULL DEFAULT 0, ADD COLUMN weight_pos INT NULL DEFAULT 0, ADD COLUMN serial_item INT NULL DEFAULT 0, ADD COLUMN hide_lookup INT NULL DEFAULT 0, ADD COLUMN print_kitchen INT NULL DEFAULT 0, ADD COLUMN allow_fraction INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tbllots (ID int NOT NULL AUTO_INCREMENT,MainItem varchar(45),MainStore varchar(3),SubItem varchar(45),SubStore varchar(3),Units decimal(10,2) DEFAULT '1.00',PRIMARY KEY (ID));",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPAllTransactions INT NULL DEFAULT 0;",
            @"CREATE TABLE `tblreportcustomercategory` (`ID` INT NOT NULL AUTO_INCREMENT,`code` VARCHAR(100) NULL,`cat` VARCHAR(100) NULL,PRIMARY KEY (`ID`));",
            @"DROP VIEW IF EXISTS view_sales_by_customer;",
            @"CREATE 
            VIEW `view_sales_by_customer` AS
                SELECT 
                    `m`.`CurrencySymbol` AS `CurrencySymbol`,
                    `l`.`doc_number` AS `doc_number`,
                    `l`.`item_code` AS `item_code`,
                    `l`.`description` AS `description`,
                    `c`.`Category` AS `category_name`,
                    `x`.`cust_cat_description` AS `CustomerCategory`,
                    `l`.`unit` AS `unit`,
                    `l`.`quantity` AS `quantity`,
                    (`l`.`excl_price` * `l`.`exchange_rate_line`) AS `excl_price`,
                    (`l`.`incl_price` * `l`.`exchange_rate_line`) AS `incl_price`,
                    (`l`.`tax` * `l`.`exchange_rate_line`) AS `tax`,
                    `l`.`tax_per` AS `tax_per`,
                    (`l`.`incl_line_total` * `l`.`exchange_rate_line`) AS `incl_line_total`,
                    `l`.`store` AS `store`,
                    CASE WHEN m.alias IS NULL OR m.alias = '' THEN `m`.`description` ELSE m.alias END AS `store_name`,
                    `l`.`sale_date` AS `sale_date`,
                    `l`.`deliver` AS `deliver`,
                    (`l`.`cost_price` * `l`.`exchange_rate_line`) AS `cost_price`,
                    `l`.`tax_type` AS `tax_type`,
                    `l`.`doc_type` AS `doc_type`,
                    `l`.`sale_time` AS `sale_time`,
                    `l`.`customer` AS `customer`,
                    `c`.`Description` AS `customer_name`,
                    `l`.`category` AS `category`,
                    `l`.`lot_item` AS `lot_item`,
                    `l`.`period` AS `period`,
                    `l`.`type` AS `type`,
                    `l`.`net_mass` AS `net_mass`,
                    `l`.`discount` AS `discount`,
                    `l`.`isSpecial` AS `isSpecial`,
                    (CASE
                        WHEN (`l`.`doc_type` = 2) THEN -(((`l`.`cost_price` * `l`.`exchange_rate_line`) * `l`.`quantity`))
                        ELSE ((`l`.`cost_price` * `l`.`exchange_rate_line`) * `l`.`quantity`)
                    END) AS `total_cost`,
                    (((`l`.`incl_line_total` - `l`.`tax`) * `l`.`exchange_rate_line`) - (`l`.`quantity` * (CASE
                        WHEN ((`l`.`cost_price` * `l`.`exchange_rate_line`) < 0) THEN -((`l`.`cost_price` * `l`.`exchange_rate_line`))
                        ELSE (`l`.`cost_price` * `l`.`exchange_rate_line`)
                    END))) AS `gp_amnt`,
                    (((((`l`.`incl_line_total` - `l`.`tax`) * `l`.`exchange_rate_line`) - (`l`.`quantity` * (CASE
                        WHEN ((`l`.`cost_price` * `l`.`exchange_rate_line`) < 0) THEN -((`l`.`cost_price` * `l`.`exchange_rate_line`))
                        ELSE (`l`.`cost_price` * `l`.`exchange_rate_line`)
                    END))) / ((`l`.`incl_line_total` - `l`.`tax`) * `l`.`exchange_rate_line`)) * 100) AS `gp_percent1`,
                    (((((`l`.`excl_price` * `l`.`exchange_rate_line`) * (CASE
                        WHEN (`l`.`quantity` < 0) THEN -(`l`.`quantity`)
                        ELSE `l`.`quantity`
                    END)) - (`l`.`quantity` * (CASE
                        WHEN ((`l`.`cost_price` * `l`.`exchange_rate_line`) < 0) THEN -((`l`.`cost_price` * `l`.`exchange_rate_line`))
                        ELSE (`l`.`cost_price` * `l`.`exchange_rate_line`)
                    END))) / ((`l`.`excl_price` * `l`.`exchange_rate_line`) * (CASE
                        WHEN (`l`.`quantity` < 0) THEN -(`l`.`quantity`)
                        ELSE `l`.`quantity`
                    END))) * 100) AS `gp_percent`,
                    ((`l`.`incl_line_total` - `l`.`tax`) * `l`.`exchange_rate_line`) AS `total_selling`,
		            (c.Balance + c.Balance01 + c.Balance02 + c.Balance03 + c.Balance04 + c.Balance05 + c.Balance06 + c.Balance07 + c.Balance08 + c.Balance09 + c.Balance10
            + c.Balance11 + c.Balance12 + c.Balance13 + c.LastBal01 + c.LastBal02 + c.LastBal03 + c.LastBal04 + c.LastBal05 + c.LastBal06 + c.LastBal07 + c.LastBal08 + c.LastBal09 + c.LastBal10
             + c.LastBal11 + c.LastBal12) as Sales, c.CreditLimit
                FROM
                    (((`tblsaleslines` `l`
                    JOIN `tblcustomers` `c` ON (((`l`.`customer` = `c`.`Code`)
                        AND (`c`.`Store` = `l`.`store`))))
                    JOIN `tblmultistore` `m` ON ((`l`.`store` = `m`.`code`)))
                    JOIN `tblcustomercategories` `x` ON ((`c`.`Category` = `x`.`cust_cat_code`)))
                WHERE
                    ((`l`.`doc_type` IN (1 , 2, 7))
                        AND (`l`.`item_code` <> '.')
                        AND (`l`.`item_code` <> '\''))",
            @"ALTER TABLE tblledgertrn CHANGE COLUMN ProductCode ProductCode VARCHAR(100) NULL ;",
            @"ALTER TABLE tblgroups CHANGE COLUMN description description VARCHAR(100) NULL ;",
            @"ALTER TABLE tblledgertrn ADD COLUMN qty DECIMAL(19,2) NULL DEFAULT 0.00;",
            @"DROP VIEW IF EXISTS view_item_adjustment; CREATE VIEW view_item_adjustment AS SELECT l.ProductCode, l.Description, l.Reference, l.Date, l.store, CASE WHEN s.alias IS NULL OR s.alias = '' THEN s.description ELSE s.alias END as storename, l.qty, l.Amount, l.Type FROM tblledgertrn l JOIN tblmultistore s ON l.Store=s.code WHERE Type IN ('105B', '419', '105S', '420');",
            @"ALTER TABLE tblpendingpricechange  ADD COLUMN store VARCHAR(4) NULL AFTER select_check;",
            @"ALTER TABLE tblledger CHANGE COLUMN Description Description VARCHAR(500) NULL ;",
            @"ALTER TABLE tblparameters ADD COLUMN NegStockMan INT NULL DEFAULT 0;",
            @"ALTER TABLE tblledgerparameters ADD COLUMN _pay VARCHAR(1) NULL DEFAULT 'G' AFTER vat_gl, ADD COLUMN _rec VARCHAR(1) NULL DEFAULT 'G' AFTER _pay;",
            @"ALTER TABLE tblinventory ADD COLUMN scale_item INT NULL DEFAULT 0;",
            @"ALTER TABLE tblmultistore ADD COLUMN tax_invoice VARCHAR(10) NULL DEFAULT 'IN' AFTER email,ADD COLUMN credit_note VARCHAR(10) NULL DEFAULT 'CN' AFTER tax_invoice,ADD COLUMN quotation VARCHAR(10) NULL DEFAULT 'QN' AFTER credit_note,ADD COLUMN sales_order VARCHAR(10) NULL DEFAULT 'SO' AFTER quotation,ADD COLUMN purchase_order VARCHAR(10) NULL DEFAULT 'PO' AFTER sales_order,ADD COLUMN supplier_invoice VARCHAR(10) NULL DEFAULT 'SI' AFTER purchase_order,ADD COLUMN grn VARCHAR(10) NULL DEFAULT 'GN' AFTER supplier_invoice,ADD COLUMN returndebit VARCHAR(10) NULL DEFAULT 'RD' AFTER grn,ADD COLUMN payout VARCHAR(10) NULL DEFAULT 'PY' AFTER returndebit,CHANGE COLUMN address_6 address_6 VARCHAR(100) NULL ,CHANGE COLUMN address_7 address_7 VARCHAR(100) NULL ,CHANGE COLUMN address_8 address_8 VARCHAR(100) NULL ;",
            @"CREATE TABLE IF NOT EXISTS tblibt (ID int NOT NULL AUTO_INCREMENT,ItemCode varchar(50),Type int ,Qty decimal(10,2) DEFAULT '0.00',StoreFrom varchar(3),StoreTo varchar(3),Date date,UserID varchar(45),Ref varchar(45),Cost decimal(10,2) DEFAULT '0.00',PRIMARY KEY (ID));",
            @"ALTER TABLE tblcashup ADD COLUMN ShiftStatus INT NULL DEFAULT 0 AFTER ChequeTotal;",
            @"ALTER TABLE tblparameters ADD COLUMN branch_store INT NULL DEFAULT 0 AFTER NegStockMan;",
            @"ALTER TABLE tblstocktakeerp ADD COLUMN send INT NULL DEFAULT 0;",
            @"ALTER TABLE tblstocktakeerp ADD COLUMN reason_writeoff VARCHAR(2000) NULL AFTER send;",
            @"ALTER TABLE tblcashup ADD COLUMN store VARCHAR(45) NULL AFTER ShiftStatus;",
            @"ALTER TABLE tblsalesheader ADD COLUMN gl_num VARCHAR(45) NULL;",
            @"ALTER TABLE tblcashup ADD COLUMN TotalVariance DECIMAL(19,2) NULL DEFAULT 0 AFTER ShiftStatus;",
            @"ALTER TABLE tblparameters ADD COLUMN cashup_type VARCHAR(500) NULL DEFAULT 'Till Based Cashup' AFTER branch_store;",
            @"ALTER TABLE tblinventory ADD COLUMN open_item INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_payout_summary; CREATE VIEW view_payout_summary AS SELECT CONCAT(h.gl_num, '', h.supplier_num) As account_number, CASE WHEN h.supplier_num <> '' THEN 'SUPPLIER' ELSE 'GL ACCOUNT' END AS type, h.doc_number, h.till_num, h.user_id, u.username, h.doc_type, h.sale_date, h.sale_time, h.total_incl, h.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, h.supplier_num, s.Description As supplier_name, h.gl_num, l.Description As gl_name, h.reference_1, h.reference_2 FROM tblsalesheader h LEFT JOIN tblsuppliers s ON h.supplier_num=s.Code LEFT JOIN tblledger l ON h.gl_num=l.Number JOIN tblmultistore m ON h.Store=m.code JOIN tblusers u ON h.user_id=u.idx WHERE doc_type IN (5);",
            @"ALTER TABLE tblusergroups ADD COLUMN POSAllowNegativeStock INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_top_selling; CREATE VIEW view_top_selling AS SELECT (SalesBal01+SalesBal02+SalesBal03+SalesBal04+SalesBal05+SalesBal06+SalesBal07+SalesBal08+SalesBal09+SalesBal10+SalesBal11+SalesBal12+SalesBal13) As sales, Description FROM tblcustomers WHERE CashAccount=0 ORDER BY (SalesBal01+SalesBal02+SalesBal03+SalesBal04+SalesBal05+SalesBal06+SalesBal07+SalesBal08+SalesBal09+SalesBal10+SalesBal11+SalesBal12+SalesBal13) DESC;",
            @"DROP VIEW IF EXISTS view_top_selling_item; CREATE VIEW view_top_selling_item AS SELECT sum(amnt_sell_this_01+amnt_sell_this_02+amnt_sell_this_03+amnt_sell_this_04+amnt_sell_this_05+amnt_sell_this_06+amnt_sell_this_07+amnt_sell_this_08+amnt_sell_this_09+amnt_sell_this_10+amnt_sell_this_11+amnt_sell_this_12+amnt_sell_this_13) As sales, i.description_1 FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code group by m.item_code ORDER BY (amnt_sell_this_01+amnt_sell_this_02+amnt_sell_this_03+amnt_sell_this_04+amnt_sell_this_05+amnt_sell_this_06+amnt_sell_this_07+amnt_sell_this_08+amnt_sell_this_09+amnt_sell_this_10+amnt_sell_this_11+amnt_sell_this_12+amnt_sell_this_13) DESC;",
            @"DROP VIEW IF EXISTS view_sales_by_region; CREATE VIEW view_sales_by_region AS SELECT sum(m.amnt_sell_this_01+m.amnt_sell_this_02+m.amnt_sell_this_03+m.amnt_sell_this_04+m.amnt_sell_this_05+m.amnt_sell_this_06+m.amnt_sell_this_07+m.amnt_sell_this_08+m.amnt_sell_this_09+m.amnt_sell_this_10+m.amnt_sell_this_11+m.amnt_sell_this_12+m.amnt_sell_this_13) As sales, m.store_code, CASE WHEN s.alias IS NULL OR s.alias = '' THEN s.description ELSE s.alias END as store_name FROM tblmultistoretrn m JOIN tblmultistore s ON m.store_code=s.code GROUP BY m.store_code;",
            @"DROP VIEW IF EXISTS view_sales_cat_chart; CREATE VIEW view_sales_cat_chart AS SELECT item_code, description, SUM(excl_price * quantity) AS excl_total, SUM(incl_price * quantity) AS incl_total, category FROM tblsaleslines WHERE doc_type IN (1, 2) AND item_code <> '' GROUP BY category;",
            @"DROP VIEW IF EXISTS view_gross_profit_chart; CREATE VIEW view_gross_profit_chart AS SELECT Number, Description, -sum(BalanceThis01+BalanceThis02+BalanceThis03+BalanceThis04+BalanceThis05+BalanceThis06+BalanceThis07+BalanceThis08+BalanceThis09+BalanceThis10+BalanceThis11+BalanceThis12+BalanceThis13) As balance FROM tblledger WHERE Category IN ('I10', 'I15');",
            @"DROP VIEW IF EXISTS view_item_valuation_chart; CREATE VIEW view_item_valuation_chart AS SELECT m.item_code, i.description_1, (cost_this_04) As cost, ((qty_buy_this_04)+(qty_adjust_this_04)-(qty_sell_this_04)) As qty, (((qty_buy_this_04)+(qty_adjust_this_04)-(qty_sell_this_04))*(cost_this_04)) As value FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code;",
            @"CREATE TABLE IF NOT EXISTS tblchats (ID INT NOT NULL AUTO_INCREMENT, date DATE NULL, time TIME NULL, name VARCHAR(100) NULL, email VARCHAR(100) NULL, contact VARCHAR(100) NULL, query_details VARCHAR(5000) NULL, ip_address VARCHAR(100) NULL, PRIMARY KEY (ID));",
            @"ALTER TABLE tblchats ADD COLUMN support_num VARCHAR(100) NULL AFTER ip_address, ADD COLUMN `read` INT NULL AFTER support_num, ADD COLUMN resolved INT NULL AFTER `read`, ADD COLUMN resolved_by VARCHAR(100) NULL AFTER resolved, ADD COLUMN reference VARCHAR(500) NULL AFTER resolved_by;",
            @"ALTER TABLE tblparameters ADD COLUMN defult_vat VARCHAR(45) NULL AFTER cashup_type;",
            @"CREATE TABLE IF NOT EXISTS tblterms (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(3) NULL, discount DECIMAL(10,2) NULL DEFAULT 0.00, days INT NULL DEFAULT 0, timing INT NULL DEFAULT 0, PRIMARY KEY (ID));",
            @"ALTER TABLE tblvoids ADD COLUMN status INT NULL DEFAULT 0 AFTER cashed_up, ADD COLUMN ID INT NOT NULL AUTO_INCREMENT AFTER status, ADD PRIMARY KEY (ID);;",
            @"ALTER TABLE tblvoids ADD COLUMN ID INT NOT NULL AUTO_INCREMENT AFTER cashed_up, ADD PRIMARY KEY (ID);",
            @"ALTER TABLE tblvoids ADD COLUMN store VARCHAR(3) NULL AFTER cashed_up;",
            @"ALTER TABLE tblvoids ADD COLUMN till_num VARCHAR(3) NULL AFTER store;",
            @"DROP VIEW IF EXISTS view_void_items; CREATE VIEW view_void_items AS SELECT v.saleNr, v.stockcode, v.description, v.qty, v.incl_selling, v.line_total, v.timestamp, v.username, v.overrideName, v.store, CASE WHEN s.alias IS NULL OR s.alias = '' THEN s.description ELSE s.alias END as store_name, v.till_num  FROM tblvoids v JOIN tblmultistore s ON v.store=s.code;",
            @"ALTER TABLE tblparameters ADD COLUMN approve_first INT NULL DEFAULT 0 AFTER defult_vat;",
            @"ALTER TABLE tblinventory ADD COLUMN approved INT NULL DEFAULT 0 AFTER open_item;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPProcurementManagement INT NULL DEFAULT 0 AFTER POSAllowNegativeStock;",
            @"ALTER TABLE tblcustomers ADD COLUMN approved INT NULL DEFAULT 0 AFTER t10;",
            @"ALTER TABLE tblsuppliers ADD COLUMN approved INT NULL DEFAULT 0 AFTER Status;",
            @"ALTER TABLE tblledger ADD COLUMN approved INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN on_hold INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPRemoveOnHold INT NULL DEFAULT 0;",
            @"ALTER TABLE tblinventory ADD COLUMN delivery_item INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN delivery_notes VARCHAR(5000) NULL;",
            @"ALTER TABLE tblusers ADD COLUMN description VARCHAR(100) NULL;",
            @"CREATE TABLE IF NOT EXISTS tblproductattributes (  ID INT NOT NULL AUTO_INCREMENT,  item_code VARCHAR(100) NULL,  description VARCHAR(100) NULL,  PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_delivery_note; CREATE VIEW view_delivery_note AS SELECT p.com_logo, p.CompanyName, p.Address1, p.Address2, p.Address3, p.Address4, p.Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5, l.item_code, l.Description, l.quantity, l.net_mass, s.user_id, u.description As username, s.doc_number, s.sale_date, s.sale_time, s.customer, c.Description As customer_name, s.delivery_date, s.delivery_status As status, CASE WHEN s.delivery_status=1 THEN 'Delivery' ELSE 'Collection' END AS delivery_status, s.doc_type, doc_desc, s.delivery_notes FROM tblsalesheader s JOIN tblcustomers c ON s.customer=c.Code JOIN tblsaleslines l ON s.doc_number=l.doc_number JOIN tblusers u ON s.user_id=u.idx JOIN tblparameters p WHERE s.doc_type IN (1) AND s.delivery_status = 1 AND l.deliver='Y';",
            @"CREATE TABLE IF NOT EXISTS tblproduct (uid int(11) NOT NULL AUTO_INCREMENT, cycleTime varchar(255) NOT NULL, targetTime varchar(255) NOT NULL, name varchar(255) NOT NULL, weight varchar(255) NOT NULL, volume varchar(255) NOT NULL, photoURL varchar(255) NOT NULL, code varchar(255) NOT NULL, coolTime varchar(255) NOT NULL, chargingTime varchar(255) NOT NULL, cavity varchar(255) NOT NULL, configuration varchar(255) NOT NULL, configQTY varchar(255) NOT NULL, palletQty varchar(255) NOT NULL, testMachine varchar(255) NOT NULL, masterBatch varchar(255) NOT NULL, active varchar(255) NOT NULL, creationDate varchar(255) NOT NULL, color varchar(255) NOT NULL, PRIMARY KEY (uid) ) ENGINE=InnoDB AUTO_INCREMENT=39  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"ALTER TABLE tblparameters ADD COLUMN activate_back_orders INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPBankRecon INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tbllaybyeparms (ID int NOT NULL AUTO_INCREMENT, Uselaybye INT DEFAULT 0, CustCat varchar(10) DEFAULT '001', DefDepPerc decimal(10,2) DEFAULT '10.00', DefMonths int DEFAULT '3', ChargeFee  decimal(10,2) DEFAULT '0.00', FeeMethod int DEFAULT '1', FeeAmt decimal(10,2) DEFAULT '0.00', FeePerc decimal(10,2) DEFAULT '0.00', MinimumFee decimal(10,2) DEFAULT '0.00', MaximumFee decimal(10,2) DEFAULT '0.00', CustPref varchar(3) DEFAULT 'L', DueDateMethod tinyint DEFAULT '30', DueDateDay tinyint DEFAULT '25', FeeAccount varchar(7) DEFAULT '9800000', ForcePriceList varchar(7) DEFAULT '001', Num int DEFAULT '10000', CusCode int DEFAULT '10000', Store varchar(3) DEFAULT '001', LaybyePrefix varchar(5) DEFAULT 'LB', PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbllaybyecontracts (ID int NOT NULL AUTO_INCREMENT, Number varchar(100), Store varchar(3), Description varchar(40), Customer varchar(15), SalesCode varchar(5), MonthOrWeek varchar(1) DEFAULT 'M', StartDate date, StartTime time, Months int, ExpectedEndDate date, SaleTotal decimal(10,2) DEFAULT '0.00', TotalTax decimal(10,2) DEFAULT '0.00', DepositPerc decimal(10,2) DEFAULT '0.00', DepositAmt decimal(10,2) DEFAULT '0.00', Installment decimal(10,2) DEFAULT '0.00', BalanceDue decimal(10,2) DEFAULT '0.00', TotalPaid decimal(10,2) DEFAULT '0.00', LastPaymentNumber int, FullyPaid int , Cancelled int , Invoiced int , CancelDate date, importStatus int , PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbllaybyelines (ID int NOT NULL AUTO_INCREMENT, ContractID varchar(100), ItemCode varchar(15), Description varchar(40), SerialNumber varchar(30), Unit varchar(5), Quantity decimal(10,2) DEFAULT '0.00', ExclPrice decimal(10,2) DEFAULT '0.00', InclPrice decimal(10,2) DEFAULT '0.00', Tax decimal(10,2) DEFAULT '0.00', TaxPerc decimal(10,2) DEFAULT '0.00', ExcllLineTotal decimal(10,2) DEFAULT '0.00', InclLineTotal decimal(10,2) DEFAULT '0.00', LotCode varchar(15), BaseUnits decimal(10,2) DEFAULT '0.00', Warranty varchar(5), Store varchar(3), Deposit decimal(10,2) DEFAULT '0.00', TotInclDisc decimal(10,2) DEFAULT '0.00', RepCode char(5), PRIMARY KEY (ID)); ",
            @"CREATE TABLE IF NOT EXISTS tbllaybyebtrans ( ID int NOT NULL AUTO_INCREMENT, ContractID varchar(100), PaymentNumber int, DueBy date, Installment decimal(10,2) DEFAULT '0.00', DatePaid date, AmountPaid decimal(10,2) DEFAULT '0.00', PrintNow int DEFAULT 0, TrnType char(1), Store char(3), PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tbllaybyeconditions (ID int NOT NULL AUTO_INCREMENT, LaybyeCondition1 varchar(254), LaybyeCondition2 varchar(254), LaybyeCondition3 varchar(254), LaybyeCondition4 varchar(254), LaybyeCondition5 varchar(254), LaybyeCondition6 varchar(254), LaybyeCondition7 varchar(254), LaybyeCondition8 varchar(254), LaybyeCondition9 varchar(254), LaybyeCondition10 varchar(254), PRIMARY KEY (ID));",
            @"ALTER TABLE tbllaybyeparms CHANGE COLUMN CustCat CustCat VARCHAR(10) NULL DEFAULT '001';",
            @"ALTER TABLE tbllaybyeparms CHANGE COLUMN ForcePriceList ForcePriceList VARCHAR(7) NULL DEFAULT '001';",
            @"ALTER TABLE tbllaybyeparms ADD COLUMN LaybyePrefix VARCHAR(5) NULL DEFAULT 'LB' AFTER Store;",
            @"ALTER TABLE tbllaybyeparms CHANGE COLUMN FeeAccount FeeAccount VARCHAR(7) NULL DEFAULT '9800000' ;",
            @"CREATE TABLE IF NOT EXISTS tblloyaltypoints (ID INT NOT NULL AUTO_INCREMENT, UseLoyalty INT NULL DEFAULT 0, CardPrefix VARCHAR(45) NULL DEFAULT 'LP', DebtorCodeStart DECIMAL(10,2) NULL DEFAULT 0.00, DebtorCodeLength DECIMAL(10,2) NULL DEFAULT 0.00, Threshold DECIMAL(10,2) NULL DEFAULT 0.00, PointsRewards DECIMAL(10,2) NULL DEFAULT 0.00, DebtorCategory VARCHAR(45) NULL DEFAULT '001', PRIMARY KEY (ID));",
            @"ALTER TABLE tblloyaltypoints ADD COLUMN DebtorCategory VARCHAR(45) NULL;",
            @"CREATE TABLE IF NOT EXISTS tbljobtitles (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(10) NULL, description VARCHAR(500) NULL, PRIMARY KEY (ID));",
            @"ALTER TABLE tblcustomers ADD COLUMN job_tile VARCHAR(10) NULL;",
            @"ALTER TABLE tblcustomers ADD COLUMN Address09 VARCHAR(45) NULL AFTER Address08, ADD COLUMN PhysicalAddress9 VARCHAR(100) NULL AFTER PhysicalAddress8, CHANGE COLUMN PhysicalAddress5 PhysicalAddress5 VARCHAR(100) NULL , CHANGE COLUMN PhysicalAddress6 PhysicalAddress6 VARCHAR(100) NULL , CHANGE COLUMN PhysicalAddress7 PhysicalAddress7 VARCHAR(100) NULL , CHANGE COLUMN PhysicalAddress8 PhysicalAddress8 VARCHAR(100) NULL ;",
            @"ALTER TABLE tblcustomers ADD COLUMN birth_day DATE NULL DEFAULT '2000-01-01' AFTER job_tile;",
            @"ALTER TABLE tblsuppliers ADD COLUMN Address9 VARCHAR(45) NULL AFTER Address8, ADD COLUMN Postal9 VARCHAR(45) NULL AFTER Postal8;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPBulkEdit INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblitemprocess (ID int NOT NULL AUTO_INCREMENT, ItemCode varchar(20), Checked int DEFAULT '1', Description varchar(150), Category varchar(3), Barcode varchar(45), Blocked int , Physical int , UnitSize varchar(20), SalesTax varchar(3), PurchaseTax varchar(3), SellIncl01 decimal(10, 2) DEFAULT '0.00', SellIncl02 decimal(10, 2) DEFAULT '0.00', SellIncl03 decimal(10, 2) DEFAULT '0.00', SellIncl04 decimal(10, 2) DEFAULT '0.00', SellIncl05 decimal(10, 2) DEFAULT '0.00', SellInclSP decimal(10, 2) DEFAULT '0.00', LastPurch decimal(10, 2) DEFAULT '0.00', ReorderMax decimal(10, 2) DEFAULT '0.00', ReorderMin decimal(10, 2) DEFAULT '0.00', PRIMARY KEY(ID));",
            @"ALTER TABLE tblledgertrn ADD COLUMN POSReference VARCHAR(100) NULL AFTER qty;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPProforma INT NULL DEFAULT 0 AFTER ERPBulkEdit;",
            @"ALTER TABLE tblparameters ADD COLUMN change_pop_up INT NULL DEFAULT 0;",
            @"ALTER TABLE tblparameters ADD COLUMN show_item_code INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN invoice_used INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN POSCreditNote INT NULL DEFAULT 0 AFTER ERPProforma;",
            @"ALTER TABLE tblusergroups ADD COLUMN POSReprintInvoice INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN POSCopyInvoice INT NULL DEFAULT 0;",
            @"ALTER TABLE tmpsale ADD COLUMN customer VARCHAR(45) NULL;",
            @"ALTER TABLE tblparameters ADD COLUMN other_pos INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblshortkeys (ID int NOT NULL AUTO_INCREMENT,Idx int,Code varchar(15),Description varchar(100),LotItemCode varchar(15),Quantity decimal(10,2) DEFAULT '0.00',BackColor varchar(15),DisplayGroupId int,CallGroupId int,Store varchar(3),PRIMARY KEY (ID));",
            @"ALTER TABLE tblparameters ADD COLUMN show_plu INT NULL DEFAULT 0;",
            @"ALTER TABLE tblparameters ADD COLUMN show_plu INT NULL DEFAULT 0 AFTER other_pos;",
            @"DROP VIEW IF EXISTS view_stock_on_hand; CREATE VIEW view_stock_on_hand AS SELECT i.item_code, i.description_1, i.description_2, i.category_main, CASE WHEN i.physical_item=0 THEN 0 ELSE ((opening_qty+qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12+qty_buy_this_13+qty_buy_last)+(qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13+qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13+qty_sell_last)) END As 'ActualQty', c.description as cat_name, i.barcode, i.unit_size, CASE WHEN i.blocked=0 THEN 'False' ELSE 'True' END As blocked, selling_excl_1, m.selling_incl_1, m.cost_this_13, (m.selling_excl_1-m.cost_this_13) As GP1, ((m.selling_excl_1-m.cost_this_13)*100) As GPP1, m.store_code, CASE WHEN st.alias IS NULL OR st.alias = '' THEN st.description ELSE st.alias END as storename FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.Code JOIN tblmultistore st ON m.store_code=st.code;",
            @"DROP VIEW IF EXISTS view_stock_on_hand_detailed; CREATE VIEW view_stock_on_hand_detailed AS with `unpostedagg` as (select `tblunposted`.`item_code` AS `item_code`,`tblunposted`.`store_code` AS `store_code`,sum(coalesce(`tblunposted`.`sales_order`,0)) AS `sales_order`,sum(coalesce(`tblunposted`.`batch_qty`,0)) AS `batch_qty`,sum(coalesce(`tblunposted`.`purch_order`,0)) AS `purch_order` from `tblunposted` group by `tblunposted`.`item_code`,`tblunposted`.`store_code`), `basecalc` as (select `m`.`store_code` AS `store_code`,`m`.`item_code` AS `item_code`,(((((((((((((((((((((((((((((`m`.`opening_qty` + `m`.`qty_buy_this_01`) + `m`.`qty_buy_this_02`) + `m`.`qty_buy_this_03`) + `m`.`qty_buy_this_04`) + `m`.`qty_buy_this_05`) + `m`.`qty_buy_this_06`) + `m`.`qty_buy_this_07`) + `m`.`qty_buy_this_08`) + `m`.`qty_buy_this_09`) + `m`.`qty_buy_this_10`) + `m`.`qty_buy_this_11`) + `m`.`qty_buy_this_12`) + `m`.`qty_buy_this_13`) + `m`.`qty_buy_last`) + `m`.`qty_adjust_this_01`) + `m`.`qty_adjust_this_02`) + `m`.`qty_adjust_this_03`) + `m`.`qty_adjust_this_04`) + `m`.`qty_adjust_this_05`) + `m`.`qty_adjust_this_06`) + `m`.`qty_adjust_this_07`) + `m`.`qty_adjust_this_08`) + `m`.`qty_adjust_this_09`) + `m`.`qty_adjust_this_10`) + `m`.`qty_adjust_this_11`) + `m`.`qty_adjust_this_12`) + `m`.`qty_adjust_this_13`) + `m`.`qty_adjust_last`) - (((((((((((((`m`.`qty_sell_this_01` + `m`.`qty_sell_this_02`) + `m`.`qty_sell_this_03`) + `m`.`qty_sell_this_04`) + `m`.`qty_sell_this_05`) + `m`.`qty_sell_this_06`) + `m`.`qty_sell_this_07`) + `m`.`qty_sell_this_08`) + `m`.`qty_sell_this_09`) + `m`.`qty_sell_this_10`) + `m`.`qty_sell_this_11`) + `m`.`qty_sell_this_12`) + `m`.`qty_sell_this_13`) + `m`.`qty_sell_last`)) AS `base_calc` from `tblmultistoretrn` `m`) select `m`.`store_code` AS `store_code`,(case when ((`go`.`alias` is null) or (`go`.`alias` = '')) then `go`.`description` else `go`.`alias` end) AS `store_name`,`i`.`category_main` AS `category_main`,`cc`.`description` AS `category_name`,`i`.`barcode` AS `barcode`,`i`.`blocked` AS `blocked`,`m`.`item_code` AS `ItemCode`,`i`.`description_1` AS `Description`,`i`.`unit_size` AS `UnitSize`,(case when (`i`.`physical_item` = 0) then 0.00 else (`b`.`base_calc` + coalesce(`u`.`batch_qty`,0)) end) AS `QuantityOnHand`,(case when (`i`.`physical_item` = 0) then 0.00 else `b`.`base_calc` end) AS `AvailableQuantity`,(case when (`i`.`physical_item` = 0) then 0.00 else ((`b`.`base_calc` + coalesce(`u`.`batch_qty`,0)) + coalesce(`u`.`sales_order`,0)) end) AS `Balance`,coalesce(`u`.`sales_order`,0) AS `QuantitySalesOrder`,coalesce(`u`.`batch_qty`,0) AS `QuantityUnposted`,coalesce(`u`.`purch_order`,0) AS `QuantityPO`,`i`.`supplier` AS `supplier_code`,`sv`.`Description` AS `supplier_name` from ((((((`tblmultistoretrn` `m` join `tblinventory` `i` on((`m`.`item_code` = `i`.`item_code`))) join `tblmultistore` `go` on((`m`.`store_code` = `go`.`code`))) join `tblinventorycategory` `cc` on((`i`.`category_main` = `cc`.`code`))) left join `tblsuppliers` `sv` on(((`i`.`supplier` = `sv`.`Code`) and (`go`.`code` = `sv`.`Store`)))) left join `unpostedagg` `u` on(((`m`.`item_code` = `u`.`item_code`) and (`m`.`store_code` = `u`.`store_code`)))) join `basecalc` `b` on(((`m`.`item_code` = `b`.`item_code`) and (`m`.`store_code` = `b`.`store_code`))));",
            @"ALTER TABLE tblmultistore ADD COLUMN code_1 INT NULL DEFAULT 0 AFTER Info5,ADD COLUMN code_2 INT NULL DEFAULT 0 AFTER code_1,ADD COLUMN code_3 INT NULL DEFAULT 0 AFTER code_2,ADD COLUMN code_4 INT NULL DEFAULT 0 AFTER code_3,ADD COLUMN code_5 INT NULL DEFAULT 0 AFTER code_4,ADD COLUMN code_6 INT NULL DEFAULT 0 AFTER code_5,ADD COLUMN code_7 INT NULL DEFAULT 0 AFTER code_6,ADD COLUMN code_8 INT NULL DEFAULT 0 AFTER code_7,ADD COLUMN code_9 INT NULL DEFAULT 0 AFTER code_8,ADD COLUMN code_10 INT NULL DEFAULT 0 AFTER code_9,ADD COLUMN code_11 INT NULL DEFAULT 0 AFTER code_10;",
            @"DROP VIEW IF EXISTS view_stock_price; CREATE VIEW view_stock_price AS SELECT m.item_code, i.description_1, i.category_main, c.description As category_name, m.store_code, m.selling_incl_1, m.selling_incl_2, m.selling_incl_3, m.selling_incl_4, m.selling_incl_5, m.selling_incl_6, m.selling_incl_7, m.selling_incl_8, m.selling_incl_9, m.selling_incl_10, m.special_price_incl FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.code;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPAllCustomers INT NULL DEFAULT 0;",
            @"ALTER TABLE tblparameters ADD COLUMN PrintDeliveryNote INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_credit_balance_customer; CREATE VIEW view_credit_balance_customer AS SELECT m.CurrencySymbol, c.Code, c.Description, c.Category, cust_cat_description, c.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, (Balance01+Balance02+Balance03+Balance04+Balance05+Balance06+Balance07+Balance08+Balance09+Balance10+Balance11+Balance12+Balance13+LastBal01+LastBal02+LastBal03+LastBal04+LastBal05+LastBal06+LastBal07+LastBal08+LastBal09+LastBal10+LastBal11+LastBal12+LastBal13) As Balance, (SalesBal01+SalesBal02+SalesBal03+SalesBal04+SalesBal05+SalesBal06+SalesBal07+SalesBal08+SalesBal09+SalesBal10+SalesBal11+SalesBal12+SalesBal13+LastSalesBal01+LastSalesBal02+LastSalesBal03+LastSalesBal04+LastSalesBal05+LastSalesBal06+LastSalesBal07+LastSalesBal08+LastSalesBal09+LastSalesBal10+LastSalesBal11+LastSalesBal12+LastSalesBal13) As Sales, Creditlimit, (CreditLimit-(SalesBal01+SalesBal02+SalesBal03+SalesBal04+SalesBal05+SalesBal06+SalesBal07+SalesBal08+SalesBal09+SalesBal10+SalesBal11+SalesBal12+SalesBal13+LastSalesBal01+LastSalesBal02+LastSalesBal03+LastSalesBal04+LastSalesBal05+LastSalesBal06+LastSalesBal07+LastSalesBal08+LastSalesBal09+LastSalesBal10+LastSalesBal11+LastSalesBal12+LastSalesBal13)) As CreditBalance FROM tblcustomers c JOIN tblcustomercategories x ON c.Category=x.cust_cat_code JOIN tblmultistore m ON c.Store=m.code;",
            @"ALTER TABLE tblsalesheader ADD COLUMN approved INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader ADD COLUMN ho_sales INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_slow_moving_items; CREATE VIEW view_slow_moving_items AS SELECT m.item_code, i.description_1, i.category_main, c.description As item_category_name, CASE WHEN i.physical_item=0 THEN 0.00 ELSE ((opening_qty+qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12+qty_buy_this_13+qty_buy_last)+(qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13+qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13+qty_sell_last)) END As 'ActualQty', store_code, CASE WHEN s.alias IS NULL OR s.alias = '' THEN s.description ELSE s.alias END As store_name, last_purchase_date, last_sale_date, selling_incl_1, selling_incl_2, selling_incl_3, selling_incl_4, selling_incl_5, selling_incl_6, selling_incl_7, selling_incl_8, (qty_sell_this_01+qty_sell_this_02+qty_sell_this_03+qty_sell_this_04+qty_sell_this_05+qty_sell_this_06+qty_sell_this_07+qty_sell_this_08+qty_sell_this_09+qty_sell_this_10+qty_sell_this_11+qty_sell_this_12+qty_sell_this_13) As TotalSelling, (amnt_sell_this_01+amnt_sell_this_02+amnt_sell_this_03+amnt_sell_this_04+amnt_sell_this_05+amnt_sell_this_06+amnt_sell_this_07+amnt_sell_this_08+amnt_sell_this_09+amnt_sell_this_10+amnt_sell_this_11+amnt_sell_this_12+amnt_sell_this_13) As TotalAmntSelling FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code JOIN tblmultistore s ON m.store_code=s.code JOIN tblinventorycategory c ON i.category_main=c.code;",
            @"ALTER TABLE tblmultistore ADD COLUMN proforma VARCHAR(10) NULL DEFAULT 'PF' AFTER payout;",
            @"DROP VIEW IF EXISTS view_actual_vs_budget; CREATE VIEW view_actual_vs_budget AS SELECT l.Number, l.Description, l.Category, e.Description As CategoryName, l.BalanceThis01, l.BalanceThis02, l.BalanceThis03, l.BalanceThis04, l.BalanceThis05, l.BalanceThis06, l.BalanceThis07, l.BalanceThis08, l.BalanceThis09, l.BalanceThis10, l.BalanceThis11, l.BalanceThis12, l.BalanceThis13, (l.BalanceThis01+l.BalanceThis02+l.BalanceThis03+l.BalanceThis04+l.BalanceThis05+l.BalanceThis06+l.BalanceThis07+l.BalanceThis08+l.BalanceThis09+l.BalanceThis10+l.BalanceThis11+l.BalanceThis12+l.BalanceThis13) As TotalThisBal, l.BalanceLast01, l.BalanceLast02, l.BalanceLast03, l.BalanceLast04, l.BalanceLast05, l.BalanceLast06, l.BalanceLast07, l.BalanceLast08, l.BalanceLast09, l.BalanceLast10, l.BalanceLast11, l.BalanceLast12, l.BalanceLast13, (l.BalanceLast01+l.BalanceLast02+l.BalanceLast03+l.BalanceLast04+l.BalanceLast05+l.BalanceLast06+l.BalanceLast07+l.BalanceLast08+l.BalanceLast09+l.BalanceLast10+l.BalanceLast11+l.BalanceLast12+l.BalanceLast13) TotalLastBal, l.BudgetThis01, l.BudgetThis02, l.BudgetThis03, l.BudgetThis04, l.BudgetThis05, l.BudgetThis06, l.BudgetThis07, l.BudgetThis08, l.BudgetThis09, l.BudgetThis10, l.BudgetThis11, l.BudgetThis12, l.BudgetThis13, (l.BudgetThis01+l.BudgetThis02+l.BudgetThis03+l.BudgetThis04+l.BudgetThis05+l.BudgetThis06+l.BudgetThis07+l.BudgetThis08+l.BudgetThis09+l.BudgetThis10+l.BudgetThis11+l.BudgetThis12+l.BudgetThis13) As BudgetThisBal, l.BudgetLast01, l.BudgetLast02, l.BudgetLast03, l.BudgetLast04, l.BudgetLast05, l.BudgetLast06, l.BudgetLast07, l.BudgetLast08, l.BudgetLast09, l.BudgetLast10, l.BudgetLast11, l.BudgetLast12, l.BudgetLast13, (l.BudgetLast01+l.BudgetLast02+l.BudgetLast03+l.BudgetLast04+l.BudgetLast05+l.BudgetLast06+l.BudgetLast07+l.BudgetLast08+l.BudgetLast09+l.BudgetLast10+l.BudgetLast11+l.BudgetLast12+l.BudgetLast13) As BudgetLastBal, g.PeriodDesc01This, PeriodDesc02This, PeriodDesc03This, PeriodDesc04This, PeriodDesc05This, PeriodDesc06This, PeriodDesc07This, PeriodDesc08This, PeriodDesc09This, PeriodDesc10This, PeriodDesc11This, PeriodDesc12This, PeriodDesc13This, PeriodDesc01Last, PeriodDesc02Last, PeriodDesc03Last, PeriodDesc04Last, PeriodDesc05Last, PeriodDesc06Last, PeriodDesc07Last, PeriodDesc08Last, PeriodDesc09Last, PeriodDesc10Last, PeriodDesc11Last, PeriodDesc12Last, PeriodDesc13Last FROM tblledger l JOIN tblentrytype e ON l.Category=e.Code JOIN tblledgerparameters g;",
            @"ALTER TABLE tblsaleslines ADD COLUMN ho_sales INT NULL DEFAULT 0;",
            @"ALTER TABLE tblparameters ADD COLUMN email_body VARCHAR(3000) NULL DEFAULT 'Good dayI hope this email find you well.Please find attached invoice.';",
            @"ALTER TABLE tblparameters ADD COLUMN SyncPO INT NULL DEFAULT 0 AFTER PrintDeliveryNote;",
            @"CREATE TABLE IF NOT EXISTS approval_stage (uid varchar(25) COLLATE utf8mb4_bin NOT NULL, stage varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS answers (uid int(11) NOT NULL AUTO_INCREMENT,user_uid varchar(45) COLLATE utf8mb4_bin,client_uid varchar(45) COLLATE utf8mb4_bin,survey_uid int(11),a1 varchar(245) COLLATE utf8mb4_bin,a2 varchar(245) COLLATE utf8mb4_bin,a3 varchar(245) COLLATE utf8mb4_bin,a4 varchar(245) COLLATE utf8mb4_bin,a5 varchar(245) COLLATE utf8mb4_bin,a6 varchar(245) COLLATE utf8mb4_bin,a7 varchar(245) COLLATE utf8mb4_bin,a8 varchar(245) COLLATE utf8mb4_bin,a9 varchar(245) COLLATE utf8mb4_bin,a10 varchar(245) COLLATE utf8mb4_bin,date_completed datetime,PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS assigned_survey (client_uid varchar(45) COLLATE utf8mb4_bin NOT NULL,  survey_uid int(11),  PRIMARY KEY (client_uid));",
            @"CREATE TABLE IF NOT EXISTS category (  uid int(11) NOT NULL AUTO_INCREMENT,  category_name varchar(45) COLLATE utf8mb4_bin,  colour_code varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS checkin_checkout (  uid varchar(45) COLLATE utf8mb4_bin NOT NULL,  user_uid varchar(45) COLLATE utf8mb4_bin,  LEG_num varchar(45) COLLATE utf8mb4_bin,  client_name varchar(45) COLLATE utf8mb4_bin,  checkin_time datetime,  checkout_time datetime,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS client (  uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  company_name varchar(100) COLLATE utf8mb4_bin,  registered_name varchar(100) COLLATE utf8mb4_bin,  registration_number varchar(100) COLLATE utf8mb4_bin,  vat_number varchar(100) COLLATE utf8mb4_bin,  active tinyint(4),  last_order_date date,  creation_date date,  business_street_address varchar(100) COLLATE utf8mb4_bin,  business_address_complex varchar(100) COLLATE utf8mb4_bin,  business_address_province varchar(100) COLLATE utf8mb4_bin,  business_address_suburb varchar(100) COLLATE utf8mb4_bin,  business_address_city varchar(100) COLLATE utf8mb4_bin,  business_address_postal_code varchar(100) COLLATE utf8mb4_bin,  business_address_country varchar(100) COLLATE utf8mb4_bin,  business_address_reg_number varchar(100) COLLATE utf8mb4_bin,  street_street_address varchar(100) COLLATE utf8mb4_bin,  street_address_complex varchar(100) COLLATE utf8mb4_bin,  street_address_province varchar(100) COLLATE utf8mb4_bin,  street_address_suburb varchar(100) COLLATE utf8mb4_bin,  street_address_city varchar(100) COLLATE utf8mb4_bin,  street_address_postal_code varchar(100) COLLATE utf8mb4_bin,  street_address_country varchar(100) COLLATE utf8mb4_bin,  street_address_reg_number varchar(100) COLLATE utf8mb4_bin,  approved_credit_limit varchar(100) COLLATE utf8mb4_bin,  credit_limit_warning varchar(100) COLLATE utf8mb4_bin,  company_contact_number varchar(100) COLLATE utf8mb4_bin,  company_contact_email_address varchar(100) COLLATE utf8mb4_bin,  order_number_inc int(10) DEFAULT '1',  latitude varchar(45) COLLATE utf8mb4_bin,  longitude varchar(45) COLLATE utf8mb4_bin,  store_type varchar(45) COLLATE utf8mb4_bin,  settlement_discount decimal(19,2),  early_settlement_discount decimal(19,2),  customer_account_num varchar(45) COLLATE utf8mb4_bin,  payment_term varchar(45) COLLATE utf8mb4_bin,  delivery_target_time varchar(45) COLLATE utf8mb4_bin,  tier_uid int(11),  cust_cat_code int(11),  acc_type varchar(45) COLLATE utf8mb4_bin,  name varchar(100) COLLATE utf8mb4_bin,  surname varchar(100) COLLATE utf8mb4_bin,  id_nr varchar(45) COLLATE utf8mb4_bin,  cell_nr varchar(15) COLLATE utf8mb4_bin,  contact_person varchar(255) COLLATE utf8mb4_bin,  cash_account tinyint(2) ,  bank varchar(100) COLLATE utf8mb4_bin,  bank_holder_name varchar(255) COLLATE utf8mb4_bin,  bank_holder_relationship varchar(50) COLLATE utf8mb4_bin,  bank_holder_id varchar(20) COLLATE utf8mb4_bin,  bank_acc_type varchar(50) COLLATE utf8mb4_bin,  bank_acc_num varchar(50) COLLATE utf8mb4_bin,  bank_branch_code varchar(50) COLLATE utf8mb4_bin,  bank_statement_ref varchar(50) COLLATE utf8mb4_bin,  terms varchar(50) COLLATE utf8mb4_bin,  interest_period varchar(50) COLLATE utf8mb4_bin,  invoice_discount decimal(19,2),  del_preference varchar(100) COLLATE utf8mb4_bin,  del_day varchar(2) COLLATE utf8mb4_bin,  settlement_terms int(11),  paymentmethod varchar(50) COLLATE utf8mb4_bin,  current decimal(19,2),  30days decimal(19,2),  60days decimal(19,2),  90days decimal(19,2),  120days decimal(19,2),  total_balance decimal(19,2),  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS client_category (  client_uid varchar(45) COLLATE utf8mb4_bin,  category_uid varchar(45) COLLATE utf8mb4_bin) ;",
            @"CREATE TABLE IF NOT EXISTS client_contact (  fk_composite_contact_uid int(11),  fk_composite_client_uid varchar(25) COLLATE utf8mb4_bin,  KEY fk_composite_contact_uid (fk_composite_contact_uid),  KEY fk_composite_client_uid (fk_composite_client_uid),  CONSTRAINT fk_composite_client_uid FOREIGN KEY (fk_composite_client_uid) REFERENCES client (uid));",
            @"CREATE TABLE IF NOT EXISTS client_item (  fk_client_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  fk_item_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  rate_of_sale decimal(19,2) NOT NULL,  storenum decimal(19, 2),  soh decimal(19,2),  maindepnum int(11),  subdepnum int(11),  supnum int(11),  KEY client_item_ibfk_1 (fk_client_uid),  KEY client_item_ibfk_2 (fk_item_uid),  CONSTRAINT client_item_ibfk_1 FOREIGN KEY (fk_client_uid) REFERENCES client (uid),  CONSTRAINT client_item_ibfk_2 FOREIGN KEY (fk_item_uid) REFERENCES item (uid));",
            @"CREATE TABLE IF NOT EXISTS client_location (client_uid int(11) NOT NULL,  company_name varchar(45) COLLATE utf8mb4_bin,  bussiness_address_line_1 varchar(45) COLLATE utf8mb4_bin,  bussiness_address_line_2 varchar(45) COLLATE utf8mb4_bin,  bussiness_address_line_3 varchar(45) COLLATE utf8mb4_bin,  business_address_suburb varchar(45) COLLATE utf8mb4_bin,  business_address_city varchar(45) COLLATE utf8mb4_bin,  business_address_postal_code varchar(45) COLLATE utf8mb4_bin,  longitude varchar(45) COLLATE utf8mb4_bin,  latitude varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (client_uid)) ;",
            @"CREATE TABLE IF NOT EXISTS client_main_dep (depnum int(11) NOT NULL,  client_uid varchar(45) COLLATE utf8mb4_bin,  depname varchar(45) COLLATE utf8mb4_bin,  good decimal(19,2),  attention decimal(19,2),  critical decimal(19,2),  PRIMARY KEY (depnum)) ;",
            @"CREATE TABLE IF NOT EXISTS client_sub_dep (  subdepnum int(11) NOT NULL,  client_uid varchar(45) COLLATE utf8mb4_bin,  maindepnum int(11),  subdepname varchar(45) COLLATE utf8mb4_bin,  good decimal(19,2),  attention decimal(19,2),  critical decimal(19,2),  PRIMARY KEY (subdepnum));",
            @"CREATE TABLE IF NOT EXISTS client_suppliers (  supnum int(11) NOT NULL,  client_uid varchar(45) COLLATE utf8mb4_bin,  supname varchar(45) COLLATE utf8mb4_bin,  good decimal(19,2),  attention decimal(19,2),  critical decimal(19,2),  PRIMARY KEY (supnum));",
            @"CREATE TABLE IF NOT EXISTS contact (  uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  name varchar(100) COLLATE utf8mb4_bin,  role varchar(45) COLLATE utf8mb4_bin,  contact_number varchar(45) COLLATE utf8mb4_bin,  email_address varchar(100) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS cost_per_day (  uid int(11) NOT NULL AUTO_INCREMENT,  client_uid varchar(45),  total_cpd decimal(19,0),  turnover decimal(19,2),  cost_of_sales decimal(19,2),  date date,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS credit_matrix (client_uid varchar(45) COLLATE utf8mb4_bin NOT NULL,  current decimal(19,2),  30days decimal(19,2),  60days decimal(19,2),  90days decimal(19,2),  120days decimal(19,2),  total_balance decimal(19,2),  PRIMARY KEY (client_uid));",
            @"CREATE TABLE IF NOT EXISTS dc (uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  name varchar(100) COLLATE utf8mb4_bin,  registered_name varchar(100) COLLATE utf8mb4_bin,  business_address varchar(225) COLLATE utf8mb4_bin,  delivery_address varchar(225) COLLATE utf8mb4_bin,  registration_number varchar(100) COLLATE utf8mb4_bin,  vat_number varchar(100) COLLATE utf8mb4_bin,  active tinyint(4),  last_order_date datetime,  creation_date datetime,  business_address_line_1 varchar(100) COLLATE utf8mb4_bin,  business_address_line_2 varchar(100) COLLATE utf8mb4_bin,  business_address_line_3 varchar(100) COLLATE utf8mb4_bin,  business_address_suburb varchar(100) COLLATE utf8mb4_bin,  business_address_city varchar(100) COLLATE utf8mb4_bin,  business_address_postal_code varchar(100) COLLATE utf8mb4_bin,  business_address_country varchar(100) COLLATE utf8mb4_bin,  business_address_reg_number varchar(100) COLLATE utf8mb4_bin,  street_address_line_1 varchar(100) COLLATE utf8mb4_bin,  street_address_line_2 varchar(100) COLLATE utf8mb4_bin,  street_address_line_3 varchar(100) COLLATE utf8mb4_bin,  street_address_suburb varchar(100) COLLATE utf8mb4_bin,  street_address_city varchar(100) COLLATE utf8mb4_bin,  street_address_postal_code varchar(100) COLLATE utf8mb4_bin,  street_address_country varchar(100) COLLATE utf8mb4_bin,  street_address_reg_number varchar(100) COLLATE utf8mb4_bin,  company_contact_number varchar(100) COLLATE utf8mb4_bin,  company_contact_email varchar(100) COLLATE utf8mb4_bin,  latitude varchar(100) COLLATE utf8mb4_bin,  longitude varchar(100) COLLATE utf8mb4_bin,  store_type varchar(100) COLLATE utf8mb4_bin,  settlement_discount decimal(19,2),  early_settlement_discount varchar(100) COLLATE utf8mb4_bin,  customer_account_num varchar(100) COLLATE utf8mb4_bin,  payment_term varchar(100) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS delivery_time (uid int(11) NOT NULL AUTO_INCREMENT,  order_uid varchar(45) COLLATE utf8mb4_bin,  vehicle_uid varchar(45) COLLATE utf8mb4_bin,  start_time datetime,  end_time datetime,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS division (  uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  division varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS error_logs (  uid int(11) NOT NULL AUTO_INCREMENT,  user varchar(245),  user_uid varchar(245),  store_name varchar(245),  error_log varchar(2045),  date_time datetime,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS invoices (`index` int(11) NOT NULL AUTO_INCREMENT,  SalesNum bigint(8),  SalesLnNum bigint(8),  OrderNum bigint(8),  StockCode varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  Barcode varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  Description varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  DepNum bigint(8),  Qty decimal(19,2),  Discount int(11),  DiscountValue decimal(19,2),  ItemPrice decimal(19,2),  ItemSelling decimal(19,2),  LineTotal decimal(19,2),  VarPrc varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  VatPerc decimal(19,2),  MaxDiscount int(11),  LineVat decimal(19,2),  RunningTotal decimal(19,2),  Excempted int(11),  UserName varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  sale_date date,  sale_time time,  ExclCost decimal(19,2),  PRIMARY KEY (`index`));",
            @"CREATE TABLE IF NOT EXISTS item (uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  barcode varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  name varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  description varchar(225) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  sub_category varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  image tinyblob,  exclsell decimal(19,2),  incsell decimal(19,2),  stock bigint(50),  packsize varchar(125) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  referalcode varchar(125) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  _quantity int(11) DEFAULT '1',  special_price decimal(19,2) DEFAULT '0.00',  special tinyint(1) ,  isDeleted tinyint(4),  PRIMARY KEY (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS logo (uid int(11) NOT NULL AUTO_INCREMENT,  image_name varchar(245) COLLATE utf8mb4_bin,  file_type varchar(45) COLLATE utf8mb4_bin,  date date,  PRIMARY KEY (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS notifications (uid int(11) NOT NULL AUTO_INCREMENT,  user_uid int(11),  subject varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  content varchar(245) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  date_created datetime,  date_read datetime,  status tinyint(1) ,  in_out varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS odometer_tracking (uid int(11) NOT NULL AUTO_INCREMENT,  user_uid varchar(45) COLLATE utf8mb4_bin,  start_time datetime,  end_time datetime,  start_km_reading int(11),  end_km_reading int(11),  distance_traveled int(11),  PRIMARY KEY (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS oil_temps (idx int(11) NOT NULL AUTO_INCREMENT,  temp decimal(19,2),  date_time datetime DEFAULT CURRENT_TIMESTAMP,  machine varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  client_uid varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  PRIMARY KEY (idx));",
            @"CREATE TABLE IF NOT EXISTS oil_temps_realtime (  uid int(11) NOT NULL AUTO_INCREMENT,  temp decimal(19,2),  date_time datetime DEFAULT CURRENT_TIMESTAMP,  machine varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  client_uid varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  target_temp decimal(19,2) DEFAULT '180.00',  fryer_type varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  PRIMARY KEY (uid,client_uid));",
            @"CREATE TABLE IF NOT EXISTS order_item (  fk_composite_order_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  fk_composite_item_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  quantity_ordered bigint(25),  quantity_picked bigint(25),  quantity_delivered bigint(25),  exclsell varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  incsell varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  date_created date,  quantity_stock_provisioned bigint(25),  KEY fk_composite_order_uid (fk_composite_order_uid),  KEY fk_composite_item_uid (fk_composite_item_uid),  CONSTRAINT fk_composite_item_uid FOREIGN KEY (fk_composite_item_uid) REFERENCES item (uid),  CONSTRAINT fk_composite_order_uid FOREIGN KEY (fk_composite_order_uid) REFERENCES orders (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS order_item_back (fk_composite_order_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  fk_composite_item_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  quantity_ordered bigint(25),  quantity_picked bigint(25),  quantity_delivered bigint(25),  exclsell varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  incsell varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  date_created date,  quantity_stock_provisioned bigint(25));",
            @"CREATE TABLE IF NOT EXISTS orders (uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  number varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  loading_number varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  route varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  invoice_number varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  creation_date datetime(6),  delivery_date datetime(6) DEFAULT '1970-01-01 00:01:01.000000',  discount_percentage decimal(10,0),  dc_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  approval_stage_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  status_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  client_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  vehicle_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  user_uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  draft tinyint(4),  comment varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  signature longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  amount varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  amount_delivered varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  sent_to_legend tinyint(4) ,  arrival_time datetime,  start_offload_time datetime,  invoiced_by varchar(45) COLLATE utf8mb4_bin,  invoice_date datetime,  due_date datetime,  latitude varchar(45) COLLATE utf8mb4_bin,  longitude varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid),  KEY fk_dc_uid (dc_uid),  KEY fk_client_uid (client_uid),  KEY fk_status_uid (status_uid),  KEY approval_stage_uid (approval_stage_uid),  CONSTRAINT approval_stage_uid FOREIGN KEY (approval_stage_uid) REFERENCES approval_stage (uid),  CONSTRAINT fk_client_uid FOREIGN KEY (client_uid) REFERENCES client (uid),  CONSTRAINT fk_dc_uid FOREIGN KEY (dc_uid) REFERENCES dc (uid),  CONSTRAINT fk_status_uid FOREIGN KEY (status_uid) REFERENCES status (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS price_lists (  uid int(11) NOT NULL AUTO_INCREMENT,  tier_uid int(11),  item_uid int(11),  excsell decimal(19,2),  incsell decimal(19,2),  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS price_matrix (  uid int(11) NOT NULL AUTO_INCREMENT,  tier varchar(245) COLLATE utf8mb4_bin,  PRIMARY KEY (uid)) ;",
            @"CREATE TABLE IF NOT EXISTS promotion_banners (  uid int(11) NOT NULL AUTO_INCREMENT,  image_name varchar(45) COLLATE utf8mb4_bin,  position int(11),  file_type varchar(45) COLLATE utf8mb4_bin,  date date,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS questions (uid int(11) NOT NULL AUTO_INCREMENT,  survey_uid int(11),  question varchar(245) COLLATE utf8mb4_bin,  pa1 varchar(245) COLLATE utf8mb4_bin,  pa2 varchar(245) COLLATE utf8mb4_bin,  pa3 varchar(245) COLLATE utf8mb4_bin,  pa4 varchar(245) COLLATE utf8mb4_bin,  pa5 varchar(245) COLLATE utf8mb4_bin,  pa6 varchar(245) COLLATE utf8mb4_bin,  ac1 varchar(245) COLLATE utf8mb4_bin,  ac2 varchar(245) COLLATE utf8mb4_bin,  ac3 varchar(245) COLLATE utf8mb4_bin,  ac4 varchar(245) COLLATE utf8mb4_bin,  ac5 varchar(245) COLLATE utf8mb4_bin,  ac6 varchar(245) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS ratings (  ratingid int(10) unsigned NOT NULL AUTO_INCREMENT,  ratings varchar(45) NOT NULL,  reviewer varchar(45) NOT NULL,  store varchar(45) NOT NULL,  date datetime NOT NULL,  comment varchar(45) NOT NULL,  contact varchar(45) NOT NULL,  rating_points varchar(45),  likely_to_recommend varchar(45),  PRIMARY KEY (ratingid),  UNIQUE KEY ratingid_UNIQUE (ratingid)) ;",
            @"CREATE TABLE IF NOT EXISTS rep_client (  uid int(11) NOT NULL AUTO_INCREMENT,  client_name varchar(45) COLLATE utf8mb4_bin,  LEG_num varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS rep_tracking_data (  uid varchar(45) COLLATE utf8mb4_bin NOT NULL,  user_uid varchar(45) COLLATE utf8mb4_bin,  longitude varchar(55) COLLATE utf8mb4_bin,  latitude varchar(55) COLLATE utf8mb4_bin,  date_time datetime,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS role (  uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  role varchar(45) COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS saved_sales (SaleRef varchar(255) COLLATE utf8mb4_bin,  UserName varchar(255) COLLATE utf8mb4_bin,  `Table` bigint(8),  Date datetime,  TOTAL decimal(20,0),  GuestCount bigint(8),  TillPath varchar(255) COLLATE utf8mb4_bin,  Account varchar(255) COLLATE utf8mb4_bin,  Customer varchar(255) COLLATE utf8mb4_bin,  Busy int(11),  Attended int(11),  ReadyDate datetime,  OrderNum varchar(255) COLLATE utf8mb4_bin,  CellNum varchar(255) COLLATE utf8mb4_bin,  `Index` bigint(100) NOT NULL AUTO_INCREMENT,  PRIMARY KEY (`Index`));",
            @"CREATE TABLE IF NOT EXISTS settings (uid varchar(25) COLLATE utf8mb4_bin NOT NULL,  RowsPerPage int(11) DEFAULT '10',  SuperTarget int(11) DEFAULT '60',  ExpressTarget int(11) DEFAULT '80',  ButcherTarget int(11) DEFAULT '40',  ROS_Min int(11) DEFAULT '7',  ROS_Average int(11) DEFAULT '14',  ROS_Max int(11) DEFAULT '21',  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS soh_setting (  uid int(11) NOT NULL AUTO_INCREMENT,  enabled int(11),  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS status (  uid varchar(25) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,  status varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS survey_actions (  uid int(11) NOT NULL AUTO_INCREMENT,  actions varchar(245) COLLATE utf8mb4_bin,  user_added varchar(245) COLLATE utf8mb4_bin,  date_added datetime DEFAULT CURRENT_TIMESTAMP,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS surveys (uid int(11) NOT NULL AUTO_INCREMENT,  name varchar(245) COLLATE utf8mb4_bin,  start_date datetime,  end_date datetime,  date_created datetime,  disabled int(11) ,  PRIMARY KEY (uid));",
            @"CREATE TABLE IF NOT EXISTS tblitemchange (stockcode varchar(50),  description varchar(50),  status varchar(50),  changedate date);",
            @"DROP VIEW IF EXISTS view_summary_quotes; CREATE VIEW view_summary_quotes AS SELECT m.CurrencySymbol, IF(s.invoice_used=1 OR s.doc_type=30, 'True', 'False') As QuoteInvoiced, s.doc_type, s.doc_desc, s.doc_number, s.sale_date, COALESCE(DATE(s.delivery_date), '2000-01-01') AS delivery_date, s.customer, c.Description As customer_name, s.sales_code, IF(x.Description IS NULL, '', x.Description) As saleman_name, s.invoice_used, (s.total_incl-s.total_tax) As total_incl, sum(l.cost_price*l.quantity) As total_cost, ((s.total_incl-s.total_tax)-sum(l.cost_price*l.quantity)) As gp_amnt, ((((s.total_incl-s.total_tax)-sum(l.cost_price*l.quantity))/(s.total_incl-s.total_tax))*100) As gp_per, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As storename FROM tblsalesheader s JOIN tblsaleslines l ON s.doc_number=l.doc_number JOIN tblmultistore m ON s.store=m.code JOIN tblcustomers c ON s.customer=c.Code AND s.store=c.Store LEFT JOIN tblsalesman x ON s.sales_code=x.code WHERE s.doc_type IN (3, 30) GROUP BY s.doc_number;",
            @"DROP VIEW IF EXISTS view_details_quotes; CREATE VIEW view_details_quotes AS SELECT m.CurrencySymbol, s.doc_number, l.item_code, l.description, l.unit, COALESCE(l.quantity, 0.00) AS quantity, s.sale_date, s.delivery_date, s.customer, c.Description As customername, COALESCE((l.incl_line_total-l.tax), 0.00) As total_selling, COALESCE(l.cost_price, 0.00) As cost_price, COALESCE(((l.incl_line_total-l.tax)-l.cost_price), 0.00) As gp_amnt, COALESCE(((((l.incl_line_total-l.tax)-l.cost_price)/(l.incl_line_total-l.tax))*100), 0.00) As gp_per, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As storename, s.sales_code, COALESCE(sm.Description, '') As salemanname FROM tblsalesheader s JOIN tblsaleslines l ON s.doc_number=l.doc_number JOIN tblmultistore m ON s.store=m.code JOIN tblcustomers c ON s.customer=c.Code LEFT JOIN tblsalesman sm ON s.sales_code=sm.code where s.doc_type=3;",
            @"ALTER TABLE tblcustomers ADD COLUMN open_balance DECIMAL(19,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE tblsalesheader ADD COLUMN disc_percent DECIMAL(10,2) NULL DEFAULT 0.00 AFTER total_incl;",
            @"CREATE TABLE IF NOT EXISTS tblmulticurrency (ID int NOT NULL AUTO_INCREMENT,Code varchar(3),Description varchar(50),Rate decimal(10,3) DEFAULT '0.00',VarianceAcc varchar(8),VariancePer decimal(10,2) DEFAULT '0.00',Symbol varchar(5),Allow INT ,PRIMARY KEY (ID));",
            @"ALTER TABLE tblsalesheader ADD COLUMN currency_code VARCHAR(3) NULL, ADD COLUMN exchange_rate DECIMAL(10,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE tblparameters ADD COLUMN user_multicurrency INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN exchange_rate exchange_rate DECIMAL(10,3) NULL DEFAULT '1.000' ;",
            @"ALTER TABLE tblreportheader ADD COLUMN currency_code VARCHAR(3) NULL, ADD COLUMN exchange_rate DECIMAL(10,3) NULL DEFAULT 1.000;",
            @"ALTER TABLE tblparameters ADD COLUMN ho_trans INT NULL DEFAULT 0 AFTER user_multicurrency;",
            @"ALTER TABLE tblledgertrn CHANGE COLUMN UserID UserID VARCHAR(40) NULL ;",
            @"ALTER TABLE tblsalesheader ADD COLUMN Reprinted_By VARCHAR(100) NULL;",
            @"ALTER TABLE tblreportheader ADD COLUMN Reprinted_By VARCHAR(100) NULL;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPGlobalDiscount INT NULL DEFAULT 0 AFTER ERPAllCustomers, ADD COLUMN ERPLineDiscount INT NULL DEFAULT 0 AFTER ERPGlobalDiscount;",
            @"CREATE TABLE IF NOT EXISTS tblticketing (ID INT NOT NULL AUTO_INCREMENT,ip_address VARCHAR(100) NULL DEFAULT '102.67.136.195',db_name VARCHAR(100) NULL DEFAULT 'legendtime',user_id VARCHAR(100) NULL DEFAULT 'erp',pass_num VARCHAR(500) NULL DEFAULT '123',port_num VARCHAR(100) NULL DEFAULT '3306',PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblattributes (ID INT NOT NULL AUTO_INCREMENT,item_code VARCHAR(100) NULL,size DECIMAL(10,2) NULL DEFAULT 0.00,color VARCHAR(100) NULL,weight DECIMAL(10,2) NULL DEFAULT 0.00,PRIMARY KEY (ID));",
            @"ALTER TABLE tbltillsettings " +
            @"ADD COLUMN legendused TINYINT NULL DEFAULT 0 AFTER roundingUsed;",
            @"CREATE TABLE IF NOT EXISTS tblrecipelines (ID int NOT NULL AUTO_INCREMENT,MainItem varchar(20),ItemCode varchar(20),Quantity decimal(10,2) DEFAULT '0.00',Cost decimal(10,2) DEFAULT '0.00',Store varchar(3),PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_day_end; CREATE VIEW view_day_end AS SELECT store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, m.address_1, m.address_2, m.address_3, m.address_4, m.address_5, m.address_6, m.address_7, m.address_8, m.tel, m.cell, m.email, total_incl, (cash-change_amnt) As cash, credit_card, cheque, debit_card, voucher, account, snap_scan, zapper, extra, offline_card, fnb_qr, eft, sale_date FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code WHERE doc_type IN (1, 2);",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPCashup INT NULL DEFAULT 0 AFTER ERPLineDiscount, ADD COLUMN ERPBlindCashup INT NULL DEFAULT 0 AFTER ERPCashup;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPFloat INT NULL DEFAULT 0 AFTER ERPLineDiscount;",
            @"DROP VIEW IF EXISTS view_cashup_tills; CREATE VIEW view_cashup_tills AS SELECT c.ID, num_500, num_200, num_100, num_50, num_20, num_10, num_5, num_2, num_1, num_50c, num_20c, num_10c, num_5c, num_2c, num_1c, d.value_500, d.value_200, d.value_100, d.value_50, d.value_20, d.value_10, d.value_5, d.value_2, d.value_1, d.value_50c, d.value_20c, d.value_10c, d.value_5c, d.value_2c, d.value_1c, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name, m.address_1, m.address_2, m.address_3, m.address_4, m.address_5, m.address_6, m.address_7, m.address_8, m.tel, m.cell, m.email, m.Info1, m.Info2, m.Info3, m.Info4, m.Info5, c.CashupNum, c.R5c, c.R2c, c.R1c, c.R10c, c.R20c, c.R50c, c.R1, c.R2, c.R5, c.R10, c.R20, c.R50, c.R100, c.R200, c.R500, c.ReportedCash, c.CountedCash, c.CountedCard, c.CashShort, c.Float, c.OfflineCardCounted, c.CardTotal, c.ZapperTotal, c.OfflineCardTotal, c.ROATotal, c.QRTotal, c.ExtraTotal, c.SnapScanTotal, c.PayoutTotal, c.AccountTotal, c.VoidTotal, c.BankTransfers, c.RefundTotal, c.SafeDropTotal, c.TotalReported, c.VoucherSales, c.TotalCounted, c.BankTotal, c.TotalShort, c.Date, c.Cashier, c.HeadCount, c.status, c.tillNum, c.FloatAmount, c.IssueFloatDate, c.IssueFloatTime, c.Time, c.CountedEFT, c.CountedVoucher, c.CountedCheque, c.CountedSnapScan, c.CountedZapper, c.CountedExtra, c.CountedFNB, c.CountedPayouts, c.ChequeTotal, c.ShiftStatus, c.TotalVariance, c.store FROM tblcashup c JOIN tblmultistore m ON c.Store=m.code JOIN tbldenominators d;",
            @"CREATE TABLE IF NOT EXISTS tblstocktakevariance (ID INT NOT NULL AUTO_INCREMENT,ItemCode LONGTEXT NULL,Description LONGTEXT NULL,Category LONGTEXT NULL,Barcode LONGTEXT NULL,SystemQty DECIMAL(10,2) NULL DEFAULT 0.00,ActualQty DECIMAL(10,2) NULL DEFAULT 0.00,Reason LONGTEXT NULL,Cost DECIMAL(10,2) NULL DEFAULT 0.00,TotalValue DECIMAL(10,2) NULL DEFAULT 0.00,Store VARCHAR(45) NULL,Date DATE NULL,Time TIME NULL,PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_stocktake_var; CREATE VIEW view_stocktake_var AS SELECT ItemCode, s.Description, s.Category, s.Barcode, s.SystemQty, s.ActualQty, s.Reason, s.Cost, (s.ActualQty-s.SystemQty)*s.Cost As TotalValue, (s.ActualQty-s.SystemQty) As Variance, s.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As StoreName, s.Date, s.Time FROM tblstocktakevariance s JOIN tblmultistore m ON s.Store=m.code;",
            @"ALTER TABLE tbljournalentry ADD COLUMN GDC VARCHAR(45) NULL AFTER type;",
            @"ALTER TABLE tbljournalentry ADD COLUMN TaxType VARCHAR(45) NULL AFTER GDC;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReference INT NULL DEFAULT 0 AFTER ERPBlindCashup;",
            @"CREATE TABLE IF NOT EXISTS tblaboutus (ID INT NOT NULL AUTO_INCREMENT,Description VARCHAR(100) NULL,PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_new_daily_turn_over; CREATE VIEW view_new_daily_turn_over AS SELECT m.CurrencySymbol, (s.eft*s.exchange_rate) as eft, (s.cash*s.exchange_rate) as cash, (s.credit_card*s.exchange_rate) as credit_card, (s.debit_card*s.exchange_rate) as debit_card, (s.cheque*s.exchange_rate) as cheque, (s.voucher*s.exchange_rate) as voucher, (s.account*s.exchange_rate) as account, (s.snap_scan*s.exchange_rate) as snap_scan, (s.zapper*s.exchange_rate) as zapper, (s.extra*s.exchange_rate) as extra, (s.offline_card*s.exchange_rate) as offline_card, (((total_incl-total_tax)-s.total_cost)*s.exchange_rate) As gp_amnt, round(((((total_incl-total_tax)-s.total_cost)*s.exchange_rate)/((total_incl-total_tax)*s.exchange_rate))*100,2) As gp_per, sale_date, doc_number, concat(s.customer, ' - ', upper(c.description)) As customer, '' As channel, sales_code, '' As customerstatus, '' As about_us, '' As Project_name, '' 30_day_acc, CASE WHEN (cash*s.exchange_rate)!=0.00 THEN 'CASH' WHEN (credit_card*s.exchange_rate)!=0.00 THEN 'CREDIT CARD' WHEN (eft*s.exchange_rate)!=0.00 THEN 'ETF' WHEN (account*s.exchange_rate)!=0.00 THEN 'ACCOUNT' END As PMT, (total_incl*s.exchange_rate) as total_incl, upper(doc_desc) As doc_desc, ((total_incl-total_tax)*s.exchange_rate) As total_excluding, (total_tax*s.exchange_rate) as total_tax, '' As comment, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, p.com_logo FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code JOIN tblparameters p JOIN tblcustomers c ON s.customer=c.Code and s.store = c.store WHERE doc_type IN (1, 2);",
            @"ALTER TABLE tbljournalentryparameters ADD COLUMN last_year INT NULL DEFAULT 0 AFTER defualt_tax_type;",
            @"ALTER TABLE tblinventory ADD COLUMN c_date DATE NULL DEFAULT '2000-01-01' AFTER delivery_item, ADD COLUMN m_date DATE NULL DEFAULT '2000-01-01' AFTER c_date;",
            @"ALTER TABLE tmpsale CHANGE COLUMN qty qty DECIMAL(19,3) NULL ,CHANGE COLUMN discount discount DECIMAL(19,3) NULL ,CHANGE COLUMN discount_value discount_value DECIMAL(19,3) NULL ,CHANGE COLUMN excl_selling excl_selling DECIMAL(19,3) NULL ,CHANGE COLUMN vat vat DECIMAL(19,3) NULL ,CHANGE COLUMN incl_selling incl_selling DECIMAL(19,3) NULL ,CHANGE COLUMN excl_line_total excl_line_total DECIMAL(19,3) NULL ,CHANGE COLUMN vat_line_total vat_line_total DECIMAL(19,3) NULL ,CHANGE COLUMN incl_line_total incl_line_total DECIMAL(19,3) NULL ,CHANGE COLUMN excl_cost excl_cost DECIMAL(19,3) NULL ,CHANGE COLUMN incl_cost incl_cost DECIMAL(19,3) NULL ;",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN total_incl total_incl DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN disc_percent disc_percent DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN discount discount DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN total_tax total_tax DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN change_amnt change_amnt DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN total_tender total_tender DECIMAL(19,3) NOT NULL DEFAULT 0,CHANGE COLUMN cash cash DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN credit_card credit_card DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN debit_card debit_card DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN cheque cheque DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN voucher voucher DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN account account DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN snap_scan snap_scan DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN zapper zapper DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN extra extra DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN offline_card offline_card DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN fnb_qr fnb_qr DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN round_variance round_variance DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN total_cost total_cost DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN disc_per disc_per DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN discount_per discount_per DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN eft eft DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN Over_Tendered Over_Tendered DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN weight_total weight_total DECIMAL(19,3) NULL DEFAULT 0.00,CHANGE COLUMN exchange_rate exchange_rate DECIMAL(19,3) NULL DEFAULT '1.000' ;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPMRP INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_item_reorder; CREATE VIEW view_item_reorder AS SELECT m.item_code, m.store_code, CASE WHEN st.alias IS NULL OR st.alias = '' THEN st.description ELSE st.alias END As store_name, i.description_1, i.category_main, c.description As cat_desc, (m.reorder_max-CASE WHEN i.physical_item=0 THEN 0.00 ELSE ((m.opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) END) As qtyorder, m.reorder_max, m.reorder_min, CASE WHEN i.physical_item=0 THEN 0.00 ELSE ((m.opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) END As 'QuantityOnHand' FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.code JOIN tblmultistore st ON m.store_code=st.code WHERE CASE WHEN i.physical_item=0 THEN 0.00 ELSE ((m.opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) END < reorder_min AND reorder_min <> 0.00;",
            @"ALTER TABLE tblbomlines ADD COLUMN item_com VARCHAR(45);",
            @"ALTER TABLE tblcustomers CHANGE COLUMN terms terms VARCHAR(45) NULL DEFAULT '000' ;",
            @"ALTER TABLE tblusergroups ADD COLUMN code INT NULL DEFAULT 1 AFTER ID;",
            @"ALTER TABLE tblinventory CHANGE COLUMN net_mass net_mass DECIMAL(10,3) NULL ;",
            @"ALTER TABLE tblbomlines CHANGE COLUMN qty qty DECIMAL(10,3) NULL ;",
            @"CREATE TABLE IF NOT EXISTS tblsalesattributes (  ID INT NOT NULL AUTO_INCREMENT,  invoice_num VARCHAR(100) NULL,  user_name VARCHAR(1000) NULL,  main_item VARCHAR(100) NULL,  sub_item VARCHAR(100) NULL,  sub_item_qty DECIMAL(10,3) NULL DEFAULT 0.000,  PRIMARY KEY (ID));",
            @"ALTER TABLE tblproduct ADD COLUMN mainProduct VARCHAR(100) NULL AFTER color;",
            @"ALTER TABLE tblparameters ADD COLUMN AddAttributes INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPCopyInvoice INT NULL DEFAULT 0;",
            @"ALTER TABLE tblmultistore ADD COLUMN code_12 INT NULL DEFAULT 0 AFTER CurrencySymbol, ADD COLUMN BOMCode VARCHAR(45) NULL DEFAULT 'BOM' AFTER code_12;",
            @"DROP VIEW IF EXISTS view_man_journal; CREATE VIEW view_man_journal AS SELECT l.Date, CASE WHEN l.Type='105CU' THEN 'Unmanufactured Goods' WHEN l.Type='105C' THEN 'Manufactured Goods' END As TypeName, l.Type, l.Reference, i.description_1 As RefDescription, l.Amount, round(l.Amount/l.Qty,4) As UnitCost, l.Description, l.UserID, l.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As StoreDescription, l.ProductCode, n.description_1 As ProductDescription, l.Qty, l.POSReference FROM tblledgertrn l JOIN tblinventory i ON l.Reference=i.item_code JOIN tblinventory n ON l.ProductCode=n.item_code JOIN tblmultistore m ON l.Store=m.Code WHERE l.Type IN ('105C', '105CU');",
            @"ALTER TABLE tblledgertrn CHANGE COLUMN qty qty DECIMAL(19,4) NULL DEFAULT '0.0000' ;",
            @"ALTER TABLE tblledgertrn CHANGE COLUMN Amount Amount DECIMAL(19,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN Tax Tax DECIMAL(19,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN BankTaxAmt BankTaxAmt DECIMAL(19,4) NULL DEFAULT '0.0000' ,CHANGE COLUMN qty qty DECIMAL(19,4) NULL DEFAULT '0.0000' ;",
            @"ALTER TABLE tbljournals ADD COLUMN number_per INT NULL DEFAULT 0;",
            @"ALTER TABLE tblbomlines CHANGE COLUMN qty qty DECIMAL(10,4) NULL DEFAULT '0.0000' ;",
            @"ALTER TABLE tblsaleslines ADD COLUMN qty_left DECIMAL(10,3) NULL DEFAULT 0.000 AFTER ho_sales, ADD COLUMN DocLinked VARCHAR(100) NULL AFTER qty_left;",
            @"CREATE TABLE IF NOT EXISTS tbldrivers (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(45) NULL, description VARCHAR(45) NULL, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblvehicle (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(10) NULL, description VARCHAR(100) NULL, type VARCHAR(100) NULL, vin_num VARCHAR(100) NULL, plate_num VARCHAR(100) NULL, driver VARCHAR(100) NULL, date_registered DATE NULL, status INT NULL DEFAULT 0, service_date DATE NULL, service_time TIME NULL, available INT NULL DEFAULT 0, vehicle_status VARCHAR(100) NULL, last_service_date DATE NULL, weight DECIMAL(19) NULL DEFAULT 0.00, fuel_consumption VARCHAR(100) NULL, PRIMARY KEY (ID));",
            @"ALTER TABLE tblsaleslines ADD COLUMN main_item VARCHAR(100) NULL AFTER DocLinked;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN main_item_code VARCHAR(100) NULL AFTER t10;",
            @"ALTER TABLE tblparameters ADD COLUMN otima_codes INT NULL DEFAULT 0 AFTER AddAttributes;",
            @"ALTER TABLE tblreportlines ADD COLUMN main_item VARCHAR(100) NULL AFTER isSpecial;",
            @"CREATE TABLE IF NOT EXISTS tblpricelists (ID INT NOT NULL AUTO_INCREMENT, item_code VARCHAR(100) NULL, price_code VARCHAR(3) NULL, price DECIMAL(19,2) NULL DEFAULT 0.00, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblprompricelists (ID INT NOT NULL AUTO_INCREMENT, item_code VARCHAR(100) NULL, price_code VARCHAR(3) NULL, price DECIMAL(19,2) NULL DEFAULT 0.00, PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblinventorygroups (ID int NOT NULL AUTO_INCREMENT,code varchar(5),description varchar(100),sales varchar(9),adjustments varchar(9),cos varchar(9),inventory varchar(9),store char(3),PRIMARY KEY (ID)) ENGINE=InnoDB  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"CREATE TABLE IF NOT EXISTS tblmadebom (ID INT NOT NULL AUTO_INCREMENT,com_code VARCHAR(100) NULL,unit VARCHAR(100) NULL,qty DECIMAL(19,4) NULL DEFAULT 0.0000,avg_cost DECIMAL(19,4) NULL DEFAULT 0.0000,last_cost DECIMAL(19,4) NULL DEFAULT 0.0000,qty_made DECIMAL(19,4) NULL DEFAULT 0.0000,reference VARCHAR(100) NULL,bom_code VARCHAR(100) NULL,item_code VARCHAR(100) NULL,store_code VARCHAR(3) NULL, date DATE NULL,PRIMARY KEY (ID));",
            @"ALTER TABLE tblmadebom ADD COLUMN type INT NULL DEFAULT 0 AFTER date;",
            @"DROP VIEW IF EXISTS view_bom_reporting; CREATE VIEW view_bom_reporting AS SELECT b.com_code, i.description_1 As com_name, b.unit, b.qty, b.avg_cost, b.last_cost, b.reference, b.bom_code, h.description As bom_name, b.item_code As main_item_code, x.description_1 As main_item_name, b.store_code, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, b.date, b.qty_made, CASE WHEN b.type=0 THEN 'Manufacture' ELSE 'Unmanufacture' END As type FROM tblmadebom b JOIN tblinventory i ON b.com_code=i.item_code JOIN tblbomheader h ON b.bom_code=h.code JOIN tblinventory x ON b.item_code=x.item_code JOIN tblmultistore m ON b.store_code=m.code;",
            @"ALTER TABLE tblsuppliers ADD COLUMN Store VARCHAR(3) NULL AFTER approved;",
            @"CREATE TABLE IF NOT EXISTS tblpricepromo (ID int NOT NULL AUTO_INCREMENT, item_code varchar(100), price_code varchar(3), price decimal(19,2) DEFAULT '0.00', PRIMARY KEY (ID));",
            @"ALTER TABLE tblmultistoretrn CHANGE COLUMN qty_adjust_this_01 qty_adjust_this_01 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_02 qty_adjust_this_02 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_03 qty_adjust_this_03 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_04 qty_adjust_this_04 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_05 qty_adjust_this_05 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_06 qty_adjust_this_06 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_07 qty_adjust_this_07 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_08 qty_adjust_this_08 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_09 qty_adjust_this_09 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_10 qty_adjust_this_10 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_11 qty_adjust_this_11 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_12 qty_adjust_this_12 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_this_13 qty_adjust_this_13 DECIMAL(10,4) NULL DEFAULT '0.00' ;",
            @"ALTER TABLE tblmultistoretrn CHANGE COLUMN qty_sell_this_01 qty_sell_this_01 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_02 qty_sell_this_02 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_03 qty_sell_this_03 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_04 qty_sell_this_04 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_05 qty_sell_this_05 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_06 qty_sell_this_06 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_07 qty_sell_this_07 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_08 qty_sell_this_08 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_09 qty_sell_this_09 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_10 qty_sell_this_10 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_11 qty_sell_this_11 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_12 qty_sell_this_12 DECIMAL(10,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_this_13 qty_sell_this_13 DECIMAL(10,4) NULL DEFAULT '0.00' ;",
            @"ALTER TABLE tblmultistoretrn CHANGE COLUMN cost_last cost_last DECIMAL(18,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_buy_last qty_buy_last DECIMAL(18,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_adjust_last qty_adjust_last DECIMAL(18,4) NULL DEFAULT '0.00' ,CHANGE COLUMN qty_sell_last qty_sell_last DECIMAL(18,4) NULL DEFAULT '0.00' ,CHANGE COLUMN amt_sell_last amt_sell_last DECIMAL(60,4) NULL DEFAULT '0.0000' ;",
            @"CREATE TABLE IF NOT EXISTS tblpromotionlist (ID INT NOT NULL AUTO_INCREMENT, code VARCHAR(45) NULL, description VARCHAR(45) NULL, PRIMARY KEY (ID));",
            @"ALTER TABLE tblcustomers ADD COLUMN PromoCode VARCHAR(3) NULL DEFAULT 'P01' AFTER open_balance;",
            @"DROP VIEW IF EXISTS view_inventory_journals; CREATE VIEW view_inventory_journals AS SELECT j.Date, j.Account, j.Reference, j.Description, j.Contra, j.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As StoreName, j.Type, j.PeriodQty, (j.QtyIn-j.QtyOut) As AdjustBy, j.QtyIn, j.QtyOut, j.UnitCost, j.NewQty, j.UserID, u.Description As UserNames FROM tbljournals j JOIN tblmultistore m ON j.Store=m.code JOIN tblusers u ON j.UserID=u.username;",
            @"ALTER TABLE tbltillsettings ADD COLUMN legendused TINYINT NULL DEFAULT 0 AFTER roundingUsed;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `CGUsesComPort` VARCHAR(45) NULL DEFAULT '001';",
            @"ALTER TABLE tblcustomers ADD COLUMN bale DECIMAL(19,2) NULL DEFAULT 0.00 AFTER PromoCode,ADD COLUMN pack DECIMAL(19,2) NULL DEFAULT 0.00 AFTER bale;",
            @"ALTER TABLE tblgroups ADD COLUMN store VARCHAR(3) NULL AFTER ID;",
            @"ALTER TABLE tblledger DROP INDEX Number_UNIQUE ;;",
            @"ALTER TABLE tbljournals ADD COLUMN TaxType VARCHAR(300) NULL AFTER number_per;",
            @"ALTER TABLE tbljournals_unallocated ADD COLUMN TaxType VARCHAR(300) NULL AFTER number_per;",
            @"ALTER TABLE tblcustomers DROP INDEX Code_UNIQUE;",
            @"ALTER TABLE tblgroups ADD COLUMN customer_control VARCHAR(9) NULL DEFAULT '0000000' AFTER depreciation,ADD COLUMN cus_cashbook VARCHAR(9) NULL DEFAULT '0000000' AFTER customer_control,ADD COLUMN supplier_control VARCHAR(9) NULL DEFAULT '0000000' AFTER cus_cashbook,ADD COLUMN sup_cashbook VARCHAR(9) NULL DEFAULT '0000000' AFTER supplier_control,ADD COLUMN tax_control VARCHAR(9) NULL DEFAULT '0000000' AFTER sup_cashbook;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN special_date_from DATE NULL DEFAULT '2000-01-01' AFTER main_item_code,ADD COLUMN special_date_to DATE NULL DEFAULT '2000-01-01' AFTER special_date_from;",
            @"CREATE TABLE IF NOT EXISTS tblcustomerprices (ID int NOT NULL AUTO_INCREMENT, customer varchar(100), item_code varchar(100), expiry_date date, qty1 decimal(18,4) DEFAULT '0.0000', price1 decimal(18,4) DEFAULT '0.0000', incl_price_1 decimal(18,4) DEFAULT '0.0000', qty2 decimal(18,4) DEFAULT '0.0000', price2 decimal(18,4) DEFAULT '0.0000', incl_price_2 decimal(18,4) DEFAULT '0.0000', qty3 decimal(18,4) DEFAULT '0.0000', price3 decimal(18,4) DEFAULT '0.0000', incl_price_3 decimal(18,4) DEFAULT '0.0000', Store varchar(4), Status int , PRIMARY KEY (ID));",
            @"ALTER TABLE tblgroups CHANGE COLUMN cashup_variance cashup_variance VARCHAR(9) NULL DEFAULT '9601000' ;",
            @"ALTER TABLE tblgroups ADD COLUMN status INT NULL DEFAULT 0 AFTER tax_control;",
            @"ALTER TABLE tblledger ADD COLUMN SendToStore INT NULL DEFAULT 0 AFTER approved;",
            @"ALTER TABLE  tblsuppliers ADD COLUMN sync_to_store INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblupdatedcustomers (ID INT NOT NULL AUTO_INCREMENT,  code VARCHAR(45) NULL,  store VARCHAR(3) NULL,  PRIMARY KEY (ID));",
            @"ALTER TABLE tbljournals ADD COLUMN CashbookAccount VARCHAR(10) NULL AFTER TaxType;",
            @"ALTER TABLE tbljournals_unallocated ADD COLUMN CashbookAccount VARCHAR(10) NULL;",
            @"ALTER TABLE tbljournals ADD COLUMN StoreCashbok VARCHAR(3) NULL;",
            @"ALTER TABLE tbljournals_unallocated ADD COLUMN StoreCashbok VARCHAR(3) NULL;",
            @"ALTER TABLE tblunposted ADD COLUMN status INT NULL DEFAULT 0 AFTER purch_order;",
            @"ALTER TABLE tblusers ADD COLUMN user_char VARCHAR(2) NULL DEFAULT 'A' AFTER username;",
            @"ALTER TABLE tblreportheader CHANGE COLUMN doc_number doc_number VARCHAR(500) NULL ;",
            @"ALTER TABLE tblsaleslines ADD COLUMN supplier VARCHAR(100) NULL;",
            @"ALTER TABLE tblreportlines CHANGE COLUMN doc_number doc_number VARCHAR(500) NULL ;",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN doc_number doc_number VARCHAR(500) NULL ;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `lot_item` `lot_item` varchar(20) DEFAULT '0';",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN doc_number doc_number VARCHAR(500) NULL ;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPHideCostPrice INT NULL DEFAULT 0 AFTER ERPCopyInvoice;",
            @"DROP VIEW IF EXISTS view_tax_report_new; CREATE VIEW view_tax_report_new AS SELECT t.Date, t.Type, CASE WHEN t.Type=1 THEN 'Sales' WHEN t.Type=2 THEN 'Sales Credit' WHEN t.Type=200 THEN 'Purchases' WHEN t.Type=210 THEN 'Return Purchases' WHEN t.Type='J30' THEN 'Journal Entry Sales' END As saleType, t.Acc, t.Reference, t.Description, t.Amount-t.Tax As exclusive_amount, t.Amount As inclusive_amount, t.Tax As tax_amount, t.TaxReport, t.TaxReportType, x.tax_description, CASE WHEN t.Tax < 0 THEN 'Output Tax' ELSE 'Input Tax' END AS out_in FROM tblledgertrn t JOIN tbltaxtypes x ON t.TaxReportType=x.tax_code WHERE t.TaxReport=1;",
            @"CREATE TABLE IF NOT EXISTS tblreportsettings (ID INT NOT NULL AUTO_INCREMENT, report_name VARCHAR(45) NULL, exclude_zero_acc INT NULL DEFAULT 0, include_opening_bal INT NULL DEFAULT 0, PRIMARY KEY (ID));",
            @"ALTER TABLE tblreportsettings ADD COLUMN period_1 INT NULL DEFAULT 0 AFTER include_opening_bal, ADD COLUMN period_2 INT NULL DEFAULT 11 AFTER period_1;",
            @"ALTER TABLE tblreportsettings ADD COLUMN customer_from VARCHAR(100) NULL AFTER period_2, ADD COLUMN customer_to VARCHAR(100) NULL DEFAULT 'ZZZZZZZZZZ' AFTER customer_from, ADD COLUMN doc_from VARCHAR(100) NULL AFTER customer_to, ADD COLUMN doc_to VARCHAR(100) NULL DEFAULT 'ZZZZZZZZZZ' AFTER doc_from, ADD COLUMN date_from DATE NULL DEFAULT '2024-01-01' AFTER doc_to, ADD COLUMN date_to DATE NULL DEFAULT '2024-01-01' AFTER date_from;",
            @"ALTER TABLE tblreportsettings ADD COLUMN support_document INT NULL DEFAULT 0 AFTER date_to;",
            @"ALTER TABLE tblsaleslines ADD COLUMN supplier VARCHAR(100) NULL AFTER main_item;",
            @"DROP VIEW IF EXISTS view_inventory_history_trans; CREATE VIEW view_inventory_history_trans AS SELECT CASE WHEN l.doc_type IN (1,2) THEN 'Sales' WHEN l.doc_type IN (11, 13) THEN 'Purchases' WHEN l.doc_type IN (20, 21, 22) THEN 'Adjustments' END As TypeGroup, l.doc_type, CASE WHEN l.doc_type=1 THEN 'Tax Invoice' WHEN l.doc_type=2 THEN 'Credit Note' WHEN l.doc_type=13 THEN 'Goods Rec Note' WHEN l.doc_type=11 THEN 'Return & Debit' WHEN l.doc_type=20 THEN 'Inventory Journal' WHEN l.doc_type=21 THEN 'IBT Adjusment' WHEN l.doc_type=22 THEN 'Stock Take' WHEN l.doc_type=23 THEN 'BOM Adjusment' END As TypeName, l.doc_number, l.item_code, l.description, CASE WHEN l.doc_type=1 THEN -l.quantity WHEN l.doc_type=2 THEN -l.quantity WHEN l.doc_type=13 THEN l.quantity WHEN l.doc_type=11 THEN -l.quantity WHEN l.doc_type IN(20, 21, 22, 23) THEN l.quantity END As quantity, CASE WHEN l.doc_type=1 THEN -l.excl_price WHEN l.doc_type=2 THEN -l.excl_price WHEN l.doc_type=13 THEN l.excl_price END As excl_price, l.incl_price, l.tax, CASE WHEN l.doc_type=13 THEN 0.00 WHEN l.doc_type=11 THEN 0.00 WHEN l.doc_type=1 THEN -l.incl_line_total WHEN l.doc_type=2 THEN -l.incl_line_total WHEN l.doc_type IN(20, 21, 22, 23) THEN 0.00 END AS incl_line_total, CASE WHEN l.doc_type=1 THEN l.cost_price WHEN l.doc_type=2 THEN -l.cost_price WHEN l.doc_type=13 THEN l.excl_price WHEN l.doc_type=11 THEN l.excl_price WHEN l.doc_type IN(20, 21, 22, 23) THEN l.cost_price END As unit_cost, CASE WHEN l.doc_type=1 THEN -(l.quantity * l.cost_price) WHEN l.doc_type=2 THEN (l.quantity * l.cost_price) WHEN l.doc_type=13 THEN (l.quantity * l.excl_price) WHEN l.doc_type=11 THEN -(l.quantity * l.excl_price) WHEN l.doc_type IN(20, 21, 22, 23) THEN (l.quantity * l.cost_price) END As total_cost, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, l.sale_date, CASE WHEN l.doc_type IN (1,2) THEN l.customer WHEN l.doc_type IN (13, 11) THEN l.supplier WHEN l.doc_type IN (20) THEN 'STOCK ADJUST' WHEN l.doc_type IN (21) THEN 'IBT ADJUST' WHEN l.doc_type IN (22) THEN 'STOCKTAKE ADJUST' WHEN l.doc_type IN (23) THEN 'BOM ADJUST' END AS customer FROM tblsaleslines l JOIN tblmultistore m ON l.store=m.Code WHERE l.doc_type IN (1, 2, 11, 13, 20, 21, 22, 23);",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN tax_type tax_type VARCHAR(10) NULL ;",
            @"ALTER TABLE tbljournals ADD COLUMN Status INT NULL DEFAULT 0 AFTER StoreCashbok;",
            @"ALTER TABLE tbljournals_unallocated ADD COLUMN Status INT NULL DEFAULT 0;",
            @"ALTER TABLE tblbankrecon ADD COLUMN cashbook CHAR(20) NULL AFTER statement;",
            @"CREATE TABLE IF NOT EXISTS tbltaxtrans (ID INT NOT NULL AUTO_INCREMENT, tax_date DATE NULL, sale_date DATE NULL, sale_time TIME NULL, store VARCHAR(4) NULL, tax_type VARCHAR(100) NULL, trans_type VARCHAR(100) NULL, account VARCHAR(100) NULL, reference VARCHAR(100) NULL, description VARCHAR(100) NULL, exclusive_amnt DECIMAL(19,3) NULL DEFAULT 0.000, inclusive_amnt DECIMAL(19,3) NULL DEFAULT 0.000, tax_amnt DECIMAL(19,3) NULL DEFAULT 0.000, PRIMARY KEY (ID));",
            @"DROP VIEW IF EXISTS view_tax_box; CREATE VIEW view_tax_box AS SELECT s.tax_per, t.tax_date, CASE WHEN t.trans_type IN('1', '11', '3') and not sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) = 0 THEN 'Input Tax' WHEN t.trans_type IN ('2', '10', '4') and not sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) = 0 THEN 'Output Tax' WHEN sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) = 0 THEN 'Excempt' END As trans_type, t.sale_date, t.sale_time, t.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, s.tax_type, p.tax_description, t.trans_type AS trans_type_num, CASE WHEN t.trans_type='1' THEN 'Sales' WHEN t.trans_type='2' THEN 'Sales Credits' WHEN t.trans_type='10' THEN 'Purchases' WHEN t.trans_type='11' THEN 'Purchase Returns' WHEN t.trans_type='3' THEN 'CB Receipts' WHEN t.trans_type='4' THEN 'CB Payments' END As trans_type_name, t.account, t.reference, t.description, CASE WHEN t.trans_type IN ('10') THEN -sum(((s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('2') THEN sum(((s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('1') THEN sum(((s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('11') THEN -sum(((s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('3') THEN sum(((s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('4') THEN -sum(((s.incl_line_total/((100+s.tax_per)/100)))) END As exclusive_amnt, CASE WHEN t.trans_type  IN ('10') THEN -sum(s.incl_line_total) WHEN t.trans_type  IN ('2') THEN sum(s.incl_line_total) WHEN t.trans_type IN ('1') THEN sum(s.incl_line_total) WHEN t.trans_type IN ('11') THEN -sum(s.incl_line_total) WHEN t.trans_type IN ('3') THEN sum(s.incl_line_total) WHEN t.trans_type IN ('4') THEN -sum(s.incl_line_total) END As inclusive_amnt, CASE WHEN t.trans_type  IN ('10') THEN -sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type  IN ('2') THEN sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('1') THEN sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('11') THEN -sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('3') THEN sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) WHEN t.trans_type IN ('4') THEN -sum((s.incl_line_total-(s.incl_line_total/((100+s.tax_per)/100)))) END As tax_amnt FROM tbltaxtrans t JOIN tblsaleslines s ON t.reference=s.doc_number JOIN tblmultistore m ON t.store=m.code JOIN tbltaxtypes p ON s.tax_type=p.tax_code WHERE s.item_code NOT IN ('.') GROUP BY s.doc_number, s.tax_per;",
            @"ALTER TABLE tblmultistore ADD COLUMN interStore INT NULL DEFAULT 0;",
            @"ALTER TABLE tblreportsettings ADD COLUMN store_from VARCHAR(500) NULL AFTER support_document, ADD COLUMN store_to VARCHAR(500) NULL AFTER store_from;",
            @"ALTER TABLE tblsalesheader ADD COLUMN date_edit DATE NULL AFTER isSpecial, ADD COLUMN time_edit TIME NULL AFTER date_edit;",
            @"ALTER TABLE tblsaleslines ADD COLUMN edit_date DATE NULL AFTER supplier, ADD COLUMN edit_time TIME NULL AFTER edit_date;",
            @"CREATE TABLE IF NOT EXISTS tbleslsetup ( " +
                    "idx int NOT NULL AUTO_INCREMENT," +
                    "eslhost varchar(145)," +
                    "apiname varchar(145)," +
                    "apikey varchar(145)," +
                    "eslstorecode varchar(145)," +
                    "store varchar(3)," +
                    "PRIMARY KEY (idx)" +
                    ") ENGINE =InnoDB  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci",
            @"CREATE TABLE IF NOT EXISTS tblesldevices (" +
                    " idx int NOT NULL AUTO_INCREMENT," +
                    " eslCode varchar(145)," +
                    " eslVersion varchar(145)," +
                    " eslAction varchar(145)," +
                    " eslOnline varchar(145)," +
                    " eslAdvGroup varchar(145)," +
                    " eslErrorCode varchar(145)," +
                    " eslTemplateId varchar(145)," +
                    " eslMasterRssi varchar(145)," +
                    " eslBattery varchar(145)," +
                    " eslProductCode varchar(145)," +
                    " eslCreatedAt datetime," +
                    " eslupdatedAt datetime," +
                    " eslAPCode varchar(145)," +
                    " eslTypeCode varchar(145)," +
                    " eslRefreshedAt datetime," +
                    " eslRetrievedAt datetime," +
                    " store varchar(3)," +
                    " PRIMARY KEY (idx)" +
                    ") ENGINE =InnoDB  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"CREATE TABLE IF NOT EXISTS tblglocellelectricity ( " +
                "  idx int NOT NULL AUTO_INCREMENT, " +
                "  request_id varchar(345) COLLATE utf8mb4_bin, " +
                "  reference varchar(345) COLLATE utf8mb4_bin, " +
                "  amount varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  datecreated datetime, " +
                "  receiptnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  utility varchar(45) COLLATE utf8mb4_bin, " +
                "  utilityvatnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  processor varchar(45) COLLATE utf8mb4_bin, " +
                "  operator varchar(45) COLLATE utf8mb4_bin, " +
                "  transactiontypeid varchar(45) COLLATE utf8mb4_bin, " +
                "  receiptheading varchar(45) COLLATE utf8mb4_bin, " +
                "  meternumber varchar(45) COLLATE utf8mb4_bin, " +
                "  onlinemeter varchar(45) COLLATE utf8mb4_bin, " +
                "  supplygroupcode varchar(45) COLLATE utf8mb4_bin, " +
                "  keyrevisionnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  tarrifindex varchar(45) COLLATE utf8mb4_bin, " +
                "  algorithm varchar(45) COLLATE utf8mb4_bin, " +
                "  tokentechnology varchar(45) COLLATE utf8mb4_bin, " +
                "  token varchar(45) COLLATE utf8mb4_bin, " +
                "  type varchar(45) COLLATE utf8mb4_bin, " +
                "  tokendescription varchar(45) COLLATE utf8mb4_bin, " +
                "  resourcetype varchar(45) COLLATE utf8mb4_bin, " +
                "  tokenamount varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  tokentax varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  tariffname varchar(45) COLLATE utf8mb4_bin, " +
                "  tariffdescription varchar(145) COLLATE utf8mb4_bin, " +
                "  steptariffs varchar(545) COLLATE utf8mb4_bin, " +
                "  unitqty varchar(45) COLLATE utf8mb4_bin, " +
                "  unittype varchar(45) COLLATE utf8mb4_bin, " +
                "  unitfree varchar(45) COLLATE utf8mb4_bin, " +
                "  oldsupplygroupcode varchar(45) COLLATE utf8mb4_bin, " +
                "  oldkeyrevisionnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  oldtariffindex varchar(45) COLLATE utf8mb4_bin, " +
                "  newsupplygroupcode varchar(45) COLLATE utf8mb4_bin, " +
                "  newkeyrevisionnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  newtariffindex varchar(45) COLLATE utf8mb4_bin, " +
                "  debtdescription varchar(345) COLLATE utf8mb4_bin, " +
                "  debtamount varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  debttax varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  debtoutstanding varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  debttariffdescriptiom varchar(345) COLLATE utf8mb4_bin, " +
                "  debttaxinvoicenumber varchar(45) COLLATE utf8mb4_bin, " +
                "  fixedcostdescription varchar(345) COLLATE utf8mb4_bin, " +
                "  fixedcostamount varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  fixedcosttax varchar(45) COLLATE utf8mb4_bin DEFAULT '0.00', " +
                "  fixedcosttariffdescription varchar(345) COLLATE utf8mb4_bin, " +
                "  idnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  name varchar(45) COLLATE utf8mb4_bin, " +
                "  address varchar(45) COLLATE utf8mb4_bin, " +
                "  contactnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  standnumber varchar(45) COLLATE utf8mb4_bin, " +
                "  notes varchar(1045) COLLATE utf8mb4_bin, " +
                "  salenum varchar(45) COLLATE utf8mb4_bin, " +
                "  PRIMARY KEY (idx) " +
                ") ENGINE =InnoDB AUTO_INCREMENT=16  CHARSET=utf8mb4 COLLATE=utf8mb4_bin;",
        @"CREATE TABLE IF NOT EXISTS tblesltemplates ( " +
                "  idx int NOT NULL AUTO_INCREMENT, " +
                "  template_id int, " +
                "  esltype_code varchar(145), " +
                "  template_name varchar(145), " +
                "  is_ tinyint , " +
                "  store varchar(3), " +
                "  PRIMARY KEY (idx) " +
                ") ENGINE =InnoDB AUTO_INCREMENT=27  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
        @"ALTER TABLE tblmultistoretrn ADD COLUMN esl_code VARCHAR(45) NULL AFTER special_date_to, ADD COLUMN esl_template_code VARCHAR(45) NULL AFTER esl_code;",
        @"DROP VIEW IF EXISTS view_inventory_journal; CREATE VIEW view_inventory_journal AS SELECT j.Account, j.Reference, j.Description, j.Contra, j.Date, j.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, (j.QtyIn-j.QtyOut) As qty, j.QtyIn, j.QtyOut, j.UnitCost, ((j.QtyIn-j.QtyOut)*j.UnitCost) As ValueCost, j.Value, j.NewQty, j.PeriodQty FROM tbljournals j JOIN tblmultistore m ON j.Store=m.code WHERE j.Type=21 and j.status = 0;",
        @"ALTER TABLE tblsalesheader ADD COLUMN view_quote INT NULL DEFAULT 0 AFTER Reprinted_By;",
        @"ALTER TABLE tbljournalentry ADD COLUMN Tax DECIMAL(10,2) NULL DEFAULT 0.00 AFTER TaxType;",
        @"ALTER TABLE tbljournalentry ADD COLUMN UserID VARCHAR(45) NULL AFTER Tax, ADD COLUMN Store VARCHAR(3) NULL AFTER UserID;",
        @"DROP VIEW IF EXISTS view_journal_printing; CREATE VIEW view_journal_printing AS SELECT j.period, j.date, j.account, j.reference, j.description, j.debit, j.credit, j.contra_account, j.DC, j.type, j.GDC, j.TaxType, j.Tax, (j.credit - j.Tax) As exclusive, j.Status, j.UserID, j.Store FROM tbljournalentry j;",
        @"CREATE TABLE IF NOT EXISTS tblmonthlycharges ( idx int NOT NULL AUTO_INCREMENT, AccountNum varchar(45) COLLATE utf8_bin, " +
                            "Company varchar(245) COLLATE utf8_bin, " +
                          "StockCode varchar(145) COLLATE utf8_bin, " +
                          "Description varchar(200) COLLATE utf8_bin, " +
                          "IncSell decimal(19, 2), " +
                          "Qty decimal(19,2)," +
                          "store varchar(3), " +
                          "PRIMARY KEY(idx) " +
                        ") ENGINE = InnoDB AUTO_INCREMENT = 1  CHARSET = utf8mb3 COLLATE = utf8_bin; ",
            @"CREATE TABLE IF NOT EXISTS tblapplications ( " +
            "idx INT NOT NULL AUTO_INCREMENT," +
            "application VARCHAR(45) NULL," +
            "store VARCHAR(3) NULL," +
            "PRIMARY KEY (idx));",
            @"CREATE TABLE IF NOT EXISTS tblpackages ( " +
                    "idx int NOT NULL AUTO_INCREMENT," +
                    " application varchar(145)," +
                    "stockcode varchar(45)," +
                    "description varchar(245)," +
                    "sellingPrice decimal(19, 2)," +
                    "baseItem tinyint ," +
                    "qtyBasedItem tinyint ," +
                    "store varchar(3)," +
                    "PRIMARY KEY(idx)" +
                    ") ENGINE = InnoDB  CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;",
            @"ALTER TABLE tblparameters ADD COLUMN payroll_contra VARCHAR(9) NULL DEFAULT '0000000';",
            @"ALTER TABLE tblsalesheader CHANGE COLUMN eft eft DECIMAL(19,3) NULL AFTER credit_card;",
            @"ALTER TABLE tblreportsettings ADD COLUMN print_to VARCHAR(1000) NULL AFTER store_to;",
            @"CREATE TABLE IF NOT EXISTS tblmemorizedemails (  idx int NOT NULL AUTO_INCREMENT,  customerMail varchar(145),  invoice varchar(45),  store varchar(45),  PRIMARY KEY (idx)) ENGINE=InnoDB AUTO_INCREMENT=7  CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPCloseCashup INT NULL DEFAULT 0 AFTER ERPHideCostPrice;",
            @"ALTER TABLE tblmemorizedemails ADD COLUMN customerName VARCHAR(200) NULL AFTER store,ADD COLUMN supportnr VARCHAR(45) NULL AFTER customerName;",
            @"CREATE TABLE IF NOT EXISTS tbleventlog (ID INT NOT NULL AUTO_INCREMENT, Date DATE NULL, Time TIME NULL, EventName VARCHAR(500) NULL, PRIMARY KEY (ID));",
            @"ALTER TABLE tblcustomers ADD COLUMN supportNr VARCHAR(45) NULL AFTER pack;",
            @"ALTER TABLE tblsalesheader ADD COLUMN items_total DECIMAL(19,3) NULL DEFAULT 0.000 AFTER view_quote;",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN serialNumber serialNumber VARCHAR(100) NULL , CHANGE COLUMN unit unit VARCHAR(25) NULL ;",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN serialNumber serialNumber VARCHAR(100) NULL , CHANGE COLUMN unit unit VARCHAR(25) NULL ;",
            @"ALTER TABLE tblparameters ADD COLUMN trading_date DATE NULL DEFAULT '2001-01-01' AFTER payroll_contra;",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN period period VARCHAR(10) NULL DEFAULT '01' ;",
            @"ALTER TABLE tblparameters ADD COLUMN default_remarks VARCHAR(1000) NULL DEFAULT 'PLEASE NOTE IF YOU DO NOT AGREE WITH THE PRICE KINDLY CONTACT THE REQUESTER AND DO NOT SUPPLY' AFTER trading_date;",
            @"ALTER TABLE tblparameters ADD COLUMN print_supporting_doc INT NULL DEFAULT 0 AFTER default_remarks;",
            @"ALTER TABLE tblreportlines CHANGE COLUMN tax_type tax_type VARCHAR(20) NULL;",
            @"ALTER TABLE `tblreportlines` CHANGE COLUMN `lot_item` `lot_item` varchar(20) DEFAULT '0';",
            @"ALTER TABLE `tblreportlines` CHANGE COLUMN `rep_code` `rep_code` VARCHAR(10) NULL;",
            @"ALTER TABLE tblcustomers ADD COLUMN last_sale_date DATE NULL DEFAULT '2000-01-01';",
            @"ALTER TABLE tblmultistore ADD COLUMN Status INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsaleslines CHANGE COLUMN tax_type tax_type VARCHAR(10) NULL ;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN hide_loop_pos INT NULL DEFAULT 0 AFTER esl_template_code;",
            @"ALTER TABLE tblsalesheader ADD COLUMN to_till INT NULL DEFAULT 0 AFTER items_total;",
            @"ALTER TABLE tblsalesheader ADD COLUMN to_till1 INT NULL DEFAULT 0 AFTER to_till,ADD COLUMN to_till2 INT NULL DEFAULT 0 AFTER to_till1,ADD COLUMN to_till3 INT NULL DEFAULT 0 AFTER to_till2,ADD COLUMN to_till4 INT NULL DEFAULT 0 AFTER to_till3,ADD COLUMN to_till5 INT NULL DEFAULT 0 AFTER to_till4;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN supplier_code VARCHAR(45) NULL AFTER esl_template_code;",
            @"ALTER TABLE tbltillsettings " +
                                                "ADD COLUMN inwave_used TINYINT NULL DEFAULT 0, " +
                                                "ADD COLUMN inwave_posid VARCHAR(45) NULL, " +
                                                "ADD COLUMN inwave_username VARCHAR(100) NULL, " +
                                                "ADD COLUMN inwave_password VARCHAR(100) NULL," +
                                                "ADD COLUMN inwave_serverip VARCHAR(45) NULL DEFAULT '127.0.0.1';",
            @"ALTER TABLE tbltillsettings ADD COLUMN delivery_fee_used TINYINT NULL DEFAULT 0, ADD COLUMN delivery_gl_code VARCHAR(45) NULL DEFAULT '0000000'",
            @"ALTER TABLE `tblreportsettings` ADD COLUMN `sequence_doc` VARCHAR(1000) NULL;",
            @"DROP VIEW IF EXISTS view_customer_history; CREATE VIEW view_customer_history AS SELECT p.com_logo, l.doc_type, l.doc_number, l.item_code, l.description, l.unit, l.quantity, l.excl_price, l.incl_price, l.tax, l.tax_per, l.incl_line_total, l.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, l.cost_price, l.net_mass, l.sale_date, l.customer, c.Description As customer_name, l.category FROM tblsaleslines l JOIN tblcustomers c ON l.customer=c.Code AND l.store=c.Store JOIN tblmultistore m ON l.store=m.code JOIN tblparameters p WHERE l.doc_type IN (1, 2) AND l.item_code NOT IN ('.') ORDER BY l.sale_date, l.ID;",
            @"CREATE TABLE IF NOT EXISTS tblcustomerreceiptdb (ID INT NOT NULL AUTO_INCREMENT,db_name VARCHAR(500) NULL DEFAULT 'erp_server',db_user VARCHAR(500) NULL DEFAULT 'yanga',db_pass VARCHAR(500) NULL DEFAULT 'i3pJ11/WFbjTtGCiavsCQA==',db_host VARCHAR(500) NULL DEFAULT '129.232.204.10',db_port VARCHAR(500) NULL DEFAULT '3306',PRIMARY KEY (ID));",
            @"ALTER TABLE tblparameters ADD COLUMN use_smart_invoice INT NULL DEFAULT 0 AFTER print_supporting_doc;",
            @"ALTER TABLE tblmultistoretrn ADD COLUMN t11 INT NULL DEFAULT 0 AFTER hide_loop_pos,ADD COLUMN t12 INT NULL DEFAULT 0 AFTER t11,ADD COLUMN t13 INT NULL DEFAULT 0 AFTER t12,ADD COLUMN t14 INT NULL DEFAULT 0 AFTER t13,ADD COLUMN t15 INT NULL DEFAULT 0 AFTER t14,ADD COLUMN t16 INT NULL DEFAULT 0 AFTER t15,ADD COLUMN t17 INT NULL DEFAULT 0 AFTER t16,ADD COLUMN t18 INT NULL DEFAULT 0 AFTER t17,ADD COLUMN t19 INT NULL DEFAULT 0 AFTER t18,ADD COLUMN t20 INT NULL DEFAULT 0 AFTER t19,ADD COLUMN t21 INT NULL DEFAULT 0 AFTER t20,ADD COLUMN t22 INT NULL DEFAULT 0 AFTER t21,ADD COLUMN t23 INT NULL DEFAULT 0 AFTER t22,ADD COLUMN t24 INT NULL DEFAULT 0 AFTER t23,ADD COLUMN t25 INT NULL DEFAULT 0 AFTER t24,ADD COLUMN t26 INT NULL DEFAULT 0 AFTER t25,ADD COLUMN t27 INT NULL DEFAULT 0 AFTER t26,ADD COLUMN t28 INT NULL DEFAULT 0 AFTER t27,ADD COLUMN t29 INT NULL DEFAULT 0 AFTER t28,ADD COLUMN t30 INT NULL DEFAULT 0 AFTER t29,ADD COLUMN t31 INT NULL DEFAULT 0 AFTER t30,ADD COLUMN t32 INT NULL DEFAULT 0 AFTER t31,ADD COLUMN t33 INT NULL DEFAULT 0 AFTER t32,ADD COLUMN t34 INT NULL DEFAULT 0 AFTER t33,ADD COLUMN t35 INT NULL DEFAULT 0 AFTER t34,ADD COLUMN t36 INT NULL DEFAULT 0 AFTER t35,ADD COLUMN t37 INT NULL DEFAULT 0 AFTER t36,ADD COLUMN t38 INT NULL DEFAULT 0 AFTER t37,ADD COLUMN t39 INT NULL DEFAULT 0 AFTER t38,ADD COLUMN t40 INT NULL DEFAULT 0 AFTER t39,ADD COLUMN t41 INT NULL DEFAULT 0 AFTER t40,ADD COLUMN t42 INT NULL DEFAULT 0 AFTER t41,ADD COLUMN t43 INT NULL DEFAULT 0 AFTER t42,ADD COLUMN t44 INT NULL DEFAULT 0 AFTER t43,ADD COLUMN t45 INT NULL DEFAULT 0 AFTER t44,ADD COLUMN t46 INT NULL DEFAULT 0 AFTER t45,ADD COLUMN t47 INT NULL DEFAULT 0 AFTER t46,ADD COLUMN t48 INT NULL DEFAULT 0 AFTER t47,ADD COLUMN t49 INT NULL DEFAULT 0 AFTER t48,ADD COLUMN t50 INT NULL DEFAULT 0 AFTER t49;",
            @"ALTER TABLE tblparameters ADD COLUMN use_grn_price INT NULL DEFAULT 0 AFTER use_smart_invoice;",
            @"CREATE TABLE IF NOT EXISTS tblalternativebarcodes (  ID INT NOT NULL AUTO_INCREMENT,  item_code VARCHAR(100) NULL,  barcode VARCHAR(100) NULL,  PRIMARY KEY (ID));",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPProcessInventoryJournal INT NULL DEFAULT 0 AFTER ERPCloseCashup,ADD COLUMN ERPProcessIBT INT NULL DEFAULT 0 AFTER ERPProcessInventoryJournal,ADD COLUMN ERPReportsGeneralLedger INT NULL DEFAULT 0 AFTER ERPProcessIBT,ADD COLUMN ERPReportsCustomers INT NULL DEFAULT 0 AFTER ERPReportsGeneralLedger,ADD COLUMN ERPReportsSuppliers INT NULL DEFAULT 0 AFTER ERPReportsCustomers,ADD COLUMN ERPReportsInventory INT NULL DEFAULT 0 AFTER ERPReportsSuppliers,ADD COLUMN ERPReportsPOS INT NULL DEFAULT 0 AFTER ERPReportsInventory,ADD COLUMN ERPReportsLaybye INT NULL DEFAULT 0 AFTER ERPReportsPOS,ADD COLUMN ERPReportsPayouts INT NULL DEFAULT 0 AFTER ERPReportsLaybye;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsSystemAuditTrail INT NULL DEFAULT 0 AFTER ERPReportsPayouts,ADD COLUMN ERPReportsVoidItemListing INT NULL DEFAULT 0 AFTER ERPReportsSystemAuditTrail,ADD COLUMN ERPReportsUserListing INT NULL DEFAULT 0 AFTER ERPReportsVoidItemListing,ADD COLUMN ERPReportsCashupSummary INT NULL DEFAULT 0 AFTER ERPReportsUserListing;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPGRNPriceChange INT NULL DEFAULT 0 AFTER ERPReportsCashupSummary;",
            @"ALTER TABLE tblcustomers ADD COLUMN category_type VARCHAR(1000) NULL DEFAULT 'Contractor' AFTER last_sale_date;",
            @"CREATE TABLE IF NOT EXISTS tbltempfiles (ID INT NOT NULL AUTO_INCREMENT,invoice_num VARCHAR(2000) NULL,doc_type VARCHAR(5) NULL,user VARCHAR(100) NULL,period VARCHAR(10) NULL DEFAULT '01',item_code VARCHAR(2000) NULL,number VARCHAR(2000) NULL,description VARCHAR(2000) NULL,quantity DECIMAL(18, 4) NULL DEFAULT 0.0000,unit_price DECIMAL(18, 4) NULL DEFAULT 0.0000,disc DECIMAL(18, 4) NULL DEFAULT 0.0000,total_line_excl DECIMAL(18, 4) NULL DEFAULT 0.0000,total_line_incl DECIMAL(18, 4) NULL DEFAULT 0.0000,store VARCHAR(3) NULL,type VARCHAR(2) NULL DEFAULT 'I',tax DECIMAL(18, 4) NULL DEFAULT 0.0000,tax_per DECIMAL(18, 4) NULL DEFAULT 0.0000,weight DECIMAL(18, 4) NULL DEFAULT 0.0000,delivery VARCHAR(1) NULL DEFAULT 'N',cost DECIMAL(18, 4) NULL DEFAULT 0.0000,tax_type VARCHAR(45) NULL,customer VARCHAR(45) NULL,reference VARCHAR(45) NULL,sales_code VARCHAR(45) NULL,trans_date DATE NULL,PRIMARY KEY(ID));",
            @"CREATE TABLE IF NOT EXISTS tblcustomertype (ID INT NOT NULL AUTO_INCREMENT,code VARCHAR(45) NULL,description VARCHAR(1000) NULL,PRIMARY KEY (ID));",
            @"ALTER TABLE tblinventory ADD COLUMN max_discount INT NULL DEFAULT 0;",
            @"ALTER TABLE tblsaleslines ADD COLUMN smart INT NULL DEFAULT 0 AFTER edit_time;",
            @"ALTER TABLE tblparameters ADD COLUMN direct_smart INT NULL DEFAULT 0 AFTER use_grn_price;",
            @"ALTER TABLE tblledger CHANGE COLUMN Balance Balance DECIMAL(65,2) NULL DEFAULT '0.00' ;",
            @"ALTER TABLE tblsuppliers CHANGE COLUMN Balance Balance DECIMAL(65,2) NULL DEFAULT '0.00' ;",
            @"ALTER TABLE tblcustomers CHANGE COLUMN balance balance DECIMAL(65,2) NULL DEFAULT '0.00' ;",
            @"CREATE TABLE IF NOT EXISTS tblpricechangepending (ID INT NOT NULL AUTO_INCREMENT,item_code VARCHAR(45) NULL,new_price_excl DECIMAL(65,2) NULL DEFAULT 0.00,new_price_incl DECIMAL(65,2) NULL DEFAULT 0.00,markup DECIMAL(65,2) NULL DEFAULT 0.00,store VARCHAR(45) NULL,PRIMARY KEY (ID));",
            @"CREATE TABLE IF NOT EXISTS tblyearends ( " +
                    "id INT NOT NULL AUTO_INCREMENT, " +
                    "year VARCHAR(45) NULL, " +
                    "code VARCHAR(45) NULL, " +
                    "PRIMARY KEY (id));",
            @"ALTER TABLE tblledgerparameters ADD COLUMN cashbook_last_year INT NULL DEFAULT 0 AFTER _rec;",
            @"CREATE TABLE IF NOT EXISTS tblrental (" +
                    "idx INT NOT NULL," +
                    "TotalArea VARCHAR(45) NULL," +
                    "AreaCostPSqm DECIMAL(19, 2) NULL DEFAULT 0," +
                    "Address1 VARCHAR(245) NULL," +
                    "Address2 VARCHAR(245) NULL," +
                    "NumberProperties INT(11) NULL DEFAULT 1," +
                    "ContactPerson VARCHAR(145) NULL," +
                    "IDPassport VARCHAR(45) NULL," +
                    "CellNumber VARCHAR(45) NULL," +
                    "CKNumber VARCHAR(45) NULL," +
                    "CompanyName VARCHAR(245) NULL," +
                    "LesseeAddress1 VARCHAR(245) NULL," +
                    "LesseeAddress2 VARCHAR(245) NULL," +
                    "AgreementDate DATE NULL DEFAULT '2000/01/01'," +
                    "StartDate DATE NULL DEFAULT '2000/01/01'," +
                    "EndDate DATE NULL DEFAULT '2000/01/01'," +
                    "LeaseDuration INT(11) NULL DEFAULT 12," +
                    "IncomingInspectionDate DATE NULL DEFAULT  '2000/01/01'," +
                    "OutgoingInspectionDate DATE NULL DEFAULT '2000/01/01'," +
                    "RentalAmount1 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ValidFrom1 DATE NULL DEFAULT '2000/01/01'," +
                    "ValidTo1 DATE NULL DEFAULT '2000/01/01'," +
                    "ValidFrom2 DATE NULL DEFAULT '2000/01/01'," +
                    "RentalAmount2 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ValidTo2 DATE NULL DEFAULT '2000/01/01'," +
                    "RentalAmount3 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ValidFrom3 DATE NULL DEFAULT '2000/01/01'," +
                    "ValidTo3 DATE NULL DEFAULT '2000/01/01'," +
                    "RentalAmount4 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ValidFrom4 DATE NULL DEFAULT '2000/01/01'," +
                    "ValidTo4 DATE NULL DEFAULT '2000/01/01'," +
                    "RentalAmount5 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ValidFrom5 DATE NULL DEFAULT '2000/01/01'," +
                    "ValidTo5 DATE NULL DEFAULT '2000/01/01'," +
                    "DepositHeldMain DECIMAL(19, 2) NULL DEFAULT 0," +
                    "DepositReceivedOn DATE NULL DEFAULT '2000/01/01'," +
                    "AnnualEscelation DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalRentalAmount1 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositHeld1 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositReceived1 DATE NULL DEFAULT '2000/01/01'," +
                    "AdditionalAnnualEscelaton1 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalRentalAmount2 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositHeld2 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositReceived2 DATE NULL DEFAULT '2000/01/01'," +
                    "AdditionalAnnualEscelation2 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalRentalAmount3 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositHeld3 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositReceived3 DATE NULL DEFAULT '2000/01/01'," +
                    "AdditionalAnnualEscelation3 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalRentalAmount4 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositHeld4 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositReceived4 DATE NULL DEFAULT '2000/01/01'," +
                    "AdditionalAnnualEscelation4 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalRentalAmount5 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositHeld5 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "AdditionalDepositReceived5 DATE NULL DEFAULT '2000/01/01'," +
                    "AdditionalAnnualEscelation5 DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ContractPath VARCHAR(945) NULL," +
                    "FrontViewPath VARCHAR(945) NULL," +
                    "VideoPath VARCHAR(945) NULL," +
                    "LatePaymentFee DECIMAL(19, 2) NULL DEFAULT 0," +
                    "EarlySettlementFee DECIMAL(19, 2) NULL DEFAULT 0," +
                    "ContractEndingEmail VARCHAR(245) NULL," +
                    "ContractEndingPeriod INT(11) NULL DEFAULT 2," +
                    "PriceChangeEmail VARCHAR(245) NULL," +
                    "PriceChangePeriod INT(11) NULL DEFAULT 2," +
                    "PRIMARY KEY(idx)); ",
            @"ALTER TABLE tbltillsettings ADD COLUMN customer_discount_used TINYINT NULL DEFAULT 0 AFTER pos_reference_used; ",
            @"ALTER TABLE `tblrental` ADD COLUMN `CustomerCode` VARCHAR(45) NULL AFTER `Store`; ",
            @"ALTER TABLE tblrental ADD COLUMN Store VARCHAR(500) NULL AFTER PriceChangePeriod; ",
            @"ALTER TABLE `tblcombined_special_items` ADD COLUMN `special_id` INT(11) NULL AFTER `qty`; ",
            @"ALTER TABLE `tblcombined_special_items` ADD COLUMN `normal_price` DECIMAL(19, 2) NULL AFTER `special_id`; ",
            @"ALTER TABLE `tblcombined_special_items` CHANGE COLUMN `idx` `idx` INT NOT NULL , DROP PRIMARY KEY; ",
            @"ALTER TABLE tbljournalentryparameters ADD COLUMN printer_name VARCHAR(1000) NULL DEFAULT 'Microsoft Print to PDF' AFTER last_year;",
            @"ALTER TABLE tblreportsettings ADD COLUMN user VARCHAR(1000) NULL AFTER sequence_doc;",
            @"ALTER TABLE tblreportsettings ADD COLUMN period_from VARCHAR(1000) NULL, ADD COLUMN period_to VARCHAR(1000) NULL;",
            @"ALTER TABLE tblreportsettings ADD COLUMN range_re VARCHAR(1000) NULL;",
            @"CREATE TABLE IF NOT EXISTS `tblmultibarcodes` (`id` int NOT NULL AUTO_INCREMENT, `item_code` varchar(100) DEFAULT NULL, `barcode` varchar(100) DEFAULT NULL, PRIMARY KEY (`id`)) ",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `multibarcode_used` TINYINT NULL DEFAULT 0 AFTER `pos_reference_used`; ",
            @"ALTER TABLE tblreportsettings ADD COLUMN last_year INT NULL DEFAULT 0;",
            @"ALTER TABLE tblreportsettings ADD COLUMN cat_from VARCHAR(1000) NULL AFTER last_year,ADD COLUMN cat_to VARCHAR(1000) NULL AFTER cat_from;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `serialNumber` `serialNumber` VARCHAR(100) NULL DEFAULT '', CHANGE COLUMN `unit` `unit` VARCHAR(25) NULL DEFAULT '', CHANGE COLUMN `tax_type` `tax_type` VARCHAR(10) NULL DEFAULT '001', CHANGE COLUMN `rep_code` `rep_code` VARCHAR(10) NULL DEFAULT '';",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPProcessInventoryJournal INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPProcessIBT INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsGeneralLedger INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsCustomers INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsSuppliers INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsInventory INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsPOS INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsLaybye INT NULL  default 0;",
            @"ALTER TABLE tblusergroups ADD COLUMN ERPReportsPayouts INT NULL  default 0;",
            @"ALTER TABLE `tblsalesheader` CHANGE COLUMN `eft` `eft` DECIMAL(19,3) NULL DEFAULT 0.000 ;",
            @"ALTER TABLE `tblsalesheader` CHANGE COLUMN `reference_1` `reference_1` VARCHAR(150) NULL DEFAULT '' ,CHANGE COLUMN `reference_2` `reference_2` VARCHAR(150) NULL DEFAULT '';",
            @"ALTER TABLE `tblledger` CHANGE COLUMN `BalanceThis01` `BalanceThis01` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis02` `BalanceThis02` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis03` `BalanceThis03` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis04` `BalanceThis04` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis05` `BalanceThis05` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis06` `BalanceThis06` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis07` `BalanceThis07` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis08` `BalanceThis08` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis09` `BalanceThis09` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis10` `BalanceThis10` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis11` `BalanceThis11` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis12` `BalanceThis12` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceThis13` `BalanceThis13` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast01` `BalanceLast01` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast02` `BalanceLast02` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast03` `BalanceLast03` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast04` `BalanceLast04` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast05` `BalanceLast05` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast06` `BalanceLast06` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast07` `BalanceLast07` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast08` `BalanceLast08` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast09` `BalanceLast09` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast10` `BalanceLast10` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast11` `BalanceLast11` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast12` `BalanceLast12` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BalanceLast13` `BalanceLast13` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis01` `BudgetThis01` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis02` `BudgetThis02` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis03` `BudgetThis03` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis04` `BudgetThis04` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis05` `BudgetThis05` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis06` `BudgetThis06` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis07` `BudgetThis07` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis08` `BudgetThis08` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis09` `BudgetThis09` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis10` `BudgetThis10` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis11` `BudgetThis11` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis12` `BudgetThis12` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetThis13` `BudgetThis13` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast01` `BudgetLast01` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast02` `BudgetLast02` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast03` `BudgetLast03` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast04` `BudgetLast04` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast05` `BudgetLast05` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast06` `BudgetLast06` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast07` `BudgetLast07` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast08` `BudgetLast08` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast09` `BudgetLast09` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast10` `BudgetLast10` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast11` `BudgetLast11` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast12` `BudgetLast12` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetLast13` `BudgetLast13` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext01` `BudgetNext01` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext02` `BudgetNext02` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext03` `BudgetNext03` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext04` `BudgetNext04` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext05` `BudgetNext05` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext06` `BudgetNext06` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext07` `BudgetNext07` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext08` `BudgetNext08` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext09` `BudgetNext09` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext10` `BudgetNext10` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext11` `BudgetNext11` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext12` `BudgetNext12` DECIMAL(65,2) NULL DEFAULT '0.00' ,CHANGE COLUMN `BudgetNext13` `BudgetNext13` DECIMAL(65,2) NULL DEFAULT '0.00' ;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `status` VARCHAR(45) NULL DEFAULT 'pending';",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `error_send` INT NULL DEFAULT 0;",
            @"CREATE TABLE IF NOT EXISTS tblintergritycheck (`ID` INT NOT NULL AUTO_INCREMENT,`code` VARCHAR(45) NULL,`qty_sold` DECIMAL(65,3) NULL DEFAULT 0.00,`qty_buy` DECIMAL(65,3) NULL DEFAULT 0.00,`qty_purchase` DECIMAL(65,3) NULL DEFAULT 0.00,`qty_purch` DECIMAL(65,3) NULL DEFAULT 0.00,`store` VARCHAR(45) NULL DEFAULT '001',PRIMARY KEY (`ID`));",
            @"DROP VIEW IF EXISTS view_inteegrity_check; CREATE VIEW view_inteegrity_check AS SELECT code, m.description_1, qty_sold, qty_buy, qty_purchase, qty_purch, store, type FROM tblintergritycheck i JOIN tblinventory m ON i.code=m.item_code;;",
            @"DROP VIEW IF EXISTS sales_per_supplier; CREATE VIEW sales_per_supplier as select a.item_code, a.description as item_description, b.supplier_code as supp_code, c.description as supp_name, a.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name, sum(a.quantity) as qty_sold, sum(a.incl_line_total) as incl_total, sum(a.incl_line_total) - sum(a.tax) as excl_total, cost_price * sum(quantity) as excl_price_total, " +
                "(sum(a.incl_line_total) - sum(a.tax)) - (cost_price * sum(quantity)) as gpamnt, (((sum(a.incl_line_total) - sum(a.tax)) - (cost_price * sum(quantity))) / (sum(a.incl_line_total) - sum(a.tax))) * 100 as gpperc, " +
                "b.opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 - qty_sell_this_01 - qty_sell_this_02 - qty_sell_this_03 - qty_sell_this_04 - qty_sell_this_05 - qty_sell_this_06 - qty_sell_this_07 - qty_sell_this_08 - qty_sell_this_09 - qty_sell_this_10 - qty_sell_this_11 - qty_sell_this_12 - qty_sell_this_13 as soh, a.sale_date " +
                "from tblsaleslines as a join tblmultistoretrn as b on (a.item_code = b.item_code and a.store = b.store_code) join tblsuppliers as c on b.supplier_code = c.Code JOIN tblmultistore as m ON a.store = m.code " +
                "WHERE a.doc_type = 1 GROUP BY a.item_code, a.sale_date; ",
            @"ALTER TABLE `tblcashup` ADD COLUMN `CashTotal` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `store`; ",
            @"ALTER TABLE `tblcashup` CHANGE COLUMN `tillNum` `tillNum` VARCHAR(20) CHARACTER SET 'utf8mb4' COLLATE 'utf8mb4_bin' NULL DEFAULT '001' ;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `A4Printer` VARCHAR(245) NULL DEFAULT 'None' AFTER `customer_discount_used`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `case_groups_used` TINYINT NULL DEFAULT 0 AFTER `A4Printer`;",
            @"ALTER TABLE `tblparameters` ADD COLUMN `4custaPath` VARCHAR(500) NULL DEFAULT '';",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `legendused` TINYINT NULL DEFAULT 0;",
            @"ALTER TABLE `tblinventory` CHANGE COLUMN `net_mass` `net_mass` DECIMAL(10,3) NULL DEFAULT 0.00 ;",
            @"ALTER TABLE `tbllaybyeparms` CHANGE COLUMN `Uselaybye` `Uselaybye` INT NULL DEFAULT 0, CHANGE COLUMN `ChargeFee` `ChargeFee` DECIMAL(10,2) NULL DEFAULT 0.00, CHANGE COLUMN `DueDateMethod` `DueDateMethod` TINYINT NULL DEFAULT 0, CHANGE COLUMN `Store` `Store` VARCHAR(3) NULL DEFAULT '001';",
            @"ALTER TABLE `tblparameters` CHANGE COLUMN `defult_vat` `defult_vat` VARCHAR(45) NULL DEFAULT '001';",
            @"ALTER TABLE `tblloyaltypoints` CHANGE COLUMN `DebtorCategory` `DebtorCategory` VARCHAR(45) NULL DEFAULT '001' ;",
            @"CREATE TABLE IF NOT EXISTS `tbllegendpeople` ( `legendpeopleused` TINYINT NULL DEFAULT 0, `host` VARCHAR(100) NULL, `database` VARCHAR(100) NULL, `username` VARCHAR(100) NULL, `password` VARCHAR(100) NULL, `port` VARCHAR(100) NULL);",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `isSpecial` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblreportlines` ADD COLUMN `isSpecial` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `discount` DECIMAL(23,3) NULL DEFAULT 0.000 AFTER `isSpecial`;",
            @"ALTER TABLE `tblreportheader` ADD COLUMN `isSpecial` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `isSpecial` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `pay_type` VARCHAR(100) NULL AFTER `discount`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `discount_perc` DECIMAL(60,2) NULL DEFAULT 0.00 AFTER `pay_type`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `case_groups_used` TINYINT NULL DEFAULT 0 AFTER `A4Printer`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `A4PrinterQty` INT NULL DEFAULT 1 AFTER `case_groups_used`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `language_used` VARCHAR(45) NULL DEFAULT 'en' AFTER `A4PrinterQty`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `InvoiceQty` INT NULL DEFAULT 1 AFTER `language_used`,ADD COLUMN `PickingQty` INT NULL DEFAULT 1 AFTER `InvoiceQty`;",
            @"ALTER TABLE `tblvoids` ADD COLUMN `type` VARCHAR(45) NULL DEFAULT '' AFTER `status`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `tabNr` VARCHAR(45) NULL AFTER `customer`;",
            @"ALTER TABLE `tblsaved_sales` ADD COLUMN `inUse` TINYINT NULL DEFAULT 0 AFTER `cellphone`,ADD COLUMN `till` VARCHAR(45) NULL AFTER `inUse`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `allowOvertender` TINYINT NULL DEFAULT 0 AFTER `PickingQty`;",
            @"ALTER TABLE `tblledger` ADD COLUMN `till_1` INT NULL DEFAULT 0 AFTER `SendToStore`, ADD COLUMN `till_2` INT NULL DEFAULT 0 AFTER `till_1`,ADD COLUMN `till_3` INT NULL DEFAULT 0 AFTER `till_2`,ADD COLUMN `till_4` INT NULL DEFAULT 0 AFTER `till_3`,ADD COLUMN `till_5` INT NULL DEFAULT 0 AFTER `till_4`,ADD COLUMN `till_6` INT NULL DEFAULT 0 AFTER `till_5`,ADD COLUMN `till_7` INT NULL DEFAULT 0 AFTER `till_6`,ADD COLUMN `till_8` INT NULL DEFAULT 0 AFTER `till_7`,ADD COLUMN `till_9` INT NULL DEFAULT 0 AFTER `till_8`,ADD COLUMN `till_10` INT NULL DEFAULT 0 AFTER `till_9`;",
            @"ALTER TABLE `tblintergritycheck` ADD COLUMN `type` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblintergritycheck` ADD COLUMN `period` VARCHAR(2);",
            @"CREATE TABLE `tblsalesrepchanges` (`ID` INT NOT NULL AUTO_INCREMENT,`date` DATE NULL,`time` TIME NULL,`user` VARCHAR(100) NULL,`from_code` VARCHAR(100) NULL,`to_code` VARCHAR(100) NULL,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPChangeRep` INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS view_no_seller_purchaser; CREATE VIEW view_no_seller_purchaser as SELECT a.item_code, i.description_1, c.description as category, a.store_code, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store, a.last_purchase_date, a.last_sale_date  from tblmultistoretrn as a join tblinventory as i on a.item_code = i.item_code join tblmultistore as m on a.store_code = m.code join tblinventorycategory as c on i.category_main = c.code where i.blocked = 0",
            @"ALTER TABLE `tbljournals` ADD COLUMN `DateCaptured` DATE NULL;",
            @"ALTER TABLE `tblrental` ADD COLUMN `LesseEmail` VARCHAR(345) NULL AFTER `CustomerCode`, ADD COLUMN `Type` VARCHAR(45) NULL AFTER `LesseEmail`;",
            @"ALTER TABLE `tblmatch` ADD COLUMN `doc_type` CHAR(3) NULL AFTER `store`,  ADD COLUMN `total` DECIMAL(18,3) NULL AFTER `doc_type`,  ADD COLUMN `sale_date` DATE NULL AFTER `total`, ADD COLUMN `link_doc` VARCHAR(100) NULL DEFAULT '' AFTER `sale_date`,  CHANGE COLUMN `amount_paid` `amount_paid` DECIMAL(18,3) NULL DEFAULT '0.00' , CHANGE COLUMN `unpaid` `unpaid` DECIMAL(18,3) NULL DEFAULT '0.00' ;",
            @"DROP TRIGGER IF EXISTS `tblsalesheader_AFTER_INSERT`;",
            @"CREATE TABLE `tblstores` (
              `store_code` varchar(10) NOT NULL,
              `store_name` varchar(100) DEFAULT NULL,
              `api_key_hash` varchar(255) DEFAULT NULL,
              `is_active` tinyint DEFAULT '1',
              PRIMARY KEY (`store_code`)
            )",
            @"INSERT INTO `tblstores`
            (
                `store_code`,
                `store_name`,
                `api_key_hash`,
                `is_active`
            )
            SELECT
                '001',
                'Main Store',
                '$2a$11$gapVp7mnD2DC3ozmXNO0.uB/VEZJNLgcDpikSLeamzxtaEfZeHoKO',
                '1'
            WHERE NOT EXISTS
            (
                SELECT 1 
                FROM `tblstores`
            );",
            @"CREATE TRIGGER `tblsalesheader_AFTER_INSERT` AFTER INSERT ON `tblsalesheader` FOR EACH ROW BEGIN " +
                    "if new.doc_type = 1 then insert into tblmatch(customer, doc_number, amount_paid, check_sel, unpaid, store, doc_type, total, sale_date) " +
                    "values(new.customer, new.doc_number, (new.cash + new.credit_card + new.eft - new.change_amnt), 0, new.total_incl - (new.cash + new.credit_card + new.eft), new.store, new.doc_type, new.total_incl, new.sale_date); " +
                    "elseif new.doc_type = 2 then " +
                    "update tblmatch SET amount_paid = amount_paid + (-new.total_incl) WHERE doc_number = new.reference_1; " +
                    "insert into tblmatch(customer, doc_number, amount_paid, check_sel, unpaid, store, doc_type, total, sale_date, link_doc) " +
                    "values(new.customer, new.doc_number, 0, 0, 0, new.store, new.doc_type, new.total_incl, new.sale_date, new.reference_2); " +
                    "elseif new.doc_type = 10 then insert into tblmatch(supplier, doc_number, amount_paid, check_sel, unpaid, store, doc_type, total, sale_date) " +
                    "values(new.supplier_num, new.doc_number, 0, 0, new.total_incl, new.store, new.doc_type, new.total_incl, new.sale_date); " +
                    "elseif new.doc_type = 11 then " +
                    "update tblmatch SET amount_paid = amount_paid + (-new.total_incl) WHERE doc_number = new.reference_1; " +
                    "insert into tblmatch(supplier, doc_number, amount_paid, check_sel, unpaid, store, doc_type, total, sale_date, link_doc) " +
                    "values(new.supplier_num, new.doc_number, 0, 0, 0, new.store, new.doc_type, new.total_incl, new.sale_date, new.reference_1); " +
                    "elseif new.doc_type = 6 then insert into tblmatch(customer, doc_number, amount_paid, check_sel, unpaid, store, doc_type, total, sale_date) "+
                    "values(new.customer, new.doc_number, 0, 0, new.total_incl, new.store, '300', -new.total_incl, new.sale_date);" +
                    "end if; END",
            @"CREATE TABLE `tblserialnumbers` (`idx` int NOT NULL AUTO_INCREMENT, `item_code` varchar(45) DEFAULT NULL,  `serial_number` varchar(55) DEFAULT NULL,  `invoice_number` varchar(55) DEFAULT NULL,  `store` varchar(3) DEFAULT NULL,  `used` tinyint DEFAULT '0',  `customer` varchar(45) DEFAULT NULL,  `returned` tinyint DEFAULT '0',  `date_bought` datetime DEFAULT NULL,  `date_sold` datetime DEFAULT NULL,  `date_returned` datetime DEFAULT NULL,  `enabled` tinyint DEFAULT '1',  PRIMARY KEY(`idx`),  UNIQUE KEY `serial_number_UNIQUE` (`serial_number`)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPSerialAddEdit` INT NULL DEFAULT 0 AFTER `ERPChangeRep`;",
            @"DROP VIEW IF EXISTS view_open_item_statement; CREATE VIEW `view_open_item_statement` AS " +
                    "SELECT " +
                        "`tblmatch`.`ID` AS `ID`, " +
                        "`tblmatch`.`customer` AS `customer`, " +
                        "`tblmatch`.`supplier` AS `supplier`, " +
                        "`tblmatch`.`doc_number` AS `doc_number`, " +
                        "`tblmatch`.`amount_paid` AS `amount_paid`, " +
                        "`tblmatch`.`check_sel` AS `check_sel`, " +
                        "`tblmatch`.`unpaid` AS `unpaid`, " +
                        "`tblmatch`.`store` AS `store`, " +
                        "`tblmatch`.`doc_type` AS `doc_type`, " +
                        "`tblmatch`.`total` AS `total`, " +
                        "`tblmatch`.`sale_date` AS `sale_date`, " +
                        "`tblmatch`.`link_doc` AS `link_doc` " +
                    "FROM " +
                        "`tblmatch` " +
                    "ORDER BY COALESCE((SELECT " +
                                    "`t2`.`doc_number` " +
                                "FROM " +
                                    "`tblmatch` `t2` " +
                                "WHERE " +
                                    "(`t2`.`doc_number` = `tblmatch`.`link_doc`) " +
                                "LIMIT 1), " +
                            "`tblmatch`.`doc_number`) , `tblmatch`.`ID` , `tblmatch`.`sale_date` , `tblmatch`.`doc_number`",
            @"CREATE TABLE IF NOT EXISTS `tblhrtotals` ( " +
                    "`idx` int NOT NULL, " +
                    "`store_code` varchar(150) COLLATE utf8mb4_bin DEFAULT NULL, " +
                    "`gross_salary` decimal(19, 2) DEFAULT NULL, " +
                    "`loan` decimal(19, 2) DEFAULT NULL, " +
                    "`medical_aid` decimal(19, 2) DEFAULT NULL, " +
                    "`iou` decimal(19, 2) DEFAULT NULL, " +
                    "`uniform` decimal(19, 2) DEFAULT NULL, " +
                    "`rental` decimal(19, 2) DEFAULT NULL, " +
                    "`union` decimal(19, 2) DEFAULT NULL, " +
                    "`uif` decimal(19, 2) DEFAULT NULL, " +
                    "`paye` decimal(19, 2) DEFAULT NULL, " +
                    "`total_deductions` decimal(19, 2) DEFAULT NULL, " +
                    "`net_salary` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_uif` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_sdl` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_meibc_provident_fund` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_meibc_levies` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_meibc_sick_pay` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_meibc_dispute_resolution` decimal(19, 2) DEFAULT NULL, " +
                    "`cc_total` decimal(19, 2) DEFAULT NULL, " +
                    "`total_ctc` decimal(19, 2) DEFAULT NULL, " +
                    "`misc` decimal(19, 2) DEFAULT NULL, " +
                    "`cellphone` decimal(19, 2) DEFAULT NULL, " +
                    "`subsistance` decimal(19, 2) DEFAULT NULL, " +
                    "`deduct_meibc_pf` decimal(19, 2) DEFAULT NULL, " +
                    "`deduct_meibc_levies` decimal(19, 2) DEFAULT NULL, " +
                    "`deduct_meibc_sp` decimal(19, 2) DEFAULT NULL, " +
                    "`deduct_meibc_dr` decimal(19, 2) DEFAULT NULL, " +
                    "`non_taxable_income` decimal(19, 2) DEFAULT NULL, " +
                    "`backpay` decimal(19, 2) DEFAULT NULL, " +
                    "`bargaining_council` decimal(19, 2) DEFAULT NULL, " +
                    "`funeral_fund` decimal(19, 2) DEFAULT NULL, " +
                    "`incentive` decimal(19, 2) DEFAULT NULL, " +
                    "`incentive_payout` decimal(19, 2) DEFAULT NULL, " +
                    "`bonus` decimal(19, 2) DEFAULT NULL, " +
                    "`voids` decimal(19, 2) DEFAULT NULL, " +
                    "`cashup_shortages` decimal(19, 2) DEFAULT NULL, " +
                    "`promo_slips` decimal(19, 2) DEFAULT NULL, " +
                    "`breakages` decimal(19, 2) DEFAULT NULL, " +
                    "`balance` decimal(19, 2) DEFAULT NULL, " +
                    "`subsistance_deduct` decimal(19, 2) DEFAULT NULL, " +
                    "`funeral_fund_cc` decimal(19, 2) DEFAULT NULL, " +
                    "`enhanched_leave_pay` decimal(19, 2) DEFAULT NULL, " +
                    "`synced` tinyint default 0, " +
                    "`payroll_period` varchar(20) default null, " +
                    "`datetime` datetime default '1997-01-01 00:00:00', " +
                    "`user` varchar(50) default null, " +
                    "PRIMARY KEY(`idx`) " +
                    ") CHARSET = utf8mb4 COLLATE = utf8mb4_bin; ",
            @"ALTER TABLE `tblcustomers` CHANGE COLUMN `VatNumber` `VatNumber` VARCHAR(100) NULL DEFAULT '';",
            @"ALTER TABLE `tbljournals` ADD COLUMN `Discount` DECIMAL(30,3) NULL DEFAULT 0.00 AFTER `DateCaptured`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `promptA4` TINYINT NULL DEFAULT 0 AFTER `allowOvertender`;",
            @"CREATE TABLE `tblibtparameters` (`ID` INT NOT NULL AUTO_INCREMENT, `store_from` VARCHAR(45) NULL, `store_to` VARCHAR(45) NULL, PRIMARY KEY (`ID`));",
            @"CREATE TABLE `tblreportcategory` (`ID` INT NOT NULL AUTO_INCREMENT,`code` VARCHAR(100) NULL,`cat` VARCHAR(100) NULL,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `handling_fee_used` TINYINT NULL DEFAULT 0 AFTER `promptA4`,ADD COLUMN `handling_gl_code` VARCHAR(45) NULL AFTER `handling_fee_used`;",
            @"DROP VIEW IF EXISTS view_sales_store_gp; CREATE VIEW view_sales_store_gp AS SELECT s.store, m.CurrencySymbol, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, count(s.ID) As number_sale, (sum(incl_line_total)-sum(tax)) As excl_total, sum(tax) As total_tax, sum(incl_line_total) As incl_total, sum(cost_price*s.quantity) As total_cost, round(((sum(incl_line_total)-sum(tax))-sum(cost_price*s.quantity)), 2) As gp_amnt, round((((sum(incl_line_total)-sum(tax))-sum(cost_price*s.quantity))/(sum(incl_line_total)-sum(tax)))*100, 2) As gp_per, sale_date, s.category, s.customer, c.Category As CustomerCategoryCode, x.cust_cat_description As customer_category FROM tblsaleslines s JOIN tblmultistore m ON s.store=m.code JOIN tblcustomers c ON s.customer=c.Code JOIN tblcustomercategories x ON c.Category=x.cust_cat_code WHERE doc_type in (1, 2) GROUP BY s.store, s.sale_date, c.Category ORDER BY s.store;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `item_code` `item_code` VARCHAR(100) NULL DEFAULT NULL;",
            @"ALTER TABLE `tblreportlines` CHANGE COLUMN `item_code` `item_code` VARCHAR(100) NULL DEFAULT NULL;",
            @"ALTER TABLE `tblreportsaleslines` CHANGE COLUMN `item_code` `item_code` VARCHAR(100) NULL DEFAULT NULL;",
            @"ALTER TABLE `tblparameters` ADD COLUMN `normal_statement` INT NULL DEFAULT 0;",
            @"CREATE TABLE `tblcasegroupspecials` (`id` int NOT NULL,`description` varchar(100) DEFAULT NULL,`type` varchar(100) DEFAULT NULL,`date_from` datetime DEFAULT NULL,`date_to` datetime DEFAULT NULL,`qty_to_buy` decimal(19,2) DEFAULT NULL,`price_per_unit` varchar(45) DEFAULT NULL,PRIMARY KEY (`id`));",
            @"DROP VIEW IF EXISTS view_supplier_trans_summary; CREATE VIEW view_supplier_trans_summary AS SELECT s.doc_number, s.doc_type, s.doc_desc, s.sale_date, s.supplier_num, l.Description As supplier_name, s.total_tax, (s.total_incl-s.total_tax) As total_excl, s.total_incl, s.store, s.reference_1 FROM tblsalesheader s JOIN tblsuppliers l ON s.supplier_num=l.code AND s.store=l.Store WHERE s.doc_type in (10, 11, 13);",
            @"ALTER TABLE `tblibt` ADD COLUMN `doc_num` VARCHAR(100) NULL AFTER `Cost`;",
            @"CREATE TABLE `tblibtnumbers` (`ID` INT NOT NULL AUTO_INCREMENT, `number` INT NULL, PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `paidto` DATE NULL DEFAULT '2000-01-01' AFTER `category_type`,ADD COLUMN `enabled` TINYINT NULL DEFAULT 0 AFTER `paidto`,ADD COLUMN `supportpackage` VARCHAR(245) DEFAULT '' AFTER `enabled`,ADD COLUMN `support` TINYINT NULL DEFAULT 0 AFTER `supportpackage`,ADD COLUMN `nrofdevices` VARCHAR(45) NULL DEFAULT 0 AFTER `support`;",
            @"ALTER TABLE `tblibt` ADD COLUMN `remark_description` VARCHAR(1000) NULL DEFAULT '' AFTER `doc_num`;",
            @"DROP VIEW IF EXISTS view_ibt_reports; CREATE VIEW view_ibt_reports AS SELECT b.ItemCode, CASE WHEN b.ItemCode='.' THEN 'X' ELSE '' END AS received_mark, CASE WHEN i.description_1 IS NULL THEN b.remark_description ELSE i.description_1 END AS description_1, CASE WHEN i.unit_size IS NULL THEN '' ELSE i.unit_size END AS unit_size, CASE WHEN round(i.net_mass*b.Qty, 2) IS NULL THEN 0.00 ELSE round(i.net_mass*b.Qty, 2) END As net_mass, b.Type, b.Qty, b.StoreFrom, b.StoreTo, b.Date, b.UserID, u.description as username, b.Ref, b.Cost, b.doc_num, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name_from, m.address_1 As store_from_add1, m.address_2 As store_from_add2, m.address_3 As store_from_add3, m.address_4 As store_from_add4, m.address_5 As store_from_add5, m.address_6 As store_from_add6, m.address_7 As store_from_add7, m.address_8 As store_from_add8, m.Info1 As from_info_1, m.Info2 As from_info_2, m.Info3 As from_info_3, m.Info4 As from_info_4, m.Info5 As from_info_5, CASE WHEN x.alias IS NULL OR x.alias = '' THEN x.description ELSE x.alias END As store_name_to, x.address_1 As store_to_add1, x.address_2 As store_to_add2, x.address_3 As store_to_add3, x.address_4 As store_to_add4, x.address_5 As store_to_add5, x.address_6 As store_to_add6, x.address_7 As store_to_add7, x.address_8 As store_to_add8, x.Info1 As to_info_1, x.Info2 As to_info_2, x.Info3 As to_info_3, x.Info4 As to_info_4, x.Info5 As to_info_5 FROM tblibt b LEFT JOIN tblinventory i ON b.ItemCode=i.item_code JOIN tblmultistore m ON b.StoreFrom=m.code JOIN tblmultistore x ON b.StoreTo=x.code JOIN tblusers u ON b.UserID=u.username WHERE Type=3;",
            @"ALTER TABLE `tblparameters` ADD COLUMN `use_br` INT NULL DEFAULT 0 AFTER `normal_statement`;",
            @"CREATE TABLE `tblitembreaker` (`ID` INT NOT NULL AUTO_INCREMENT,`item_code` VARCHAR(100) NULL,`main_item` VARCHAR(100) NULL,`qty` DECIMAL(10,2) NULL DEFAULT 0.00,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `BaseCurrency` VARCHAR(45) NULL DEFAULT 'ZAR';",
            @"ALTER TABLE `tblparameters` ADD COLUMN `use_inclusive` INT NULL DEFAULT 0 AFTER `use_br`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `weight` DECIMAL(19,2) NULL AFTER `tabNr`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `isSpecial` tinyint DEFAULT 0 NULL;",
            @"DROP VIEW IF EXISTS view_sales_summary_by_item_customer; CREATE VIEW view_sales_summary_by_item_customer AS SELECT m.CurrencySymbol AS CurrencySymbol, l.item_code AS item_code, l.description AS Description, l.quantity AS Quantity, l.excl_price AS ExclPrice, l.incl_price AS InclPrice, l.tax AS Tax, (l.incl_line_total - l.tax) AS ExclusiveTotal, l.incl_line_total AS InclLineTotal, l.category AS category, l.sale_date AS sale_date, l.store AS store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END AS StoreDesc, l.doc_type AS doc_type, l.customer AS customer, c.Description AS customer_name, t.cust_cat_description AS customer_category, l.cost_price AS cost_price, (CASE WHEN (l.doc_type = 2) THEN -((l.cost_price * l.quantity)) ELSE (l.cost_price * l.quantity) END) AS total_cost, ((l.excl_price * l.quantity) - (l.cost_price * l.quantity)) AS gp_amnt, ((((l.excl_price * l.quantity) - (l.cost_price * l.quantity)) / (l.excl_price * l.quantity)) * 100) AS gp_per, (l.cost_price * (CASE WHEN (l.doc_type = 1) THEN l.quantity WHEN (l.doc_type = 2) THEN -(l.quantity) END)) AS CostTotalAmnt FROM tblsaleslines l JOIN tblmultistore m ON l.store = m.code JOIN tblcustomers c ON l.customer = c.code AND l.store = c.store JOIN tblcustomercategories t ON t.cust_cat_code = c.Category JOIN tblparameters p WHERE (l.doc_type IN (1, 2)) and l.type = 'I'",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `termsConditions` TINYINT NULL DEFAULT 0 AFTER `handling_gl_code`;",
            @"ALTER TABLE `tbljournalentry` ADD COLUMN `Status` INT NULL DEFAULT 0 AFTER `Store`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `alias` VARCHAR(150) NULL DEFAULT '' AFTER `BaseCurrency`;",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPEnableDisableCust` INT NULL DEFAULT 0 AFTER `ERPSerialAddEdit`",
            @"ALTER TABLE `tblparameters` ADD COLUMN `update_db` INT NULL DEFAULT 0 AFTER `use_inclusive`;",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `vat_sales_tax_type` VARCHAR(4) NULL DEFAULT '001' AFTER `t50`, ADD COLUMN `vat_purchase_tax_type` VARCHAR(4) NULL DEFAULT '001' AFTER `vat_sales_tax_type`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `systemCulture` VARCHAR(45) NULL DEFAULT 'en-ZA' AFTER `BaseCurrency`;",
            @"ALTER TABLE `tblmulticurrency` ADD COLUMN `CurrencyCode` VARCHAR(45) NULL DEFAULT 'ZAR' AFTER `Allow`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `currencyNumber` VARCHAR(45) NULL DEFAULT '001' AFTER `systemCulture`;",
            @"ALTER TABLE `tblledgertrn` ADD COLUMN `ExchangeRate` DECIMAL(18,4) NULL DEFAULT 1.0000 AFTER `TaxReport`;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `BalanceRateThis01` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis02` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis03` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis04` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis05` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis06` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis07` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis08` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis09` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast01` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast02` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast03` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast04` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast05` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast06` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast07` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast08` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast09` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRate` DECIMAL(60,3) NULL DEFAULT 0.000;",
            @"ALTER TABLE `tblledger` ADD COLUMN `BalanceRateThis01` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis02` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis03` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis04` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis05` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis06` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis07` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis08` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis09` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast1` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast2` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast3` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast4` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast5` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast6` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast7` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast8` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast9` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRate` DECIMAL(60,3) NULL DEFAULT 0.000;",
            @"ALTER TABLE `tblsuppliers` ADD COLUMN `BalanceRateThis01` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis02` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis03` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis04` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis05` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis06` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis07` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis08` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis09` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateThis13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast01` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast02` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast03` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast04` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast05` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast06` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast07` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast08` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast09` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast10` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast11` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast12` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRateLast13` DECIMAL(60,3) NULL DEFAULT 0.000, ADD COLUMN `BalanceRate` DECIMAL(60,3) NULL DEFAULT 0.000;",
            @"ALTER TABLE `tbltaxtrans` ADD COLUMN `exchange_rate` DECIMAL(19,3) NULL DEFAULT 0.000 AFTER `tax_amnt`;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `SaleBalanceRateThis01` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `BalanceRate`, ADD COLUMN `SaleBalanceRateThis02` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis01`, ADD COLUMN `SaleBalanceRateThis03` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis02`, ADD COLUMN `SaleBalanceRateThis04` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis03`, ADD COLUMN `SaleBalanceRateThis05` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis04`, ADD COLUMN `SaleBalanceRateThis06` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis05`, ADD COLUMN `SaleBalanceRateThis07` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis06`, ADD COLUMN `SaleBalanceRateThis08` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis07`, ADD COLUMN `SaleBalanceRateThis09` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis08`, ADD COLUMN `SaleBalanceRateThis10` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis09`, ADD COLUMN `SaleBalanceRateThis11` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis10`, ADD COLUMN `SaleBalanceRateThis12` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis11`, ADD COLUMN `SaleBalanceRateThis13` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis12`, ADD COLUMN `SaleBalanceRatelast01` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRateThis13`, ADD COLUMN `SaleBalanceRatelast02` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast01`, ADD COLUMN `SaleBalanceRatelast03` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast02`, ADD COLUMN `SaleBalanceRatelast04` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast03`, ADD COLUMN `SaleBalanceRatelast05` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast04`, ADD COLUMN `SaleBalanceRatelast06` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast05`, ADD COLUMN `SaleBalanceRatelast07` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast06`, ADD COLUMN `SaleBalanceRatelast08` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast07`, ADD COLUMN `SaleBalanceRatelast09` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast08`, ADD COLUMN `SaleBalanceRatelast10` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast09`, ADD COLUMN `SaleBalanceRatelast11` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast10`, ADD COLUMN `SaleBalanceRatelast12` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast11`, ADD COLUMN `SaleBalanceRatelast13` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `SaleBalanceRatelast12`;",
            @"ALTER TABLE `tblsuppliers` ADD COLUMN `PurchBalanceThis01` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `BalanceRate`, ADD COLUMN `PurchBalanceThis02` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis01`, ADD COLUMN `PurchBalanceThis03` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis02`, ADD COLUMN `PurchBalanceThis04` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis03`, ADD COLUMN `PurchBalanceThis05` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis04`, ADD COLUMN `PurchBalanceThis06` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis05`, ADD COLUMN `PurchBalanceThis07` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis06`, ADD COLUMN `PurchBalanceThis08` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis07`, ADD COLUMN `PurchBalanceThis09` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis08`, ADD COLUMN `PurchBalanceThis10` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis09`, ADD COLUMN `PurchBalanceThis11` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis10`, ADD COLUMN `PurchBalanceThis12` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis11`, ADD COLUMN `PurchBalanceThis13` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis12`, ADD COLUMN `PurchBalanceLast01` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceThis13`, ADD COLUMN `PurchBalanceLast02` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast01`, ADD COLUMN `PurchBalanceLast03` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast02`, ADD COLUMN `PurchBalanceLast04` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast03`, ADD COLUMN `PurchBalanceLast05` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast04`, ADD COLUMN `PurchBalanceLast06` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast05`, ADD COLUMN `PurchBalanceLast07` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast06`, ADD COLUMN `PurchBalanceLast08` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast07`, ADD COLUMN `PurchBalanceLast09` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast08`, ADD COLUMN `PurchBalanceLast10` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast09`, ADD COLUMN `PurchBalanceLast11` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast10`, ADD COLUMN `PurchBalanceLast12` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast11`, ADD COLUMN `PurchBalanceLast13` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `PurchBalanceLast12`;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `int_tax` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `error_send`,ADD COLUMN `int_total` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `int_tax`,ADD COLUMN `int_pay` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `int_total`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `int_line_excl` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `smart`,ADD COLUMN `int_line_incl` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `int_line_excl`,ADD COLUMN `int_line_tax` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `int_line_incl`,ADD COLUMN `int_line_total` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `int_line_tax`;",
            @"ALTER TABLE `tblparameters` ADD COLUMN `exchange_rate_key` VARCHAR(100) NULL DEFAULT '';",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `ck_number` VARCHAR(100) NULL DEFAULT '' AFTER `SaleBalanceRatelast13`; ",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPCustomerDoc` INT NULL DEFAULT 0 AFTER `ERPEnableDisableCust`,ADD COLUMN `ERPCustomerAnalysis` INT NULL DEFAULT 0 AFTER `ERPCustomerDoc`,ADD COLUMN `ERPCustomerDetailedLedger` INT NULL DEFAULT 0 AFTER `ERPCustomerAnalysis`,ADD COLUMN `ERPCustomerBalance` INT NULL DEFAULT 0 AFTER `ERPCustomerDetailedLedger`,ADD COLUMN `ERPOutstandingQuote` INT NULL DEFAULT 0 AFTER `ERPCustomerBalance`,ADD COLUMN `ERPCustomerMonthly` INT NULL DEFAULT 0 AFTER `ERPOutstandingQuote`,ADD COLUMN `ERPCustomerList` INT NULL DEFAULT 0 AFTER `ERPCustomerMonthly`,ADD COLUMN `ERPCreditLimit` INT NULL DEFAULT 0 AFTER `ERPCustomerList`;",
            @"CREATE TABLE `tblsystemversion` (`ID` INT NOT NULL AUTO_INCREMENT,`date` DATE NULL,`time` TIME NULL,`user_name` VARCHAR(100) NULL,`version` VARCHAR(100) NULL,`new_version` VARCHAR(100) NULL,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `first_sale_date` DATE NULL DEFAULT '2000-01-01';",
            @"DROP VIEW IF EXISTS view_customer_create; CREATE VIEW view_customer_create AS SELECT c.Code, c.Description, m.CurrencySymbol, c.Category, cx.cust_cat_description, c.SalesBal01, c.SalesBal02, c.SalesBal03, c.SalesBal04, c.SalesBal05, c.SalesBal06, c.SalesBal07, c.SalesBal08, c.SalesBal09, c.SalesBal10, c.SalesBal11, c.SalesBal12, c.SalesBal13, c.LastSalesBal01, c.LastSalesBal02, c.LastSalesBal03, c.LastSalesBal04, c.LastSalesBal05, c.LastSalesBal06, c.LastSalesBal07, c.LastSalesBal08, c.LastSalesBal09, c.LastSalesBal10, c.LastSalesBal11, c.LastSalesBal12, c.LastSalesBal13, c.Address01, c.Address02, c.Address03, c.Address04, c.Address05, c.Address06, c.Address07, c.Address08, c.Address09, c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3, c.PhysicalAddress4, c.PhysicalAddress5, c.PhysicalAddress6, c.PhysicalAddress7, c.PhysicalAddress8, c.PhysicalAddress9, c.TaxCode, c.DiscountType, c.Blocked, c.Discount, c.Creditlimit, c.PriceRegime, c.Cellphone, c.Tel, c.Fax, c.Email, c.TaxRef, c.UpdatedOn, c.first_sale_date, c.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As StoreName, c.SalesRep, COALESCE(s.Description, '') As SalesManName, c.CustomerName, c.VatNumber, c.Birthday FROM tblcustomers c JOIN tblmultistore m ON c.Store=m.code LEFT JOIN tblsalesman s ON c.SalesRep=s.Code JOIN tblcustomercategories cx ON c.Category=cx.cust_cat_code;",
            @"CREATE TABLE `tblsmallestdenominations` ( `idx` int NOT NULL AUTO_INCREMENT,  `denomination` decimal(19, 2) DEFAULT NULL,  `Currency` varchar(45) DEFAULT NULL,  `description` varchar(45) DEFAULT NULL,  PRIMARY KEY(`idx`)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;",
            @"DROP VIEW IF EXISTS headcount_per_hour; CREATE VIEW headcount_per_hour as SELECT COUNT(doc_number) AS HeadCount,    HOUR(sale_time) AS Hour, sale_date, store FROM tblsalesheader WHERE doc_type = 1 GROUP BY store , sale_date , HOUR(sale_time)",
            @"DROP VIEW IF EXISTS headcount_per_category; CREATE VIEW headcount_per_category as SELECT COUNT(distinct(doc_number)) AS HeadCount, category, sale_date, store FROM tblsaleslines WHERE doc_type = 1 and type = 'I' GROUP BY store , sale_date , category",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `runSync` TINYINT NULL DEFAULT 0 AFTER `termsConditions`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `RoundTotalUp` TINYINT NULL DEFAULT 0 AFTER `CGUsesComPort`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `is_alias` VARCHAR(150) NULL DEFAULT '';",
            @"CREATE TABLE `tblhrsetup` (
  `idx` int NOT NULL AUTO_INCREMENT,
  `store` varchar(45) DEFAULT '',
  `gross_salary_from` varchar(45) DEFAULT '',
  `gross_salary_to` varchar(45) DEFAULT '',
  `gross_salary_dc` varchar(45) DEFAULT '',
  `loan_from` varchar(45) DEFAULT '',
  `loan_to` varchar(45) DEFAULT '',
  `loan_dc` varchar(45) DEFAULT '',
  `medical_aid_from` varchar(45) DEFAULT '',
  `medical_aid_to` varchar(45) DEFAULT '',
  `medical_aid_dc` varchar(45) DEFAULT '',
  `iou_from` varchar(45) DEFAULT '',
  `iou_to` varchar(45) DEFAULT '',
  `iou_dc` varchar(45) DEFAULT '',
  `uniform_from` varchar(45) DEFAULT '',
  `uniform_to` varchar(45) DEFAULT '',
  `uniform_dc` varchar(45) DEFAULT '',
  `rental_from` varchar(45) DEFAULT '',
  `rental_to` varchar(45) DEFAULT '',
  `rental_dc` varchar(45) DEFAULT '',
  `union_from` varchar(45) DEFAULT '',
  `union_to` varchar(45) DEFAULT '',
  `union_dc` varchar(45) DEFAULT '',
  `uif_from` varchar(45) DEFAULT '',
  `uif_to` varchar(45) DEFAULT '',
  `uif_dc` varchar(45) DEFAULT '',
  `paye_from` varchar(45) DEFAULT '',
  `paye_to` varchar(45) DEFAULT '',
  `paye_dc` varchar(45) DEFAULT '',
  `total_deductions_from` varchar(45) DEFAULT '',
  `total_deductions_to` varchar(45) DEFAULT '',
  `total_deductions_dc` varchar(45) DEFAULT '',
  `net_salary_from` varchar(45) DEFAULT '',
  `net_salary_to` varchar(45) DEFAULT '',
  `net_salary_dc` varchar(45) DEFAULT '',
  `cc_uif_from` varchar(45) DEFAULT '',
  `cc_uif_to` varchar(45) DEFAULT '',
  `cc_uif_dc` varchar(45) DEFAULT '',
  `cc_sdl_from` varchar(45) DEFAULT '',
  `cc_sdl_to` varchar(45) DEFAULT '',
  `cc_sdl_dc` varchar(45) DEFAULT '',
  `cc_meibc_provident_fund_from` varchar(45) DEFAULT '',
  `cc_meibc_provident_fund_to` varchar(45) DEFAULT '',
  `cc_meibc_provident_fund_dc` varchar(45) DEFAULT '',
  `cc_meibc_levies_from` varchar(45) DEFAULT '',
  `cc_meibc_levies_to` varchar(45) DEFAULT '',
  `cc_meibc_levies_dc` varchar(45) DEFAULT '',
  `cc_meibc_sick_pay_from` varchar(45) DEFAULT '',
  `cc_meibc_sick_pay_to` varchar(45) DEFAULT '',
  `cc_meibc_sick_pay_dc` varchar(45) DEFAULT '',
  `cc_meibc_dispute_resolution_from` varchar(45) DEFAULT '',
  `cc_meibc_dispute_resolution_to` varchar(45) DEFAULT '',
  `cc_meibc_dispute_resolution_dc` varchar(45) DEFAULT '',
  `cc_total_from` varchar(45) DEFAULT '',
  `cc_total_to` varchar(45) DEFAULT '',
  `cc_total_dc` varchar(45) DEFAULT '',
  `total_ctc_from` varchar(45) DEFAULT '',
  `total_ctc_to` varchar(45) DEFAULT '',
  `total_ctc_dc` varchar(45) DEFAULT '',
  `misc_from` varchar(45) DEFAULT '',
  `misc_to` varchar(45) DEFAULT '',
  `misc_dc` varchar(45) DEFAULT '',
  `cellphone_from` varchar(45) DEFAULT '',
  `cellphone_to` varchar(45) DEFAULT '',
  `cellphone_dc` varchar(45) DEFAULT '',
  `subsistance_from` varchar(45) DEFAULT '',
  `subsistance_to` varchar(45) DEFAULT '',
  `subsistance_dc` varchar(45) DEFAULT '',
  `deduct_meibc_pf_from` varchar(45) DEFAULT '',
  `deduct_meibc_pf_to` varchar(45) DEFAULT '',
  `deduct_meibc_pf_dc` varchar(45) DEFAULT '',
  `deduct_meibc_sp_from` varchar(45) DEFAULT '',
  `deduct_meibc_sp_to` varchar(45) DEFAULT '',
  `deduct_meibc_sp_dc` varchar(45) DEFAULT '',
  `deduct_meibc_dr_from` varchar(45) DEFAULT '',
  `deduct_meibc_dr_to` varchar(45) DEFAULT '',
  `deduct_meibc_dr_dc` varchar(45) DEFAULT '',
  `non_taxable_income_from` varchar(45) DEFAULT '',
  `non_taxable_income_to` varchar(45) DEFAULT '',
  `non_taxable_income_dc` varchar(45) DEFAULT '',
  `backpay_from` varchar(45) DEFAULT '',
  `backpay_to` varchar(45) DEFAULT '',
  `backpay_dc` varchar(45) DEFAULT '',
  `bargaining_council_from` varchar(45) DEFAULT '',
  `bargaining_council_to` varchar(45) DEFAULT '',
  `bargaining_council_dc` varchar(45) DEFAULT '',
  `funeral_fund_from` varchar(45) DEFAULT '',
  `funeral_fund_to` varchar(45) DEFAULT '',
  `funeral_fund_dc` varchar(45) DEFAULT '',
  `incentive_from` varchar(45) DEFAULT '',
  `incentive_to` varchar(45) DEFAULT '',
  `incentive_dc` varchar(45) DEFAULT '',
  `incentive_payout_from` varchar(45) DEFAULT '',
  `incentive_payout_to` varchar(45) DEFAULT '',
  `incentive_payout_dc` varchar(45) DEFAULT '',
  `bonus_from` varchar(45) DEFAULT '',
  `bonus_to` varchar(45) DEFAULT '',
  `bonus_dc` varchar(45) DEFAULT '',
  `voids_from` varchar(45) DEFAULT '',
  `voids_to` varchar(45) DEFAULT '',
  `voids_dc` varchar(45) DEFAULT '',
  `cashup_shortages_from` varchar(45) DEFAULT '',
  `cashup_shortages_to` varchar(45) DEFAULT '',
  `cashup_shortages_dc` varchar(45) DEFAULT '',
  `promo_slips_from` varchar(45) DEFAULT '',
  `promo_slips_to` varchar(45) DEFAULT '',
  `promo_slips_dc` varchar(45) DEFAULT '',
  `breakages_from` varchar(45) DEFAULT '',
  `breakages_to` varchar(45) DEFAULT '',
  `breakages_dc` varchar(45) DEFAULT '',
  `balance_from` varchar(45) DEFAULT '',
  `balance_to` varchar(45) DEFAULT '',
  `balance_dc` varchar(45) DEFAULT '',
  `subsistance_deduct_from` varchar(45) DEFAULT '',
  `subsistance_deduct_to` varchar(45) DEFAULT '',
  `subsistance_deduct_dc` varchar(45) DEFAULT '',
  `funeral_fund_cc_from` varchar(45) DEFAULT '',
  `funeral_fund_cc_to` varchar(45) DEFAULT '',
  `funeral_fund_cc_dc` varchar(45) DEFAULT '',
  `enhanched_leave_pay_from` varchar(45) DEFAULT '',
  `enhanched_leave_pay_to` varchar(45) DEFAULT '',
  `enhanched_leave_pay_dc` varchar(45) DEFAULT '',
  `interbranch` varchar(45) DEFAULT '',
  `interbranch_main` varchar(45) DEFAULT '',
  `commission_from` varchar(45) DEFAULT NULL,
  `commission_to` varchar(45) DEFAULT NULL,
  `commission_dc` varchar(45) DEFAULT NULL,
  `overtime_from` varchar(45) DEFAULT NULL,
  `overtime_to` varchar(45) DEFAULT NULL,
  `overtime_dc` varchar(45) DEFAULT NULL,
  `other_allowances_from` varchar(45) DEFAULT NULL,
  `other_allowances_to` varchar(45) DEFAULT NULL,
  `other_allowances_dc` varchar(45) DEFAULT NULL,
  `leave_payout_from` varchar(45) DEFAULT NULL,
  `leave_payout_to` varchar(45) DEFAULT NULL,
  `leave_payout_dc` varchar(45) DEFAULT NULL,
  `notice_from` varchar(45) DEFAULT NULL,
  `notice_to` varchar(45) DEFAULT NULL,
  `notice_dc` varchar(45) DEFAULT NULL,
  `severence_from` varchar(45) DEFAULT NULL,
  `severence_to` varchar(45) DEFAULT NULL,
  `severence_dc` varchar(45) DEFAULT NULL,
  `unpaid_leave_from` varchar(45) DEFAULT NULL,
  `unpaid_leave_to` varchar(45) DEFAULT NULL,
  `unpaid_leave_dc` varchar(45) DEFAULT NULL,
  PRIMARY KEY (`idx`)
) ENGINE=InnoDB AUTO_INCREMENT=23 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci",
            @"CREATE TABLE `tblcrm_auth` (  `id` int NOT NULL AUTO_INCREMENT,  `username` varchar(45) DEFAULT '',  `passsword` varchar(45) DEFAULT '',  `store` varchar(3) DEFAULT '001',  `crm_used` tinyint DEFAULT '0',  PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"CREATE TABLE `tblothercompanies` ( " +
                    "`id` INT NOT NULL AUTO_INCREMENT, " +
                    "`code` VARCHAR(45) NULL, " +
                    "`name` VARCHAR(45) NULL, " +
                    "`database` VARCHAR(150) NULL, " +
                    "`foreign` TINYINT NULL DEFAULT 0, " +
                    "PRIMARY KEY(`id`));",
            @"ALTER TABLE `tblbomlines` ADD COLUMN `ratio` DECIMAL(18, 2) NULL DEFAULT 1 AFTER `item_com`; ",
            @"ALTER TABLE `tblinventory` ADD COLUMN `main_lot` INT NULL DEFAULT 0 AFTER `max_discount`,ADD COLUMN `single_lot` DECIMAL(64,2) NULL DEFAULT 0.00 AFTER `main_lot`,ADD COLUMN `single_item` VARCHAR(100) NULL DEFAULT '' AFTER `single_lot`;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `deliver` `deliver` VARCHAR(10) NOT NULL DEFAULT '';",
            @"ALTER TABLE `tblreportlines` CHANGE COLUMN `deliver` `deliver` VARCHAR(10) NOT NULL DEFAULT '';",
            @"ALTER TABLE `tblinventory` ADD COLUMN `supplier` VARCHAR(45) NULL DEFAULT '' AFTER `single_item`;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `max_discount` DECIMAL(60,3) NULL DEFAULT '0.00' AFTER `first_sale_date`;",
            @"DROP VIEW IF EXISTS view_day_end_till; CREATE VIEW view_day_end_till AS SELECT s.ID, s.till_num, s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END as store_name, m.address_1, m.address_2, m.address_3, m.address_4, m.address_5, m.address_6, m.address_7, m.address_8, m.tel, m.cell, m.email, s.doc_type, s.sale_date, s.total_incl, s.discount, s.total_tax, s.change_amnt, s.total_tender, s.cash, s.credit_card, s.eft, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.total_cost FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code WHERE s.doc_type IN (1, 2);",
            @"ALTER TABLE `tblparameters` ADD COLUMN `show_cost_price_ibt` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesman` ADD COLUMN `crm_code` VARCHAR(45) NULL AFTER `Image`;",
            @"ALTER TABLE `tblsalesman` ADD COLUMN `crm_uid` VARCHAR(145) NULL DEFAULT '' AFTER `Image`,ADD COLUMN `crm_name` VARCHAR(145) NULL DEFAULT '' AFTER `crm_uid`,ADD COLUMN `crm_surname` VARCHAR(145) NULL DEFAULT '' AFTER `crm_name`,ADD COLUMN `crm_email` VARCHAR(145) NULL DEFAULT '' AFTER `crm_surname`;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `crm_uid` VARCHAR(45) NULL DEFAULT '' AFTER `first_sale_date`;",
            @"ALTER TABLE `tblsalesman` ADD COLUMN `period` VARCHAR(45) NULL DEFAULT '' AFTER `crm_email`, ADD COLUMN `salesAmount` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `period`, ADD COLUMN `hoursWorked` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `salesAmount`, ADD COLUMN `newLeads` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `hoursWorked`, ADD COLUMN `newClients` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `newLeads`, ADD COLUMN `checkIns` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `newClients`, ADD COLUMN `calls` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `checkIns`;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `main_item` `main_item` VARCHAR(100) NULL DEFAULT '';",
            @"ALTER TABLE `tblledger` " +
                    "CHANGE COLUMN `BalanceRateLast01` `BalanceRateLast01` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast02` `BalanceRateLast02` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast03` `BalanceRateLast03` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast04` `BalanceRateLast04` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast05` `BalanceRateLast05` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast06` `BalanceRateLast06` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast07` `BalanceRateLast07` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast08` `BalanceRateLast08` DECIMAL(60, 3) NULL DEFAULT '0.000' , " +
                    "CHANGE COLUMN `BalanceRateLast09` `BalanceRateLast09` DECIMAL(60, 3) NULL DEFAULT '0.000'; ",
            @"ALTER TABLE `tblparameters` ADD COLUMN `tender_sell` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblhrsetup` ADD COLUMN `interbranch` VARCHAR(45) NULL; ",
            @"ALTER TABLE `tblhrsetup` ADD COLUMN `interbranch_main` VARCHAR(45) NULL; ",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `foreign` TINYINT NULL DEFAULT 0 AFTER `is_alias`;",
            @"ALTER TABLE `tblhrsetup` ADD COLUMN `commission_from` VARCHAR(45) NULL AFTER `interbranch_main`, ADD COLUMN `commission_to` VARCHAR(45) NULL AFTER `commission_from`, ADD COLUMN `commission_dc` VARCHAR(45) NULL AFTER `commission_to`; ",
            @"ALTER TABLE `tblhrtotals` ADD COLUMN `commission` DECIMAL(19, 2) NULL; ",
            @"ALTER TABLE `tblhrtotals` ADD COLUMN `overtime` DECIMAL(19, 2) NULL; ",
            @"ALTER TABLE `tblhrsetup` " +
                    "ADD COLUMN `overtime_from` VARCHAR(45) NULL AFTER `commission_dc`, " +
                    "ADD COLUMN `overtime_to` VARCHAR(45) NULL AFTER `overtime_from`, " +
                    "ADD COLUMN `overtime_dc` VARCHAR(45) NULL AFTER `overtime_to`; ",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `cgic_fee` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `crm_uid`; ",
            @"ALTER TABLE `tblmonthlycharges` ADD COLUMN `ExclCost` DECIMAL(19, 2) NULL AFTER `store`; ",
            @"ALTER TABLE `tblhrtotals` ADD COLUMN `other_allowances` DECIMAL(19, 2) NULL AFTER `overtime`; ",
            @"ALTER TABLE `tblhrsetup` " +
                    "ADD COLUMN `other_allowances_from` VARCHAR(45) NULL AFTER `overtime_dc`, " +
                    "ADD COLUMN `other_allowances_to` VARCHAR(45) NULL AFTER `other_allowances_from`, " +
                    "ADD COLUMN `other_allowances_dc` VARCHAR(45) NULL AFTER `other_allowances_to`; ",
            @"ALTER TABLE `tblhrtotals` " +
                    "CHANGE COLUMN `gross_salary` `gross_salary` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `loan` `loan` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `medical_aid` `medical_aid` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `iou` `iou` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `uniform` `uniform` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `rental` `rental` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `union` `union` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `uif` `uif` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `paye` `paye` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `total_deductions` `total_deductions` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `net_salary` `net_salary` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_uif` `cc_uif` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_sdl` `cc_sdl` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_meibc_provident_fund` `cc_meibc_provident_fund` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_meibc_levies` `cc_meibc_levies` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_meibc_sick_pay` `cc_meibc_sick_pay` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_meibc_dispute_resolution` `cc_meibc_dispute_resolution` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cc_total` `cc_total` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `total_ctc` `total_ctc` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `misc` `misc` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cellphone` `cellphone` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `subsistance` `subsistance` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `deduct_meibc_pf` `deduct_meibc_pf` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `deduct_meibc_levies` `deduct_meibc_levies` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `deduct_meibc_sp` `deduct_meibc_sp` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `deduct_meibc_dr` `deduct_meibc_dr` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `non_taxable_income` `non_taxable_income` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `backpay` `backpay` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `bargaining_council` `bargaining_council` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `funeral_fund` `funeral_fund` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `incentive` `incentive` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `incentive_payout` `incentive_payout` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `bonus` `bonus` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `voids` `voids` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `cashup_shortages` `cashup_shortages` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `promo_slips` `promo_slips` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `breakages` `breakages` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `balance` `balance` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `subsistance_deduct` `subsistance_deduct` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `funeral_fund_cc` `funeral_fund_cc` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `enhanched_leave_pay` `enhanched_leave_pay` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `commission` `commission` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `overtime` `overtime` DECIMAL(19, 2) NULL DEFAULT 0 , " +
                    "CHANGE COLUMN `other_allowances` `other_allowances` DECIMAL(19, 2) NULL DEFAULT 0; ",
            @"ALTER TABLE `tblhrtotals` " +
                    "ADD COLUMN `leave_payout` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `other_allowances`, " +
                    "ADD COLUMN `notice` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `leave_payout`, " +
                    "ADD COLUMN `severence` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `notice`, " +
                    "ADD COLUMN `unpaid_leave` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `severence`; ",
            @"ALTER TABLE `tblhrsetup` " +
                    "ADD COLUMN `leave_payout_from` VARCHAR(45) NULL AFTER `other_allowances_dc`, " +
                    "ADD COLUMN `leave_payout_to` VARCHAR(45) NULL AFTER `leave_payout_from`, " +
                    "ADD COLUMN `leave_payout_dc` VARCHAR(45) NULL AFTER `leave_payout_to`, " +
                    "ADD COLUMN `notice_from` VARCHAR(45) NULL AFTER `leave_payout_dc`, " +
                    "ADD COLUMN `notice_to` VARCHAR(45) NULL AFTER `notice_from`, " +
                    "ADD COLUMN `notice_dc` VARCHAR(45) NULL AFTER `notice_to`, " +
                    "ADD COLUMN `severence_from` VARCHAR(45) NULL AFTER `notice_dc`, " +
                    "ADD COLUMN `severence_to` VARCHAR(45) NULL AFTER `severence_from`, " +
                    "ADD COLUMN `severence_dc` VARCHAR(45) NULL AFTER `severence_to`, " +
                    "ADD COLUMN `unpaid_leave_from` VARCHAR(45) NULL AFTER `severence_dc`, " +
                    "ADD COLUMN `unpaid_leave_to` VARCHAR(45) NULL AFTER `unpaid_leave_from`, " +
                    "ADD COLUMN `unpaid_leave_dc` VARCHAR(45) NULL AFTER `unpaid_leave_to`;",
            @"ALTER TABLE `tblprinters` ADD COLUMN `cash_drawer` VARCHAR(500) NULL DEFAULT 'Microsoft Print to PDF' AFTER `option_type`;",
            @"ALTER TABLE `tblledgerparameters` ADD COLUMN `default_pay` VARCHAR(1) NULL DEFAULT 'G';",
            @"ALTER TABLE `tblledgerparameters` ADD COLUMN `default_rec` VARCHAR(1) NULL DEFAULT 'G';",
            @"CREATE TABLE `tblassociateditems` (`ID` INT NOT NULL AUTO_INCREMENT,`primary_item_code` VARCHAR(45) NULL,`suggested_item_code` VARCHAR(45) NULL,`priority` INT NULL DEFAULT 1,`isoptional` INT NULL DEFAULT 1,PRIMARY KEY (`ID`));",
            @"CREATE TABLE `tblparameters2` (`ID` INT NOT NULL AUTO_INCREMENT, `consolidation_used` TINYINT NULL, `consolidation_db` VARCHAR(100) NULL, PRIMARY KEY(`ID`));",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `produc_recon` INT NULL DEFAULT 0 AFTER `consolidation_db`;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `pay_method_1` VARCHAR(20) NULL DEFAULT 'Card' AFTER `produc_recon`,ADD COLUMN `pay_method_2` VARCHAR(20) NULL DEFAULT 'EFT' AFTER `pay_method_1`,ADD COLUMN `pay_method_3` VARCHAR(20) NULL DEFAULT 'Cheque' AFTER `pay_method_2`,ADD COLUMN `pay_method_4` VARCHAR(20) NULL DEFAULT 'Voucher' AFTER `pay_method_3`,ADD COLUMN `pay_method_5` VARCHAR(20) NULL DEFAULT 'Snap Scan' AFTER `pay_method_4`,ADD COLUMN `pay_method_6` VARCHAR(20) NULL DEFAULT 'Zapper' AFTER `pay_method_5`,ADD COLUMN `pay_method_7` VARCHAR(20) NULL DEFAULT 'Extra' AFTER `pay_method_6`,ADD COLUMN `pay_method_8` VARCHAR(20) NULL DEFAULT 'Offline Card' AFTER `pay_method_7`,ADD COLUMN `pay_method_9` VARCHAR(20) NULL DEFAULT 'FNB QR Code' AFTER `pay_method_8`;",
            @"ALTER TABLE `tblgroups` ADD COLUMN `ibt` VARCHAR(9) NULL DEFAULT '5555000' AFTER `tax_control`;",
            @"DROP VIEW IF EXISTS view_customer_by_category; CREATE VIEW view_customer_by_category AS SELECT c.Code, c.Description, c.Cellphone, c.Email, c.VatNumber, c.Category, c.Store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END As store_name, x.cust_cat_description As cat_name, c.Blocked FROM tblcustomers c JOIN tblcustomercategories x ON c.Category=x.cust_cat_code JOIN tblmultistore m ON c.Store=m.Code;",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPEditTaxInvoice` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblcgic_costings` ADD COLUMN `dateLoaded` DATETIME NULL DEFAULT now() AFTER `total_credit_limit`;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `pending_batch` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tbljournalentry` ADD COLUMN `UpdateType` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `pending_payment` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `UseActualCost` INT NULL DEFAULT 0;",
            @"ALTER TABLE tblusers ADD COLUMN HR_ID VARCHAR(45) NULL;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `quotePrompt` TINYINT NULL DEFAULT 0 AFTER `runSync`;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `open_status` INT NULL DEFAULT 0 AFTER `int_pay`;",
            @"ALTER TABLE `tblusers` ADD COLUMN `last_version` VARCHAR(100) NULL DEFAULT '';",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `ibt_printer` VARCHAR(200) NULL DEFAULT '' AFTER `UseActualCost`; ",
            @"CREATE TABLE `tblauto_reports` ( " +
                    "`idx` INT NOT NULL AUTO_INCREMENT, " +
                    "`report_id` VARCHAR(3) NULL DEFAULT '', " +
                    "`description` VARCHAR(200) NULL DEFAULT '', " +
                    "`send_time` TIME NULL DEFAULT '20:00:00', " +
                    "`last_sent` DATETIME NULL DEFAULT '2023-02-22 00:00:00', " +
                    "PRIMARY KEY(`idx`));",
            @"CREATE TABLE `tblreport_email_list` ( " +
                    "`idx` INT NOT NULL AUTO_INCREMENT, " +
                    "`user_id` VARCHAR(45) NULL DEFAULT '', " +
                    "`report_id` VARCHAR(45) NULL DEFAULT '', " +
                    "PRIMARY KEY(`idx`));",
            @"CREATE TABLE `tblauto_reports_log` ( " +
                    "`idx` INT NOT NULL AUTO_INCREMENT, " +
                    "`report_id` VARCHAR(45) NULL DEFAULT '', " +
                    "`user_id` VARCHAR(45) NULL DEFAULT '', " +
                    "`send_time` DATETIME NULL DEFAULT '2023-02-22 00:00:00', " +
                    "`resend` TINYINT NULL DEFAULT 0, " +
                    "PRIMARY KEY(`idx`));",
            @"DROP VIEW IF EXISTS view_turnover_monthly; CREATE VIEW view_turnover_monthly AS SELECT s.store, CASE WHEN m.alias IS NULL OR m.alias = '' THEN m.description ELSE m.alias END storename, s.sale_date, MONTH (s.sale_date) month, monthname(s.sale_date) monthname, YEAR (s.sale_date) year, SUM(s.total_incl) total_incl, SUM(s.discount) discount, SUM(s.total_tax) total_tax, (SUM(s.cash)-SUM(s.change_amnt)) as cash, SUM(s.credit_card) as credit_card, SUM(eft) eft, SUM(s.debit_card) debit_card, SUM(s.cheque) cheque, SUM(s.voucher) voucher, SUM(s.account) account, SUM(s.ID) numsale FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.Code WHERE doc_type IN (1, 2) GROUP BY YEAR (sale_date), MONTH (sale_date) ORDER BY MONTH (sale_date);",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `commission_item` INT NULL DEFAULT 0 AFTER `exchange_rate_line`, ADD COLUMN `commission_per` DECIMAL(60,3) NULL DEFAULT 0.000 AFTER `commission_item`;",
            @"ALTER TABLE `tblinventory` ADD COLUMN `commission_amount` DECIMAL(64,2) NULL DEFAULT 0.00;",
            @"DROP VIEW IF EXISTS view_sale_by_sale_rep_items; CREATE VIEW view_sale_by_sale_rep_items AS SELECT l.doc_number, l.item_code, l.description, l.sale_date, l.sale_time, l.type, l.rep_code, s.Description As sales_rep_name, l.category, l.unit, l.quantity, l.excl_price, l.incl_price, l.incl_line_total, l.Tax, l.cost_price, round((l.excl_price*l.quantity) - (l.cost_price*l.quantity), 2) As gp_amount, round(((((l.excl_price*l.quantity) - (l.cost_price*l.quantity)) / (l.excl_price*l.quantity)) * 100),2) As gp_per, l.commission_item, l.commission_per, round(l.incl_line_total * (l.commission_per/100), 2) As commission_earned, l.store, COALESCE(m.alias, m.description) As store_name, m.CurrencySymbol FROM tblsaleslines l LEFT JOIN tblsalesman s ON l.rep_code = s.Code JOIN tblmultistore m ON l.store = m.code JOIN tblinventory i ON l.item_code=i.item_code WHERE l.doc_type IN (1, 2) AND type IN('I');",
            @"CREATE TABLE `tblfiles_directory` (`idx` INT NOT NULL AUTO_INCREMENT,`store` VARCHAR(45) NULL,`filename` VARCHAR(745) NULL, `expiry_date` DATE NULL DEFAULT '2025-01-01', `loaded` TINYINT NULL DEFAULT 0, PRIMARY KEY (`idx`));",
            @"CREATE TABLE `tblfiles_needed` ( `idx` INT NOT NULL AUTO_INCREMENT, `store` VARCHAR(45) NULL, `filename` VARCHAR(745) NULL, `expires` TINYINT NULL DEFAULT 0, `country` VARCHAR(145) NULL, PRIMARY KEY (`idx`));",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `country` VARCHAR(145) NULL AFTER `flag`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `characterCutOff` INT NULL DEFAULT 21 AFTER `quotePrompt`;",
            @"CREATE TABLE `tbllegend_loyalty_parameters` ( " +
                    "`idx` int NOT NULL AUTO_INCREMENT, " +
                    "`legend_loyalty_used` tinyint DEFAULT NULL, " +
                    "`username` varchar(100) DEFAULT NULL, " +
                    "`password` varchar(100) DEFAULT NULL, " +
                    "`token` longtext, " +
                    "`expiry` datetime DEFAULT NULL, " +
                    "PRIMARY KEY(`idx`));",
            @"ALTER TABLE `tblcustomers` " +
                    "ADD COLUMN `first_name` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `last_name` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `gender` VARCHAR(45) NULL DEFAULT 'Male', " +
                    "ADD COLUMN `ethnicity` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `id_number` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `employment_status` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `loyalty_tier` VARCHAR(100) NULL DEFAULT '', " +
                    "ADD COLUMN `contact_method` VARCHAR(45) NULL DEFAULT 'Email';",
            @"ALTER TABLE `tblmultistore` ADD UNIQUE INDEX `tax_invoice_UNIQUE` (`tax_invoice` ASC) VISIBLE, ADD UNIQUE INDEX `credit_note_UNIQUE` (`credit_note` ASC) VISIBLE, ADD UNIQUE INDEX `quotation_UNIQUE` (`quotation` ASC) VISIBLE, ADD UNIQUE INDEX `sales_order_UNIQUE` (`sales_order` ASC) VISIBLE, ADD UNIQUE INDEX `purchase_order_UNIQUE` (`purchase_order` ASC) VISIBLE, ADD UNIQUE INDEX `supplier_invoice_UNIQUE` (`supplier_invoice` ASC) VISIBLE, ADD UNIQUE INDEX `grn_UNIQUE` (`grn` ASC) VISIBLE, ADD UNIQUE INDEX `returndebit_UNIQUE` (`returndebit` ASC) VISIBLE, ADD UNIQUE INDEX `payout_UNIQUE` (`payout` ASC) VISIBLE, ADD UNIQUE INDEX `proforma_UNIQUE` (`proforma` ASC) VISIBLE;;",
            @"ALTER TABLE `tblproductattributes` ADD COLUMN `main_item` VARCHAR(100) NULL AFTER `ID`;",
            @"ALTER TABLE `tblinventory` ADD COLUMN `referral` INT NULL DEFAULT 0 AFTER `commission_amount`;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `store_tpin` VARCHAR(45) NULL DEFAULT '', ADD COLUMN `store_bhfId` VARCHAR(45) NULL DEFAULT '000', ADD COLUMN `user_smart_invoice` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `smart_invoice` INT NULL DEFAULT 0;",
            @"CREATE TABLE `tbl_zra` (`ID` INT NOT NULL AUTO_INCREMENT,`invoice_number` VARCHAR(1000) NULL,`customer` VARCHAR(45) NULL,`total` DECIMAL(60,4) NULL DEFAULT 0.0000,`tax` DECIMAL(60,4) NULL DEFAULT 0.0000,`user` VARCHAR(45) NULL,`sale_date` DATE NULL,`date` DATE NULL,`time` TIME NULL,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblinventory` ADD COLUMN `item_classification` VARCHAR(1000) NULL DEFAULT '30162400';",
            @"CREATE TABLE `tblitemclassification` (  `ID` INT NOT NULL AUTO_INCREMENT,  `code` VARCHAR(45) NULL,  `description` VARCHAR(45) NULL,  PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbl_zra` ADD COLUMN `comment_invoice` VARCHAR(5000) NULL;",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPUpSell` INT NULL DEFAULT 0;",
            @"CREATE TABLE `tblis_customer_categories` ( " +
                    "`id` int NOT NULL AUTO_INCREMENT, " +
                    "`code` varchar(3) DEFAULT NULL, " +
                    "PRIMARY KEY (`id`) " +
                    ");",

            @"CREATE TABLE `tblis_customer_categories` ( " +
                    "`id` int NOT NULL AUTO_INCREMENT, " +
                    "`code` varchar(3) DEFAULT NULL, " +
                    "PRIMARY KEY (`id`));",

            @"CREATE TABLE `tblledger_excluded` ( " +
                "`ID` int NOT NULL AUTO_INCREMENT, " +
                "`Number` varchar(8) DEFAULT NULL, " +
                "`Description` varchar(1000) DEFAULT NULL, " +
                "`Category` char(3) DEFAULT NULL, " +
                "`SubCategory` char(3) DEFAULT NULL, " +
                "`LastCategory` char(3) DEFAULT NULL, " +
                "`BalanceThis01` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis02` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis03` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis04` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis05` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis06` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis07` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis08` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis09` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis10` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis11` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis12` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis13` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast01` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast02` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast03` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast04` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast05` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast06` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast07` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast08` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast09` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast10` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast11` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast12` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast13` decimal(65, 2) DEFAULT '0.00', " +
                "`Blocked` int DEFAULT '0', " +
                "`TaxType` char(3) DEFAULT '001', " +
                "`DefaultTax` char(3) DEFAULT '001', " +
                "`Store` char(3) DEFAULT '001', " +
                "`ProductCode` varchar(15) DEFAULT '', " +
                "`Balance` decimal(65, 2) DEFAULT '0.00', " +
                "`Status` int DEFAULT '0', " +
                "`PayOut` int DEFAULT '0', " +
                "`Selection` varchar(45) DEFAULT '0', " +
                "`MainAccoutnNumber` varchar(7) DEFAULT '-1', " +
                "`BudgetThis01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis13` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast13` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext13` decimal(65, 2) DEFAULT '0.00', " +
                "`MainAccountNumber` varchar(7) DEFAULT '-1', " +
                "`ViewOrder` int DEFAULT '0', " +
                "`approved` int DEFAULT '1', " +
                "`SendToStore` int DEFAULT '0', " +
                "`till_1` int DEFAULT '0', " +
                "`till_2` int DEFAULT '0', " +
                "`till_3` int DEFAULT '0', " +
                "`till_4` int DEFAULT '0', " +
                "`till_5` int DEFAULT '0', " +
                "`till_6` int DEFAULT '0', " +
                "`till_7` int DEFAULT '0', " +
                "`till_8` int DEFAULT '0', " +
                "`till_9` int DEFAULT '0', " +
                "`till_10` int DEFAULT '0', " +
                "`BalanceRateThis01` decimal(60, 3) DEFAULT '0.000', " +
                "`BalanceRateThis02` decimal(60, 3) DEFAULT '0.000', " +
                "`BalanceRateThis03` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis04` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis05` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis06` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis07` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis08` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis09` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis10` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis11` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis12` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis13` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast01` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast02` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast03` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast04` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast05` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast06` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast07` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast08` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast09` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast10` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast11` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast12` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast13` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRate` decimal(60,3) DEFAULT '0.000', " +
                "PRIMARY KEY (`ID`), " +
                "KEY `idx_category` (`Category`), " +
                "KEY `idx_number4` (`Number`(4)), " +
                "KEY `idx_store` (`Store`) " +
                ") ;",

            @"CREATE TABLE `tblledger_actual_purchases` ( " +
                "`ID` int NOT NULL AUTO_INCREMENT, " +
                "`Number` varchar(8) DEFAULT NULL, " +
                "`Description` varchar(1000) DEFAULT NULL, " +
                "`Category` char(3) DEFAULT NULL, " +
                "`SubCategory` char(3) DEFAULT NULL, " +
                "`LastCategory` char(3) DEFAULT NULL, " +
                "`BalanceThis01` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis02` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis03` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis04` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis05` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis06` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis07` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis08` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis09` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis10` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis11` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis12` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceThis13` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast01` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast02` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast03` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast04` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast05` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast06` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast07` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast08` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast09` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast10` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast11` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast12` decimal(65, 2) DEFAULT '0.00', " +
                "`BalanceLast13` decimal(65, 2) DEFAULT '0.00', " +
                "`Blocked` int DEFAULT '0', " +
                "`TaxType` char(3) DEFAULT '001', " +
                "`DefaultTax` char(3) DEFAULT '001', " +
                "`Store` char(3) DEFAULT '001', " +
                "`ProductCode` varchar(15) DEFAULT '', " +
                "`Balance` decimal(65, 2) DEFAULT '0.00', " +
                "`Status` int DEFAULT '0', " +
                "`PayOut` int DEFAULT '0', " +
                "`Selection` varchar(45) DEFAULT '0', " +
                "`MainAccoutnNumber` varchar(7) DEFAULT '-1', " +
                "`BudgetThis01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetThis13` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetLast13` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext01` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext02` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext03` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext04` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext05` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext06` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext07` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext08` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext09` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext10` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext11` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext12` decimal(65, 2) DEFAULT '0.00', " +
                "`BudgetNext13` decimal(65, 2) DEFAULT '0.00', " +
                "`MainAccountNumber` varchar(7) DEFAULT '-1', " +
                "`ViewOrder` int DEFAULT '0', " +
                "`approved` int DEFAULT '1', " +
                "`SendToStore` int DEFAULT '0', " +
                "`till_1` int DEFAULT '0', " +
                "`till_2` int DEFAULT '0', " +
                "`till_3` int DEFAULT '0', " +
                "`till_4` int DEFAULT '0', " +
                "`till_5` int DEFAULT '0', " +
                "`till_6` int DEFAULT '0', " +
                "`till_7` int DEFAULT '0', " +
                "`till_8` int DEFAULT '0', " +
                "`till_9` int DEFAULT '0', " +
                "`till_10` int DEFAULT '0', " +
                "`BalanceRateThis01` decimal(60, 3) DEFAULT '0.000', " +
                "`BalanceRateThis02` decimal(60, 3) DEFAULT '0.000', " +
                "`BalanceRateThis03` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis04` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis05` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis06` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis07` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis08` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis09` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis10` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis11` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis12` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateThis13` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast01` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast02` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast03` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast04` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast05` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast06` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast07` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast08` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast09` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast10` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast11` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast12` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRateLast13` decimal(60,3) DEFAULT '0.000', " +
                "`BalanceRate` decimal(60,3) DEFAULT '0.000', " +
                "PRIMARY KEY (`ID`), " +
                "KEY `idx_category` (`Category`), " +
                "KEY `idx_number4` (`Number`(4)), " +
                "KEY `idx_store` (`Store`) " +
                ") ;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `disabled` TINYINT NULL DEFAULT 0;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `card_number` VARCHAR(45) NULL DEFAULT '' AFTER `contact_method`;",
            @"ALTER TABLE `tbl_zra` ADD COLUMN `resultCd` VARCHAR(500) NULL AFTER `time`,ADD COLUMN `resultDt` VARCHAR(500) NULL AFTER `resultCd`,ADD COLUMN `vsdcRcptPbctDate` VARCHAR(500) NULL AFTER `resultDt`,ADD COLUMN `sdcId` VARCHAR(500) NULL AFTER `vsdcRcptPbctDate`,ADD COLUMN `mrcNo` VARCHAR(500) NULL AFTER `sdcId`,ADD COLUMN `rcptNo` VARCHAR(500) NULL AFTER `mrcNo`,ADD COLUMN `rcptSign` VARCHAR(500) NULL AFTER `rcptNo`;",
            @"ALTER TABLE `tblcrm_auth` ADD COLUMN `token` TEXT NULL AFTER `crm_used`,ADD COLUMN `expiry` DATETIME NULL AFTER `token`;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `smart_invoice_number` VARCHAR(500) NULL AFTER `smart_invoice`, ADD COLUMN `sdcId` VARCHAR(500) NULL AFTER `smart_invoice_number`;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `rcptSign` VARCHAR(500) NULL DEFAULT '' AFTER `sdcId`,ADD COLUMN `mrcNo` VARCHAR(500) NULL DEFAULT '' AFTER `rcptSign`,ADD COLUMN `vsdcRcptPbctDate` VARCHAR(500) NULL DEFAULT '' AFTER `mrcNo`,CHANGE COLUMN `smart_invoice_number` `smart_invoice_number` VARCHAR(500) NULL DEFAULT '' ,CHANGE COLUMN `sdcId` `sdcId` VARCHAR(500) NULL DEFAULT '' ;",
            @"ALTER TABLE `tblreportheader` ADD COLUMN `smart_invoice` INT NULL DEFAULT 0 AFTER `Reprinted_By`,ADD COLUMN `smart_invoice_number` VARCHAR(500) NULL DEFAULT '' AFTER `smart_invoice`,ADD COLUMN `sdcId` VARCHAR(500) NULL DEFAULT '' AFTER `smart_invoice_number`,ADD COLUMN `rcptSign` VARCHAR(500) NULL DEFAULT '' AFTER `sdcId`,ADD COLUMN `mrcNo` VARCHAR(500) NULL DEFAULT '' AFTER `rcptSign`,ADD COLUMN `vsdcRcptPbctDate` VARCHAR(500) NULL DEFAULT '' AFTER `mrcNo`;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `zraqrcodelink` VARCHAR(1000) NULL DEFAULT '';",
            @"ALTER TABLE `tblreportheader` ADD COLUMN `zraqrcodelink` VARCHAR(1000) NULL DEFAULT '';",
            @"DROP VIEW IF EXISTS view_customer_invoice; CREATE VIEW view_customer_invoice AS SELECT h.count_num, h.currency_code, h.exchange_rate, CASE WHEN h.doc_type=1 THEN 'Invoice by: ' WHEN h.doc_type=2 THEN 'Credit by: ' WHEN h.doc_type=3 THEN 'Quote by: ' WHEN h.doc_type=4 THEN 'Order by: ' WHEN h.doc_type=7 THEN 'Proforma by: ' END As invoice_by, CASE WHEN h.doc_type=1 THEN 'Invoice Date: ' WHEN h.doc_type=2 THEN 'Credit Date: ' WHEN h.doc_type=3 THEN 'Quote Date: ' WHEN h.doc_type=4 THEN 'Order Date: ' WHEN h.doc_type=7 THEN 'Proforma Date: ' END As invoiced_date, h.doc_number, h.till_num, h.user_id, h.weight_total, h.shift_num, h.doc_type, h.doc_desc, CASE WHEN h.doc_type=1 THEN 'Invoice No.' WHEN h.doc_type=2 THEN 'Credit No.' WHEN h.doc_type=3 THEN 'Quote No.' WHEN h.doc_type=4 THEN 'Sales Order No.' WHEN h.doc_type=7 THEN 'Proforma No.' END As header, h.sale_date, h.sale_time, round(h.total_incl,2) As total_incl, round(-h.discount,2) As discount, round(h.total_tax,2) As total_tax, round((h.total_incl-h.total_tax),2) As total_exlusive, round(h.change_amnt,2) As change_amnt, h.customer As customercode, c.Description As customer, h.sales_code, round(h.total_tender,2) As total_tender, round(h.cash,2) As cash, round(h.credit_card,2) As credit_card, round(h.debit_card,2) As debit_card, round(h.cheque,2) As cheque, round(h.voucher,2) As voucher, round(h.account,2) As account, round(h.snap_scan,2) snap_scan, round(h.zapper,2) As zapper, round(h.extra,2) As extra, round(h.offline_card,2) As offline_card, round(h.fnb_qr,2) As fnb_qr, h.CC_detail, h.DC_detail, h.CQ_detail, h.store, CASE WHEN h.delivery_1 = '' THEN CONCAT(c.PhysicalAddress1, ' ', c.PhysicalAddress2, ' ', c.PhysicalAddress3,' ', c.PhysicalAddress4,' ', c.PhysicalAddress5,' ', c.PhysicalAddress6,' ', c.PhysicalAddress7,' ', c.PhysicalAddress8) ELSE CONCAT(h.delivery_1, ' ',h.delivery_2, ' ', h.delivery_3, ' ', h.delivery_4, ' ', h.delivery_5) END As customerAddress, h.delivery_1, h.delivery_2, h.delivery_3, h.delivery_4, h.delivery_5, h.contact_name, h.customer_VAT_reg, h.delivery_date, h.total_cost As total_cost, h.supplier_num, h.reference_1, h.reference_2, h.deliveryTel, h.disc_per, h.excl_invoice, item_code As item_code, l.item_code As main_item, l.description, l.serialNumber, l.unit, l.quantity, round(l.excl_price,2) As excl_price, round(l.incl_price,2) As incl_price, round(l.tax,2) As tax, l.tax_per, round(l.incl_line_total,2) As incl_line_total, round((l.incl_line_total/((tax_per+100)/100)),2) As excl_line_total, l.deposit, l.total_incl_disc, l.deliver, l.cost_price, (l.quantity*l.net_mass) As net_mass, c.Description As customer_name, c.hide_credit_limit, c.Balance01, c.Balance02, c.Balance03, c.Balance04, c.Balance05, c.Balance06, c.Balance07, c.Balance08, c.Balance09, c.Balance10, c.Balance11, c.Balance12, c.Balance13, c.LastBal01, c.LastBal02, c.LastBal03, c.LastBal04, c.LastBal05, c.LastBal06, c.LastBal07, c.LastBal08, c.LastBal09, c.LastBal10, c.LastBal11, c.LastBal12, c.LastBal13, c.SalesBal01, c.SalesBal02, c.SalesBal03, c.SalesBal04, c.SalesBal05, c.SalesBal06, c.SalesBal07, c.SalesBal08, c.SalesBal09, c.SalesBal10, c.SalesBal11, c.SalesBal12, c.SalesBal13, c.LastSalesBal01, c.LastSalesBal02, c.LastSalesBal03, c.LastSalesBal04, c.LastSalesBal05, c.LastSalesBal06, c.LastSalesBal07, c.LastSalesBal08, c.LastSalesBal09, c.LastSalesBal10, c.LastSalesBal11, c.LastSalesBal12, c.LastSalesBal13, c.Address01, c.Address02, c.Address03, c.Address04, c.Address05, c.Address06, c.Address07, c.Address08, c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3, c.PhysicalAddress4, c.PhysicalAddress5, c.PhysicalAddress6, c.PhysicalAddress7, c.PhysicalAddress8, c.Creditlimit, c.Cellphone, c.Tel, c.Fax, c.Email, c.TaxRef, c.UserDefined1, c.UserDefined2, c.UserDefined3, c.UserDefined4, c.UserDefined5, c.UserDefined6, c.DocContact, c.balance, c.CustomerName, c.VatNumber, c.Birthday, c.Title, c.RegNumber, c.OrderNumber, c.reference As customer_reference, c.terms, h.user_id As username, m.Description As salesman_name, r.InvoiceMsg1, r.InvoiceMsg2, r.InvoiceMsg3, p.description As CompanyName, p.address_1 As Address1, p.address_2 As Address2, p.address_3 As Address3, p.address_4 As Address4, p.address_5 As Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5, p.BankDetails, p.Message1, p.Message2, p.Message3, r.com_logo, CONCAT('*',h.doc_number,'*') As barcode, (c.Balance01 + c.Balance02 + c.Balance03 + c.Balance04 + c.Balance05 + c.Balance06 + c.Balance07 + c.Balance08 + c.Balance09 + c.Balance10 + c.Balance11 + c.Balance12 + c.Balance13 + c.LastBal01 + c.LastBal02 + c.LastBal03 + c.LastBal04 + c.LastBal05 + c.LastBal06 + c.LastBal07 + c.LastBal08 + c.LastBal09 + c.LastBal10 + c.LastBal11 + c.LastBal12 + c.LastBal13) As BalanceTotal, cy.Symbol As CurrencySymbol, CASE WHEN Reprinted_By IS NULL THEN '' ELSE Reprinted_By END AS Reprinted_By, v.description As ReprintedByName, h.smart_invoice, h.smart_invoice_number, h.sdcId, h.rcptSign, h.mrcNo, h.vsdcRcptPbctDate, h.zraqrcodelink FROM tblreportheader h JOIN tblreportlines l ON h.doc_number=l.doc_number JOIN tblcustomers c ON h.customer=c.Code AND h.store = c.store LEFT JOIN tblsalesman m ON h.sales_code=m.Code JOIN tblmultistore p ON h.store=p.code JOIN tblmulticurrency cy ON h.currency_code=cy.Code LEFT JOIN tblusers v ON h.user_id=v.username JOIN tblparameters r WHERE h.doc_type IN(1,2,3,4,7,111,112);",
            @"CREATE TABLE `tblbackupparameters` (`ID` INT NOT NULL AUTO_INCREMENT,`time` TIME NULL DEFAULT '08:00:00',`every_hour` INT NULL DEFAULT 3600000,`save_path` VARCHAR(5000) NULL DEFAULT '',`database_files` VARCHAR(5000) NULL DEFAULT '',`email` INT NULL DEFAULT 0,`hourly` INT NULL DEFAULT 0,`server_name` VARCHAR(45) NULL DEFAULT 'localhost',`on_success_email` VARCHAR(1000) NULL DEFAULT '',`on_fail_email` VARCHAR(1000) NULL DEFAULT '',PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblbackupparameters` ADD COLUMN `days_old` INT NULL DEFAULT 30;",
            @"ALTER TABLE `tblbackupparameters` ADD COLUMN `days_values` VARCHAR(45) NULL DEFAULT '003 - 1 Hr' AFTER `days_old`;",
            @"ALTER TABLE `tblitemclassification` CHANGE COLUMN `description` `description` VARCHAR(1000) NULL DEFAULT NULL ;",
            @"ALTER TABLE `tblbackupparameters` ADD COLUMN `auto_backup` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblitemprocess` ADD COLUMN `CommItem` INT NULL DEFAULT 0 AFTER `ReorderMin`, ADD COLUMN `CommPer` DECIMAL(10,2) NULL DEFAULT 0.00 AFTER `CommItem`;",
            @"ALTER TABLE `tblparms` ADD COLUMN `user_smart_invoice` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblinventory` ADD COLUMN `unit_weight` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `unit_length` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `unit_width` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `unit_height` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `unit_per_bundle_box` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `bundle_per_pallet` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `pallet_dim_weight` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `cbm_per_unit` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `cbm_per_pallet` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `min_order_qty` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `full_container_qty` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `hs_code` VARCHAR(100) NULL DEFAULT '',ADD COLUMN `unit_cost_local` DECIMAL(64,2) NULL DEFAULT 0.00,ADD COLUMN `unit_cost_overseas` DECIMAL(64,2) NULL DEFAULT 0.00;",
            @"ALTER TABLE `tblsuppliers` ADD COLUMN `prod_lead_time` DECIMAL(60,3) NULL DEFAULT 0.00 AFTER `PurchBalanceLast13`,ADD COLUMN `transit_time` DECIMAL(60,3) NULL DEFAULT 0.00 AFTER `prod_lead_time`,ADD COLUMN `customs_clear_time` DECIMAL(60,3) NULL DEFAULT 0.00 AFTER `transit_time`,ADD COLUMN `expected_delays_buffer` DECIMAL(60,3) NULL DEFAULT 0.00 AFTER `customs_clear_time`,ADD COLUMN `itt` VARCHAR(45) NULL DEFAULT 'EXW-Ex Works' AFTER `expected_delays_buffer`,ADD COLUMN `currency_type` VARCHAR(100) NULL DEFAULT 'ZAR' AFTER `itt`,ADD COLUMN `current_rate` DECIMAL(60,3) NULL DEFAULT 0.0 AFTER `currency_type`;",
            @"CREATE TABLE `tblcontainerdetails` (`ID` INT NOT NULL AUTO_INCREMENT,`item_code` VARCHAR(100) NULL,`date` DATE NULL,`time` TIME NULL,PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbljournals` ADD COLUMN `smart_invoice` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `lpo_number` VARCHAR(100) NULL DEFAULT '';",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `export_flag` INT NULL DEFAULT 0,ADD COLUMN `export_country` VARCHAR(100) NULL DEFAULT 'ZM',ADD COLUMN `export_currency` VARCHAR(45) NULL DEFAULT 'ZMW',ADD COLUMN `export_rate` DECIMAL(60,3) NULL DEFAULT 1.000,ADD COLUMN `mtv_flag` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `lpo_number` VARCHAR(100) NULL DEFAULT '', ADD COLUMN `commecial_invoice` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tbltaxtypes` ADD COLUMN `tax_type_codes` VARCHAR(45) NULL DEFAULT 'A';",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `zm_tax_code` VARCHAR(45) NULL DEFAULT 'A';",
            @"CREATE TABLE IF NOT EXISTS `tblexportcommercialinvoice` (`ID` int NOT NULL AUTO_INCREMENT,`CI_Number` varchar(50) NOT NULL,`TPIN` varchar(20) NOT NULL,`BHFID` varchar(10) NOT NULL,`SenderName` varchar(200) DEFAULT NULL,`SenderTPIN` varchar(20) DEFAULT NULL,`SenderAddress` text,`SenderEmail` varchar(100) DEFAULT NULL,`SenderPhone` varchar(50) DEFAULT NULL,`ReceiverName` varchar(200) DEFAULT NULL,`ReceiverCountry` varchar(10) DEFAULT NULL,`ReceiverAddress` text,`ReceiverEmail` varchar(100) DEFAULT NULL,`ReceiverPhone` varchar(50) DEFAULT NULL,`TransporterName` varchar(200) DEFAULT NULL,`TransporterCountry` varchar(10) DEFAULT NULL,`VehicleRegNo` varchar(50) DEFAULT NULL,`DriverName` varchar(100) DEFAULT NULL,`DriverID` varchar(100) DEFAULT NULL,`DeliveryMode` varchar(50) DEFAULT NULL,`ExpectedDeliveryDate` varchar(20) DEFAULT NULL,`IncotermCode` varchar(100) DEFAULT NULL,`LoadPort` varchar(100) DEFAULT NULL,`DestinationPort` varchar(100) DEFAULT NULL,`CurrencyCode` varchar(10) DEFAULT NULL,`TotalValue` decimal(18,2) DEFAULT NULL,`Status` varchar(20) DEFAULT 'Draft',`ZRA_Response` text,`CreatedAt` datetime DEFAULT CURRENT_TIMESTAMP,`UpdatedAt` datetime DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,`ZRA_Request` varchar(500) DEFAULT '',PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblexportcommercialinvoice` ADD COLUMN `ZRA_Request` VARCHAR(500) NULL DEFAULT '';",
            @"CREATE TABLE IF NOT EXISTS tblexportitems (ID INT AUTO_INCREMENT PRIMARY KEY,  ci_id INT NOT NULL,  itemSeq INT NOT NULL,  itemCd VARCHAR(200),  itemNm VARCHAR(255),  itemClsCd VARCHAR(50),  hsCd VARCHAR(50),  pkg INT,  pkgUnitCd VARCHAR(10),  qty DECIMAL(18,4),  qtyUnitCd VARCHAR(10),  prc DECIMAL(18,4),  shpmntVal DECIMAL(18,4),  totAmt DECIMAL(18,4),  freightCosts DECIMAL(18,4),  handlingCosts DECIMAL(18,4),  storageCosts DECIMAL(18,4),  insuranceCosts DECIMAL(18,4),  otherCosts DECIMAL(18,4),  orgnNatCd VARCHAR(5),  countryOfOrigin VARCHAR(5),  weight DECIMAL(18,4),  weightUnitCd VARCHAR(10),  created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,  FOREIGN KEY (ci_id) REFERENCES tblexportcommercialinvoice(ID) ON DELETE CASCADE);",
            @"ALTER TABLE `tblauto_reports` ADD COLUMN `send_time_to` TIME NULL DEFAULT '21:00:00' AFTER `send_time`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `category` VARCHAR(150) NULL DEFAULT '001' AFTER `disabled`;",
            @"CREATE TABLE `tblstore_category` (`id` INT NOT NULL AUTO_INCREMENT, `code` VARCHAR(3) NULL, `description` VARCHAR(150) NULL, PRIMARY KEY (`id`));",
            @"ALTER TABLE `tmpsale` ADD COLUMN `commission_amount` DECIMAL(19, 2) NULL DEFAULT 0 AFTER `weight`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `commission_item` TINYINT NULL DEFAULT 0 AFTER `commission_amount`;",
            @"ALTER TABLE `tbllegend_loyalty_parameters` ADD COLUMN `organizationUid` VARCHAR(45) NULL AFTER `expiry`, ADD COLUMN `branchUid` VARCHAR(45) NULL AFTER `organizationUid`;",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `loyaltyID` VARCHAR(45) NULL DEFAULT '' AFTER `card_number`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `legendLoyaltyUsed` TINYINT NULL DEFAULT 0 AFTER `characterCutOff`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `tax_type` VARCHAR(45) NULL DEFAULT '001' AFTER `commission_item`;",
            @"CREATE TABLE specials(special_id INT PRIMARY KEY,    special_name VARCHAR(255) NOT NULL,  description TEXT, special VARCHAR(255), special_price DECIMAL(10, 2), special_type ENUM('Special', 'Combined Special') NOT NULL, store_id VARCHAR(50) NOT NULL, start_date DATETIME NOT NULL, expiry_date DATETIME NOT NULL, special_value ENUM('Percentage', 'Amount') NOT NULL, is_active BOOLEAN DEFAULT TRUE, is_deleted BOOLEAN DEFAULT FALSE, loyalty_tier VARCHAR(100), age_group VARCHAR(50), inserted_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP, updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP, deleted_at TIMESTAMP NULL, INDEX idx_store_id(store_id), INDEX idx_active_deleted(is_active, is_deleted), INDEX idx_dates(start_date, expiry_date), INDEX idx_special_type(special_type)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_unicode_ci;",
            @"CREATE TABLE special_items( uid INT PRIMARY KEY AUTO_INCREMENT, special_id INT NOT NULL, item_code VARCHAR(50) NOT NULL, product_description VARCHAR(255), created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP, FOREIGN KEY(special_id) REFERENCES specials(special_id) ON DELETE CASCADE, INDEX idx_special_id(special_id), INDEX idx_item_code(item_code)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_unicode_ci;",
            @"CREATE TABLE combined_special_items( uid INT PRIMARY KEY AUTO_INCREMENT, special_id INT NOT NULL, special_group_id INT NOT NULL, item_code VARCHAR(50) NOT NULL, product_description VARCHAR(255), created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP, FOREIGN KEY(special_id) REFERENCES specials(special_id) ON DELETE CASCADE, INDEX idx_special_id(special_id), INDEX idx_group_id(special_group_id), INDEX idx_item_code(item_code), INDEX idx_special_group(special_id, special_group_id)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_unicode_ci;",
            @"CREATE TABLE `tblcustomer_onetime_discount` (`id` INT NOT NULL AUTO_INCREMENT, `customer` VARCHAR(45) NULL DEFAULT '', `discount_perc` DECIMAL(16,2) NULL DEFAULT '0.00', `expiry_date` DATE NULL DEFAULT '2020-01-01', `used` TINYINT NULL DEFAULT 0, PRIMARY KEY (`id`));",
            @"ALTER TABLE `tmpsale` ADD COLUMN `comm_group` VARCHAR(45) NULL DEFAULT '' AFTER `tax_type`; ",
            @"CREATE TABLE `tblcommissiongroups` (`ID` INT NOT NULL AUTO_INCREMENT, `code` VARCHAR(3) NULL, `group_name` VARCHAR(45) NULL, `com_per` DECIMAL(10,2) NULL DEFAULT 0.00, PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblinventory` ADD COLUMN `comm_group` VARCHAR(3) NULL DEFAULT '001' AFTER `unit_size`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `com_group` VARCHAR(50) NULL DEFAULT '';",
            @"DROP VIEW IF EXISTS `view_rental_value`;",
            @"CREATE 
            VIEW `view_rental_value` AS
                SELECT 
                    `tblrental`.`Store` AS `Store`,
                    `tblrental`.`TotalArea` AS `TotalArea`,
                    `tblrental`.`AreaCostPSqm` AS `AreaCostPSqm`,
                    IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                        `tblrental`.`RentalAmount1`,
                        IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                            `tblrental`.`RentalAmount2`,
                            IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                `tblrental`.`RentalAmount3`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                    `tblrental`.`RentalAmount4`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                        `tblrental`.`RentalAmount5`,
                                        0))))) AS `Current Rental`,
                    IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                        `tblrental`.`RentalAmount2`,
                        IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                            `tblrental`.`RentalAmount3`,
                            IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                `tblrental`.`RentalAmount4`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                    `tblrental`.`RentalAmount5`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                        0,
                                        `tblrental`.`RentalAmount1`))))) AS `Next Year Rental`,
                    COALESCE((IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                                `tblrental`.`RentalAmount2`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                                    `tblrental`.`RentalAmount3`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                        `tblrental`.`RentalAmount4`,
                                        IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                            `tblrental`.`RentalAmount5`,
                                            IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                                0,
                                                `tblrental`.`RentalAmount1`))))) - IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                                `tblrental`.`RentalAmount1`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                                    `tblrental`.`RentalAmount2`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                        `tblrental`.`RentalAmount3`,
                                        IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                            `tblrental`.`RentalAmount4`,
                                            IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                                `tblrental`.`RentalAmount5`,
                                                0)))))),
                            0) AS `difference`,
                    COALESCE((((IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                                `tblrental`.`RentalAmount2`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                                    `tblrental`.`RentalAmount3`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                        `tblrental`.`RentalAmount4`,
                                        IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                            `tblrental`.`RentalAmount5`,
                                            IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                                0,
                                                `tblrental`.`RentalAmount1`))))) - IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                                `tblrental`.`RentalAmount1`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                                    `tblrental`.`RentalAmount2`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                        `tblrental`.`RentalAmount3`,
                                        IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                            `tblrental`.`RentalAmount4`,
                                            IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                                `tblrental`.`RentalAmount5`,
                                                0)))))) / IF((NOW() BETWEEN `tblrental`.`ValidFrom1` AND `tblrental`.`ValidTo1`),
                                `tblrental`.`RentalAmount1`,
                                IF((NOW() BETWEEN `tblrental`.`ValidFrom2` AND `tblrental`.`ValidTo2`),
                                    `tblrental`.`RentalAmount2`,
                                    IF((NOW() BETWEEN `tblrental`.`ValidFrom3` AND `tblrental`.`ValidTo3`),
                                        `tblrental`.`RentalAmount3`,
                                        IF((NOW() BETWEEN `tblrental`.`ValidFrom4` AND `tblrental`.`ValidTo4`),
                                            `tblrental`.`RentalAmount4`,
                                            IF((NOW() BETWEEN `tblrental`.`ValidFrom5` AND `tblrental`.`ValidTo5`),
                                                `tblrental`.`RentalAmount5`,
                                                0)))))) * 100),
                            100) AS `Inflation Perc`,
                            `tblrental`.`country`
                FROM
                    `tblrental`
                WHERE
                    ((`tblrental`.`Type` = 'Supplier')
                        AND (CAST(NOW() AS DATE) < `tblrental`.`EndDate`))",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `email_addresses` VARCHAR(5000) NULL DEFAULT '' AFTER `user_smart_invoice`;",
            @"ALTER TABLE `tblrental` ADD COLUMN `country` VARCHAR(45) NULL AFTER `Type`;",


            @"DROP VIEW IF EXISTS view_ibt_transfers; CREATE VIEW view_ibt_transfers AS SELECT l.doc_number, l.item_code, l.description, l.quantity, l.sale_date, l.store, l.doc_type, m.description As store_name FROM tblsaleslines l JOIN tblmultistore m ON l.store=m.code WHERE doc_type IN (20, 21);",
            @"CREATE TABLE tblcontainerloads (id BIGINT AUTO_INCREMENT PRIMARY KEY, reference VARCHAR(100), created_at DATETIME, container_type VARCHAR(50), total_cbm DECIMAL(18,4), total_weight DECIMAL(18,4));",
            @"CREATE TABLE tblcontainerloadlines (id BIGINT AUTO_INCREMENT PRIMARY KEY, header_id BIGINT, item_code VARCHAR(50), description VARCHAR(400), qty DECIMAL(18,4), unit_cbm DECIMAL(18,6), total_cbm DECIMAL(18,6), weight DECIMAL(18,4), fob DECIMAL(18,4));",
            @"ALTER TABLE `tblgroups` ADD COLUMN `returned_income` VARCHAR(9) NULL DEFAULT '5200000' AFTER `ibt`;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `retained_income` VARCHAR(9) NULL DEFAULT '5200000' AFTER `category`;",
            @"CREATE TABLE IF NOT EXISTS tblyearendaudit (ID INT AUTO_INCREMENT PRIMARY KEY,RunDate DATETIME,YearEndDate DATE,Store CHAR(3),RetainedAccount CHAR(20),Amount DECIMAL(12,2),TrialBalance DECIMAL(12,2),UserName VARCHAR(100));",
            @"CREATE TABLE `tblcontainer` ( `ID` INT NOT NULL AUTO_INCREMENT, `number` VARCHAR(45) NULL, `container_type` VARCHAR(45) NULL, `item_code` VARCHAR(100) NULL, `qty` DECIMAL(60,3) NULL DEFAULT 0.000, `unit_cbm` DECIMAL(60,3) NULL DEFAULT 0.000, `weight` DECIMAL(60,3) NULL DEFAULT 0.000, `fob_usd` DECIMAL(60,3) NULL DEFAULT 0.000, `pallets` DECIMAL(60,3) NULL DEFAULT 0.000, `volume` DECIMAL(60,3) NULL DEFAULT 0.000, PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblinventory` ADD COLUMN `duty_per` DECIMAL(64,2) NULL DEFAULT 0.00 AFTER `unit_cost_overseas`;",
            @"CREATE TABLE `tblnotifications` (`ID` INT NOT NULL AUTO_INCREMENT, `message` VARCHAR(1000) NULL, `read` INT NULL DEFAULT 0, `date` DATE NULL, `time` TIME NULL, `user` VARCHAR(1000) NULL, PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblcontainer` ADD COLUMN `insurance` DECIMAL(60,3) NULL DEFAULT '0.000';",
            @"ALTER TABLE `tblcontainer` ADD COLUMN `logistics` DECIMAL(60,3) NULL DEFAULT '0.000';",
            @"ALTER TABLE `tblcontainer` ADD COLUMN `deposit` DECIMAL(60,3) NULL DEFAULT '0.000';",
            @"ALTER TABLE `tblcontainer` ADD COLUMN `exchange_rate` DECIMAL(60,3) NULL DEFAULT 1.000;",
            @"ALTER TABLE `tblcontainer` ADD COLUMN `supplier` VARCHAR(45) NULL DEFAULT '';",
            @"DROP VIEW IF EXISTS view_stock_aging; CREATE VIEW view_stock_aging as SELECT 
                                x.item_code,
                                i.description_1, x.store_code, CASE WHEN alias IS NULL OR alias = '' THEN s.description ELSE alias END As store_name,
                                c.description AS category,

                                IFNULL(SUM(CASE WHEN age_days <= 30 THEN stock_value ELSE 0 END), 0.00) AS `<30 days`,
                                IFNULL(SUM(CASE WHEN age_days BETWEEN 31 AND 90 THEN stock_value ELSE 0 END), 0.00) AS `31-90 days`,
                                IFNULL(SUM(CASE WHEN age_days BETWEEN 91 AND 180 THEN stock_value ELSE 0 END), 0.00) AS `91-180 days`,
                                IFNULL(SUM(CASE WHEN age_days > 180 THEN stock_value ELSE 0 END), 0.00) AS `>180 days`,

                                IFNULL(SUM(stock_value), 0.00) AS total_value

                            FROM (
                                SELECT 
                                    t.item_code,
                                    t.store_code,
                                    i.category_main,

                                    -- STOCK QTY
                                    (
                                        (t.opening_qty + t.qty_buy_last + t.qty_buy_this_01 + t.qty_buy_this_02 + t.qty_buy_this_03 +
                                         t.qty_buy_this_04 + t.qty_buy_this_05 + t.qty_buy_this_06 +
                                         t.qty_buy_this_07 + t.qty_buy_this_08 + t.qty_buy_this_09 +
                                         t.qty_buy_this_10 + t.qty_buy_this_11 + t.qty_buy_this_12 +
                                         t.qty_buy_this_13)

                                      + (t.qty_adjust_last + t.qty_adjust_this_01 + t.qty_adjust_this_02 + t.qty_adjust_this_03 +
                                         t.qty_adjust_this_04 + t.qty_adjust_this_05 + t.qty_adjust_this_06 +
                                         t.qty_adjust_this_07 + t.qty_adjust_this_08 + t.qty_adjust_this_09 +
                                         t.qty_adjust_this_10 + t.qty_adjust_this_11 + t.qty_adjust_this_12 +
                                         t.qty_adjust_this_13)

                                      - (t.qty_sell_last + t.qty_sell_this_01 + t.qty_sell_this_02 + t.qty_sell_this_03 +
                                         t.qty_sell_this_04 + t.qty_sell_this_05 + t.qty_sell_this_06 +
                                         t.qty_sell_this_07 + t.qty_sell_this_08 + t.qty_sell_this_09 +
                                         t.qty_sell_this_10 + t.qty_sell_this_11 + t.qty_sell_this_12 +
                                         t.qty_sell_this_13)
                                    ) AS stock_qty,

                                    -- AVG COST
                                    t.qty_buy_this_13  AS avg_cost,

                                    -- AGE
                                    DATEDIFF(CURDATE(), 
                                        GREATEST(t.last_purchase_date, t.last_sale_date)
                                    ) AS age_days,

                                    -- STOCK VALUE
                                    (
                                        (
                                            (t.opening_qty + t.qty_buy_last + t.qty_buy_this_01 + t.qty_buy_this_02 + t.qty_buy_this_03 +
                                             t.qty_buy_this_04 + t.qty_buy_this_05 + t.qty_buy_this_06 +
                                             t.qty_buy_this_07 + t.qty_buy_this_08 + t.qty_buy_this_09 +
                                             t.qty_buy_this_10 + t.qty_buy_this_11 + t.qty_buy_this_12 +
                                             t.qty_buy_this_13)

                                          + (t.qty_adjust_last + t.qty_adjust_this_01 + t.qty_adjust_this_02 + t.qty_adjust_this_03 +
                                             t.qty_adjust_this_04 + t.qty_adjust_this_05 + t.qty_adjust_this_06 +
                                             t.qty_adjust_this_07 + t.qty_adjust_this_08 + t.qty_adjust_this_09 +
                                             t.qty_adjust_this_10 + t.qty_adjust_this_11 + t.qty_adjust_this_12 +
                                             t.qty_adjust_this_13)

                                          - (t.qty_sell_last + t.qty_sell_this_01 + t.qty_sell_this_02 + t.qty_sell_this_03 +
                                             t.qty_sell_this_04 + t.qty_sell_this_05 + t.qty_sell_this_06 +
                                             t.qty_sell_this_07 + t.qty_sell_this_08 + t.qty_sell_this_09 +
                                             t.qty_sell_this_10 + t.qty_sell_this_11 + t.qty_sell_this_12 +
                                             t.qty_sell_this_13)
                                        )
                                        *
                                        (
                                            t.qty_buy_this_13
                                        )
                                    ) AS stock_value

                                FROM tblmultistoretrn t
                                JOIN tblinventory i ON t.item_code = i.item_code
                            ) x

                            JOIN tblinventory i ON x.item_code = i.item_code
                            JOIN tblinventorycategory c ON x.category_main = c.code
                            JOIN tblmultistore s ON x.store_code=s.code

                            GROUP BY 
                                x.item_code,
                                i.description_1,
                                c.description

                            ORDER BY 
                                c.description,
                                x.item_code;",
            @"CREATE TABLE tblzradeviceconfig (ID int NOT NULL AUTO_INCREMENT, Tpin VARCHAR(20), BranchId VARCHAR(10), DeviceSerial VARCHAR(100), SdcId VARCHAR(50), MrcNo VARCHAR(50), LastSaleInvoice BIGINT, LastSaleReceipt BIGINT, LastPurchaseInvoice BIGINT, Initialized BIT, CreatedAt DATE);",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `tpin_number` VARCHAR(100) NULL DEFAULT '1000000000';",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPDeleteDoc` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `linkedSmartInvoice` VARCHAR(1000) NULL DEFAULT '';",
            @"ALTER TABLE `tblsuppliers` ADD COLUMN `supplier_tpin` VARCHAR(500) NULL DEFAULT '1000000000';",
            @"CREATE TABLE `tbluserstores` (`ID` INT NOT NULL AUTO_INCREMENT, `username` VARCHAR(100) NULL, `store` VARCHAR(10) NULL, PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tblsalesheader` CHANGE COLUMN `vsdcRcptPbctDate` `vsdcRcptPbctDate` VARCHAR(500) NULL DEFAULT '20200430101608';",
            @"ALTER TABLE `tblsalesheader` CHANGE COLUMN `delivery_date` `delivery_date` DATETIME NULL DEFAULT '2001-01-01 11:13:19';",
            @"CREATE TABLE `tbltilldatabase` (`ID` INT NOT NULL AUTO_INCREMENT,`tillServer` VARCHAR(100) NULL DEFAULT 'localhost',`tillDB` VARCHAR(100) NULL DEFAULT 'till',`tillUser` VARCHAR(100) NULL DEFAULT 'root',`tillPass` VARCHAR(100) NULL DEFAULT 'pass',`tillPort` VARCHAR(45) NULL DEFAULT '3306',PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `fontName` VARCHAR(45) NULL DEFAULT 'Arial'",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `promptEmail` TINYINT NULL DEFAULT 0 AFTER `fontName`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `zimraUsed` TINYINT NULL DEFAULT 0 AFTER `promptEmail`;",
            @"ALTER TABLE `tmpsale` ADD COLUMN `hs_code` VARCHAR(45) NULL AFTER `comm_group`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `hs_code` VARCHAR(45) NULL DEFAULT '' AFTER `com_group`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `receiptCurrency` VARCHAR(45) NULL AFTER `zimraUsed`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `nonVatClient` TINYINT NULL DEFAULT 0 AFTER `receiptCurrency`;",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `quantity` `quantity` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `excl_price` `excl_price` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `incl_price` `incl_price` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `tax` `tax` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `tax_per` `tax_per` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `incl_line_total` `incl_line_total` DECIMAL(20,3) NULL DEFAULT '0.000' , CHANGE COLUMN `deposit` `deposit` DECIMAL(20,3) NULL DEFAULT '0.00' , CHANGE COLUMN `total_incl_disc` `total_incl_disc` DECIMAL(20,3) NULL DEFAULT '0.00' , CHANGE COLUMN `cost_price` `cost_price` DECIMAL(20,3) NULL DEFAULT '0.00' , CHANGE COLUMN `net_mass` `net_mass` DECIMAL(20,3) NULL DEFAULT '0.00' , CHANGE COLUMN `link_qty` `link_qty` DECIMAL(20,3) NULL DEFAULT '0.00' , CHANGE COLUMN `qty_left` `qty_left` DECIMAL(20,3) NULL DEFAULT '0.000' ;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `slipTermsConditions` TEXT NULL AFTER `nonVatClient`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `supportingTitle` VARCHAR(45) NULL DEFAULT 'Delivery Note' AFTER `slipTermsConditions`;",
            @"ALTER TABLE `tbltillsettings` ADD COLUMN `directSyncERP` TINYINT NULL DEFAULT 0 AFTER `supportingTitle`, ADD COLUMN `branchCode` VARCHAR(45) NULL AFTER `directSyncERP`, ADD COLUMN `onlineServer` VARCHAR(45) NULL DEFAULT '41.77.30.252' AFTER `branchCode`, ADD COLUMN `onlineDatabase` VARCHAR(45) NULL DEFAULT 'bit_drywall' AFTER `onlineServer`, ADD COLUMN `onlineUsername` VARCHAR(45) NULL DEFAULT 'morne' AFTER `onlineDatabase`, ADD COLUMN `onlinePassword` VARCHAR(4500) NULL DEFAULT '@SytA7de-M' AFTER `onlineUsername`, ADD COLUMN `onlinePort` VARCHAR(45) NULL DEFAULT '3306' AFTER `onlinePassword`;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `SyncComputer` VARCHAR(5000) NULL DEFAULT 'SERVER01', ADD COLUMN `SettingName` VARCHAR(45) NULL DEFAULT 'SyncComputer', ADD COLUMN `SyncInterval` INT NULL DEFAULT 5;",
            @"CREATE TABLE `tblzracountry` (`ID` INT NOT NULL AUTO_INCREMENT, `code` VARCHAR(3) NULL, `description` VARCHAR(500) NULL, PRIMARY KEY (`ID`));",
            @"ALTER TABLE tblsalesheader
                ADD INDEX idx_header_date (sale_date),
                ADD INDEX idx_header_date_store (sale_date, store),
                ADD INDEX idx_header_customer (customer),
                ADD INDEX idx_header_salescode (sales_code),
                ADD INDEX idx_header_doctype_date (doc_type, sale_date),
                ADD INDEX idx_header_user_date (user_id, sale_date);",
            @"ALTER TABLE tblsaleslines
                ADD INDEX idx_lines_item_code (item_code),
                ADD INDEX idx_lines_date (sale_date),
                ADD INDEX idx_lines_cat (category),
                ADD INDEX idx_lines_type (type),
                ADD INDEX idx_lines_doctype (doc_type),
                ADD INDEX idx_lines_rep_code (rep_code),
                ADD INDEX idx_lines_store (store),
                ADD INDEX idx_lines_docnumber (doc_number);",
            @"CREATE TABLE tblprocstockcoverage (id INT AUTO_INCREMENT PRIMARY KEY, item_code VARCHAR(100), description VARCHAR(500) DEFAULT '', store VARCHAR(10), stock_on_hand DECIMAL(20,3), daily_demand DECIMAL(20,3), coverage_days DECIMAL(20,2), status VARCHAR(20), calculated_date DATETIME, INDEX idx_item_store (item_code, store), INDEX idx_status (status), INDEX idx_store (store));",
            @"CREATE TABLE tblprocsettings (critical_days INT DEFAULT 7, warning_days INT DEFAULT 14);",
            @"INSERT INTO tblprocsettings
                (
                    critical_days,
                    warning_days
                )
                SELECT 
                    7,
                    14
                WHERE NOT EXISTS
                (
                    SELECT 1 
                    FROM tblprocsettings
                );",
            @"CREATE TABLE tblprocforecast
                (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    item_code VARCHAR(100),
                    store_code VARCHAR(10),
                    avg_daily_demand DECIMAL(20,4),
                    forecast_30_days DECIMAL(20,4),
                    forecast_60_days DECIMAL(20,4),
                    forecast_90_days DECIMAL(20,4),
                    calculated_date DATETIME,
                    INDEX idx_item_store(item_code, store_code)
                );",
            @"ALTER TABLE `tblprocforecast` ADD COLUMN `store_code` VARCHAR(4) NULL DEFAULT '001';",
            @"ALTER TABLE `tblprocforecast` ADD COLUMN `store` VARCHAR(4) NULL DEFAULT '001';",
            @"DROP PROCEDURE IF EXISTS sp_generate_forecast;

                CREATE PROCEDURE sp_generate_forecast()
                BEGIN

                    TRUNCATE TABLE tblprocforecastdaily;

                    INSERT INTO tblprocforecastdaily
                    (
                        item_code,
                        store_code,
                        total_sales_90days,
                        avg_daily_demand,
                        calculated_date
                    )

                    SELECT

                        sl.item_code,
                        sl.store,

                        SUM(sl.quantity) AS total_sales_90days,

                        ROUND(SUM(sl.quantity) / 90, 3) AS avg_daily_demand,

                        NOW()

                    FROM tblsaleslines sl

                    WHERE
                        sl.sale_date >= CURDATE() - INTERVAL 90 DAY
                        AND sl.quantity > 0
                        AND sl.doc_type IN (1, 2)

                    GROUP BY
                        sl.item_code,
                        sl.store;

                END;",
            @"DROP PROCEDURE IF EXISTS sp_generate_stock_coverage;

                CREATE PROCEDURE sp_generate_stock_coverage()
                BEGIN

                    DECLARE v_critical_days INT DEFAULT 7;
                    DECLARE v_warning_days INT DEFAULT 14;

                    SELECT critical_days
                    INTO v_critical_days
                    FROM tblprocsettings
                    LIMIT 1;

                    SELECT warning_days
                    INTO v_warning_days
                    FROM tblprocsettings
                    LIMIT 1;

                    TRUNCATE TABLE tblprocstockcoverage;

                    INSERT INTO tblprocstockcoverage
                    (
                        item_code,
                        description,
                        store,
                        stock_on_hand,
                        daily_demand,
                        coverage_days,
                        status,
                        calculated_date
                    )

                    SELECT

                        ms.item_code,

                        IFNULL(i.description_1,'') AS description,

                        ms.store_code,

                        stock_data.stock_on_hand,

                        IFNULL(f.avg_daily_demand,0) AS daily_demand,

                        CASE
                            WHEN IFNULL(f.avg_daily_demand,0) <= 0
                                THEN 9999

                            ELSE ROUND(
                                stock_data.stock_on_hand / f.avg_daily_demand
                            ,2)
                        END AS coverage_days,

                        CASE

                            WHEN
                            (
                                CASE
                                    WHEN IFNULL(f.avg_daily_demand,0) <= 0
                                        THEN 9999

                                    ELSE (
                                        stock_data.stock_on_hand / f.avg_daily_demand
                                    )
                                END
                            ) < v_critical_days

                            THEN 'CRITICAL'

                            WHEN
                            (
                                CASE
                                    WHEN IFNULL(f.avg_daily_demand,0) <= 0
                                        THEN 9999

                                    ELSE (
                                        stock_data.stock_on_hand / f.avg_daily_demand
                                    )
                                END
                            ) < v_warning_days

                            THEN 'WARNING'

                            ELSE 'HEALTHY'

                        END AS status,

                        NOW()

                    FROM tblmultistoretrn ms

                    INNER JOIN
                    (
                        SELECT

                            id,

                            (
                                (qty_buy_last + qty_adjust_last + opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13) - 
                                (qty_sell_last + qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13)
                            ) AS stock_on_hand

                        FROM tblmultistoretrn

                    ) stock_data
                        ON ms.id = stock_data.id

                    LEFT JOIN tblprocforecastdaily f
                        ON ms.item_code = f.item_code
                        AND ms.store_code = f.store

                    LEFT JOIN tblinventory i
                        ON ms.item_code = i.item_code;

                END;",
            @"CREATE TABLE tblprocrebalancing (id INT AUTO_INCREMENT PRIMARY KEY, item_code VARCHAR(100), description VARCHAR(500), source_store VARCHAR(10), destination_store VARCHAR(10), source_coverage DECIMAL(20,2), destination_coverage DECIMAL(20,2), transfer_qty DECIMAL(20,3), reason VARCHAR(100), status VARCHAR(20) DEFAULT 'PENDING', calculated_date DATETIME, INDEX idx_item (item_code), INDEX idx_source (source_store), INDEX idx_destination (destination_store), INDEX idx_status (status));",
            @"ALTER TABLE tblprocsettings ADD excess_days INT DEFAULT 60;",
            @"CREATE TABLE tblapikeys (ID INT AUTO_INCREMENT PRIMARY KEY, api_key VARCHAR(200) NOT NULL, company_code VARCHAR(50), description VARCHAR(255), enabled INT DEFAULT 1, created_date DATETIME, expiry_date DATETIME, created_by VARCHAR(100), last_used DATETIME, permissions TEXT);",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `WhatsAppNumber` VARCHAR(100) NULL DEFAULT '';",
            @"CREATE TABLE `tbltwilioparameters` (`ID` INT NOT NULL AUTO_INCREMENT,`accountSid` VARCHAR(500) NULL DEFAULT '',`authToken` VARCHAR(500) NULL DEFAULT '',PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbltwilioparameters` ADD COLUMN `appUrl` VARCHAR(500) NULL DEFAULT 'https://erp-inv.onrender.com/' AFTER `authToken`;",
            @"CREATE TABLE tblwhatsapporders (id INT AUTO_INCREMENT PRIMARY KEY,cellphone VARCHAR(20),customer_code VARCHAR(20),message LONGTEXT,status VARCHAR(20),created_date DATETIME)",
            @"DROP PROCEDURE IF EXISTS sp_WeeklyCustomerMetrics;
                CREATE PROCEDURE sp_WeeklyCustomerMetrics
                (
                    IN pStartDate DATE,
                    IN pEndDate DATE
                )
                BEGIN

                SELECT
                    s.store AS Branch,
                    m.alias AS 'Branch Name',
                    m.CurrencySymbol,

                    COUNT(DISTINCT s.customer) AS 'Customers Saved',

                    (
                        COUNT(DISTINCT CASE WHEN s.doc_type = 1 THEN s.doc_number END)
                        -
                        COUNT(DISTINCT CASE WHEN s.doc_type = 2 THEN s.doc_number END)
                    ) AS 'Total Invoices',

                    SUM(
                        CASE
                            WHEN s.doc_type = 1 THEN s.quantity
                            WHEN s.doc_type = 2 THEN -s.quantity
                            ELSE 0
                        END
                    ) AS 'Quantity Sold',

                    SUM(
                        CASE
                            WHEN s.doc_type = 1 THEN (s.incl_line_total - s.tax)
                            WHEN s.doc_type = 2 THEN -(s.incl_line_total - s.tax)
                            ELSE 0
                        END
                    ) AS 'Total Value Excl'

                FROM tblsaleslines s

                INNER JOIN tblmultistore m
                    ON s.store = m.code

                INNER JOIN tblcustomers c
                    ON s.customer = c.Code
                   AND s.store = c.Store

                WHERE s.sale_date BETWEEN pStartDate AND pEndDate
                  AND s.customer <> ''
                  AND c.Category NOT IN ('001','005','006','025')

                GROUP BY
                    s.store,
                    m.alias,
                    m.CurrencySymbol

                ORDER BY
                    s.store;

                END;",
            @"ALTER TABLE tblinventory ADD COLUMN abc_class CHAR(1) DEFAULT 'C';",
            @"ALTER TABLE `tbltwilioparameters` ADD COLUMN `marketingMsg` VARCHAR(500) NULL DEFAULT '';",
            @"ALTER TABLE `tblsaleslines` CHANGE COLUMN `unit` `unit` VARCHAR(25) NULL DEFAULT 'EA';",
            @"DROP VIEW IF EXISTS view_store_basket_value; CREATE VIEW view_store_basket_value AS SELECT s.store AS Branch,
                    m.alias AS 'Branch Name',
    
                    MONTHNAME(s.sale_date) AS `Month`,
                    YEAR(s.sale_date) AS `Year`,

                    COUNT(DISTINCT s.customer) AS 'Customers Saved',
    
                    (
                        COUNT(DISTINCT CASE WHEN s.doc_type = 1 THEN s.doc_number END)
                        -
                        COUNT(DISTINCT CASE WHEN s.doc_type = 2 THEN s.doc_number END)
                    ) AS 'Total Invoices',
    
                    ROUND(
                        (
                            COUNT(DISTINCT CASE WHEN s.doc_type = 1 THEN s.doc_number END)
                            -
                            COUNT(DISTINCT CASE WHEN s.doc_type = 2 THEN s.doc_number END)
                        ) / NULLIF(COUNT(DISTINCT s.customer), 0),
                        2
                    ) AS 'Avg Invoices Per Customer',

                    SUM(
                        s.quantity
                    ) AS 'Quantity Sold',

                    SUM(
                        (s.incl_line_total - s.tax)
                    ) AS 'Total Value Excl',

                    ROUND(
                        SUM(
                            (s.incl_line_total - s.tax)
                        ) / NULLIF(
                            (
                                COUNT(DISTINCT CASE WHEN s.doc_type = 1 THEN s.doc_number END)
                                -
                                COUNT(DISTINCT CASE WHEN s.doc_type = 2 THEN s.doc_number END)
                            ),
                            0
                        ),
                        2
                    ) AS 'Avg Basket Value',

                    ROUND(
                        SUM(
                            s.quantity
                        ) / NULLIF(
                            (
                                COUNT(DISTINCT CASE WHEN s.doc_type = 1 THEN s.doc_number END)
                                -
                                COUNT(DISTINCT CASE WHEN s.doc_type = 2 THEN s.doc_number END)
                            ),
                            0
                        ),
                        2
                    ) AS 'Items Per Invoice',

                    ROUND(
                        SUM(
                            (s.incl_line_total - s.tax)
                        ) / NULLIF(COUNT(DISTINCT s.customer), 0),
                        2
                    ) AS 'Sales Per Customer'
        
                    FROM tblsaleslines s
                INNER JOIN tblmultistore m
                    ON s.store = m.code
    
                INNER JOIN tblcustomers c
                    ON s.customer = c.Code
                   AND s.store = c.Store

                WHERE s.doc_type IN (1, 2)
  
                GROUP BY
                    s.store,
                    YEAR(s.sale_date),
                    MONTH(s.sale_date)

                ORDER BY
                    s.store,
                    YEAR(s.sale_date),
                    MONTH(s.sale_date);",
            @"CREATE OR REPLACE VIEW vw_procurement_items AS

                SELECT

                    c.item_code,

                    i.description_1,

                    i.supplier,

                    i.abc_class,

                    c.store,

                    c.stock_on_hand,

                    c.daily_demand,

                    c.coverage_days,

                    c.status,

                    ms.reorder_min,

                    ms.reorder_max,

                    ms.selling_incl_1,

                    cat.description AS category

                FROM tblprocstockcoverage c

                INNER JOIN tblmultistoretrn ms
                    ON c.item_code = ms.item_code
                    AND c.store = ms.store_code

                LEFT JOIN tblinventory i
                    ON c.item_code = i.item_code

                LEFT JOIN tblinventorycategory cat
                    ON i.category_main = cat.code;",
            @"CREATE TABLE tblprocabc
                (
                    id INT AUTO_INCREMENT PRIMARY KEY,

                    item_code VARCHAR(100),
                    description VARCHAR(255),

                    annual_sales_value DECIMAL(20,2),

                    cumulative_percent DECIMAL(10,2),

                    abc_class CHAR(1),

                    calculated_date DATETIME,

                    INDEX idx_item(item_code),
                    INDEX idx_class(abc_class)
                );",
            @"DROP PROCEDURE IF EXISTS sp_generate_abc_classification;

            CREATE PROCEDURE sp_generate_abc_classification()
            BEGIN

                DECLARE v_total_sales DECIMAL(20,2);

                DELETE FROM tblprocabc;

                SELECT IFNULL(SUM(incl_line_total),0)
                INTO v_total_sales
                FROM tblsaleslines
                WHERE sale_date >= DATE_SUB(CURDATE(), INTERVAL 12 MONTH);

                INSERT INTO tblprocabc
                (
                    item_code,
                    description,
                    annual_sales_value,
                    calculated_date
                )
                SELECT
                    sl.item_code,
                    MAX(i.description_1),
                    SUM(sl.incl_line_total),
                    NOW()
                FROM tblsaleslines sl
                LEFT JOIN tblinventory i
                    ON sl.item_code = i.item_code
                WHERE sl.sale_date >= DATE_SUB(CURDATE(), INTERVAL 12 MONTH)
                GROUP BY sl.item_code;

                SET @running_total := 0;

                UPDATE tblprocabc p
                JOIN
                (
                    SELECT
                        id,
                        annual_sales_value,
                        (@running_total := @running_total + annual_sales_value) AS running_value
                    FROM tblprocabc
                    ORDER BY annual_sales_value DESC
                ) x
                    ON p.id = x.id
                SET p.cumulative_percent =
                    ROUND(
                        (x.running_value / v_total_sales) * 100,
                        2
                    );

                UPDATE tblprocabc
                SET abc_class =
                CASE
                    WHEN cumulative_percent <= 80 THEN 'A'
                    WHEN cumulative_percent <= 95 THEN 'B'
                    ELSE 'C'
                END;

                UPDATE tblinventory i
                INNER JOIN tblprocabc a
                    ON i.item_code = a.item_code
                SET i.abc_class = a.abc_class;

            END;",
            @"CREATE TABLE tblprocsuggestedpo
            (
                id INT NOT NULL AUTO_INCREMENT,

                item_code VARCHAR(50),
                description VARCHAR(255),

                store VARCHAR(10),
                supplier VARCHAR(100),

                stock_on_hand DECIMAL(20,3),
                daily_demand DECIMAL(20,3),

                reorder_min DECIMAL(20,3),
                reorder_max DECIMAL(20,3),

                suggested_qty DECIMAL(20,3),

                abc_class CHAR(1),

                coverage_days DECIMAL(20,2),

                status VARCHAR(20),

                generated_date DATETIME,

                PRIMARY KEY (id),

                KEY idx_supplier (supplier),
                KEY idx_store (store),
                KEY idx_item (item_code)
            );",
            @"DROP PROCEDURE IF EXISTS sp_generate_suggested_po;

                CREATE PROCEDURE sp_generate_suggested_po()
                BEGIN

                    DELETE FROM tblprocsuggestedpo;

                    INSERT INTO tblprocsuggestedpo
                    (
                        item_code,
                        description,
                        store,
                        supplier,

                        stock_on_hand,
                        daily_demand,

                        reorder_min,
                        reorder_max,

                        suggested_qty,

                        abc_class,

                        coverage_days,

                        status,

                        generated_date
                    )

                    SELECT

                        c.item_code,

                        i.description_1,

                        c.store,

                        i.supplier,

                        c.stock_on_hand,

                        c.daily_demand,

                        ms.reorder_min,

                        ms.reorder_max,

                        CASE

                            WHEN c.stock_on_hand <= ms.reorder_min

                            THEN ROUND(
                                ms.reorder_max - c.stock_on_hand
                            ,0)

                            ELSE 0

                        END AS suggested_qty,

                        IFNULL(i.abc_class,'C'),

                        c.coverage_days,

                        c.status,

                        NOW()

                    FROM tblprocstockcoverage c

                    INNER JOIN tblmultistoretrn ms
                        ON c.item_code = ms.item_code
                        AND c.store = ms.store_code

                    INNER JOIN tblinventory i
                        ON c.item_code = i.item_code

                    WHERE

                        c.status IN ('CRITICAL','WARNING')

                        OR

                        c.stock_on_hand <= ms.reorder_min;

                END;",
            @"ALTER TABLE tblmultistoretrn
                ADD INDEX idx_item_store
                (
                    item_code,
                    store_code
                );",
            @"ALTER TABLE tblinventory
                ADD INDEX idx_item_code
                (
                    item_code
                );",
            @"ALTER TABLE `tbltwilioparameters` ADD COLUMN `aiapikey` VARCHAR(1000) NULL DEFAULT '';",
            @"ALTER TABLE `tbltwilioparameters` ADD COLUMN `grokapikey` VARCHAR(1000) NULL DEFAULT '',ADD COLUMN `useopenai` INT NULL DEFAULT 0,ADD COLUMN `usegrokai` INT NULL DEFAULT 0;",
            @"INSERT INTO `tbltwilioparameters`
                (
                    ID
                )
                SELECT
                    '1'
                WHERE NOT EXISTS
                (
                    SELECT 1
                    FROM tbltwilioparameters
                );",
            @"CREATE TABLE tblzracodes (id INT AUTO_INCREMENT PRIMARY KEY, cdCls VARCHAR(10), cdClsNm VARCHAR(100), cd VARCHAR(20), cdNm VARCHAR(255), userDfnNm1 VARCHAR(255), last_updated DATETIME);",
            @"CREATE TABLE `tblzraimports` (`id` int NOT NULL AUTO_INCREMENT, `task_cd` varchar(50) DEFAULT NULL, `item_classification` varchar(100) DEFAULT NULL, `declaration_no` varchar(100) DEFAULT NULL, `item_code` varchar(50) DEFAULT NULL, `item_name` varchar(255) DEFAULT NULL, `quantity` decimal(18,4) DEFAULT '0.0000', `amount` decimal(18,4) DEFAULT NULL, `fetched_date` datetime DEFAULT NULL, `processed` tinyint DEFAULT '0', `qty` decimal(18,4) DEFAULT '0.0000', `price` decimal(18,4) DEFAULT '0.0000', `supply_amount` decimal(18,4) DEFAULT '0.0000', `total_amount` decimal(18,4) DEFAULT '0.0000', `country_code` varchar(45) DEFAULT NULL, `imported_date` date DEFAULT NULL, PRIMARY KEY (`id`));",
            @"CREATE TABLE tblitemsuppliers (id INT AUTO_INCREMENT PRIMARY KEY, item_code VARCHAR(50) NOT NULL, supplier_code VARCHAR(50) NOT NULL, is_primary TINYINT DEFAULT 0, lead_time_days INT DEFAULT 0, reliability_percent DECIMAL(10,2) DEFAULT 100, supplier_price DECIMAL(18,2) DEFAULT 0, minimum_order_qty DECIMAL(18,2) DEFAULT 0, preferred_rank INT DEFAULT 999);",
            @"ALTER TABLE tblzraimports ADD approved TINYINT DEFAULT 0;",
            @"CREATE OR REPLACE VIEW vw_proc_daily_demand AS

                SELECT

                item_code,

                store,

                sale_date,

                SUM(
                    CASE
                        WHEN doc_type IN (1, 2) THEN quantity
                        ELSE 0
                    END
                ) AS net_qty

                FROM tblsaleslines

                WHERE
                doc_type IN (1,2)

                GROUP BY

                item_code,
                store,
                sale_date;",
            @"DROP PROCEDURE IF EXISTS sp_generate_rebalancing;

                CREATE PROCEDURE sp_generate_rebalancing()
                BEGIN

                    DECLARE v_critical_days INT DEFAULT 7;
                    DECLARE v_excess_days INT DEFAULT 60;

                    SELECT critical_days
                    INTO v_critical_days
                    FROM tblprocsettings
                    LIMIT 1;

                    SELECT excess_days
                    INTO v_excess_days
                    FROM tblprocsettings
                    LIMIT 1;

                    DELETE FROM tblprocrebalancing;

                    INSERT INTO tblprocrebalancing
                    (
                        item_code,
                        description,

                        source_store,
                        destination_store,

                        source_coverage,
                        destination_coverage,

                        transfer_qty,

                        reason,

                        calculated_date
                    )

                    SELECT

                        excess.item_code,

                        excess.description,

                        excess.store AS source_store,

                        shortage.store AS destination_store,

                        excess.coverage_days,

                        shortage.coverage_days,

                        ROUND(
                            (
                                excess.stock_on_hand
                                - (excess.daily_demand * 30)
                            ) / 2
                        ,0) AS transfer_qty,

                        'EXCESS STOCK REBALANCING',

                        NOW()

                    FROM tblprocstockcoverage excess

                    INNER JOIN tblprocstockcoverage shortage
                        ON excess.item_code = shortage.item_code
                        AND excess.store <> shortage.store

                    WHERE

                        excess.coverage_days > v_excess_days

                        AND shortage.coverage_days < v_critical_days

                        AND excess.stock_on_hand > 0

                        AND shortage.daily_demand > 0;

                END;",
            @"DROP PROCEDURE IF EXISTS sp_generate_rebalancing_v2;

            CREATE PROCEDURE sp_generate_rebalancing_v2()
            BEGIN

                DECLARE v_critical_days INT DEFAULT 14;
                DECLARE v_excess_days INT DEFAULT 90;

                DELETE FROM tblprocrebalancing;

                INSERT INTO tblprocrebalancing
                (
                    item_code,
                    description,
                    source_store,
                    destination_store,
                    source_coverage,
                    destination_coverage,
                    transfer_qty,
                    reason,
                    status,
                    calculated_date
                )
                SELECT

                    e.item_code,

                    i.description_1,

                    e.store_code AS source_store,

                    d.store_code AS destination_store,

                    e.coverage_days AS source_coverage,

                    d.coverage_days AS destination_coverage,

                    LEAST
                    (
                        ROUND(
                            e.stock_on_hand -
                            (e.avg_daily_demand * 60),
                            0
                        ),

                        ROUND(
                            (d.avg_daily_demand * 30) -
                            d.stock_on_hand,
                            0
                        )
                    ) AS transfer_qty,

                    CONCAT(
                        'Move stock from ',
                        e.store_code,
                        ' to ',
                        d.store_code,
                        ' (',
                        ROUND(e.coverage_days,0),
                        ' days -> ',
                        ROUND(d.coverage_days,0),
                        ' days)'
                    ) AS reason,

                    'PENDING',

                    NOW()

                FROM vw_proc_coverage e

                INNER JOIN vw_proc_coverage d
                    ON e.item_code = d.item_code
                    AND e.store_code <> d.store_code

                INNER JOIN tblinventory i
                    ON e.item_code = i.item_code

                WHERE

                    e.coverage_days > v_excess_days

                    AND d.coverage_days < v_critical_days

                    AND e.stock_on_hand > 0

                    AND d.avg_daily_demand > 0

                    AND LEAST
                    (
                        ROUND(
                            e.stock_on_hand -
                            (e.avg_daily_demand * 60),
                            0
                        ),

                        ROUND(
                            (d.avg_daily_demand * 30) -
                            d.stock_on_hand,
                            0
                        )
                    ) > 0;

            END;",
            @"DROP PROCEDURE IF EXISTS sp_generate_forecast_v2;

                CREATE PROCEDURE sp_generate_forecast_v2()
                BEGIN

                DELETE FROM tblprocforecast;

                INSERT INTO tblprocforecast
                (
                    item_code,
                    store_code,
                    avg_daily_demand,
                    forecast_30_days,
                    forecast_60_days,
                    forecast_90_days,
                    calculated_date
                )

                SELECT

                    item_code,

                    store AS store_code,

                    ROUND(
                        SUM(
                            CASE
                                WHEN doc_type IN (1,2) THEN quantity
                                ELSE 0
                            END
                        ) / 90,
                        4
                    ) AS avg_daily_demand,

                    ROUND(
                        (
                            SUM(
                                CASE
                                    WHEN doc_type IN (1,2) THEN quantity
                                    ELSE 0
                                END
                            ) / 90
                        ) * 30,
                        2
                    ),

                    ROUND(
                        (
                            SUM(
                                CASE
                                    WHEN doc_type IN (1,2) THEN quantity
                                    ELSE 0
                                END
                            ) / 90
                        ) * 60,
                        2
                    ),

                    ROUND(
                        (
                            SUM(
                                CASE
                                    WHEN doc_type IN (1,2) THEN quantity
                                    ELSE 0
                                END
                            ) / 90
                        ) * 90,
                        2
                    ),

                    NOW()

                FROM tblsaleslines

                WHERE
                    sale_date >= DATE_SUB(CURDATE(), INTERVAL 90 DAY)
                    AND doc_type IN (1,2,11)

                GROUP BY
                    item_code,
                    store;

                END;",
                @"ALTER TABLE `tblprocforecast` 
CHANGE COLUMN `store` `store_code` VARCHAR(10) NULL DEFAULT NULL ;",
            @"CREATE OR REPLACE VIEW vw_current_stock AS

            SELECT

            item_code,

            store_code,

            (
                opening_qty
                + qty_buy_last
                + qty_adjust_last
                + qty_buy_this_01
                + qty_buy_this_02
                + qty_buy_this_03
                + qty_buy_this_04
                + qty_buy_this_05
                + qty_buy_this_06
                + qty_buy_this_07
                + qty_buy_this_08
                + qty_buy_this_09
                + qty_buy_this_10
                + qty_buy_this_11
                + qty_buy_this_12
                + qty_buy_this_13

                + qty_adjust_this_01
                + qty_adjust_this_02
                + qty_adjust_this_03
                + qty_adjust_this_04
                + qty_adjust_this_05
                + qty_adjust_this_06
                + qty_adjust_this_07
                + qty_adjust_this_08
                + qty_adjust_this_09
                + qty_adjust_this_10
                + qty_adjust_this_11
                + qty_adjust_this_12
                + qty_adjust_this_13
            )

            -

            (
                qty_sell_last
                + qty_sell_this_01
                + qty_sell_this_02
                + qty_sell_this_03
                + qty_sell_this_04
                + qty_sell_this_05
                + qty_sell_this_06
                + qty_sell_this_07
                + qty_sell_this_08
                + qty_sell_this_09
                + qty_sell_this_10
                + qty_sell_this_11
                + qty_sell_this_12
                + qty_sell_this_13
            ) AS stock_on_hand

            FROM tblmultistoretrn;",
            @"CREATE OR REPLACE VIEW vw_proc_coverage AS

                SELECT

                    s.item_code,

                    s.store_code,

                    s.stock_on_hand,

                    IFNULL(f.avg_daily_demand,0) AS daily_demand,

                    CASE
                        WHEN IFNULL(f.avg_daily_demand,0) = 0
                            THEN 9999

                        ELSE
                            ROUND(
                                s.stock_on_hand /
                                f.avg_daily_demand,
                                2
                            )
                    END AS coverage_days

                FROM vw_current_stock s

                LEFT JOIN tblprocforecast f
                       ON s.item_code = f.item_code
                      AND s.store_code = f.store_code;",
            @"CREATE OR REPLACE VIEW vw_proc_coverage AS

                SELECT

                    s.item_code,

                    s.store_code,

                    s.stock_on_hand,

                    f.avg_daily_demand,

                    CASE
                        WHEN f.avg_daily_demand = 0
                        THEN 9999

                        ELSE
                            ROUND(
                                s.stock_on_hand /
                                f.avg_daily_demand,
                                2
                            )
                    END AS coverage_days

                FROM vw_current_stock s

                LEFT JOIN tblprocforecast f
                    ON s.item_code = f.item_code
                   AND s.store_code = f.store_code;",
            @"ALTER TABLE `tblzraimports` ADD COLUMN `itemSeq` INT NULL DEFAULT 0 AFTER `id`;",
            @"ALTER TABLE `tblzraimports` ADD COLUMN `declared_date` DATE NULL AFTER `approved`;",
            @"ALTER TABLE `tblzraimports` ADD COLUMN `supplier` VARCHAR(500) NULL AFTER `declared_date`;",
            @"ALTER TABLE `tblzraimports` ADD COLUMN `referenceNum` VARCHAR(200) NULL AFTER `supplier`;",
            @"ALTER TABLE `tblzraimports` ADD COLUMN `hs_code` VARCHAR(100) NULL;",
            @"CREATE TABLE tblzra_purchases (id INT AUTO_INCREMENT PRIMARY KEY, supplier_tpin VARCHAR(30), supplier_name VARCHAR(200), supplier_invoice VARCHAR(100), item_code VARCHAR(50), item_classification VARCHAR(50), item_name VARCHAR(255), qty DECIMAL(18,4), price DECIMAL(18,4), supply_amount DECIMAL(18,4), vat_amount DECIMAL(18,4), total_amount DECIMAL(18,4), processed TINYINT DEFAULT 0);",
            @"CREATE TABLE tblprocinventorypolicy
                (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    item_code VARCHAR(100),
                    store VARCHAR(10),
                    description VARCHAR(500),
                    supplier VARCHAR(100),
                    stock_on_hand DECIMAL(20,3),
                    daily_demand DECIMAL(20,4),
                    forecast_30 DECIMAL(20,2),
                    forecast_60 DECIMAL(20,2),
                    forecast_90 DECIMAL(20,2),
                    customer_count INT,
                    trend VARCHAR(20),
                    lead_time_days INT,
                    supplier_reliability DECIMAL(10,2),
                    safety_stock DECIMAL(20,3),
                    reorder_point DECIMAL(20,3),
                    economic_order_qty DECIMAL(20,3),
                    coverage_days DECIMAL(20,2),
                    abc_class VARCHAR(5),
                    procurement_score DECIMAL(20,2),
                    calculated_date DATETIME,
                    INDEX idx_item_store(item_code, store)
                );",
            @"ALTER TABLE tblsuppliers
                ADD reliability_percent DECIMAL(10,2) DEFAULT 95;

                ALTER TABLE tblsuppliers
                ADD order_cost DECIMAL(20,2) DEFAULT 500;",
            @"ALTER TABLE `tbltwilioparameters` CHANGE COLUMN `authToken` `authToken` VARCHAR(1000) NULL DEFAULT '' ;",
            @"CREATE TABLE tblaireportfavorites
                (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    report_name LONGTEXT,
                    question LONGTEXT,
                    generated_sql LONGTEXT,
                    created_by VARCHAR(100),
                    created_date DATETIME,
                    is_public INT DEFAULT 0,
                    INDEX idx_user(created_by)
                );",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `latitude` DECIMAL(60,10) NULL DEFAULT 0.000 AFTER `WhatsAppNumber`, ADD COLUMN `longitude` DECIMAL(60,10) NULL DEFAULT 0.000 AFTER `latitude`;",
            @"DROP VIEW IF EXISTS vw_proc_inventory_totals;

            CREATE VIEW vw_proc_inventory_totals AS

            SELECT

                /*==========================================================
                  STORE
                ==========================================================*/

                mst.store_code,

                COALESCE(ms.alias, ms.description) AS store_name,
                ms.disabled As StoreDisabled,


                /*==========================================================
                  ITEM
                ==========================================================*/

                mst.item_code,

                i.description_1,

                i.category_main,

                i.supplier,

                i.abc_class,

                /*==========================================================
                  REORDER SETTINGS
                ==========================================================*/

                mst.reorder_min,

                mst.reorder_max,

                /*==========================================================
                  DATES
                ==========================================================*/

                mst.last_sale_date,

                mst.last_purchase_date,

                DATEDIFF(CURDATE(), mst.last_sale_date)
                    AS days_since_last_sale,

                DATEDIFF(CURDATE(), mst.last_purchase_date)
                    AS days_since_last_purchase,

                /*==========================================================
                  OPENING STOCK
                ==========================================================*/

                mst.opening_qty,

                /*==========================================================
                  LAST YEAR MOVEMENTS
                ==========================================================*/

                mst.qty_buy_last,

                mst.qty_sell_last,

                mst.qty_adjust_last,

                /*==========================================================
                  TOTAL PURCHASES THIS YEAR
                ==========================================================*/

                (

                    mst.qty_buy_this_01 +
                    mst.qty_buy_this_02 +
                    mst.qty_buy_this_03 +
                    mst.qty_buy_this_04 +
                    mst.qty_buy_this_05 +
                    mst.qty_buy_this_06 +
                    mst.qty_buy_this_07 +
                    mst.qty_buy_this_08 +
                    mst.qty_buy_this_09 +
                    mst.qty_buy_this_10 +
                    mst.qty_buy_this_11 +
                    mst.qty_buy_this_12 +
                    mst.qty_buy_this_13

                ) AS total_purchases,



                /*==========================================================
                  TOTAL SALES THIS YEAR
                ==========================================================*/

                (

                    mst.qty_sell_this_01 +
                    mst.qty_sell_this_02 +
                    mst.qty_sell_this_03 +
                    mst.qty_sell_this_04 +
                    mst.qty_sell_this_05 +
                    mst.qty_sell_this_06 +
                    mst.qty_sell_this_07 +
                    mst.qty_sell_this_08 +
                    mst.qty_sell_this_09 +
                    mst.qty_sell_this_10 +
                    mst.qty_sell_this_11 +
                    mst.qty_sell_this_12 +
                    mst.qty_sell_this_13

                ) AS total_sales,



                /*==========================================================
                  TOTAL ADJUSTMENTS THIS YEAR
                ==========================================================*/

                (

                    mst.qty_adjust_this_01 +
                    mst.qty_adjust_this_02 +
                    mst.qty_adjust_this_03 +
                    mst.qty_adjust_this_04 +
                    mst.qty_adjust_this_05 +
                    mst.qty_adjust_this_06 +
                    mst.qty_adjust_this_07 +
                    mst.qty_adjust_this_08 +
                    mst.qty_adjust_this_09 +
                    mst.qty_adjust_this_10 +
                    mst.qty_adjust_this_11 +
                    mst.qty_adjust_this_12 +
                    mst.qty_adjust_this_13

                ) AS total_adjustments,



                /*==========================================================
                  CURRENT STOCK ON HAND
                ==========================================================*/

                (

                    mst.opening_qty

                    + mst.qty_buy_last

                    + (

                        mst.qty_buy_this_01 +
                        mst.qty_buy_this_02 +
                        mst.qty_buy_this_03 +
                        mst.qty_buy_this_04 +
                        mst.qty_buy_this_05 +
                        mst.qty_buy_this_06 +
                        mst.qty_buy_this_07 +
                        mst.qty_buy_this_08 +
                        mst.qty_buy_this_09 +
                        mst.qty_buy_this_10 +
                        mst.qty_buy_this_11 +
                        mst.qty_buy_this_12 +
                        mst.qty_buy_this_13

                    )

                    + mst.qty_adjust_last

                    + (

                        mst.qty_adjust_this_01 +
                        mst.qty_adjust_this_02 +
                        mst.qty_adjust_this_03 +
                        mst.qty_adjust_this_04 +
                        mst.qty_adjust_this_05 +
                        mst.qty_adjust_this_06 +
                        mst.qty_adjust_this_07 +
                        mst.qty_adjust_this_08 +
                        mst.qty_adjust_this_09 +
                        mst.qty_adjust_this_10 +
                        mst.qty_adjust_this_11 +
                        mst.qty_adjust_this_12 +
                        mst.qty_adjust_this_13

                    )

                    - mst.qty_sell_last

                    - (

                        mst.qty_sell_this_01 +
                        mst.qty_sell_this_02 +
                        mst.qty_sell_this_03 +
                        mst.qty_sell_this_04 +
                        mst.qty_sell_this_05 +
                        mst.qty_sell_this_06 +
                        mst.qty_sell_this_07 +
                        mst.qty_sell_this_08 +
                        mst.qty_sell_this_09 +
                        mst.qty_sell_this_10 +
                        mst.qty_sell_this_11 +
                        mst.qty_sell_this_12 +
                        mst.qty_sell_this_13

                    )

                ) AS stock_on_hand,



                /*==========================================================
                  MONTHS WITH SALES
                ==========================================================*/

                (

                    (mst.qty_sell_this_01 > 0) +
                    (mst.qty_sell_this_02 > 0) +
                    (mst.qty_sell_this_03 > 0) +
                    (mst.qty_sell_this_04 > 0) +
                    (mst.qty_sell_this_05 > 0) +
                    (mst.qty_sell_this_06 > 0) +
                    (mst.qty_sell_this_07 > 0) +
                    (mst.qty_sell_this_08 > 0) +
                    (mst.qty_sell_this_09 > 0) +
                    (mst.qty_sell_this_10 > 0) +
                    (mst.qty_sell_this_11 > 0) +
                    (mst.qty_sell_this_12 > 0) +
                    (mst.qty_sell_this_13 > 0)

                ) AS months_with_sales,



                /*==========================================================
                  MONTHS PURCHASED
                ==========================================================*/

                (

                    (mst.qty_buy_this_01 > 0) +
                    (mst.qty_buy_this_02 > 0) +
                    (mst.qty_buy_this_03 > 0) +
                    (mst.qty_buy_this_04 > 0) +
                    (mst.qty_buy_this_05 > 0) +
                    (mst.qty_buy_this_06 > 0) +
                    (mst.qty_buy_this_07 > 0) +
                    (mst.qty_buy_this_08 > 0) +
                    (mst.qty_buy_this_09 > 0) +
                    (mst.qty_buy_this_10 > 0) +
                    (mst.qty_buy_this_11 > 0) +
                    (mst.qty_buy_this_12 > 0) +
                    (mst.qty_buy_this_13 > 0)

                ) AS months_purchased,

                    mst.qty_sell_this_01, 
                    mst.qty_sell_this_02, 
                    mst.qty_sell_this_03, 
                    mst.qty_sell_this_04, 
                    mst.qty_sell_this_05, 
                    mst.qty_sell_this_06, 
                    mst.qty_sell_this_07, 
                    mst.qty_sell_this_08, 
                    mst.qty_sell_this_09, 
                    mst.qty_sell_this_10, 
                    mst.qty_sell_this_11, 
                    mst.qty_sell_this_12, 
                    mst.qty_adjust_this_01, 
                    mst.qty_adjust_this_02, 
                    mst.qty_adjust_this_03, 
                    mst.qty_adjust_this_04, 
                    mst.qty_adjust_this_05, 
                    mst.qty_adjust_this_06, 
                    mst.qty_adjust_this_07, 
                    mst.qty_adjust_this_08, 
                    mst.qty_adjust_this_09, 
                    mst.qty_adjust_this_10, 
                    mst.qty_adjust_this_11, 
                    mst.qty_adjust_this_12, 
                    mst.qty_buy_this_01, 
                    mst.qty_buy_this_02, 
                    mst.qty_buy_this_03, 
                    mst.qty_buy_this_04, 
                    mst.qty_buy_this_05, 
                    mst.qty_buy_this_06, 
                    mst.qty_buy_this_07, 
                    mst.qty_buy_this_08, 
                    mst.qty_buy_this_09, 
                    mst.qty_buy_this_10, 
                    mst.qty_buy_this_11, 
                    mst.qty_buy_this_12

            FROM tblmultistoretrn mst

            INNER JOIN tblinventory i
                ON mst.item_code = i.item_code

            INNER JOIN tblmultistore ms
                ON mst.store_code = ms.code;",
            @"DROP VIEW IF EXISTS vw_proc_inventory_metrics;

                CREATE VIEW vw_proc_inventory_metrics AS

                SELECT

                    t.*,

                    /*==========================================================
                      AVERAGE MONTHLY SALES
                    ==========================================================*/

                    ROUND(

                        total_sales / 12

                    ,2)

                    AS avg_monthly_sales,



                    /*==========================================================
                      AVERAGE WEEKLY SALES
                    ==========================================================*/

                    ROUND(

                        total_sales / 52

                    ,2)

                    AS avg_weekly_sales,



                    /*==========================================================
                      AVERAGE DAILY SALES
                    ==========================================================*/

                    ROUND(

                        total_sales / 365

                    ,4)

                    AS avg_daily_sales,



                    /*==========================================================
                      AVERAGE SALES PER ACTIVE MONTH
                    ==========================================================*/

                    ROUND(

                        total_sales /

                        GREATEST(months_with_sales,1)

                    ,2)

                    AS avg_sale_per_active_month,



                    /*==========================================================
                      PURCHASE FREQUENCY %
                    ==========================================================*/

                    ROUND(

                        months_purchased / 12 * 100

                    ,2)

                    AS purchase_frequency,



                    /*==========================================================
                      SALES FREQUENCY %
                    ==========================================================*/

                    ROUND(

                        months_with_sales / 12 * 100

                    ,2)

                    AS sales_frequency,



                    /*==========================================================
                      COVERAGE DAYS
                    ==========================================================*/

                    CASE

                        WHEN total_sales <= 0

                        THEN 999999

                        ELSE

                        ROUND(

                            stock_on_hand /

                            (total_sales / 365)

                        ,2)

                    END

                    AS coverage_days,



                    /*==========================================================
                      COVERAGE MONTHS
                    ==========================================================*/

                    CASE

                        WHEN total_sales <= 0

                        THEN 999999

                        ELSE

                        ROUND(

                            stock_on_hand /

                            (total_sales / 12)

                        ,2)

                    END

                    AS coverage_months,



                    /*==========================================================
                      STOCK TURNOVER
                    ==========================================================*/

                    ROUND(

                        CASE

                            WHEN stock_on_hand <= 0

                            THEN 0

                            ELSE

                                total_sales /

                                stock_on_hand

                        END

                    ,2)

                    AS stock_turnover_ratio,



                    /*==========================================================
                      REORDER GAP
                    ==========================================================*/

                    ROUND(

                        reorder_min -

                        stock_on_hand

                    ,2)

                    AS reorder_gap,



                    /*==========================================================
                      EXCESS STOCK
                    ==========================================================*/

                    ROUND(

                        stock_on_hand -

                        reorder_max

                    ,2)

                    AS excess_stock,



                    /*==========================================================
                      DAYS OF INVENTORY
                    ==========================================================*/

                    CASE

                        WHEN total_sales <= 0

                        THEN 999999

                        ELSE

                        ROUND(

                            stock_on_hand /

                            (total_sales / 365)

                        ,0)

                    END

                    AS days_of_inventory,



                    /*==========================================================
                      MONTHLY DEMAND
                    ==========================================================*/

                    ROUND(

                        total_sales / 12

                    ,2)

                    AS monthly_demand,



                    /*==========================================================
                      SALES RECENCY SCORE
                      100 = sold today
                      0 = over 1 year
                    ==========================================================*/

                    CASE

                        WHEN days_since_last_sale <=30

                        THEN 100

                        WHEN days_since_last_sale<=60

                        THEN 90

                        WHEN days_since_last_sale<=90

                        THEN 80

                        WHEN days_since_last_sale<=180

                        THEN 60

                        WHEN days_since_last_sale<=365

                        THEN 30

                        ELSE

                        0

                    END

                    AS sales_recency_score,



                    /*==========================================================
                      PURCHASE RECENCY SCORE
                    ==========================================================*/

                    CASE

                        WHEN days_since_last_purchase<=30

                        THEN 100

                        WHEN days_since_last_purchase<=60

                        THEN 90

                        WHEN days_since_last_purchase<=90

                        THEN 80

                        WHEN days_since_last_purchase<=180

                        THEN 60

                        WHEN days_since_last_purchase<=365

                        THEN 30

                        ELSE

                        0

                    END

                    AS purchase_recency_score,



                    /*==========================================================
                      SALES ACTIVITY SCORE
                    ==========================================================*/

                    ROUND(

                        months_with_sales /

                        12

                        *100

                    ,2)

                    AS sales_activity_score,



                    /*==========================================================
                      PURCHASING ACTIVITY SCORE
                    ==========================================================*/

                    ROUND(

                        months_purchased /

                        12

                        *100

                    ,2)

                    AS purchasing_activity_score

                FROM

                vw_proc_inventory_totals t;",
            @"DROP TABLE IF EXISTS tblprocplanningpolicy;

                CREATE TABLE tblprocplanningpolicy
                (
                    id INT NOT NULL AUTO_INCREMENT,

                    policy_code VARCHAR(100) NOT NULL,

                    description VARCHAR(255) NOT NULL,

                    category VARCHAR(100) NOT NULL,

                    policy_value DECIMAL(18,4) NOT NULL,

                    default_value DECIMAL(18,4) NOT NULL,

                    unit VARCHAR(30) DEFAULT '',

                    notes VARCHAR(1000) DEFAULT '',

                    editable TINYINT DEFAULT 1,

                    active TINYINT DEFAULT 1,

                    display_order INT DEFAULT 0,

                    created_date DATETIME DEFAULT CURRENT_TIMESTAMP,

                    modified_date DATETIME DEFAULT CURRENT_TIMESTAMP
                        ON UPDATE CURRENT_TIMESTAMP,

                    PRIMARY KEY(id),

                    UNIQUE KEY uk_policy(policy_code),

                    INDEX idx_category(category),

                    INDEX idx_display(display_order),

                    INDEX idx_active(active)
                );",
            @"/*==========================================================
                  DEFAULT PLANNING POLICIES
                ==========================================================*/

                INSERT INTO tblprocplanningpolicy
                (
                    policy_code,
                    description,
                    category,
                    policy_value,
                    unit,
                    editable,
                    active,
                    display_order
                )

                SELECT *

                FROM
                (

                /*==========================================================
                  COVERAGE
                ==========================================================*/

                SELECT
                'A_BASE_COVERAGE',
                'Base Coverage Days for A Items',
                'Coverage',
                21,
                'Days',
                1,
                1,
                10

                UNION ALL

                SELECT
                'B_BASE_COVERAGE',
                'Base Coverage Days for B Items',
                'Coverage',
                30,
                'Days',
                1,
                1,
                20

                UNION ALL

                SELECT
                'C_BASE_COVERAGE',
                'Base Coverage Days for C Items',
                'Coverage',
                45,
                'Days',
                1,
                1,
                30

                UNION ALL

                SELECT
                'MIN_TARGET_COVERAGE',
                'Minimum Target Coverage',
                'Coverage',
                14,
                'Days',
                1,
                1,
                40

                UNION ALL

                SELECT
                'MAX_TARGET_COVERAGE',
                'Maximum Target Coverage',
                'Coverage',
                90,
                'Days',
                1,
                1,
                50

                UNION ALL

                SELECT
                'EMERGENCY_COVERAGE',
                'Emergency Coverage',
                'Coverage',
                7,
                'Days',
                1,
                1,
                60

                /*==========================================================
                  DEMAND
                ==========================================================*/

                UNION ALL

                SELECT
                'HIGH_DEMAND_THRESHOLD',
                'High Demand Threshold',
                'Demand',
                90,
                'Score',
                1,
                1,
                100

                UNION ALL

                SELECT
                'MEDIUM_DEMAND_THRESHOLD',
                'Medium Demand Threshold',
                'Demand',
                80,
                'Score',
                1,
                1,
                110

                UNION ALL

                SELECT
                'LOW_DEMAND_THRESHOLD',
                'Low Demand Threshold',
                'Demand',
                70,
                'Score',
                1,
                1,
                120

                UNION ALL

                SELECT
                'HIGH_DEMAND_BONUS',
                'High Demand Bonus',
                'Demand',
                15,
                'Days',
                1,
                1,
                130

                UNION ALL

                SELECT
                'MEDIUM_DEMAND_BONUS',
                'Medium Demand Bonus',
                'Demand',
                10,
                'Days',
                1,
                1,
                140

                UNION ALL

                SELECT
                'LOW_DEMAND_BONUS',
                'Low Demand Bonus',
                'Demand',
                5,
                'Days',
                1,
                1,
                150

                /*==========================================================
                  FORECAST
                ==========================================================*/

                UNION ALL

                SELECT
                'HIGH_FORECAST_THRESHOLD',
                'High Forecast Threshold',
                'Forecast',
                90,
                'Score',
                1,
                1,
                200

                UNION ALL

                SELECT
                'MEDIUM_FORECAST_THRESHOLD',
                'Medium Forecast Threshold',
                'Forecast',
                80,
                'Score',
                1,
                1,
                210

                UNION ALL

                SELECT
                'HIGH_FORECAST_BONUS',
                'High Forecast Bonus',
                'Forecast',
                10,
                'Days',
                1,
                1,
                220

                UNION ALL

                SELECT
                'MEDIUM_FORECAST_BONUS',
                'Medium Forecast Bonus',
                'Forecast',
                5,
                'Days',
                1,
                1,
                230

                /*==========================================================
                  SALES TREND
                ==========================================================*/

                UNION ALL

                SELECT
                'INCREASING_TREND_BONUS',
                'Increasing Sales Trend Bonus',
                'Sales',
                10,
                'Days',
                1,
                1,
                300

                UNION ALL

                SELECT
                'DECLINING_TREND_PENALTY',
                'Declining Sales Trend Penalty',
                'Sales',
                -10,
                'Days',
                1,
                1,
                310

                UNION ALL

                SELECT
                'NO_SALE_DAYS',
                'No Sale Threshold',
                'Sales',
                180,
                'Days',
                1,
                1,
                320

                /*==========================================================
                  MOVEMENT
                ==========================================================*/

                UNION ALL

                SELECT
                'FAST_MOVING_BONUS',
                'Fast Moving Bonus',
                'Movement',
                10,
                'Days',
                1,
                1,
                400

                UNION ALL

                SELECT
                'ACTIVE_MOVING_BONUS',
                'Active Moving Bonus',
                'Movement',
                5,
                'Days',
                1,
                1,
                410

                UNION ALL

                SELECT
                'SLOW_MOVING_PENALTY',
                'Slow Moving Penalty',
                'Movement',
                -5,
                'Days',
                1,
                1,
                420

                UNION ALL

                SELECT
                'DORMANT_PENALTY',
                'Dormant Penalty',
                'Movement',
                -15,
                'Days',
                1,
                1,
                430

                UNION ALL

                SELECT
                'DORMANT_DAYS',
                'Dormant Days',
                'Movement',
                365,
                'Days',
                1,
                1,
                440

                /*==========================================================
                  TRANSFER
                ==========================================================*/

                UNION ALL

                SELECT
                'TRANSPORT_COST_PER_KM',
                'Transport Cost Per KM',
                'Transfer',
                18,
                'Currency',
                1,
                1,
                500

                UNION ALL

                SELECT
                'MAX_TRANSFER_DISTANCE',
                'Maximum Transfer Distance',
                'Transfer',
                500,
                'KM',
                1,
                1,
                510

                UNION ALL

                SELECT
                'MAX_DRIVING_HOURS',
                'Maximum Driving Hours',
                'Transfer',
                8,
                'Hours',
                1,
                1,
                520

                UNION ALL

                SELECT
                'MIN_TRANSFER_SCORE',
                'Minimum Transfer Score',
                'Transfer',
                75,
                'Score',
                1,
                1,
                530

                UNION ALL

                SELECT
                'MIN_TRANSFER_QTY',
                'Minimum Transfer Quantity',
                'Transfer',
                10,
                'Qty',
                1,
                1,
                540

                /*==========================================================
                  INVENTORY
                ==========================================================*/

                UNION ALL

                SELECT
                'OVERSTOCK_THRESHOLD',
                'Overstock Threshold',
                'Inventory',
                180,
                'Days',
                1,
                1,
                600

                UNION ALL

                SELECT
                'UNDERSTOCK_THRESHOLD',
                'Understock Threshold',
                'Inventory',
                14,
                'Days',
                1,
                1,
                610

                UNION ALL

                SELECT
                'DEAD_STOCK_DAYS',
                'Dead Stock Days',
                'Inventory',
                365,
                'Days',
                1,
                1,
                620

                UNION ALL

                SELECT
                'PROMOTION_THRESHOLD',
                'Promotion Threshold',
                'Inventory',
                120,
                'Days',
                1,
                1,
                630

                UNION ALL

                SELECT
                'LIQUIDATION_THRESHOLD',
                'Liquidation Threshold',
                'Inventory',
                540,
                'Days',
                1,
                1,
                640

                /*==========================================================
                  AI
                ==========================================================*/

                UNION ALL

                SELECT
                'MIN_AI_CONFIDENCE',
                'Minimum AI Confidence',
                'AI',
                80,
                'Percent',
                1,
                1,
                700

                UNION ALL

                SELECT
                'AUTO_APPROVAL_SCORE',
                'Automatic Approval Score',
                'AI',
                95,
                'Score',
                1,
                1,
                710

                UNION ALL

                SELECT
                'AI_RECOMMENDATION_WEIGHT',
                'AI Recommendation Weight',
                'AI',
                30,
                'Percent',
                1,
                1,
                720

                /*==========================================================
                  SCORING WEIGHTS
                ==========================================================*/

                UNION ALL

                SELECT
                'COVERAGE_WEIGHT',
                'Coverage Weight',
                'Scoring',
                25,
                'Percent',
                1,
                1,
                800

                UNION ALL

                SELECT
                'DEMAND_WEIGHT',
                'Demand Weight',
                'Scoring',
                20,
                'Percent',
                1,
                1,
                810

                UNION ALL

                SELECT
                'FORECAST_WEIGHT',
                'Forecast Weight',
                'Scoring',
                15,
                'Percent',
                1,
                1,
                820

                UNION ALL

                SELECT
                'DISTANCE_WEIGHT',
                'Distance Weight',
                'Scoring',
                15,
                'Percent',
                1,
                1,
                830

                UNION ALL

                SELECT
                'HEALTH_WEIGHT',
                'Inventory Health Weight',
                'Scoring',
                10,
                'Percent',
                1,
                1,
                840

                UNION ALL

                SELECT
                'ABC_WEIGHT',
                'ABC Classification Weight',
                'Scoring',
                5,
                'Percent',
                1,
                1,
                850

                UNION ALL

                SELECT
                'TREND_WEIGHT',
                'Sales Trend Weight',
                'Scoring',
                10,
                'Percent',
                1,
                1,
                860

                ) AS Defaults

                WHERE NOT EXISTS
                (
                    SELECT 1
                    FROM tblprocplanningpolicy p
                    WHERE p.policy_code = Defaults.column1
                );",
            @"DROP VIEW IF EXISTS vw_proc_planning_policy;

CREATE VIEW vw_proc_planning_policy AS

SELECT

/*==========================================================
TARGET COVERAGE (Days)
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='A_BASE_COVERAGE'
THEN policy_value END),60) AS a_base_coverage,

COALESCE(MAX(CASE WHEN policy_code='B_BASE_COVERAGE'
THEN policy_value END),45) AS b_base_coverage,

COALESCE(MAX(CASE WHEN policy_code='C_BASE_COVERAGE'
THEN policy_value END),30) AS c_base_coverage,

COALESCE(MAX(CASE WHEN policy_code='MIN_TARGET_COVERAGE'
THEN policy_value END),14) AS min_target_coverage,

COALESCE(MAX(CASE WHEN policy_code='MAX_TARGET_COVERAGE'
THEN policy_value END),365) AS max_target_coverage,

COALESCE(MAX(CASE WHEN policy_code='EMERGENCY_COVERAGE'
THEN policy_value END),7) AS emergency_coverage,

COALESCE(MAX(CASE WHEN policy_code='SAFETY_STOCK_DAYS'
THEN policy_value END),7) AS safety_stock_days,

COALESCE(MAX(CASE WHEN policy_code='EMERGENCY_BUFFER_DAYS'
THEN policy_value END),14) AS emergency_buffer_days,

COALESCE(MAX(CASE WHEN policy_code='LEAD_TIME_BUFFER_DAYS'
THEN policy_value END),5) AS lead_time_buffer_days,

/*==========================================================
DEMAND
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='HIGH_DEMAND_THRESHOLD'
THEN policy_value END),90) AS high_demand_threshold,

COALESCE(MAX(CASE WHEN policy_code='MEDIUM_DEMAND_THRESHOLD'
THEN policy_value END),80) AS medium_demand_threshold,

COALESCE(MAX(CASE WHEN policy_code='LOW_DEMAND_THRESHOLD'
THEN policy_value END),70) AS low_demand_threshold,

COALESCE(MAX(CASE WHEN policy_code='HIGH_DEMAND_BONUS'
THEN policy_value END),15) AS high_demand_bonus,

COALESCE(MAX(CASE WHEN policy_code='MEDIUM_DEMAND_BONUS'
THEN policy_value END),10) AS medium_demand_bonus,

COALESCE(MAX(CASE WHEN policy_code='LOW_DEMAND_BONUS'
THEN policy_value END),5) AS low_demand_bonus,

/*==========================================================
FORECAST
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='FORECAST_HORIZON_DAYS'
THEN policy_value END),90) AS forecast_horizon_days,

COALESCE(MAX(CASE WHEN policy_code='HIGH_FORECAST_THRESHOLD'
THEN policy_value END),90) AS high_forecast_threshold,

COALESCE(MAX(CASE WHEN policy_code='MEDIUM_FORECAST_THRESHOLD'
THEN policy_value END),80) AS medium_forecast_threshold,

COALESCE(MAX(CASE WHEN policy_code='HIGH_FORECAST_BONUS'
THEN policy_value END),10) AS high_forecast_bonus,

COALESCE(MAX(CASE WHEN policy_code='MEDIUM_FORECAST_BONUS'
THEN policy_value END),5) AS medium_forecast_bonus,

COALESCE(MAX(CASE WHEN policy_code='SEASONALITY_WEIGHT'
THEN policy_value END),20) AS seasonality_weight,

/*==========================================================
SALES TREND
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='INCREASING_TREND_BONUS'
THEN policy_value END),10) AS increasing_trend_bonus,

COALESCE(MAX(CASE WHEN policy_code='DECLINING_TREND_PENALTY'
THEN policy_value END),-10) AS declining_trend_penalty,

COALESCE(MAX(CASE WHEN policy_code='NO_SALE_DAYS'
THEN policy_value END),180) AS no_sale_days,

/*==========================================================
MOVEMENT
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='FAST_MOVING_BONUS'
THEN policy_value END),10) AS fast_moving_bonus,

COALESCE(MAX(CASE WHEN policy_code='ACTIVE_MOVING_BONUS'
THEN policy_value END),5) AS active_moving_bonus,

COALESCE(MAX(CASE WHEN policy_code='SLOW_MOVING_PENALTY'
THEN policy_value END),-5) AS slow_moving_penalty,

COALESCE(MAX(CASE WHEN policy_code='DORMANT_PENALTY'
THEN policy_value END),-15) AS dormant_penalty,

COALESCE(MAX(CASE WHEN policy_code='DORMANT_DAYS'
THEN policy_value END),365) AS dormant_days,

/*==========================================================
TRANSFER
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='TRANSPORT_COST_PER_KM'
THEN policy_value END),18) AS transport_cost_per_km,

COALESCE(MAX(CASE WHEN policy_code='MAX_TRANSFER_DISTANCE'
THEN policy_value END),500) AS max_transfer_distance,

COALESCE(MAX(CASE WHEN policy_code='MAX_DRIVING_HOURS'
THEN policy_value END),8) AS max_driving_hours,

COALESCE(MAX(CASE WHEN policy_code='MIN_TRANSFER_SCORE'
THEN policy_value END),75) AS min_transfer_score,

COALESCE(MAX(CASE WHEN policy_code='MIN_TRANSFER_QTY'
THEN policy_value END),10) AS min_transfer_qty,

COALESCE(MAX(CASE WHEN policy_code='MIN_TRANSFER_COVERAGE'
THEN policy_value END),60) AS min_transfer_coverage,

COALESCE(MAX(CASE WHEN policy_code='PREFER_TRANSFER_OVER_PURCHASE'
THEN policy_value END),1) AS prefer_transfer,

/*==========================================================
INVENTORY
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='OVERSTOCK_THRESHOLD'
THEN policy_value END),180) AS overstock_threshold,

COALESCE(MAX(CASE WHEN policy_code='UNDERSTOCK_THRESHOLD'
THEN policy_value END),14) AS understock_threshold,

COALESCE(MAX(CASE WHEN policy_code='DEAD_STOCK_DAYS'
THEN policy_value END),365) AS dead_stock_days,

COALESCE(MAX(CASE WHEN policy_code='PROMOTION_THRESHOLD'
THEN policy_value END),120) AS promotion_threshold,

COALESCE(MAX(CASE WHEN policy_code='LIQUIDATION_THRESHOLD'
THEN policy_value END),540) AS liquidation_threshold,

COALESCE(MAX(CASE WHEN policy_code='TARGET_SERVICE_LEVEL'
THEN policy_value END),95) AS target_service_level,

/*==========================================================
PURCHASING
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='PURCHASE_ORDER_BUFFER_DAYS'
THEN policy_value END),10) AS purchase_order_buffer_days,

COALESCE(MAX(CASE WHEN policy_code='ALLOW_NEGATIVE_FORECAST'
THEN policy_value END),0) AS allow_negative_forecast,

/*==========================================================
AI
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='MIN_AI_CONFIDENCE'
THEN policy_value END),80) AS min_ai_confidence,

COALESCE(MAX(CASE WHEN policy_code='AUTO_APPROVAL_SCORE'
THEN policy_value END),95) AS auto_approval_score,

COALESCE(MAX(CASE WHEN policy_code='AI_RECOMMENDATION_WEIGHT'
THEN policy_value END),30) AS ai_recommendation_weight,

/*==========================================================
SCORING WEIGHTS
==========================================================*/

COALESCE(MAX(CASE WHEN policy_code='COVERAGE_WEIGHT'
THEN policy_value END),25) AS coverage_weight,

COALESCE(MAX(CASE WHEN policy_code='DEMAND_WEIGHT'
THEN policy_value END),20) AS demand_weight,

COALESCE(MAX(CASE WHEN policy_code='FORECAST_WEIGHT'
THEN policy_value END),15) AS forecast_weight,

COALESCE(MAX(CASE WHEN policy_code='DISTANCE_WEIGHT'
THEN policy_value END),15) AS distance_weight,

COALESCE(MAX(CASE WHEN policy_code='HEALTH_WEIGHT'
THEN policy_value END),10) AS health_weight,

COALESCE(MAX(CASE WHEN policy_code='ABC_WEIGHT'
THEN policy_value END),5) AS abc_weight,

COALESCE(MAX(CASE WHEN policy_code='TREND_WEIGHT'
THEN policy_value END),10) AS trend_weight

FROM tblprocplanningpolicy

WHERE active = 1;",
            @"DROP VIEW IF EXISTS vw_proc_inventory_analytics;

                CREATE VIEW vw_proc_inventory_analytics AS

                SELECT

                    m.*,

                    CASE
                        WHEN abc_class = 'A'
                            THEN p.a_base_coverage
                        WHEN abc_class = 'B'
                            THEN p.b_base_coverage
                        ELSE p.c_base_coverage
                    END AS target_coverage_days,

                    /*==========================================================
                      LAST 3 MONTH SALES
                    ==========================================================*/

                    (
                        m.qty_sell_this_10 +
                        m.qty_sell_this_11 +
                        m.qty_sell_this_12
                    ) AS last_3_month_sales,



                    /*==========================================================
                      PREVIOUS 3 MONTH SALES
                    ==========================================================*/

                    (
                        m.qty_sell_this_07 +
                        m.qty_sell_this_08 +
                        m.qty_sell_this_09
                    ) AS previous_3_month_sales,



                    /*==========================================================
                      SALES MOMENTUM %
                    ==========================================================*/

                    ROUND(

                        CASE

                            WHEN
                            (
                                m.qty_sell_this_07 +
                                m.qty_sell_this_08 +
                                m.qty_sell_this_09
                            ) = 0

                            THEN 100

                            ELSE

                            (

                                (

                                    (
                                        m.qty_sell_this_10 +
                                        m.qty_sell_this_11 +
                                        m.qty_sell_this_12

                                    )

                                    -

                                    (

                                        m.qty_sell_this_07 +
                                        m.qty_sell_this_08 +
                                        m.qty_sell_this_09

                                    )

                                )

                                /

                                (

                                    m.qty_sell_this_07 +
                                    m.qty_sell_this_08 +
                                    m.qty_sell_this_09

                                )

                            ) * 100

                        END

                    ,2)

                AS sales_momentum,



                /*==========================================================
                SALES TREND
                ==========================================================*/

                CASE

                WHEN

                (
                m.qty_sell_this_10+
                m.qty_sell_this_11+
                m.qty_sell_this_12
                )

                >

                (
                m.qty_sell_this_07+
                m.qty_sell_this_08+
                m.qty_sell_this_09
                )

                THEN 'INCREASING'

                WHEN

                (
                m.qty_sell_this_10+
                m.qty_sell_this_11+
                m.qty_sell_this_12
                )

                <

                (
                m.qty_sell_this_07+
                m.qty_sell_this_08+
                m.qty_sell_this_09
                )

                THEN 'DECLINING'

                ELSE 'STABLE'

                END

                AS sales_trend,



                /*==========================================================
                AVERAGE SALES PER SELLING MONTH
                ==========================================================*/

                ROUND(

                m.total_sales/

                GREATEST(
                m.months_with_sales,
                1
                )

                ,2)

                AS avg_sales_active_month,



                /*==========================================================
                DEMAND STABILITY
                ==========================================================*/

                ROUND(

                (

                m.months_with_sales

                /

                12

                )

                *100

                ,2)

                AS demand_stability_score,



                /*==========================================================
                SALES CONSISTENCY
                ==========================================================*/

                ROUND(

                (

                m.months_with_sales

                /

                12

                )

                *100

                ,2)

                AS sales_consistency_score,



                /*==========================================================
                PURCHASING CONSISTENCY
                ==========================================================*/

                ROUND(

                (

                m.months_purchased

                /

                12

                )

                *100

                ,2)

                AS purchasing_consistency_score,



                /*==========================================================
                STOCK TURNOVER SCORE
                ==========================================================*/

                ROUND(

                CASE

                WHEN m.stock_on_hand<=0

                THEN 0

                ELSE

                (

                m.total_sales

                /

                m.stock_on_hand

                )

                *100

                END

                ,2)

                AS stock_turnover_score,



                /*==========================================================
                FORECAST RELIABILITY
                ==========================================================*/

                ROUND(

                (

                m.sales_activity_score

                *0.30

                )

                +

                (

                m.sales_recency_score

                *0.30

                )

                +

                (

                m.purchase_recency_score

                *0.20

                )

                +

                (

                m.sales_frequency

                *0.20

                )

                ,2)

                AS forecast_reliability,



                /*==========================================================
                UNDERSTOCK PRESSURE
                ==========================================================*/

                ROUND(

                CASE

                WHEN m.stock_on_hand<=m.reorder_min

                THEN 100

                WHEN m.stock_on_hand<=m.reorder_max

                THEN 70

                ELSE 20

                END

                ,2)

                AS understock_pressure,



                /*==========================================================
                OVERSTOCK PRESSURE
                ==========================================================*/

                ROUND(

                CASE

                WHEN m.coverage_days>365

                THEN 100

                WHEN m.coverage_days>180

                THEN 70

                WHEN m.coverage_days>90

                THEN 40

                ELSE 10

                END

                ,2)

                AS overstock_pressure,



                /*==========================================================
                DORMANCY SCORE
                ==========================================================*/

                ROUND(

                CASE

                WHEN m.days_since_last_sale<=30

                THEN 0

                WHEN m.days_since_last_sale<=90

                THEN 25

                WHEN m.days_since_last_sale<=180

                THEN 50

                WHEN m.days_since_last_sale<=365

                THEN 75

                ELSE 100

                END

                ,2)

                AS dormancy_score,



                /*==========================================================
                PROCUREMENT URGENCY
                ==========================================================*/

                ROUND(

                (

                CASE

                WHEN m.stock_on_hand<=m.reorder_min

                THEN 100

                WHEN m.stock_on_hand<=m.reorder_max

                THEN 70

                ELSE 20

                END

                *0.40

                )

                +

                (

                m.sales_activity_score

                *0.30

                )

                +

                (

                m.sales_recency_score

                *0.30

                )

                ,2)

                AS procurement_urgency_score,



                /*==========================================================
                REBALANCING SCORE
                ==========================================================*/

                ROUND(

                (

                CASE

                WHEN m.coverage_days>180

                THEN 100

                WHEN m.coverage_days>120

                THEN 80

                WHEN m.coverage_days>90

                THEN 60

                ELSE 20

                END

                *0.50

                )

                +

                (

                100-m.sales_activity_score

                )

                *0.50

                ,2)

                AS rebalancing_score

                FROM

                vw_proc_inventory_metrics m

                CROSS JOIN vw_proc_planning_policy p;",
            @"DROP VIEW IF EXISTS vw_proc_inventory_scores;

                CREATE VIEW vw_proc_inventory_scores AS

                SELECT

                    a.*,

                    /*==========================================================
                      DEMAND CONFIDENCE SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.sales_consistency_score * 0.30

                        )

                        +

                        (

                            a.sales_recency_score * 0.20

                        )

                        +

                        (

                            a.forecast_reliability * 0.30

                        )

                        +

                        (

                            CASE

                                WHEN a.sales_trend='INCREASING'

                                THEN 100

                                WHEN a.sales_trend='STABLE'

                                THEN 70

                                ELSE 30

                            END

                            *0.20

                        )

                    ,2)

                    AS demand_confidence_score,



                    /*==========================================================
                      INVENTORY HEALTH SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            CASE

                                WHEN a.coverage_days BETWEEN 30 AND 120

                                THEN 100

                                WHEN a.coverage_days BETWEEN 15 AND 180

                                THEN 75

                                ELSE 40

                            END

                            *0.30

                        )

                        +

                        (

                            a.stock_turnover_score

                            *0.25

                        )

                        +

                        (

                            a.demand_stability_score

                            *0.20

                        )

                        +

                        (

                            100-a.dormancy_score

                        )

                        *0.25

                    ,2)

                    AS inventory_health_score,



                    /*==========================================================
                      INVENTORY RISK SCORE
                    ==========================================================*/

                    ROUND(

                        100 -

                        (

                            (

                                CASE

                                    WHEN a.coverage_days BETWEEN 30 AND 120

                                    THEN 100

                                    WHEN a.coverage_days BETWEEN 15 AND 180

                                    THEN 75

                                    ELSE 40

                                END

                                *0.30

                            )

                            +

                            (

                                a.stock_turnover_score

                                *0.25

                            )

                            +

                            (

                                a.demand_stability_score

                                *0.20

                            )

                            +

                            (

                                100-a.dormancy_score

                            )

                            *0.25

                        )

                    ,2)

                    AS inventory_risk_score,

                    /*==========================================================
                      REBALANCING PRIORITY SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.rebalancing_score

                            *0.50

                        )

                        +

                        (

                            a.overstock_pressure

                            *0.30

                        )

                        +

                        (

                            a.forecast_reliability

                            *0.20

                        )

                    ,2)

                    AS rebalancing_priority_score,



                    /*==========================================================
                      FORECAST CONFIDENCE SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.forecast_reliability

                            *0.60

                        )

                        +

                        (

                            a.demand_stability_score

                            *0.40

                        )

                    ,2)

                    AS forecast_confidence_score,



                    /*==========================================================
                      SALES PERFORMANCE SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.sales_activity_score

                            *0.35

                        )

                        +

                        (

                            a.sales_consistency_score

                            *0.35

                        )

                        +

                        (

                            CASE

                                WHEN a.sales_trend='INCREASING'

                                THEN 100

                                WHEN a.sales_trend='STABLE'

                                THEN 70

                                ELSE 30

                            END

                            *0.30

                        )

                    ,2)

                    AS sales_performance_score,



                    /*==========================================================
                      PURCHASING PERFORMANCE SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.purchase_recency_score

                            *0.50

                        )

                        +

                        (

                            a.purchasing_activity_score

                            *0.50

                        )

                    ,2)

                    AS purchasing_performance_score,

                    /*==========================================================
                      PROCUREMENT PRIORITY SCORE
                    ==========================================================*/

                    ROUND
                    (

                        (

                            CASE

                                WHEN a.coverage_days <= 7
                                    THEN 100

                                WHEN a.coverage_days <= 14
                                    THEN 90

                                WHEN a.coverage_days <= 30
                                    THEN 75

                                WHEN a.coverage_days <= 60
                                    THEN 50

                                WHEN a.coverage_days <= 120
                                    THEN 25

                                ELSE 5

                            END

                            * 0.35

                        )

                        +

                        (

                            (
                                (
                                    a.sales_consistency_score * 0.30
                                )
                                +
                                (
                                    a.sales_recency_score * 0.20
                                )
                                +
                                (
                                    a.forecast_reliability * 0.30
                                )
                                +
                                (
                                    CASE
                                        WHEN a.sales_trend='INCREASING' THEN 100
                                        WHEN a.sales_trend='STABLE' THEN 70
                                        ELSE 30
                                    END * 0.20
                                )
                            )

                            * 0.20

                        )

                        +

                        (

                            a.forecast_reliability

                            * 0.15

                        )

                        +

                        (

                            CASE

                                WHEN a.sales_trend = 'INCREASING'
                                    THEN 100

                                WHEN a.sales_trend = 'STABLE'
                                    THEN 70

                                ELSE 30

                            END

                            * 0.10

                        )

                        +

                        (

                            CASE

                                WHEN a.abc_class = 'A'
                                    THEN 100

                                WHEN a.abc_class = 'B'
                                    THEN 70

                                ELSE 40

                            END

                            * 0.10

                        )

                        +

                        (

                            CASE

                                WHEN a.days_since_last_sale <= 30
                                    THEN 100

                                WHEN a.days_since_last_sale <= 90
                                    THEN 70

                                WHEN a.days_since_last_sale <= 180
                                    THEN 40

                                ELSE 10

                            END

                            * 0.10

                        )

                    ,2)

                    AS procurement_priority_score,


                    /*==========================================================
                      AI CONFIDENCE SCORE
                    ==========================================================*/

                    ROUND(

                        (

                            a.forecast_reliability

                            *0.40

                        )

                        +

                        (

                            a.demand_stability_score

                            *0.30

                        )

                        +

                        (

                            a.sales_consistency_score

                            *0.30

                        )

                    ,2)

                    AS ai_confidence_score

                FROM

                vw_proc_inventory_analytics a;",
            @"DROP VIEW IF EXISTS vw_proc_supplier_intelligence;

                CREATE VIEW vw_proc_supplier_intelligence AS

                SELECT

                    Code AS supplier_code,

                    Description AS supplier_name,

                    Store,

                    currency_type,

                    itt,

                    prod_lead_time,

                    transit_time,

                    customs_clear_time,

                    expected_delays_buffer,

                    reliability_percent,

                    order_cost,

                    (
                        prod_lead_time
                        + transit_time
                        + customs_clear_time
                        + expected_delays_buffer
                    ) AS total_lead_time,

                    CASE

                        WHEN reliability_percent>=98 THEN 'EXCELLENT'

                        WHEN reliability_percent>=95 THEN 'GOOD'

                        WHEN reliability_percent>=90 THEN 'AVERAGE'

                        WHEN reliability_percent>=80 THEN 'POOR'

                        ELSE 'HIGH RISK'

                    END AS supplier_rating,

                    CASE

                        WHEN reliability_percent>=98 THEN 100

                        WHEN reliability_percent>=95 THEN 90

                        WHEN reliability_percent>=90 THEN 75

                        WHEN reliability_percent>=80 THEN 60

                        ELSE 40

                    END AS supplier_score,

                    ROUND(

                        reliability_percent

                        *

                        (
                            100-

                            LEAST
                            (
                                100,

                                (
                                    prod_lead_time
                                    + transit_time
                                    + customs_clear_time
                                    + expected_delays_buffer
                                )
                            )
                        )

                        /100

                    ,2)

                    AS procurement_confidence

                FROM tblsuppliers

                WHERE

                approved=1

                AND

                Blocked=0;",
            @"DROP VIEW IF EXISTS vw_proc_inventory_intelligence;

                CREATE VIEW vw_proc_inventory_intelligence AS

                SELECT

                    s.*,

                    /*==========================================================
                      COVERAGE STATUS
                    ==========================================================*/

                    CASE

                        WHEN s.coverage_days < 15
                            THEN 'CRITICAL'

                        WHEN s.coverage_days < 30
                            THEN 'LOW'

                        WHEN s.coverage_days <= 120
                            THEN 'HEALTHY'

                        WHEN s.coverage_days <= 365
                            THEN 'HIGH'

                        ELSE 'OVERSTOCK'

                    END AS coverage_status,


                    /*==========================================================
                      MOVEMENT CLASS
                    ==========================================================*/

                    CASE

                        WHEN s.days_since_last_sale <= 30
                            THEN 'FAST MOVING'

                        WHEN s.days_since_last_sale <= 90
                            THEN 'ACTIVE'

                        WHEN s.days_since_last_sale <= 180
                            THEN 'SLOW MOVING'

                        WHEN s.days_since_last_sale <= 365
                            THEN 'VERY SLOW'

                        ELSE 'DORMANT'

                    END AS movement_class,



                    /*==========================================================
                      INVENTORY STATUS
                    ==========================================================*/

                    CASE

                        WHEN s.inventory_health_score >=90
                            THEN 'EXCELLENT'

                        WHEN s.inventory_health_score>=75
                            THEN 'GOOD'

                        WHEN s.inventory_health_score>=60
                            THEN 'FAIR'

                        WHEN s.inventory_health_score>=40
                            THEN 'POOR'

                        ELSE 'CRITICAL'

                    END AS inventory_status,



                    /*==========================================================
                      PROCUREMENT PRIORITY
                    ==========================================================*/

                    CASE

                        WHEN s.procurement_priority_score>=85
                            THEN 'URGENT'

                        WHEN s.procurement_priority_score>=70
                            THEN 'HIGH'

                        WHEN s.procurement_priority_score>=50
                            THEN 'MEDIUM'

                        ELSE 'LOW'

                    END AS procurement_priority,



                    /*==========================================================
                      AI CONFIDENCE
                    ==========================================================*/

                    CASE

                        WHEN s.ai_confidence_score>=90
                            THEN 'VERY HIGH'

                        WHEN s.ai_confidence_score>=75
                            THEN 'HIGH'

                        WHEN s.ai_confidence_score>=50
                            THEN 'MEDIUM'

                        ELSE 'LOW'

                    END AS ai_confidence,



                    /*==========================================================
                      DEMAND LEVEL
                    ==========================================================*/

                    CASE

                        WHEN s.demand_confidence_score>=85
                            THEN 'HIGH'

                        WHEN s.demand_confidence_score>=60
                            THEN 'MEDIUM'

                        ELSE 'LOW'

                    END AS demand_level,



                    /*==========================================================
                      DEAD STOCK
                    ==========================================================*/

                    CASE

                        WHEN s.days_since_last_sale>365
                            THEN 1

                        ELSE 0

                    END AS is_dead_stock,



                    /*==========================================================
                      NEW ITEM
                    ==========================================================*/

                    CASE

                        WHEN s.days_since_last_purchase<=60
                            THEN 1

                        ELSE 0

                    END AS is_new_item,



                    /*==========================================================
                      REBALANCING CANDIDATE
                    ==========================================================*/

                    CASE

                        WHEN

                            s.coverage_days>180

                            AND

                            s.sales_activity_score<40

                        THEN 1

                        ELSE 0

                    END AS is_rebalancing_candidate,



                    /*==========================================================
                      PROMOTION CANDIDATE
                    ==========================================================*/

                    CASE

                        WHEN

                            s.coverage_days>240

                            AND

                            s.days_since_last_sale>120

                        THEN 1

                        ELSE 0

                    END AS promotion_candidate,



                    /*==========================================================
                      DISCONTINUE CANDIDATE
                    ==========================================================*/

                    CASE

                        WHEN

                            s.days_since_last_sale>365

                            AND

                            s.stock_on_hand>0

                        THEN 1

                        ELSE 0

                    END AS discontinue_candidate,



                    /*==========================================================
                      PROCUREMENT ACTION
                    ==========================================================*/

                    CASE

                        WHEN s.stock_on_hand<=0

                            THEN 'ORDER IMMEDIATELY'

                        WHEN s.stock_on_hand<s.reorder_min

                            THEN 'PLACE PURCHASE ORDER'

                        WHEN s.coverage_days<15

                            THEN 'URGENT REPLENISHMENT'

                        WHEN s.coverage_days<30

                            THEN 'REORDER SOON'

                        WHEN s.coverage_days>365

                            THEN 'STOP BUYING'

                        ELSE

                            'NO ACTION REQUIRED'

                    END AS procurement_action,



                    /*==========================================================
                      REBALANCING ACTION
                    ==========================================================*/

                    CASE

                        WHEN s.rebalancing_priority_score>=80

                            THEN 'TRANSFER TO OTHER STORE'

                        ELSE

                            'NO TRANSFER REQUIRED'

                    END AS rebalancing_action,



                    /*==========================================================
                      EXECUTIVE ALERT
                    ==========================================================*/

                    CASE

                        WHEN s.inventory_risk_score>=80

                            THEN 'IMMEDIATE MANAGEMENT ATTENTION'

                        WHEN s.inventory_risk_score>=60

                            THEN 'REVIEW THIS ITEM'

                        ELSE

                            'NORMAL'

                    END AS executive_alert,

                    /*==========================================================
                    PLANNING CONFIDENCE
                    ==========================================================*/

                    ROUND
                    (
                        (
                            s.demand_confidence_score * 0.30
                        )
                        +
                        (
                            s.forecast_confidence_score * 0.30
                        )
                        +
                        (
                            s.inventory_health_score * 0.20
                        )
                        +
                        (
                            s.ai_confidence_score * 0.20
                        )
                    ,2)

                    AS planning_confidence,

                    /*==========================================================
                      AI SUMMARY
                    ==========================================================*/

                    CONCAT(

                        'Item is ',

                        CASE

                            WHEN s.inventory_health_score>=80

                                THEN 'healthy'

                            WHEN s.inventory_health_score>=60

                                THEN 'stable'

                            ELSE

                                'at risk'

                        END,

                        '. Coverage is ',

                        ROUND(s.coverage_days,0),

                        ' days. Stock on hand is ',

                        ROUND(s.stock_on_hand,2),

                        '. Sales trend is ',

                        LOWER(s.sales_trend),

                        '. Procurement priority is ',

                        CASE

                            WHEN s.procurement_priority_score>=80

                                THEN 'high'

                            WHEN s.procurement_priority_score>=60

                                THEN 'medium'

                            ELSE

                                'low'

                        END,

                        '.'

                    ) AS ai_summary

                FROM

                vw_proc_inventory_scores s;",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `estimated_cost` DECIMAL(60,10) NULL DEFAULT 0.00 AFTER `longitude`;",
            @"DROP VIEW IF EXISTS vw_proc_store_distance_base;

                CREATE VIEW vw_proc_store_distance_base AS

                SELECT

                    /*==========================================================
                      SOURCE STORE
                    ==========================================================*/

                    s1.code AS source_store,

                    COALESCE(NULLIF(s1.alias,''),s1.description)
                        AS source_store_name,

                    s1.latitude AS source_latitude,

                    s1.longitude AS source_longitude,



                    /*==========================================================
                      DESTINATION STORE
                    ==========================================================*/

                    s2.code AS destination_store,

                    COALESCE(NULLIF(s2.alias,''),s2.description)
                        AS destination_store_name,

                    s2.latitude AS destination_latitude,

                    s2.longitude AS destination_longitude,



                    /*==========================================================
                      DISTANCE
                    ==========================================================*/

                    ROUND
                    (

                        6371 *

                        ACOS
                        (

                            LEAST
                            (
                                1,

                                COS(RADIANS(s1.latitude))

                                *

                                COS(RADIANS(s2.latitude))

                                *

                                COS
                                (

                                    RADIANS(s2.longitude)

                                    -

                                    RADIANS(s1.longitude)

                                )

                                +

                                SIN(RADIANS(s1.latitude))

                                *

                                SIN(RADIANS(s2.latitude))

                            )

                        )

                    ,2)

                    AS distance_km,
                    s1.estimated_cost

                FROM tblmultistore s1

                INNER JOIN tblmultistore s2

                ON

                s1.code<>s2.code

                WHERE

                s1.latitude<>0

                AND

                s1.longitude<>0

                AND

                s2.latitude<>0

                AND

                s2.longitude<>0;",
            @"DROP VIEW IF EXISTS vw_proc_store_distance;

                CREATE VIEW vw_proc_store_distance AS

                SELECT

                    d.*,



                    /*==========================================================
                      DISTANCE BAND
                    ==========================================================*/

                    CASE

                        WHEN d.distance_km <=25

                            THEN 'LOCAL'

                        WHEN d.distance_km<=75

                            THEN 'NEARBY'

                        WHEN d.distance_km<=150

                            THEN 'REGIONAL'

                        WHEN d.distance_km<=500

                            THEN 'LONG DISTANCE'

                        ELSE

                            'INTERCITY'

                    END

                    AS distance_band,



                    /*==========================================================
                      ESTIMATED DRIVE HOURS
                    ==========================================================*/

                    ROUND

                    (

                        d.distance_km

                        /

                        80

                    ,2)

                    AS estimated_drive_hours,



                    /*==========================================================
                      TRANSPORT COST
                    ==========================================================*/

                    ROUND

                    (

                        d.distance_km

                        *

                        18

                    ,2)

                    AS estimated_transport_cost,



                    /*==========================================================
                      DISTANCE SCORE
                    ==========================================================*/

                    CASE

                        WHEN d.distance_km<=25

                            THEN 100

                        WHEN d.distance_km<=50

                            THEN 95

                        WHEN d.distance_km<=75

                            THEN 90

                        WHEN d.distance_km<=100

                            THEN 85

                        WHEN d.distance_km<=150

                            THEN 75

                        WHEN d.distance_km<=250

                            THEN 60

                        WHEN d.distance_km<=500

                            THEN 40

                        ELSE

                            20

                    END

                    AS distance_score

                FROM

                vw_proc_store_distance_base d;",
            @"DROP VIEW IF EXISTS vw_proc_target_coverage_base;

CREATE VIEW vw_proc_target_coverage_base AS

SELECT

i.store_code,
i.store_name,

i.item_code,
i.description_1,
i.category_main,
i.supplier,
i.abc_class,

i.stock_on_hand,
i.coverage_days,
i.coverage_months,
i.avg_daily_sales,
i.avg_monthly_sales,

/*==========================================================
CURRENT INTELLIGENCE
==========================================================*/

i.sales_trend,
i.movement_class,

i.inventory_health_score,
i.inventory_risk_score,

i.demand_confidence_score,
i.forecast_confidence_score,
i.ai_confidence_score,

i.days_since_last_sale,
i.days_since_last_purchase,

/*==========================================================
SUPPLIER INTELLIGENCE
==========================================================*/

IFNULL(s.total_lead_time,0)              AS supplier_lead_time,
IFNULL(s.reliability_percent,100)        AS supplier_reliability,
IFNULL(s.procurement_confidence,100)     AS procurement_confidence,
IFNULL(s.order_cost,0)                   AS supplier_order_cost,
IFNULL(s.supplier_rating,'UNKNOWN')      AS supplier_rating,

/*==========================================================
PLANNING POLICY
==========================================================*/

p.min_target_coverage,
p.max_target_coverage,

p.dead_stock_days,
p.no_sale_days,

/*==========================================================
BASE TARGET COVERAGE
==========================================================*/

CASE

    WHEN i.abc_class = 'A'
        THEN p.a_base_coverage

    WHEN i.abc_class = 'B'
        THEN p.b_base_coverage

    ELSE p.c_base_coverage

END AS base_target_coverage,

/*==========================================================
BASE TARGET COVERAGE
==========================================================*/

CASE
    WHEN i.abc_class='A'
        THEN p.a_base_coverage
    WHEN i.abc_class='B'
        THEN p.b_base_coverage
    ELSE p.c_base_coverage
END AS target_coverage_days,

/*==========================================================
DEMAND ADJUSTMENT
==========================================================*/

ROUND(
(i.demand_confidence_score-50)/10
,2)
AS demand_adjustment,

/*==========================================================
FORECAST ADJUSTMENT
==========================================================*/

ROUND(
(i.forecast_confidence_score-50)/10
,2)
AS forecast_adjustment,

/*==========================================================
AI ADJUSTMENT
==========================================================*/

ROUND(
(i.ai_confidence_score-50)/10
,2)
AS ai_adjustment,

/*==========================================================
HEALTH ADJUSTMENT
==========================================================*/

ROUND(
(i.inventory_health_score-50)/10
,2)
AS health_adjustment,

/*==========================================================
TREND ADJUSTMENT
==========================================================*/

CASE

    WHEN i.sales_trend='INCREASING'
        THEN 5

    WHEN i.sales_trend='STABLE'
        THEN 2

    WHEN i.sales_trend='DECLINING'
        THEN -5

    ELSE 0

END AS trend_adjustment,

/*==========================================================
MOVEMENT ADJUSTMENT
==========================================================*/

CASE

    WHEN i.movement_class='FAST MOVING'
        THEN 5

    WHEN i.movement_class='ACTIVE'
        THEN 2

    WHEN i.movement_class='SLOW MOVING'
        THEN -2

    WHEN i.movement_class='DORMANT'
        THEN -5

    ELSE 0

END AS movement_adjustment,

/*==========================================================
LEAD TIME ADJUSTMENT

Long lead time suppliers require
more inventory.
==========================================================*/

CASE

    WHEN IFNULL(s.total_lead_time,0) >= 120
        THEN 20

    WHEN IFNULL(s.total_lead_time,0) >= 90
        THEN 15

    WHEN IFNULL(s.total_lead_time,0) >= 60
        THEN 10

    WHEN IFNULL(s.total_lead_time,0) >= 30
        THEN 5

    ELSE 0

END AS lead_time_adjustment,

/*==========================================================
SUPPLIER RELIABILITY ADJUSTMENT

Unreliable suppliers require
additional safety stock.
==========================================================*/

CASE

    WHEN IFNULL(s.reliability_percent,100) < 80
        THEN 10

    WHEN IFNULL(s.reliability_percent,100) < 90
        THEN 5

    ELSE 0

END AS supplier_adjustment,

/*==========================================================
DORMANCY ADJUSTMENT
==========================================================*/

CASE

    WHEN i.days_since_last_sale >= p.dead_stock_days
        THEN -10

    WHEN i.days_since_last_sale >= p.no_sale_days
        THEN -5

    ELSE 0

END AS dormancy_adjustment,
i.last_sale_date,
i.last_purchase_date,
i.StoreDisabled

FROM vw_proc_inventory_intelligence i

LEFT JOIN vw_proc_supplier_intelligence s
       ON i.supplier = s.supplier_code

CROSS JOIN vw_proc_planning_policy p;",
            @"DROP VIEW IF EXISTS vw_proc_target_coverage;

CREATE VIEW vw_proc_target_coverage AS

SELECT

    b.*,

/*==========================================================
PLANNING CONFIDENCE
==========================================================*/

ROUND
(
    (
        b.demand_confidence_score * 0.30
        +
        b.forecast_confidence_score * 0.25
        +
        b.inventory_health_score * 0.20
        +
        b.ai_confidence_score * 0.25
    )
,2)

AS planning_confidence,

/*==========================================================
TARGET COVERAGE DAYS
==========================================================*/

LEAST
(
    b.max_target_coverage,

    GREATEST
    (
        b.min_target_coverage,

        ROUND
        (
            b.base_target_coverage
            +
            b.demand_adjustment
            +
            b.forecast_adjustment
            +
            b.ai_adjustment
            +
            b.health_adjustment
            +
            b.trend_adjustment
            +
            b.movement_adjustment
            +
            b.lead_time_adjustment
            +
            b.supplier_adjustment
            +
            b.dormancy_adjustment
        ,2)
    )
)

AS target_coverage_day,

/*==========================================================
TARGET STOCK
==========================================================*/

ROUND
(
(
LEAST
(
    b.max_target_coverage,

    GREATEST
    (
        b.min_target_coverage,

        b.base_target_coverage
        +
        b.demand_adjustment
        +
        b.forecast_adjustment
        +
        b.ai_adjustment
        +
        b.health_adjustment
        +
        b.trend_adjustment
        +
        b.movement_adjustment
        +
        b.lead_time_adjustment
        +
        b.supplier_adjustment
        +
        b.dormancy_adjustment
    )
)

*
b.avg_daily_sales

)

,2)

AS target_stock_qty,

/*==========================================================
STOCK VARIANCE
==========================================================*/

ROUND
(
b.stock_on_hand
-

(
LEAST
(
    b.max_target_coverage,

    GREATEST
    (
        b.min_target_coverage,

        b.base_target_coverage
        +
        b.demand_adjustment
        +
        b.forecast_adjustment
        +
        b.ai_adjustment
        +
        b.health_adjustment
        +
        b.trend_adjustment
        +
        b.movement_adjustment
        +
        b.lead_time_adjustment
        +
        b.supplier_adjustment
        +
        b.dormancy_adjustment
    )
)

*
b.avg_daily_sales

)

,2)

AS stock_variance,

/*==========================================================
TRANSFERABLE
==========================================================*/

GREATEST
(
0,

ROUND
(
b.stock_on_hand
-

(
LEAST
(
    b.max_target_coverage,

    GREATEST
    (
        b.min_target_coverage,

        b.base_target_coverage
        +
        b.demand_adjustment
        +
        b.forecast_adjustment
        +
        b.ai_adjustment
        +
        b.health_adjustment
        +
        b.trend_adjustment
        +
        b.movement_adjustment
        +
        b.lead_time_adjustment
        +
        b.supplier_adjustment
        +
        b.dormancy_adjustment
    )
)

*
b.avg_daily_sales

)

,2)

)

AS transferable_qty,

/*==========================================================
REQUIRED
==========================================================*/

GREATEST
(
0,

ROUND
(

(
LEAST
(
    b.max_target_coverage,

    GREATEST
    (
        b.min_target_coverage,

        b.base_target_coverage
        +
        b.demand_adjustment
        +
        b.forecast_adjustment
        +
        b.ai_adjustment
        +
        b.health_adjustment
        +
        b.trend_adjustment
        +
        b.movement_adjustment
        +
        b.lead_time_adjustment
        +
        b.supplier_adjustment
        +
        b.dormancy_adjustment
    )
)

*
b.avg_daily_sales

)

-

b.stock_on_hand

,2)

)

AS required_qty,

/*==========================================================
PLANNING STATUS
==========================================================*/

CASE

WHEN b.coverage_days<7
THEN 'CRITICAL'

WHEN b.coverage_days<14
THEN 'LOW'

WHEN b.coverage_days>180
THEN 'EXCESS'

WHEN b.coverage_days>
(
LEAST
(
b.max_target_coverage,

GREATEST
(
b.min_target_coverage,

b.base_target_coverage
+
b.demand_adjustment
+
b.forecast_adjustment
+
b.ai_adjustment
+
b.health_adjustment
+
b.trend_adjustment
+
b.movement_adjustment
+
b.lead_time_adjustment
+
b.supplier_adjustment
+
b.dormancy_adjustment
)
)
)
THEN 'OVERSTOCK'

ELSE 'BALANCED'

END

AS planning_status,

/*==========================================================
SUGGESTED ACTION
==========================================================*/

CASE

WHEN b.coverage_days<7
THEN 'PURCHASE / TRANSFER'

WHEN b.coverage_days<14
THEN 'TRANSFER'

WHEN b.coverage_days>180
THEN 'PROMOTE / LIQUIDATE'

WHEN b.coverage_days>
(
LEAST
(
b.max_target_coverage,

GREATEST
(
b.min_target_coverage,

b.base_target_coverage
+
b.demand_adjustment
+
b.forecast_adjustment
+
b.ai_adjustment
+
b.health_adjustment
+
b.trend_adjustment
+
b.movement_adjustment
+
b.lead_time_adjustment
+
b.supplier_adjustment
+
b.dormancy_adjustment
)
)
)
THEN 'TRANSFER OUT'

ELSE 'NO ACTION'

END

AS suggested_action

FROM

vw_proc_target_coverage_base b;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_supply;

CREATE VIEW vw_proc_transfer_supply AS

SELECT

    t.store_code,

    t.store_name,

    t.item_code,

    t.description_1,

    t.category_main,

    t.supplier,

    t.abc_class,

    t.stock_on_hand,

    t.coverage_days,

    t.target_coverage_days,

    t.target_stock_qty,

    t.transferable_qty,

    t.planning_confidence,

    t.inventory_health_score,

    t.demand_confidence_score,

    t.forecast_confidence_score,

    t.ai_confidence_score,

    t.procurement_confidence,

    t.supplier_lead_time,

    t.supplier_reliability,

    t.planning_status,

    t.suggested_action

FROM vw_proc_target_coverage t

WHERE

t.transferable_qty > 0

AND

t.stock_on_hand > 0

ORDER BY

t.transferable_qty DESC,
t.planning_confidence DESC;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_demand;

CREATE VIEW vw_proc_transfer_demand AS

SELECT

    t.store_code,

    t.store_name,

    t.item_code,

    t.description_1,

    t.category_main,

    t.supplier,

    t.abc_class,

    t.stock_on_hand,

    t.coverage_days,

    t.target_coverage_days,

    t.target_stock_qty,

    t.required_qty,

    t.planning_confidence,

    t.inventory_health_score,

    t.demand_confidence_score,

    t.forecast_confidence_score,

    t.ai_confidence_score,

    t.procurement_confidence,

    t.supplier_lead_time,

    t.supplier_reliability,

    t.planning_status,

    t.suggested_action

FROM vw_proc_target_coverage t

WHERE

t.required_qty > 0

ORDER BY

t.required_qty DESC,
t.planning_confidence DESC;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_candidates;

CREATE VIEW vw_proc_transfer_candidates AS

SELECT

/*==========================================================
ITEM
==========================================================*/

s.item_code,

s.description_1,

s.category_main,

s.supplier,

s.abc_class,

/*==========================================================
SUPPLY STORE
==========================================================*/

s.store_code AS source_store,

s.store_name AS source_store_name,

s.stock_on_hand AS source_stock,

s.coverage_days AS source_coverage,

s.target_coverage_days AS source_target,

s.transferable_qty,

/*==========================================================
DEMAND STORE
==========================================================*/

d.store_code AS destination_store,

d.store_name AS destination_store_name,

d.stock_on_hand AS destination_stock,

d.coverage_days AS destination_coverage,

d.target_coverage_days AS destination_target,

d.required_qty,

/*==========================================================
TRANSFER
==========================================================*/

LEAST
(
    s.transferable_qty,
    d.required_qty
)

AS suggested_transfer_qty,

/*==========================================================
STORE DISTANCE
==========================================================*/

dist.distance_km,

dist.estimated_cost,

/*==========================================================
SUPPLIER
==========================================================*/

s.supplier_lead_time,

s.supplier_reliability,

s.procurement_confidence,

/*==========================================================
PLANNING
==========================================================*/

s.planning_confidence,

d.planning_confidence AS destination_planning_confidence,

s.inventory_health_score,

d.inventory_health_score AS destination_inventory_health,

/*==========================================================
CURRENT STATUS
==========================================================*/

s.planning_status
AS source_status,

d.planning_status
AS destination_status

FROM

vw_proc_transfer_supply s

INNER JOIN vw_proc_transfer_demand d

ON s.item_code=d.item_code

AND s.store_code<>d.store_code

INNER JOIN vw_proc_store_distance dist

ON dist.source_store=s.store_code

AND dist.destination_store=d.store_code

WHERE

LEAST
(
s.transferable_qty,
d.required_qty
)>0;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_candidates;

CREATE VIEW vw_proc_transfer_candidates AS

SELECT

/*==========================================================
ITEM
==========================================================*/

s.item_code,

s.description_1,

s.category_main,

s.supplier,

s.abc_class,

/*==========================================================
SUPPLY STORE
==========================================================*/

s.store_code AS source_store,

s.store_name AS source_store_name,

s.stock_on_hand AS source_stock,

s.coverage_days AS source_coverage,

s.target_coverage_days AS source_target,

s.transferable_qty,

/*==========================================================
DEMAND STORE
==========================================================*/

d.store_code AS destination_store,

d.store_name AS destination_store_name,

d.stock_on_hand AS destination_stock,

d.coverage_days AS destination_coverage,

d.target_coverage_days AS destination_target,

d.required_qty,

/*==========================================================
TRANSFER
==========================================================*/

LEAST
(
    s.transferable_qty,
    d.required_qty
)

AS suggested_transfer_qty,

/*==========================================================
STORE DISTANCE
==========================================================*/

dist.distance_km,

dist.estimated_cost,

/*==========================================================
SUPPLIER
==========================================================*/

s.supplier_lead_time,

s.supplier_reliability,

s.procurement_confidence,

/*==========================================================
PLANNING
==========================================================*/

s.planning_confidence,

d.planning_confidence AS destination_planning_confidence,

s.inventory_health_score,

d.inventory_health_score AS destination_inventory_health,

/*==========================================================
CURRENT STATUS
==========================================================*/

s.planning_status
AS source_status,

d.planning_status
AS destination_status

FROM

vw_proc_transfer_supply s

INNER JOIN vw_proc_transfer_demand d

ON s.item_code=d.item_code

AND s.store_code<>d.store_code

INNER JOIN vw_proc_store_distance dist

ON dist.source_store=s.store_code

AND dist.destination_store=d.store_code

WHERE

LEAST
(
s.transferable_qty,
d.required_qty
)>0;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_scores;

CREATE VIEW vw_proc_transfer_scores AS

SELECT

    c.*,

/*==========================================================
DISTANCE SCORE
==========================================================*/

CASE

    WHEN c.distance_km <= 10 THEN 100
    WHEN c.distance_km <= 25 THEN 90
    WHEN c.distance_km <= 50 THEN 80
    WHEN c.distance_km <= 100 THEN 70
    WHEN c.distance_km <= 200 THEN 60
    ELSE 40

END AS distance_score,

/*==========================================================
DESTINATION URGENCY
==========================================================*/

CASE

    WHEN c.destination_coverage <= 3 THEN 100
    WHEN c.destination_coverage <= 7 THEN 90
    WHEN c.destination_coverage <= 14 THEN 80
    WHEN c.destination_coverage <= 21 THEN 70
    ELSE 50

END AS urgency_score,

/*==========================================================
SOURCE HEALTH
==========================================================*/

CASE

    WHEN c.source_coverage >= 180 THEN 100
    WHEN c.source_coverage >= 120 THEN 90
    WHEN c.source_coverage >= 90 THEN 80
    WHEN c.source_coverage >= 60 THEN 70
    ELSE 50

END AS source_score,

/*==========================================================
QUANTITY SCORE
==========================================================*/

CASE

    WHEN c.suggested_transfer_qty >= 1000 THEN 100
    WHEN c.suggested_transfer_qty >= 500 THEN 90
    WHEN c.suggested_transfer_qty >= 250 THEN 80
    WHEN c.suggested_transfer_qty >= 100 THEN 70
    ELSE 60

END AS quantity_score,

/*==========================================================
SUPPLIER SCORE
==========================================================*/

c.supplier_reliability
AS supplier_score,

/*==========================================================
PLANNING SCORE
==========================================================*/

ROUND(

(

c.planning_confidence

+

c.destination_planning_confidence

)

/

2

,2)

AS planning_score,

/*==========================================================
OVERALL TRANSFER SCORE
==========================================================*/

ROUND(

(

CASE

    WHEN c.distance_km <= 10 THEN 100
    WHEN c.distance_km <= 25 THEN 90
    WHEN c.distance_km <= 50 THEN 80
    WHEN c.distance_km <= 100 THEN 70
    WHEN c.distance_km <= 200 THEN 60
    ELSE 40

END

*0.25

)

+

(

CASE

    WHEN c.destination_coverage <= 3 THEN 100
    WHEN c.destination_coverage <= 7 THEN 90
    WHEN c.destination_coverage <= 14 THEN 80
    WHEN c.destination_coverage <= 21 THEN 70
    ELSE 50

END

*0.30

)

+

(

CASE

    WHEN c.source_coverage >= 180 THEN 100
    WHEN c.source_coverage >= 120 THEN 90
    WHEN c.source_coverage >= 90 THEN 80
    WHEN c.source_coverage >= 60 THEN 70
    ELSE 50

END

*0.15

)

+

(

c.supplier_reliability

*0.10

)

+

(

(

c.planning_confidence
+
c.destination_planning_confidence

)/2

*0.20

)

,2)

AS transfer_score

FROM

vw_proc_transfer_candidates c;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_recommendations;

CREATE VIEW vw_proc_transfer_recommendations AS

SELECT *

FROM
(
    SELECT

        t.*,

        ROW_NUMBER() OVER
        (
            PARTITION BY

                t.item_code,
                t.destination_store

            ORDER BY

                t.transfer_score DESC,

                t.distance_km ASC,

                t.suggested_transfer_qty DESC,

                t.source_coverage DESC

        ) AS recommendation_rank,

        /*======================================================
        PRIORITY
        ======================================================*/

        CASE

            WHEN t.transfer_score>=95 THEN 1

            WHEN t.transfer_score>=90 THEN 2

            WHEN t.transfer_score>=85 THEN 3

            WHEN t.transfer_score>=80 THEN 4

            WHEN t.transfer_score>=70 THEN 5

            ELSE 6

        END

        AS priority,

        /*======================================================
        RECOMMENDATION LEVEL
        ======================================================*/

        CASE

            WHEN t.transfer_score>=95

                THEN 'EXECUTE IMMEDIATELY'

            WHEN t.transfer_score>=90

                THEN 'HIGH PRIORITY'

            WHEN t.transfer_score>=80

                THEN 'RECOMMENDED'

            WHEN t.transfer_score>=70

                THEN 'OPTIONAL'

            ELSE

                'NOT RECOMMENDED'

        END

        AS recommendation_level,

        /*======================================================
        BUSINESS REASON
        ======================================================*/

        CASE

            WHEN t.destination_coverage<=3

                THEN
                'Destination store is critically understocked.'

            WHEN t.distance_km<=10

                THEN
                'Nearest source with available inventory.'

            WHEN t.source_coverage>180

                THEN
                'Source store has excessive inventory.'

            WHEN t.supplier_reliability<90

                THEN
                'Supplier reliability is low. Internal transfer preferred.'

            ELSE

                'Best overall transfer candidate.'

        END

        AS recommendation_reason,

        /*======================================================
        ESTIMATED DAYS SAVED
        ======================================================*/

        ROUND
        (
            t.supplier_lead_time
            -
            (t.distance_km/70)

        ,2)

        AS estimated_days_saved,

        /*======================================================
        ESTIMATED SAVING SCORE
        ======================================================*/

        ROUND
        (
            t.transfer_score
            *
            t.suggested_transfer_qty

        /100

        ,2)

        AS recommendation_value

    FROM

    vw_proc_transfer_scores t

) x

WHERE

recommendation_rank=1;",
            @"ALTER TABLE `tblusergroups` ADD COLUMN `ERPAIChat` INT NULL DEFAULT 0, ADD COLUMN `ERPAIInsight` INT NULL DEFAULT 0;",
            @"DROP VIEW IF EXISTS vw_proc_forecast_base_01_sales;

CREATE VIEW vw_proc_forecast_base_01_sales AS

SELECT

    s.store                                              AS store_code,

    s.item_code,

    MAX(s.description)                                   AS description,

    MAX(s.category)                                      AS category_code,

    MAX(s.supplier)                                      AS supplier_code,

    /*==========================================================
      SALES QUANTITY
    ==========================================================*/

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 7 DAY)
            THEN s.quantity
            ELSE 0
        END
    ) AS sales_qty_7,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 30 DAY)
            THEN s.quantity
            ELSE 0
        END
    ) AS sales_qty_30,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 90 DAY)
            THEN s.quantity
            ELSE 0
        END
    ) AS sales_qty_90,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 365 DAY)
            THEN s.quantity
            ELSE 0
        END
    ) AS sales_qty_365,

    /*==========================================================
      SALES VALUE
    ==========================================================*/

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 7 DAY)
            THEN s.incl_line_total
            ELSE 0
        END
    ) AS sales_value_7,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 30 DAY)
            THEN s.incl_line_total
            ELSE 0
        END
    ) AS sales_value_30,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 90 DAY)
            THEN s.incl_line_total
            ELSE 0
        END
    ) AS sales_value_90,

    SUM(
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 365 DAY)
            THEN s.incl_line_total
            ELSE 0
        END
    ) AS sales_value_365,

    /*==========================================================
      SELLING DAYS
    ==========================================================*/

    COUNT(DISTINCT
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 7 DAY)
            THEN s.sale_date
        END
    ) AS selling_days_7,

    COUNT(DISTINCT
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 30 DAY)
            THEN s.sale_date
        END
    ) AS selling_days_30,

    COUNT(DISTINCT
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 90 DAY)
            THEN s.sale_date
        END
    ) AS selling_days_90,

    COUNT(DISTINCT
        CASE
            WHEN s.sale_date >= DATE_SUB(CURDATE(),INTERVAL 365 DAY)
            THEN s.sale_date
        END
    ) AS selling_days_365,

    /*==========================================================
      LAST SALE
    ==========================================================*/

    MAX(s.sale_date) AS last_sale_date

FROM tblsaleslines s

WHERE

    s.item_code <> ''

AND s.type = 'I'

AND s.doc_type IN (1, 2)

AND YEAR(s.sale_date) = YEAR(CURDATE())

GROUP BY

    s.store,
    s.item_code;",
            @"DROP VIEW IF EXISTS vw_proc_forecast_base_02_statistics;

CREATE VIEW vw_proc_forecast_base_02_statistics AS

SELECT

    s.*,

    /*==========================================================
      AVERAGE DAILY SALES
    ==========================================================*/

    ROUND(s.sales_qty_7 / 7,2) AS ads_7,

    ROUND(s.sales_qty_30 / 30,2) AS ads_30,

    ROUND(s.sales_qty_90 / 90,2) AS ads_90,

    ROUND(s.sales_qty_365 / 365,2) AS ads_365,

    /*==========================================================
      SALES FREQUENCY
    ==========================================================*/

    ROUND((s.selling_days_7 / 7) * 100,2) AS sales_frequency_7,

    ROUND((s.selling_days_30 / 30) * 100,2) AS sales_frequency_30,

    ROUND((s.selling_days_90 / 90) * 100,2) AS sales_frequency_90,

    ROUND((s.selling_days_365 / 365) * 100,2) AS sales_frequency_365,

    /*==========================================================
      DEMAND GROWTH %
    ==========================================================*/

    ROUND(

        CASE

            WHEN s.sales_qty_365 = 0 THEN 0

            ELSE

                (
                    ((s.sales_qty_30 / 30) - (s.sales_qty_365 / 365))
                    /
                    (s.sales_qty_365 / 365)
                ) * 100

        END

    ,2)

    AS demand_growth_percent,

    /*==========================================================
      DEMAND TREND
    ==========================================================*/

    CASE

        WHEN (s.sales_qty_30 / 30) >
             (s.sales_qty_90 / 90)

         AND (s.sales_qty_90 / 90) >
             (s.sales_qty_365 / 365)

        THEN 'INCREASING'

        WHEN (s.sales_qty_30 / 30) <
             (s.sales_qty_90 / 90)

         AND (s.sales_qty_90 / 90) <
             (s.sales_qty_365 / 365)

        THEN 'DECLINING'

        ELSE 'STABLE'

    END

    AS demand_trend,

    /*==========================================================
      SALES MOMENTUM
    ==========================================================*/

    ROUND(

        CASE

            WHEN (s.sales_qty_30 - s.sales_qty_7) <= 0
                THEN 0

            ELSE

                (

                    (
                        s.sales_qty_7

                        -

                        ((s.sales_qty_30 - s.sales_qty_7) / 3.0)

                    )

                    /

                    ((s.sales_qty_30 - s.sales_qty_7) / 3.0)

                ) * 100

        END

    ,2)

    AS sales_momentum,

    /*==========================================================
      DEMAND STABILITY
    ==========================================================*/

    CASE

        WHEN ABS(

            CASE

                WHEN s.sales_qty_365 = 0 THEN 0

                ELSE

                (
                    ((s.sales_qty_30 / 30) - (s.sales_qty_365 / 365))

                    /

                    (s.sales_qty_365 / 365)

                ) * 100

            END

        ) <= 10

        THEN 'VERY STABLE'

        WHEN ABS(

            CASE

                WHEN s.sales_qty_365 = 0 THEN 0

                ELSE

                (
                    ((s.sales_qty_30 / 30) - (s.sales_qty_365 / 365))

                    /

                    (s.sales_qty_365 / 365)

                ) * 100

            END

        ) <= 25

        THEN 'STABLE'

        WHEN ABS(

            CASE

                WHEN s.sales_qty_365 = 0 THEN 0

                ELSE

                (
                    ((s.sales_qty_30 / 30) - (s.sales_qty_365 / 365))

                    /

                    (s.sales_qty_365 / 365)

                ) * 100

            END

        ) <= 50

        THEN 'VOLATILE'

        ELSE

        'HIGHLY VOLATILE'

    END

    AS demand_stability,

    /*==========================================================
      DAYS SINCE LAST SALE
    ==========================================================*/

    DATEDIFF(CURDATE(),s.last_sale_date)

    AS days_since_last_sale

FROM

vw_proc_forecast_base_01_sales s;",
            @"DROP VIEW IF EXISTS vw_proc_forecast_base;

CREATE VIEW vw_proc_forecast_base AS

SELECT

/*==========================================================
STORE
==========================================================*/

f.store_code,

ms.alias AS store_name,

ms.disabled AS store_disabled,

/*==========================================================
PRODUCT
==========================================================*/

f.item_code,

COALESCE(i.description_1,f.description) AS description,

f.category_code,

COALESCE(c.description,f.category_code) AS category_description,

f.supplier_code,

COALESCE(sup.Description,f.supplier_code) AS supplier_name,

ii.abc_class,

/*==========================================================
CURRENT INVENTORY
==========================================================*/

COALESCE(((mt.qty_buy_this_01+mt.qty_buy_this_02+mt.qty_buy_this_03+mt.qty_buy_this_04+mt.qty_buy_this_05+mt.qty_buy_this_06+mt.qty_buy_this_07+mt.qty_buy_this_08+mt.qty_buy_this_09+mt.qty_buy_this_10+mt.qty_buy_this_11+mt.qty_buy_this_12+mt.qty_buy_this_13+mt.qty_adjust_this_01+mt.qty_adjust_this_02+mt.qty_adjust_this_03+mt.qty_adjust_this_04+mt.qty_adjust_this_05+mt.qty_adjust_this_06+mt.qty_adjust_this_07+mt.qty_adjust_this_08+mt.qty_adjust_this_09+mt.qty_adjust_this_10+mt.qty_adjust_this_11+mt.qty_adjust_this_12+mt.qty_adjust_this_13+mt.qty_buy_last+mt.qty_adjust_last+mt.opening_qty)-(mt.qty_sell_this_01+mt.qty_sell_this_02+mt.qty_sell_this_03+mt.qty_sell_this_04+mt.qty_sell_this_05+mt.qty_sell_this_06+mt.qty_sell_this_07+mt.qty_sell_this_08+mt.qty_sell_this_09+mt.qty_sell_this_10+mt.qty_sell_this_11+mt.qty_sell_this_12+mt.qty_sell_this_13+mt.qty_sell_last)),0) AS stock_on_hand,

COALESCE(mt.last_sale_date,f.last_sale_date) AS last_sale_date,

mt.last_purchase_date,

ii.coverage_days,

ii.coverage_months,

ii.target_coverage_days,

/*==========================================================
SALES HISTORY
==========================================================*/

f.sales_qty_7,
f.sales_qty_30,
f.sales_qty_90,
f.sales_qty_365,

f.ads_7,
f.ads_30,
f.ads_90,
f.ads_365,

f.sales_frequency_30,
f.sales_frequency_90,
f.sales_frequency_365,

f.sales_momentum,

f.demand_growth_percent,

f.demand_trend,

f.demand_stability,

f.days_since_last_sale,

/*==========================================================
CURRENT INVENTORY INTELLIGENCE
==========================================================*/

ii.movement_class,

ii.inventory_health_score,

ii.inventory_risk_score,

ii.demand_confidence_score,

ii.forecast_confidence_score,

ii.planning_confidence,

ii.ai_confidence_score,

/*==========================================================
SUPPLIER INTELLIGENCE
==========================================================*/

si.total_lead_time,

si.reliability_percent,

si.procurement_confidence,

si.order_cost,

/*==========================================================
FORECAST PROFILE
==========================================================*/

CASE

    WHEN ii.movement_class='FAST MOVING'
         AND f.demand_trend='INCREASING'

        THEN 'FAST GROWTH'

    WHEN ii.movement_class='FAST MOVING'

        THEN 'FAST MOVING'

    WHEN f.demand_trend='INCREASING'

        THEN 'GROWTH'

    WHEN f.demand_trend='DECLINING'

        THEN 'DECLINE'

    WHEN f.sales_frequency_30<20

        THEN 'INTERMITTENT'

    ELSE

        'STABLE'

END

AS forecast_profile,

/*==========================================================
ADAPTIVE WEIGHT
==========================================================*/

CASE

    WHEN ii.movement_class='FAST MOVING'
         AND f.demand_trend='INCREASING'

        THEN 0.80

    WHEN f.demand_trend='INCREASING'

        THEN 0.70

    WHEN f.demand_trend='DECLINING'

        THEN 0.25

    WHEN f.sales_frequency_30<20

        THEN 0.10

    ELSE

        0.40

END

AS weight_30,

CASE

    WHEN ii.movement_class='FAST MOVING'
         AND f.demand_trend='INCREASING'

        THEN 0.15

    WHEN f.demand_trend='INCREASING'

        THEN 0.20

    WHEN f.demand_trend='DECLINING'

        THEN 0.35

    WHEN f.sales_frequency_30<20

        THEN 0.20

    ELSE

        0.35

END

AS weight_90,

CASE

    WHEN ii.movement_class='FAST MOVING'
         AND f.demand_trend='INCREASING'

        THEN 0.05

    WHEN f.demand_trend='INCREASING'

        THEN 0.10

    WHEN f.demand_trend='DECLINING'

        THEN 0.40

    WHEN f.sales_frequency_30<20

        THEN 0.70

    ELSE

        0.25

END

AS weight_365

FROM

vw_proc_forecast_base_02_statistics f

LEFT JOIN tblinventory i
       ON f.item_code=i.item_code

LEFT JOIN tblinventorycategory c
       ON f.category_code=c.code

LEFT JOIN tblsuppliers sup
       ON f.supplier_code=sup.Code

LEFT JOIN tblmultistoretrn mt
       ON mt.item_code=f.item_code
      AND mt.store_code=f.store_code

LEFT JOIN tblmultistore ms
       ON ms.code=f.store_code

LEFT JOIN vw_proc_inventory_intelligence ii
       ON ii.item_code=f.item_code
      AND ii.store_code=f.store_code

LEFT JOIN vw_proc_supplier_intelligence si
       ON si.supplier_code=f.supplier_code;",
            @"DROP VIEW IF EXISTS vw_proc_forecast_scenarios;

CREATE VIEW vw_proc_forecast_scenarios AS

SELECT

/*==========================================================
STORE
==========================================================*/

f.store_code,
f.store_name,
f.supplier_code,

/*==========================================================
PRODUCT
==========================================================*/

f.item_code,
f.description,
f.category_description,
f.supplier_name,
f.abc_class,

/*==========================================================
CURRENT INVENTORY
==========================================================*/

f.stock_on_hand,
f.coverage_days,
f.target_coverage_days,

/*==========================================================
CURRENT PERFORMANCE
==========================================================*/

f.inventory_health_score,
f.demand_confidence_score,
f.forecast_confidence_score,
f.planning_confidence,
f.ai_confidence_score,

f.forecast_profile,

/*==========================================================
WEIGHTED DAILY FORECAST
==========================================================*/

ROUND
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
,2)

AS expected_daily_forecast,

/*==========================================================
EXPECTED WEEKLY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*7

,2)

AS expected_weekly_forecast,

/*==========================================================
EXPECTED MONTHLY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*30

,2)

AS expected_monthly_forecast,

/*==========================================================
EXPECTED QUARTERLY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*90

,2)

AS expected_quarterly_forecast,

/*==========================================================
CONSERVATIVE DAILY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*0.85

,2)

AS conservative_daily_forecast,

/*==========================================================
CONSERVATIVE MONTHLY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*30

*0.85

,2)

AS conservative_monthly_forecast,

/*==========================================================
AGGRESSIVE DAILY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*1.15

,2)

AS aggressive_daily_forecast,

/*==========================================================
AGGRESSIVE MONTHLY
==========================================================*/

ROUND
(
(
      (f.ads_30  * f.weight_30)
    + (f.ads_90  * f.weight_90)
    + (f.ads_365 * f.weight_365)
)

*30

*1.15

,2)

AS aggressive_monthly_forecast,

/*==========================================================
EXPECTED REORDER DATE
==========================================================*/

DATE_ADD(
    CURDATE(),
    INTERVAL CAST(GREATEST(f.coverage_days,0) AS SIGNED) DAY
) AS projected_reorder_date,

/*==========================================================
PROJECTED STOCKOUT DATE
==========================================================*/

DATE_ADD(
    CURDATE(),
    INTERVAL CAST(GREATEST(f.coverage_days,0) AS SIGNED) DAY
) AS projected_stockout_date,

/*==========================================================
FORECAST VARIANCE
==========================================================*/

ROUND
(
ABS
(
f.ads_30-f.ads_90
)

,2)

AS forecast_variance,

/*==========================================================
FORECAST QUALITY
==========================================================*/

CASE

    WHEN f.forecast_confidence_score>=90

        THEN 'EXCELLENT'

    WHEN f.forecast_confidence_score>=75

        THEN 'HIGH'

    WHEN f.forecast_confidence_score>=60

        THEN 'GOOD'

    WHEN f.forecast_confidence_score>=40

        THEN 'FAIR'

    ELSE

        'LOW'

END

AS forecast_quality,

/*==========================================================
AI COMMENT
==========================================================*/

CONCAT(

'Expected demand is ',

ROUND
(
(
      (f.ads_30*f.weight_30)
    + (f.ads_90*f.weight_90)
    + (f.ads_365*f.weight_365)
)
,2),

' units/day. Forecast confidence is ',

ROUND(f.forecast_confidence_score,0),

'%. Current stock covers ',

ROUND(f.coverage_days,0),

' days.'

)

AS forecast_summary

FROM

vw_proc_forecast_base f;",
            @"DROP VIEW IF EXISTS vw_proc_forecast_financials;

CREATE VIEW vw_proc_forecast_financials AS

SELECT

/*==========================================================
STORE
==========================================================*/

f.store_code,
f.store_name,

CASE
    WHEN f.expected_daily_forecast <= 0
        THEN NULL
    ELSE
        DATE_SUB(
            DATE_ADD(
                CURDATE(),
                INTERVAL FLOOR(f.stock_on_hand / f.expected_daily_forecast) DAY
            ),
            INTERVAL (IFNULL(si.total_lead_time,0) + 7) DAY
        )
END AS purchase_before_date,

/*==========================================================
PRODUCT
==========================================================*/

f.item_code,
f.description,
f.category_description,
f.supplier_name,
f.abc_class,

/*==========================================================
CURRENT INVENTORY
==========================================================*/

f.stock_on_hand,

ROUND(mt.selling_incl_1,2) AS selling_price,

ROUND(mt.cost_this_13,2) AS cost_price,

ROUND(f.stock_on_hand * mt.cost_this_13,2)

AS inventory_value,

/*==========================================================
EXPECTED FORECAST
==========================================================*/

ROUND(f.expected_daily_forecast,2)     AS expected_daily,

ROUND(f.expected_weekly_forecast,2)    AS expected_weekly,

ROUND(f.expected_monthly_forecast,2)   AS expected_monthly,

ROUND(f.expected_quarterly_forecast,2) AS expected_quarterly,

/*==========================================================
EXPECTED REVENUE
==========================================================*/

ROUND(

f.expected_monthly_forecast

*

mt.selling_incl_1

,2)

AS expected_monthly_sales,

ROUND(

f.expected_quarterly_forecast

*

mt.selling_incl_1

,2)

AS expected_quarter_sales,

/*==========================================================
EXPECTED COST
==========================================================*/

ROUND(

f.expected_monthly_forecast

*

mt.cost_this_01

,2)

AS expected_monthly_cost,

ROUND(

f.expected_quarterly_forecast

*

mt.cost_this_01

,2)

AS expected_quarter_cost,

/*==========================================================
EXPECTED GP
==========================================================*/

ROUND(

(

f.expected_monthly_forecast

*

mt.selling_incl_1

)

-

(

f.expected_monthly_forecast

*

mt.cost_this_01

)

,2)

AS expected_monthly_gp,

ROUND(

(

f.expected_quarterly_forecast

*

mt.selling_incl_1

)

-

(

f.expected_quarterly_forecast

*

mt.cost_this_01

)

,2)

AS expected_quarter_gp,

/*==========================================================
EXPECTED GP %
==========================================================*/

ROUND(

CASE

WHEN mt.selling_incl_1=0

THEN 0

ELSE

(

(mt.selling_incl_1-mt.cost_this_01)

/

mt.selling_incl_1

)*100

END

,2)

AS gp_percent,

/*==========================================================
CONSERVATIVE
==========================================================*/

ROUND(

f.conservative_monthly_forecast

*

mt.selling_incl_1

,2)

AS conservative_sales,

ROUND(

f.conservative_monthly_forecast

*

mt.cost_this_01

,2)

AS conservative_cost,

/*==========================================================
AGGRESSIVE
==========================================================*/

ROUND(

f.aggressive_monthly_forecast

*

mt.selling_incl_1

,2)

AS aggressive_sales,

ROUND(

f.aggressive_monthly_forecast

*

mt.cost_this_01

,2)

AS aggressive_cost,

/*==========================================================
EXPECTED INVENTORY CONSUMPTION
==========================================================*/

ROUND(

LEAST(

f.expected_monthly_forecast,

f.stock_on_hand

)

*

mt.cost_this_01

,2)

AS expected_inventory_consumed,

/*==========================================================
EXPECTED INVENTORY REMAINING
==========================================================*/

ROUND(

GREATEST(

f.stock_on_hand

-

f.expected_monthly_forecast,

0

)

*

mt.cost_this_01

,2)

AS remaining_inventory_value,

/*==========================================================
DAYS OF INVENTORY VALUE
==========================================================*/

ROUND(

CASE

WHEN f.expected_daily_forecast=0

THEN 999

ELSE

f.stock_on_hand

/

f.expected_daily_forecast

END

,2)

AS projected_stock_days

FROM

vw_proc_forecast_scenarios f

LEFT JOIN tblmultistoretrn mt

ON mt.item_code=f.item_code

AND mt.store_code=f.store_code
LEFT JOIN vw_proc_supplier_intelligence si
    ON si.supplier_code = f.supplier_code;",
            @"DROP VIEW IF EXISTS vw_proc_transfer_summary;

CREATE VIEW vw_proc_transfer_summary AS

SELECT

    destination_store        AS store_code,

    item_code,

    COUNT(*)                AS transfer_options,

    MAX(transfer_score)     AS best_transfer_score,

    MAX(suggested_transfer_qty)
                            AS best_transfer_qty,

    MAX(recommendation_value)
                            AS recommendation_value,

    MAX(estimated_cost)
                            AS estimated_transfer_cost,

    MAX(priority)
                            AS transfer_priority,

    MAX(recommendation_level)
                            AS recommendation_level,

    MAX(source_store)
                            AS source_store,

    MAX(source_store_name)
                            AS source_store_name,

    MAX(destination_store_name)
                            AS destination_store_name,

    MAX(distance_km)
                            AS distance_km,

    MAX(estimated_days_saved)
                            AS estimated_days_saved,

    MAX(recommendation_reason)
                            AS recommendation_reason,

    CASE

        WHEN COUNT(*) > 0

            THEN 1

        ELSE 0

    END

    AS transfer_available

FROM

vw_proc_transfer_recommendations

GROUP BY

    destination_store,

    item_code;",
            @"DROP VIEW IF EXISTS vw_proc_product_intelligence;

CREATE VIEW vw_proc_product_intelligence AS

SELECT

/*==========================================================
STORE
==========================================================*/

tc.store_code,
tc.store_name,

/*==========================================================
PRODUCT
==========================================================*/

tc.item_code,
tc.description_1,
tc.category_main,
tc.supplier,
tc.abc_class,
tc.StoreDisabled,

/*==========================================================
CURRENT INVENTORY
==========================================================*/

tc.stock_on_hand,
tc.coverage_days,
tc.coverage_months,

tc.target_coverage_days,

tc.base_target_coverage,

tc.required_qty,

tc.transferable_qty,

tc.stock_variance,

tc.planning_status,

tc.suggested_action,

tc.planning_confidence,

/*==========================================================
INVENTORY INTELLIGENCE
==========================================================*/

tc.inventory_health_score,

tc.inventory_risk_score,

tc.demand_confidence_score,

tc.forecast_confidence_score,

tc.ai_confidence_score,

tc.sales_trend,

tc.movement_class,

tc.days_since_last_sale,

tc.days_since_last_purchase,

/*==========================================================
SUPPLIER
==========================================================*/

tc.supplier_lead_time,

tc.supplier_reliability,

tc.procurement_confidence,

tc.supplier_order_cost,

tc.supplier_rating,

/*==========================================================
CURRENT SALES
==========================================================*/

tc.avg_daily_sales,

tc.avg_monthly_sales,

/*==========================================================
FORECAST
==========================================================*/

ff.expected_daily,

ff.expected_weekly,

ff.expected_monthly,

ff.expected_quarterly,

ff.selling_price,

m.cost_this_13 As cost_price,

(m.cost_this_13 * tc.stock_on_hand) As inventory_value,

ff.expected_monthly_sales,

ff.expected_quarter_sales,

ff.expected_monthly_cost,

ff.expected_quarter_cost,

ff.expected_monthly_gp,

ff.expected_quarter_gp,

ff.gp_percent,

ff.conservative_sales,

ff.conservative_cost,

ff.aggressive_sales,

ff.aggressive_cost,

ff.expected_inventory_consumed,

ff.remaining_inventory_value,

ff.projected_stock_days,

/*==========================================================
TRANSFER RECOMMENDATIONS
==========================================================*/

ts.transfer_available,

ts.transfer_options,

ts.source_store,

ts.source_store_name,

ts.store_code AS destination_store,

ts.destination_store_name,

ts.best_transfer_qty,

ts.best_transfer_score,

ts.transfer_priority,

ts.recommendation_level,

ts.recommendation_reason,

ts.distance_km,

ts.estimated_days_saved,

ts.estimated_transfer_cost,

ts.recommendation_value,
/*==========================================================
EXPECTED STOCKOUT DAYS
==========================================================*/

CASE

    WHEN IFNULL(ff.expected_daily,0) <= 0

        THEN 9999

    ELSE

        ROUND
        (
            tc.stock_on_hand
            /
            ff.expected_daily
        ,1)

END

AS expected_stockout_days,

/*==========================================================
REORDER POINT DAYS
==========================================================*/

ROUND
(
    tc.supplier_lead_time + 7
,2)

AS reorder_point_days,

/*==========================================================
SUGGESTED PURCHASE QUANTITY
==========================================================*/

GREATEST
(
    ROUND
    (
        (

            (

                tc.target_coverage_days

                +

                tc.supplier_lead_time

            )

            *

            IFNULL(ff.expected_daily,0)

        )

        -

        tc.stock_on_hand

    ,2)

,0)

AS suggested_purchase_qty,

/*==========================================================
INVENTORY VALUE AT RISK
==========================================================*/

ROUND
(
    CASE

        WHEN tc.planning_status IN
        (
            'OVERSTOCK',
            'EXCESS'
        )

        THEN

            ff.remaining_inventory_value

        ELSE

            0

    END

,2)

AS inventory_value_at_risk,

/*==========================================================
FORECAST VARIANCE
==========================================================*/

ROUND
(
    ff.expected_monthly

    -

    tc.avg_monthly_sales

,2)

AS forecast_variance,

/*==========================================================
FORECAST VARIANCE %
==========================================================*/

ROUND
(
    CASE

        WHEN tc.avg_monthly_sales = 0

            THEN 0

        ELSE

            (

                (

                    ff.expected_monthly

                    -

                    tc.avg_monthly_sales

                )

                /

                tc.avg_monthly_sales

            )

            *100

    END

,2)

AS forecast_variance_percent,

/*==========================================================
PROCUREMENT DECISION
==========================================================*/

CASE

    WHEN tc.planning_status='CRITICAL'

        AND

        ts.transfer_available=1

    THEN

        'TRANSFER IMMEDIATELY'

    WHEN tc.planning_status='CRITICAL'

    THEN

        'PURCHASE IMMEDIATELY'

    WHEN tc.planning_status='LOW'

    THEN

        'PURCHASE'

    WHEN tc.planning_status='BALANCED'

    THEN

        'NO ACTION'

    WHEN tc.planning_status='OVERSTOCK'

    THEN

        'TRANSFER STOCK'

    WHEN tc.planning_status='EXCESS'

    THEN

        'STOP PURCHASING'

    ELSE

        'REVIEW'

END

AS procurement_decision,

/*==========================================================
TRANSFER DECISION
==========================================================*/

CASE

    WHEN ts.transfer_available=1

        THEN 'TRANSFER AVAILABLE'

    ELSE

        'NO TRANSFER'

END

AS transfer_decision,

/*==========================================================
EXECUTIVE PRIORITY SCORE
==========================================================*/

ROUND
(

(

tc.inventory_risk_score

*0.35

)

+

(

tc.procurement_confidence

*0.20

)

+

(

tc.planning_confidence

*0.20

)

+

(

tc.inventory_health_score

*0.15

)

+

(

tc.forecast_confidence_score

*0.10

)

,2)

AS executive_priority_score,

/*==========================================================
EXECUTIVE PRIORITY
==========================================================*/

CASE

WHEN

(

(

tc.inventory_risk_score

*0.35

)

+

(

tc.procurement_confidence

*0.20

)

+

(

tc.planning_confidence

*0.20

)

+

(

tc.inventory_health_score

*0.15

)

+

(

tc.forecast_confidence_score

*0.10

)

)>=90

THEN 'CRITICAL'

WHEN

(

(

tc.inventory_risk_score

*0.35

)

+

(

tc.procurement_confidence

*0.20

)

+

(

tc.planning_confidence

*0.20

)

+

(

tc.inventory_health_score

*0.15

)

+

(

tc.forecast_confidence_score

*0.10

)

)>=75

THEN 'HIGH'

WHEN

(

(

tc.inventory_risk_score

*0.35

)

+

(

tc.procurement_confidence

*0.20

)

+

(

tc.planning_confidence

*0.20

)

+

(

tc.inventory_health_score

*0.15

)

+

(

tc.forecast_confidence_score

*0.10

)

)>=60

THEN 'MEDIUM'

ELSE

'LOW'

END

AS executive_priority,

/*==========================================================
AI RECOMMENDATION
==========================================================*/

CONCAT(

'Coverage ',
ROUND(tc.coverage_days,1),

' Days. Target ',

ROUND(tc.target_coverage_days,1),

' Days. Forecast ',

ROUND(ff.expected_daily,2),

' Units/Day. Status ',

tc.planning_status,

'. Suggested Action: ',

CASE

WHEN ts.transfer_available=1

THEN 'Transfer Stock.'

WHEN tc.planning_status='CRITICAL'

THEN 'Purchase Immediately.'

WHEN tc.planning_status='LOW'

THEN 'Purchase Soon.'

WHEN tc.planning_status='OVERSTOCK'

THEN 'Transfer Excess.'

WHEN tc.planning_status='EXCESS'

THEN 'Stop Purchasing.'

ELSE

'Maintain Current Levels.'

END

)

AS ai_summary

/*==========================================================
FROM
==========================================================*/

FROM

vw_proc_target_coverage tc

/*==========================================================
FORECAST FINANCIALS
==========================================================*/

LEFT JOIN vw_proc_forecast_financials ff

ON
    ff.store_code = tc.store_code
AND ff.item_code  = tc.item_code

/*==========================================================
TRANSFER INTELLIGENCE
==========================================================*/

LEFT JOIN vw_proc_transfer_summary ts

ON
    ts.store_code = tc.store_code
AND ts.item_code  = tc.item_code

JOIN tblmultistoretrn m ON tc.item_code=m.item_code AND tc.store_code=m.store_code

/*==========================================================
ORDER
==========================================================*/

ORDER BY


CASE tc.planning_status

    WHEN 'CRITICAL'  THEN 1

    WHEN 'LOW'       THEN 2

    WHEN 'BALANCED'  THEN 3

    WHEN 'OVERSTOCK' THEN 4

    WHEN 'EXCESS'    THEN 5

    ELSE 6

END,

executive_priority_score DESC,

forecast_confidence_score DESC,

inventory_risk_score DESC,

coverage_days,

item_code;",
            @"ALTER TABLE `tblparameters2` ADD COLUMN `bt_mode` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblsalesheader` ADD COLUMN `bt_mode` INT NULL DEFAULT 0;",
            @"ALTER TABLE `tblcompanies` ADD COLUMN `country` VARCHAR(100) NULL DEFAULT 'South Africa';",
            @"CREATE TABLE tblcurrencyrates
            (
                id INT AUTO_INCREMENT PRIMARY KEY,
                CurrencyCode VARCHAR(10) NOT NULL,
                BaseCurrency VARCHAR(10) NOT NULL,
                RateDate DATE NOT NULL,
                ExchangeRate DECIMAL(18,8) NOT NULL,
                CreatedDate DATETIME DEFAULT CURRENT_TIMESTAMP,
                UNIQUE KEY uq_rate
                (
                    CurrencyCode,
                    BaseCurrency,
                    RateDate
                )
            );",
            @"ALTER TABLE `tblcompanies` ADD COLUMN `currencyCode` VARCHAR(45) NULL DEFAULT 'ZAR';",
            @"ALTER TABLE tblcurrencyrates
            ADD CONSTRAINT uq_currency_rate
            UNIQUE
            (
                CurrencyCode,
                BaseCurrency,
                RateDate
            );",
            @"ALTER TABLE `tblcompanies` ADD COLUMN `updateDate` DATE NULL;",
            @"DROP VIEW IF EXISTS vw_proc_stock_age_analysis;

            CREATE VIEW vw_proc_stock_age_analysis AS

            SELECT

                /*==========================================================
                STORE
                ==========================================================*/

                p.store_code,
                p.store_name,

                /*==========================================================
                PRODUCT
                ==========================================================*/

                p.item_code,
                p.description_1,
                p.category_main,
                p.supplier,
                p.abc_class,

                /*==========================================================
                CURRENT INVENTORY
                ==========================================================*/

                p.stock_on_hand,

                ROUND(p.cost_price,2)
                AS cost_price,

                ROUND(p.selling_price,2)
                AS selling_price,

                ROUND(p.inventory_value,2)
                AS inventory_value,

                /*==========================================================
                DATES
                ==========================================================*/

                p.days_since_last_sale,
                p.supplier_lead_time,

                /*==========================================================
                AGE GROUP
                ==========================================================*/

                CASE

                WHEN p.days_since_last_sale <=30
                THEN '0-30 DAYS'

                WHEN p.days_since_last_sale<=60
                THEN '31-60 DAYS'

                WHEN p.days_since_last_sale<=90
                THEN '61-90 DAYS'

                WHEN p.days_since_last_sale<=180
                THEN '91-180 DAYS'

                WHEN p.days_since_last_sale<=365
                THEN '181-365 DAYS'

                ELSE

                '365+ DAYS'

                END

                AS age_bucket,

                /*==========================================================
                AGE LEVEL
                ==========================================================*/

                CASE

                WHEN p.days_since_last_sale<=30
                THEN 'NEW'

                WHEN p.days_since_last_sale<=90
                THEN 'ACTIVE'

                WHEN p.days_since_last_sale<=180
                THEN 'SLOW'

                WHEN p.days_since_last_sale<=365
                THEN 'VERY SLOW'

                ELSE

                'DEAD STOCK'

                END

                AS ageing_status,

                /*==========================================================
                CURRENT PLANNING
                ==========================================================*/

                p.coverage_days,
                p.target_coverage_days,

                p.planning_status,

                p.inventory_health_score,

                p.inventory_risk_score,

                p.forecast_confidence_score,

                p.planning_confidence,

                /*==========================================================
                FINANCIAL IMPACT
                ==========================================================*/

                ROUND(

                p.expected_monthly_sales

                ,2)

                AS expected_monthly_sales,

                ROUND(

                p.expected_monthly_gp

                ,2)

                AS expected_monthly_gp,

                /*==========================================================
                PROMOTION CANDIDATE
                ==========================================================*/

                CASE

                WHEN

                p.days_since_last_sale>120

                AND

                p.coverage_days>180

                THEN 1

                ELSE 0

                END

                AS promotion_candidate,

                /*==========================================================
                LIQUIDATION CANDIDATE
                ==========================================================*/

                CASE

                WHEN

                p.days_since_last_sale>365

                AND

                p.stock_on_hand>0

                THEN 1

                ELSE 0

                END

                AS liquidation_candidate,

                /*==========================================================
                AI RECOMMENDATION
                ==========================================================*/

                CASE

                WHEN

                p.days_since_last_sale>365

                THEN

                'LIQUIDATE STOCK'

                WHEN

                p.days_since_last_sale>180

                AND

                p.coverage_days>180

                THEN

                'TRANSFER OR PROMOTE'

                WHEN

                p.coverage_days>180

                THEN

                'PROMOTION RECOMMENDED'

                WHEN

                p.planning_status='CRITICAL'

                THEN

                'PURCHASE IMMEDIATELY'

                ELSE

                'NORMAL'

                END

                AS recommended_action,

                /*==========================================================
                AI SUMMARY
                ==========================================================*/

                CONCAT(

                'Stock has not sold for ',

                p.days_since_last_sale,

                ' days. Current value is ',

                ROUND(p.inventory_value,2),

                '. Planning status is ',

                p.planning_status,

                '. Recommended action: ',

                CASE

                WHEN p.days_since_last_sale>365
                THEN 'Liquidate.'

                WHEN p.days_since_last_sale>180
                THEN 'Transfer or promote.'
                WHEN p.coverage_days>180
                THEN 'Promotion.'
                WHEN p.planning_status='CRITICAL'
                THEN 'Purchase.'
                ELSE
                'No action.'
                END)
                AS ai_summary
            FROM
            vw_proc_product_intelligence p;",
            @"DROP VIEW IF EXISTS vw_proc_stock_age_summary;

            CREATE VIEW vw_proc_stock_age_summary AS

                SELECT

                store_code,

                store_name,

                /*==========================================================
                TOTAL INVENTORY VALUE
                ==========================================================*/

                ROUND(SUM(inventory_value),2)
                AS total_inventory_value,

                /*==========================================================
                0 - 30 DAYS
                ==========================================================*/

                ROUND(
                SUM(
                CASE
                WHEN days_since_last_sale BETWEEN 0 AND 30
                THEN inventory_value
                ELSE 0
                END
                ),2)
                AS value_0_30,

                /*==========================================================
                31 - 60 DAYS
                ==========================================================*/

                ROUND(
                SUM(
                CASE
                WHEN days_since_last_sale BETWEEN 31 AND 60
                THEN inventory_value
                ELSE 0
                END
                ),2)
                AS value_31_60,

                /*==========================================================
                61 - 90 DAYS
                ==========================================================*/

                ROUND(
                SUM(
                CASE
                WHEN days_since_last_sale BETWEEN 61 AND 90
                THEN inventory_value
                ELSE 0
                END
                ),2)
                AS value_61_90,

                /*==========================================================
                91 - 180 DAYS
                ==========================================================*/

                ROUND(
                SUM(
                CASE
                WHEN days_since_last_sale BETWEEN 91 AND 180
                THEN inventory_value
                ELSE 0
                END
                ),2)
                AS value_91_180,

                /*==========================================================
                OVER 180 DAYS
                ==========================================================*/

                ROUND(
                SUM(
                CASE
                WHEN days_since_last_sale > 180
                THEN inventory_value
                ELSE 0
                END
                ),2)
                AS value_over_180

            FROM vw_proc_product_intelligence

            GROUP BY

            store_code,
            store_name;",
            @"DROP VIEW IF EXISTS vw_proc_stock_age_base;

            CREATE VIEW vw_proc_stock_age_base AS

                SELECT

                /*==========================================================
                STORE
                ==========================================================*/

                i.store_code,
                i.store_name,

                /*==========================================================
                PRODUCT
                ==========================================================*/

                i.item_code,
                i.description_1,
                i.category_main,
                i.supplier,
                i.abc_class,

                /*==========================================================
                CURRENT INVENTORY
                ==========================================================*/

                ROUND(i.stock_on_hand,2)             AS stock_on_hand,
                ROUND(i.coverage_days,2)             AS coverage_days,
                ROUND(i.coverage_months,2)           AS coverage_months,

                ROUND(f.cost_price,2)                AS cost_price,
                ROUND(f.selling_price,2)             AS selling_price,

                ROUND(f.inventory_value,2)           AS inventory_value,

                /*==========================================================
                SALES
                ==========================================================*/

                ROUND(i.avg_daily_sales,2)           AS avg_daily_sales,
                0         AS avg_weekly_sales,
                ROUND(i.avg_monthly_sales,2)         AS avg_monthly_sales,

                i.sales_trend,
                i.movement_class,

                /*==========================================================
                DATES
                ==========================================================*/

                i.last_sale_date,
                i.last_purchase_date,

                i.days_since_last_sale,
                i.days_since_last_purchase,

                /*==========================================================
                FORECAST
                ==========================================================*/

                ROUND(f.expected_daily,2)            AS expected_daily,
                ROUND(f.expected_weekly,2)           AS expected_weekly,
                ROUND(f.expected_monthly,2)          AS expected_monthly,
                ROUND(f.expected_quarterly,2)        AS expected_quarterly,

                /*==========================================================
                TARGETS
                ==========================================================*/

                ROUND(i.target_coverage_days,2)      AS target_coverage_days,

                ROUND(i.required_qty,2)              AS required_qty,

                0         AS coverage_variance,

                /*==========================================================
                SCORES
                ==========================================================*/

                ROUND(i.inventory_health_score,2)    AS inventory_health_score,

                ROUND(i.inventory_risk_score,2)      AS inventory_risk_score,

                ROUND(i.forecast_confidence_score,2) AS forecast_confidence_score,

                ROUND(i.ai_confidence_score,2)       AS ai_confidence_score,

                ROUND(i.planning_confidence,2)       AS planning_confidence,

                /*==========================================================
                SUPPLIER
                ==========================================================*/

                i.supplier_lead_time,

                ROUND(i.supplier_reliability,2)      AS supplier_reliability,

                ROUND(i.procurement_confidence,2)    AS procurement_confidence,

                ROUND(i.supplier_order_cost,2)       AS supplier_order_cost,

                ROUND(i.supplier_rating,2)           AS supplier_rating

                FROM

            vw_proc_target_coverage i

            LEFT JOIN vw_proc_forecast_financials f

            ON f.store_code=i.store_code

            AND f.item_code=i.item_code;",
            @"DROP VIEW IF EXISTS vw_proc_stock_age_details;

            CREATE VIEW vw_proc_stock_age_details AS

                SELECT

                /*==========================================================
                STORE
                ==========================================================*/

                b.store_code,
                b.store_name,

                /*==========================================================
                PRODUCT
                ==========================================================*/

                b.item_code,
                b.description_1,
                b.category_main,
                b.supplier,
                b.abc_class,

                /*==========================================================
                CURRENT INVENTORY
                ==========================================================*/

                b.stock_on_hand,
                b.cost_price,
                b.selling_price,
                b.inventory_value,

                b.coverage_days,
                b.coverage_months,
                b.target_coverage_days,

                b.required_qty,
                b.coverage_variance,

                /*==========================================================
                SALES
                ==========================================================*/

                b.avg_daily_sales,
                b.avg_weekly_sales,
                b.avg_monthly_sales,

                b.sales_trend,
                b.movement_class,

                /*==========================================================
                DATES
                ==========================================================*/

                b.last_sale_date,
                b.last_purchase_date,

                b.days_since_last_sale,
                b.days_since_last_purchase,

                /*==========================================================
                FORECAST
                ==========================================================*/

                b.expected_daily,
                b.expected_weekly,
                b.expected_monthly,
                b.expected_quarterly,

                /*==========================================================
                SUPPLIER
                ==========================================================*/

                b.supplier_lead_time,
                b.supplier_reliability,
                b.procurement_confidence,
                b.supplier_order_cost,
                b.supplier_rating,

                /*==========================================================
                CONFIDENCE
                ==========================================================*/

                b.inventory_health_score,
                b.inventory_risk_score,
                b.forecast_confidence_score,
                b.ai_confidence_score,
                b.planning_confidence,

                /*==========================================================
                AGE BUCKET
                ==========================================================*/

                CASE

                    WHEN b.days_since_last_sale <= 30
                        THEN '0-30 DAYS'

                    WHEN b.days_since_last_sale <= 60
                        THEN '31-60 DAYS'

                    WHEN b.days_since_last_sale <= 90
                        THEN '61-90 DAYS'

                    WHEN b.days_since_last_sale <= 180
                        THEN '91-180 DAYS'

                    WHEN b.days_since_last_sale <= 365
                        THEN '181-365 DAYS'

                    ELSE

                        'OVER 365 DAYS'

                END

                AS age_bucket,

                /*==========================================================
                STOCK STATUS
                ==========================================================*/

                CASE

                    WHEN b.days_since_last_sale <=30

                        THEN 'FRESH'

                    WHEN b.days_since_last_sale <=60

                        THEN 'ACTIVE'

                    WHEN b.days_since_last_sale <=90

                        THEN 'HEALTHY'

                    WHEN b.days_since_last_sale <=180

                        THEN 'SLOW MOVING'

                    WHEN b.days_since_last_sale <=365

                        THEN 'DORMANT'

                    ELSE

                        'DEAD STOCK'

                END

                AS stock_status,

                /*==========================================================
                INVENTORY AGE SCORE
                ==========================================================*/

                ROUND(

                LEAST(

                100,

                (b.days_since_last_sale/365)*100

                )

                ,2)

                AS age_score,

                /*==========================================================
                VALUE AT RISK
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale>180

                THEN b.inventory_value

                ELSE 0

                END

                AS value_at_risk,

                /*==========================================================
                DEAD STOCK VALUE
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale>365

                THEN b.inventory_value

                ELSE 0

                END

                AS dead_stock_value,

                /*==========================================================
                ACTIVE VALUE
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale<=90

                THEN b.inventory_value

                ELSE 0

                END

                AS active_inventory_value,

                /*==========================================================
                SLOW MOVING VALUE
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale BETWEEN 91 AND 180

                THEN b.inventory_value

                ELSE 0

                END

                AS slow_moving_value,

                /*==========================================================
                EXECUTIVE PRIORITY
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale>365

                THEN 'CRITICAL'

                WHEN b.days_since_last_sale>180

                THEN 'HIGH'

                WHEN b.days_since_last_sale>90

                THEN 'MEDIUM'

                ELSE

                'LOW'

                END

                AS executive_priority,

                /*==========================================================
                RECOMMENDATION
                ==========================================================*/

                CASE

                WHEN b.days_since_last_sale<=30

                THEN 'KEEP STOCK'

                WHEN b.days_since_last_sale<=60

                THEN 'NORMAL REPLENISHMENT'

                WHEN b.days_since_last_sale<=90

                THEN 'MONITOR SALES'

                WHEN b.days_since_last_sale<=180

                THEN 'PROMOTION REQUIRED'

                WHEN b.days_since_last_sale<=365

                THEN 'TRANSFER TO ANOTHER BRANCH'

                ELSE

                'LIQUIDATE / DISCONTINUE'

                END

                AS recommendation,

                /*==========================================================
                AI SUMMARY
                ==========================================================*/

                CONCAT(

                'Item has not sold for ',

                b.days_since_last_sale,

                ' days. Inventory value is ',

                FORMAT(b.inventory_value,2),

                '. Current coverage is ',

                ROUND(b.coverage_days,1),

                ' days. Recommendation: ',

                CASE

                WHEN b.days_since_last_sale<=30

                THEN 'Keep normal stock levels.'

                WHEN b.days_since_last_sale<=90

                THEN 'Continue monitoring demand.'

                WHEN b.days_since_last_sale<=180

                THEN 'Run promotions.'

                WHEN b.days_since_last_sale<=365

                THEN 'Transfer excess inventory.'

                ELSE

                'Liquidate or discontinue.'

                END

                )

                AS ai_summary

                FROM

            vw_proc_stock_age_base b;",
            @"CREATE TABLE tbl_ai_knowledge
            (
                id INT AUTO_INCREMENT PRIMARY KEY,
                knowledge_type VARCHAR(50),
                title VARCHAR(200),
                content LONGTEXT,
                created_date DATETIME DEFAULT CURRENT_TIMESTAMP
            );",
            @"ALTER TABLE `tblcompanies` ADD COLUMN `viewStore` INT NULL DEFAULT 0;",
            
            //@"UPDATE `tblparameters` SET `emailsubject` = '12.1.5';"

            @"CREATE TABLE tblapikeys (ID INT AUTO_INCREMENT PRIMARY KEY, api_key VARCHAR(200) NOT NULL, company_code VARCHAR(50), description VARCHAR(255), enabled INT DEFAULT 1, created_date DATETIME, expiry_date DATETIME, created_by VARCHAR(100), last_used DATETIME, permissions TEXT);",
            @"ALTER TABLE `tblmultistore` ADD COLUMN `WhatsAppNumber` VARCHAR(100) NULL DEFAULT '';",
            @"CREATE TABLE `tbltwilioparameters` (`ID` INT NOT NULL AUTO_INCREMENT,`accountSid` VARCHAR(500) NULL DEFAULT '',`authToken` VARCHAR(500) NULL DEFAULT '',PRIMARY KEY (`ID`));",
            @"ALTER TABLE `tbltwilioparameters` ADD COLUMN `appUrl` VARCHAR(500) NULL DEFAULT 'https://erp-inv.onrender.com/' AFTER `authToken`;",
            @"CREATE TABLE tblwhatsapporders (id INT AUTO_INCREMENT PRIMARY KEY,cellphone VARCHAR(20),customer_code VARCHAR(20),message LONGTEXT,status VARCHAR(20),created_date DATETIME)",
            @"CREATE TABLE tblwhatsapporders (id INT AUTO_INCREMENT PRIMARY KEY,cellphone VARCHAR(20),customer_code VARCHAR(20),message LONGTEXT,status VARCHAR(20),created_date DATETIME)",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `cnpjNumber` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `ieNumber` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `ieIndicator` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblcustomers` ADD COLUMN `company_uf` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `ncmCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `cfopCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `icmsCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `icmsRate` decimal(19,2) DEFAULT 0",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `pisCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `pisRate` decimal(19,2) DEFAULT 0",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `cofinsCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `cofinsRate` decimal(19,2) DEFAULT 0",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `ipiCode` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `ipiRate` decimal(19,2) DEFAULT 0",
            @"ALTER TABLE `tblmultistoretrn` ADD COLUMN `origin` VARCHAR(45) DEFAULT ''",
            @"ALTER TABLE `tmpsale` ADD COLUMN `ncm_code` VARCHAR(45) NULL DEFAULT '' AFTER `hs_code`,
ADD COLUMN `cfop_code` VARCHAR(45) NULL DEFAULT '' AFTER `ncm_code`,
ADD COLUMN `icms_code` VARCHAR(45) NULL DEFAULT '' AFTER `cfop_code`,
ADD COLUMN `icms_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `icms_code`,
ADD COLUMN `icms_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `icms_rate`,
ADD COLUMN `pis_code` VARCHAR(45) NULL DEFAULT '' AFTER `icms_value`,
ADD COLUMN `pis_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `pis_code`,
ADD COLUMN `pis_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `pis_rate`,
ADD COLUMN `cofins_code` VARCHAR(45) NULL DEFAULT '' AFTER `pis_value`,
ADD COLUMN `cofins_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_code`,
ADD COLUMN `cofins_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_rate`,
ADD COLUMN `fcp_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_value`,
ADD COLUMN `fcp_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `fcp_rate`,
ADD COLUMN `ipi_code` VARCHAR(45) NULL DEFAULT '53' AFTER `fcp_value`,
ADD COLUMN `ipi_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `ipi_code`,
ADD COLUMN `ipi_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `ipi_rate`,
ADD COLUMN `origin` VARCHAR(45) NULL DEFAULT '' AFTER `ipi_value`;",
            @"ALTER TABLE `tblsaleslines` ADD COLUMN `ncm_code` VARCHAR(45) NULL DEFAULT '' AFTER `hs_code`,
ADD COLUMN `cfop_code` VARCHAR(45) NULL DEFAULT '' AFTER `ncm_code`,
ADD COLUMN `icms_code` VARCHAR(45) NULL DEFAULT '' AFTER `cfop_code`,
ADD COLUMN `icms_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `icms_code`,
ADD COLUMN `icms_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `icms_rate`,
ADD COLUMN `pis_code` VARCHAR(45) NULL DEFAULT '' AFTER `icms_value`,
ADD COLUMN `pis_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `pis_code`,
ADD COLUMN `pis_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `pis_rate`,
ADD COLUMN `cofins_code` VARCHAR(45) NULL DEFAULT '' AFTER `pis_value`,
ADD COLUMN `cofins_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_code`,
ADD COLUMN `cofins_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_rate`,
ADD COLUMN `fcp_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `cofins_value`,
ADD COLUMN `fcp_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `fcp_rate`,
ADD COLUMN `ipi_code` VARCHAR(45) NULL DEFAULT '53' AFTER `fcp_value`,
ADD COLUMN `ipi_rate` DECIMAL(19,2) NULL DEFAULT 0 AFTER `ipi_code`,
ADD COLUMN `ipi_value` DECIMAL(19,2) NULL DEFAULT 0 AFTER `ipi_rate`,
ADD COLUMN `origin` VARCHAR(45) NULL DEFAULT '' AFTER `ipi_value`;",
            @"ALTER TABLE `tblmultistore`
ADD COLUMN `tax_regime` VARCHAR(450) NULL DEFAULT '' AFTER `category`,
ADD COLUMN `cnpj_number` VARCHAR(45) NULL DEFAULT '' AFTER `tax_regime`,
ADD COLUMN `ie_number` VARCHAR(45) NULL DEFAULT '' AFTER `cnpj_number`;",
            @"ALTER TABLE `tblmultistore`
ADD COLUMN `company_uf` VARCHAR(45) NULL DEFAULT '' AFTER `ie_number`;",
            @"CREATE TABLE `tblbrazil_states` (
`idx` INT NOT NULL AUTO_INCREMENT,
`state_name` VARCHAR(450) NULL,
`state_abbreviation` VARCHAR(45) NULL,
PRIMARY KEY (`idx`));",
          @"CREATE TABLE `tblcofins_pis` (
`idx` INT NOT NULL AUTO_INCREMENT,
`tax_regime` VARCHAR(450) NULL,
`cofins_rate` DECIMAL(18,2) NULL,
`pis_rate` DECIMAL(18,2) NULL,
PRIMARY KEY (`idx`));",
            @"CREATE TABLE `tblbrazil_tax_percentages` (
`idx` int NOT NULL AUTO_INCREMENT,
`state_from` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,
`state_to` varchar(45) COLLATE utf8mb4_bin DEFAULT NULL,
`icms_rate` decimal(18,2) DEFAULT NULL,
`fcp_rate` decimal(18,2) DEFAULT NULL,
PRIMARY KEY (`idx`)
);",
@"ALTER TABLE `tblcustomers`
ADD COLUMN `municipality_code` VARCHAR(45) NULL DEFAULT '' AFTER `company_uf`;",
@"CREATE TABLE tblwhatsappcontacts
(
    id BIGINT NOT NULL AUTO_INCREMENT,

    wa_id VARCHAR(50) NOT NULL,
    cellphone VARCHAR(30) NOT NULL,

    whatsapp_name VARCHAR(150) NULL,
    first_name VARCHAR(100) NULL,
    last_name VARCHAR(100) NULL,
    email VARCHAR(150) NULL,

    customer_code VARCHAR(50) NULL,

    address TEXT NULL,
    city VARCHAR(100) NULL,
    province VARCHAR(100) NULL,
    country VARCHAR(100) DEFAULT 'South Africa',

    customer_status VARCHAR(30) DEFAULT 'LEAD',
    customer_type VARCHAR(50) NULL,

    marketing_opt_in BOOLEAN DEFAULT FALSE,
    marketing_opt_in_date DATETIME NULL,
    marketing_opt_out_date DATETIME NULL,

    lead_source VARCHAR(50) DEFAULT 'WHATSAPP',
    campaign VARCHAR(100) NULL,
    salesperson VARCHAR(50) NULL,

    first_contact_date DATETIME NULL,
    last_contact_date DATETIME NULL,
    last_order_date DATETIME NULL,

    total_orders INT DEFAULT 0,
    total_quotes INT DEFAULT 0,
    total_spend DECIMAL(18,2) DEFAULT 0,

    tags VARCHAR(500) NULL,
    notes TEXT NULL,

    created_date DATETIME DEFAULT CURRENT_TIMESTAMP,
    modified_date DATETIME DEFAULT CURRENT_TIMESTAMP
        ON UPDATE CURRENT_TIMESTAMP,

    PRIMARY KEY (id),

    UNIQUE KEY uk_wa_id (wa_id),
    KEY idx_cellphone (cellphone),
    KEY idx_customer_code (customer_code),
    KEY idx_last_contact (last_contact_date),
    KEY idx_marketing (marketing_opt_in)
);",
@"CREATE TABLE tblwhatsappmessages
(
    id BIGINT NOT NULL AUTO_INCREMENT,

    contact_id BIGINT NOT NULL,

    whatsapp_message_id VARCHAR(150) NULL,
    conversation_id VARCHAR(150) NULL,
    ticket_id VARCHAR(150) NULL,

    message_type VARCHAR(50) NULL,
    message_text TEXT NULL,

    direction VARCHAR(20) NOT NULL,
    is_owner BOOLEAN DEFAULT FALSE,

    event_type VARCHAR(50) NULL,
    status VARCHAR(50) NULL,

    operator_email VARCHAR(150) NULL,
    operator_name VARCHAR(150) NULL,

    source_type VARCHAR(50) NULL,

    message_date DATETIME NULL,
    created_date DATETIME DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (id),

    KEY idx_contact (contact_id),
    KEY idx_conversation (conversation_id),
    KEY idx_message_id (whatsapp_message_id),
    KEY idx_message_date (message_date)
);",
@"ALTER TABLE tblwhatsapporders
ADD COLUMN contact_id BIGINT NULL,
ADD COLUMN quote_number VARCHAR(50) NULL,
ADD COLUMN invoice_number VARCHAR(50) NULL,
ADD COLUMN order_status VARCHAR(30) DEFAULT 'PENDING',
ADD COLUMN total_amount DECIMAL(18,2) DEFAULT 0,
ADD COLUMN currency VARCHAR(10) DEFAULT 'ZAR',
ADD COLUMN order_date DATETIME DEFAULT CURRENT_TIMESTAMP,
ADD COLUMN followup_date DATETIME NULL,
ADD COLUMN followup_status VARCHAR(30) NULL,
ADD COLUMN salesperson VARCHAR(50) NULL;",
@"ALTER TABLE tblwhatsappcontacts
ADD COLUMN last_quote_date DATETIME NULL;",
@"DROP VIEW IF EXISTS vw_stock_aging;
    CREATE VIEW vw_stock_aging AS
        SELECT
    m.store_code AS StoreCode,
    m.item_code AS ItemCode,
    COALESCE(m.cost_this_13, 0) AS CostPrice,
    m.last_sale_date AS LastSaleDate,
    m.last_purchase_date AS LastPurchDate,
        (
            COALESCE(m.opening_qty, 0)
            + COALESCE(m.qty_buy_this_01, 0)
            + COALESCE(m.qty_buy_this_02, 0)
            + COALESCE(m.qty_buy_this_03, 0)
            + COALESCE(m.qty_buy_this_04, 0)
            + COALESCE(m.qty_buy_this_05, 0)
            + COALESCE(m.qty_buy_this_06, 0)
            + COALESCE(m.qty_buy_this_07, 0)
            + COALESCE(m.qty_buy_this_08, 0)
            + COALESCE(m.qty_buy_this_09, 0)
            + COALESCE(m.qty_buy_this_10, 0)
            + COALESCE(m.qty_buy_this_11, 0)
            + COALESCE(m.qty_buy_this_12, 0)
            + COALESCE(m.qty_buy_this_13, 0)

            + COALESCE(m.qty_adjust_this_01, 0)
            + COALESCE(m.qty_adjust_this_02, 0)
            + COALESCE(m.qty_adjust_this_03, 0)
            + COALESCE(m.qty_adjust_this_04, 0)
            + COALESCE(m.qty_adjust_this_05, 0)
            + COALESCE(m.qty_adjust_this_06, 0)
            + COALESCE(m.qty_adjust_this_07, 0)
            + COALESCE(m.qty_adjust_this_08, 0)
            + COALESCE(m.qty_adjust_this_09, 0)
            + COALESCE(m.qty_adjust_this_10, 0)
            + COALESCE(m.qty_adjust_this_11, 0)
            + COALESCE(m.qty_adjust_this_12, 0)
            + COALESCE(m.qty_adjust_this_13, 0)

            + COALESCE(m.qty_buy_last, 0)
            + COALESCE(m.qty_adjust_last, 0)

            - COALESCE(m.qty_sell_this_01, 0)
            - COALESCE(m.qty_sell_this_02, 0)
            - COALESCE(m.qty_sell_this_03, 0)
            - COALESCE(m.qty_sell_this_04, 0)
            - COALESCE(m.qty_sell_this_05, 0)
            - COALESCE(m.qty_sell_this_06, 0)
            - COALESCE(m.qty_sell_this_07, 0)
            - COALESCE(m.qty_sell_this_08, 0)
            - COALESCE(m.qty_sell_this_09, 0)
            - COALESCE(m.qty_sell_this_10, 0)
            - COALESCE(m.qty_sell_this_11, 0)
            - COALESCE(m.qty_sell_this_12, 0)
            - COALESCE(m.qty_sell_this_13, 0)

            - COALESCE(m.qty_sell_last, 0)
    ) AS QtyOnHand,

        (
            (
                COALESCE(m.opening_qty, 0)

                + COALESCE(m.qty_buy_this_01, 0)
                + COALESCE(m.qty_buy_this_02, 0)
                + COALESCE(m.qty_buy_this_03, 0)
                + COALESCE(m.qty_buy_this_04, 0)
                + COALESCE(m.qty_buy_this_05, 0)
                + COALESCE(m.qty_buy_this_06, 0)
                + COALESCE(m.qty_buy_this_07, 0)
                + COALESCE(m.qty_buy_this_08, 0)
                + COALESCE(m.qty_buy_this_09, 0)
                + COALESCE(m.qty_buy_this_10, 0)
                + COALESCE(m.qty_buy_this_11, 0)
                + COALESCE(m.qty_buy_this_12, 0)
                + COALESCE(m.qty_buy_this_13, 0)

                + COALESCE(m.qty_adjust_this_01, 0)
                + COALESCE(m.qty_adjust_this_02, 0)
                + COALESCE(m.qty_adjust_this_03, 0)
                + COALESCE(m.qty_adjust_this_04, 0)
                + COALESCE(m.qty_adjust_this_05, 0)
                + COALESCE(m.qty_adjust_this_06, 0)
                + COALESCE(m.qty_adjust_this_07, 0)
                + COALESCE(m.qty_adjust_this_08, 0)
                + COALESCE(m.qty_adjust_this_09, 0)
                + COALESCE(m.qty_adjust_this_10, 0)
                + COALESCE(m.qty_adjust_this_11, 0)
                + COALESCE(m.qty_adjust_this_12, 0)
                + COALESCE(m.qty_adjust_this_13, 0)

                + COALESCE(m.qty_buy_last, 0)
                + COALESCE(m.qty_adjust_last, 0)

                - COALESCE(m.qty_sell_this_01, 0)
                - COALESCE(m.qty_sell_this_02, 0)
                - COALESCE(m.qty_sell_this_03, 0)
                - COALESCE(m.qty_sell_this_04, 0)
                - COALESCE(m.qty_sell_this_05, 0)
                - COALESCE(m.qty_sell_this_06, 0)
                - COALESCE(m.qty_sell_this_07, 0)
                - COALESCE(m.qty_sell_this_08, 0)
                - COALESCE(m.qty_sell_this_09, 0)
                - COALESCE(m.qty_sell_this_10, 0)
                - COALESCE(m.qty_sell_this_11, 0)
                - COALESCE(m.qty_sell_this_12, 0)
                - COALESCE(m.qty_sell_this_13, 0)

                - COALESCE(m.qty_sell_last, 0)
            )
            * COALESCE(
                m.cost_this_13,
                0
            )
    ) AS InventoryValue,

    CASE
        WHEN m.last_sale_date IS NULL
            THEN 9999
        ELSE DATEDIFF(
            CURDATE(),
            DATE(m.last_sale_date)
        )
    END AS DaysSinceLastSale,

    CASE
        WHEN m.last_purchase_date IS NULL
            THEN 9999
        ELSE DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        )
    END AS DaysSinceLastPurch,

    CASE
        WHEN m.last_purchase_date IS NULL
            THEN '180+'
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 30
            THEN '0-30'
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 60
            THEN '31-60'
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 90
            THEN '61-90'
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 180
            THEN '91-180'
        ELSE '180+'
    END AS AgeBucket,

        (
            (
                COALESCE(m.opening_qty, 0)

                + COALESCE(m.qty_buy_this_01, 0)
                + COALESCE(m.qty_buy_this_02, 0)
                + COALESCE(m.qty_buy_this_03, 0)
                + COALESCE(m.qty_buy_this_04, 0)
                + COALESCE(m.qty_buy_this_05, 0)
                + COALESCE(m.qty_buy_this_06, 0)
                + COALESCE(m.qty_buy_this_07, 0)
                + COALESCE(m.qty_buy_this_08, 0)
                + COALESCE(m.qty_buy_this_09, 0)
                + COALESCE(m.qty_buy_this_10, 0)
                + COALESCE(m.qty_buy_this_11, 0)
                + COALESCE(m.qty_buy_this_12, 0)
                + COALESCE(m.qty_buy_this_13, 0)

                + COALESCE(m.qty_adjust_this_01, 0)
                + COALESCE(m.qty_adjust_this_02, 0)
                + COALESCE(m.qty_adjust_this_03, 0)
                + COALESCE(m.qty_adjust_this_04, 0)
                + COALESCE(m.qty_adjust_this_05, 0)
                + COALESCE(m.qty_adjust_this_06, 0)
                + COALESCE(m.qty_adjust_this_07, 0)
                + COALESCE(m.qty_adjust_this_08, 0)
                + COALESCE(m.qty_adjust_this_09, 0)
                + COALESCE(m.qty_adjust_this_10, 0)
                + COALESCE(m.qty_adjust_this_11, 0)
                + COALESCE(m.qty_adjust_this_12, 0)
                + COALESCE(m.qty_adjust_this_13, 0)

                + COALESCE(m.qty_buy_last, 0)
                + COALESCE(m.qty_adjust_last, 0)
                
                - COALESCE(m.qty_sell_this_01, 0)
                - COALESCE(m.qty_sell_this_02, 0)
                - COALESCE(m.qty_sell_this_03, 0)
                - COALESCE(m.qty_sell_this_04, 0)
                - COALESCE(m.qty_sell_this_05, 0)
                - COALESCE(m.qty_sell_this_06, 0)
                - COALESCE(m.qty_sell_this_07, 0)
                - COALESCE(m.qty_sell_this_08, 0)
                - COALESCE(m.qty_sell_this_09, 0)
                - COALESCE(m.qty_sell_this_10, 0)
                - COALESCE(m.qty_sell_this_11, 0)
                - COALESCE(m.qty_sell_this_12, 0)
                - COALESCE(m.qty_sell_this_13, 0)
                - COALESCE(m.qty_sell_last, 0)
            )
            * COALESCE(
                m.cost_this_13,
                0
            )
    ) AS AgeValue
FROM
    tblmultistoretrn m
ORDER BY
    CASE
        WHEN m.last_purchase_date IS NULL
            THEN 5
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 30
            THEN 1
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 60
            THEN 2
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 90
            THEN 3
        WHEN DATEDIFF(
            CURDATE(),
            DATE(m.last_purchase_date)
        ) <= 180
            THEN 4
        ELSE 5
    END,
    m.item_code;",
@"CREATE TABLE `tbltillimages` (
  `id` int NOT NULL AUTO_INCREMENT,
  `LegendAd` LONGBLOB,
  `Logo` LONGBLOB,
  `LegendQR` LONGBLOB,
  `store` varchar(45) DEFAULT '001',
  `t1` tinyint DEFAULT '0',
  `t2` tinyint DEFAULT '0',
  `t3` tinyint DEFAULT '0',
  `t4` tinyint DEFAULT '0',
  `t5` tinyint DEFAULT '0',
  `t6` tinyint DEFAULT '0',
  `t7` tinyint DEFAULT '0',
  `t8` tinyint DEFAULT '0',
  `t9` tinyint DEFAULT '0',
  `t10` tinyint DEFAULT '0',
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
",@"ALTER TABLE `tbltillimages` 
ADD COLUMN `terms` VARCHAR(5000) NULL AFTER `t10`,
ADD COLUMN `headoffice` VARCHAR(5000) NULL AFTER `terms`;",
@"ALTER TABLE `tbltillimages` 
ADD COLUMN `branchname` VARCHAR(450) NULL DEFAULT '' AFTER `headoffice`;",
@"ALTER TABLE `tbltwilioparameters` ADD COLUMN `clientIdUrl` VARCHAR(1000) NULL DEFAULT 'https://live-mt-server.wati.io/XXXXXXX';",
@"ALTER TABLE `tbljournals` ADD COLUMN `deliveryFee` DECIMAL(60,3) NULL DEFAULT 0.000;",
@"ALTER TABLE `tbljournals` ADD COLUMN `costIncrease` DECIMAL(60,3) NULL DEFAULT '0.000';",
@"ALTER TABLE `tblcustomers` ADD COLUMN `bitconnectReferralCode` VARCHAR(100) NULL DEFAULT '' AFTER `loyaltyID`;",
@"ALTER TABLE `tblhrsetup`                     
                    ADD COLUMN `nhima_from` VARCHAR(45) NULL DEFAULT '' AFTER `unpaid_leave_dc`, 
                    ADD COLUMN `nhima_to` VARCHAR(45) NULL DEFAULT '' AFTER `nhima_from`, 
                    ADD COLUMN `nhima_dc` VARCHAR(45) NULL DEFAULT '' AFTER `nhima_to`, 
                    ADD COLUMN `napsa_from` VARCHAR(45) NULL DEFAULT '' AFTER `nhima_dc`, 
                    ADD COLUMN `napsa_to` VARCHAR(45) NULL DEFAULT '' AFTER `napsa_from`, 
                    ADD COLUMN `napsa_dc` VARCHAR(45) NULL DEFAULT '' AFTER `napsa_to`",
@"ALTER TABLE `tblhrtotals` 
ADD COLUMN `inss` DECIMAL(19,2) NULL DEFAULT 0,
ADD COLUMN `nps` DECIMAL(19,2) NULL DEFAULT 0,
ADD COLUMN `ssc` DECIMAL(19,2) NULL DEFAULT 0,
ADD COLUMN `nssf` DECIMAL(19,2) NULL DEFAULT 0,
ADD COLUMN `onem` DECIMAL(19,2) NULL DEFAULT 0;
",
@"ALTER TABLE `tblhrsetup` 
ADD COLUMN `inss_from` VARCHAR(45) NULL DEFAULT '' AFTER `napsa_dc`,
ADD COLUMN `inss_to` VARCHAR(45) NULL DEFAULT '' AFTER `inss_from`,
ADD COLUMN `inss_dc` VARCHAR(45) NULL DEFAULT '' AFTER `inss_to`,
ADD COLUMN `nps_from` VARCHAR(45) NULL DEFAULT '' AFTER `inss_dc`,
ADD COLUMN `nps_to` VARCHAR(45) NULL DEFAULT '' AFTER `nps_from`,
ADD COLUMN `nps_dc` VARCHAR(45) NULL DEFAULT '' AFTER `nps_to`,
ADD COLUMN `ssc_from` VARCHAR(45) NULL DEFAULT '' AFTER `nps_dc`,
ADD COLUMN `ssc_to` VARCHAR(45) NULL DEFAULT '' AFTER `ssc_from`,
ADD COLUMN `ssc_dc` VARCHAR(45) NULL DEFAULT '' AFTER `ssc_to`,
ADD COLUMN `nssf_from` VARCHAR(45) NULL DEFAULT '' AFTER `ssc_dc`,
ADD COLUMN `nssf_to` VARCHAR(45) NULL DEFAULT '' AFTER `nssf_from`,
ADD COLUMN `nssf_dc` VARCHAR(45) NULL DEFAULT '' AFTER `nssf_to`,
ADD COLUMN `onem_from` VARCHAR(45) NULL DEFAULT '' AFTER `nssf_dc`,
ADD COLUMN `onem_to` VARCHAR(45) NULL DEFAULT '' AFTER `onem_from`,
ADD COLUMN `onem_dc` VARCHAR(45) NULL DEFAULT '' AFTER `onem_to`,
CHANGE COLUMN `commission_from` `commission_from` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `commission_to` `commission_to` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `commission_dc` `commission_dc` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `overtime_from` `overtime_from` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `overtime_to` `overtime_to` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `overtime_dc` `overtime_dc` VARCHAR(45) NULL DEFAULT '' ,
CHANGE COLUMN `other_allowances_from` `other_allowances_from` VARCHAR(45) NULL DEFAULT ''",
@"ALTER TABLE `tblgroups` ADD COLUMN `ibt_delivery` VARCHAR(9) NULL DEFAULT '2955010';",
@"ALTER TABLE `tblusers` ADD COLUMN `cellphone` VARCHAR(20) NULL DEFAULT '';",
@"CREATE OR REPLACE VIEW vw_sales_item_summary AS

SELECT 
    l.store AS StoreCode,

    CONCAT(
        '(',
        l.store,
        ') ',
        COALESCE(
            m.alias,
            m.Description
        )
    ) AS StoreName,

    l.item_code AS ItemCode,

    MAX(l.description) AS ItemDescription,

    SUM(l.quantity) AS ItemQty,

    SUM(l.tax) AS ItemTax,

    SUM(l.incl_price) AS InclPrice,

    SUM(l.excl_price) AS ExclPrice,

    SUM(
        l.incl_line_total - l.tax
    ) AS TotalExclusive,

    SUM(
        l.incl_line_total
    ) AS TotalInclusive,

    MAX(l.cost_price) AS CostPrice,

    SUM(
        l.cost_price * l.quantity
    ) AS TotalCost,

    ROUND(
        SUM(
            l.incl_line_total - l.tax
        )
        -
        SUM(
            l.cost_price * l.quantity
        ),
        2
    ) AS GrossProfit,

    ROUND(
        CASE 
            WHEN
                SUM(
                    l.incl_line_total - l.tax
                ) <> 0
            THEN
                (
                    (
                        SUM(
                            l.incl_line_total - l.tax
                        )
                        -
                        SUM(
                            l.cost_price * l.quantity
                        )
                    )
                    /
                    SUM(
                        l.incl_line_total - l.tax
                    )
                ) * 100
            ELSE 0
        END,
        2
    ) AS GPPercent,

    MAX(l.category) AS ItemCategory,

    MAX(l.sale_date) AS SaleDate,

    CASE 
        WHEN MAX(l.type) = 'I'
            THEN 'Inventory'
        ELSE ''
    END AS ItemType,

    c.Category AS CustomerCategory,

    MAX(l.customer) AS CustomerCode,

    MAX(c.Description) AS CustomerName

FROM tblsaleslines AS l

INNER JOIN tblcustomers AS c
    ON l.customer = c.Code
    AND l.store = c.Store

INNER JOIN tblmultistore AS m
    ON l.store = m.code

WHERE

    l.sale_date >=
        MAKEDATE(
            YEAR(CURDATE()),
            1
        )

    AND l.sale_date <
        CURDATE() + INTERVAL 1 DAY

    AND l.doc_type IN (1, 2)

    AND l.type = 'I'

    AND EXISTS (
        SELECT 1

        FROM tblreportcustomercategory AS rc

        WHERE rc.code = c.Category
    )

GROUP BY
    l.store,
    l.item_code,
    c.Category;",
@"ALTER TABLE `tblusers` ADD COLUMN `cellphone` VARCHAR(20) NULL DEFAULT '';",
@"CREATE TABLE IF NOT EXISTS `tblorolapprovals` (
  `uid` bigint NOT NULL AUTO_INCREMENT,
  `loro_uid` bigint NULL,
  `approval_reference` varchar(50) NULL,
  `title` varchar(255) NULL,
  `type` varchar(80) NULL,
  `status` varchar(30) NULL,
  `priority` varchar(20) NULL,
  `amount` decimal(18,2) NULL,
  `currency` varchar(10) NULL,
  `entity_type` varchar(100) NULL,
  `entity_id` varchar(100) NULL,
  `requester_name` varchar(200) NULL,
  `requester_email` varchar(200) NULL,
  `approver_name` varchar(200) NULL,
  `approver_email` varchar(200) NULL,
  `deadline` datetime NULL,
  `payload_json` longtext NULL,
  `created_at` datetime DEFAULT CURRENT_TIMESTAMP,
  `updated_at` datetime DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`uid`),
  UNIQUE KEY `uq_loro_uid` (`loro_uid`)
) ENGINE=InnoDB;",
@"ALTER TABLE `tblorolapprovals` ADD COLUMN `transaction_id` varchar(100) NULL AFTER `approval_reference`;",
@"CREATE TABLE IF NOT EXISTS `tblorolapproval_webhooks` (
  `uid` bigint NOT NULL AUTO_INCREMENT,
  `company` varchar(50) NOT NULL,
  `loro_subscription_uid` bigint NULL,
  `organisation_ref` varchar(100) NULL,
  `url` varchar(500) NOT NULL,
  `events` varchar(200) NULL,
  `secret` varchar(255) NULL,
  `is_active` tinyint(1) DEFAULT 1,
  `last_delivered_at` datetime NULL,
  `last_error` varchar(500) NULL,
  `created_at` datetime DEFAULT CURRENT_TIMESTAMP,
  `updated_at` datetime DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`uid`)
) ENGINE=InnoDB;",
@"ALTER TABLE `tblusers` ADD COLUMN `loro_username` VARCHAR(100) NULL DEFAULT '' AFTER `email`, ADD COLUMN `loro_password` VARCHAR(500) NULL DEFAULT '' AFTER `loro_username`;",
@"ALTER TABLE `tblparameters2` ADD COLUMN `loro_org_id` VARCHAR(128) NULL DEFAULT '' AFTER `user_smart_invoice`;",
@"ALTER TABLE `tblcrm_auth` ADD COLUMN `loro_client_cookie` TEXT NULL AFTER `expiry`, ADD COLUMN `loro_session_id` VARCHAR(100) NULL DEFAULT '' AFTER `loro_client_cookie`, ADD COLUMN `loro_clerk_user_id` VARCHAR(100) NULL DEFAULT '' AFTER `loro_session_id`, ADD COLUMN `loro_org_ref` VARCHAR(128) NULL DEFAULT '' AFTER `loro_clerk_user_id`;",
@"ALTER TABLE `tblhrsetup` 
ADD COLUMN `grocery_to` VARCHAR(45) NULL DEFAULT '' AFTER `onem_dc`,
ADD COLUMN `grocery_from` VARCHAR(45) NULL DEFAULT '' AFTER `grocery_to`,
ADD COLUMN `grocery_dc` VARCHAR(45) NULL DEFAULT '' AFTER `grocery_from`;
",
@"CREATE TABLE IF NOT EXISTS `tbl_accounting_firm` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `firm_name` VARCHAR(200) NOT NULL,
    `address_line1` VARCHAR(200),
    `address_line2` VARCHAR(200),
    `city` VARCHAR(100),
    `postal_code` VARCHAR(20),
    `country` VARCHAR(100),
    `tax_registration_number` VARCHAR(50),
    `vat_number` VARCHAR(50),
    `website` VARCHAR(200),
    `phone` VARCHAR(30),
    `email` VARCHAR(100),
    `engagement_start_date` DATE,
    `engagement_end_date` DATE,
    `is_active` BOOLEAN DEFAULT TRUE,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_accountant_profile` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `accounting_firm_id` INT NOT NULL,
    `full_name` VARCHAR(150) NOT NULL,
    `position` VARCHAR(100),
    `mobile` VARCHAR(30),
    `whatsapp` VARCHAR(30),
    `email` VARCHAR(100),
    `specialization` VARCHAR(200),
    `is_primary_contact` BOOLEAN DEFAULT FALSE,
    `is_active` BOOLEAN DEFAULT TRUE,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`accounting_firm_id`) REFERENCES `tbl_accounting_firm`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_country_control_centre` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_code` VARCHAR(10) NOT NULL,
    `country_name` VARCHAR(100) NOT NULL,
    `company_name` VARCHAR(150) NOT NULL,
    `accounting_firm_id` INT,
    `responsible_accountant_id` INT,
    `internal_responsible` VARCHAR(100),
    `country_director` VARCHAR(100),
    `vat_rate` DECIMAL(5,2) DEFAULT 0,
    `vat_status` ENUM('active','inactive','na') DEFAULT 'na',
    `payroll_status` ENUM('green','yellow','red') DEFAULT 'green',
    `tax_clearance_status` ENUM('green','yellow','red') DEFAULT 'green',
    `next_deadline` DATE,
    `overall_status` ENUM('green','yellow','red') DEFAULT 'green',
    `notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`accounting_firm_id`) REFERENCES `tbl_accounting_firm`(`id`),
    FOREIGN KEY (`responsible_accountant_id`) REFERENCES `tbl_accountant_profile`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_compliance_scope` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `accounting_firm_id` INT NOT NULL,
    `service_type` ENUM('bookkeeping','vat','payroll','paye','corporate_tax','annual_financial_statements','statutory_returns','company_secretarial','audit_coordination') NOT NULL,
    `is_included` BOOLEAN DEFAULT TRUE,
    `monthly_fee` DECIMAL(15,2) DEFAULT 0,
    `notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`),
    FOREIGN KEY (`accounting_firm_id`) REFERENCES `tbl_accounting_firm`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_commercial_terms` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `accounting_firm_id` INT NOT NULL,
    `monthly_fee` DECIMAL(15,2) DEFAULT 0,
    `additional_charges` DECIMAL(15,2) DEFAULT 0,
    `contract_reference` VARCHAR(100),
    `engagement_letter_path` VARCHAR(500),
    `payment_terms` VARCHAR(100),
    `payment_frequency` ENUM('monthly','quarterly','annually') DEFAULT 'monthly',
    `contract_start_date` DATE,
    `contract_end_date` DATE,
    `auto_renew` BOOLEAN DEFAULT TRUE,
    `notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`),
    FOREIGN KEY (`accounting_firm_id`) REFERENCES `tbl_accounting_firm`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_compliance_deadlines` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `deadline_type` ENUM('vat_submission','payroll_paye','social_security','provisional_tax','corporate_tax','annual_return','financial_statements') NOT NULL,
    `due_day_of_month` INT,
    `due_date` DATE,
    `frequency` ENUM('monthly','quarterly','annually') DEFAULT 'monthly',
    `is_active` BOOLEAN DEFAULT TRUE,
    `last_filed_date` DATE,
    `last_filed_status` ENUM('on_time','late','not_filed') DEFAULT 'not_filed',
    `next_due_date` DATE,
    `notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_accountant_performance` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `accounting_firm_id` INT NOT NULL,
    `period_year` INT NOT NULL,
    `period_month` INT NOT NULL,
    `returns_submitted_on_time` DECIMAL(5,2) DEFAULT 0,
    `total_returns_due` INT DEFAULT 0,
    `total_returns_submitted` INT DEFAULT 0,
    `late_filings` INT DEFAULT 0,
    `penalties_incurred` DECIMAL(15,2) DEFAULT 0,
    `outstanding_queries` INT DEFAULT 0,
    `documents_requested_from_bitgroup` INT DEFAULT 0,
    `documents_provided` INT DEFAULT 0,
    `last_meeting_date` DATE,
    `next_action_item` VARCHAR(500),
    `next_action_date` DATE,
    `performance_rating` ENUM('excellent','good','needs_improvement','poor') DEFAULT 'good',
    `notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`),
    FOREIGN KEY (`accounting_firm_id`) REFERENCES `tbl_accounting_firm`(`id`),
    UNIQUE KEY unique_period (`country_control_id`, `accounting_firm_id`, `period_year`, `period_month`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_escalation_path` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `responsibility_type` ENUM('external_accountant','internal_finance_owner','country_director') NOT NULL,
    `person_name` VARCHAR(150) NOT NULL,
    `position` VARCHAR(100),
    `mobile` VARCHAR(30),
    `whatsapp` VARCHAR(30),
    `email` VARCHAR(100),
    `escalation_order` INT NOT NULL DEFAULT 1,
    `is_active` BOOLEAN DEFAULT TRUE,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"CREATE TABLE IF NOT EXISTS `tbl_compliance_alerts` (
    `id` INT AUTO_INCREMENT PRIMARY KEY,
    `country_control_id` INT NOT NULL,
    `deadline_id` INT,
    `alert_type` ENUM('deadline_approaching','deadline_overdue','performance_issue','escalation_required') NOT NULL,
    `alert_message` VARCHAR(500),
    `severity` ENUM('info','warning','critical') DEFAULT 'warning',
    `is_read` BOOLEAN DEFAULT FALSE,
    `is_resolved` BOOLEAN DEFAULT FALSE,
    `assigned_to` VARCHAR(150),
    `resolved_by` VARCHAR(150),
    `resolved_at` DATETIME,
    `resolution_notes` TEXT,
    `created_at` DATETIME DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    FOREIGN KEY (`country_control_id`) REFERENCES `tbl_country_control_centre`(`id`),
    FOREIGN KEY (`deadline_id`) REFERENCES `tbl_compliance_deadlines`(`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
@"ALTER TABLE `tblhrtotals` 
ADD COLUMN `grocery_allowance` DECIMAL(19,2) NULL DEFAULT 0.00 AFTER `onem`;
",
@"ALTER TABLE `tblhrtotals` 
ADD COLUMN `pbr` DECIMAL(19,2) NULL DEFAULT 0.00 AFTER `grocery_allowance`;
",
@"ALTER TABLE `tblhrsetup` 
ADD COLUMN `pbr_from` VARCHAR(45) NULL DEFAULT '' AFTER `grocery_dc`, 
ADD COLUMN `pbr_to` VARCHAR(45) NULL DEFAULT '' AFTER `pbr_from`, 
ADD COLUMN `pbr_dc` VARCHAR(45) NULL DEFAULT '' AFTER `pbr_to`;",
@"CREATE OR REPLACE VIEW view_sales_customer_procurement AS
    SELECT 
        s.customer AS CustomerCode,
        c.Description AS CustomerName,
        s.doc_number AS DocNumber,
        s.doc_type AS DocType,
        s.doc_desc AS DocDescription,
        s.sale_date AS SaleDate,
        concat(monthname(s.sale_date), '-', year(s.sale_date)) AS MonthYear,
        s.sale_time AS SaleTime,
        s.total_incl AS TotalIncl,
        ROUND(s.total_incl - s.total_tax, 2) AS TotalExcl,
        s.total_tax AS TotalTax,
        s.sales_code AS SalesCode,
        m.Description AS SalesName
    FROM tblsalesheader s
    JOIN tblcustomers c 
        ON s.customer = c.Code
        AND s.Store = c.Store
    JOIN tblsalesman m 
        ON s.sales_code = m.Code
    WHERE s.doc_type IN (1, 2);",
@"CREATE INDEX idx_sales_customer_store_date
ON tblsalesheader(customer, Store, sale_date);",
@"CREATE INDEX idx_sales_doctype_customer_store
ON tblsalesheader(doc_type, customer, Store);",
@"CREATE TABLE `tblstorerevenuetargets` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `code` VARCHAR(4) NULL,
  `period_01` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_02` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_03` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_04` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_05` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_06` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_07` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_08` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_09` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_10` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_11` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_12` DECIMAL(60,3) NULL DEFAULT 0.000,
  `period_13` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_01` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_02` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_03` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_04` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_05` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_06` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_07` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_08` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_09` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_10` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_11` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_12` DECIMAL(60,3) NULL DEFAULT 0.000,
  `next_period_13` DECIMAL(60,3) NULL DEFAULT 0.000,
  PRIMARY KEY (`ID`));",
@"ALTER TABLE `tblusergroups` 
ADD COLUMN `ERPFinancialDash` INT NULL DEFAULT 0;",
@"ALTER TABLE `tblparameters2` 
ADD COLUMN `printIBTSupportingDoc` INT NULL DEFAULT 0;",
@"ALTER TABLE `tblparameters2` 
ADD COLUMN `mainStore` VARCHAR(3) NULL DEFAULT '001' AFTER `printIBTSupportingDoc`,
ADD COLUMN `useMainStoreCost` INT NULL DEFAULT 0 AFTER `mainStore`;",
@"ALTER TABLE `tblcompanies` ADD COLUMN `updateExchangeRate` INT NULL DEFAULT 0;",
@"CREATE TABLE `tblcontaineritems` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `number` VARCHAR(100) NULL,
  `container` VARCHAR(200) NULL,
  `user` VARCHAR(50) NULL,
  `item_code` VARCHAR(50) NULL,
  `item_qty` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `item_length` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `item_width` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `item_height` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `cost_price` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `date` DATE NULL,
  `time` TIME NULL,
  `status` INT NULL DEFAULT 0,
  PRIMARY KEY (`ID`));",
@"CREATE TABLE `tblcontainerheaders` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `number` VARCHAR(100) NULL,
  `container` VARCHAR(100) NULL,
  `supplier` VARCHAR(100) NULL,
  `origin_port` VARCHAR(300) NULL,
  `destin_port` VARCHAR(300) NULL,
  `expected_date` DATE NULL,
  `total_product_cost` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `total_shipping_cost` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `insurance_cost` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `other_charges` DECIMAL(60,4) NULL DEFAULT 0.0000,
  `user` VARCHAR(50) NULL,
  `status` INT NULL,
  PRIMARY KEY (`ID`));",
@"CREATE TABLE `tblportdestination` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `description` VARCHAR(500) NULL,
  PRIMARY KEY (`ID`));",
@"INSERT INTO `tblportdestination` (`description`)
SELECT ports.description
FROM (
    SELECT 'Port of Durban, South Africa' AS description
    UNION ALL
    SELECT 'Port of Cape Town, South Africa'
    UNION ALL
    SELECT 'Port of Port Elizabeth (Gqeberha), South Africa'
) AS ports
WHERE NOT EXISTS (
    SELECT 1
    FROM `tblportdestination`
);",
@"CREATE TABLE `tblportorigin` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `supplier` VARCHAR(200) NULL,
  `description` VARCHAR(200) NULL,
  `blocked` INT NULL DEFAULT 0,
  PRIMARY KEY (`ID`));",
@"CREATE TABLE `tblincoterms` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `description` VARCHAR(45) NULL,
  PRIMARY KEY (`ID`));",
@"INSERT INTO `tblincoterms` (`description`)
SELECT ports.description
FROM (
    SELECT 'EXW - Ex Works' AS description
    UNION ALL
    SELECT 'FCA - Free Carrier'
    UNION ALL
    SELECT 'CPT - Carriage Paid To'
    UNION ALL
    SELECT 'CIP - Carriage and Insurance Paid To'
    UNION ALL
    SELECT 'DAP - Delivered At Place'
    UNION ALL
    SELECT 'DPU - Delivered at place Unloaded'
    UNION ALL
    SELECT 'DDP - Delivered Duty Paid'
    UNION ALL
    SELECT 'CFR - Cost and Freight'
    UNION ALL
    SELECT 'FOB - Free On Board'
    UNION ALL
    SELECT 'FAS - Free Alongside Ship'
    UNION ALL
    SELECT 'CIF - Cost, Insurance and Freight'
) AS ports
WHERE NOT EXISTS (
    SELECT 1
    FROM `tblincoterms`
);",
@"ALTER TABLE `tblcontainerheaders` 
ADD COLUMN `incoterms` VARCHAR(500) NULL DEFAULT '';",
@"ALTER TABLE `tblparameters2` 
ADD COLUMN `main_db` VARCHAR(100) NULL;",
@"ALTER TABLE tblforex_history
ADD UNIQUE KEY uq_forex_date_code (forex_date, forex_code);",
@"ALTER TABLE `tblcontaineritems` 
ADD COLUMN `LoadingCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `status`,
ADD COLUMN `TransportCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `LoadingCost`,
ADD COLUMN `CustomsExport` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `TransportCost`,
ADD COLUMN `ExportHandling` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `CustomsExport`,
ADD COLUMN `FreightCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `ExportHandling`,
ADD COLUMN `ImportHandling` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `FreightCost`,
ADD COLUMN `CustomsImport` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `ImportHandling`,
ADD COLUMN `TransportDestination` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `CustomsImport`,
ADD COLUMN `UnloadingCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `TransportDestination`;",
@"ALTER TABLE `tblparameters2` 
ADD COLUMN `questionnaier` INT NULL DEFAULT 0;",

@"ALTER TABLE tblmultistoretrn
DROP INDEX idx_item_store;

ALTER TABLE tblmultistoretrn
ADD UNIQUE INDEX idx_item_store (item_code, store_code);",

@"ALTER TABLE `tblsuppliers` 
ADD COLUMN `containerShow` INT NULL DEFAULT 0;",

@"CREATE TABLE `tblcontainerparameters` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `country` VARCHAR(45) NULL,
  `maxPermittedCargo20ft` DECIMAL(60,2) NULL DEFAULT 28200,
  `maxPermittedCargo40ft` DECIMAL(60,2) NULL DEFAULT 26700,
  `maxPermittedCargo40ftHighCube` DECIMAL(60,2) NULL DEFAULT 26600,
  PRIMARY KEY (`ID`));",

@"INSERT INTO tblcontainerparameters
(
    country,
    maxPermittedCargo20ft,
    maxPermittedCargo40ft,
    maxPermittedCargo40ftHighCube
)
SELECT
    'South Africa',
    28200.00,
    26700.00,
    26600.00
WHERE NOT EXISTS
(
    SELECT 1
    FROM tblcontainerparameters
);",

@"CREATE TABLE `tblaccounttspayable` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `supplier_code` VARCHAR(100) NULL,
  `invoice_number` VARCHAR(100) NULL,
  `reference` VARCHAR(100) NULL,
  `invoice_date` DATE NULL,
  `due_date` DATE NULL,
  `sales_date` DATE NULL,
  `invoice_amount` DECIMAL(60,3) NULL DEFAULT 0.000,
  `admount_paid` DECIMAL(60,3) NULL DEFAULT 0.000,
  `username` VARCHAR(50) NULL,
  PRIMARY KEY (`ID`));",

@"ALTER TABLE `tblcontaineritems` ADD COLUMN `usd_cost_price` DECIMAL(60,4) NULL DEFAULT 0.0000;",

@"ALTER TABLE `tblcontainerheaders` 
ADD COLUMN `deposit_amount` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `incoterms`;",

@"CREATE TABLE `tblcustomercategorysub` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `main_code` VARCHAR(4) NULL DEFAULT '001',
  `code` VARCHAR(4) NULL DEFAULT '001',
  `description` VARCHAR(45) NULL,
  PRIMARY KEY (`ID`));",

@"ALTER TABLE `tblcustomers` ADD COLUMN `subcat` VARCHAR(4) NULL DEFAULT '001';",

@"CREATE TABLE `tblinventorycatsub4th` (
  `ID` INT NOT NULL AUTO_INCREMENT,
  `code` VARCHAR(4) NULL DEFAULT '001',
  `description` VARCHAR(100) NULL DEFAULT '',
  `main_code` VARCHAR(4) NULL DEFAULT '001',
  PRIMARY KEY (`ID`));",

@"ALTER TABLE `tblinventory` 
ADD COLUMN `cate_Four` VARCHAR(4) NULL DEFAULT '001' AFTER `category_last`;",

@"ALTER TABLE `tblaccounttspayable` 
ADD COLUMN `store` VARCHAR(3) NULL DEFAULT '001' AFTER `username`;",

@"ALTER TABLE tblcontainerparameters
ADD COLUMN maxPermittedCargoTruck6m DECIMAL(15,2) NOT NULL DEFAULT 0;",

@"ALTER TABLE `tblcontainerheaders` 
ADD COLUMN `LoadingCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `deposit_amount`,
ADD COLUMN `TransportCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `LoadingCost`,
ADD COLUMN `CustomsExport` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `TransportCost`,
ADD COLUMN `ExportHandling` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `CustomsExport`,
ADD COLUMN `FreightCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `ExportHandling`,
ADD COLUMN `ImportHandling` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `FreightCost`,
ADD COLUMN `CustomsImport` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `ImportHandling`,
ADD COLUMN `TransportDestin` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `CustomsImport`,
ADD COLUMN `UnloadingCost` DECIMAL(60,4) NULL DEFAULT 0.0000 AFTER `TransportDestin`;",

@"CREATE TABLE tblsupplierinvoices
(
    ID BIGINT NOT NULL AUTO_INCREMENT,

    supplier_code VARCHAR(50) NOT NULL,
    store_code VARCHAR(3) NOT NULL DEFAULT '001',
    invoice_number VARCHAR(100) NOT NULL,
    reference VARCHAR(100) NULL,

    invoice_date DATE NULL,
    due_date DATE NULL,

    invoice_file_name VARCHAR(255) NULL,
    invoice_file_type VARCHAR(100) DEFAULT 'application/pdf',
    invoice_file_data LONGBLOB NULL,

    username VARCHAR(100) NULL,
    date_uploaded DATETIME DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (ID),

    INDEX idx_supplier_code (supplier_code),
    INDEX idx_invoice_number (invoice_number),
    INDEX idx_supplier_invoice (supplier_code, invoice_number)
);",

@"ALTER TABLE `tblcontainerheaders` 
ADD COLUMN `prorata` VARCHAR(100) NULL;",

@"ALTER TABLE `tblcontainerheaders` 
ADD COLUMN `exchange_rate` DECIMAL(20,4) NULL DEFAULT 1.0000;",

@"DROP VIEW IF EXISTS view_containers;
CREATE VIEW view_containers AS
SELECT m.CurrencySymbol, c.number, c.container, c.date, c.time, c.status, c.LoadingCost, c.TransportCost, c.CustomsExport, c.ExportHandling, c.FreightCost, c.ImportHandling, c.CustomsImport, c.TransportDestination, c.UnloadingCost, c.usd_cost_price, c.item_code, i.description_1 As item_name, h.supplier, c.item_qty, x.tax_value, round(c.cost_price, 2) As cost_price, round(c.cost_price * c.item_qty, 2) As total_cost, h.exchange_rate
FROM tblcontaineritems c
JOIN tblinventory i 
ON c.item_code=i.item_code
JOIN tblcontainerheaders h 
ON c.number=h.number
JOIN tblsuppliers s 
ON h.supplier=s.Code AND s.Store='001'
JOIN tbltaxtypes x 
ON s.TaxCode=x.tax_code
JOIN tblmultistore m 
ON m.code='001';",

@"CREATE TABLE `tblcontainerdocuments` (
    `ID` BIGINT NOT NULL AUTO_INCREMENT,

    `number` VARCHAR(45) NOT NULL,
    `supplier_code` VARCHAR(45) NULL,

    `document_type` VARCHAR(50) NOT NULL,

    `document_name` VARCHAR(255) NOT NULL,
    `document_type_mime` VARCHAR(100) DEFAULT 'application/pdf',

    `document_data` LONGBLOB NOT NULL,

    `document_date` DATE NULL,
    `amount` DECIMAL(18,2) NULL,
    `reference` VARCHAR(100) NULL,

    `username` VARCHAR(100) NULL,
    `date_uploaded` DATETIME DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (`ID`),

    INDEX `idx_container_number` (`number`),
    INDEX `idx_supplier_code` (`supplier_code`),
    INDEX `idx_document_type` (`document_type`),
    INDEX `idx_container_document` (`number`, `document_type`)

) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;"
            //@"UPDATE `tblparameters` SET `emailsubject` = '12.1.5';"

            };
        }
    }

    public sealed class TestDatabaseConnectionRequestDto
    {
        public string Server { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string? Password { get; set; }
        public int Port { get; set; } = 3306;
    }

    public sealed class CreateCompanyRequestDto
    {
        public string Server { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string? Password { get; set; }
        public int Port { get; set; } = 3306;
        public string DatabaseName { get; set; } = string.Empty;
    }

    public sealed class SetupCompanyRequestDto
    {
        public string Server { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string? Password { get; set; }
        public int Port { get; set; } = 3306;
        public string DatabaseName { get; set; } = string.Empty;
        public string? CompanyName { get; set; }
        public string? Address1 { get; set; }
        public string? Address2 { get; set; }
        public string? Address3 { get; set; }
        public string? Address4 { get; set; }
        public string? Address5 { get; set; }
        public string? Info1 { get; set; }
        public string? Info2 { get; set; }
        public string? Info3 { get; set; }
        public string? Info4 { get; set; }
        public string? Info5 { get; set; }
        public byte[]? Logo { get; set; }
        public string? Username { get; set; }
        public string? PasswordUser { get; set; }
        public DateTime StartDate { get; set; }
        public int PeriodNumber { get; set; } = 12;
        public int? CurrentPeriod { get; set; }
    }

    public sealed class ProgressDto
    {
        public int Step { get; set; }
        public int Total { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Status { get; set; } = "Queued";
        public bool Completed { get; set; }
    }

    public static class CompanyProgressStore
    {
        public static ConcurrentDictionary<string, ProgressDto> Store { get; } =
            new ConcurrentDictionary<string, ProgressDto>(StringComparer.OrdinalIgnoreCase);
    }
}
