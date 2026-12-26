using LegendSystems.API.Authentication;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;

namespace LegendSystems.API.Database
{
    public class DatabaseMigrationService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<DatabaseMigrationService> _logger;

        // Each company database is checked once per API process. A new API
        // deployment resets this cache, so newly deployed migrations are
        // checked the first time each company is accessed.
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> CompanyLocks = new();
        private static readonly ConcurrentDictionary<string, byte> MigratedCompanies = new();

        public DatabaseMigrationService(
            IConfiguration configuration,
            ILogger<DatabaseMigrationService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        // Retained for explicit maintenance calls.
        public async Task RunMigrationsAsync()
        {
            var raw = _configuration.GetConnectionString("DefaultConnection");

            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException("DefaultConnection is missing.");

            var defaultDatabase = new MySqlConnectionStringBuilder(raw).Database;

            if (string.IsNullOrWhiteSpace(defaultDatabase))
                throw new InvalidOperationException(
                    "DefaultConnection must specify a default database.");

            await RunMigrationsAsync(defaultDatabase);
        }

        public Task RunMigrationsAsync(string companyDatabase)
        {
            var connection = ReadDefaultConnection();
            connection.Database = (companyDatabase ?? string.Empty).Trim();
            return RunMigrationsAsync(connection);
        }

        internal async Task RunMigrationsAsync(AssignmentCompany company, CancellationToken ct, CompanyRegistry? registry = null)
        {
            ValidateCompanyDatabase(company.Database);
            if (registry is not { UsesPrimaryAccount: true } || !await registry.IsActiveTargetAsync(company, ct))
                throw new InvalidOperationException("The migration target is not an active registered company.");
            var key = CompanyKey(company.Server, (uint)company.Port, company.Database);
            if (MigratedCompanies.ContainsKey(key))
                return;

            using var scope = _logger.BeginScope("Company {CompanyId} ({CompanyName}), database {Database}",
                company.Id, company.Name, company.Database);
            _logger.LogInformation("Checking migrations for company {CompanyId} ({CompanyName}), database {Database}.",
                company.Id, company.Name, company.Database);

            await RunMigrationsAsync(key, company.Database, () => ResolveCompanyConnection(company), ct);
        }

        internal MySqlConnectionStringBuilder ResolveCompanyConnection(AssignmentCompany company)
        {
            var connection = ReadDefaultConnection();
            if (!MySqlEndpoint.SameHost(connection.Server, company.Server) ||
                connection.Port != company.Port)
                throw new InvalidOperationException("DefaultConnection does not match the assigned company server and port.");

            if (CentralAuthStore.UsesDefaultConnection(_configuration))
            {
                if (connection.Server is not ("127.0.0.1" or "::1" or "localhost") && connection.SslMode != MySqlSslMode.VerifyFull)
                    throw new InvalidOperationException("Remote primary-account migrations require verified TLS.");
            }

            // Keep the configured endpoint and account. The validated assignment
            // selects the schema and MySQL enforces the account's privileges.
            connection.Database = company.Database;
            return connection;
        }

        private MySqlConnectionStringBuilder ReadDefaultConnection()
        {
            var raw = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException("DefaultConnection is missing.");
            return new MySqlConnectionStringBuilder(raw);
        }

        private Task RunMigrationsAsync(MySqlConnectionStringBuilder connectionBuilder)
        {
            ValidateCompanyDatabase(connectionBuilder.Database);
            return RunMigrationsAsync(CompanyKey(connectionBuilder.Server, connectionBuilder.Port,
                connectionBuilder.Database), connectionBuilder.Database, () => connectionBuilder, CancellationToken.None);
        }

        private static void ValidateCompanyDatabase(string database)
        {
            if (!Regex.IsMatch(database, @"\A[A-Za-z0-9_]{1,64}\z") ||
                database.Equals(CentralAuthStore.DatabaseName, StringComparison.OrdinalIgnoreCase) ||
                database.ToLowerInvariant() is "mysql" or "information_schema" or "performance_schema" or "sys")
                throw new InvalidOperationException("A valid company database is required.");
        }

        private static string CompanyKey(string server, uint port, string database) =>
            $"{server.ToLowerInvariant()}:{port}/{database}";

        // Named locks already belong to a single MySQL instance. Using only the
        // schema also serializes clients that use different host aliases.
        internal static string MigrationLockName(string database) =>
            "BO_Mig_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(database.ToLowerInvariant())))[..24];

        private async Task RunMigrationsAsync(string cacheKey, string companyDatabase,
            Func<MySqlConnectionStringBuilder> resolve, CancellationToken ct)
        {
            var companyLock = CompanyLocks.GetOrAdd(
                cacheKey, _ => new SemaphoreSlim(1, 1));

            await companyLock.WaitAsync(ct);

            try
            {
                if (MigratedCompanies.ContainsKey(cacheKey))
                {
                    _logger.LogDebug("Company migrations already checked for {CompanyDatabase}.", companyDatabase);
                    return;
                }

                await using var connection =
                    new MySqlConnection(resolve().ConnectionString);

                await connection.OpenAsync(ct);

                var migrationLockName = MigrationLockName(companyDatabase);

                await using var lockCommand = new MySqlCommand(
                    "SELECT GET_LOCK(@LockName, 30);", connection);
                lockCommand.Parameters.AddWithValue("@LockName", migrationLockName);

                var lockResult = await lockCommand.ExecuteScalarAsync();

                if (Convert.ToInt32(lockResult) != 1)
                {
                    throw new InvalidOperationException(
                        $"Could not acquire the database migration lock for '{companyDatabase}'.");
                }

                try
                {
                    await InitializeProvisionedSchemaAsync(connection);

                    MigratedCompanies.TryAdd(cacheKey, 0);

                    _logger.LogInformation(
                        "Database migrations checked successfully for company database {CompanyDatabase}.",
                        companyDatabase);
                }
                finally
                {
                    await using var releaseCommand = new MySqlCommand(
                        "SELECT RELEASE_LOCK(@LockName);", connection);
                    releaseCommand.Parameters.AddWithValue("@LockName", migrationLockName);
                    await releaseCommand.ExecuteScalarAsync();
                }
            }
            finally
            {
                companyLock.Release();
            }
        }

        public static async Task<bool> TableExistsAsync(
            MySqlConnection connection,
            string tableName)
        {
            const string sql = @"
        SELECT COUNT(*)
        FROM INFORMATION_SCHEMA.TABLES
        WHERE TABLE_SCHEMA = DATABASE()
        AND TABLE_NAME = @TableName;";

            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@TableName", tableName);

            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }

        public static async Task<bool> ColumnExistsAsync(
            MySqlConnection connection,
            string tableName,
            string columnName)
        {
            const string sql = @"
        SELECT COUNT(*)
        FROM INFORMATION_SCHEMA.COLUMNS
        WHERE TABLE_SCHEMA = DATABASE()
        AND TABLE_NAME = @TableName
        AND COLUMN_NAME = @ColumnName;";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@TableName", tableName);
            command.Parameters.AddWithValue("@ColumnName", columnName);

            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }



