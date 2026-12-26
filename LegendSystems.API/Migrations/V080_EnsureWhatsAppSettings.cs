using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V080_EnsureWhatsAppSettings
    : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "080";

    public string Description =>
        "Ensure company WhatsApp settings columns";

    private const string TableName = "tbltwilioparameters";

    private static readonly (string Name, string Definition)[] Columns =
    {
        ("whatsapp_enabled", "TINYINT(1) NOT NULL DEFAULT '0'"),
        ("whatsapp_provider", "VARCHAR(30) DEFAULT 'WATI'"),
        ("whatsapp_number", "VARCHAR(30) DEFAULT ''"),
        ("smartdoc_base_url", "VARCHAR(500) DEFAULT ''"),
        ("whatsapp_default_message", "TEXT")
    };

    private static string AddColumnSql(
        string name, string definition)
        => $"ALTER TABLE `{TableName}` ADD COLUMN `{name}` {definition};";

    public string ChecksumContent => string.Join("\n",
        System.Linq.Enumerable.Select(Columns,
            column => AddColumnSql(
                column.Name, column.Definition)));

    public async Task UpAsync(MySqlConnection connection)
    {
        foreach (var column in Columns)
        {
            if (await DatabaseMigrationService.ColumnExistsAsync(
                connection, TableName, column.Name))
                continue;

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                AddColumnSql(column.Name, column.Definition));
        }
    }
}