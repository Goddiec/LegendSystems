using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V082_CreateProcurementDrafts : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "082";
    public string Description => "Create Smart Procurement plan drafts";
    private const string Sql = """
        CREATE TABLE IF NOT EXISTS tblprocurementpldraft (
            plan_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
            store VARCHAR(64) NOT NULL,
            actor_id BIGINT UNSIGNED NOT NULL,
            revision BIGINT NOT NULL DEFAULT 1,
            draft JSON NOT NULL,
            updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
            PRIMARY KEY (plan_id),
            KEY ix_procurement_draft_owner (actor_id, store, updated_at, plan_id)
        ) ENGINE=InnoDB
        """;

    public string ChecksumContent => Sql;

    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