        internal async Task InitializeProvisionedSchemaAsync(MySqlConnection connection)
        {
            await CreateMigrationHistoryTableAsync(connection);
            await ExecutePendingMigrationsAsync(connection);
            await RepairMissingObjectsAsync(connection);
        }

        private async Task RepairMissingObjectsAsync(MySqlConnection connection)
        {
            const string sql = @"SELECT COUNT(*) FROM INFORMATION_SCHEMA.VIEWS
                WHERE TABLE_SCHEMA = DATABASE()
                AND TABLE_NAME = 'view_customer_print_documents';";
            await using var command = new MySqlCommand(sql, connection);
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) > 0)
                return;

            var migration = new Migrations.V071_CreateCustomerPrintDocumentsView();
            var recorded = await GetMigrationChecksumAsync(connection, migration.Version);
            if (!MigrationChecksum.MatchesCompany(MigrationChecksumContent(migration), recorded))
                throw new InvalidOperationException("Cannot repair customer print view: V071 checksum mismatch.");

            await migration.UpAsync(connection);
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) == 0)
                throw new InvalidOperationException("Customer print view repair did not create the view.");
            _logger.LogInformation("Restored missing customer print view in {Database}.", connection.Database);
        }

        private async Task ExecutePendingMigrationsAsync(
            MySqlConnection connection)
        {
            var migrations = DiscoveredMigrations.Value;
            var history = await ReadMigrationHistoryAsync(connection);
            foreach (var migration in migrations)
            {
                if (history.TryGetValue(migration.Version, out var recorded) &&
                    !string.IsNullOrWhiteSpace(recorded) &&
                    !MigrationChecksum.MatchesCompany(MigrationChecksumContent(migration), recorded))
                {
                    if (await IsVerifiedLegacyV061Async(connection, migration, recorded))
                    {
                        _logger.LogWarning("Accepted verified historical V061 checksum on {Database}; original history retained.", connection.Database);
                        continue;
                    }
                    _logger.LogError("Migration {Version} checksum mismatch on {Database}. Pending migrations were stopped.",
                        migration.Version, connection.Database);
                    throw new InvalidOperationException($"Migration {migration.Version} has a checksum mismatch.");
                }
            }

            var pending = migrations.Where(migration => !history.ContainsKey(migration.Version) &&
                migration is not Migrations.V070_AddLocalUsernameToUserCompanies).ToArray();
            _logger.LogInformation("Database {Database}: {Count} pending migrations ({Versions}).",
                connection.Database, pending.Length, string.Join(", ", pending.Select(migration => migration.Version)));

            foreach (var migration in migrations)
            {
                string checksum = MigrationChecksum.Canonical(MigrationChecksumContent(migration));

                if (history.TryGetValue(migration.Version, out var existingChecksum))
                {
                    // Older migrations may not have checksums yet.
                    // Establish their initial checksum once.
                    if (string.IsNullOrWhiteSpace(existingChecksum))
                    {
                        await UpdateMigrationChecksumAsync(
                            connection, migration.Version, checksum);

                        _logger.LogInformation(
                            "Initial checksum recorded for migration {Version}.",
                            migration.Version);

                        continue;
                    }

                    _logger.LogInformation(
                        "Migration {Version} already applied and checksum verified.",
                        migration.Version);

                    continue;
                }

                // V070 targets the central schema. Central auth V009 owns that
                // column. Retain historical company records and checksums above.
                if (migration is Migrations.V070_AddLocalUsernameToUserCompanies)
                {
                    _logger.LogInformation("Skipping V070 for {Database}; central auth V009 owns the schema change.",
                        connection.Database);
                    continue;
                }

                _logger.LogInformation(
                    "Applying migration {Version}: {Description}",
                    migration.Version,
                    migration.Description);

                try
                {
                    await migration.UpAsync(connection);

                    await RecordMigrationAsync(
                        connection,
                        migration.Version,
                        migration.Description,
                        checksum);

                    _logger.LogInformation(
                        "Migration {Version} applied successfully.",
                        migration.Version);
                }
                catch (Exception ex)
                {
                    _logger.LogError("Migration {Version} failed on {Database}: {ErrorType}, MySQL error {ErrorNumber}.",
                        migration.Version, connection.Database, ex.GetType().Name, (ex as MySqlException)?.Number);

                    throw;
                }
            }
        }


        private static async Task<string?> GetMigrationChecksumAsync(
            MySqlConnection connection,
            string version)
        {
            const string sql = @"
        SELECT checksum
        FROM tblschema_migrations
        WHERE version = @Version
        LIMIT 1;";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@Version", version);

            object? result = await command.ExecuteScalarAsync();

            return result == null || result == DBNull.Value
                ? null
                : Convert.ToString(result);
        }

        private static async Task UpdateMigrationChecksumAsync(
            MySqlConnection connection,
            string version,
            string checksum)
        {
            const string sql = @"
        UPDATE tblschema_migrations
        SET checksum = @Checksum
        WHERE version = @Version;";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@Version", version);
            command.Parameters.AddWithValue("@Checksum", checksum);

            await command.ExecuteNonQueryAsync();
        }




        internal static readonly Lazy<IDatabaseMigration[]> DiscoveredMigrations = new(() =>
        {
            var migrations = typeof(DatabaseMigrationService).Assembly.GetTypes()
                .Where(type => !type.IsAbstract && !type.IsInterface && typeof(IDatabaseMigration).IsAssignableFrom(type))
                .Select(type => (IDatabaseMigration)Activator.CreateInstance(type)!)
                .OrderBy(migration => int.Parse(migration.Version, System.Globalization.CultureInfo.InvariantCulture))
                .ToArray();
            if (migrations.Select(migration => int.Parse(migration.Version,
                    System.Globalization.CultureInfo.InvariantCulture)).Distinct().Count() != migrations.Length)
                throw new InvalidOperationException("Duplicate company migration versions.");
            return migrations;
        });

        private static async Task<Dictionary<string, string?>> ReadMigrationHistoryAsync(MySqlConnection connection)
        {
            var history = new Dictionary<string, string?>(StringComparer.Ordinal);
            await using var command = new MySqlCommand("SELECT version, checksum FROM tblschema_migrations", connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                history.Add(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
            return history;
        }

        private static async Task RecordMigrationAsync(
     MySqlConnection connection,
     string version,
     string description,
     string checksum)
        {
            const string sql = @"
        INSERT INTO tblschema_migrations
            (version, description, checksum)
        VALUES
            (@Version, @Description, @Checksum);";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@Version", version);
            command.Parameters.AddWithValue("@Description", description);
            command.Parameters.AddWithValue("@Checksum", checksum);

            await command.ExecuteNonQueryAsync();
        }

        private static async Task CreateMigrationHistoryTableAsync(
            MySqlConnection connection)
        {
            const string createSql = @"
        CREATE TABLE IF NOT EXISTS tblschema_migrations
        (
            id INT NOT NULL AUTO_INCREMENT,
            version VARCHAR(50) NOT NULL,
            description VARCHAR(255) NOT NULL,
            checksum VARCHAR(64) DEFAULT NULL,
            applied_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY (id),
            UNIQUE KEY uq_schema_migration_version (version)
        ) ENGINE=InnoDB;";

            if (!await TableExistsAsync(connection, "tblschema_migrations"))
            {
                await using var createCommand = new MySqlCommand(createSql, connection);
                await createCommand.ExecuteNonQueryAsync();
            }

            // Support existing migration history tables.
            const string checkSql = @"
        SELECT COUNT(*)
        FROM INFORMATION_SCHEMA.COLUMNS
        WHERE TABLE_SCHEMA = DATABASE()
          AND TABLE_NAME = 'tblschema_migrations'
          AND COLUMN_NAME = 'checksum';";

            await using var checkCommand =
                new MySqlCommand(checkSql, connection);

            int columnExists = Convert.ToInt32(
                await checkCommand.ExecuteScalarAsync());

            if (columnExists == 0)
            {
                const string alterSql = @"
            ALTER TABLE tblschema_migrations
            ADD COLUMN checksum VARCHAR(64) DEFAULT NULL;";

                await using var alterCommand =
                    new MySqlCommand(alterSql, connection);

                await alterCommand.ExecuteNonQueryAsync();
            }
        }


        private static async Task<bool> IsVerifiedLegacyV061Async(
            MySqlConnection connection, IDatabaseMigration migration, string recorded)
        {
            if (migration is not Migrations.V061_AddCategoryFourToInventory || migration.Version != "061")
                return false;

            if (!string.Equals(recorded, "9BCD17B58ADA305433A0FFFF406DC3D0418C9790D510AFD79296A2D7CCE04A64", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(recorded, "85467CBF9CABC4E53FA2D61F321C0B642C4C0B0D389D1079AB187D5A8E7864B2", StringComparison.OrdinalIgnoreCase))
                return false;

            // Accept only the reviewed V061 definition, not future edits.
            const string expectedDescription = "Add fourth category to inventory (safe if already present)";
            if (migration.Description != expectedDescription || migration is not IDatabaseMigrationChecksum definition)
                return false;
            const string expectedContent = @"
VERSION: 061
DESCRIPTION: Add fourth category to inventory (safe if already present).

TABLE:
- tblinventory

COLUMN:
- cate_Four VARCHAR(4) NULL DEFAULT '001'

BEHAVIOUR:
- Check the selected company database for cate_Four.
- Add the column only when it does not already exist.
- Treat MySQL duplicate-column error 1060 as already applied.
- Allow the migration runner to record version 061 after successful completion.
";
            if (!string.Equals(definition.ChecksumContent.Replace("\r\n", "\n").Trim(),
                expectedContent.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal))
                return false;

            const string sql = @"
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE()
                  AND TABLE_NAME = 'tblinventory'
                  AND COLUMN_NAME = 'cate_Four'
                  AND COLUMN_TYPE = 'varchar(4)'
                  AND IS_NULLABLE = 'YES'
                  AND COLUMN_DEFAULT = '001';";
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
        }

        private static string MigrationChecksumContent(
            IDatabaseMigration migration)
        {
            if (migration is not IDatabaseMigrationChecksum checksumMigration)
            {
                throw new InvalidOperationException(
                    $"Migration {migration.Version} does not implement " +
                    $"{nameof(IDatabaseMigrationChecksum)}. " +
                    "Add a stable ChecksumContent definition.");
            }

            if (string.IsNullOrWhiteSpace(checksumMigration.ChecksumContent))
            {
                throw new InvalidOperationException(
                    $"Migration {migration.Version} has an empty ChecksumContent.");
            }

            return
                migration.Version.Trim() + "|" +
                migration.Description.Trim() + "|" +
                checksumMigration.ChecksumContent.Trim();
        }


        public static async Task<bool> IndexExistsAsync(
            MySqlConnection connection,
            string tableName,
            string indexName)
        {
            const string sql = @"
        SELECT COUNT(*)
        FROM INFORMATION_SCHEMA.STATISTICS
        WHERE TABLE_SCHEMA = DATABASE()
        AND TABLE_NAME = @TableName
        AND INDEX_NAME = @IndexName;";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@TableName", tableName);
            command.Parameters.AddWithValue("@IndexName", indexName);

            return Convert.ToInt32(
                await command.ExecuteScalarAsync()) > 0;
        }



        public static async Task<bool> ForeignKeyExistsAsync(
            MySqlConnection connection,
            string tableName,
            string foreignKeyName)
        {
            const string sql = @"
        SELECT COUNT(*)
        FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS
        WHERE CONSTRAINT_SCHEMA = DATABASE()
        AND TABLE_NAME = @TableName
        AND CONSTRAINT_NAME = @ForeignKeyName
        AND CONSTRAINT_TYPE = 'FOREIGN KEY';";

            await using var command = new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@TableName", tableName);
            command.Parameters.AddWithValue("@ForeignKeyName", foreignKeyName);

            return Convert.ToInt32(
                await command.ExecuteScalarAsync()) > 0;
        }



        public static async Task ExecuteSqlAsync(
            MySqlConnection connection,
            string sql)
        {
            await using var command = new MySqlCommand(sql, connection);

            await command.ExecuteNonQueryAsync();
        }





    }
}
