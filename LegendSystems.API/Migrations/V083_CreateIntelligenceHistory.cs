using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V083_CreateIntelligenceHistory : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "083";
    public string Description => "Create company-scoped Intelligence report history";
    private const string Sql = """
        CREATE TABLE IF NOT EXISTS tblintelligencehistory (
            company_id BIGINT UNSIGNED NOT NULL,
            user_id BIGINT UNSIGNED NOT NULL,
            chat_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
            access_stamp CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
            title VARCHAR(100) NOT NULL,
            turns JSON NOT NULL,
            updated_at DATETIME(6) NOT NULL,
            pinned BOOLEAN NOT NULL DEFAULT FALSE,
            archived BOOLEAN NOT NULL DEFAULT FALSE,
            PRIMARY KEY(company_id,user_id,chat_id),
            INDEX ix_intelligence_history_owner (company_id,user_id,updated_at)
        ) ENGINE=InnoDB
        """;
    public string ChecksumContent => Sql;
    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
