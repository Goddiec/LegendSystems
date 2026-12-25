
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V012_AddAccountsReceivableIndexes :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "012";

        public string Description =>
            "Add Accounts Receivable performance indexes";

        public async Task UpAsync(MySqlConnection connection)
        {
            await EnsureIndexAsync(
                connection,
                "tblsalesheader",
                "idx_ar_sales_store_type_date_doc",
                "store,doc_type,sale_date,doc_number");

            await EnsureIndexAsync(
                connection,
                "tblreceiptallocations",
                "idx_ar_alloc_store_invoice_customer",
                "Store,InvoiceNumber,CustomerCode");

            await EnsureIndexAsync(
                connection,
                "tblreceiptallocations",
                "idx_ar_alloc_journal_store",
                "JournalID,Store");

            await EnsureIndexAsync(
                connection,
                "tbljournals",
                "idx_ar_journals_store_status_type_date",
                "Store,Status,Type,Date,ID");

            await EnsureIndexAsync(
                connection,
                "tblcustomers",
                "idx_ar_customers_store_code",
                "Store,Code");
        }

        private static async Task EnsureIndexAsync(
            MySqlConnection connection,
            string tableName,
            string indexName,
            string columns)
        {
            const string sql = @"
SELECT COUNT(*)
FROM (
    SELECT
        INDEX_NAME,
        GROUP_CONCAT(
            COLUMN_NAME ORDER BY SEQ_IN_INDEX
        ) AS IndexedColumns
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = @table
    GROUP BY INDEX_NAME
) x
WHERE x.IndexedColumns = @columns;";

            await using var command =
                new MySqlCommand(sql, connection);

            command.Parameters.AddWithValue("@table", tableName);
            command.Parameters.AddWithValue("@columns", columns);

            var exists = Convert.ToInt32(
                await command.ExecuteScalarAsync()) > 0;

            if (exists)
                return;

            string createSql =
                $"CREATE INDEX `{indexName}` ON `{tableName}` ({columns});";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection, createSql);
        }

        public string ChecksumContent => @"
VERSION: 012
DESCRIPTION: Add Accounts Receivable performance indexes
TABLES: tblsalesheader, tblreceiptallocations, tbljournals, tblcustomers
OPERATION: ENSURE PERFORMANCE INDEXES
PURPOSE: Improve Accounts Receivable invoice pagination,
receipt lookup and allocation performance
";
    }
}
