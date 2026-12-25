using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V076_AddCustomerBankPaymentReference
        : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "076";
        public string Description => "Add customer bank payment reference";

        private const string Sql = @"
ALTER TABLE `tblcustomers`
ADD COLUMN `bank_payment_reference` VARCHAR(100)
NULL DEFAULT NULL;";

        private const string ColumnExistsSql = @"
SELECT COUNT(*)
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
AND TABLE_NAME = 'tblcustomers'
AND COLUMN_NAME = 'bank_payment_reference';";

        public string ChecksumContent => Sql + "\n" + ColumnExistsSql;

        public async Task UpAsync(MySqlConnection connection)
        {
            using var command = new MySqlCommand(ColumnExistsSql, connection);
            var result = await command.ExecuteScalarAsync();
            if (System.Convert.ToInt64(result) == 0)
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, Sql);
            }
        }
    }
}
