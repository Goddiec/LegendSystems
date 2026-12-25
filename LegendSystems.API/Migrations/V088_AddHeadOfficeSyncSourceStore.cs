using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

/// <summary>
/// Adds the Head Office source's store code without changing the checksum
/// of the previously applied V086 migration.
/// </summary>
public sealed class V088_AddHeadOfficeSyncSourceStore : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "088";

    public string Description => "Add store code to Head Office synchronization sources";

    private const string AddStoreSql = """
        ALTER TABLE tblhosyncsources
        ADD COLUMN store VARCHAR(64) NOT NULL DEFAULT '001';
        """;

    public string ChecksumContent => AddStoreSql;

    public async Task UpAsync(MySqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (!await DatabaseMigrationService.TableExistsAsync(connection, "tblhosyncsources"))
            return;

        if (await DatabaseMigrationService.ColumnExistsAsync(connection, "tblhosyncsources", "store"))
            return;

        await DatabaseMigrationService.ExecuteSqlAsync(connection, AddStoreSql);
    }
}
