using LegendSystems.API.Database;
using MySqlConnector;
namespace LegendSystems.API.Database.Migrations;
public sealed class V074_CreateBankFeedAccountMappings : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "074";
    public string Description => "Create sandbox bank feed account mappings";
    private const string Sql = @"CREATE TABLE IF NOT EXISTS tblbankfeedaccountmappings (
        account_id VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
        store_code VARCHAR(3) NOT NULL,
        ledger_number VARCHAR(45) NOT NULL,
        updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
    ) ENGINE=InnoDB;";
    public string ChecksumContent => Sql;
    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
