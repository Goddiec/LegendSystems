using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Database;

internal static class CentralAuthMigrationService
{
    private static readonly string[] MigrationFiles =
    [
        "V009__local_username_mapping.sql", "V010__company_licensing.sql",
        "V011__subscription_packages.sql", "V012__module_registry.sql", "V013__bankfeeds_module.sql"
    ];

    internal static async Task VerifyAsync(IConfiguration configuration)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var connection = CentralAuthStore.FromConfiguration(configuration).CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,
            isReadOnly: true, ct);
        await using var marker = new MySqlCommand(
            "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version'", connection, transaction);
        if (Convert.ToString(await marker.ExecuteScalarAsync(ct)) != "13")
            throw new InvalidOperationException("Read-only verification requires an existing V013 central schema.");

        await using var history = new MySqlCommand(
            "SELECT version, checksum FROM tblcentral_schema_migrations WHERE version BETWEEN 9 AND 13 ORDER BY version",
            connection, transaction);
        await using var rows = await history.ExecuteReaderAsync(ct);
        for (int index = 0; index < MigrationFiles.Length; index++)
        {
            int version = index + 9;
            if (!await rows.ReadAsync(ct) || rows.GetInt32(0) != version)
                throw new InvalidOperationException($"Central V{version:000} migration history is missing.");
            using var script = OpenMigration(version);
            using var contents = new StreamReader(script);
            if (!MigrationChecksum.Matches(await contents.ReadToEndAsync(ct), rows.GetString(1)))
                throw new InvalidOperationException($"Central V{version:000} migration checksum mismatch.");
            Console.WriteLine($"Central V{version:000} checksum verified.");
        }
    }

    private static Stream OpenMigration(int version) =>
        typeof(CentralAuthMigrationService).Assembly.GetManifestResourceStream(
            "BackOffice.AuthMigrations." + MigrationFiles[version - 9])
        ?? throw new InvalidOperationException($"Missing embedded central migration V{version:000}.");

    public static async Task RunAsync(IConfiguration configuration, bool useLocalCredentials)
    {
        var store = CentralAuthStore.FromConfiguration(configuration);
        await using var connection = store.CreateConnection();
        var settings = new MySqlConnectionStringBuilder(connection.ConnectionString);
        if (useLocalCredentials && settings.Server != "127.0.0.1" && settings.Server != "::1")
            throw new InvalidOperationException("Local central migrations require loopback.");
        await connection.OpenAsync();
        async Task<object?> Scalar(string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        async Task Execute(string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        if (Convert.ToInt32(await Scalar("SELECT GET_LOCK('BO_CentralAuth_Migrations', 30)")) != 1)
            throw new InvalidOperationException("Could not acquire central migration lock.");
        try
        {
            if (useLocalCredentials && Convert.ToString(await Scalar("SELECT setting_value FROM tblsystemsettings WHERE setting_key='local_testing_fixture'")) != "1")
                throw new InvalidOperationException("Central local fixture marker is missing.");
            var version = Convert.ToString(await Scalar("SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version'"));
            if (version is not ("8" or "9" or "10" or "11" or "12" or "13"))
                throw new InvalidOperationException("Central migration requires an existing V008 to V013 schema. Earlier or partial schemas require reviewed recovery.");
            using var stream = OpenMigration(9);
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync();
            var checksum = MigrationChecksum.Canonical(sql);
            await Execute("""
                CREATE TABLE IF NOT EXISTS tblcentral_schema_migrations (
                    version INT NOT NULL PRIMARY KEY,
                    checksum CHAR(64) NOT NULL,
                    applied_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
                ) ENGINE=InnoDB
                """);
            var previous = Convert.ToString(await Scalar("SELECT checksum FROM tblcentral_schema_migrations WHERE version=9"));
            if (!string.IsNullOrEmpty(previous) && !MigrationChecksum.Matches(sql, previous))
                throw new InvalidOperationException("Central V009 migration checksum mismatch.");
            bool exists = await DatabaseMigrationService.ColumnExistsAsync(connection, "tblusercompanies", "local_username");
            if (!exists)
            {
                if (version is "9" or "10" or "11" or "12" or "13" || !string.IsNullOrEmpty(previous))
                    throw new InvalidOperationException("Central V009 schema drift: local_username is missing.");
                await Execute(sql);
            }
            var valid = Convert.ToInt32(await Scalar("""
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='tblusercompanies'
                AND COLUMN_NAME='local_username' AND DATA_TYPE='varchar'
                AND CHARACTER_MAXIMUM_LENGTH=100 AND IS_NULLABLE='YES'
                """));
            if (valid != 1) throw new InvalidOperationException("Unexpected local_username column definition.");
            await using var transaction = await connection.BeginTransactionAsync();
            await using (var record = new MySqlCommand("""
                INSERT INTO tblcentral_schema_migrations(version,checksum) VALUES (9,@checksum)
                ON DUPLICATE KEY UPDATE version=version
                """, connection, transaction))
            {
                record.Parameters.AddWithValue("@checksum", checksum);
                await record.ExecuteNonQueryAsync();
            }
            await using (var update = new MySqlCommand("UPDATE tblsystemsettings SET setting_value='9' WHERE setting_key='schema_version' AND setting_value='8'", connection, transaction))
                await update.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
            Console.WriteLine("Central authentication schema V009 verified.");

            await ApplyAsync(10, version is "10" or "11" or "12" or "13");
            await ApplyAsync(11, version is "11" or "12" or "13");

            await ApplyAsync(12, version is "12" or "13");

            await ApplyAsync(13, version == "13");

            async Task ApplyAsync(int next, bool installed)
            {
                using var script = OpenMigration(next);
                using var contents = new StreamReader(script);
                var commandText = await contents.ReadToEndAsync();
                var hash = MigrationChecksum.Canonical(commandText);
                var existing = Convert.ToString(await Scalar($"SELECT checksum FROM tblcentral_schema_migrations WHERE version={next}"));
                if (!string.IsNullOrEmpty(existing) && !MigrationChecksum.Matches(commandText, existing))
                    throw new InvalidOperationException($"Central V{next:000} migration checksum mismatch.");
                if (installed != !string.IsNullOrEmpty(existing))
                    throw new InvalidOperationException($"Central V{next:000} schema version and migration history disagree.");
                if (!installed)
                {
                    await Execute(commandText);
                    await using var tx = await connection.BeginTransactionAsync();
                    await using var mark = new MySqlCommand("""
                        INSERT INTO tblcentral_schema_migrations(version,checksum) VALUES (@version,@checksum);
                        UPDATE tblsystemsettings SET setting_value=@version WHERE setting_key='schema_version' AND setting_value=@previous;
                        """, connection, tx);
                    mark.Parameters.AddWithValue("@version", next);
                    mark.Parameters.AddWithValue("@previous", next - 1);
                    mark.Parameters.AddWithValue("@checksum", hash);
                    await mark.ExecuteNonQueryAsync();
                    await tx.CommitAsync();
                }
                Console.WriteLine($"Central authentication schema V{next:000} verified.");
            }
        }
        finally
        {
            await Scalar("SELECT RELEASE_LOCK('BO_CentralAuth_Migrations')");
        }
    }
}
