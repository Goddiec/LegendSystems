using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    /// <summary>
    /// Adds source-document tracking fields to sales document lines.
    /// These fields link a sales document line back to its originating
    /// quotation or other source document line.
    /// </summary>
    public sealed class V069_AddSalesDocumentSourceFields : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "069";

        public string Description => "Add source document tracking fields to tblsaleslines";

        public async Task UpAsync(MySqlConnection connection)
        {
            // Add each field independently so the migration can safely resume
            // if a previous execution created only some of the columns.
            await AddColumnIfMissingAsync(
                connection,
                "source_document_number",
                "ALTER TABLE `tblsaleslines` ADD COLUMN `source_document_number` VARCHAR(50) NULL;");

            await AddColumnIfMissingAsync(
                connection,
                "source_document_line_id",
                "ALTER TABLE `tblsaleslines` ADD COLUMN `source_document_line_id` INT NULL;");

            await AddColumnIfMissingAsync(
                connection,
                "source_document_type",
                "ALTER TABLE `tblsaleslines` ADD COLUMN `source_document_type` VARCHAR(30) NULL;");
        }

        private static async Task AddColumnIfMissingAsync(
            MySqlConnection connection,
            string columnName,
            string alterSql)
        {
            if (await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblsaleslines", columnName))
            {
                return;
            }

            await DatabaseMigrationService.ExecuteSqlAsync(connection, alterSql);
        }

        public string ChecksumContent => @"
VERSION: 069
DESCRIPTION: Add source-document tracking fields to tblsaleslines.

TABLES:
- tblsaleslines: adds fields identifying the originating document and line.

COLUMNS:
- source_document_number: VARCHAR(50), nullable.
- source_document_line_id: INT, nullable.
- source_document_type: VARCHAR(30), nullable.

BEHAVIOUR:
- Adds each column only when it does not already exist.
- Supports linking a sales document line to its source document line.
- Does not modify existing sales line records or other tblsaleslines columns.
";
    }
}
