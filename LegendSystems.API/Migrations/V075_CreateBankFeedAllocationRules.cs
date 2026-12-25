using LegendSystems.API.Database;
using MySqlConnector;
namespace LegendSystems.API.Database.Migrations;
public sealed class V075_CreateBankFeedAllocationRules : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "075";
    public string Description => "Create sandbox bank feed allocation rules";
    private const string Sql = @"CREATE TABLE IF NOT EXISTS tblbankfeedallocationrules (
        id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
        account_id VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
        name VARCHAR(100) NOT NULL, match_field VARCHAR(12) NOT NULL,
        match_mode VARCHAR(12) NOT NULL, match_text VARCHAR(250) NOT NULL,
        direction VARCHAR(8) NOT NULL, gcs CHAR(1) NOT NULL,
        target_account VARCHAR(45) NOT NULL, tax_type VARCHAR(45) NOT NULL,
        priority INT NOT NULL, enabled TINYINT NOT NULL DEFAULT 1,
        KEY ix_rules_account (account_id, enabled, priority, id)
    ) ENGINE=InnoDB;";
    public string ChecksumContent => Sql;
    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
