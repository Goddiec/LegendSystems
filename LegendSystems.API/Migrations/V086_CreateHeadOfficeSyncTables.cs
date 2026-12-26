using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V086_CreateHeadOfficeSyncTables : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "086";
    public string Description => "Create Head Office transaction synchronization source and document tables";

    private const string SourcesSql = """
        CREATE TABLE IF NOT EXISTS tblhosyncsources (
            id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
            source_schema VARCHAR(64) NOT NULL,
            display_name VARCHAR(150) NOT NULL,
            enabled TINYINT(1) NOT NULL DEFAULT 0,
            created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
            updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
            UNIQUE KEY uq_ho_source (source_schema)
        ) ENGINE=InnoDB
        """;

    private const string DocumentsSql = """
        CREATE TABLE IF NOT EXISTS tblhosyncdocuments (
            id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
            source_schema VARCHAR(64) NOT NULL,
            source_header_id BIGINT UNSIGNED NOT NULL,
            source_document_number VARCHAR(500) NOT NULL,
            ho_document_number VARCHAR(500) NOT NULL,
            doc_type INT NOT NULL,
            source_line_count INT NOT NULL,
            transferred_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
            UNIQUE KEY uq_source_document (source_schema, source_header_id),
            UNIQUE KEY uq_ho_document_number (ho_document_number)
        ) ENGINE=InnoDB
        """;

    public string ChecksumContent => SourcesSql + "\n" + DocumentsSql;

    public async Task UpAsync(MySqlConnection connection)
    {
        await DatabaseMigrationService.ExecuteSqlAsync(connection, SourcesSql);
        await DatabaseMigrationService.ExecuteSqlAsync(connection, DocumentsSql);
    }
}
