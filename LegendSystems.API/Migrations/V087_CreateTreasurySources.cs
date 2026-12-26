using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

/// <summary>
/// Treasury source connection registry, restricted to the configured administration schema.
/// Set the process environment variable Treasury__AdministrationDatabase (for example, demo)
/// BEFORE starting migration execution. The existing migration runner discovers this class
/// for every company database, so other schemas deliberately receive no table.
/// </summary>
public sealed class V087_CreateTreasurySources : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "087";

    public string Description => "Create administration-only Treasury database sources table";

    private const string CreateTableSql = """
        CREATE TABLE IF NOT EXISTS tbltreasurysources (
            id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
            display_name VARCHAR(150) NOT NULL,
            db_server VARCHAR(255) NOT NULL,
            db_port INT UNSIGNED NOT NULL DEFAULT 3306,
            db_name VARCHAR(64) NOT NULL,
            db_user VARCHAR(128) NOT NULL,
            password_ciphertext LONGTEXT NOT NULL,
            use_tls TINYINT(1) NOT NULL DEFAULT 1,
            is_active TINYINT(1) NOT NULL DEFAULT 0,
            created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
            updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
            UNIQUE KEY uq_treasurysource (db_server, db_port, db_name),
            KEY ix_treasury_enabled (is_active)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
        """;

    public string ChecksumContent => CreateTableSql;

    public async Task UpAsync(MySqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // This migration is discovered by the normal company migration runner.
        // It must never create the Treasury registry in a branch database.
        var administrationDatabase =
            Environment.GetEnvironmentVariable("Treasury__AdministrationDatabase")?.Trim();

        if (string.IsNullOrWhiteSpace(administrationDatabase))
        {
            // Important: skipped migrations are still recorded by the existing runner.
            // Configure Treasury__AdministrationDatabase before running migrations.
            return;
        }

        if (!string.Equals(connection.Database, administrationDatabase,
                StringComparison.OrdinalIgnoreCase))
            return;

        await DatabaseMigrationService.ExecuteSqlAsync(connection, CreateTableSql);
    }
}
