using LegendSystems.API.Database;
using MySqlConnector;
namespace LegendSystems.API.Database.Migrations;
public sealed class V078_CreateBankFeedApprovals : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "078";
    public string Description => "Create bank feed allocation approval queue";
    private const string Sql = @"CREATE TABLE IF NOT EXISTS tblbankfeedapprovals (
        transaction_id BIGINT NOT NULL PRIMARY KEY,
        store_code VARCHAR(3) NOT NULL,
        ledger_number VARCHAR(45) NOT NULL,
        gcs CHAR(1) NOT NULL,
        target_account VARCHAR(45) NOT NULL,
        tax_type VARCHAR(45) NOT NULL,
        approved_by BIGINT UNSIGNED NOT NULL,
        approved_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
        CONSTRAINT fk_bfa_transaction FOREIGN KEY(transaction_id) REFERENCES tblbankfeedtransactions(id)
    ) ENGINE=InnoDB;";
    public string ChecksumContent => Sql;
    public Task UpAsync(MySqlConnection connection) => DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
}
