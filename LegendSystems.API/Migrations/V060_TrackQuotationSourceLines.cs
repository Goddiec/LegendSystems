using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V060_TrackQuotationSourceLines : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "060";

        public string Description => "Track quotation source lines on sales invoice lines";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
ALTER TABLE tblsaleslines
    ADD COLUMN source_document_number VARCHAR(50) NULL,
    ADD COLUMN source_document_line_id BIGINT NULL,
    ADD COLUMN source_document_type VARCHAR(30) NULL;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE INDEX idx_saleslines_source_document
    ON tblsaleslines (source_document_number, source_document_line_id);");
        }

        public string ChecksumContent => @"
VERSION: 060
DESCRIPTION: Track quotation source lines on sales invoice lines.

TABLE:
- tblsaleslines

COLUMNS ADDED:
- source_document_number VARCHAR(50) NULL
- source_document_line_id BIGINT NULL
- source_document_type VARCHAR(30) NULL

INDEX ADDED:
- idx_saleslines_source_document
  (source_document_number, source_document_line_id)

FEATURES:
- Preserve the source quotation document number on invoice lines.
- Preserve the source quotation line ID on invoice lines.
- Preserve the source document type on invoice lines.
- Retain quotation source relationships when an invoice is saved as a draft.
- Restore the source relationship when a pending invoice is reopened
  before finalisation.
";
    }
}
