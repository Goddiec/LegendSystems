using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V085_CreateSystemAuditTrail : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "085";
    public string Description => "Create the company system audit log and group permissions";
    private static readonly string[] PermissionColumns =
        ["ERPViewAuditTrail", "ERPViewAuditDetails", "ERPExportAuditTrail", "ERPViewSecurityAudit"];
    private const string Sql = """
        CREATE TABLE IF NOT EXISTS tblsystemaudit (
            id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
            occurred_utc DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
            actor_id BIGINT UNSIGNED NOT NULL,
            username VARCHAR(128) NOT NULL,
            store VARCHAR(32) NOT NULL,
            category VARCHAR(24) NOT NULL,
            module VARCHAR(48) NOT NULL,
            action VARCHAR(24) NOT NULL,
            entity_type VARCHAR(48) NOT NULL,
            reference_code VARCHAR(128) NOT NULL,
            description VARCHAR(256) NOT NULL,
            source VARCHAR(24) NOT NULL,
            correlation_id VARCHAR(128) NOT NULL,
            status VARCHAR(16) NOT NULL,
            old_values JSON NULL,
            new_values JSON NULL,
            changed_fields JSON NOT NULL,
            INDEX ix_audit_store_time (store, occurred_utc, id),
            INDEX ix_audit_category_time (category, occurred_utc, id)
        ) ENGINE=InnoDB
        """;
    private static string AddColumn(string name) => $"ALTER TABLE tblusergroups ADD COLUMN {name} TINYINT NOT NULL DEFAULT 0";
    public string ChecksumContent => Sql + "\n" + string.Join("\n", PermissionColumns.Select(AddColumn));

    public async Task UpAsync(MySqlConnection connection)
    {
        await DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
        foreach (string name in PermissionColumns)
        {
            await using var exists = new MySqlCommand("""
                SELECT COUNT(*) FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='tblusergroups' AND COLUMN_NAME=@name
                """, connection);
            exists.Parameters.AddWithValue("@name", name);
            if (Convert.ToInt32(await exists.ExecuteScalarAsync()) == 0)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, AddColumn(name));
        }
    }
}
