using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V081_AddPersonalization : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "081";
    public string Description => "Add private user celebration preferences and daily presentation history";

    private static readonly (string Column, string Sql)[] Columns =
    [
        ("date_of_birth", "ALTER TABLE tblusers ADD COLUMN date_of_birth DATE NULL"),
        ("employment_date", "ALTER TABLE tblusers ADD COLUMN employment_date DATE NULL"),
        ("share_birthday", "ALTER TABLE tblusers ADD COLUMN share_birthday TINYINT(1) NOT NULL DEFAULT 0"),
        ("share_work_anniversary", "ALTER TABLE tblusers ADD COLUMN share_work_anniversary TINYINT(1) NOT NULL DEFAULT 0"),
        ("celebrations_enabled", "ALTER TABLE tblusers ADD COLUMN celebrations_enabled TINYINT(1) NOT NULL DEFAULT 1")
    ];
    private const string Exists = """
        SELECT COUNT(*) FROM information_schema.COLUMNS
        WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='tblusers' AND COLUMN_NAME=@column
        """;
    private const string History = """
        CREATE TABLE IF NOT EXISTS tblcelebrationhistory (
            user_id BIGINT UNSIGNED NOT NULL,
            local_date DATE NOT NULL,
            kind VARCHAR(24) NOT NULL,
            presented_at_utc DATETIME NOT NULL,
            dismissed_at_utc DATETIME NULL,
            PRIMARY KEY (user_id, local_date, kind)
        ) ENGINE=InnoDB
        """;

    public string ChecksumContent => string.Join("\n", Columns.Select(column => column.Sql).Append(Exists).Append(History));

    public async Task UpAsync(MySqlConnection connection)
    {
        foreach (var (column, sql) in Columns)
        {
            await using var command = new MySqlCommand(Exists, connection);
            command.Parameters.AddWithValue("@column", column);
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) == 0)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }
        await DatabaseMigrationService.ExecuteSqlAsync(connection, History);
    }
}
