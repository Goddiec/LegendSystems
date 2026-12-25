using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

/// <summary>
/// Identifies consolidated versus branch Treasury source connections without modifying V087's checksum.
/// No table is created in company databases that do not already have the Treasury registry.
/// </summary>
public sealed class V089_AddTreasurySourceRole : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "089";
    public string Description => "Distinguish consolidated and branch Treasury database sources";

    private const string AddRoleSql = """
        ALTER TABLE tbltreasurysources
        ADD COLUMN source_role VARCHAR(24) NOT NULL DEFAULT 'Branch' AFTER is_active;
        """;

    public string ChecksumContent => AddRoleSql;

    public async Task UpAsync(MySqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!await DatabaseMigrationService.TableExistsAsync(connection, "tbltreasurysources"))
            return;
        if (await DatabaseMigrationService.ColumnExistsAsync(connection, "tbltreasurysources", "source_role"))
            return;
        await DatabaseMigrationService.ExecuteSqlAsync(connection, AddRoleSql);
    }
}
