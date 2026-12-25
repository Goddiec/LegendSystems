using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V004_AddReferenceIndex :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "004";

        public string Description =>
            "Add index to migration test reference column";

        public async Task UpAsync(MySqlConnection connection)
        {
            if (!await DatabaseMigrationService.IndexExistsAsync(
                connection,
                "tblmigration_test",
                "idx_migration_reference"))
            {
                const string sql = @"
                    CREATE INDEX idx_migration_reference
                    ON tblmigration_test (reference);";

                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection, sql);
            }
        }

        public string ChecksumContent => @"
    VERSION: 004
    DESCRIPTION: Add index to migration test reference column
    OPERATION: CREATE INDEX
    TABLE: tblmigration_test
    INDEX: idx_migration_reference
    COLUMN: reference
";
    }
}