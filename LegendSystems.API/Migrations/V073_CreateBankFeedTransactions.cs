using LegendSystems.API.Database;
using MySqlConnector;
namespace LegendSystems.API.Database.Migrations;
public sealed class V073_CreateBankFeedTransactions : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "073";
    public string Description => "Create sandbox bank feed transaction inbox";
    private const string Sql = @"CREATE TABLE IF NOT EXISTS tblbankfeedtransactions (
 id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
 account_id VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 provider_id VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 transaction_date DATETIME(3) NOT NULL,
 description VARCHAR(1000) NOT NULL,
 amount DECIMAL(20,4) NOT NULL,
 currency CHAR(3) NOT NULL,
 reference VARCHAR(500) NULL,
 bank_balance DECIMAL(20,4) NULL,
 imported_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 UNIQUE KEY uq_bankfeed_transaction (account_id,provider_id),
 KEY ix_bankfeed_date (account_id,transaction_date)
) ENGINE=InnoDB;";
    public string ChecksumContent => Sql;
    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
