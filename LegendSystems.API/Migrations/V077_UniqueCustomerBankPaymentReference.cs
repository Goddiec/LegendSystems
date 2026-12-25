using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V077_UniqueCustomerBankPaymentReference : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "077";
        public string Description => "Enforce unique customer bank payment references";
        private const string Sql = @"CREATE UNIQUE INDEX ux_customer_bank_payment_ref
ON tblcustomers ((NULLIF(UPPER(TRIM(bank_payment_reference)), '')));";
        private const string ExistsSql = @"SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'tblcustomers'
AND INDEX_NAME = 'ux_customer_bank_payment_ref' AND NON_UNIQUE = 0;";
        public string ChecksumContent => Sql + "\n" + ExistsSql;
        public async Task UpAsync(MySqlConnection connection)
        {
            using var command = new MySqlCommand(ExistsSql, connection);
            if (System.Convert.ToInt64(await command.ExecuteScalarAsync()) == 0)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
        }
    }
}
